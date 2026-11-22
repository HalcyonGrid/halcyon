# The inventory service's HTTP interface

The inventory service (`Halcyon.InventoryServer`, ADR inventory/0002) serves the viewer's inventory capabilities and is
told by each region which capability belongs to which agent. This page is the contract (AGENTS.md rule 5; ADR 0029
point 5). The region side is `src/Halcyon.Region/CoreModules/Capabilities/InventoryServiceModule.cs`; the server is
`src/Halcyon.InventoryServer/` (`ControlEndpoints.cs`, `ViewerEndpoints.cs`); the tests that pin it are in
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

A registration lives for a **lease** (`lease_seconds`, 180 by default) from its last `ADDCAP`. It is kept in the grid's shared store
(`halcyon:invreg:{cap}`, ADR 0034), not in the copy that took the call, so **any copy takes any call** and every copy then serves the
capability: a registration written through one copy is honoured by the others within a second, and a removal within
`registration_cache_seconds` (5 by default; [scaling.md](scaling.md) has the bounds). The region sends `ADDCAP` again for each live
capability every 60 seconds, so a store that comes back empty has its registrations back within a minute and a crashed region's
capabilities stop within the lease. A renewal for the same agent and session keeps what a copy remembers for the capability; one
naming another agent or session replaces it. With no `[SharedStore]` configured the registrations are kept in the process's memory
(one copy only). While the store is unreachable, `ADDCAP` and `REMCAP` answer `503` with `Retry-After: 5`; the region's next renewal
repairs what was missed.

