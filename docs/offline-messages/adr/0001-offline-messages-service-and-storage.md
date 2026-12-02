# 0001. The offline message service shares the `offlines` table, and a message is claimed, then acknowledged

- Status: Accepted (2026-11-18, the owner; proposed 2026-11-16)
- Date: 2026-11-16
- Decided by: the owner set the direction in ADR 0033 (a built-in offline message service, its own process, on a shared host library, with the website toolkit staying optional); the design below is the stage 2 worker's of handoff brief 37, from reading the code and running the experiments in "Evidence".
- Refines: 0033 (points 3 to 6), 0032, 0029 (point 5, a new service's rules); messaging/0001 (the XMPP bridge reuses the legacy offline protocol)

## Context

A resident who is not logged in cannot receive an instant message, a friendship offer, an inventory offer, a group invitation or a group notice. The region keeps them
through `OfflineMessageModule`, which POSTs each as XML to a URL the operator sets, and the only thing that ever answered was the website toolkit's offline page
(version 0.9.7, still the latest). Reading it (2026-11-16) showed what a grid on it gets:

- a message is stored with only `<` replaced, and returned **unescaped** in a reply built by joining strings, so one bare `&` makes the reply not well-formed and the
  region gives up on all of the agent's messages, which the page then **deletes** (`Delete From offlines Where toAgentId=...`) whether or not anything was delivered;
- a cap of 51 per recipient that is a count then an insert, no expiry, no order, no sender limit, and any caller may use it (no credential);
- a region that cannot find the root agent for about twelve seconds drops what it fetched, after the page had deleted it.

ADR 0033 decides that Halcyon is a complete grid without the toolkit and that a baseline feature works with no URL set, so Halcyon provides the service itself, as a
process of its own on the shared host library (`docs/service-host.md`). This record decides how it stores messages and how it hands them over. It does **not** decide
the process's name (a working name), whether it should also serve the legacy XML protocol (it does not), or the region side (stage 3).

## Decision

1. **Storage extends the existing `offlines` table, additively, by a numbered core upgrade script** (core 6, `0006-offline-messages.sql`), so the toolkit's page and the
   service share rows and a grid can move either way. The table gains `id bigint unsigned NOT NULL AUTO_INCREMENT` as its **primary key** (it had none), added after the last
   existing column so nothing the page reads by position moves; `expiresAt int unsigned NULL` (indexed); `claimId char(36) NULL` and `claimUntil int unsigned NULL`
   (the lease); `attempts tinyint unsigned NOT NULL DEFAULT 0`; and `fromAgentName` widens to `varchar(64)`. The widening **restates** `utf8mb4` and `utf8mb4_unicode_520_ci` (a bare
   `MODIFY` reverts a converted column to three bytes: core 5 and brief 42), and the new text column is utf8mb4 from the start. The page's four statements all name their
   columns and run unchanged (a canary runs them verbatim over rows of both writers), so the toolkit contract (ADR 0017, ADR 0018) holds and the schema contract file changes
   on purpose, in one line.
2. **A message is claimed, then acknowledged; it is deleted only when the region says it handed it over.** `claim` leases up to `claim_batch` rows to the caller (a new `claimId`,
   `claimUntil = now + claim_lease_seconds`) and **deletes nothing**; `ack` deletes exactly the `delivered` rows that still carry that `claimId` and agent, and releases the `failed`
   ones (each counts one attempt). A region that drops the batch or dies loses nothing: the lease lapses and the next login claims the rows again (at first at no cost in attempts; **superseded**: every claim now counts one, see "Decision 2's attempts" below). An
   acknowledgement that arrives after another region claimed the rows deletes nothing and is not an error. Delivery is **at least once**, and the guarantee ends where the service can
   no longer see: a region that dies between handing over and acknowledging causes a repeat; a viewer that drops after the acknowledgement can lose a message (`docs/offline-messages/api.md`).
3. **The wire protocol is JSON under `/offline/v1/`**, a contract from its first release (ADR 0029 point 5): `store`, `claim`, `ack`, `stats` and `status`, all behind a bearer token that is
   never in a URL. A domain refusal is `200 {"stored":false,"reason":R}` (not an HTTP error) so the region can tell a full mailbox from a failure; a failure of the service is a fixed `503` with no
   database text. No XML is built anywhere on the new path, and text is stored as sent: escaping is the serialiser's job, which closes the bare-`&` hazard for everything the service handles.
4. **Time is the database's clock.** Every comparison and every expiry is `UNIX_TIMESTAMP()` in SQL; the expiry is written when the message is stored, from the class of the message (30 days a
   plain message, 90 days a friend, inventory, invitation or notice, 7 days an object's). A row the toolkit wrote has `expiresAt IS NULL` and expires at `messageTimestamp + ttl_days_system`;
   such a row also has its `&lt;` turned back into `<` when read (the page stored it so), and a row the service wrote is never touched. Copies need no synchronised clocks, and no
   decision depends on a copy's own clock.
5. **The per-sender rate is a table, not a count of rows**: `offlinesenderrate (fromAgentId, hourBucket, attempts)`, upserted in one statement before any other check (a refused attempt still counts),
   in fixed one-hour windows (a burst at the edge can double), purged after two hours. Rows are deleted on delivery, so a count of rows would forget a sender who sends, is delivered, and sends
   again. The per-recipient cap and the per-sender-per-recipient cap **do** count rows (claimed rows count), by a count before the insert.
6. **The service is `scaling: shared-state`.** Any copy answers any call; a claim is one atomic `UPDATE ... ORDER BY id LIMIT` over `IDX_toAgentId` (already in id order, no filesort), so two copies
   lock rows in the same order and never hand one row to two regions; the purge of expired rows is idempotent, walks `IDX_expiresAt` in batches and runs on every copy (ADR 0032 point 3's first
   preference); every read ignores an expired row, so correctness never depends on it; there is no cache and no per-agent state in memory. **The caps are a bound, not a lock**: a store counts what is waiting
   (reads that take no locks) and then inserts with a plain `INSERT`, so a cap is exceeded by at most the number of stores for one recipient in flight at the same moment, which the API page
   states. No lock of the service's own (a named lock, a table lock, a row lock on `users`) is added.
7. **The owner's decisions of this stage.** The connection string is a secret: from the environment or a `_file` setting, never from the settings file (the same refusal as the token). The
   host's `behind_tls_proxy` setting (default false) silences the plain-HTTP warning when the operator says a TLS-terminating proxy or a private network fronts the service.
8. **What is stored**: ordinary messages, group notices, friend offers and answers, inventory offers and answers, group invitations and messages from objects. Never: typing, teleport requests
   and lures, group chat. A plain message, a group notice or a system message at the recipient's cap first removes an unclaimed plain message (then an object message; the same sender's oldest first), and only then is refused; the system class holds at most half of the cap (amended by the review of stage 3, below).
