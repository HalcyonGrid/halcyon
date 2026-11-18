# Items embedded in notecards

Handoff brief 48, from [ADR inventory/0004](adr/0004-notecard-embedded-items.md) (GitHub #110 and #163). This page starts as the stage 0
audit: every path that stores a notecard asset, every reader of an embedded item, and the viewer facts the ADR relies on. The record, the
bridge, the limits and the failure behaviour are described in the last section as built in stage 2 (stage 5 finishes the page).

Status: audit as read at the start of stage 0 (2026-11-17), on the tree after the rename to `src/Halcyon.*`. "Read" means I read the code
around the call; nothing in the tables is "not read".

## The reproduction, as run at the start of stage 0

`tests/Halcyon.ViewerTests/EmbeddedNotecardItemTests.cs` (`[Explicit]`; since replaced by `NotecardEmbeddedItemTests` and `NotecardRecordTests` and deleted), a real grid-mode region and headless viewers, 16 seconds:

| Test | Result | Why |
| --- | --- | --- |
| `AnEmbeddedItemCopiedOutIsNeverMorePermissiveThanTheItemTheSaverHeld` | fails, as intended | the copy has base and current `0x9E000` (modify, copy, transfer, move, export) for an item held copy/transfer only |
| `AVisitorCannotCopyAnEmbeddedItemOutOfANotecardInSomeoneElsesObject` | fails, as intended | a visitor got the texture out of a notecard in another resident's object |
| `TheCopysCreateUpdateCarriesTheViewersCallbackId` | fails, as intended | the viewer sent 4242, the created item carried 0 |
| `ARecipientCopiesAnEmbeddedItemAfterTheSenderDeletedTheOriginal` | passes | the copy never looks up the sender's inventory |
| `ANotecardSavedTheWayALindenViewerSavesItHereSurvivesARelog` | passes | the old path (UDP upload, AISv3 `hash_id`) stores and serves the notecard |
| `ATaskNotecardSavedTheWayALindenViewerSavesItHereChangesTheNotecardInTheObject` | passes | the old path (UDP upload, `UpdateTaskInventory`) changes the task item's asset |

## Audit 1: every path that stores a notecard asset, or points an item at one

"Saver" is the agent whose action it is. "Replaced item known" is whether the region knows, at that point, the item whose asset is being
replaced (ADR decision 1, rule (b)). "Check" is what the brief's stage 2 puts there. A notecard asset is stored under an ID that is new
for every save, except the UDP upload, whose ID is `UUID.Combine(transaction, secure session)`.

| # | Where | What it does | Saver | Replaced item known | Check (stage 2) |
| --- | --- | --- | --- | --- | --- |
| W1 | `Scene.CapsUpdateInventoryItemAsset` (`Scene.Inventory.cs`), reached by `UpdateNotecardAgentInventory` **and `UpdateScriptAgent`** (one handler, `InventoryCapsModule` line 191 to 193) | `CreateAsset(item.Name, ..., item.AssetType, data)`, `AddAsset`, then `UpdateItem` points the item at it. The asset's type is the **item's** asset type, whatever its inventory type | the agent | yes: `item.AssetID` before the update | check whenever the asset type being stored is a notecard (not only when the inventory type is), rule (b) against the item's old asset, before `AddAsset` |
| W2 | `AssetXferUploader.StoreUploadedAsset`, at completion of a UDP upload (`SendCompleteMessage`), one packet or Xfer | stores the viewer's bytes under `Combine(transaction, secure session)` with the **type the viewer named** in `AssetUploadRequest`, before any item names it (ADR inventory/0002 point 9) | `ourClient` | no | check at completion when the type is a notecard, rule (a) only; a record that cannot be written means the upload is reported failed and the asset is not stored |
| W3 | `AssetXferUploader.DoCreateItem` (UDP upload with an item created from it, `RequestCreateInventoryItem`) | stores through W2's `StoreUploadedAsset` (once), then adds a new item whose type is the **create request's** (it can differ from the stored asset's) | `ourClient` | no (a new item) | the same call as W2; a mismatch between the item's type and the stored asset's is handled at the copy (the asset's type must be a notecard) |
| W4 | `AgentAssetTransactions.RequestUpdateInventoryItem` (UDP `UpdateInventoryItem` with a transaction ID) | no store (already stored by W2), `StoreUploadedAsset` is a no-op, then `UpdateItem` points the item at `Combine(transaction, secure session)` | the agent | yes: the stored item's `AssetID` (`CheckUpdate` clones the stored item) | rule (b) against that asset, before the item is updated |
| W5 | `AgentAssetTransactions.RequestUpdateTaskInventoryItem` (UDP `UpdateTaskInventory` with a transaction), from `Scene.UpdateTaskInventory` | sets `asset.Type = item.Type`, `AddAsset` again (a no-op for an ID already stored: the first store's type stays), then `UpdateTaskInventoryItemAsset` points the task item at it | the agent | yes: the task item's `AssetID` | rule (b) against that asset, before the item is pointed |
| W6 | AISv3 `PATCH /item/{id}` with `hash_id` (`AisService.cs` 1066 to 1073) | stores nothing; sets the item's asset to `Combine(hash_id, secure session)`. The ID cannot be chosen, the asset is whatever W2 stored | the agent | **no**: the inventory service is not touched | none; relies on W2's check at completion. Limit: rule (b) is not available on this path, so a notecard saved this way keeps only what the saver still holds |
| W7 | `TaskInventoryCapsModule.Create` (`CreateTaskInventoryItem`, notecard) | server-made notecard, `count 0`, text up to 64 KiB | the agent | no (a new item) | recorded as checked with nothing |
| W8 | `LSLSystemAPI.iwMakeNotecard` | server-made notecard, `count 0`, text from the script | the script's owner | no (a new item) | recorded as checked with nothing; a failure is the script's "failed" (policy 5 of `write-failures.md`) |
| W9 | `Scene.CreateNewInventoryItem` (UDP `CreateInventoryItem`) | `CreateAsset(..., assetType, null)`: a one-byte asset, the asset type is the viewer's | the agent | no | recorded as checked with nothing (stage 4 makes the content an empty notecard) |
| W10 | `InventoryCapsModule.UploadCompleteHandler` (`NewFileAgentInventory`) | chooses the types from `inventory_type`: `notecard` is not one of the names it knows, so the asset and the item are stored as **textures** whatever the viewer says | the agent | no | **no path**: a notecard is never stored here (read, and pinned by a test in stage 2) |
| W11 | `Scene.CapsUpdateTaskInventoryScriptAsset` (`UpdateScriptTask`, which `InventoryCapsModule` also registers for the notecard path) | forces `AssetType.LSLText`; its permission test is `CanEditScript`, which does not look at the item's type. A **task notecard** item named to it gets a script asset | the agent | yes | none (it stores an `LSLText` asset): the copy requires a notecard asset, so such an item has nothing to copy. Stage 3 adds the type check |
| W12 | `Scene.RezScript` (new script in a prim), `Scene.cs` object sale, take, derez, attach, baked textures, dynamic textures, animations | store objects, textures, scripts with a fixed default text and animations; the types come from the code, not from bytes the viewer chose (RezScript's script text is fixed; its type is the viewer's) | the agent | | none needed: no viewer-written bytes are stored as a notecard |
| W13 | the default asset sets and the library (`AssetSets.xml`, `Libraries.xml`, loaded at start-up) | trusted; no record | the grid | | none: legacy notecards, bridged against the library on first use |
| W14 | region and inventory archive loaders (`ArchiveReadRequest`, `AssetsDearchiver`, `InventoryArchiveReadRequest`; an operator's console command) | store whatever the archive holds | the operator | | none: legacy, bridged on first use against the notecard item's creator. The inventory archive loader writes no items today (`Execute` throws) |
| W15 | give, folder give, group notice attachment, `llGiveInventory`, drop into an object, rez, take, buy, AISv3 copy, link | make an item with the **same asset ID** | | | none (ADR decision 3): the record is keyed by the asset |

What the rows show:

- **Two stores outside the brief's list.** `UpdateScriptAgent` shares W1 (a notecard item can be saved through it, so the check sits inside
  `CapsUpdateInventoryItemAsset`, keyed on the stored asset type). W11 can already point a task notecard at a script asset.
- **The upload's type is the viewer's** (W2), and the item's type can be set later (W3, W5): an item can name an asset of another
  type. The copy therefore requires the asset's stored type to be a notecard on the legacy path, and the record exists only for assets
  stored through a checking path.
- **Normalisation.** `AssetStore.AddAsset` rewrites a notecard's line endings and its `Text length` header (`TextAssetLineEndings`); the
  embedded block is read before that and is not affected. The record is made from the bytes as uploaded and the stored ones differ only in
  line endings.
- **Rule (b) on the AISv3 path** (W6) is the one place the ADR's design cannot know the replaced item. The notecard saved there keeps the
  entitlements rule (a) gave it at upload; with both notecard capabilities offered (stage 3) a Linden-derived viewer does not take this
  path for notecards.

## Audit 2: every reader of an embedded item

| Reader | What it does | Verdict |
| --- | --- | --- |
| `InventoryCapsModule.CopyInventoryFromNotecard` | decodes `EmbeddedItems` with `AssetNotecard`, makes an item | the only reader; changed by stages 1 and 2 |
| UDP | no `CopyInventoryFromNotecard` packet handler exists in `LLClientView` (the viewer has no UDP fallback) | confirmed by search |
| `LSLSystemAPI` `NotecardCache`, `llGetNotecardLine` and friends | read the text and skip the `LLEmbeddedItems` block (line 19023); no item is made | not a reader |
| bots (`BotManager`), groups (`FlexiGroupsModule`) | do not read notecard assets | not readers |
| `TaskInventoryCapsModule`, `iwMakeNotecard` | write a `count 0` block | writers (W7, W8) |

`git grep -n "EmbeddedItems\|AssetNotecard"` over `src/` finds only the copy and the two writers' text.

## Viewer facts the ADR relies on, checked against the current Linden viewer source (main branch, 2026-11-17)

| Fact | Result |
| --- | --- |
| `saveIfNeeded` uses the capabilities only when both `UpdateNotecardAgentInventory` and `UpdateNotecardTaskInventory` are offered (`!agent_url.empty() && !task_url.empty()`) | confirmed; the object ID selects which URL |
| `copy_inventory_from_notecard` posts `notecard-id`, `object-id`, `item-id`, `folder-id`, `callback-id` | confirmed; `folder-id` is the caller's destination |
| `folder-id` is null ("let the sim do that") | **partly differs**: `LLViewerTextEditor::copyInventory` (a click on a notecard, script, object and the other asks-first types) sends null, but the embedded **landmark** path (`LLEmbeddedLandmarkCopied`) sends `get_folder_by_itemtype(item)`, the landmarks folder. The copy therefore uses the request's folder when it is one of the agent's folders and the type's default folder otherwise |
| `callback-id` is the ID the viewer waits for on the created item | consistent with the source: the landmark path registers a callback and sends its ID; `copy_inventory_from_notecard` only sends it |
| a drop into a notecard needs the item's next-owner mask to include `PERM_ITEM_UNRESTRICTED` (modify, copy, transfer) | confirmed (`handleDragAndDrop`, tooltip `TooltipNotecardOwnerRestrictedDrop`) |

Firestorm's source was not read (the Firestorm 7 run is the owner's, ADR open question 7).

## The record, the bridge and the limits (as built in stage 2)

**The record.** Core upgrade 14 adds `notecard_checked` (a notecard asset that was checked when it was saved) and `notecard_embedded` (one row per item
the check accepted, from the saver's stored item and never the notecard's block); [database.md](../database.md). `MySQLNotecardRecords` is the data
class, `NotecardEmbeddedItems.Check` the one check, `NotecardRecordKeeper` the region's use of both, `Scene.Notecards` what a save does with the answer.
Rows are written once (`INSERT IGNORE`), in one transaction with the checked row, and never changed or deleted.

**A save** (every row W1 to W9 above): parse, check, write the record, store the asset, then point the item at it. The check accepts an embedded item when
(a) the saver's inventory holds it (same item ID, asset and two types, owned by the saver, not a link or folder, and base, current and next-owner masks each
include modify, copy and transfer), or (b) the notecard being replaced had accepted the same item and asset (its row is kept, with its saver and masks). Anything
else stays in the text and is not accepted; a save is never refused because of an embedded item. A notecard over the size limit is refused and the viewer is
told. **A record that cannot be written refuses the save**: the capability answers an empty update, the UDP upload is reported failed and the asset is not
stored (so a viewer never names it to the inventory service), a UDP item update leaves the item on its old asset, and a script's `iwMakeNotecard` gets the
failure its asset write would give. A process with no record registered fails closed.

