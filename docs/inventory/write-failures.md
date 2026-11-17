# A failed inventory write fails the operation

Handoff brief 36. This page is the audit of every caller of an inventory write, the policy each one follows when the
write fails, and the test that pins it. It is written for the reader who changes one of these callers, or reviews the
change, and asks "what happens here when the store does not complete a write?".

Status of this page: the audit and the policy of the region-side callers are as built in the first
session of brief 36. The store's own change (`MysqlStorageImpl.Write` throws), the removal of the read-backs and the
rest of the documentation are the second session; where a row says "stage 3" it is not done yet.

## The defect

`MysqlStorageImpl.Write` is the one place every inventory write of the MySQL storage runs (item add, update and delete;
folder add, update, move, purge-contents and purge). It reruns the whole transaction on a MySQL deadlock (up to eight
attempts, ADR inventory/0003 point 5). Any other exception, and the eighth deadlock, used to be **logged and answered
with an empty set of folder versions, as if the write had worked.** A caller could not tell a failed write from a write
that raised no folder, and most callers did not try: the viewer was told nothing, a no-copy item's original was deleted
after a copy that was never made, a payment followed an item that was never created.

## The policy

1. **A failed write throws the existing `OpenSim.Framework.InventoryStorageException`** (plain, not a subclass), with
   the fixed message "The inventory store did not complete the change." and no inner exception, no error details, no SQL,
   no name, no id. The cause is logged once, at the throw site (stage 3). A refusal is one of its three subclasses
   (`InventoryObjectMissingException`, `InventorySecurityException`, `InventoryRuleException`); a caller that must tell
   a failure from a refusal lets those three through and acts on the plain one.
   `InventoryWriteGuard.IsFailure` is that test.
2. **An empty result is not a failure.** A write that has nothing to write (an item with no folder; a folder row that is
   gone) still returns an empty set. "Failure" is exactly "the transaction did not commit".
3. **AISv3 answers `503`** with "The inventory store did not complete the change.", not `500` (`500` is a bug in the
   service). A request that makes several store calls is not rolled back when a later call fails: each completed call is a
   whole, versioned change, and the `503` tells the viewer to refetch.
4. **A viewer-facing handler logs one line (ids, never the exception) and alerts the viewer** with "Your inventory could
   not be updated. Please try again later." (`InventoryWriteGuard`, `OpenSim/Region/Framework/`). Two handlers also send
   the stored item again so the viewer snaps back (item update, item move).
5. **Scripts, bots and the region's own sequences never receive the exception.** The `Scene` methods a script calls return
   what they already return for "could not" (null, or `UUID.Zero` with `reason = "user"`), with one log line. A script is
   never stopped by a storage failure.
6. **A sequence of store calls stays consistent.** Add then delete the no-copy original (`DeliverItem`): if the delete
   fails the recipient's copy is purged and the give fails; if that purge fails too, one error line names both items and
   both agents ("possible duplicate of a no-copy item"). Rez or take from inventory, then delete the no-copy original: the
   object exists already; a failed delete logs the same line and the rez carries on. A take into inventory that cannot
   store the item leaves the object in the scene and visible: `AsyncSceneObjectGroupDeleter` deletes only the objects whose copy was stored
   and restores the others (T1). The multi-call loops in `MySqlInventoryStorage` (`PurgeFolders`, `PurgeItems`, the gestures) stop at the first
   failure and let it propagate: the calls already made stand (each is a whole, idempotent change) and the caller's retry
   completes the rest.
7. **The login fails rather than guesses.** An `InventoryStorageException` from `PrepareForLogin` is caught by
   `LoginService`, which answers `CreateLoginInventoryFailedResponse()` (outcome `inventory_failed`). There is no retry in
   the process: the write has already rerun a deadlock eight times. The next login adds what is missing.
   `UserProfileManager.AddUser` that cannot create the skeleton purges what it made, logs one line and returns
   `UUID.Zero`; the first login builds the inventory.
8. **The user data layer is audited, not changed.** `UpdateUserAttachments` and `UpdateBotAttachments` throw and are
   atomic. `UpdateUserAppearance` and `AddOrUpdateBotOutfit` wrap them in `catch (Exception e) { m_log.Error(...) }` and
   return normally: **the same defect in another layer**, not changed here.

## Part 1: the audit

