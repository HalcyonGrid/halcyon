# The built-in offline message service and the website toolkit's offline page

A grid that runs the website toolkit has had offline messages from the toolkit's offline page (`offline.aspx`) since before Halcyon had a service of its own. Both keep their messages in
the same table, `offlines`, so a grid can **move from the page to the built-in service, and back**, by changing settings and running one upgrade. This guide says how, what the upgrade does to the table, and what
the two do and do not promise. The protocol of the built-in service is [api.md](api.md); the reasons are [ADR offline-messages/0001](adr/0001-offline-messages-service-and-storage.md) and ADR 0033.

Read this first, because it is the one thing that goes wrong:

> **Never run the page and the service against the same table at the same time, and never hand a message the service wrote to the page without draining first.** The page ignores claims and expiry, returns **every**
> row of an agent whatever its age or whether a region is in the middle of delivering it, and then deletes every one of them. The service writes text the way the page cannot read it back (below).

## Which one a region uses

A region (`Halcyon.toml`, `[Messaging]`) uses exactly one of two settings, and the module refuses to run with both. (**The instant-message bridge and the built-in service are exclusive on a grid**: a grid with the bridge points `OfflineMessageURL` at the bridge and runs no built-in service, see "The instant-message bridge" below.)

| Setting | Means |
| --- | --- |
| `OfflineMessageService` (with `OfflineMessageToken`) | the built-in service: JSON `store`, `claim` and `ack`, delivery acknowledged |
| `OfflineMessageURL` | the toolkit's page and its XML protocol (`<url>/SaveMessage/`, `<url>/RetrieveMessages/`), kept as it was |

`bin/Halcyon.sample.toml` sets `OfflineMessageService = "http://127.0.0.1:8008"`, so a grid built from the sample and the Compose files has offline messages with nobody typing a URL. **A grid that keeps the page and
layers its own `Halcyon.toml` over the sample therefore has both keys**: the module does not run and the log says, once, that the two keys conflict. Put `OfflineMessageService = ""` in your own file next to your
`OfflineMessageURL`. With neither key set the module stays off and logs one warning that names both. Every key is in [configuration.md](../configuration.md), the `[Messaging]` table.

## Moving from the page to the service

Nothing is lost on this direction. The page's rows are served as they are.

1. **Back up the core database and stop the grid.** The next step rebuilds `offlines` once and writes to it wait while it does (reads continue); on a table of a few thousand rows that is seconds.
2. **Upgrade the database:** `hc-database --upgrade --type core --host H --user U --password P --schema NAME` ([database.md](../database.md); the script is core upgrade 6, `offline-messages`, and it is safe to run twice).
3. **Start the service** (`halcyon-offlinemessages`, `Halcyon.OfflineMessages`: [containers.md](../containers.md), [configuration.md](../configuration.md), `bin/offlinemessages.sample.toml`). It needs a token (from the
   environment or a file, never the settings file) and the core database's connection string, and nothing else. It listens on 8008, internal: **never publish it**. `grid init` writes both secrets and the service's
   place in the Compose files or the units.
4. **Point the regions at it:** `[Messaging] OfflineMessageService = "http://<service or its balancer>:8008"`, `OfflineMessageToken` the same secret as the service's `token` (set it in the environment,
   `HALCYON__MESSAGING__OFFLINEMESSAGETOKEN`), and **remove `OfflineMessageURL`** (or set it empty). Restart the regions.
5. **Stop sending traffic to the page.** It need not be removed, but nothing should call it: a region still pointed at it would store into, and delete from, the table the service now claims.

