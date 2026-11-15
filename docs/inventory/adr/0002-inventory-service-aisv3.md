# 0002. The inventory service: a grid process that serves AISv3 and the inventory fetch capabilities

- Status: Proposed
- Date: 2026-11-15
- Refines: ADR 0029 (the first service built under its rules), ADR 0027 (whose capability registration it copies); builds on inventory/0001 (MySQL is the only store)

## Context

Firestorm 6.6.16 and later create inventory folders only through the AISv3 web API or a `CreateInventoryCategory`
capability; there is no UDP path for that one operation any more (`docs/viewer-support.md`, the Firestorm row). Halcyon
offers neither, so Firestorm 7, the primary target viewer (ADR 0022), cannot create a folder. The owner decided on
2026-11-15 that Halcyon gets AISv3 and not the capability as a stopgap, and that AISv3 is served by a new stateless
grid-side process, not by the region (ADR 0029 point 4). This record designs that process.

ADR 0029's two tests pass cleanly. The viewer reaches AISv3 through capability URLs (`InventoryAPIv3`, `LibraryAPIv3`),
which can point anywhere. Inventory is user data, not the region's scene. So the job is hosted where its data lives: in
a grid-side process.

What the design has to live with, from the survey in [`docs/inventory/inventory-service-survey.md`](../inventory-service-survey.md):

- **The region stays a writer.** Even with AIS offered, both viewers move items and folders, copy items and create items
  (notecards, scripts, landmarks) over UDP to the region. In-world operations (rez, take, give, attach, detach, buy, scripts
  giving inventory) also write inventory, and the user server writes it at login (system folders, root repair). So the region,
  the user server and the new service all write the same tables. Region-services work later may route the region's writes
  through the service; this record does not.
- **Folder versions are how the viewer decides what to refetch**, and they must only go up. Firestorm adopts the absolute
  versions AIS reports when they are higher than its own, and for its own UDP operations adds one to each folder it changed.
  The store already increments in SQL, but a folder move bumps the wrong folders, an item move does not bump the folder it left,
  callers guess versions in C#, and the version is read into a 16-bit field.
- **Two parts of AIS reach outside inventory.** A wearable saved with AIS is an item update that names an asset upload the
  region received (`hash_id`). A permission change on an object item is checked today against the scene (is it worn) and the
  object asset (does it still name its owner).

## Decision

### 1. The process

- **`Halcyon.InventoryServer`**, a new project in `OpenSim/Grid/InventoryServer/` (namespace `Halcyon.InventoryServer`), an
  executable of the same name, with its tests in `tests/Halcyon.InventoryServer.Tests/`. It references `Halcyon.Framework` only,
  which already holds the inventory storage, the folder rules and the library loader. It never references `Halcyon.Region`.
- ASP.NET Core and Kestrel, as Aperture uses (ADR 0027 point 5). Configuration is `inventoryserver.toml` read through
  `Halcyon.Configuration` (ADR 0016). Health endpoints per AGENTS.md rule 10, shutdown on SIGTERM and an image
  `halcyon-inventoryserver` per ADR 0028, added to the Compose grid and the Kubernetes chart with the change that creates it. It
  writes only under `Util.dataDir()` (rule 11).
- **Two listeners.** The viewer port (default 8004) serves only capability URLs. The internal port (default 8005) serves the
  control routes (point 4) and the health endpoints, so the shared token never travels on the side viewers reach, and an operator
  publishes only the viewer port. Both ports are free in Halcyon's defaults: 8000 is Aperture, 8001 the grid server, 8002 the user
  server, 8006 the messaging server.
- **One copy is enough for a grid.** It is stateless apart from capability registrations (point 6).

### 2. What it serves, and what stays in the region

It serves six capabilities, and the region hands the viewer their URLs:

| Capability | Today |
| --- | --- |
| `InventoryAPIv3` | not offered |
| `LibraryAPIv3` | not offered |
| `FetchInventoryDescendents2`, `FetchLibDescendents2`, `FetchInventory2`, `FetchLib2` | the region (`InventoryCapsModule`); **moved**, unchanged in behaviour, so one process answers every inventory read a viewer makes over HTTP |

One capability ID per agent per region covers all six, as one ID covers `GetTexture` and `GetMesh` in Aperture. The URLs are
`{public_url}/CAPS/INV/{cap}/InventoryAPIv3`, `.../LibraryAPIv3`, `.../FetchInventoryDescendents2` and so on.