9. **The region delivers after it has a root agent** (stage 3): the module waits for the avatar to be in the world, then claims, hands the messages over in order and acknowledges, and claims
   once more after 30 seconds; a region with no root agent in time claims **nothing**, so nothing is lost and no lease is left hanging. (Recorded here because it is what makes decision 2 enough;
   it is built and tested in stage 3.)

## Notes after the review of stage 2 (2026-11-16)

- **Rows the service wrote are not safe for the toolkit's page.** Decision 4 stores text as sent, raw `<` and `&`, and decision 1 lets the page share the table. The page builds its reply by joining strings, so reading a service row that
  contains a `<` makes its reply not well-formed, the region drops the queue and the page deletes it. The decisions stand (the alternative, storing `&lt;` as the page does, would make the service's own text wrong and keep the page's hazard);
  the consequence is stated: **drain before moving back to the page**, and never run both at once. See `docs/offline-messages/api.md` and the coexistence guide.
- **Decision 2's attempts**: a lapsed lease used to cost no attempt, so a message that was never acknowledged was redelivered at every login for its life. Every claim now counts an attempt (a hand-over); a row at `max_attempts` is no longer
  claimed, is logged once by id and is counted as `exhausted` in `stats`. A region claims until a claim returns fewer than `claim_batch` messages.