The answers carry no header that names the process: the region neither probes the service nor re-sends registrations when a copy
restarts (ADR 0034; ADR inventory/0003's `X-Halcyon-Instance` is removed). `TEST` is kept for operators.

An incompatible change adds a route and keeps this one for a release; `TEST` says which version a service speaks.

### The region's side

`[InventoryService]` in `Halcyon.toml`:

| Key | Meaning |
| --- | --- |
| `public_url` | The service's viewer port as viewers reach it, for example `http://inventory.example.org:8004`. Capability URLs are built on it. |
| `control_url` | **One** URL: a copy's internal port, or a balancer's internal address, for example `http://10.0.0.5:8005`. The registrations are in the shared store, so any copy takes any call. `control_urls` (a list of every copy) is removed; a region that still sets it logs one warning and offers no inventory capabilities. |
| `token` | The shared token. |

The region queues the calls and sends them from one background thread, each with a 5-second timeout and never while it holds a
lock. A service that failed is skipped for 30 seconds, and every call that arrives meanwhile (a login's `ADDCAP` too) is dropped but remembered: when the skip ends (checked every second), or at the next renewal if that comes first, every live registration is sent again, so a registration made during an outage works within about 31 seconds of the service answering. A dropped or failed `REMCAP` is not re-sent; the 180-second lease ends it. A queued renewal for a capability removed in the meantime is dropped, so a renewal cannot bring a removed capability
back. A region without the section, or with any key empty, offers no inventory capabilities and logs an error at start-up; since the UDP inventory fetch was retired (brief 19, [legacy-viewer-paths.md](../legacy-viewer-paths.md)) no viewer can then read its inventory, and since the five UDP writers (`UpdateInventoryItem`, `UpdateInventoryFolder`, `RemoveInventoryItem`, `RemoveInventoryFolder`, `PurgeInventoryDescendents`) were retired none can update or delete it either: `PATCH`, `DELETE` and `DELETE .../children` below are the only way ([udp-writers-migration.md](udp-writers-migration.md)).

## Capability URLs (viewer port)

`{public_url}/CAPS/INV/{cap}/{name}`. Every request acts as the capability's agent; an unknown, removed or expired capability
is `404`.

| Name | Method | Body and answer |
| --- | --- | --- |
| `FetchInventoryDescendents2`, `FetchLibDescendents2` | POST | LLSD, as the region served them before the move (`folders`: `folder_id`, `owner_id`, `fetch_folders`, `fetch_items`); a zero `folder_id` is the agent's root; library folders are answered from the library, with their items, their subfolders (`categories`) and a `descendents` that counts both. A library folder's `version` (here, in the login skeleton and in AISv3) is made from the folder's own items and subfolders (and, for the root, the library's name, so the user server and the inventory service must be configured with the same `LibraryName`), never 1, so a viewer's cache of the library is refreshed when the library changes: a hardening for viewers that fetch the library by these capabilities, not the cause of an empty Library in Firestorm (see AISv3 below) |
| `FetchInventory2` | POST | LLSD `items`: `item_id`; the reply's `agent_id` is the capability's agent |
| `FetchLib2` | POST | LLSD `items`: `item_id`, answered from the library |
| `InventoryAPIv3`, `LibraryAPIv3` | see below | AISv3 |

Answers are `200` with `application/llsd+xml` and **no UTF-8 byte-order mark** (the region's `FetchInventoryDescendents2` sent
one; viewers read through it, LibreMetaverse does not). That is the one difference from the region. Each capability runs at
most two fetches at once; a fetch that waits more than 60 seconds for its turn is answered `504`, and one that throws `500`, as
in the region. A folder or item that failed five times recently is not tried again for a while (15 minutes for a folder, which
is then answered as an empty folder named `[unable to load folder]`; 5 minutes for an item, which is left out), as in the region.

## AISv3 (viewer port)

`{public_url}/CAPS/INV/{cap}/InventoryAPIv3/...` acts on the capability's agent's inventory, and
`{public_url}/CAPS/INV/{cap}/LibraryAPIv3/...` on the library, which is read-only (every write there is `403`) except for
`COPY`. **The agent's own capability also reads the library**: a `GET` of `/category/{id}`, `/category/{id}/children` or `/item/{id}` whose id is a library
folder or item is answered from the library, exactly as `LibraryAPIv3` answers it (the library's owner in `agent_id` and the items' permissions); any other method against a library id
(`POST`, `PUT`, `PATCH`, `DELETE`, `COPY`, `MOVE`) is `403`, and an id that is neither the agent's nor the library's (another agent's included) is `404` as before. Firestorm needs this: its AIS
fetch (`bulkFetchViaAis`, `llinventorymodelbackgroundfetch.cpp`) names the library capability only for a folder owned by Second Life's library owner, so before the library's owner was Second Life's (ADR inventory/0005) it
asked `InventoryAPIv3` for Halcyon's library, and a `404` there left the viewer with library folders and no items. It stays as the fallback. The aliases (`root` and the others) are always the agent's own folders. The server is `AisEndpoints.cs` and `AisService.cs`; the requests are those the target viewers make
(`docs/inventory/inventory-service-survey.md` section 1). Bodies are LLSD XML both ways, `application/llsd+xml`, no
byte-order mark. A folder may be named by its ID or by `root`, `current` (the current outfit), `trash` or `lost_and_found`.

| Method and path | Does |
| --- | --- |
| `GET /category/{id}` and `GET /category/{id}/children?depth={n}[&children={id},{id}]` | The folder with its contents to `n` levels (0 by default, at most 50, `*` is 50): each folder within the depth carries `_embedded` with all of `categories`, `links` and `items`, keyed by ID (so the viewer trusts its version); the folders one level further come without. `children` limits the first level to the IDs named. More than `ais_max_objects` folders, items and links is `403`, and the viewer asks again with less depth |
| `GET /category/{id}/links` | The folder with `_embedded.links` only, each link with its target in `_embedded.item` or `_embedded.category`: the current outfit and outfits |
| `GET /item/{id}` | The item at the top level (a link with its target embedded) |
| `GET /orphans` | `_embedded.items` and `.links`: the agent's items whose folder does not exist, each with a zero `parent_id`, which makes the viewer move it to Lost And Found |
| `POST /category/{parent}?tid=...` | Body `categories` and `links` arrays. Creates the folders (the service assigns their IDs; `name`, `type_default`) and the links (`linked_id`, `type` 24 or 25, `inv_type`, `name`, `desc`), as the UDP path makes them: the agent's, full permissions, no link to a default wearable, and a folder link in the current outfit replaces the folder links there. `items` is refused (`400`): no target viewer creates items through AIS. Answers the parent with `_embedded` of what was made, `_created_categories`, `_created_items`, `_updated_category_versions`, and `_category_items_removed` for replaced folder links |
| `PUT /category/{id}/links?tid=...` | Body `links`. Replaces every link in the folder (the current outfit, when an outfit is worn); other items stay. Answers `_created_items`, `_category_items_removed`, `_updated_category_versions` |
| `PATCH /category/{id}` | `name`, `type_default` (or `type`) and `parent_id`, applied together through `InventoryFolderRules.CheckUpdate`; when the type or parent is refused the name alone is applied. Answers the folder as stored, `_updated_categories`, `_updated_category_versions` |
| `PATCH /item/{id}` | The item's LLSD, whole or only what changed, decided by `InventoryItemRules`: name, description, the everyone, group and next-owner masks (limited by base; 0 means none), group, sale, flags, inventory type, creation date. An object whose permissions change gets the slam bit and flag. A worn item's permissions do not change (`403` with the item as stored; "worn" is the region's stored attachment list, `avatarattachments`). A `group_id` other than the stored one, or `is_owner_group` set, takes only when the agent is in that group (`osgroupmembership`, one primary key lookup, no cache, only on such an update); otherwise the item keeps its group and flag and the rest applies, and when the lookup cannot be made the whole update is `503`. Clearing the group is always allowed. A different `parent_id` moves the item. `hash_id` sets the asset to `UUID.Combine(hash_id, secure session)`, the upload the region stored (`403` when the item cannot be modified). Answers the item as stored, `_updated_items`, `_updated_category_versions` |
| `DELETE /category/{id}` | Removes the folder and everything in it (`InventoryFolderRules.CheckRemove`). Answers `_categories_removed`, `_category_items_removed`, `_updated_category_versions`; `410` when it is already gone |
| `DELETE /category/{id}/children` | Empties the folder, the Trash included (`CheckPurgeContents`). Answers the folder, `_categories_removed`, `_category_items_removed`, `_updated_category_versions` |
| `DELETE /item/{id}` | Removes the item or link. Answers `_removed_items`, `_updated_category_versions`; `410` when it is already gone |
| `COPY /category/{library folder}?tid=...[,depth=0]` with `Destination: {folder}`, on `LibraryAPIv3` | Copies the library folder, and its folders unless `depth=0`, into the agent's folder: the copies are the agent's, with the library item's next-owner permissions; a system folder type becomes an ordinary folder. Answers the new folder at the top level with `_embedded`, `_created_categories`, `_created_items`, `_updated_category_versions` |

Not served, because no target viewer sends them: `/category/{id}/categories`, `COPY` within the inventory, `PUT` or `COPY`
of a folder's children, and creating items. A request for them is `404` or `405`.

**The library's owner id** is Second Life's, `ba2a564a-f0f1-4b82-9c61-b7520bfcd09f` (ADR inventory/0005, the owner's decision of 2026-11-19; it was `11111111-1111-0000-0000-000100bba000`). The viewers compare an owner with that id in several places besides the AIS capability choice above (`from_library` in the select manager and the face panel, which let a library PBR material be applied to a face without the usual permissions, the inventory gallery's drag source and menu, the item side panel's thumbnail button), and Firestorm now asks `LibraryAPIv3` for the library by itself. The id is the `agent_id` of the login's `inventory-lib-owner`, the owner of every library folder and item every capability and the region return, and the creator of every library item. A library item copied into an inventory is the agent's, keeps the library's creator, and has the item's next-owner permissions never beyond the item's own base. Rows stored under the old id (the creator of an item an account copied before) are left as they are: the name service, the notecard bridge and the OAR loader read the old id as the library's too. There is no setting for the id and `Libraries.xml` carries no owner. The agent's capability still reading the library (above) stays, as a fallback for a viewer that asks it. A viewer that has logged in before refetches the library once (its cache file is named by the owner id).

**Versions.** `_updated_category_versions` maps each folder the request raised to the version the database's own increment
returned (ADR inventory/0002 point 8), so they only go up; a fetch reads them from the store. Region writes (UDP moves, copies,
creates, rez, take) raise the same folders the same way.

**Statuses.** `200` with the body above; `400` for a malformed request or body; `403` for a fetch too big, a write the folder
or item rules refuse, or any write to the library (by either capability); `404` for an unknown capability, or a folder or item that is neither the
agent's nor the library's; `405` for a method a path does not serve; `410` for a delete of something already gone; `503` when the store cannot
be read, when a write does not complete (the storage throws after its deadlock reruns, and the answer's `message` is always "The inventory store did
not complete the change.", with nothing of the database in it; `500` stays for a bug in the service), when a write's version increment does not come
back (a folder gone since the check), or when the request is not answered within 60 seconds. A request that makes several store calls (several
folders or links, a slam of links, a copy of a library folder) is **not rolled back** when a later call fails: each call that completed is a whole,
versioned change that stays, and the `503` tells the viewer to refetch. [write-failures.md](write-failures.md) is the audit of every caller of a write. An error body is an LLSD map with `error` (the status) and `message`.

**Settings** (`inventoryserver.toml`, `[InventoryServer]`): `ais_max_objects` (20000) and `core_connection_string`, the core
database where the regions store attachment lists and the groups' membership (the inventory connection string when empty; it must reach
`avatarattachments` and `osgroupmembership`).