Of AISv3 it serves the requests the target viewers make, listed in the survey (section 1): create folders and links, replace a
folder's links, remove a folder or item, purge a folder's children, update a folder or item, fetch an item, a folder's children to a
depth, a subset of them, the current outfit folder's links, a folder's links and the orphans, and copy a library folder (the `COPY`
method with a `Destination` header). It does not serve the requests no target viewer makes (`/category/{id}/categories`, moves and
copies through AIS, the Trash shortcut); one is added when a target viewer is found to send it.

**Staying in the region:** `NewFileAgentInventory`, `UpdateNotecardAgentInventory`, `UpdateScriptAgent`, `UpdateScriptTask` and
`CopyInventoryFromNotecard` (they store assets, compile scripts or read a notecard's embedded items), and every UDP inventory
message (which of them retire is decided separately, under ADR 0022 point 3). **Deleted:** the dormant `CreateInventoryCategory` handler in
`InventoryCapsModule`, whose registration has been commented out since the 2015 import.

### 3. The same rules as every other path

Every write goes through `CheckedInventoryStorage` and `OpenSim.Data.InventoryFolderRules`, constructed over the MySQL storage.
The service re-implements no rule.

- **Folder update** (`PATCH /category/{id}`): the name, type and parent are applied together, through `InventoryFolderRules.CheckUpdate`,
  which checks a parent change with `CheckMove` using the type the update would give the folder (so one update cannot re-type a
  folder to a system type and move it under the root). When the type or parent is refused, the name alone is applied, as on the UDP
  path, and the response carries the folder as stored, which corrects the viewer's copy. The store learns to write type and parent:
  `updateInventoryFolder` writes only the name today.
- **Folder create:** the service assigns the folder's ID (the viewer sends none) and the store inserts it with `INSERT`, not
  `REPLACE`, so a create can never overwrite a row. `CheckCreate` applies.
- **Remove and purge:** `CheckRemove`, `CheckPurgeContents`.
- **Items:** ownership as in `CheckedInventoryStorage`, and the permission masking of the UDP update (`Scene.UpdateInventoryItemAsset`:
  everyone, group and next-owner permissions limited by the base permissions, the slam flag on objects). A change to the everyone,
  group or next-owner permissions of an **object** item is refused (`403`, with the item as stored), because the two checks that guard
  it need the scene and the object asset (open question 1). Links follow the UDP path's rules.
- **Library:** read-only. A library copy creates items owned by the agent, with the permissions the region's `CopyInventoryItem`
  gives a library item.
- The service never goes through `CachedUserInfo`. That class's `FindFolderForType` throws for an account without a root, where
  the storage returns null; the region's callers that catch and call it again let that exception escape (survey section 4). That is
  the region's to fix, and the service does not inherit it.

### 4. Registration: Aperture's control protocol

The region tells the service "capability X belongs to agent Y" and removes it when the agent leaves, exactly as it does with Aperture
(ADR 0027, `docs/aperture/api.md`). No second scheme.

| Route (internal port, GET) | Does | Answers |
| --- | --- | --- |
| `/CAPS/INV/TEST` | nothing | `200`, the text `OK 1` (the protocol version) |
| `/CAPS/INV/ADDCAP/{token}/{cap}/{agent}/{secure session}` | registers the capability for the agent, or renews it | `200`, also when already registered; `400` for a wrong token or a piece that is not a UUID |
| `/CAPS/INV/REMCAP/{token}/{cap}` | removes it | `200`, also when not registered |

The token is compared exactly, as in Aperture, and the service never logs a control path. `PAUSE`, `RESUME` and `LIMIT` are not
used: nothing is held during a crossing and inventory has no bandwidth limit. The secure session ID is there for asset-bearing item
updates (point 9).

On the region, a new module on `OnRegisterCaps` registers the six URLs in the agent's `Caps` at once and queues the `ADDCAP`; on
`OnDeregisterCaps` it queues the `REMCAP`. A background queue sends them, each with a 5-second timeout, never on a thread that holds
a lock: `CapabilitiesModule.RemoveCaps` raises `OnDeregisterCaps` inside its lock, and Aperture's `REMCAP` is sent there today with no
timeout set; this module does not copy that. A peer that failed is skipped for 30 seconds and the next renewal catches up. The region
finds the service by configuration (rule 1): `[InventoryService]` in `Halcyon.toml` with `public_url` (what viewers are given),
`control_urls` (a list) and `token`.

### 5. Authorisation, and the life of a capability

**The capability URL is the secret**, as for Aperture: a random UUID, sent only to its agent's viewer in that region's seed
response. The service maps it to the agent, and every read and write is checked as that agent by point 3. An unknown or expired
capability is `404`. A holder of the token can register a capability for any agent; that is no more than every region can already do,
because every region holds the inventory database's credentials.

A registration lives for a **lease** of 180 seconds from its last `ADDCAP`. The region sends `ADDCAP` again for each of its live
capabilities every 60 seconds; renewal is the same route, so there is no new verb.

| Event | What happens |
| --- | --- |
| Login, or a child agent in a neighbouring region | that region's circuit makes `Caps`, and the region registers a capability of its own (capabilities are per circuit) |
| Region crossing | nothing: the viewer uses the new region's URLs (they belong to the agent's current region), and the old region's capability lives while the agent is a child agent there |
| Teleport | the destination registers on arrival; the source removes its capability when it closes the agent's circuit |
| Logout | every region closes its circuit and sends `REMCAP`; the capability stops working at once |
| `REMCAP` lost (service down or slow) | the lease ends it within 180 seconds |
| Region crash | no `REMCAP` is sent; the lease ends each capability within 180 seconds of the region's last renewal. Until then it works only for the viewer it was sent to, which has lost its circuit and logs out |
| Region restart | it registers new capabilities for the agents that arrive; the old ones expire |
| Service restart | registrations are lost; each region's next renewal, within 60 seconds, brings them back. In between, the viewer's requests get `404` and its background fetch retries (survey section 1) |

