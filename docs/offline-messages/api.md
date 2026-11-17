# The offline message service's HTTP interface

The offline message service (`Halcyon.OfflineMessages`, `OpenSim/Grid/OfflineMessages/`; "Halcyon.OfflineMessages" is a working name, ADR 0033, handoff
brief 37) keeps the instant messages that could not be delivered because the recipient was not logged in, and hands them over, **claimed and then
acknowledged**, when the recipient next logs in. It is a grid process on the service host library ([docs/service-host.md](../service-host.md)): one port
(8008 by default, internal, **never published**), the regions as its only callers, MySQL as its only state. This page is the contract (ADR 0029 point 5):
every call, body, reply and status, what is kept and for how long, and how it behaves with several copies. The tests that pin it are
`tests/Halcyon.IntegrationTests/OfflineServiceTests.cs` (every call over a real MySQL, with golden files in `tests/Halcyon.IntegrationTests/Contract/`),
`OfflineMessagesTwoCopyTests.cs` (two real processes over one MySQL) and `tests/Halcyon.OfflineMessages.Tests/`. The decisions behind it are
[ADR offline-messages/0001](adr/0001-offline-messages-service-and-storage.md).

`scaling: shared-state` (MySQL, the grid's core database): any copy answers any call, behind a balancer with no affinity. See "Several copies" below.

## Calls

Every call carries `Authorization: Bearer <token>` (the service's `token`, the regions' `[Messaging] OfflineMessageToken`), **never the token in a URL**. No
header, a wrong token, another scheme, an empty value and the header twice all get the same `401` with the same bytes, and so does every path that does not exist
(a caller who has no token cannot tell which routes there are). Bodies are `application/json`, UTF-8. The wire format is version 1 and a contract from its first
release: a change that breaks it is `/offline/v2/`.

| Call | Body | Reply |
| --- | --- | --- |
| `POST /offline/v1/store` | the message object (below) | `200 {"stored":true,"id":N}` or `200 {"stored":false,"reason":R}` |
| `POST /offline/v1/claim` | `{"agentId":"<uuid>"}` | `200 {"claimId":"<uuid>","messages":[{"id":N, ...the message object}, ...]}` |
| `POST /offline/v1/ack` | `{"agentId":"<uuid>","claimId":"<uuid>","delivered":[ids],"failed":[ids]}` | `200 {"deleted":n,"released":m}` |
| `GET /offline/v1/stats` | none | `200 {"stored":n,"claimed":n,"expired":n,"exhausted":n}` |
| `GET /offline/v1/status` | none | `200 {"service":"offline-messages","contract":1}`; touches no database |

The three health paths (`/health/live`, `/health/startup`, `/health/ready`) need no token and are ADR 0028's contract. `status` says which service and contract
answers and is what the host's own contract tests use; `stats` is for a person (it scans the table: do not poll it).

### The message object

Mirrors `GridInstantMessage`. A string that is an id is a UUID in any form `Guid.Parse` takes; the reply writes it in lower case with hyphens.

| Field | Type | Notes |
| --- | --- | --- |
| `fromAgentId`, `toAgentId`, `imSessionId`, `regionId` | string (UUID) | required |
| `fromAgentName` | string | optional; cut at 64 code points, never in the middle of an emoji |
| `dialog` | number 0 to 255 | `InstantMessageDialog`; see "What is stored" |
| `fromGroup` | boolean | default false |
| `message` | string | required; the text as it was sent (see "Escaping") |
| `offline` | number 0 to 255 | the IM's `offline` byte, default 0 |
| `position` | `{"x":n,"y":n,"z":n}` | the sender's position, default zeros |
| `binaryBucket` | string | the bucket as **base64**, default empty |
| `parentEstateId`, `timestamp` | number 0 to 4294967295 | default 0 |

A claim's messages carry `id` first: the number of the row, which an acknowledgement names.

### `store`

Called by the region when an IM could not be delivered. `stored:true` carries the row's `id`. A refusal is **not an error**: it is `200` with `stored:false` and one
reason, which the region turns into a line for the sender:

| `reason` | Meaning |
| --- | --- |
| `not_allowed` | the dialog is not on the list (below), or it is a group message that is not an invitation or a notice |
| `too_large` | the text is over `max_message_bytes` (UTF-8 bytes: an emoji is four) or the decoded bucket is over `max_bucket_bytes` |
| `rate_limited` | the sender has made `max_per_sender_per_hour` attempts this hour, or has `max_per_sender_per_agent` messages waiting for this recipient |
| `mailbox_full` | the recipient has `max_per_agent` messages (claimed ones count); a group notice or a system message (friend, inventory, `TaskInventoryOffered`, invitation) first removes the recipient's oldest plain message that no region holds, then the oldest message from an object, and only then is refused. The removal and the insert are one transaction: a store that fails never costs a message. A message from an object or a plain message at the cap is refused |
| `unknown_recipient` | `toAgentId` is not an account (one indexed read of `users`; no password column is selected) |

Order of the checks: the list and the sizes (no database), the sender's hour (a refused attempt still counts), the recipient, the caps.

### `claim`

Leases up to `claim_batch` (100) of the agent's messages to the caller and returns them in the order stored (`id` order), with a new `claimId`. **A claim deletes
nothing.** A row is claimable when it is not leased (or its lease, `claim_lease_seconds`, 120, has lapsed), has been handed out fewer than `max_attempts` (3) times (**every claim counts one attempt**, see below),
and has not expired. An agent with nothing waiting gets `{"claimId":"...","messages":[]}`. A message that cannot be read (a row the website toolkit wrote with an
id that is not a UUID, a bucket that is not base64) is **skipped, logged by its id, and released** (its claim already counted an attempt): it never fails the others, and
it stops being claimed after `max_attempts`.

**Attempts.** `attempts` counts hand-overs: each claim adds one to every row it leases, whether the lease later lapses, the region reports the id `failed`, or the region dies. A row that has been handed out
`max_attempts` times and is not acknowledged is **never claimed again** and stays until it expires (so a message that kills the region, or one whose acknowledgement never comes, is not redelivered at
every login for its whole life). The claim that makes the last hand-over logs one warning, with the row's id and the agent's and never the text; `GET /offline/v1/stats` counts such rows as `exhausted`.
The mailbox of an agent can hold more than `claim_batch` messages: **a region must claim again until a claim returns fewer than `claim_batch` messages**, or the rest wait for the next login.
A claim never hands out a lure or typing dialog (`RequestTeleport`, `GodLikeRequestTeleport`, `RequestLure`, `StartTyping`, `StopTyping`), even from a row the website toolkit wrote: such a row stays until it expires.

### `ack`

Tells the service what the region did with a claim. It deletes **exactly** the `delivered` rows that still carry that `claimId` and that agent (`DELETE ... WHERE id IN (...)
AND toAgentId = ? AND claimId = ?`), and releases the `failed` ones: each loses its claim at once (the claim already counted the attempt). An acknowledgement that arrives after
the lease lapsed **and another region claimed the rows** matches nothing: it deletes nothing, releases nothing and is **not an error** (`{"deleted":0,"released":0}`). An id
named in both lists is deleted. Each list holds at most `claim_batch` ids. A lapsed lease that nobody re-claimed still carries its `claimId`, so a late acknowledgement
of it deletes correctly.

### Errors

| Status | Body | When |
| --- | --- | --- |
| `400` | `{"error":"bad_request"}` | the body is not JSON, not an object, a field is missing or of the wrong kind, an id is not a UUID, a number is out of range, `binaryBucket` is not base64. The body names no field and echoes nothing. |
| `401` | `{"error":"unauthorized"}` | the token |
| `405` | empty | the wrong method |
| `413` | `{"error":"too_large"}` | the body is over 64 KiB, before the route reads it |
| `503` | `{"error":"store_unavailable"}` | the database failed. **No database text**: the log has the agent id and the exception's type and error number, never the SQL, a value or the connection string |
| `500` | `{"error":"internal_error"}` | anything else, as the host answers every unhandled failure |

## What is stored, and what is not

Stored (the list, `OfflineRules.IsAllowed`, by the names of `LibreMetaverse.InstantMessageDialog`, not their numbers): an ordinary message
(`MessageFromAgent`), a message from an object (`MessageFromObject`), the friendship dialogs (`FriendshipOffered`, `FriendshipAccepted`, `FriendshipDeclined`),
the inventory dialogs (`InventoryOffered`, `InventoryAccepted`, `InventoryDeclined`: an answer goes to a sender who may be offline), `TaskInventoryOffered` (an object giving an item), `GroupInvitation` and
`GroupNotice`. A message **from a group** is stored only as an invitation or a notice.

Never stored: typing (`StartTyping`, `StopTyping`), teleport requests and **lures** (`RequestTeleport`, `RequestLure`), group chat, and every other dialog. (The
legacy region code stored lures; the service does not, because a lure to a login hours later is a link to a place and a person who may not be there.) The region
applies the same list first, so it does not call for nothing.

## What is kept and for how long (the privacy statement)

The service keeps, per message, what the recipient's viewer needs to show it: the sender's id and name, the recipient's id, the text, the dialog, the position, the
bucket, the region and estate ids and the sender's timestamp. Nothing is kept for an agent who has no messages waiting, and nothing is kept after delivery
(the row is deleted when the region acknowledges it). A message that is never delivered is kept until it expires:

| Kind of message | Kept | Setting |
| --- | --- | --- |
| a plain message (`MessageFromAgent`) | 30 days | `ttl_days` |
| a friend offer or answer, an inventory offer or answer, a group invitation, a group notice | 90 days | `ttl_days_system` |
| a message from an object | 7 days | `ttl_days_object` |

The expiry is written when the message is stored, by the **database's clock**. A row the website toolkit wrote has no expiry and expires at its own timestamp plus
`ttl_days_system`. Reads ignore an expired row at once; a purge job removes them (every `purge_interval_seconds`, 3600, with jitter, on every copy, in batches of
500). The sender's hourly counter (`offlinesenderrate`: the sender's id, the hour, how many attempts) is kept for two hours. The service logs ids, counts and
exception types, never a message's text, a name, SQL, a connection string or the token; a test scans the log of a failed store for each.