**A copy** (`CopyInventoryFromNotecard`): the notecard must be readable by the transfer's own tests (`CanViewNotecard` for an inventory or library notecard,
`CanEditNotecard` for a notecard in an object) and be of notecard type. The row for (notecard asset, item) decides and the notecard's bytes are not read. No
row in a notecard that was checked when it was saved: refused, "That item is not available from this notecard." A failed **read** of the record: refused,
"try again later", and never taken as a legacy notecard. The copy is owned by the agent; creator, asset, types, flags, name and description are the row's; the
permissions are a give's (base and current cut by next-owner, no everyone, no group, no export unless base and next both carry it) unless the agent is the row's
saver, who keeps their own masks; the viewer's `callback-id` comes back on the created item.

**The bridge** (a notecard saved before the record existed has no `notecard_checked` row): on the first copy of one of its items the region reads the asset
(which must be stored as a notecard and within the size limit), takes the block's item ID, asset and types, and applies rule (a) against the inventory of the
notecard item's **creator** (the library, for a library notecard). If it passes, a `source = 2` row is written (first writer wins) and the copy proceeds; later
copies use the row, even after the creator deleted the original. If it fails, the copy is refused: the owner's answer of 2026-11-17 is no exception for any type.
A bridge row that cannot be written is logged and the copy goes on. Nothing is scanned or rewritten in advance; copies already made with `All | Export` are left
alone.

**The limits** are per-grid settings, `[Inventory] notecard_max_bytes` (default 262144, bounds 71680 to 16777216) and `notecard_max_embedded_items` (default 256,
0 to 4096), in the region's configuration ([configuration.md](../configuration.md)). A value out of bounds is not used and the region logs one warning.
