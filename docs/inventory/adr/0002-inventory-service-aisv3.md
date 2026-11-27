# 0002. The inventory service: a grid process that serves AISv3 and the inventory fetch capabilities

- Status: Accepted; points 4 (`control_urls`), 5 (the logout row) and 6 (state) amended by inventory/0003, as amended by ADR 0034 (one control URL, the registrations in the grid's shared store)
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
  object asset (does it still name its owner). The asset check exists only to cover a defect in the region's rez, and is
  removed with that defect (point 12). The worn check can be answered from the stored attachment list.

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
- **Items:** ownership as in `CheckedInventoryStorage`, and the item permission rules of the UDP update (`Scene.UpdateInventoryItemAsset`):
  everyone, group and next-owner permissions limited by the base permissions, and the slam bit and flag on an object whose
  permissions change. These rules move into `Halcyon.Framework`, and the region and the service both call them. A mask is taken as
  the viewer sent it: viewers send all of an item's masks on every update, so a mask of 0 means no permissions. (Today the UDP path
  reads an everyone mask of 0 as "no change", so the everyone permissions of an item can never be cleared; that is corrected on both
  paths.)
- **Object permissions:** a change to the everyone, group or next-owner permissions of a **worn** object item is refused (`403`, with
  the item as stored), as the region refuses it. The service reads "worn" from the agent's stored attachment list (`avatarattachments`).
  The region saves that list about three seconds after each attach and detach, so the service's answer can lag by that much. That
  is harmless: the rule keeps the item and the worn object consistent and guards nothing else, because a detach reads the item
  fresh and replaces only its asset. The region's second check, that the object asset still names the item's owner, is removed with
  the rez defect it covered (point 12). So the service reads no asset. Links follow the UDP path's rules.
- **Library:** read-only. A library copy creates items owned by the agent, with the permissions the region's `CopyInventoryItem`
  gives a library item.
- The service never goes through `CachedUserInfo`. That class's `FindFolderForType` throws for an account without a root, where
  the storage returns null; the region's callers that catch and call it again let that exception escape (survey section 4). That is
  the region's to fix, and the service does not inherit it.

*(Amended 2026-11-17, handoff brief 38 stage 4: the service has one more read of the core database, beside `avatarattachments`. When an
item update sets a group other than the stored one, or the group-owned flag, `InventoryItemRules` asks whether the agent is in that
group, and the service answers from `osgroupmembership` with one primary key lookup `(GroupID, AgentID)`, as the agent of the
capability. There is no cache (the staleness bound is none, which is what ADR 0032 point 4 allows a service that holds no copy), the
shared store is not used for it (the database is the truth), and a lookup that fails refuses the update with `503` and sets nothing.
An update that does not change the group asks nothing. Before this the service had no membership source and kept the stored group.)*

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

*(Amended: see inventory/0003 as amended by ADR 0034: the setting is `control_url`, one URL.)*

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

*(Amended: see inventory/0003 as amended by ADR 0034: the registrations are in the grid's shared store.)*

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

### 12. The first rez after a transfer: the item's permissions decide

This is a change to the region, made before the service serves item updates, because point 3 depends on it.

**Today.** A transfer creates the recipient's item with its permissions already reduced: base becomes base & next, current becomes
current & next, and everyone and group are cleared. This holds for a give, a folder give, a prim giving from its contents, a copy bought
or taken from someone else's object, and a group-notice delivery (`CalcItemPermsFromInvItem`, `CalcItemPermsFromTaskItem`,
`SceneObjectGroup.GetNewItemPermissions`). The recipient's item still points at the previous owner's object asset. At rez,
`RezSingleObjectToWorld` sees that the root part's owner is not the item's owner and reduces the parts. If the item's slam bit is set,
it first copies the item's everyone and next-owner masks onto every part. Then `ApplyNextOwnerPermissions` cuts each part's base, owner
and everyone masks to the parts' next-owner masks.