### 6. State, and two copies

Registrations are the service's only state, and they are kept in memory: the regions rebuild them by renewing, so a restart loses
nothing that matters for longer than one renewal. They are not put in the RESP store of ADR 0019, which is not built yet and would make
a store part of the minimum grid. A grid that runs two copies behind a proxy lists both in `control_urls`: every region sends every
control call to each copy, and the viewer's URL goes to the proxy. Moving registrations into a shared store later is a change inside
the service and does not change the protocol.

### 7. The library

The library comes from the same files as today, `bin/inventory/Libraries.xml` and the folder and item files it names, loaded with the
same `LibraryRootFolder` class the region and the user server use (`LibrariesXMLFile` and `LibraryName` in `inventoryserver.toml`).
The files fix the folder and item IDs, so the three processes agree as long as they are given the same files; the image ships them, as
the simulator's does. Library folder versions stay 1, as today.

### 8. The two-writer rule

The region, the user server and the service all write inventory through the storage in `Halcyon.Framework`, so the rule is kept in
one place:

1. **A version changes only by an atomic increment in SQL that returns the new value:**
   `UPDATE inventoryfolders SET version = LAST_INSERT_ID(version + 1) WHERE folderID = ?`, then `SELECT LAST_INSERT_ID()` on the same
   connection, which gives this statement's value whatever other writers do. It runs in the same transaction as the change it records
   when the change has more than one statement (a move bumps two folders).
2. **Each operation raises each folder it changes by exactly one**, because that is what the viewer counts for its UDP operations. A
   folder move raises the old and the new parent once each (today: the new one twice, the old one never); an item move raises the folder
   it left and the folder it entered (today: only the second).
3. **No version is computed in C#.** `MySqlInventoryStorage.SaveFolder`'s `folder.Version++` and `AvatarFactoryModule`'s go. A caller
   that needs a folder's version, to send it to a viewer, reads it from the store or takes it from the increment.
4. **No cached copy is trusted for a version.** `CachedUserInfo._folderTypeCache` keeps folder IDs only and no longer caches the root as
   the fallback for a type that has no folder, so a folder another writer creates later is found. Its system-folder IDs stay safe to
   cache because the folder rules forbid every writer to move, re-type or remove a system folder. The calling-card name cache is not a
   version cache and stays as it is.
5. **Versions are 32-bit and only go up.** `InventoryFolderBase.Version` becomes an `int`, matching the `int(11)` column, so a folder
   past 65,535 changes no longer reads back lower. The XML formats that carry `InventoryFolderBase` are checked when it changes and keep
   their encoding (AGENTS.md rule 5).
6. **AIS reports what it did.** Each write's response lists in `_updated_category_versions` the versions its own increments returned.
   Responses can arrive out of order when the region and the service write the same folder; Firestorm keeps the higher version, and a
   fetch is always read from the store.