"Before" is what the code did when the store swallowed. "Policy" is the number above (or what the row does). Lines are
at the commit the first session branched from (`3c92fa39`); find a row by the quoted call if a line has moved. "Read"
means I read the code around the call; no row is "not read". Test names are in `tests/Halcyon.IntegrationTests/` unless
another project is named.

### The storage layer

| # | Where | Call | Before | Policy / now |
| --- | --- | --- | --- | --- |
| S1 | `MysqlStorageImpl.cs` `Write` (the one place) | eight call sites: `addInventoryItem`, `updateInventoryItem`, `deleteInventoryItem`, `addInventoryFolder`, `updateInventoryFolder`, `moveInventoryFolder`, `deleteFolderContents`, `deleteInventoryFolder` | logs `{what} failed: {e}` (whole exception) and returns the empty set | stage 3: throws the plain exception, logs type, `Number` and `SqlState` only |
| S2 | `MysqlStorageImpl.addInventoryFolder` | zero folder ID | logs, returns the empty set | stage 3: `InventoryRuleException("ZeroFolderId", ...)`, as the checked storage does |
| S3 | `MysqlStorageImpl.deleteInventoryFolder` | `getFolderHierarchy` returns null on a database failure, then used inside the lambda | `NullReferenceException` inside the transaction, swallowed | stage 3: throws the plain exception before the transaction opens |
| S4 | `MysqlStorageImpl.deleteFolderContents(conn, id)` | the same `getFolderHierarchy` | as S3, inside the transaction | rolls back, thrown by `Write` (a bug in our code logs its full exception) |
| S5 | `MysqlInventoryStorage.PurgeFolders`, `PurgeItems`, `ActivateGestures`, `DeactivateGestures` | loops of single writes | swallowed per item | stop at the first failure and propagate (policy 6) |
| S6 | `CheckedInventoryStorage.PurgeItems`, `MysqlInventoryStorage.GetItems` | `PurgeItems` calls `_storage.GetItems`, which the MySQL storage throws `NotImplementedException` for | | **Pre-existing and dead: reported, not fixed** (hypothesis 4). Likewise `SendFolderToTrash` / `SendItemToTrash` dereference a null trash folder |

### AISv3 (the inventory service)

| # | Where | Call | Before | Policy / now |
| --- | --- | --- | --- | --- |
| A1 | `AisService.cs` 727, 734 (`SlamLinks`: `PurgeItem`, `CreateItem`), 784 (`CreateFolder`), 828 (`PurgeItem`), 871 (`SaveFolder`), 893 (`PurgeFolder`), 916 (`PurgeFolderContents`), 939 (`PurgeItem`), 1005 (`ModifyAndMoveItem`), 1010 (`SaveItem`), 1067 (`CreateFolder`, library copy), 1097 (`CreateItem`, library copy) | every write of the service, through `CheckedInventoryStorage` | an empty result was read as failure by `Expect` (`WriteFailed`, 503); a throw escaped `Handle` to `AisEndpoints`, which answered 503 "could not be reached" and logged the whole exception | policy 3: `Handle` has a last `catch (InventoryStorageException)` after the three refusals (404, 403, 403), answering 503 with the fixed body and one log line with the agent id; `Expect` stays for the race (a folder removed between the check and the write). Tests in the table below |

### The viewer's UDP and caps handlers

