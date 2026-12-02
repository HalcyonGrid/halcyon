# A failed inventory write fails the operation

Handoff brief 36. This page is the audit of every caller of an inventory write, the policy each one follows when the
write fails, and the test that pins it. It is written for the reader who changes one of these callers, or reviews the
change, and asks "what happens here when the store does not complete a write?".

Status of this page: as built at the end of handoff brief 36 (stages 0 to 4 and the fixes of the review of the first
session): the storage throws, the read-backs are gone, every caller below is guarded. Where a row says "stage 3" the change
is `MysqlStorageImpl.Write` throwing, now done.

## The defect

`MysqlStorageImpl.Write` is the one place every inventory write of the MySQL storage runs (item add, update and delete;
folder add, update, move, purge-contents and purge). It reruns the whole transaction on a MySQL deadlock (up to eight
attempts, ADR inventory/0003 point 5). Any other exception, and the eighth deadlock, used to be **logged and answered
with an empty set of folder versions, as if the write had worked.** A caller could not tell a failed write from a write
that raised no folder, and most callers did not try: the viewer was told nothing, a no-copy item's original was deleted
after a copy that was never made, a payment followed an item that was never created.

## The policy

1. **A failed write throws `Halcyon.Framework.InventoryWriteFailedException`**, a sealed subclass of
   `InventoryStorageException`, with the fixed message "The inventory store did not complete the change." and no inner
   exception, no error details, no SQL, no name, no id. The cause is logged once, at the throw site
   (`MysqlStorageImpl.Write`): the write's description (a verb and ids), the number of attempts and, for a MySQL error, its
   type, number and state, never its message; any other exception is a bug of ours and is logged whole. A refusal is one of
   the three other subclasses (`InventoryObjectMissingException`, `InventorySecurityException`, `InventoryRuleException`);
   a caller that must tell a failure from a refusal lets those three through and acts on anything else
   (`InventoryStorageException.IsRefusal`, `InventoryWriteGuard.IsFailure`). A **failed read** (no root for the skeleton,
   "Unable to read item") is a plain `InventoryStorageException`, not this type, so the AISv3 503 "did not complete the
   change" is only ever the answer to a write; reads keep their own answers.
1a. **A limit: a throw may still have committed.** A connection that drops while the commit is on its way back may have
   committed: the exception says "no commit was reported", which cannot be proved to mean "no commit". So no caller may
   lose something on a failure: **a duplicate is preferred to a loss.** `DeliverItem` reads the no-copy original again before
   it takes the recipient's copy back (if the original is gone the give stands; if it cannot be read the copy is kept and
   the possible duplicate is logged); a take whose item committed but was reported failed leaves the object in the scene and
   a copy in inventory; a notice whose item committed but was reported failed leaves an orphan item in the group's inventory
   (it is not purged: nothing points at it). Pinned by `IfTheSenderSideDeleteCommittedButReportedFailure...`,
   `IfTheRecipientsAddCommittedButReportedFailure...` and `ATakeWhoseItemCommittedButReportedFailure...`
   (`FailingWritesInventoryStorage.CommitThenThrow`).
2. **An empty result is not a failure.** A write that has nothing to write (an item with no folder; a folder row that is
   gone) still returns an empty set. "Failure" is exactly "the transaction did not commit".
3. **AISv3 answers `503`** with "The inventory store did not complete the change.", not `500` (`500` is a bug in the
   service). A request that makes several store calls is not rolled back when a later call fails: each completed call is a
   whole, versioned change, and the `503` tells the viewer to refetch.
