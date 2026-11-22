# Inventory: what the viewers ask for, and what the region does

The survey behind [ADR inventory/0002](adr/0002-inventory-service-aisv3.md). It has three parts: the AISv3 requests the
target viewers make (ADR 0022), every inventory read and write the region makes, and every cache of inventory in the
region and every place that assumes the region is the only writer of a folder's version. Halcyon line numbers are at
commit `8e014421` (branch `modernize/dotnet11`, 2026-11-15).

Viewer source was read on 2026-11-15, one file at a time, from Firestorm's `FirestormViewer/phoenix-firestorm` `master`
at `50b54c51d0be` (the primary target) and Linden Lab's `secondlife/viewer` `develop` at `bff117789e74` (the protocol
reference). File names are under `indra/newview/` unless they say otherwise; "FS" and "LL" give the line in each.
Nothing here copies viewer code. Cool VL Viewer's source is a tarball on its maintainer's site, not a git repository; the 2026-11-15 read could not get at it, so this
survey did not check it. It was read on 2026-11-21 (stable 1.32.4.57): it uses AISv3 and requests `InventoryAPIv3`, `LibraryAPIv3` and the four `Fetch*2` capabilities (the
findings, with lines, are in `docs/viewer-support.md#cool-vl-viewer-as-read`); the numbered sections below are Firestorm's and Linden Lab's and were not re-read against it.
The line numbers are those of that `master`. The owner's release is Firestorm 7.2.5; the parts of this section re-checked against it on 2026-11-18 (the category-version rules of FIRE-33455 and
FIRE-33337 in `AISUpdate`, and `FetchCOF`) read the same there, a few tens of lines earlier; the rest was not re-read against 7.2.5.

## 1. The AISv3 protocol, as the viewers use it

### When a viewer uses AIS

Both viewers ask for `InventoryAPIv3` and `LibraryAPIv3` in the seed request (`AISAPI::getCapNames`) and use AIS when the
agent's **current region** offers `InventoryAPIv3` (`AISAPI::isAvailable`, `llaisapi.cpp` FS 64-75, LL 62-68).
Firestorm adds the setting `FSUseAis3Api`, which only has an effect outside Second Life; it defaults to on
(`app_settings/settings.xml`, key `FSUseAis3Api`, value 1). So Firestorm uses AIS on Halcyon as soon as a region offers it.
Every request is built on the capability URL of the agent's current region (`getInvCap`, `getLibCap`), so after a
crossing or teleport the viewer uses the new region's URLs.

Requests are LLSD (XML) over HTTP with a 180-second timeout (`AISAPI::HTTP_TIMEOUT`, FS 52, LL 50). A recursive fetch
asks for `depth=50` at most (`MAX_FOLDER_DEPTH_REQUEST`, FS 60, LL 58); the viewer expects the server to cap depth and
refuse what is too big.