**The defect.** That reduction treats the item's next-owner mask as the one the transfer set. Once the recipient edits it, for the
people they will pass the object on to, it is the recipient's choice. The recipient's own object is then cut to it at rez, and taking
the object back writes the cut into the new item, so the loss is permanent. The edit cannot raise anything: it is limited by a base the
transfer already reduced, and the rez only intersects. So it is a loss to the recipient, not an escalation. The region covers the defect
by refusing the edit while the asset names someone else (`MatchInventoryRootPartStoredOwner`, "until it has been rezzed in-world by you
at least once"). For a copyable item the refusal never ends. Rezzing a copy leaves the item and its asset as they were, so a reseller
can never set next-owner permissions on a copyable object they were given.

The reduction is also two different rules. Without a slam it uses the parts' own next-owner masks from the asset, which ignore the
object's contents. With a slam it uses the item's next-owner mask, which is limited by the item's base, and that base includes the
restrictions the contents put on the object when it was taken (`GetEffectivePermissions(true)`).

**Decision.** When the root part's owner is not the item's owner, the rez applies the item's permissions:

1. Each part's base mask is cut by the item's base permissions, and its owner and everyone masks by the item's current permissions.
   The move bit keeps `Rationalize`'s rule. The export bit keeps today's rule (kept when the part's everyone mask has it).
2. The contents of each part get their next-owner permissions as today (`SceneObjectPartInventory.ApplyNextOwnerPermissions`: each
   content item by its own next-owner mask).
3. When the item's slam bit is set, each part's next-owner and everyone masks are set from the item and its group mask is cleared, as
   today.
4. In a coalesced object, each object's permissions stored in the asset were set when it was taken and are not reduced by a give.
   They are cut by the item's permissions as in step 1.

Steps 1 and 4 only cut: base and owner are never raised, and a coalesced object's next-owner mask is cut by the item's whether or not
there is a slam. Step 3 is not a cut: under a slam, next-owner and everyone are set from the item. (Revised 2026-11-16 after the brief 28
review: the first draft said "every step intersects, so nothing is raised", which holds for base and owner only.)
`MatchInventoryRootPartStoredOwner` and its refusal are removed from the UDP path, and the service never needs the asset.

The recipient's base and owner permissions are what their inventory showed. Without a slam, the everyone and group masks of the parts
come from the asset (cut by the item's current mask), not from the item, so they can differ from what the item shows; this is as today
and is not changed here. (Revised 2026-11-16: the first draft said the recipient gets what their inventory showed, without that
limit.) The difference from today: restrictions an object's contents put on it when it was taken
are now written into its parts at the recipient's first rez, with or without a slam. For example, a no-copy notecard inside makes the
item no-copy. Today, without a slam, a recipient who removes that notecard gets a copyable object. ADR 0018 allows this change. No data
is migrated: every existing item already carries its transfer's reduction, and no pending item can have been edited, because the region
refused the edit. Stored formats do not change (ADR 0022 point 6).

## Consequences

- Firestorm 7 can create folders on Halcyon, and every target viewer's inventory reads come from one process, which can be restarted or
  scaled apart from the regions.
- A grid runs one more process, on two ports, with one more shared token. A region without `[InventoryService]` offers no inventory
  capabilities and says so at start-up; viewers then fall back to UDP fetching, and Firestorm 7 cannot create folders (open question 6).
- The storage changes for every writer: atomic increments that return the value, the two move defects fixed, the C# version guesses
  removed, 32-bit versions. The UDP paths' versions become correct as a side effect, so viewers that never see AIS refetch less.
- The schema does not change. The region's asset transactions change in one place (point 9).
- A region crash leaves capabilities working for up to 180 seconds, for the viewers that held them.
- Object permissions can be changed in inventory through AIS as over UDP, except on a worn item. A recipient can set next-owner
  permissions on an object they received before rezzing it, which today's region refuses, and forever for a copyable one. The
  item-update rules have one implementation, in `Halcyon.Framework`.
- After the change in point 12, the contents' restrictions on an object are fixed into its parts at the recipient's first rez
  (point 12 has the example).
- The everyone permissions of an item can be cleared; today the UDP path keeps them when the viewer sends 0.
- What the region's inventory abstractions become is open question 5: `IInventoryProviderSelector`, `IInventoryStorage` and
  `ICheckedInventoryStorage` each have one implementation (AGENTS.md rule 2).

## Owner's decisions (2026-11-15)

The owner accepted this record and answered the questions below: 1 is (b), fix the rez as point 12 says and remove the asset check, landed before the service serves item updates; 2 to 5 as recommended; 6, the service is required; 7 stays open until the owner's viewer pass. The questions follow as they were put.

## Amendment, 2026-11-22: the region's UDP update, remove and purge are retired

Point 3 ("Items") named two writers of the item rules, the service's `PATCH /item` and the region's UDP `UpdateInventoryItem` (`Scene.UpdateInventoryItemAsset`). The owner decided on 2026-11-22 to retire that message and four other UDP writers
(`UpdateInventoryFolder`, `RemoveInventoryItem`, `RemoveInventoryFolder`, `PurgeInventoryDescendents`): Firestorm and Cool VL Viewer send them only when AIS is unavailable and Kokua never does
([legacy-viewer-paths.md](../../legacy-viewer-paths.md)). The service is now the one writer of an item's properties and of a folder's name, type and parent, and of removes and purges; the rules of points 3 and 8 are unchanged and apply to it alone.
The tests that reached those rules only through the region's handlers were moved onto the service first, each shown to fail when its rule is broken ([udp-writers-migration.md](../udp-writers-migration.md)). The region's rule that a purge is of the trash,
lost and found, or what is under them was a limit of the legacy path and is not carried: viewers with AIS remove folders and items outside the trash on purpose. The region keeps `MoveInventoryItem`, `MoveInventoryFolder`, `CopyInventoryItem`,
`CreateInventoryItem` and `CreateInventoryFolder`, which the target viewers send over UDP whatever AIS offers, and writes under the rule of point 8.

## Open questions (answered, see above)

1. **Object permission changes, and the rez after a transfer.** The asset check the region makes guards no permission. It covers
   the rez defect in point 12, and blocks resellers. (a) Refuse object permission changes through AIS. That is small, but Firestorm 7
   users then cannot set next-owner permissions on an object in inventory at all, and the defect stays. (b) Fix the rez as point 12
   says and remove the asset check. The service then decides permission changes with the shared item rules and the stored attachment
   list, and reads no asset. (c) Keep the check but record the pending transfer in inventory instead of reading the asset. That needs a
   new column, because `Flags` is overwritten by every viewer update. To be exact through a chain of gives it also needs the asset's
   per-part masks at give time, and it still leaves resellers blocked. **Recommended: (b), landed before the service serves item
   updates, so no interim refusal ships.** Point 12's one behaviour change is what to accept or reject: contents' restrictions become
   fixed in the parts at the first rez after a transfer.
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
7. **Cool VL Viewer** (supported, ADR 0022). *Updated 2026-11-21 after reading its stable source, 1.32.4.57 ([viewer-support.md](../../viewer-support.md#cool-vl-viewer-as-read)):* it does use AIS, by default (settings `UseAISForInventory` and `UseAISForFetching`, both 1), whenever the region offers `InventoryAPIv3`, and the requests it makes are create, slam-folder-links, remove, copy-library-category, purge, update of a category and of an item, fetch of an item, of a category's children, categories and subset (`?depth=` and `children=`), a category's links, the current outfit folder and `/orphans`. When AIS is not offered it falls back to the four `Fetch*2` capabilities and UDP. So, as far as its source goes, question 6 is not forced by it: it has a path when the region offers no AIS. **Documented**, not run against this service: whether each request gets the reply it expects is the owner's viewer pass.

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
- `OpenSim/Region/Framework/Scenes/Scene.Inventory.cs` (`UpdateInventoryItemAsset` 461, the zero-mask handling 494-506,
  `InventoryItemIsAttached` 375, `MatchInventoryRootPartStoredOwner` 385), `OpenSim/Region/CoreModules/Agent/AssetTransaction/AgentAssetsTransactions.cs:205-265`,
  `AssetXferUploader.cs:194-216`.
- Point 12: `Scene.Inventory.cs` (`CalcItemPermsFromInvItem` 697, `CalcItemPermsFromTaskItem` 740, `DeliverItem` 785, the
  first-rez reduction in `RezSingleObjectToWorld` 3543-3577, a copyable item kept after rez 3846-3860, the coalesced rez's stored
  permissions via `FindPermissions` 4081, the detach write `DoStoreKnownAsset` 3196), `SceneObjectGroup.cs` (`GetNewItemPermissions` 4495),
  `SceneObjectGroup.Inventory.cs` (`GetEffectivePermissions` 293, `GetEffectiveNextPermissions` 324), `SceneObjectPart.cs`
  (`ApplyNextOwnerPermissions` 5024, `Rationalize` 5059), `SceneObjectPartInventory.cs` (`ApplyNextOwnerPermissions` 1103),
  `AvatarFactoryModule.cs` (the appearance save, three seconds after a change, 656-740).
- Firestorm `indra/llinventory/llinventorydefines.h` (`II_FLAGS_OBJECT_SLAM_PERM` and the overwrite flags: when one is set "the
  inventory's permissions take precedence"), `llinventory.cpp` (`accumulatePermissionSlamBits`), `llpermissions.cpp:532` (every mask
  sent on every update).
- `OpenSim/Framework/Communications/Cache/LibraryRootFolder.cs`, `InWorldz/Halcyon/Startup/CommunicationsStartup.cs:96`,
  `OpenSim/Grid/UserServer/Main.cs:283`.
- LibreMetaverse 3.3.0 (`LibreMetaverse.InventoryAISClient`), for the test client.
- Related: ADR 0012, 0016, 0019, 0022, 0027, 0028, 0029; inventory/0001; AGENTS.md rules 1, 2, 5, 10 and 11.

## Amendment, 2026-11-27: point 12 measured in Second Life; Halcyon keeps its rule

Point 12 called the cut of a recipient's own object to the next-owner mask the recipient set "the defect", and described Second Life as doing it, from recollection. It was measured on 2026-11-26, with three accounts on the same Second Life viewer, and Second Life does cut the recipient's own object at the rez. This record's account of what Second Life does stands as a measurement now; its word "defect" was Halcyon's judgement and is kept as that, not as a finding about Second Life.

**What Second Life did.**

- *Contents.* A recipient's item and the rezzed object after a transfer with a no-copy item inside: the recipient's inventory item showed Modify and Transfer without Copy, with the same for the next owner. The rezzed object showed "You can modify this object" and a next owner of Modify, Copy and Transfer with Copy greyed out. After the recipient deleted the contents and opened the edit dialog again, and again after taking the object back, the next owner's Copy was no longer greyed. Whether the recipient's *own* copy bit comes back was not recorded.
- *Edit.* The recipient unticks Next owner Modify on the item. Second Life allows it before the first rez, with no message. At the rez the object says "You can't modify this object", its next owner has Copy and Transfer, and Modify is unticked and greyed: the recipient cannot modify their own object. A third account that is given the item and rezzes it sees the same.
- *Copy.* A copyable item rezzed once gave Modify, Copy and Transfer. The recipient then unticked Next owner Modify on the item in inventory (allowed, no message), and the **second** rez came out as "You can't modify this object", Modify greyed and unticked. The first rezzed copy was unaffected.

**What Halcyon does**, unchanged by this amendment: the contents case gives the same item permissions and the same next-owner column, and an edit before the first rez is allowed, as Second Life allows it; the first rez and the unaffected first copy are the same. The rez after the edit differs: Halcyon cuts each part's base and owner masks by the item's base and current permissions, never by its next-owner mask (`FirstRezPermissions`), so the recipient keeps Modify on every rez of their own object, and the next owner gets what the recipient set. The two cases above, the rez after the edit and the second rez of a copy, are the known difference.

**The owner decided on 2026-11-27 to keep Halcyon's rule on purpose.** The next-owner mask belongs to whoever gets the object *after* the recipient. It is the recipient's choice for that person, and it does not take away what the recipient has on an object they own. Second Life's rule makes a recipient lose Modify on their own copies by changing a setting meant for someone else, the loss is permanent once the object is taken back, and no content can depend on it. Nothing a recipient has is raised by Halcyon's rule: the edit is limited by a base the transfer already reduced. A resident who knows Second Life's rule finds their own copy keeps Modify, which is a gift and not a surprise. Point 12's decision, its steps 1 to 4 and the tests that pin them (`FirstRezPermissionsTests`, `TransferPermissionsTests`) stand. If the rule is ever aligned with Second Life's, `FirstRezPermissions` would cut the owner and base masks by the item's next-owner mask when the item is slammed, and those tests would change with it.

[compatibility.md](../../compatibility.md) keeps no list of permission differences from Second Life (its rows are changes an operator sees), so no row is added for this, and nothing here changes behaviour, so there is no upgrade item.