4. **A viewer-facing handler logs one line (ids, never the exception) and alerts the viewer** with "Your inventory could
   not be updated. Please try again later." (`InventoryWriteGuard`, `src/Halcyon.Region/Framework/`). Two handlers also send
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
| S1 | `MysqlStorageImpl.cs` `Write` (the one place) | eight call sites: `addInventoryItem`, `updateInventoryItem`, `deleteInventoryItem`, `addInventoryFolder`, `updateInventoryFolder`, `moveInventoryFolder`, `deleteFolderContents`, `deleteInventoryFolder` | logged `{what} failed: {e}` (whole exception) and returned the empty set | **throws `InventoryWriteFailedException`** after the eighth deadlock or for any other failure; one log line (ids, attempts, MySQL type/number/state). `InventoryWriteFailureTests`: each write, no half-applied state (five), the deadlock rerun (a trigger signalling 1213 works) and exactly eight attempts |
| S2 | `MysqlStorageImpl.addInventoryFolder` | zero folder ID | logs, returns the empty set | throws `InventoryRuleException("ZeroFolderId", ...)`, as the checked storage does |
| S3 | `MysqlStorageImpl.deleteInventoryFolder` | `getFolderHierarchy` returns null on a database failure, then used inside the lambda | `NullReferenceException` inside the transaction, swallowed | throws `InventoryWriteFailedException` before it opens the transaction (one log line with the folder id) |
| S4 | `MysqlStorageImpl.deleteFolderContents(conn, id)` | the same `getFolderHierarchy` | as S3, inside the transaction | rolls back, thrown by `Write` (a bug in our code logs its full exception) |
| S5 | `MysqlInventoryStorage.PurgeFolders`, `PurgeItems`, `ActivateGestures`, `DeactivateGestures` | loops of single writes | swallowed per item | stop at the first failure and propagate (policy 6) |
| S6 | `CheckedInventoryStorage.PurgeItems`, `MysqlInventoryStorage.GetItems` | `PurgeItems` calls `_storage.GetItems`, which the MySQL storage throws `NotImplementedException` for | | **Pre-existing and dead: reported, not fixed** (hypothesis 4). Likewise `SendFolderToTrash` / `SendItemToTrash` of the MySQL storage dereference a null Trash folder (an account with none; every guarded caller that reaches them has found the trash folder first). **Fixed** because a guarded caller could reach them: `CheckedInventoryStorage.PurgeItem`, `SendItemToTrash`, `PurgeFolderContents` and `ModifyAndMoveItem` threw `NullReferenceException` for a row that is not there; they now throw `InventoryObjectMissingException` (a refusal) |

### AISv3 (the inventory service)

| # | Where | Call | Before | Policy / now |
| --- | --- | --- | --- | --- |
| A1 | `AisService.cs` 727, 734 (`SlamLinks`: `PurgeItem`, `CreateItem`), 784 (`CreateFolder`), 828 (`PurgeItem`), 871 (`SaveFolder`), 893 (`PurgeFolder`), 916 (`PurgeFolderContents`), 939 (`PurgeItem`), 1005 (`ModifyAndMoveItem`), 1010 (`SaveItem`), 1067 (`CreateFolder`, library copy), 1097 (`CreateItem`, library copy) | every write of the service, through `CheckedInventoryStorage` | an empty result was read as failure by `Expect` (`WriteFailed`, 503); a throw escaped `Handle` to `AisEndpoints`, which answered 503 "could not be reached" and logged the whole exception | policy 3: `Handle` has a last `catch (InventoryStorageException)` after the three refusals (404, 403, 403), answering 503 with the fixed body and one log line with the agent id; `Expect` stays for the race (a folder removed between the check and the write). Tests in the table below |

### The viewer's UDP and caps handlers