- **Trust model**: one token opens every mailbox; no per-region scoping (the service cannot know which region an agent is in); accepted, written down in `api.md`.
- **Making room** is one transaction with the insert (a failed insert costs no message) and displaces a plain message, then a message from an object, before it refuses a friend offer, an inventory offer, an invitation or a notice.
  `TaskInventoryOffered` is on the list; a claim never hands out a lure or typing, even from a toolkit-era row; names lose bidirectional controls.

## Notes after the review of stage 3 (2026-11-16)

- **A failed message costs one attempt per login.** The region acknowledges `failed` ids once, when the login ends, so a message that fails stays leased while the login's rounds and second pass run, instead of being released and claimed again at once
  (which spent `max_attempts` in one login). A poison row cannot block the rows behind it: unreadable rows are spent by the service when the claim finds them and the claim goes on to the next rows.
- **The claim is an allow-list** (`dialogVal IN (the stored set)`), not an exclusion of five, so a dialog the service does not store is never handed out; the region applies the store's own rule and an addressee check to every claimed message and has the service delete what fails them.
- **Making room** now also lets a plain message take a plain (then an object) message's place at the cap, and caps the system class at half of `max_per_agent`, so that many throwaway senders can neither empty a full mailbox of real mail
  nor fill it with offers. A mailbox of plain mail is a rolling window; the protected thing is the system class and the bounded thing is its share.
- **One sender's order** is kept by the region, which stores one (sender, recipient) pair's messages one after the other; the service still numbers by insertion.
- **A lost claim reply** is re-claimed once after the lease lapses (the claim timeout is now 20 seconds, over the statement timeout); an agent who left mid-delivery is never re-stored through the undelivered hook; a store whose reply was lost
  tells the sender "may not have been saved".

## What this does not decide

- The name of the process, the image and the settings section (`Halcyon.OfflineMessages` is a working name).
- Whether the service should also serve the legacy XML protocol. It does not: no region needs it. The XMPP bridge (ADR messaging/0001) is its own legacy-protocol endpoint and is unaffected. (Amendment 5 of ADR messaging/0001, 2026-11-18: a grid runs the bridge or this service, never both.)
- The region's side: `[Messaging] OfflineMessageService`, the token, the waiting for the root agent, the legacy path (stage 3 of the brief).
- Running the toolkit's page and the service against one table at once. They must not be: the page ignores claims and expiry and deletes every row of an agent it is asked for. The coexistence
  guide says how to move either way.

## Consequences

- A grid on the toolkit's page loses nothing by upgrading the database: the table is rebuilt once and every column the page names is untouched. The page keeps working until the operator points the regions at the
  service; the two then never run against one table together.
- The upgrade is the first on this table that adds a **primary key**. The ids of rows the page wrote are assigned in an unspecified order, so the service promises order for rows it writes, not for rows it finds.
- Retention and abuse limits are settings with defaults, so the privacy statement is a table in the API page, and an operator can shorten it. A message never delivered is kept until it expires: 30, 90 or 7 days.
- The count of messages waiting per recipient includes messages that a region holds. A resident whose region is slow can briefly be at the cap; a notice, an offer or an ordinary message still makes room (never taking back a message a region holds).
- The service adds one table and five columns to the core database and one process. A grid that does not start the process has them, unused.

## Alternatives rejected