| # | Where | Call | Before | Policy / now |
| --- | --- | --- | --- | --- |
| H1 | `Scene.PacketHandlers.cs` `HandleCreateInventoryFolder` | `CachedUserInfo.CreateFolder`, result ignored | a refusal logged by the rules, nothing sent | policy 4 |
| H2 | `HandleUpdateInventoryFolder` | `UpdateFolder` | `false` logged | policy 4 (a refusal keeps its log line, no alert) |
| H3 | `HandleMoveInventoryFolder` | `MoveFolder` | `false` logged | policy 4 |
| H4 | `HandlePurgeInventoryDescendents`, `HandlePurgeInventoryFolder` (LongIO pool) | `PurgeFolderContents`, `PurgeFolder` | `false` logged | policy 4 |
| H5 | `Scene.Inventory.cs` `AddInventoryItem(IClientAPI, item)`; callers `FriendsModule` (calling card), `InventoryTransferModule` (decline) | `userInfo.AddItem` | silent | policy 4: the viewer is told, nothing is sent as created |
| H6 | `UpdateInventoryItem` (UDP; `HandleWithInventoryWriteThread`) | `userInfo.UpdateItem` | silent | policy 4, and the stored item is sent again |
| H7 | `MoveInventoryItem` (UDP) | `ModifyAndMoveItem`, `MoveItem` inside `catch (Exception e)` that logged `{e}` | logged | policy 4, and the stored item is sent again |
| H8 | `CreateNewInventoryItem` (link, copy, create) | `userInfo.AddItem`; the COF clean-up `DeleteItem` is in a `catch (InventoryStorageException)` | add silent; clean-up logged a warning with the exception | policy 4 for the add; the clean-up logs ids only and carries on |
| H9 | `RemoveInventoryItem` (UDP delete) | `userInfo.DeleteItem` | silent | policy 4 |
| H10 | `CapsUpdateInventoryItemAsset` (caps) | `userInfo.UpdateItem` after the asset was stored | silent | policy 4: an empty `UpdateItemResponse` |
| H11 | `FixupItemFlagsOnWearableTypeMismatch` | `uinfo.UpdateItem` inside `catch (Exception e)` | logged | already guarded (a failure is a failed hot-patch: returns false) |
| H12 | `InventoryCapsModule.UploadCompleteHandler`, `ObjectUploadComplete`, `CopyInventoryFromNotecard` | `Scene.AddInventoryItem(agent, item)` | silent; the upload charge used to be applied **before** the add: it now follows the stored asset and the stored item (`ACapsUploadWhoseItemTheStoreFailsToWriteIsNotChargedFor`); a charge that throws after that is logged (type only), the viewer is told, the upload stands | policy 4 per call; a failed add sends nothing as created |
| H13 | `GesturesModule.ActivateGestures`, `DeactivateGesture` | `provider.ActivateGestures`, `DeactivateGestures` | silent | policy 4 and 6 (stops at the first failure) |
| H14 | `InventoryTransferModule.TaskInventoryOfferDecline` | `MoveItemToTrash`, `AddInventoryItem`, `MoveFolder` | silent | policy 4: "Unable to decline received inventory." |
| H15 | `Scene.PerformObjectBuy` (`AvatarCurrency` charges **after** it returns true) | case 2: `userInfo.AddItem`; case 3: `MoveTaskInventoryItems` | silent | case 2: policy 4 and returns false, so no charge; case 3: see the owner list |

### Takes, rezzes, attachments, derez