**What happens to the rows the page left.** Each is served at the agent's next login, claimed and then acknowledged, in the order of the ids the upgrade gave them (**an unspecified order** among the page's own rows: the page
had no order, so there is none to keep). The page had no time to live, so a row it wrote **expires at its own `messageTimestamp` plus `ttl_days_system`** (90 days): a queued message older than that is not delivered and is
removed by the service's purge (the first pass is one `purge_interval_seconds` after start-up). If you want old rows delivered, raise `ttl_days_system` before the first start; if you want them gone, nothing more is needed.
A page row with an id that is not a UUID or a bucket that is not base64 is skipped, logged by its row id and left to expire; a row of a dialog the service never hands out (a teleport lure the old region stored, typing) is never claimed and is left to expire. Neither ever holds back the others.
The page wrote `<` as `&lt;`; the service turns that back for the rows the page wrote (and only those), so they read as typed. A bare `&` in a row the page stored is just text to the service: **it is delivered**, not a hazard.

What changes for a resident: the sender is told the message was saved, full ("their mailbox is full"), rate limited or not saved; messages arrive in order; each is deleted only after the region says it handed it over; an emoji is kept
whole. What goes away: **the email of offline messages** (`userpreferences.recv_ims_via_email` stays in the database and nothing honours it; the instant-message bridge, [in-world-messaging.md](../in-world-messaging.md), is the replacement).

**If the grid used `OfflineMessageURLCompat = "toolkit"`** (below), the page's rows hold `&amp;` where the resident typed `&`. The service reads a row as written, so those rows would show `&amp;`. Once, with the grid stopped:
`UPDATE offlines SET offlineMessage = REPLACE(offlineMessage, '&amp;', '&') WHERE expiresAt IS NULL` (a literal `&amp;` a resident typed was stored as `&amp;amp;` and comes out as `&amp;`, correct). Skip it and the cost is a few
messages that read `&amp;` once.

### What the upgrade does to the table

Core upgrade 6 only adds and widens. The fifteen columns the page names keep their names, types and positions; nothing is read, rewritten or removed.

| Change | For |
| --- | --- |
| `id bigint unsigned AUTO_INCREMENT`, the primary key, after the last column (the table had none) | the order the service delivers in, and the handle an acknowledgement uses |
| `expiresAt int unsigned NULL`, indexed | a time to live per message; **NULL on a row the page wrote**, read as `messageTimestamp` plus `ttl_days_system` |
| `claimId char(36) NULL`, `claimUntil int unsigned NULL`, `attempts tinyint unsigned NOT NULL DEFAULT 0` | the lease that makes delivery acknowledged, and the count of hand-overs |
| `fromAgentName` from `varchar(36)` to `varchar(64)`, `utf8mb4` | a full name fits (the page's width cut it) |
| a new table `offlinesenderrate` | one row per sender per hour, for the service's rate limit; empty at first, purged after two hours |

The page's four statements, **the count behind its cap, the insert naming fifteen columns, the select naming the same fifteen, and the delete of an agent's rows**, run unchanged against the upgraded table. That is a canary
(`OfflineMessagesTests` in `tests/Halcyon.IntegrationTests/OperatorTooling/`, which runs them verbatim over rows both writers made, and `SchemaContractTests`: the one deliberate change to the schema contract is the wider
`fromAgentName`). The page's own connection says `utf8`, three bytes a character: it reads a row with an emoji as `?` and its own insert of an emoji is refused or cut, exactly as before; neither is new.

## Moving back from the service to the page: drain first

The direction above loses nothing. This one can, because **the service stores text the page cannot read back**.

The service stores a message as it was sent: a raw `<`, `>`, `&`, quotes. The page stores `<` as `&lt;` and builds its reply to a region by joining strings, writing the stored text into the XML as it is. So a row the service
wrote that holds a `<` (`<3`, `<b>`, a link in angle brackets) or a bare `&` makes the page's reply **not well-formed XML**. The region then cannot read the reply at all, and the page, which deletes the agent's rows *after*
writing the reply whether or not anything was read, **deletes every waiting message of that agent**, not only the one with the `&`. The log line on a region that finds this is "The offline message reply for ... could not
be read as XML (a bare '&' in a message does that): the page may have deleted the agent's queue".

So, before the regions are pointed at `OfflineMessageURL` again:

1. **Stop new messages going to the service:** remove `OfflineMessageService` from every region's `[Messaging]` and restart them (or stop the service). Nothing new is stored.
2. **Drain.** Let every waiting message be delivered (agents log in), or let it expire (30 days a plain message, 90 a friend or inventory offer, group invitation or notice, 7 a message from an object), or delete what you decide to
   lose. What is left: `SELECT COUNT(*) FROM offlines WHERE expiresAt IS NOT NULL` counts the service's rows; with the token and a route to port 8008, `GET /offline/v1/stats` says `stored`, `claimed`, `expired` and
   `exhausted` ([api.md](api.md)). While the service is stopped nothing purges, so **rows past their expiry or out of attempts stay, and the page would hand them to a viewer** as if they were new: delete the expired ones
   yourself (`DELETE FROM offlines WHERE expiresAt IS NOT NULL AND expiresAt <= UNIX_TIMESTAMP()`) and decide about the exhausted ones (`attempts` at `max_attempts`, which the service stopped handing out) before the page runs.
3. If a message must cross with rows waiting, convert the text once, **with the service stopped and no region on the page yet**:
   `UPDATE offlines SET offlineMessage = REPLACE(REPLACE(offlineMessage, '&', '&amp;'), '<', '&lt;') WHERE expiresAt IS NOT NULL`. That is the page's own text form (`&amp;` reads back as `&` and `&lt;` as `<` for the
   region). Run it **once**: a second run turns `&amp;` into `&amp;amp;`. The statement is tested against a real MySQL; nothing in Halcyon runs it for you.
