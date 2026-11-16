# Running several copies of the inventory service

The inventory service (`Halcyon.InventoryServer`) meets ADR 0032, the principle that every grid-side service other than a region runs as several instances behind a load balancer and the grid behaves the same: **`scaling: per-instance with fan-out`**. This page is what an operator needs to run two or more copies, the bounds the service promises, and what was found and changed to make that true (ADR inventory/0003 records the decisions; [../scaling.md](../scaling.md) is the audit of every service).

One copy is still enough for most grids, and the default Compose grid runs one.

## What a copy holds, and what happens with two

| State | Per copy? | With two copies behind a balancer |
| --- | --- | --- |
| Inventory, folder versions | No: MySQL | Both write the same tables as the regions and the user server; a version changes only by an increment in SQL in the same transaction as the change it records (inventory/0002 point 8). Tested with two real processes. |
| Capability registrations (cap, agent, secure session, lease) | **Yes**, in memory | A capability exists on the copies a region told. The region sends every `ADDCAP` and `REMCAP` to **every** copy listed in `control_urls`, renews them every 60 seconds, and sends a new or restarted copy every live registration at once (below). |
| Fetch failure counts (the four moved fetch capabilities) | Yes, per capability | A folder that failed to load five times through one copy is answered as an empty "[unable to load folder]" by that copy for up to **15 minutes**, an item for **5 minutes**; another copy answers from the store. Unchanged from the region (inventory/0002 point 2). |
| The two-at-a-time fetch limit per capability | Yes | A capability can have two fetches running on each copy. |
| The library tree | Yes, read-only | Built from the same files, so the same folder and item IDs everywhere. Nothing stale. |
| Caches of folders, items or versions | **None** | Every fetch and every AISv3 answer is read from the store. |
| Background jobs | One timer per copy | The sweep that forgets expired registrations: it only touches the copy's own memory. |

## The bounds

These are what the service promises with any number of copies and a balancer with no affinity, and what `tests/Halcyon.IntegrationTests/InventoryScaleTests.cs` holds it to:

- **A version only goes up**, by one for each folder an operation changes, whichever copy, or a region, made the change. The versions the answers report are all different, and they are exactly the versions the folder went through.
- **A fetch that starts after a write was answered shows that write**, on either copy: its folder version is at least the version the write reported.
- **One viewer's fetches never see a folder's version go down**, whichever copy answers.
- **A moved item is moved.** Two writers moving items or folders between the same two folders in opposite directions can deadlock in MySQL; the storage runs the whole write again, and no move is lost (it used to be lost while the storage reported it done, see below).
- **A capability that was registered works on a new or restarted copy within 10 seconds of the copy becoming reachable**, and within 30 seconds plus one probe after a copy that was down answers again. Until then the copy answers `404` for a capability it has not been told. The viewer's background fetch retries (inventory/0002 point 5), and the overlay's balancer sends a new copy few requests at first.
- **A copy that is stopped drains**: with `shutdown_drain_seconds` it turns readiness to `503` at once and keeps serving for that long before it stops, so the balancer has taken it out of the rotation before it closes its listeners.
- **The accepted exception:** checking a folder rule and writing are not atomic, across writers as within one (inventory/0002 point 8.7). Two writers can both pass the check for two moves that are a cycle together, or for two creates of the same name. The window is a few milliseconds and was there with one region and one service; more writers make it a little more likely.

## What to configure

On each copy (`inventoryserver.toml`, or `HALCYON__INVENTORYSERVER__*`):

- the same `token`, `inventory_connection_string` and `core_connection_string` on every copy (the same database);
- `shutdown_drain_seconds`: a few seconds more than the balancer's poll interval (0 by default: right for one copy);
- ports: each copy on its own host or its own network namespace (they use 8004 and 8005 by default).

On each region (`[InventoryService]` in `Halcyon.toml`):

- `public_url`: the **balancer's** address, which viewers are given;
- `control_urls`: the internal port (8005) of **every** copy, comma-separated or a TOML array, **not** the balancer: a control call must reach each copy and not one of them;
- `token`: the same.

A list is configuration and nothing is discovered (AGENTS.md rule 1), so adding a copy means adding it to every region's list and restarting the regions. (An owner question below.)

On the balancer:

- send each request to the copies in turn or to the one with the fewest connections, **with no affinity** (the service needs none and nothing may depend on it);
- the health check is `GET /health/ready` on each copy's **internal** port, `200` meaning in the rotation (ADR 0028; it looks at nothing outside the copy);
- wait at least 190 seconds for an answer (the viewer waits 180; a fetch can be 25 MB);
- never publish the internal port.

## The overlay

`deploy/compose/compose.inventory-scale.yaml` runs two copies behind HAProxy 3.4 on top of the test grid (docs/containers.md describes how to use it and what it changes). The image of the service is unchanged; the overlay gives each copy a container, and so a network namespace, of its own.

```sh
docker compose -f deploy/compose/compose.yaml -f deploy/compose/compose.inventory-scale.yaml up --wait
```

`tests/Halcyon.ContainerTests/InventoryScaleComposeTests.cs` brings up MySQL, the two copies and the balancer under a project name of its own and a shifted port, and checks that both copies answer through the balancer, that a stopped copy leaves the rotation without a failed request, and that it drains. `tests/Halcyon.ViewerTests` runs every inventory test of the headless-viewer suite through a round-robin proxy in front of two copies.

## What was found and changed

Found by reading the code and by running two copies against one MySQL (details in [../scaling.md](../scaling.md)):

1. **A deadlock lost an update and reported success.** `MySQLSimpleDB` retried a statement that lost a deadlock, but MySQL had already rolled back the whole transaction, so the retry ran outside it: the version increments were committed and the move was not done, and the storage reported it done. Two writers moving between the same two folders in opposite directions lost between 1 and 6 of 80 item moves, and 6 of 50 folder moves, within a second. Now a deadlock inside a transaction is thrown and `Write` runs the whole write again (`MysqlStorageImpl.Write`, `MySQLSimpleDB`), and the folders a write raises are raised in ascending ID order so that two such writers queue instead of deadlocking (the rerun alone lost all 8 attempts once in a full test run). This was true with one region and one service as well; two copies and a region made it likely. The two other callers of `BeginTransaction` in the user data layer (the attachment lists) now fail with the exception instead of half-applying; they do not retry, and are listed in [../scaling.md](../scaling.md).
2. **A new or restarted copy answered `404` until the next renewal.** The region now probes each copy every 10 seconds and sends every live registration to a copy that restarted (it names itself in `X-Halcyon-Instance` on every answer) or came back after failing.
3. **One slow copy delayed every copy.** The registrar had one queue and one thread for all copies; each copy now has its own.
4. **A stopped copy refused connections at once.** `shutdown_drain_seconds`.

## For the owner

Two things were not changed because they change a decision in ADR inventory/0002:

1. **The registrations in MySQL** (a table with the capability, the agent, the secure session and a lease). It would remove the 10-second bound and the need to list every copy in every region, and would let a balancer send a request to any copy from the first moment. It changes point 6 ("kept in memory") and adds a table. The protocol would not change.
2. **The fetch failure counts.** Dropping them (a failed fetch is an error answer, always) makes every answer come from the store and removes the one place where one copy can say "empty" and another not. It changes point 2 ("unchanged in behaviour"). They exist because the region had them.

And one decision of the kind rule 1 invites: `control_urls` could name one host that resolves to every copy (Docker's service name with `--scale`, Kubernetes' headless service), and the region would expand it at each probe. That is a name lookup of a configured name and not discovery; it is not built because it is the owner's call whether it counts.