| # | Where | Call | Before | Policy / now |
| --- | --- | --- | --- | --- |
| T1 | `CopyItemsToFolder` (take, return, delete to inventory, god take copy), 2 `AddItem`; the loops `PerformInventoryDelete`, `PerformInventoryReturn`, `PerformTake` | `inventoryOwner.AddItem` | silent: the object was deleted from the scene after a write that did not happen | **per object**: `Scene.StoreToInventory` stores unit by unit (one item for an owner's objects, one per returned object, one item for a take) and reports which groups were stored; `AsyncSceneObjectGroupDeleter` deletes **only those** from the scene and calls `SceneObjectGroup.RestoreAfterFailedDerez` on the rest (not deleted, not being derezzed, back on the backup list, sent to every viewer again, because `DeleteToInventory` had already told the viewers the objects were gone), then alerts once for the request. A stored copy is deleted-from-scene and an unstored one is restored, so a no-copy object is never in two places. **Limit: a script that serializing the object stopped (derez serialization stops scripts) stays stopped on a restored object; the script engine has no restart for it. Reset the object.** Tests: `ATakeTheStoreFails...`, `AReturnOfTwoObjects...` |
| T2 | `PerformSaveToExistingUserInventoryItem` | `uInfo.UpdateItem` | silent | as T1 |
| T3 | `DoStoreKnownAsset` (attachment save, also at logout) | `userInfo.UpdateItem`, then `DeleteSceneObject` when `forDeletion` | silent | the asset-failure pattern: log, alert, return (the attachment stays) |
| T4 | `AttachObjectAssetStore` (stores an item for a new attachment) | `userInfo.AddItem` | silent | policy 4, returns `UUID.Zero` |
| T5 | `RezObject` (the full overload, `success && !BypassPermissions`, not for an attachment), `RestoreObject` (`success && !BypassPermissions`) | `userInfo.DeleteItem(item)` of the no-copy original, after the object exists | silent | policy 6(b): one error line naming the item and agent, the rez carries on |
| T6 | `RezScript` (`!fromLibrary`, no-copy) | `userInfo.DeleteItem(item)` after the script was added | silent | policy 6(b) |
| T7 | `DetachSingleAttachmentToGround` (`RunAttachmentOperation` lambda) | `CheckedDeleteItem` | silent | one error line, no `SendRemoveInventoryItem` for an item still stored |
| T8 | `AvatarFactoryModule.BuildCOF.TimerExpired` -> `CreateLink`, `RemoveLink` (a `System.Threading.Timer` callback) | `userInfo.AddItem`, `DeleteItem` | silent; **after this brief an unguarded throw on a timer thread ends the process** | the callback catches the plain failure, logs ids, and always runs `_clear` |

### Sequences

| # | Where | Call | Before | Policy / now |
| --- | --- | --- | --- | --- |
| Q1 | `Scene.DeliverItem` (give; also group notice delivery with `senderUserInfo == null`) | `recipientUserInfo.AddItem(copy)`, then `senderUserInfo.DeleteItem(item)` of a no-copy original | both silent: the recipient had a copy and the sender kept the original | policy 6(a). Tests in the table below |
| Q2 | `Scene.CheckDeliverGroupItem` (group notice delivered to a recipient; `FlexiGroupsModule.DeliverGroupInventory` calls it) | `recipientUserInfo.AddItem` | silent | returns null, which `HandleGroupNoticeAccept` already answers with "Attachment not saved - delivery failed." and an error line; **no `FlexiGroupsModule` change** |
| Q3 | `Scene.GiveInventoryFolder` | `recipientUserInfo.CreateFolder` (now throws) then `GiveInventoryFolder`/`GiveInventoryItem` recursion | silent | returns null with one log line |
| Q4 | `AssetXferUploader.DoCreateItem` | `userInfo.AddItem`, then `ApplyUploadCharge` | silent; the charge followed a failed add | policy 4; no charge when the add fails (the add is **before** the charge here) |
| Q5 | `AgentAssetsTransactions.RequestUpdateInventoryItem` | `userInfo.UpdateItem` on the inventory write pool, then `waitEvent.Set()`; the calling thread `waitEvent.Wait()` with no timeout | silent | **a hang if `UpdateItem` throws**: `Set()` in a `finally`, the failure guarded (policy 4). Tests in the table below |

### Scripts and bots

| # | Where | Call | Before | Policy / now |
| --- | --- | --- | --- | --- |
| X1 | `Scene.MoveTaskInventoryItem(agent, client, folder, part, item, silent, out reason)`; callers `ClientMoveTaskInventoryItem` (UDP), `LSLSystemAPI` 5569, `BotClient` 335 (through the 4-argument overload), `LSLSystemAPI` 3508, 8633 (prim to prim, no user inventory: not a caller of a write) | `AddInventoryItem(agent, item)` | silent | policy 5: returns null with `reason = "user"`; the no-copy item stays in the prim |
| X2 | `Scene.MoveTaskInventoryItems`; callers `LSLSystemAPI` 8650, `PerformObjectBuy` case 3 | `profile.CreateFolder` (now throws), the loop above | silent | policy 5: `UUID.Zero`, `reason = "user"` |
| X3 | the library and the bots | `BotManager` 334 and 374 read (`GetProvider().GetItem`); no library class calls a write | | **no write** |

### Groups

| # | Where | Call | Before | Policy / now |
| --- | --- | --- | --- | --- |
| G1 | `FlexiGroupsModule.StoreGroupItem`, `FindCreateGroupStorage` | `storage.CreateFolder`, `CreateItem`, then a read-back (`FindItem`, retried once) | the read-back proved the write | already catches the plain exception and refuses the notice; stage 3 removes the read-back. **Not touched in session 1: another session edits this file** |
| G2 | `FlexiGroupsModule.PurgeGroupItem` | `PurgeItem` inside `catch (Exception)` | logged | already guarded |
| G3 | `FlexiGroupsModule` `OnInstantMessage` (the `|`) | | the brief 33 review fixed it (no bar or null message: logged, alerted, nothing stored) | confirmed covered by `GroupNoticeTests` (the test names are in the report) |
| G4 | recipient delivery | see Q2 | | |

### Login and accounts

| # | Where | Call | Before | Policy / now |
| --- | --- | --- | --- | --- |
| L1 | `InventoryAccountMaintenance.RepairRoot` 87, 97, 104, 112 (`CreateFolder`, `SetFolderParent`) | | create swallowed; `RequireStored` read back | stage 3 removes `RequireStored`: the create throws, `LoginService` refuses the login. **The no-folders branch takes its partial tree back** (`PurgeFolder` of the skeleton's root, one transaction) before rethrowing, because a half skeleton is one zero-parent root that the repair would never complete; the next login builds a whole one (`AnAccountWithNoFoldersWhoseSkeletonStopsHalfWay...`). The "no type-8 folder" branch creates one folder (nothing half-made) and the `SetFolderParent` moves are each idempotent: a failure part-way is finished by the next login |
| L2 | `InventoryAccountMaintenance.EnsureSystemFolders` 236 | `CreateFolder`, then a read-back that logged and **continued** | the login went on without the folder | stage 3: the create throws and the login is refused |
| L3 | `LoginService.GetInventorySkeleton` | `PrepareForLogin`, inside `catch (Exception)` that answers `CreateLoginInventoryFailedResponse` and records `inventory_failed` | | **already guarded; no change in `LoginService`.** `AddActiveGestures` is a read |
| L4 | `UserProfileManager.AddUser` -> `CreateInventorySkel` (raw storage) | `storage.CreateFolder` in a loop | a skeleton that stopped half-way left a half-applied inventory | policy 7. Callers: `UserServerCommandModule` 250, `AccountRoutes` 138 (admin API), `LLStandaloneLoginService` 88, `HalcyonSimulator` 1429: each already handles `UUID.Zero` |

### Archive loaders and the user data layer

| # | Where | Call | Before | Policy / now |
| --- | --- | --- | --- | --- |
| R1 | `InventoryArchiveReadRequest.ReplicateArchivePathToUserInventory` 269, 320 (the second is in a comment) | `CreateFolder` | stopped (returned null) only for a refusal | stops for a failure too, logged. `Execute` ends in `throw new NotImplementedException()`: no archive loader writes items today; a revived loader must stop at the first failed item |
| R2 | `ArchiveWriteRequestPreparation` 287, `InventoryCapsModule` 876 | reads | | **no write** (the second's follow-up calls are reads) |
| R3 | `MySQLUserData.UpdateUserAttachments` 1854, `UpdateBotAttachments` 1895 | transactions; throw and roll back | | atomic: a test proves the old attachment list survives a failed insert (stage 3) |
| R4 | `MySQLUserData.UpdateUserAppearance` 1605, `AddOrUpdateBotOutfit` 1625 | wrap R3 in `catch (Exception e) { m_log.Error(e.ToString()); }` | log and return | **the same defect, not changed here** (policy 8): for the owner to schedule |

### Every `catch (InventoryStorageException)` and what it does with a plain failure

| Where | What it does now |
| --- | --- |
| `CachedUserInfo.cs` 329 (`FindItem`/query read) | a read; unchanged |
| `CachedUserInfo.cs` 398, 431, 460, 483, 506 (the five folder methods) | **changed**: catch only the three refusals and answer `null`/`false`; the plain failure propagates (policy, decision 11) |
| `CachedUserInfo.cs` 737 (`QueryItem`) | a read; unchanged |
| `MysqlInventoryStorage.cs` 249 (`FindItem` rethrow) | a read |
| `AisService.cs` 203, 207, 358, 593, 605 | the three refusals; the plain failure now has its own `503` catch |
| `FetchCapabilities.cs` 250 | a read |
| `AvatarFactoryModule.cs` 123 (`GetCurrentOutfitFolder`) | a read |
| `FlexiGroupsModule.cs` 414, 437, 476, 490, 531, 564 | 414, 531, 564 are reads; 437 (`FindCreateGroupStorage`) and 490 (`StoreGroupItem`) treat a plain failure as "not stored" and refuse the notice: correct; 476 is the read-back (stage 3) |
| `Scene.Inventory.cs` 1102 (COF clean-up) | **changed**: logs ids, no exception text |
| `Scene.Inventory.cs` 1162 (`GetCurrentOutfitFolder`), 1828 (`MoveTaskInventoryItems`: the root lookup) | reads |

## Which test pins which row

Region-side rows are pinned by `InventoryWriteFailureHandlerTests` (the real MySQL storage wrapped in
`FailingWritesInventoryStorage` from `tests/Halcyon.Testing/`, which throws what the real storage throws once stage 3 lands),
the guard itself by `InventoryWriteGuardTests` (`OpenSim/Region/FrameworkTests/`), AISv3 by `AisTests` in
`tests/Halcyon.InventoryServer.Tests/`.

| Rows | Tests |
| --- | --- |
| A1 | `AWriteTheStoreDidNotCompleteIs503WithTheFixedBody`, `ARequestOfSeveralCallsThatLosesTheSecondIs503AndLeavesTheFirstChange`, `ARefusalIsNotAFailureItKeepsItsStatusWhenTheStoreCannotWrite` |
| H1 to H4 | `ACreateFolder...`, `AnUpdateOfAFolder...`, `AMoveOfAFolder...`, `APurgeTheStoreFailsToWrite...`; `ARefusalIsNotAFailureTheViewerGetsNoAlertAndTheStoreIsNotAsked` (the rules refuse the move of the root: no alert, the store is not asked) |
| H5, H6, H7, H9 | `AnAddTheStoreFailsToWrite...`, `AnItemUpdate...`, `AnItemMove...`, `ADeleteOfAnItem...` |
| H8 (copy) | `ACopyTheStoreFailsToWriteAlertsTheViewerAndMakesNoCopy` |
| H13 | `GesturesTheStoreFailsToWriteAlertTheViewerAndStopAtTheFirst` |
| H14 | `DecliningAnOfferTheStoreFailsToWrite...` |
| H15 | `ABuyOfACopyTheStoreFailsToWriteIsRefusedBeforeAnyChargeAndTheBuyerIsTold` |
| Q1 | `ANoCopyItemWhoseOriginalCannotBeDeletedIsNotGivenAndOnlyTheSenderHasIt`, `IfTheCopyCannotBeTakenBackEitherOneLineNamesBothItemsAndBothAgents`, `AGivenItemTheRecipientsStoreFailsToWrite...` |
| Q2 | `AGroupNoticeAttachmentTheRecipientsStoreFailsToWriteIsNotDelivered` |
| Q3 | `GivingAFolderTheRecipientsStoreFailsToCreateIsNotGivenAndDoesNotThrow` |
| Q4 | `AnUploadedItemTheStoreFailsToWriteIsNotChargedForAndTheViewerIsTold` (the money module is not in the test scene: it proves the add is refused and returns before the charge, not the charge itself) |
| Q5 | `ATransactionUpdateTheStoreFailsToWriteReleasesTheThreadThatWaitsForItAndAlertsTheViewer` (fails after its own 10 second timeout against the old code) |
| X1, X2 | `AScriptMovingATaskItem...`, `AScriptGivingAFolderOfItems...` |
| G3 | `GroupNoticeTests.ANoticeWhoseMessageHasNoBar...` (no bar, empty, null), `ANoticeThatBeginsWithTheBar...` |
| L1, L2, L3 | `ALoginWhoseSystemFolderCannotBeCreatedIsRefusedAndTheNextOneBuildsIt` (the storage-level `PrepareForLogin` throws, and the next call builds what is missing); `LoginService.GetInventorySkeleton`'s `catch (Exception)` is read, not run through a login (stage 3 runs a real login against a trigger) |
| L4 | `AnAccountWhoseInventoryCannotBeCreatedLeavesNoFoldersAndAddUserAnswersZero` |
| R1 | `TheArchiveLoaderStopsWhenTheStoreFailsToCreateAFolder` |

## Not covered by a test (read, not run)

Said plainly, so nobody reads "handled" where it is not proved: the take, return and delete-to-inventory paths (T1: the
object stays in the scene because the exception goes up to `AsyncSceneObjectGroupDeleter`; the alert is `Failed`), the save of
an object to its inventory item (T2), the attachment save and its timer thread (T3), the attachment item add (T4), the two
rez deletes and the script-rez delete (T5, T6: they need a rezzed object), the detach-to-ground delete (T7), the Current
Outfit timer (T8: a timer thread), the item create and the caps asset update (H8 create, H10), the caps upload and
notecard-copy adds (H12), the sender's alert when a give fails (the test scene has no presence: `DeliverItem` calls
`InventoryWriteGuard.Failed` with the sender's client when there is one), `PerformObjectBuy` case 3. Each is the same guard
pattern as a row that is tested; the review should read them first.

## What is not here yet

Stage 3 and 4 of the brief (the store throws; the read-backs go; the pinned swallow tests change; this page's "as built"
column for the storage layer; `docs/compatibility.md`, `docs/inventory/api.md`, `docs/inventory/scaling.md`,
`docs/scaling.md`, `docs/issue-triage.md` row 77 and `docs/viewer-validation.md`).