- **A separate table for the service.** The toolkit's page and the service would then disagree about what is waiting, and moving between them would need a migration of rows. One table with additive columns needs none.
- **Delete at claim.** It is the toolkit's behaviour and the cause of the loss when a region drops the batch. Claim, then acknowledge, costs one more call and loses nothing.
- **Count rows for the sender's rate.** It forgets delivered messages. A counter row per sender per hour is one upsert.
- **A strict single-statement store** (`INSERT ... SELECT ... WHERE` both counts are under their caps). Tried first, as the brief asked, and measured: it is strict, but InnoDB's shared locks on the rows the subqueries read make two concurrent stores for one recipient deadlock, and a burst of 100 at once exhausted the eight retries and answered `503` to the senders who lost. A message refused for a database reason is worse than a cap exceeded by a handful.
- **A lock of the service's own for the caps** (a named lock with `GET_LOCK`, `SELECT ... FOR UPDATE` on the recipient's `users` row). It would make the caps strict without deadlocks, but a row lock on `users` couples the service to the user server's writes, and a named lock is not shared by every cluster setup. The brief said not to add one if the plain form is not strict.
- **`READ COMMITTED` for the insert.** It removes the shared locks, but it fails on a server with `binlog_format=STATEMENT` for an `INSERT ... SELECT` (error 1665), which a grid may still run.
- **The region's clock for expiry.** Copies and regions would need synchronised clocks; the database's is the one clock every copy already shares.
- **Serving the legacy XML protocol from the service.** It would carry the bare-`&` hazard it exists to remove.

## Evidence

- `HalcyonDatabaseToolTests` (the upgrade over ten rows the toolkit's insert wrote, byte for byte; twice; fresh versus upgraded identical in type, character set, collation, position, nullability and key; interrupted; a missing table fails and is not recorded),
  `OfflineMessagesTests` (the page's four statements verbatim over rows of both writers; an emoji over its utf8 connection), `SchemaContractTests`, `TextColumnTests`.
- `OfflineServiceTests` (every call over MySQL), `OfflineMessagesTwoCopyTests` (two processes over one MySQL: 50 concurrent claims hand out every message once; ten waves of ten concurrent stores against a cap of 10 leave 10 to 19 rows and no error; 100 stores at once are all answered 200; two copies purging 5,000 rows; a copy killed between claim and ack).
- The hypotheses the build tested came out as follows (the sections of [api.md](../api.md) that state them are named). The upgrade's `ALTER TABLE` leaves the page's four statements working (`OfflineMessagesTests`); its connection is `utf8` and reads a `utf8mb4` row
  as `?` without an error; the claim scans `IDX_toAgentId` in id order and two copies do not deadlock ("Several copies"); a count-then-insert cap is a bound and not a lock, stated there; a LibreMetaverse client does not ask for offline messages at login by itself (the harness sends the
  `RetrieveInstantMessages` packet, the one the region handles, as a viewer does), and the capability that would serve it is `ReadOfflineMsgs` (not built).

## Notes after stage 4 (2026-11-17)

- The region side is built (`OfflineMessageModule`, `OfflineMessageServiceClient`, `LegacyOfflineClient`; the settings are in `docs/configuration.md`), so the line above that left it to stage 3 is done, and the coexistence guide exists
  ([toolkit-coexistence.md](../toolkit-coexistence.md): moving either way, drain before moving back, what the upgrade does to the table, what each side guarantees, `OfflineMessageURLCompat`, what the toolkit must not do). Its two one-off statements are held by `OfflineMessagesTests`.
- Nothing in the decisions changed. This record stayed Proposed until the owner accepted it on 2026-11-18 (see Status).

## Note, 2026-11-18 (name final)

The owner declared the name final: `Halcyon.OfflineMessages`, its image and its `[OfflineMessages]` settings section are no longer working names. The lines above that call it a working name are left as written.

## Note, 2026-11-20 (`ReadOfflineMsgs` built)

The capability `ReadOfflineMsgs` that the evidence above calls not built is built (handoff brief 20 session B): see [0002](0002-readofflinemsgs-answers-the-claim-and-deletes-after-the-write.md) and [viewer-capability.md](../viewer-capability.md). Nothing in the decisions above changed.