| # | Where | Call | Before | Policy / now |
| --- | --- | --- | --- | --- |
| H1 | `Scene.PacketHandlers.cs` `HandleCreateInventoryFolder` | `CachedUserInfo.CreateFolder`, result ignored | a refusal logged by the rules, nothing sent | policy 4 |
| H2 | `HandleUpdateInventoryFolder` (**retired 2026-11-22**: AIS `PATCH /category`, whose failure is a `503`) | `UpdateFolder` | `false` logged | policy 4 (a refusal keeps its log line, no alert) |
| H3 | `HandleMoveInventoryFolder` | `MoveFolder` | `false` logged | policy 4 |
| H4 | `HandlePurgeInventoryDescendents`, `HandlePurgeInventoryFolder` (LongIO pool; **retired 2026-11-22**: AIS `DELETE /category`, a `503`) | `PurgeFolderContents`, `PurgeFolder` | `false` logged | policy 4 |
| H5 | `Scene.Inventory.cs` `AddInventoryItem(IClientAPI, item)`; callers `FriendsModule` (calling card), `InventoryTransferModule` (decline) | `userInfo.AddItem` | silent | policy 4: the viewer is told, nothing is sent as created |
| H6 | `UpdateInventoryItem` (UDP; `HandleWithInventoryWriteThread`; **retired 2026-11-22**: AIS `PATCH /item`, a `503`) | `userInfo.UpdateItem` | silent | policy 4, and the stored item is sent again |
| H7 | `MoveInventoryItem` (UDP) | `ModifyAndMoveItem`, `MoveItem` inside `catch (Exception e)` that logged `{e}` | logged | policy 4, and the stored item is sent again |
| H8 | `CreateNewInventoryItem` (link, copy, create) | `userInfo.AddItem`; the COF clean-up `DeleteItem` is in a `catch (InventoryStorageException)` | add silent; clean-up logged a warning with the exception | policy 4 for the add; the clean-up logs ids only and carries on |
| H9 | `RemoveInventoryItem` (UDP delete; **retired 2026-11-22** as a viewer message, AIS `DELETE /item` is the viewer's; `Scene.RemoveInventoryItem` stays for the no-copy item a prim took) | `userInfo.DeleteItem` | silent | policy 4 |
| H10 | `CapsUpdateInventoryItemAsset` (caps) | `userInfo.UpdateItem` after the asset was stored | silent | policy 4: an empty `UpdateItemResponse` |
| H11 | `FixupItemFlagsOnWearableTypeMismatch` | `uinfo.UpdateItem` inside `catch (Exception e)` | logged | already guarded (a failure is a failed hot-patch: returns false) |
| H12 | `InventoryCapsModule.UploadCompleteHandler`, `ObjectUploadComplete`, `CopyInventoryFromNotecard` | `Scene.AddInventoryItem(agent, item)` | silent; the upload charge is made after the asset is stored and **before** the item is added, and **refunded** when the add fails (`ACapsUploadWhoseItemTheStoreFailsToWriteIsNotChargedFor`: the net cost is nothing); a charge that cannot be made stops the upload and tells the viewer | policy 4 per call; a failed add sends nothing as created |
| H13 | `GesturesModule.ActivateGestures`, `DeactivateGesture` | `provider.ActivateGestures`, `DeactivateGestures` | silent | policy 4 and 6 (stops at the first failure) |
| H14 | `InventoryTransferModule.TaskInventoryOfferDecline` | `MoveItemToTrash`, `AddInventoryItem`, `MoveFolder` | silent | policy 4: "Unable to decline received inventory." |
| H15 | `Scene.PerformObjectBuy` (`AvatarCurrency` charges **before** it runs and **refunds** when it returns false) | case 2: `userInfo.AddItem`; case 3: `MoveTaskInventoryItems` | silent | case 2: policy 4 and returns false, so the charge is reversed; case 3: see the owner list |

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
| Q4 | `AssetXferUploader.DoCreateItem` | `ApplyUploadCharge`, then `userInfo.AddItem` | silent | policy 4; the charge is refunded when the add fails (the charge is **before** the add here) |
| Q5 | `AgentAssetsTransactions.RequestUpdateInventoryItem` (**retired 2026-11-22** with the UDP `UpdateInventoryItem`: AIS applies a `hash_id` in the request, no thread waits) | `userInfo.UpdateItem` on the inventory write pool, then `waitEvent.Set()`; the calling thread `waitEvent.Wait()` with no timeout | silent | **a hang if `UpdateItem` throws**: `Set()` in a `finally`, the failure guarded (policy 4). Tests in the table below |

### Scripts and bots

| # | Where | Call | Before | Policy / now |
| --- | --- | --- | --- | --- |
| X1 | `Scene.MoveTaskInventoryItem(agent, client, folder, part, item, silent, out reason)`; callers `ClientMoveTaskInventoryItem` (UDP), `LSLSystemAPI` 5569, `BotClient` 335 (through the 4-argument overload), `LSLSystemAPI` 3508, 8633 (prim to prim, no user inventory: not a caller of a write) | `AddInventoryItem(agent, item)` | silent | policy 5: returns null with `reason = "user"`; the no-copy item stays in the prim |
| X2 | `Scene.MoveTaskInventoryItems`; callers `LSLSystemAPI` 8650, `PerformObjectBuy` case 3 | `profile.CreateFolder` (now throws), the loop above | silent | policy 5: `UUID.Zero`, `reason = "user"` |
| X3 | the library and the bots | `BotManager` 334 and 374 read (`GetProvider().GetItem`); no library class calls a write | | **no write** |

### Groups

| # | Where | Call | Before | Policy / now |
| --- | --- | --- | --- | --- |
| G1 | `FlexiGroupsModule.StoreGroupItem`, `FindCreateGroupStorage` | `storage.CreateFolder`, `CreateItem`, then a read-back (`FindItem`, retried once) | the read-back proved the write | the read-back (and its retry) is removed: the create throws and `StoreGroupItem`'s existing catch refuses the notice. A write that committed but was reported failed leaves an orphan item in the group's inventory (policy 1a) |
| G2 | `FlexiGroupsModule.PurgeGroupItem` | `PurgeItem` inside `catch (Exception)` | logged | already guarded |
| G3 | `FlexiGroupsModule` `OnInstantMessage` (the `|`) | | the brief 33 review fixed it (no bar or null message: logged, alerted, nothing stored) | confirmed covered by `GroupNoticeTests` (the test names are in the report) |
| G4 | recipient delivery | see Q2 | | |

### Login and accounts

| # | Where | Call | Before | Policy / now |
| --- | --- | --- | --- | --- |
| L1 | `InventoryAccountMaintenance.RepairRoot` 87, 97, 104, 112 (`CreateFolder`, `SetFolderParent`) | | create swallowed; `RequireStored` read back | `RequireStored` is gone (stage 3): the create throws, `LoginService` refuses the login. **The no-folders branch takes its partial tree back** (`PurgeFolder` of the skeleton's root, one transaction) before rethrowing, because a half skeleton is one zero-parent root that the repair would never complete; the next login builds a whole one (`AnAccountWithNoFoldersWhoseSkeletonStopsHalfWay...`). The "no type-8 folder" branch creates one folder (nothing half-made) and the `SetFolderParent` moves are each idempotent: a failure part-way is finished by the next login |
| L2 | `InventoryAccountMaintenance.EnsureSystemFolders` 236 | `CreateFolder`, then a read-back that logged and **continued** | the login went on without the folder | the read-back is gone: the create throws and the login is refused (`ALoginWhoseSystemFolderTheStoreFailsToCreate...` against the real store: it used to log and carry on without the folder) |
| L3 | `LoginService.GetInventorySkeleton` | `PrepareForLogin`, inside `catch (Exception)` that answers `CreateLoginInventoryFailedResponse` and records `inventory_failed` | | **already guarded; no change in `LoginService`.** `AddActiveGestures` is a read |
| L4 | `UserProfileManager.AddUser` -> `CreateInventorySkel` (raw storage) | `storage.CreateFolder` in a loop | a skeleton that stopped half-way left a half-applied inventory | policy 7. Callers: `UserServerCommandModule` 250, `AccountRoutes` 138 (admin API): each already handles `UUID.Zero` |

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

## Gives, takes and alerts, as reviewed

- **One alert per request.** `InventoryWriteGuard.OneAlertPerRequest` is a per-thread scope: within it a failed write for the
  same viewer is logged each time and alerted once when the scope ends. `LLClientView` wraps the packets that name many items
  or folders (move, copy, remove of items and folders, remove-objects): a failed Empty Trash or multi-delete is one alert.
  A give of a folder alerts the sender once, not once per item (`Scene.GiveOutcome` carries "the store failed" up to the
  caller; `InventoryTransferModule` then alerts once with the guard's text and not with "Can't find item to give").
  An item update queued on the inventory write pool alerts per item (each is its own queued work item).
- **Takes and returns, object by object.** `Scene.StoreToInventory` stores unit by unit and reports which groups were stored;
  `AsyncSceneObjectGroupDeleter` deletes only those from the scene and restores the rest
  (`SceneObjectGroup.RestoreAfterFailedDerez`), because `DeleteToInventory` has already told the viewers that every object has
  gone. A stored copy is deleted from the scene and an unstored one is restored: a no-copy object is never in two places and
  never invisible. **Limit:** the serialization that a take does stops the scripts in the object; the script engine has no
  restart for a derez stop, so a restored object's scripts stay stopped until it is reset.
- **Money.** `AvatarCurrency` runs every check on a sale (`Scene.CheckObjectBuy`), charges the buyer, then delivers with
  `PerformObjectBuy` (case 2 and case 3 return false when the item or the contents were not stored), and a delivery that
  answers false or throws is reversed with a refund from the seller to the buyer (handoff brief 117). A caps upload and a UDP
  upload are charged after their asset is stored and before the item is added, and the charge is refunded when the add
  fails (`IMoneyModule.RefundCharge`); a charge that cannot be made stops the upload. The mesh upload charge is the same
  path with the mesh counts.
- **Accounts.** `AddUser` answers the account's real id when only its starting inventory fails (the row exists; a retry is
  refused with "name taken", correctly), logs once, and purges the partial skeleton; `RepairRoot` does the same when its
  no-folders skeleton stops half-way. The admin API answers `201` with `"inventory": "pending"`; the first login builds the
  inventory.
- **Attachments.** `AttachObjectAssetStore` sets the object's item id only after the item was stored.

## Known outcomes accepted by the final review

- **A take whose copy committed and whose notification then threw is a duplicate, not a loss.** `CopyItemsToFolder` and
  `PerformSaveToExistingUserInventoryItem` call `InformClientOfInvChange` after the store write; if that throws, `StoreUnit` does
  not count the object as stored, so the object is restored and its copy is in inventory. This is the same outcome as policy 1a
  (a throw that may still have committed): a duplicate is preferred to a loss, accepted.
- **A purchase of contents can deliver part of them unpaid.** `PerformObjectBuy` case 3 gives the contents one item at a time
  (`MoveTaskInventoryItems`); a failure on item N leaves items 1 to N-1 in the buyer's new folder, the purchase answers false
  and the buyer's payment is refunded. Not fixed: the seller's items are copies, so the cost is some copies given
  away; rolling back the delivered ones would need a delete that can itself fail.
- **A mesh upload is charged before its item is stored and refunded when the store fails** (as every other upload), through
  `ObjectUploadComplete`'s returned counts, with the same discipline as the texture charge.
- **`FindFolderForType` for a legacy root** (type 9) is made right although the branch is not reachable today:
  `findUserFolderForType(8)` answers the zero-parent root by convention.

## Read-side follow-ups (not changed here)

- `ActivateGestures` and `DeactivateGestures` of the MySQL storage read each item through `getInventoryItem`, which swallows
  its own exceptions and answers null, so a failed read skips the gesture silently before any write is attempted. The writes
  are guarded; the read is a follow-up.
- `FindRootFolder` in `FlexiGroupsModule` swallows a failed read and the module then creates a new root for the group.
- `UpdateUserAppearance` and `AddOrUpdateBotOutfit` log and return normally (policy 8).

## Which test pins which row

Region-side rows are pinned by `InventoryWriteFailureHandlerTests` (the real MySQL storage wrapped in
`FailingWritesInventoryStorage` from `tests/Halcyon.Testing/`, which throws what the real storage throws once stage 3 lands),
the guard itself by `InventoryWriteGuardTests` (`tests/Halcyon.Region.Tests/`), AISv3 by `AisTests` in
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
| T1 (review A4) | `ATakeTheStoreFailsToWriteLeavesTheObjectVisibleInTheSceneAndATakeWorksOnceTheStoreDoes`, `AReturnOfTwoObjectsWhoseSecondCopyCannotBeStoredDeletesOnlyTheFirstAndAlertsOnce` |
| H15 case 3, H12 (A1, A5) | `ABuyOfContentsTheStoreFailsToWrite...`, `ACapsUploadWhoseItemTheStoreFailsToWriteIsNotChargedFor`, `ACapsUploadThatWorksIsChargedForOnceAfterTheAdd` |
| L1 (A2), L4 (A3) | `AnAccountWithNoFoldersWhoseSkeletonStopsHalfWay...`, `AnAccountWhoseInventoryCannotBeCreatedLeavesNoFoldersAndAddUserAnswersItsRealId`, `AdminApiAccountRoutesTests.AnAccountWhoseStartingInventoryCannotBeCreated...` |
| A7 | `AisTests.AReadFailureOfTheStoreIsNotAWriteFailureAndKeepsItsOwnAnswer` |
| A8 | `AGiveWhoseWriteTheStoreFailsToComplete...`, `AnAttachmentWhoseItemTheStoreFailsToWrite...`, `SeveralItemMovesOfOneRequestAlertOnce`, `InventoryWriteGuardTests.SeveralFailedWritesOfOneRequest...` |
| Stage 3 | `InventoryWriteFailureTests` (the eight writes, no half-applied state, the rerun and its exhaustion, the chains, the commit-then-throw cases) and `InventoryScaleTests.AWriteTheStoreFailsToCommitThroughARealService...` (two real processes would add nothing over the one: a real service answers 503 with the fixed body; it already did through `Expect` before the change, so it is a guard and not a failing-first test) |
| Checked storage | `AisTests.ACheckedWriteOfARowThatIsNotThereIsAMissingRefusal...` |

## Not covered by a test (read, not run)

Said plainly, so nobody reads "handled" where it is not proved: the take, return and delete-to-inventory paths (T1: the
object stays in the scene because the exception goes up to `AsyncSceneObjectGroupDeleter`; the alert is `Failed`), the save of
an object to its inventory item (T2), the attachment save and its timer thread (T3), the attachment item add (T4), the two
rez deletes and the script-rez delete (T5, T6: they need a rezzed object), the detach-to-ground delete (T7), the Current
Outfit timer (T8: a timer thread), the item create and the caps asset update (H8 create, H10), the caps upload and
notecard-copy adds (H12), the sender's alert when a give fails (the test scene has no presence: `DeliverItem` calls
`InventoryWriteGuard.Failed` with the sender's client when there is one), `PerformObjectBuy` case 3. Each is the same guard
pattern as a row that is tested; the review should read them first.

## What is not covered

Nothing from the brief is left undone. Two follow-ups outside it: the read-side items above, and the user data layer's two
swallowing wrappers (policy 8).