## Limits

| Limit | Setting | Default |
| --- | --- | --- |
| messages waiting for one recipient (claimed ones count) | `max_per_agent` | 200 |
| messages one sender may have waiting for one recipient | `max_per_sender_per_agent` | 20 |
| store attempts one sender may make in a fixed one-hour window | `max_per_sender_per_hour` | 60 |
| text, in UTF-8 bytes | `max_message_bytes` | 2048 (a viewer sends at most 1024; the headroom is a notice's `Subject|Message`; at most 65535, what the text column holds) |
| decoded bucket, in bytes | `max_bucket_bytes` | 2048 |
| a claim's lease | `claim_lease_seconds` | 120 |
| hand-overs (claims) before a message is no longer claimed | `max_attempts` | 3 |
| messages in one claim | `claim_batch` | 100 |
| each statement | `command_timeout_seconds` | 10 |

The hourly window is fixed (`UNIX_TIMESTAMP() DIV 3600`), so a burst at the edge of an hour can be double: 60 at the end of one window and 60 at the start of the next. The rate is
a table, not a count of rows, because rows are deleted on delivery and a count would forget a sender who sends, is delivered, and sends again. Every key is in
[docs/configuration.md](../configuration.md) and the sample `bin/offlinemessages.sample.toml`.

## Escaping

The service speaks JSON and builds no XML. **Text is stored as it was sent**; escaping is the serialiser's job on the way out. A bare `&`, `<`, `>`, quotes, a literal `&amp;`
or `&lt;`, newlines, CR LF, tabs and an emoji go in and come out unchanged (`EveryCharacterClassRoundTripsAndOnlyTheControlCharacterGoes`). On the way in, the control
characters U+0000 to U+0008, U+000B, U+000C, U+000E to U+001F and U+007F are removed from `message` and `fromAgentName` (tab, line feed and carriage return stay) and a surrogate
with no partner (an unpaired escape such as `\ud800`) is replaced by U+FFFD, so one resident's odd message is stored, not refused. One message that cannot be written
out never fails the others in a claim (see `claim`). The tables are `utf8mb4` and the connection is MySqlConnector's (`utf8mb4`), so an emoji is kept whole.

## Delivery, in plain words

The service hands a message over **at least once**. *Delivered* means *handed to the viewer's reliable circuit*; the service cannot see further than the region
that acknowledges. So:

- a region that crashes, or drops the batch, **before** it acknowledges loses nothing: the lease lapses (120 seconds) and the next login claims the rows again;
- a region that dies **between** handing a message over and acknowledging it causes a **repeat** at the next login (the honest, bounded cost of at-least-once);
- a viewer that drops in the seconds after the region acknowledged can still lose a message that was acknowledged: the region and the viewer are not one transaction.

Messages come back in `id` order **within one claim**. The id is assigned when the row is inserted, so two senders' messages for one recipient have no defined order between them (one sender's are ordered). A message that
was released, or whose lease lapsed, comes back with a later claim, after the messages that were claimed after it. Rows the toolkit wrote get their ids in an unspecified order when the table is
upgraded, so order holds for rows the service writes, not for rows it finds.

