# Running several copies of the inventory service

The inventory service (`Halcyon.InventoryServer`) meets ADR 0032, the principle that every grid-side service other than a region runs as several instances behind a load balancer and the grid behaves the same: **`scaling: shared-state`**. Its capability registrations are in the grid's shared store (a Valkey or Garnet, [ADR 0034](../adr/0034-grid-shared-state-store.md)), behind a small cache per copy with a stated bound; until 2026-11-17 it was `per-instance with fan-out` (ADR inventory/0003 as first written, since amended). This page is what an operator needs to run two or more copies, the bounds the service promises, and what was found and changed to make that true (ADR inventory/0003 and ADR 0034 record the decisions; [../scaling.md](../scaling.md) is the audit of every service).

One copy is enough for most grids and needs no store: with no `[SharedStore]` the registrations are kept in the process. **A grid that runs more than one copy needs one Valkey or Garnet** ([configuration.md](../configuration.md#sharedstore)); the default Compose grid has a `valkey` service for the admin API's tokens and the inventory service uses it too.

## What a copy holds, and what happens with two

| State | Per copy? | With two copies behind a balancer |
| --- | --- | --- |
| Inventory, folder versions | No: MySQL | Both write the same tables as the regions and the user server; a version changes only by an increment in SQL in the same transaction as the change it records (inventory/0002 point 8). Tested with two real processes. |
| Capability registrations (cap, agent, secure session, lease) | **No: the shared store** (`halcyon:invreg:<cap>`, the lease as the key's lifetime). Each copy keeps a **cache** of what it read | Any copy takes any `ADDCAP` and `REMCAP` and every copy then serves the capability. The region sends to one URL (`control_url`) and renews every 60 seconds. A new or restarted copy needs nothing sent to it. The cache's bounds are below. With no `[SharedStore]` they are in the copy's memory: one copy only. |
| Fetch failure counts (the four moved fetch capabilities) | Yes, per capability | A folder that failed to load five times through one copy is answered as an empty "[unable to load folder]" by that copy for up to **15 minutes**, an item for **5 minutes**; another copy answers from the store. Unchanged from the region (inventory/0002 point 2). |
| The two-at-a-time fetch limit per capability | Yes | A capability can have two fetches running on each copy. |
| The library tree | Yes, read-only | Built from the same files, so the same folder and item IDs everywhere and the same folder versions (a hash of what a folder holds). Nothing stale. **Configure the library's name the same in the user server and the inventory server** (`LibraryName`): the name is in the root folder's hash, so a different name in one of them gives the root two versions, and a viewer refetches the root at every login (one extra fetch each time). |
| Caches of folders, items or versions | **None** | Every fetch and every AISv3 answer is read from the store. |
| Group membership (an item's group in AISv3) | **No: MySQL, never cached** | Read from `osgroupmembership` in the core database by one primary key lookup, only when an item update sets a group other than the stored one or the group-owned flag. Any copy answers the same, and a member who leaves is refused by the next call on every copy: **the staleness bound is none**. A lookup that cannot be made refuses that update with `503`. |
| Background jobs | One timer per copy | The sweep that forgets expired registrations of the in-memory store (one copy, no `[SharedStore]`): it only touches the copy's own memory. With the shared store the lease is the key's lifetime and no job runs. |

## The bounds

These are what the service promises with any number of copies and a balancer with no affinity, and what `tests/Halcyon.IntegrationTests/InventoryScaleTests.cs` holds it to:

- **A version only goes up**, by one for each folder an operation changes, whichever copy, or a region, made the change. The versions the answers report are all different, and they are exactly the versions the folder went through.
- **A fetch that starts after a write was answered shows that write**, on either copy: its folder version is at least the version the write reported.
- **One viewer's fetches never see a folder's version go down**, whichever copy answers.
- **A moved item is moved.** Two writers moving items or folders between the same two folders in opposite directions can deadlock in MySQL; the storage runs the whole write again, and no move is lost (it used to be lost while the storage reported it done, see below).
- **A registration made through any copy is honoured by every copy within 1 second.** A copy that never asked about the capability reads the store at once; one that had asked and been told "unknown" remembers that for 1 second. (Tested with a fake clock: 999 ms still unknown, 1000 ms known; and with two real processes.)
- **A removal through any copy is honoured by every copy within `registration_cache_seconds`** (5 by default, at most 30; 0 turns the cache off and every request reads the store): a copy keeps what it read for that long of its own monotonic time, so skew between clocks cannot lengthen it. The copy that took the `REMCAP` drops its own entry at once. This relaxes inventory/0002 point 5's "stops working at once" on the other copies by up to that many seconds; a `REMCAP` that is lost altogether is still ended by the 180-second lease, so the relaxation is small against an exposure the design already accepts. The cache holds at most 20,000 registrations and 2,000 "unknown" notes (the oldest is replaced), and a copy makes at most 500 first reads a second for capabilities it has not read (beyond that a request answers `503` with `Retry-After: 1` without touching the store), so a flood of random capability URLs costs the store a bounded load.
- **After an outage the region sends everything again within about 31 seconds**: a call that failed starts a 30-second skip in which the region's calls (a login's `ADDCAP` too) are dropped and remembered, and when it ends every live registration is sent at once. A `REMCAP` that is lost is ended by the 180-second lease, as before. Known and accepted: an `ADDCAP` that reaches the service after the `REMCAP` that followed it leaves a registration the lease ends within 180 seconds.
- **A new or restarted copy serves every registration at once**: it reads the store; nothing is sent to it, there is no probe and no re-sync (inventory/0003's 10-second bound is gone).
- **A member who leaves a group is refused by the next call, on every copy.** The service reads `osgroupmembership` (one primary key lookup) when, and only when, an item update sets a group or the group-owned flag, and caches nothing, so the staleness bound is none (ADR 0032 point 4). The cost is one indexed read on such an update and zero on any other. If the database cannot be read the update is `503` and nothing is stored; the check and the write are not atomic (a member who leaves in the milliseconds between them leaves an item shared to a group they left, which they can clear, and which a later update by them cannot re-set).
- **A store that comes back empty heals within 60 seconds**: each region sends every live capability again on its next renewal. Until a capability is renewed a copy whose cache has lapsed answers `404` for it and the viewer's background fetch retries (inventory/0002 point 5, "service restart", unchanged).
- **While the store is unreachable:** `/health/live`, `/startup` and `/ready` are unchanged (a store outage restarts nothing and takes no copy out of rotation, AGENTS.md rule 10). A **cached registration keeps working until the lease it was read with would have ended** (at most 180 seconds); after that moment, and for a capability the copy never read, the answer is **`503` with `Retry-After: 5`** (not `404`, which would say the capability is gone). `ADDCAP` and `REMCAP` answer `503`; nothing is written to a copy's own memory instead, which would be the old defect. The log carries **one warning per outage** and one line when it ends, never a capability, agent or session id. The headless viewer suite does not exercise a `503` on a fetch capability (H3 of brief 34 is untested against a real viewer); if one does not retry it, the answer for an unknown capability becomes `404` (one line, `StoreOutage.Unavailable`).
- **A copy that is stopped drains**: with `shutdown_drain_seconds` it turns readiness to `503` at once and keeps serving for that long before it stops, so the balancer has taken it out of the rotation before it closes its listeners.
- **The accepted exception:** checking a folder rule and writing are not atomic, across writers as within one (inventory/0002 point 8.7). Two writers can both pass the check for two moves that are a cycle together, or for two creates of the same name. The window is a few milliseconds and was there with one region and one service; more writers make it a little more likely.

## What to configure

On each copy (`inventoryserver.toml`, or `HALCYON__INVENTORYSERVER__*`):

- the same `token`, `inventory_connection_string` and `core_connection_string` on every copy (the same database; **the core string must reach `avatarattachments` and `osgroupmembership`**, where the regions keep attachment lists and group membership: with a separate inventory database and no core string, every AISv3 update that sets an item's group answers `503`; `SELECT` on those two tables is all the service needs of it), and the same **`[SharedStore] connection`** (or `connection_file`, or `HALCYON__SHAREDSTORE__CONNECTION`: a connection with a password only from the environment or the file) when there is more than one copy. The store must not evict (`maxmemory-policy noeviction`: a warning at start-up otherwise) and must be protected like the admin API's tokens (a password or an ACL, a private network, TLS across hosts): a registration holds a viewer's secure session id, a credential-grade value that is never logged. If the store loses everything, registrations heal within one renewal; [configuration.md](../configuration.md#sharedstore) says what each service loses;
- `registration_cache_seconds` (5 by default): the removal bound above;
- `shutdown_drain_seconds`: a few seconds more than the balancer's poll interval (0 by default: right for one copy);
- ports: each copy on its own host or its own network namespace (they use 8004 and 8005 by default).

On each region (`[InventoryService]` in `Halcyon.toml`):

- `public_url`: the **balancer's** address, which viewers are given;
- `control_url`: **one** URL (no user name, query or fragment; a path prefix is fine; use `https` off this machine, because the token travels in the path of every call), the internal port (8005) of a copy or the balancer's control front: any copy takes any call, so nothing lists the copies, adding a copy changes no region, and a region does not probe or re-send when one restarts (`control_urls`, the list of every copy, was never released and is removed);
- `token`: the same.

On the balancer:

- send each request to the copies in turn or to the one with the fewest connections, **with no affinity** (the service needs none and nothing may depend on it);
- the health check is `GET /health/ready` on each copy's **internal** port, `200` meaning in the rotation (ADR 0028; it looks at nothing outside the copy);
- wait at least 190 seconds for an answer (the viewer waits 180; a fetch can be 25 MB);
- never publish the internal port;
- optionally, front the control port too (the overlay's HAProxy has a second front on 8005, not published, which the regions' `control_url` names): the control routes carry the token, so it stays on a private network.

## The overlay

`deploy/compose/compose.inventory-scale.yaml` runs two copies behind HAProxy 3.4 on top of the test grid (docs/containers.md describes how to use it and what it changes). The image of the service is unchanged; the overlay gives each copy a container, and so a network namespace, of its own, points both at the grid's `valkey` service (`HALCYON__SHAREDSTORE__CONNECTION`, with a `service_healthy` dependency), gives the balancer a second, unpublished front on 8005 for the regions' control calls, and sets each region's `control_url` to `http://inventory-lb:8005`.

```sh
docker compose -f deploy/compose/compose.yaml -f deploy/compose/compose.inventory-scale.yaml up --wait
```

`tests/Halcyon.ContainerTests/InventoryScaleComposeTests.cs` brings up MySQL, Valkey, the two copies and the balancer under a project name of its own and a shifted port, and checks that both copies answer through the balancer, that a stopped copy leaves the rotation without a failed request, that it drains, and that a capability registered through the balancer's control front is answered by both copies, survives the store restarting and is restored by the next renewal when the store comes back empty. `tests/Halcyon.ViewerTests` runs every inventory test of the headless-viewer suite through a round-robin proxy in front of two copies that share one Valkey, the region sending to the first copy only, so every request that lands on the second proves the store; `InventoryScaleTests` (two real processes, one Valkey) restarts each copy, stops the store and starts it empty.

## What was found and changed

Found by reading the code and by running two copies against one MySQL (details in [../scaling.md](../scaling.md)):

1. **A deadlock lost an update and reported success.** `MySQLSimpleDB` retried a statement that lost a deadlock, but MySQL had already rolled back the whole transaction, so the retry ran outside it: the version increments were committed and the move was not done, and the storage reported it done. Two writers moving between the same two folders in opposite directions lost between 1 and 6 of 80 item moves, and 6 of 50 folder moves, within a second. Now a deadlock inside a transaction is thrown and `Write` runs the whole write again (`MysqlStorageImpl.Write`, `MySQLSimpleDB`), and the folders a write raises are raised in ascending ID order so that two such writers queue instead of deadlocking (the rerun alone lost all 8 attempts once in a full test run). This was true with one region and one service as well; two copies and a region made it likely. The two other callers of `BeginTransaction` in the user data layer (the attachment lists) now fail with the exception instead of half-applying; they do not retry, and are listed in [../scaling.md](../scaling.md). **After the eighth deadlocked attempt, and for any other failure, `Write` throws** `InventoryWriteFailedException` (handoff brief 36; [write-failures.md](write-failures.md)): it used to log and answer success. The attachment-list transactions are unchanged (they already threw).
2. **A new or restarted copy answered `404` until the next renewal.** *(Superseded, 2026-11-17: this was first fixed with a probe every 10 seconds and an `X-Halcyon-Instance` header; the registrations are now in the shared store, so a new or restarted copy needs nothing sent to it and the probe and the header are gone.)*
3. **One slow copy delayed every copy.** The registrar had one queue and one thread for all copies. *(Superseded, 2026-11-17: first fixed with a queue and a thread per copy; the region now sends to one URL, from one queue and one thread, and any copy takes any call.)*
4. **A stopped copy refused connections at once.** `shutdown_drain_seconds`.

## For the owner

1. **The fetch failure counts.** Dropping them (a failed fetch is an error answer, always) makes every answer come from the store and removes the one place where one copy can say "empty" and another not. It changes inventory/0002 point 2 ("unchanged in behaviour"). They exist because the region had them. Still open.
2. **Is `registration_cache_seconds` 5 right?** It is the longest a removal made through one copy goes unseen by another. Smaller costs the store more reads (one per capability per copy per interval under a busy fetch); 0 reads the store on every request.

The two questions of 2026-11-16 that this page used to carry (the registrations in MySQL, and `control_urls` naming one host that resolves to every copy) are answered by the shared store and `control_url` (ADR 0034, inventory/0003's amendment).
