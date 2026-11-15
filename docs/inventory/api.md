# The inventory service's HTTP interface

The inventory service (`Halcyon.InventoryServer`, ADR inventory/0002) serves the viewer's inventory capabilities and is
told by each region which capability belongs to which agent. This page is the contract (AGENTS.md rule 5; ADR 0029
point 5). The region side is `OpenSim/Region/CoreModules/Capabilities/InventoryServiceModule.cs`; the server is
`OpenSim/Grid/InventoryServer/` (`ControlEndpoints.cs`, `ViewerEndpoints.cs`); the tests that pin it are in
`tests/Halcyon.InventoryServer.Tests/` and, end to end through a region, `tests/Halcyon.ViewerTests/`.

The service listens on two ports:

| Port | Default | Serves | Who reaches it |
| --- | --- | --- | --- |
| viewer | 8004 | capability URLs only | viewers (publish this one) |
| internal | 8005 | the control routes and `/health/live`, `/health/startup`, `/health/ready` (ADR 0028) | the regions, probes (never publish it: the control routes carry the token) |

A *capability ID* (cap) is a UUID. The region makes one per agent per circuit and hands the viewer every URL below with it.

## Control routes (internal port), protocol version 1

All are GET. The token is `[InventoryServer] token` in `inventoryserver.toml`, the same as `[InventoryService] token` in each
region's `Halcyon.toml`, compared exactly. The service never logs a control path.

| Route | Does | Answers |
| --- | --- | --- |
| `/CAPS/INV/TEST` | nothing | `200`, the text `OK 1` (the protocol version) |
| `/CAPS/INV/ADDCAP/{token}/{cap}/{agent}/{secure session}` | registers the capability for the agent, or renews it | `200`, also when already registered; `400` for a wrong token, a piece that is not a UUID, or a zero cap or agent |
| `/CAPS/INV/REMCAP/{token}/{cap}` | removes it | `200`, also when not registered; `400` for a wrong token or a cap that is not a UUID |

A registration lives for a **lease** (`lease_seconds`, 180 by default) from its last `ADDCAP`. The region sends `ADDCAP` again
for each live capability every 60 seconds, so a restarted service has its registrations back within a minute and a crashed
region's capabilities stop within the lease. Registrations are kept in memory only. A renewal for the same agent and session
keeps what the service remembers for the capability; one naming another agent or session replaces it.

An incompatible change adds a route and keeps this one for a release; `TEST` says which version a service speaks.

### The region's side

`[InventoryService]` in `Halcyon.toml`:

| Key | Meaning |
| --- | --- |
| `public_url` | The service's viewer port as viewers reach it, for example `http://inventory.example.org:8004`. Capability URLs are built on it. |
| `control_urls` | The internal port of every copy of the service, a TOML array or a comma-separated text, for example `["http://10.0.0.5:8005"]`. Every control call goes to each. |
| `token` | The shared token. |

The region queues the calls and sends them from one background thread, each with a 5-second timeout and never while it holds a
lock. A copy that failed is skipped for 30 seconds; the next renewal catches up. A queued renewal for a capability removed in the
meantime is dropped, so a renewal cannot bring a removed capability back. A region without the section, or with any key empty,
offers no inventory capabilities and says so at start-up.

## Capability URLs (viewer port)

`{public_url}/CAPS/INV/{cap}/{name}`. Every request acts as the capability's agent; an unknown, removed or expired capability
is `404`.

| Name | Method | Body and answer |
| --- | --- | --- |
| `FetchInventoryDescendents2`, `FetchLibDescendents2` | POST | LLSD, as the region served them before the move (`folders`: `folder_id`, `owner_id`, `fetch_folders`, `fetch_items`); a zero `folder_id` is the agent's root; library folders are answered from the library |
| `FetchInventory2` | POST | LLSD `items`: `item_id`; the reply's `agent_id` is the capability's agent |
| `FetchLib2` | POST | LLSD `items`: `item_id`, answered from the library |
| `InventoryAPIv3`, `LibraryAPIv3` | | not served yet: AISv3 is the next step (ADR inventory/0002 point 2). The region does not hand out their URLs until it is |

Answers are `200` with `application/llsd+xml` and **no UTF-8 byte-order mark** (the region's `FetchInventoryDescendents2` sent
one; viewers read through it, LibreMetaverse does not). That is the one difference from the region. Each capability runs at
most two fetches at once; a fetch that waits more than 60 seconds for its turn is answered `504`, and one that throws `500`, as
in the region. A folder or item that failed five times recently is not tried again for a while (15 minutes for a folder, which
is then answered as an empty folder named `[unable to load folder]`; 5 minutes for an item, which is left out), as in the region.
