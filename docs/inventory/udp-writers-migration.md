# Retiring the five UDP inventory writers: what their tests pinned, and where it is pinned now

Owner decision, 2026-11-22: `UpdateInventoryItem`, `UpdateInventoryFolder`, `RemoveInventoryItem`, `RemoveInventoryFolder` and `PurgeInventoryDescendents` are retired from the
region ([legacy-viewer-paths.md](../legacy-viewer-paths.md) item 3: Firestorm and Cool VL Viewer send them only when AISv3 is not available, Kokua never). They were held back for
one reason: their handlers were the only entry points of a body of tests, so removing them first would have dropped coverage. This page is the inventory of that coverage and
the proof it moved: **step 1** lists what each test pinned and whether the behaviour still exists through the service; **step 2** moves each test onto the service (unit
tests on `AisService` over `CheckedInventoryStorage` in `tests/Halcyon.InventoryServer.Tests/AisTests.cs`, the shared rules where they live, and the headless viewer through the
real AIS capability in `tests/Halcyon.ViewerTests`) and shows each one fail when its rule is broken (a mutant); **step 3** deletes the handlers.

The five handlers, and what each did, before they went:

| Message | Region handler | What it did |
| --- | --- | --- |
| `UpdateInventoryFolder` | `LLClientView.HandleUpdateInventoryFolder`, `Scene.HandleUpdateInventoryFolder` | read the folder (the agent's own, or nothing), set name, type and parent from the message, `SaveFolder` through `CheckedInventoryStorage` (the folder rules refuse a type or parent that would damage the inventory and let the name through); a write the store did not complete alerted the viewer (`InventoryWriteGuard`) |
| `PurgeInventoryDescendents` | `LLClientView.HandlePurgeInventoryDescendents`, `Scene.HandlePurgeInventoryDescendents` | on the LongIO pool: the agent's own folder, **in the trash or lost and found, or under one of them** (a handler rule, `CheckFolderHeirarchyIsAppropriateForPurge`), then `PurgeFolderContents` (the rules refuse the root) |
| `RemoveInventoryFolder` | `LLClientView.HandleRemoveInventoryFolder`, `Scene.HandlePurgeInventoryFolder` | the same two checks, then `PurgeFolder` (the rules refuse the root and system folders) |
| `RemoveInventoryItem` | `LLClientView.HandleRemoveInventoryItem` (with the unused `OnPreRemoveInventoryItem`), `Scene.RemoveInventoryItem` | the agent's own item, `DeleteItem`; a failed write alerted the viewer |
| `UpdateInventoryItem` | `LLClientView.HandleUpdateInventoryItem`, `Scene.UpdateInventoryItemAsset` | `InventoryItemRules.CheckUpdate` (name, description, masks limited by base, group only to a group the agent is in, sale, flags, the slam bit and flag, no permission change on a worn item: an alert), then, with a transaction ID, `AgentAssetTransactions.RequestUpdateInventoryItem` (the asset a UDP upload stored becomes the item's asset), else `UpdateItem`; the stored item is sent back after a write the store did not complete |

## Step 1: every test that reached one of them

"Through" a handler means the test called the `Scene` method the message ends in, or sent the packet. The folder tests also use `HandleMoveInventoryFolder` and
`HandleCreateInventoryFolder`; those are **kept** messages (`MoveInventoryFolder`, `CreateInventoryFolder`), so those lines stay and only the lines that call a retired handler move.

Column (a) says the behaviour still exists through the service (the AIS route and `CheckedInventoryStorage` / `InventoryItemRules` / `InventoryFolderRules` it runs); (b) says it
existed only in the handler.

### Folder rules (`tests/Halcyon.IntegrationTests/InventoryFolderRulesTests.cs`, MySQL)

| Old test | Behaviour pinned through a retired handler | Class | Where it lives now |
| --- | --- | --- | --- |
| `TheRootKeepsItsParentAndTypeThroughUpdateInventoryFolderAndStillTakesANewName` | the root's parent and type never change, a rename still applies | (a) `PATCH /category/{id}` -> `SaveFolder` -> `InventoryFolderRules.CheckUpdate` | `AisTests.APatchOfTheRootKeepsItsParentAndTypeAndTakesTheNewName` |
| `TheRootIsNeverRemovedOrPurged` (handler lines) | purge of the root, both messages, changes nothing | (a) `DELETE /category/{id}`, `/children` -> `CheckRemove`, `CheckPurgeContents` | `AisTests.ARemoveOrPurgeOfTheRootTheTrashOrASystemFolderIsRefusedAndChangesNothing` (and the existing `TheRootAndSystemFoldersCannotBeRemoved`); the checked-storage lines of the old test stay |
| `APurgeOfAFolderThatDoesNotExistOrHangsUnderOneThatDoesNotIsRefusedWithoutAnException` | a purge of a missing folder, or of one under a missing parent, is a no-op, no exception | (a) for the missing folder (410 and 404); **(b) for the orphan**: only the handler's trash-hierarchy rule refused a folder under a missing parent | `AisTests.ARequestAboutAFolderThatDoesNotExistIsAnAnswerNotAnExceptionAndCreatesNothing` and `AisTests.AFolderOfTheAgentUnderAParentThatIsGoneIsRemovedLikeAnyOtherOfTheirFolders` (decision 1 below) |
| `NoFolderIsGivenAZeroParentByAMoveOrACreate` (the update line) | an update never gives a folder a zero parent | (a) `AisService.UpdateFolder` ignores a zero `parent_id`; `InventoryFolderRule.ZeroParent` in the rules | `AisTests.APatchWithAZeroParentOrAnUnsetOneLeavesTheParentAndAppliesTheName` |
| `ADestinationOrParentOfAnotherAgentOrOneThatDoesNotExistIsRefused` (update lines) | another agent's folder is not updated; an update to another agent's or a missing parent is refused | (a) the agent's own tree is the only one resolved (`404`); `ParentNotOwned`, `ParentMissing` | `AisTests.APatchCannotTouchAnotherAgentsFolderOrParentUnderOneThatIsNotTheAgents` |
| `AMessageAboutAFolderThatDoesNotExistDoesNothingAndDoesNotThrow` (update line) | an update of a missing folder does nothing | (a) `404` | `AisTests.ARequestAboutAFolderThatDoesNotExistIsAnAnswerNotAnExceptionAndCreatesNothing` |
| `ASystemFolderIsNotRetypedAndKeepsTheNameChange` | a system folder is not retyped, a rename applies | (a) `SystemFolderRetype` | `AisTests.APatchOfASystemFolderRenamesItAndKeepsItsTypeAndParent` |
| `ASystemFolderIsNotRemovedOrTrashed` (handler lines) | a remove of the trash or a system folder is refused | (a) `SystemFolderRemoval` | `AisTests.ARemoveOrPurgeOfTheRootTheTrashOrASystemFolderIsRefusedAndChangesNothing` (the root, the trash, Clothing, lost and found, the current outfit, and the root's children) |
| `ASecondFolderOfASystemTypeIsNotCreatedMovedOrMadeUnderTheRoot` (re-type line) | an ordinary folder under the root is not re-typed to a second Trash | (a) `DuplicateSystemFolder` | `AisTests.APatchCannotMakeASecondSystemFolderOrASecondRoot` |
| `AFolderOfTheRootsTypeIsNeverCreated` (update line) | an update does not make a second root | (a) `RootTypeCreation` | the same test |
| `OrdinaryFolderWorkStillWorks` (update, remove, purge lines) | rename, remove from the trash, empty the trash, the trash stays | (a) | `AisTests.OrdinaryFolderWorkThroughAisRenamesMovesRemovesFromTheTrashAndEmptiesIt` |
| `AGivenObjectNotYetRezzedMayHaveItsPermissionsChanged` | no check of the object's asset: a given, un-rezzed object's permissions change, the slam bit is set | (a) `AisService.UpdateItem` reads no asset | `AisTests.AGivenObjectNotYetRezzedMayHaveItsPermissionsChanged` |
| `TheRegionsItemUpdateStoresAClearedEveryoneMaskAndTheSlamFlag` | a mask of 0 is none; the slam flag is stored with the bit whatever flags the viewer sent | (a) `InventoryItemRules.CheckUpdate` | `AisTests.AnUpdateClearsTheEveryoneMaskAndStoresTheSlamFlagWhateverFlagsWereSent` |
| `TheTransactionPathGetsTheItemTheRulesDecided` | the asset-transaction module gets the item the rules decided (type and base kept, masks limited), not the viewer's block | (a) the AIS `hash_id` update runs the same rules on the same request, then sets the asset | `AisTests.AHashIdUpdateAppliesTheRulesToTheRestOfTheBodyToo` |
| `TheRegionsItemUpdateSetsTheGroupOnlyToAGroupTheAgentIsIn` | member: set; non-member: kept, the rest applies; clear: allowed | (a) `InventoryItemRules.CheckUpdate` with the membership test (`osgroupmembership`) | the existing `AisTests.AMembersPatch...`, `ANonMembersPatch...`, `AClearIsAlwaysAllowed...`, and the harness `AnItemIsSharedOnlyToAGroupTheAgentIsIn...` |

Tests in the fixture that never used a retired handler (the moves, the creates, the archive loader, the rules and the checked storage called directly, the log line, the missing root, the
group storage) are not touched.

### Write-failure handling (`InventoryWriteFailureHandlerTests`, `InventoryWriteFailureTests`, MySQL)

What the viewer is told after a write the store did not complete, and that no partial state is left. Through AIS the answer is a `503` with a fixed body
(`The inventory store did not complete the change.`) and a log line of ids only; the viewer refetches. The old region path alerted with `InventoryWriteGuard.AlertText` and sent the
stored item back.

| Old test | Pinned | Class | Where it lives now |
| --- | --- | --- | --- |
| `AnUpdateOfAFolderTheStoreFailsToWriteAlertsTheViewerAndChangesNothing` | no exception, nothing changed, the log names ids and never the exception | (a) the AIS `503` and `Expect` | `AisTests.AFailedWriteChangesNothingAndTheLogNamesNoStoreText` |
| `APurgeTheStoreFailsToWriteAlertsTheViewerAndKeepsTheFolderAndWhatIsInIt` | the folder and its items stay, versions as they were | (a) | the same test |
| `AnItemUpdateTheStoreFailsToWriteAlertsTheViewerAndSendsTheStoredItemBack` | the item is as stored | (a) for the state and the failure answer; **(b)** for "sends the stored item back": an AIS answer is a `503`, the viewer's own model refetches | the same test; the echo is retired with the handler |
| `AUdpUpdateOfAnItemTheStoreFailsToWriteAlertsTheViewerSendsTheStoredItemAndChangesNothing` (`InventoryWriteFailureTests`) | the same, with a failing SQL statement | (a) | the same test; the real-store failure of the same statement is also `AisHttpTests`/`StoreOutageHttpTests` |
| `ATransactionUpdateTheStoreFailsToWriteReleasesTheThreadThatWaitsForItAndAlertsTheViewer` | the thread that waited for the write with no timeout is released; the item keeps its asset | **(b)**: `AgentAssetTransactions.RequestUpdateInventoryItem` existed only for the UDP update with a transaction. AIS has no waiting thread: `hash_id` is applied in the request that carries it, and a failed write is the `503` | retired with the path; `AisTests.AHashIdUpdateWhoseWriteFailsKeepsTheOldAsset` pins the item's asset |
| `ADeleteOfAnItemTheStoreFailsToWriteAlertsTheViewerAndKeepsTheItem` | a failed delete keeps the item | (a) for the AIS `DELETE /item`; **the test stays**: `Scene.RemoveInventoryItem`, which it calls, is also the remover of the no-copy item a prim took (`UpdateTaskInventory`) | `AisTests.AFailedWriteChangesNothingAndTheLogNamesNoStoreText` for AIS; the scene test stays for the prim path |

### Item permission rules (`tests/Halcyon.ViewerTests/TransferPermissionsTests.cs`, the real simulator)

The 14 `Update` calls of this fixture sent `UpdateInventoryItem` as a viewer does, every field of the item, with a change. They are rewritten to send the same change as an
AIS `PATCH /item/{id}` to the real `InventoryAPIv3` capability (the body Firestorm builds: `LLViewerInventoryItem::updateServer` sends the whole item as LLSD), and every assertion is
unchanged, so the transfer-permission coverage is kept at the layer a viewer uses. What differs, exactly:

| UDP | AIS | Effect on the tests |
| --- | --- | --- |
| a worn item's permission change: `AlertMessage` with the region's words, then the stored item; "worn" read from the live appearance | `403` with the same words in the body's `message` and the stored item in the body; "worn" read from the attachment list the region stores, which lags an attach or a detach by about three seconds (ADR inventory/0002 point 3 accepts it) | the worn test waits for the stored list to name the item (and, after the detach, to stop naming it) before it edits, then asserts the `403` and the message, and that nothing changed. **A real difference**: an edit within about three seconds of wearing an item is not refused through AIS |
| `Flags` always sent | `flags` sent when the test sets it, else the stored value stays | no assertion relies on the absent case; the flag test sends `flags` |
| the block carried `Folder` and ignored it | `parent_id` moves the item; the helper never sends it | none |
| `TransactionID` with the asset an upload stored | `hash_id`, the same asset id (`UUID.Combine(transaction, secure session)`) | covered by `SavingAWearableThroughAisUsesTheUploadTheRegionStored` and the unit tests |

### Where else the five messages were used

`MockClientAPI` and `BotClient` declare the events (they leave with the messages), nothing in `tests/Halcyon.Region.Tests`, `Halcyon.Scripting.Tests` or the other viewer fixtures
sends one (the greps in the report), and `RetiredInventoryUdpTests` gets the new tests for the five.

## Decisions made while moving the tests

1. **The trash-hierarchy rule is not carried to AIS.** The UDP purge handlers refused a purge of any folder outside the trash and lost and found. It is not an inventory rule the
   service lacked: it was a limit of the legacy path, and the viewers that use AIS delete folders and items **outside** the trash on purpose (Firestorm's wearable favourites remove a
   folder, the current-outfit sync removes links, `remove_inventory_category` and `remove_inventory_item` in `llviewerinventory.cpp` call `AISAPI::RemoveCategory` and `RemoveItem`
   directly). A rule that refused them would break the viewers the retirement points at. What protects an inventory stays in `CheckedInventoryStorage`: the owner's, the root's and
   the system folders' rules. A folder under a missing parent is, through AIS, removed like any other of the agent's folders (it is the agent's own data, and the viewer sees it in
   `orphans`). This is wider than the old refusal in two ways, both own-data and both done by viewers on purpose: emptying a folder (`/children`) works on any folder that is not the
   root, **system folders included** (Clothing, Calling Cards, the current outfit), and removing an ordinary folder that holds a worn attachment's item is not refused (the old UDP
   item delete had no worn check either).
2. **Accepted residual: `hash_id` is not checked against the stored asset.** The old update required a live uploader whose asset id matched the transaction, stored the asset, and for a
   notecard recorded its embedded items. AIS writes `Combine(hash_id, secure session)` into the item and the service reads no assets by design (ADR inventory/0002 point 9): a forged
   request can point its own item at an asset id that does not exist, or a notecard item at a non-notecard asset. A real viewer's `hash_id` always follows an upload. No escalation was
   found, because the copy-out of notecard rows already requires the stored asset to be a notecard.
3. **Nothing was added to the service**: every rule the handlers applied is the service's (`InventoryFolderRules`, `InventoryItemRules`, `CheckedInventoryStorage`) except the trash
   hierarchy above.
4. **Retired with the handlers**: the alert wording of a failed write on these five paths (the `503` body replaces it), the echo of the stored item after a refused or failed update (the
   AIS answer carries the item), and the transaction update (`hash_id`).

## Step 2: parity, shown by mutants

Every migrated test passed on its first run, because it pins behaviour the service already had; so none is trusted until it fails when its rule is broken. Each mutant below
was applied to the service (the framework rules, `CheckedInventoryStorage`, `AisService`), `AisTests` run (82 tests before the mutant, 11 of them new), and the file restored
(`git checkout`). "Killed by" lists the migrated tests that failed (others may have failed with them).

| # | Mutant | Killed by |
| --- | --- | --- |
| M1b | the root may change type and parent (`RootImmutable` in the update and move checks **and** `IntoOwnSubtree`: the root has two layers, and M1 with the first alone survived because the second refuses a move of the root under its own child) | `APatchOfTheRootKeepsItsParentAndTypeAndTakesTheNewName` |
| M2 | a system folder may be re-typed | `APatchOfASystemFolderRenamesItAndKeepsItsTypeAndParent` |
| M3 | a system folder may be moved out of the root | the same |
| M4 | a retype makes a second system folder under the root | `APatchCannotMakeASecondSystemFolderOrASecondRoot` |
| M5 | a move makes a second system folder under the root | the same |
| M6 | an update may make a second root | the same |
| M7a | the root may be removed | `ARemoveOrPurgeOfTheRootTheTrashOrASystemFolderIsRefusedAndChangesNothing` |
| M7b | a system folder may be removed | the same |
| M8 | the root's contents may be purged | the same |
| M9 | a refused type or parent is applied with the name (`CheckedInventoryStorage.SaveFolder` stops resetting them) | the root, system folder, other-agent and second-system-folder tests |
| M11 | a zero parent reaches the store (the AIS filter, `ZeroParent` and `ParentMissing` removed together: the three layers) | `APatchWithAZeroParentOrAnUnsetOneLeavesTheParentAndAppliesTheName` |
| M12 | no slam bit on a permission change | `AGivenObjectNotYetRezzedMayHaveItsPermissionsChanged`, `AnUpdateClearsTheEveryoneMaskAndStoresTheSlamFlagWhateverFlagsWereSent` |
| M13 | no slam flag | `AnUpdateClearsTheEveryoneMaskAndStoresTheSlamFlagWhateverFlagsWereSent` |
| M14 | the item's type taken from the viewer | `AHashIdUpdateAppliesTheRulesToTheRestOfTheBodyToo` |
| M15 | a mask of 0 read as no change | `AnUpdateClearsTheEveryoneMaskAndStoresTheSlamFlagWhateverFlagsWereSent`, `AHashIdUpdateAppliesTheRulesToTheRestOfTheBodyToo` |
| M16 | the asset of a `hash_id` update taken from the viewer, not derived from its secure session | `AHashIdUpdateAppliesTheRulesToTheRestOfTheBodyToo` and the existing hash-id tests |
| M17 | the base mask taken from the viewer | `AHashIdUpdateAppliesTheRulesToTheRestOfTheBodyToo` |
| M18 | a group change always allowed | the existing group tests (`ANonMembersPatchOfAnItemsGroupIsKeptAsStoredAndLogged` and four more), which are the migrated `TheRegionsItemUpdateSetsTheGroupOnlyToAGroupTheAgentIsIn` |
| M19 | a worn item's permissions may change | `ChangingAnObjectsPermissionsSetsTheSlamAndAWornObjectsAreRefused` (the existing test that pins the worn refusal, and the one the worn harness test mirrors) |
| M20 | a failed write answered 500, not 503 | `AFailedWriteChangesNothingAndTheLogNamesNoStoreText`, `AHashIdUpdateWhoseWriteFailsKeepsTheOldAsset` |
| M21 | the exception put in the log of a failed write | `AFailedWriteChangesNothingAndTheLogNamesNoStoreText` |
| M22 | a purge of a missing folder answered 200 | `ARequestAboutAFolderThatDoesNotExistIsAnAnswerNotAnExceptionAndCreatesNothing` |
| M23 | emptying the trash does not empty it | `OrdinaryFolderWorkThroughAisRenamesMovesRemovesFromTheTrashAndEmptiesIt` and four more |

Not reachable through AIS, and so still pinned where they were: `FolderNotOwned` on an update (the service resolves only the agent's own folders, so another agent's folder is a `404`
before the rules are asked), `ZeroFolderId` and `FolderExists` on a create (the service assigns the IDs). `InventoryFolderRulesTests` keeps the tests that call the rules and the
checked storage directly (`AnUpdateThatRefusesTheTypeOrParentAppliesTheNameAlone`, `ARefusedUpdateThroughTheCheckedStorageDropsTheTypeAndParentBeforeTheNameIsSaved`, the root and
system folder checks on `CheckedInventoryStorage`).

The harness fixture was mutated as well: with the slam bit removed from `InventoryItemRules.CheckUpdate` (M12), six of the 14 `TransferPermissionsTests` through the real AIS capability fail
(`TheSenderEditedNextOwnerBeforeGivingTheSlamGivesIt`, `TheRecipientEditsNextOwnerBeforeRezzingAndKeepsTheirOwnPermissions`, `ARecipientsNextOwnerEditOfACoalescedItemReachesEachObject`,
`TheRecipientEditsEveryoneBeforeRezzingAndTheObjectGetsIt`, `ACopyableItemRezzedThreeTimesAndEditedBetweenIsRightEveryTime`, `APermissionChangeOnAnObjectStoresTheSlamBitAndFlag`); restored, all 14 pass.