## The region's side

`OfflineMessageModule` (a region module) speaks this protocol when `[Messaging] OfflineMessageService` (the base address, or the balancer's) and `OfflineMessageToken` are set; `OfflineMessageURL` keeps the website toolkit's XML
protocol, and **setting both is a conflict** (the module does not run and the log names both keys; neither set is off, with a warning that names both). What the region does, and what it must:

- **A store is one call, in the background, never retried** (the sender's thread does not wait for it): the region applies the allow-list first, calls `store`, and tells the sender "Message saved.", "Message not saved: their mailbox
  is full.", "...too many messages sent, try later." or "Message not saved". A failed call is one warning with the agent id and the exception's type, never the address or the token.
- **Nothing is claimed before the agent is a root agent.** At login the module waits (no thread held) for the avatar to become a root agent in one of its scenes, for the client to close (then it claims nothing), or for
  `OfflineMessageRootWaitSeconds` (60; then it claims nothing and says so). It then claims, hands each message to the scene's event manager **in order**, collects the ids it handed over and the ids whose handler threw, and calls `ack`
  with `delivered` and `failed`. It **claims again until a claim adds no message it has not already handed over at this login** (a mailbox can hold more than `claim_batch`; a message that comes back after a failure is released, not
  delivered twice), at most 20 claims, and **once more after 30 seconds** for a message stored while the first pass ran. A failed `ack` is one warning: the rows keep their lease and come back at the next login.
- The legacy path gets the same wait (the page deletes what it returns), a 15-second timeout, and a log line that the page may have deleted the queue when it cannot read a reply.

## Trust model

**One token opens every mailbox.** `claim` and `ack` take any `agentId`: nothing ties the caller to a login. A caller with the token (a region, a leaked token, a compromised region) can read any resident's waiting
messages (account ids are semi-public), delete them with an `ack`, or claim them and sit on them: a claim holds the rows for `claim_lease_seconds` (120) and can be repeated, but **each claim counts an attempt**, so
the rows run out of attempts after `max_attempts` claims instead of being held for ever. There is **no per-region scoping**, and none is cheap to add: the service cannot know which region an agent is in, and a
per-region token would need a map of agents to regions that is state of its own. That is ADR 0033's accepted position ("a leak of one token opens one service"). So: **the token is as sensitive as the database credential**
(it is worth as much as read and write access to every resident's waiting messages), the port is internal and never published, and the token is rotated with `token_previous` ([docs/service-host.md](../service-host.md),
"Rotating the token") without a gap. `stats` is counts only; `store` tells a token holder whether an id is an account (`unknown_recipient`), which a region already knows.

## Timeouts, retries and `store`

`store` is **not idempotent**: it has no key, and a store that completes after its caller gave up writes the row. The region's timeout (5 seconds by default) is shorter than the service's statement timeout (10), so a
slow database can leave a row stored while the sender is told "not saved". **A caller must not retry a `store`** (it would write the message twice); an unsent store is the sender's message lost, never a duplicate. A `claim`
whose reply is lost leaves the rows leased for 120 seconds and costs an attempt: no loss, a late delivery. `ack` is safe to repeat: the second one deletes nothing.

## Several copies

Run as many copies as the load needs, behind a balancer that keeps no affinity (ADR 0032). The state is the rows; nothing is held in memory per agent or per call.

- **A claim is one atomic `UPDATE`** (`UPDATE offlines SET claimId = ?, claimUntil = UNIX_TIMESTAMP() + ? WHERE toAgentId = ? AND ... ORDER BY id LIMIT ?`), so two copies never hand
  one row to two regions. InnoDB's secondary index entries end with the primary key, so `IDX_toAgentId` is already in `(toAgentId, id)` order: the claim scans it with no
  filesort and two copies lock rows in the same order (`EXPLAIN` is a test; 50 concurrent claims for one agent through two real copies, 100 messages, hand out every message exactly once and
  none of them fails). A deadlock (MySQL error 1213), should one occur in a claim, an acknowledgement or a purge, is retried up to eight times.
- **The caps are a bound, not a lock.** A store counts what is waiting for the recipient (and how much of it is this sender's; reads that take no locks) and then inserts. So a cap can be
  **exceeded by at most the number of stores for that recipient that are in flight at the same moment** (the cap plus the others in flight, less the one that saw it full): with a cap of 200 and
  ten stores colliding, a mailbox can reach 209. *Measured* (`TwoCopiesStoringAtOnceAgainstACapOfTenKeepToTheBoundTheDocsState`, two real copies): 100 stores in ten waves of ten for a cap of 10 left
  between 10 and 19 rows, every store answered 200. The strict form, one `INSERT ... SELECT ... WHERE` the counts are under the caps, was tried first: InnoDB's shared locks on the rows its subqueries read make
  concurrent stores for one recipient deadlock (error 1213), and a burst of 100 at once ran the bounded retry out and answered `503` to the senders who lost, so the service stores with a plain `INSERT` (a lock
  on the new row only) and accepts the small overshoot. No lock of the service's own (a named lock, a `SELECT ... FOR UPDATE` on the user's row) is added. The sender's hourly counter is exact (one upsert).
- **The purge is idempotent and runs on every copy.** Each batch (`DELETE ... ORDER BY expiresAt, id LIMIT 500`) walks `IDX_expiresAt` in order, so copies lock the same rows in the same
  order: the second takes the next rows or finds them gone, never an error. Every read already ignores an expired row, so correctness never depends on the purge having run.
- **The purge of the toolkit's own rows has a cost to know.** A row the toolkit wrote has no `expiresAt`, and there is no index on `messageTimestamp`, so each batch of its purge scans every such row (and locks what it scans). Measured
  by the review: 100,000 expired toolkit rows are purged in 200 batches, **22.7 seconds in total, about 110 ms a batch**, and claims for those agents wait that long; a few thousand rows is a few milliseconds. It is a once-only
  cost for a grid that migrates a large backlog. The batches stay small (500) so the locks stay short; no index is added for it.
- **Every comparison of time is the database's** (`UNIX_TIMESTAMP()`): copies need no synchronised clocks.
- **The per-sender rate counter is a MySQL row**, upserted in one statement, not memory.
- **No cache and no per-agent state in memory.** The service is reached only by regions through a configured base URL (a balancer is fine); no viewer URL is involved.
- **SIGTERM turns readiness to 503 first**, then the drain window (`shutdown_drain_seconds`) the balancer needs to notice, then the stop (ADR 0028, ADR 0032 point 6).
- The shared store of brief 34 is **not** needed.

## The website toolkit's offline page

The page shares the table: its count, insert, select and delete name their columns and run unchanged against the upgraded table (a canary runs them verbatim). It does not
know claims or expiry: it returns **every** row of an agent whatever its age or lease and deletes them all, so never run it and the service against one table at the same
time.

**A row the service wrote is not safe for the page's reply.** The service stores text as it was sent, raw `<` and `&`. The page writes only `&lt;` for `<` when it stores, and builds its reply to the region by joining
strings with the stored text as it is, so a service row that contains a `<` (`<3`, `<b>`, a URL in angle brackets) makes the page's reply not well-formed XML: the region then gives up on the whole reply and the page
**deletes every row of that agent** (it deletes what it was asked for whether or not anything was delivered). A bare `&` does the same, as it does for the page's own rows. So **drain before moving back to the page**: let
every waiting message be delivered or expire before the regions are pointed at the page again (the coexistence guide, `toolkit-coexistence.md`, has the section). The grids' rows a person must move back with can be
converted once with `UPDATE offlines SET offlineMessage = REPLACE(REPLACE(offlineMessage, '&', '&amp;'), '<', '&lt;') WHERE expiresAt IS NOT NULL` (the page's own text form: `&amp;` reads back as `&` for the region and `&lt;` as `<`),
run once with the service stopped; that is an operator's choice and nothing runs it. Moving between them, and what the guarantees belong to, is the coexistence guide (`docs/offline-messages/toolkit-coexistence.md`, written with the region side). The service does
not speak the page's XML protocol.