**Which capability a library folder is asked of.** In Firestorm's AIS background fetch (`LLInventoryModelBackgroundFetch::bulkFetchViaAis`, `llinventorymodelbackgroundfetch.cpp`, the
calls to `AISAPI::FetchCategoryChildren` and `FetchCategorySubset`) the library capability is chosen only when the folder's owner is `ALEXANDRIA_LINDEN_ID` (`indra_constants.cpp`), which is Second Life's library
owner; only the legacy `bulkFetch` was changed to use the owner the login gave (`getLibraryOwnerID`). A library whose owner is any other id is therefore asked of the **inventory** capability, so that
capability has to answer for it. Halcyon's library has had that owner since ADR inventory/0005 (it was `11111111-1111-0000-0000-000100bba000`), so Firestorm asks `LibraryAPIv3`; the answer on the inventory capability stays as the fallback. When it does not (a `404`), `onAISFolderCalback` retries and then gives the folder the version 0, and `LLInventoryModel::cache` saves a folder only if its version is known
and it holds what it says, so the folder is empty in the viewer and fetched again at every login. Halcyon answers library ids on `InventoryAPIv3` (read-only), see [api.md](api.md#aisv3-viewer-port).

### Requests the target viewers make

| Request (`AISAPI::`) | Method and path under the capability | Body | Used for (caller) |
| --- | --- | --- | --- |
| `CreateInventory` | `POST /category/{parent}?tid={tid}` | `categories`, `items`, `links` arrays | **Creating a folder** (`LLInventoryModel::createNewCategory`, `llinventorymodel.cpp` FS 1088-1132, LL 1010): the viewer sends no folder ID and the server assigns one; this is the only folder-creation path Firestorm 7 has besides `CreateInventoryCategory`. **Creating links** (`link_inventory_array`, `llviewerinventory.cpp` FS 1540, LL 1428), which is how wearing records the current outfit. |
| `SlamFolder` | `PUT /category/{id}/links?tid={tid}` | `links` | Replacing every link in a folder: the current outfit folder when an outfit is replaced (`slam_inventory_folder`, FS 2253, LL 1857). |
| `RemoveCategory` | `DELETE /category/{id}` | none | Deleting a folder (`remove_inventory_category`, FS 1897, LL 1621). |
| `RemoveItem` | `DELETE /item/{id}` | none | Deleting an item or link (`remove_inventory_item`, FS 1800, LL 1558); taking off a worn item removes its link from the current outfit folder this way. |
| `PurgeDescendents` | `DELETE /category/{id}/children` | none | Emptying a folder, the Trash included (`purge_descendents_of`, FS 2001, LL 1695). |
| `UpdateCategory` | `PATCH /category/{id}` | the folder's LLSD (name, type, parent) | Renaming (`update_inventory_category`, FS 1730, LL 1513), `LLViewerInventoryCategory::updateServer` (FS 717, LL 674), changing a folder's type (`changeType`, FS 993, LL 911). |
| `UpdateItem` | `PATCH /item/{id}` | the item's LLSD, or a diff of it | Renaming and editing properties and permissions (`update_inventory_item`, FS 1609 and 1672, LL 1480 and 1492), and `LLViewerInventoryItem::updateServer` (FS 445-467, LL 455). **When the item's asset changed, the body carries `hash_id` (the upload's transaction ID) instead of `asset_id`** (FS 450-464): see "Saving an edited wearable", below. |
| `FetchItem` | `GET /item/{id}` (inventory or library capability) | none | Fetching one item (`LLInventoryModelBackgroundFetch`, `llinventorymodelbackgroundfetch.cpp` FS 1218-1230, LL 1551-1563). |
| `FetchCategoryChildren` | `GET /category/{id}/children?depth={n}` (inventory or library) | none | The background fetch of the whole inventory, recursively (`depth=50`) or one level (FS 1180, LL 1490). |
| `FetchCategorySubset` | `GET /category/{id}/children?depth={n}&children={id},{id}` | none | Fetching some children of a folder (FS 1123, LL 1424). |
| `FetchCOF` | `GET /category/current/links` | none | The current outfit folder with its links resolved (FS 483, LL 845). |
| `FetchCategoryLinks` | `GET /category/{id}/links` | none | An outfit folder's links (FS 453, LL 815). |
| `FetchOrphans` | `GET /orphans` | none | Items whose parent is missing, for Lost and Found (FS 1047, LL 1311). |
| `CopyLibraryCategory` | `COPY /category/{library folder}?tid={tid}` (`,depth=0` when not copying subfolders), header `Destination: {folder}`, on the **library** capability | none | Wearing a library outfit: it is copied into the agent's Clothing folder first (`LLAppearanceMgr::wearInventoryCategory`, `llappearancemgr.cpp` FS 3100, LL 2836). `COPY` is a non-standard HTTP method. |

### Requests the target viewers never make

- `FetchCategoryCategories` (`GET /category/{id}/categories`) is declared in both viewers' `llaisapi.h` and has no caller in
  the files read (`llinventorymodelbackgroundfetch.cpp`, `llinventorymodel.cpp`, `llviewerinventory.cpp`, `llappearancemgr.cpp`,
  `llinventoryfunctions.cpp`, `llinventorybridge.cpp`, `lloutfitgallery.cpp`, `lloutfitslist.cpp`, `llstartup.cpp`,
  `llinventorypanel.cpp`).
- Moving or copying an item, and moving a folder, through AIS. **Both viewers send these over UDP even when AIS is
  offered:** `LLViewerInventoryItem::updateParentOnServer` sends `MoveInventoryItem`, `LLViewerInventoryCategory::updateParentOnServer`
  sends `MoveInventoryFolder` (`llviewerinventory.cpp` FS 610 and 691), `move_inventory_item` sends `MoveInventoryItem` (FS 1578)
  and `copy_inventory_item` sends `CopyInventoryItem` (FS 1411), none with an AIS branch.
- Creating an item (a new notecard, script, gesture, landmark or calling card). `create_inventory_item` has an AIS branch only
  under `USE_AIS_FOR_NC`, which is not defined (FS 1288-1330: "not yet implemented within AIS3"), so it sends UDP
  `CreateInventoryItem`.
- LibreMetaverse 3.3's AIS client (`LibreMetaverse.InventoryAISClient`) can do more than the viewers: move and copy items,
  put and copy a folder's children, delete a folder's links, and empty the Trash at `/category/trash/children`. A harness test
  that uses those is testing more than a viewer needs.

### Responses

A response is an LLSD map. What the viewers read from it (`AISUpdate`, `llaisapi.cpp` FS 1060-1870):

- **A category** has `category_id`, `parent_id`, `name`, `type_default` (the folder type), `agent_id`, `version`, and, in a
  fetch, `_embedded` with `categories`, `links` and `items` maps keyed by ID. The viewer trusts a folder's descendant count, and
  so its version, only when all three of `categories`, `links` and `items` are present (`parseDescendentCount`); for an outfit or
  the current outfit folder `links` alone will do. It sets the version only from a fetch whose depth reached the folder.
- **An item** has `item_id`, `parent_id`, `asset_id`, `type`, `inv_type`, `flags`, `name`, `desc`, `created_at`, a `permissions`
  map and a `sale_info` map (the labels are in `indra/llinventory/llinventory.cpp`); a link has `linked_id` in place of
  `asset_id`, and its target in `_embedded` (`item` or `category`).
- **What changed**, at the top level: `_created_items`, `_created_categories` (the IDs the callbacks get; a created folder's ID
  comes from here), `_updated_category_versions` (a map of folder ID to its new **absolute** version), `_categories_removed`,
  `_category_items_removed`, `_removed_items` and `_broken_links_removed`.
- `_links` (the HAL links Second Life sends) is read by neither viewer, nor by LibreMetaverse.

**Versions.** Firestorm applies `_updated_category_versions` only when the new version is higher than the one it holds, because
"category versions only ever go up on the server" (FS 1811-1850, FIRE-33455); a lower version is ignored with a warning, and a
fetched folder with a version lower than the viewer's makes it refetch (FS 1384-1400, FIRE-33337). Linden Lab's viewer adopts
whatever AIS says. For its own UDP operations the viewer does the bookkeeping itself: `LLInventoryModel::accountForUpdate`
adds one to the version of each folder it changed (`llinventorymodel.cpp` FS 2881-2917). So the server has to raise each
folder an operation touches by exactly one, and never lower a version.

**Errors** (`InvokeAISCommandCoro`, FS 856-1000). `410 Gone` on a delete means the object is already gone: the viewer refetches
the parent. `403 Forbidden` on a fetch means the result was too big: with a depth above 0 the viewer retries at a lower depth,
with depth 0 it shows "inventory limit reached". Anything else is logged and the response body is parsed anyway, so a failure
that carries the object as stored corrects the viewer's copy. When a recursive fetch fails the background fetch asks for the
folder and its content separately, and after a second failure marks the folder failed with version 0
(`onAISFolderCalback`, FS 838-862), so it shows empty until something fetches it again.

### Saving an edited wearable, with AIS

Firestorm saves a wearable (shape, skin, clothing) by uploading the new asset over UDP (`AssetUploadRequest`, then Xfer) with a
transaction ID (`LLViewerWearable::saveNewAsset`, `llviewerwearable.cpp` FS 581), and then updating the item with that
transaction ID (`llagentwearables.cpp` FS 346-351). With AIS that update is `PATCH /item/{id}` with `hash_id`; without AIS it is
UDP `UpdateInventoryItem` with the transaction ID (`llviewerinventory.cpp` FS 470-484). Gestures do the same when the region
does not offer `UpdateGestureAgentInventory`, which Halcyon does not (`llpreviewgesture.cpp` FS 1126-1232). The asset ID is
derived: `UUID.Combine(transaction ID, secure session ID)`, which Halcyon computes the same way
(`AgentAssetsTransactions.cs:227`). Today the region keeps such an upload in memory until the UDP update arrives, then gives the
asset a random ID and stores it (`AgentAssetsTransactions.RequestUpdateInventoryItem`, lines 205-265; `AssetXferUploader.SendCompleteMessage`
stores at completion only when the viewer set `StoreLocal`, lines 194-216). A grid-side service never sees that upload.

## 2. Every inventory read and write the region makes

All of them go through `CachedUserInfo` (`src/Halcyon.Framework/Communications/Cache/CachedUserInfo.cs`) or straight to
`IInventoryProviderSelector`, to `CheckedInventoryStorage` (the folder rules) or the unchecked `MySqlInventoryStorage`, and
to MySQL. The region opens the inventory database itself (`[Inventory] inventory_connection_string`, ADR 0029). Each UDP
inventory write from one viewer runs on that viewer's single "Inventory Writes" thread (`LLClientView.cs:604` and the
`HandleInventoryWrite` handlers at 4920-4935), so the region's writes for one agent are applied in order.

"Bumps" says which folder versions change in the store today (section 3 has the defects). "Waits" says who waits on it.

| Operation | Entry point | Store calls | Bumps | Waits |
| --- | --- | --- | --- | --- |
| Login: system folders, root repair, skeleton (**user server**, not the region) | `LoginService.GetInventorySkeleton`, `InventoryAccountMaintenance` | `GetTopLevelFolders`, `CreateFolder`, `SetFolderParent`, `GetInventorySkeleton` | the root, once per folder created; `SetFolderParent` none | the login |
| New account (**user server**) | `UserProfileManager.CreateInventorySkel` | `CreateFolder` (21 folders) | the root | account creation |
| UDP `CreateInventoryFolder` | `Scene.HandleCreateInventoryFolder` → `CachedUserInfo.CreateFolder` | checked `CreateFolder` (rules), `REPLACE` with version 1 | parent +1 | no one (UDP) |
| UDP `UpdateInventoryFolder` | `HandleUpdateInventoryFolder` → `UpdateFolder` | checked `SaveFolder`: stores the **name only** (`MysqlStorageImpl.updateInventoryFolder`, 801) | folder +1 | no one |
| UDP `MoveInventoryFolder` (sent even with AIS) | `HandleMoveInventoryFolder` → `MoveFolder` | checked `MoveFolder` | **new parent +2, old parent +0** (defect) | no one |
| UDP `RemoveInventoryFolder`, `PurgeInventoryDescendents` | `HandlePurgeInventoryFolder`, `HandlePurgeInventoryDescendents` | checked `PurgeFolder` / `PurgeFolderContents`, in a transaction | parent +1 / folder +1 | no one |
| UDP `CreateInventoryItem` (sent even with AIS); `LinkInventoryItem` (**retired**, brief 19: the message is dropped and made nothing since, so only the first applies) | `Scene.CreateNewInventoryItem` | `AddItem` → checked `CreateItem`, `REPLACE`; in the current outfit folder, first deletes every folder link there and calls `UpdateFolder` | parent +1; COF +1 per link deleted, +1 for the update | no one |
| UDP `UpdateInventoryItem` | `Scene.UpdateInventoryItemAsset` (`Scene.Inventory.cs:461`) | unchecked `SaveItem`; with a transaction, `AgentAssetTransactions` stores the asset and then saves | parent +1 | no one |
| UDP `CopyInventoryItem` (sent even with AIS), library included | `Scene.CopyInventoryItem` (1003) | `AddItem` | destination +1 | no one |
| UDP `MoveInventoryItem` (sent even with AIS) | `Scene.MoveInventoryItem` (1112, 1121) | checked `MoveItem` / `ModifyAndMoveItem` → `updateInventoryItem` | **new parent +1, old parent +0** (defect) | no one |
| UDP `RemoveInventoryItem`; `RemoveInventoryObjects` (**retired**, brief 19: the message is dropped) | `Scene.RemoveInventoryItem` (1579) | unchecked `PurgeItem` | parent +1 | no one |
| UDP `FetchInventoryDescendents`, `FetchInventory` (**retired**, brief 19: dropped, one Debug line per type and one alert per circuit) | `HandleFetchInventoryDescendents`, `HandleFetchInventory` (deleted) | `GetFolder`, `GetItem`; the version is read from the store | none | the viewer |
| UDP `ActivateGestures`, `DeactivateGestures` | `GesturesModule` | `ActivateGestures` → `updateInventoryItem` per gesture | parent +1 per gesture; **the viewer does not count it** | no one |
| Rez from inventory | `Scene.RezObject` (UDP `RezObject`) | `FindItem`; a no-copy item `DeleteItem` (3858) | parent +1 (no-copy) | the avatar, for the object |
| Take, take copy, return, delete to Trash | `DeRezObjects` → `CopyItemsToFolder` (2756, 2811), `PerformSaveToExistingUserInventoryItem` (2970) | `AddItem`, or `UpdateItem` for a take back into the same item | destination +1 | the avatar, for the item |
| Attach from inventory | `RezSingleAttachment`, `RezMultipleAttachments` | `FindItem` and the rez path | as rez | the avatar (wearing) |
| Attach from the world | `AttachObjectAssetStore` (3322) | `AddItem` | destination +1 | the avatar |
| Detach to inventory | `DetachSingleAttachmentToInv` → `DoStoreKnownAsset` (3236) | asset stored, then `UpdateItem` | parent +1 | the avatar |
| Drop an attachment | `DetachSingleAttachmentToGround` (4540) | checked `PurgeItem` | parent +1 | the avatar |
| Buy an object or its contents | `Scene.PerformObjectBuy` (`Scene.cs:5701`) | `AddItem` | destination +1 | the buyer |
| Give inventory (offer accepted), decline | `InventoryTransferModule`, `Scene.GiveInventoryItem` → `DeliverItem` (816, 824), `GiveInventoryFolder` (962); decline: `MoveItemToTrash`, `MoveFolder` to Trash (`InventoryTransferModule.cs:359`, 366) | recipient `AddItem` / `CreateFolder`; sender `DeleteItem` for no-copy; unchecked `SendItemToTrash` | recipient folder +1 per item; sender parent +1 | the recipient |
| Task inventory to agent inventory | `MoveTaskInventoryItem(s)` (drag out of a prim, `llGiveInventory`), `llGiveInventoryList` (1938, a new folder) | `AddItem`, `CreateFolder` | destination +1 | the script or the viewer |
| Script into a prim from inventory | `Scene.RezScript` (2141) | `DeleteItem` for no-copy | parent +1 | no one |
| Uploads | `NewFileAgentInventory` capability; UDP Xfer with create (`AssetXferUploader.cs:317`) | `AddItem` | destination +1 | the uploader |
| Notecard and script saves | `UpdateNotecardAgentInventory`, `UpdateScriptAgent` → `CapsUpdateInventoryItemAsset` (200) | `UpdateItem` | parent +1 | the editor |
| `CopyInventoryFromNotecard` | `InventoryCapsModule` | `AddItem` | destination +1 | the viewer |
| The four read capabilities | `InventoryCapsModule`: `FetchInventoryDescendents2`, `FetchLibDescendents2` (one handler, two worker threads per agent), `FetchInventory2`, `FetchLib2` | `GetFolder`, `GetItem`, the in-memory library | none | the viewer |
| Current outfit sync (**removed**, brief 19, with the two messages that fed it; `[AvatarFactory] EnableCOFSync` is ignored) | `AvatarFactoryModule.BuildCOF` (`OnLinkInventoryItem`, `OnPreRemoveInventoryItem`) | `UpdateFolder`, `AddItem`, `DeleteItem` | COF +1 per write | no one |
| Groups: notice attachments | `FlexiGroupsModule` → `GetGroupsProvider` (no folder rules) | `CreateFolder`, `CreateItem` in a root owned by the group | the group's folders | the sender |
| Inventory archive load and save | `InventoryArchiveReadRequest` (its `Execute` throws `NotImplementedException` before writing), `InventoryArchiveWriteRequest` | `CreateFolder`, `AddItem`; reads | as create | the operator |
| Reads only | permissions checks (`PermissionsModule`), asset requests for inventory items (`LLClientView.cs:12047`), bots (`BotManager.cs:334`, 374), OAR save (`ArchiveWriteRequestPreparation.cs:287`), calling-card checks | `GetItem`, `GetFolder` | none | varies |

The dormant `CreateInventoryCategory` handler (`InventoryCapsModule.cs:1428`, registration commented out at 219) answers with
the viewer's requested folder ID while creating a folder under a different, random ID; it is to be deleted, not fixed.

## 3. Folder versions in the store today

- Every increment is already one SQL statement, `update inventoryfolders set version=version+1 where folderID = ?`
  (`MysqlStorageImpl.IncrementSpecifiedFolderVersion`, 785), so two writers cannot lose an increment there. It runs on the
  same connection as the change it records, in a transaction only for the two purges; it does not return the new value.
- `MySqlInventoryStorage.SaveFolder` (132) does `folder.Version++` on the caller's copy before storing the name; the stored
  increment is the SQL one. The C# increment only makes the caller's copy guess the new version. `AvatarFactoryModule` adds one more
  guess (`CurrentOutfitFolder.Version++`, 236) and then sends that copy to the viewer (`SendInventoryFolderDetails`, 199).
- `moveInventoryFolder` (832-850) sets `folder.ParentID = parentId` before it increments "the old and the new parent", so it
  increments the new parent twice and the old parent never.
- `MySqlInventoryStorage.MoveItem` (246) sets the item's folder and calls `updateInventoryItem`, which increments only the
  item's (new) folder; the folder it left is not incremented.
- `addInventoryFolder` writes the folder with `REPLACE` and the version the caller set (1 for a new folder). The folder rules
  (`InventoryFolderRules`) now refuse a create with an existing ID; that check is all that keeps `REPLACE` from overwriting a row.
- The column is `version int(11)` (`database/halcyon-core-base.sql:520`), but `InventoryFolderBase.Version` is a `ushort`
  (`src/Halcyon.Framework/InventoryFolderBase.cs:90`) and the reader casts (`MysqlStorageImpl.cs:540`), so a folder bumped past
  65,535 times reads back lower. Firestorm then ignores or refetches (section 1). `InventoryFolderBase` is an XML-serialized type
  (`XmlSerializationGuardTests`, `SerializableInventory`).
- The login's `cof_version` is the avatar's appearance serial (`UserLoginService.cs`), not the current outfit folder's
  version. Documented for Firestorm 7.2.5, unchanged on master 26.4.0: the viewer **never reads it** from the login
  response; the name occurs only in the server-side-baking request, which Halcyon does not have (ADR 0022 point 4).
  What a viewer compares at login is each folder's `version` in `inventory-skeleton` with its cache
  ([new-accounts.md](new-accounts.md#what-the-viewer-does-with-cof_version-documented-for-firestorm-725)). Other viewers
  were not read.

## 4. Caches of inventory in the region, and single-writer assumptions

| What | Where | What it holds | Safe with a second writer? |
| --- | --- | --- | --- |
| Folder-by-type cache | `CachedUserInfo._folderTypeCache` (91), filled by `FindFolderForType` (633-685), never cleared (`DropInventory` has no caller) | the whole `InventoryFolderBase` of the folder for each type, **or the root when no folder of that type exists** | The ID is safe for system folders: the folder rules forbid moving, re-typing or removing them, for every writer. The cached version, name and contents are not. The root fallback goes stale when another writer later creates a folder of that type. |
| Calling-card names | `CachedUserInfo._namesOfCallingCardsInCallingCardsFriendsAllFolder` (82-300) | names of the calling cards in Calling Cards/Friends/All, read once | Already stale with one writer: nothing refreshes it after a delete. It only stops a duplicate calling card being created. Not a version cache. |
| Fetch failure lists | `InventoryCapsModule.m_blackListedFolders`, `m_BlacklistedItems` (919, 1138) | failure counts per folder and item, per agent | Soft state; it moves with the read capabilities. |
| Library | `LibraryRootFolder` (`CommunicationsStartup.cs:96`, and the user server's `Main.cs:283`) | the whole library, from `bin/inventory/Libraries.xml`; every version was 1 when this survey was made (now a hash of what the folder holds) | Read-only, so yes. Each process loads its own copy from the same files. |
| Current outfit build | `AvatarFactoryModule._currentlyWaitingCOFBuilds` | pending link changes, with a copy of the COF and a guessed version | **Removed** (brief 19): it ran only with `EnableCOFSync`, which nothing reads now. |

Not caches but relevant:

- `CachedUserInfo.FindFolderForType` throws `InventoryStorageException` for an account without a root, where the storage below
  it returns null. `AddItem` with no folder, and both `GetCurrentOutfitFolder` copies (`AvatarFactoryModule.cs:113`,
  `Scene.Inventory.cs:1267`), call it again from inside their own `catch`, so for such an account the exception escapes them.
  The login repairs a missing root, so this is reached only for an account damaged during a session.
- `Scene.CreateNewInventoryItem` keeps one folder link in the current outfit folder by deleting the others. Viewers that use
  AIS manage that folder themselves (`SlamFolder`, `RemoveItem`), and the region never sees those requests.
- The item-update rules (`Scene.UpdateInventoryItemAsset`, 461-570) need two things outside inventory when the permissions of an
  object change: whether the item is worn as an attachment (`InventoryItemIsAttached`, 375, the avatar's appearance in the
  scene) and whether the object asset still names the item's owner (`MatchInventoryRootPartStoredOwner`, 385, which deserializes
  the asset with the region's serializers; it stops a next-owner permission change on an item given and not yet rezzed).
  *Added 2026-11-15:* the asset check guards no permission. It covers a defect in the first rez after a transfer, which treats the
  item's current next-owner mask as the transfer's, so an edit made before the rez cuts the recipient's own object. A copyable
  item never passes the check, because rezzing it leaves the item and its asset unchanged. The fix, and the removal of the check,
  are ADR inventory/0002 point 12.
- Aperture's registration: `AssetCapsModule.RegisterCaps` (131) sends `ADDCAP` synchronously with no timeout set (so
  `WebRequest`'s 100 seconds), and `DeregisterCaps` (275) sends `REMCAP` from inside `CapabilitiesModule.RemoveCaps`, which holds
  `m_syncRoot` while it raises `OnDeregisterCaps` (`CapabilitiesModule.cs:126-142`). Both break the rule that no lock is held
  across a network call and every call has a timeout (ADR 0029 point 5); the inventory service must not copy that part.
- Capabilities exist per circuit, not per root agent: every region the viewer has a circuit with, child agents included, makes a
  `Caps` and raises `OnRegisterCaps` (`AvatarConnectionManager.cs:165`), and removes it when the circuit closes.