4. Only then point the regions at the page. Rows the service wrote with an emoji reach the page's `utf8` connection as `?`.
5. **A backlog over 50 blocks the page.** Its cap is 51 rows an agent, counting every row of the agent, the service's included; over it the page writes no reply at all and the region reads that as a failed save. A mailbox the
   service let grow to 200 stores nothing new on the page until it is delivered.

If you skip the drain you get the page's behaviour on the service's rows: some delivered, some read as `?`, and for any agent with a `<` or `&` in a waiting message, all of them gone.

## What guarantees belong to whom

These belong to **the built-in service**, not to the page, and a grid on the page has none of them:

| | The service | The page |
| --- | --- | --- |
| Delivery acknowledged | claimed, then deleted only when the region says it handed the message over; a region that dies loses nothing, a repeat at worst | everything it returns is deleted whether or not it was delivered |
| The region's twelve-second path | the region claims nothing until the avatar is a root agent | closed on the region side for both (the region now waits for the root agent before it fetches from the page too); the page still deletes what it returned if the region then fails to read it |
| Order | `id` order in a claim; one sender's messages in the order sent | none: the select has no `ORDER BY` |
| Expiry | per message, by the database's clock (30, 90, 7 days) | none: rows stay for ever |
| Limits | 200 a mailbox, 20 from one sender, 60 stores an hour from one sender, size limits, an allow-list of dialogs, a token | a cap of 51 rows an agent with **no reply at all** over it; no limit on anything else; **any caller who can reach it** |
| The ampersand | JSON in, JSON out; text kept as sent; no XML is built by joining strings | a bare `&` in one message makes the reply unreadable and the agent's queue is deleted |
| Emoji | kept whole (`utf8mb4` end to end) | the page's connection cannot carry one |
| Email of offline messages | not done (the bridge is the replacement) | done, when the resident asked |

How the service avoids the `&` loss: it never builds XML. Its replies are written by a serialiser, its claim reads a row and writes JSON, and the region builds the viewer's message from fields. A message that cannot be written
out (a row the page wrote that is not valid) is skipped and logged by its id, and cannot fail the others. See "Escaping" in [api.md](api.md).

### `OfflineMessageURLCompat`: for a grid that stays on the page