7. **Checking and writing are not atomic**, across writers as within one (a known gap since the folder rules were added). Two writers make a race between a
   rule check and a write a little more likely; it is accepted, not designed away, here.

### 9. Item updates that carry an asset

A viewer that saves a wearable or a gesture with AIS sends `PATCH /item/{id}` with `hash_id`, the transaction ID of an upload it made
to the region over UDP. The asset's ID is `UUID.Combine(transaction ID, secure session ID)`.

- **The region stores such an upload at completion under that ID**, as it already does when the viewer asks for `StoreLocal`, instead of
  holding it until a UDP update arrives and then storing it under a random ID. Its own UDP update path then uses the stored asset.
- **The service sets the item's asset to `UUID.Combine(hash_id, secure session ID)`**, with the secure session ID it was given in
  `ADDCAP`. It does not read assets: the ID cannot be chosen by the viewer, and the viewer sends the update only after the region
  confirmed the upload.

### 10. The wire contract

- The AISv3 paths, methods, LLSD bodies and the response fields the viewers read are the contract (survey section 1): categories and
  items as the viewers parse them, `_embedded` with all of `categories`, `links` and `items` for a folder that was fetched, links with
  their target embedded, and the change lists `_created_items`, `_created_categories`, `_updated_category_versions`,
  `_categories_removed`, `_category_items_removed`, `_removed_items`, `_broken_links_removed`. `_links` is not sent; no viewer reads it.
- Status codes: `200` with the change lists; `400` for a malformed request; `403` when a fetch would exceed the response limit (the
  depth is capped at 50, what the viewers ask for, and the number of objects in one response is a setting whose default is measured when
  it is built), which makes the viewer ask again with less depth; `404` for an unknown capability or object; `410` for a delete of
  something already gone; `503` when the store cannot be reached.
- The four moved fetch capabilities answer as the region does today, with one difference: no UTF-8 byte-order mark before the LLSD (viewers
  read through it; LibreMetaverse does not).
- The control protocol is version 1 (`TEST` reports it). An incompatible change adds a new route and keeps the old one for a release.
- Both are documented in `docs/inventory/api.md`, the way `docs/aperture/api.md` documents Aperture, and pinned by contract tests from the
  first release. The thumbnail field, later, is an additive column and an additive field.

### 11. Timeouts, and what the viewer sees when the service is down

| Call | Timeout |
| --- | --- |
| Region to service, control | 5 seconds, then the peer is skipped for 30 seconds |
| Service to MySQL | the command timeout (30 seconds by default); a request not answered within 60 seconds gets `503` |
| Viewer to service | the viewer gives up after 180 seconds |

When the service is down, the viewer's inventory window does not fill: folders it fetches through AIS fail and are shown empty until it
fetches them again, and creating, renaming and deleting folders and changing what is worn (links in the current outfit folder) fail.
Everything the region does keeps working, because the region writes the database itself: rezzing, taking, giving, attaching and the UDP
moves and copies. When it comes back, renewals restore registrations within 60 seconds and the viewer recovers on its next fetch or at the
next login. When MySQL is down the service answers `503`; its readiness check does not look at MySQL (rule 10).

## Consequences

- Firestorm 7 can create folders on Halcyon, and every target viewer's inventory reads come from one process, which can be restarted or
  scaled apart from the regions.
- A grid runs one more process, on two ports, with one more shared token. A region without `[InventoryService]` offers no inventory
  capabilities and says so at start-up; viewers then fall back to UDP fetching, and Firestorm 7 cannot create folders (open question 6).
- The storage changes for every writer: atomic increments that return the value, the two move defects fixed, the C# version guesses
  removed, 32-bit versions. The UDP paths' versions become correct as a side effect, so viewers that never see AIS refetch less.
- The schema does not change. The region's asset transactions change in one place (point 9).
- A region crash leaves capabilities working for up to 180 seconds, for the viewers that held them.
- Changing an object item's permissions in inventory does not work through AIS until open question 1 is answered; Firestorm 7 users
  change them on the rezzed object instead.
- What the region's inventory abstractions become is open question 5: `IInventoryProviderSelector`, `IInventoryStorage` and
  `ICheckedInventoryStorage` each have one implementation (AGENTS.md rule 2).

## Open questions for the owner