`[Messaging] OfflineMessageURLCompat = "toolkit"` is an opt-in, read only with `OfflineMessageURL`. It makes the region write `&` as `&amp;` in the message it posts to the page. The page stores that text and returns it unescaped
inside its XML, where `&amp;` is an escaped ampersand: the reply stays well-formed and the message reads back as `&`. It fixes the loss for an ordinary instant message with a `&` and for a group notice with a link.
What it costs: a service of your own behind `OfflineMessageURL` that stores text correctly would show a visible `&amp;`. It changes nothing for `<` (the page already handles that) or for any other character, and it is not needed
with the built-in service. The instant-message bridge does the same for its own `legacy` upstream without the setting.

Whatever the setting, the region's legacy calls have a 15-second timeout (they had none), and it waits for the avatar to be a root agent before it asks the page for anything.

## What the toolkit must not do

The page may share the table; the rest of the toolkit must treat it as the service's as well.

- **Do not run the page, or any code that reads and deletes `offlines` rows by agent, while the service is serving.** A claimed row is a delivery in progress; deleting it loses the message, and the service, which
  had handed it to a region, then has nothing to acknowledge.
- **Do not change the table's shape.** Do not drop or re-create it (if a toolkit setup script re-creates `offlines` from its own schema file, the service's columns are gone: run `hc-database --upgrade --type core` again
  before the service starts), and do not remove `id`, `expiresAt`, `claimId`, `claimUntil` or `attempts`. Name your columns: an `INSERT ... VALUES (...)` with no column list, or a read by position past the fifteenth column,
  breaks on the added columns (the page does neither).
- **Do not write `expiresAt`, `claimId`, `claimUntil` or `attempts`**, and do not depend on the order of rows or on `id`.
- **Do not read the service's rows as the page's.** A row with `expiresAt` set is the service's: its text is raw, not the page's `&lt;` form (see "Moving back").
- **Do not call the service's port from outside the grid**, or hold its token anywhere but where the regions and the service do. The token opens every resident's waiting messages ([api.md](api.md), "Trust model").

## The instant-message bridge

The bridge ([in-world-messaging.md](../in-world-messaging.md)) is itself a legacy-protocol endpoint: a region with `OfflineMessageURL = "http://<bridge>:8011/offline-hook/<secret>"` talks to the bridge as it would to the page,
and the bridge decides what happens to an offline message it does not take for a phone. **The bridge and the built-in offline message service are exclusive on a grid** (ADR messaging/0001 Amendment 5): a grid runs one
or the other, never both, and the bridge never calls the service. With the bridge, `offline_upstream = "legacy"` is the page or a store of your own that speaks the legacy protocol (the bridge writes `&` as `&amp;` itself), `"none"`
stores nothing (an IM for a resident who is not logged in and has no linked phone is lost). The regions keep an empty `OfflineMessageService` (a region cannot use both). **To move from the bridge to the built-in service**, stop the bridge, set the regions'
`OfflineMessageURL` empty and `OfflineMessageService` to the service, and start the service; messages that were in the toolkit's page behind the bridge are moved as described under "Moving from the page to the service" above (a store of your own is yours to move). The bridge was never able to use the
service as its upstream in a release (a `service` mode existed on the development branch and was removed), and the rest of this guide does not apply to a grid with the bridge.

## At a glance

| You want | Do |
| --- | --- |
| to start using the built-in service on a toolkit grid | back up; stop; `hc-database --upgrade --type core`; start the service; regions: `OfflineMessageService`, `OfflineMessageToken`, no `OfflineMessageURL`; start |
| to keep the page and stay safe from the `&` loss | `OfflineMessageURLCompat = "toolkit"`; and `OfflineMessageService = ""` if your file sits over the sample |
| to go back to the page | remove `OfflineMessageService`; **drain**; delete expired and exhausted rows; convert once if rows must cross; point the regions at the page |
| to run both | you cannot: the module refuses both keys, and two stores on one table delete each other's messages |