1. **Object permission changes through AIS.** (a) Refuse them, as above: safe and small, but a creator using Firestorm 7 cannot set
   next-owner permissions on an object in inventory. (b) Let the service decide them: it would read the object asset (through Chattel,
   so it needs the asset store) with the object formats' readers moved into `Halcyon.Framework`, and the worn attachments from the
   stored attachment list. **Recommended: (a) now, (b) as a follow-up if you want the feature.**
2. **The secure session ID in the service.** `ADDCAP` carries it so that `hash_id` can be resolved (point 9). The alternative is for the
   service to read it from the core database's agent records. **Recommended: in `ADDCAP`, on the internal port only.**
3. **The region's upload change** (point 9): storing an agent-inventory upload at completion under its derived ID. Without it, saving a
   wearable or a gesture with AIS does nothing. **Recommended: accept.**
4. **The lease**: 180 seconds, renewed every 60, bounds how long a crashed region's capabilities work and how long a restarted service
   answers `404`. Shorter costs more renewals (each region sends one `ADDCAP` per agent per interval).
5. **The inventory abstractions.** Collapse `IInventoryProviderSelector` (its per-user choice served the Cassandra migration, gone since
   2018) when the service is built. Keep `IInventoryStorage` and `ICheckedInventoryStorage` until it is decided whether the region's
   writes move to the service; a client of the service would be their second implementation. **Recommended: as written.**
6. **Required or optional.** As written, a grid must run the service for Firestorm 7, and a region without it warns and offers no inventory
   capabilities. The alternative is to keep the four fetch capabilities in the region when no service is configured, which keeps two
   implementations of them.
7. **Cool VL Viewer** (supported, ADR 0022) was not read; whether it uses AIS, and which requests, is unknown until its source can be read
   or your viewer pass shows it.

## Evidence

- The survey, [`docs/inventory/inventory-service-survey.md`](../inventory-service-survey.md): the AISv3 requests and responses from
  Firestorm `master` at `50b54c51d0be` and Linden Lab's `develop` at `bff117789e74` (`indra/newview/llaisapi.cpp`, `llaisapi.h`,
  `llinventorymodel.cpp`, `llviewerinventory.cpp`, `llinventorymodelbackgroundfetch.cpp`, `llappearancemgr.cpp`, `llagentwearables.cpp`,
  `llviewerwearable.cpp`, `llpreviewgesture.cpp`, `app_settings/settings.xml`), every inventory read and write the region makes, and its
  caches; Halcyon at `8e014421`.
- `OpenSim/Framework/Data/MySQL/Inventory/MysqlStorageImpl.cs` (`IncrementSpecifiedFolderVersion` 785, `updateInventoryFolder` 801,
  `moveInventoryFolder` 832-850, `addInventoryFolder` 744), `MysqlInventoryStorage.cs` (`SaveFolder` 132, `MoveItem` 246),
  `OpenSim/Framework/InventoryFolderBase.cs:90`, `database/halcyon-core-base.sql:520`.
- `OpenSim/Framework/Data/InventoryFolderRules.cs` (`CheckUpdate`, and the move check that takes the requested type),
  `CheckedInventoryStorage.cs`, `OpenSim/Framework/Communications/Cache/CachedUserInfo.cs` (`_folderTypeCache`, `FindFolderForType`).
- `OpenSim/Region/CoreModules/Capabilities/InventoryCapsModule.cs` (registration 189-224, the dormant handler 1428),
  `AssetCapsModule.cs` (`RegisterCaps` 131, `DeregisterCaps` 275), `CapabilitiesModule.cs:106-142`, `docs/aperture/api.md`.
- `OpenSim/Region/Framework/Scenes/Scene.Inventory.cs` (`UpdateInventoryItemAsset` 461, `InventoryItemIsAttached` 375,
  `MatchInventoryRootPartStoredOwner` 385), `OpenSim/Region/CoreModules/Agent/AssetTransaction/AgentAssetsTransactions.cs:205-265`,
  `AssetXferUploader.cs:194-216`.
- `OpenSim/Framework/Communications/Cache/LibraryRootFolder.cs`, `InWorldz/Halcyon/Startup/CommunicationsStartup.cs:96`,
  `OpenSim/Grid/UserServer/Main.cs:283`.
- LibreMetaverse 3.3.0 (`LibreMetaverse.InventoryAISClient`), for the test client.
- Related: ADR 0012, 0016, 0019, 0022, 0027, 0028, 0029; inventory/0001; AGENTS.md rules 1, 2, 5, 10 and 11.
