# Items embedded in notecards

Handoff brief 48, from [ADR inventory/0004](adr/0004-notecard-embedded-items.md) (GitHub #110 and #163). The page has three parts: the audit of every
path that stores a notecard asset and of every reader of an embedded item (read at the start of stage 0, with the changes stages 3 and 4 made to it marked), the
protocol in short, and what was built: the record, the bridge, the limits, the failure behaviour and the capability that saves a notecard in an object.

Status: the audit is as read at the start of stage 0 (2026-11-17), on the tree after the rename to `src/Halcyon.*`; "read" means I read the code around the
call. Stage 3 added the capability of row W16 and the type check of row W11; stage 4 changed row W9's content; the rest of the table is as read.

## The protocol in short

A notecard is text a viewer wrote: an embedded item is a block of lines (`LLEmbeddedItems`: for each item its ID, parent, permissions, asset, type, name)
followed by the text, with one private-use character (U+100000 plus the item's index) where the item sits. The viewer decides what to put in the block, and
nothing at the region checked it. A click on an embedded item is a `CopyInventoryFromNotecard` request (`notecard-id`, `object-id`, `item-id`, `folder-id`,
`callback-id`); the region made an item from the block's lines, with every permission and export. The viewer saves a notecard through
`UpdateNotecardAgentInventory` (inventory) and `UpdateNotecardTaskInventory` (a prim's contents) **only when the region offers both**
(`LLPreviewNotecard::saveIfNeeded`), and by a UDP upload then an item update otherwise (Firestorm keeps that fallback). What ADR inventory/0004 decided:
the region never reads the block at a copy; a record made **when the notecard was saved**, keyed by the notecard's asset ID, says which items the saver
stood behind, and a copy reads the record.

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
| W4 | **Retired 2026-11-22**: `AgentAssetTransactions.RequestUpdateInventoryItem` (UDP `UpdateInventoryItem` with a transaction ID), removed with the five UDP inventory writers ([udp-writers-migration.md](udp-writers-migration.md)) | it pointed the item at `Combine(transaction, secure session)` after rule (b); the same save is W6 now, from a viewer with AIS on | n/a | n/a | n/a: a viewer with AIS off cannot update an item at all, and a UDP upload it made is stored (W2) but named by no item |
| W5 | `AgentAssetTransactions.RequestUpdateTaskInventoryItem` (UDP `UpdateTaskInventory` with a transaction), from `Scene.UpdateTaskInventory` | sets `asset.Type = item.Type`, `AddAsset` again (a no-op for an ID already stored: the first store's type stays), then `UpdateTaskInventoryItemAsset` points the task item at it | the agent | yes: the task item's `AssetID` | rule (b) against that asset, before the item is pointed |
| W6 | AISv3 `PATCH /item/{id}` with `hash_id` (`AisService.cs` 1066 to 1073) | stores nothing; sets the item's asset to `Combine(hash_id, secure session)`. The ID cannot be chosen, the asset is whatever W2 stored | the agent | **no**: the inventory service is not touched | none; relies on W2's check at completion. Limit: rule (b) is not available on this path, so a notecard saved this way keeps only what the saver still holds |
| W7 | `TaskInventoryCapsModule.Create` (`CreateTaskInventoryItem`, notecard) | server-made notecard, `count 0`, text up to 64 KiB | the agent | no (a new item) | recorded as checked with nothing |
| W8 | `LSLSystemAPI.iwMakeNotecard` | server-made notecard, `count 0`, text from the script | the script's owner | no (a new item) | recorded as checked with nothing; a failure is the script's "failed" (policy 5 of `write-failures.md`) |
| W9 | `Scene.CreateNewInventoryItem` (UDP `CreateInventoryItem`) | `CreateAsset(..., assetType, data)`: the asset type is the viewer's; a notecard gets an **empty notecard** (stage 4: it was one byte, which no reader of notecards parsed), a landmark its text | the agent | no | recorded as checked with nothing |
| W10 | `InventoryCapsModule.UploadCompleteHandler` (`NewFileAgentInventory`) | chooses the types from `inventory_type`: `notecard` is not one of the names it knows, so the asset and the item are stored as **textures** whatever the viewer says | the agent | no | **no path**: a notecard is never stored here (read, and pinned by a test in stage 2) |
| W11 | `Scene.CapsUpdateTaskInventoryScriptAsset` (`UpdateScriptTask`) | forces `AssetType.LSLText`; its permission test is `CanEditScript`, which does not look at the item's type. A **task notecard** item named to it got a script asset | the agent | yes | none (it stores an `LSLText` asset). **Stage 3: it refuses an item whose type is not LSL text**, and no longer dereferences an unknown prim |
| W12 | `Scene.RezScript` (new script in a prim), `Scene.cs` object sale, take, derez, attach, baked textures, dynamic textures, animations | store objects, textures, scripts with a fixed default text and animations; the types come from the code, not from bytes the viewer chose (RezScript's script text is fixed; its type is the viewer's) | the agent | | none needed: no viewer-written bytes are stored as a notecard |
| W13 | the default asset sets and the library (`AssetSets.xml`, `Libraries.xml`, loaded at start-up) | trusted; no record | the grid | | none: legacy notecards, bridged against the library on first use |
| W14 | region and inventory archive loaders (`ArchiveReadRequest`, `InventoryArchiveReadRequest`; an operator's console command) | store whatever the archive holds | the operator | | none: legacy, bridged on first use against the notecard item's creator. The inventory archive loader writes no items today (`Execute` throws) |
| W15 | give, folder give, group notice attachment, `llGiveInventory`, drop into an object, rez, take, buy, AISv3 copy, link | make an item with the **same asset ID** | | | none (ADR decision 3): the record is keyed by the asset |
| W16 | `InventoryCapsModule.NotecardTaskInventory` and `Scene.CapsUpdateTaskInventoryNotecardAsset` (`UpdateNotecardTaskInventory`, **new in stage 3**) | the item is looked up in the named prim, must be a notecard item (never a script), and the agent must pass `CanEditNotecard` for it; the asset is typed as a notecard, whatever the viewer said, never compiled; the item is then pointed at it | the agent | yes: the task item's `AssetID` | the same call as W1: rules (a) and (b), the record written before the asset is stored and before the item points at it; a record that cannot be written refuses the save |

What the rows show:

- **Two stores outside the brief's list.** `UpdateScriptAgent` shares W1 (a notecard item can be saved through it, so the check sits inside
  `CapsUpdateInventoryItemAsset`, keyed on the stored asset type). W11 can already point a task notecard at a script asset.
- **The upload's type is the viewer's** (W2), and the item's type can be set later (W3, W5): an item can name an asset of another
  type. The copy therefore requires the asset's stored type to be a notecard on the legacy path, and the record exists only for assets
  stored through a checking path.
- **Normalisation.** `AssetStore.AddAsset` rewrites a notecard's line endings and its `Text length` header (`TextAssetLineEndings`); the
  embedded block is read before that and is not affected. The record is made from the bytes as uploaded and the stored ones differ only in
  line endings.
- **The viewer's NUL.** A Firestorm 7.2.5 viewer ends every buffered upload (a notecard, a script, a setting, a material) with one 0x00 byte after the content
  (`LLBufferedAssetUploadInfo::prepareUpload` writes `length() + 1` bytes; 7.3.0 does not). The notecard and script capabilities drop exactly one trailing NUL of the
  body before it is recorded and stored (`BufferedUploadNul`; the notecard's record is of the stored bytes); a NUL inside the text, a second one and a NUL on any other asset type stay.
  A notecard or script stored before that carries the NUL and still reads: the notecard reader and the compiler ignore it (`TrailingNulReadTests`).
- **Rule (b) on the AISv3 path** (W6) is the one place the ADR's design cannot know the replaced item. The notecard saved there keeps the
  entitlements rule (a) gave it at upload. The inventory service therefore carries the replaced notecard's rows to the new asset on a `hash_id`
  update (the review's fix 2). Since stage 3 the region offers both notecard capabilities, so a Linden-derived viewer does not take this path for
  notecards at all; Firestorm's UDP upload fallback still can, and names the upload through AISv3 `hash_id` (W6), which carries the rows (the UDP item update that used to apply rule (b) is retired).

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
stored (so a viewer never names it to the inventory service), an AISv3 `hash_id` update whose rows cannot be carried leaves the item on its old asset (`503`), and a script's `iwMakeNotecard` gets the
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

## Saving a notecard in an object: `UpdateNotecardTaskInventory` (stage 3)

The capability takes `{task_id, item_id}` and answers `{uploader, state: "upload"}`; the bytes are posted to the uploader URL, once. It has **its own handler**
(`InventoryCapsModule.NotecardTaskInventory` and `TaskNotecardUpdater`, `Scene.CapsUpdateTaskInventoryNotecardAsset`) and never shares the script handler
(`UpdateScriptTask`), which forces the asset to LSL text and compiles it.

- **Who may save.** `Scene.TryFindTaskNotecardToSave` runs at the request and again when the bytes arrive: the prim and the item must exist (a zero or unknown object finds
  no prim, so `CanEditNotecard`, which reads a zero object as "the agent's own inventory", is never asked about one) and the item must be a notecard (type and inventory
  type); then `CanEditNotecard` for that object, which is the test the transfer of the notecard applies: the object's owner (or a group role of the object's group
  with the group's modify permission on the object), the item's owner (or a member of the item's group **when the item's own group permissions carry modify and copy**: an item its owner never shared with the group stays private whoever is in the object's group), and modify and copy on the item. A **group-owned**
  object's notecard is saved by a member of the owning group while the group's mask allows it, and by no one else; a test with a live group and a deeded object
  covers it (`NotecardTaskCapabilityTests`).
- **What is stored.** A notecard asset, checked and recorded as any save (the same `RecordNotecardSave`: rules (a) and (b), the saver being the agent who saved, the
  replaced asset the task item's current one), then stored, then the item points at it. An asset whose record could not be written is not stored and the item keeps
  its asset; the viewer is told (`state: "error"`, an alert). A save is answered `complete` with the new asset only when the notecard was stored, recorded and
  named by the item (a failure is `error`, so the viewer never believes a save that did not happen).
- **The script path refuses what is not a script.** `UpdateScriptTask` now refuses an item whose type is not LSL text (it used to point a task notecard at a script
  asset, which had no record and so offered nothing to copy).
- **UDP and capability parity.** The UDP path (`UpdateTaskInventory` with a transaction, then the task item update) stays and is checked the same way for the
  record. A transactional update of a notecard item also needs `CanEditNotecard` (it asked only `CanEditObjectInventory`, modify on the object, before the review
  of stage 3), and the upload's stored type must match the item's (a notecard item takes a notecard upload, a script item a script upload); a refused update applies
  nothing. The record is made on both paths and an item that cannot be copied is the same on both.

## Failure behaviour

| What fails | What happens |
| --- | --- |
| The record cannot be written at a save | the save is refused: capability `error` and an alert; UDP upload reported failed and not stored; an AISv3 `hash_id` update whose rows cannot be carried is a `503` and leaves the item on its old asset; `iwMakeNotecard` reports its own failure |
| The notecard is over `notecard_max_bytes` | refused, "That notecard is too large to save." |
| The record cannot be read at a copy | refused, "try again later"; never taken as a legacy notecard |
| A legacy notecard whose item its creator does not hold (or a library item), or an asset not stored as a notecard, or over the size limit | refused, "That item is not available from this notecard."; remembered for 5 minutes per asset, at most 1000 assets, per region process |
| A region whose database lacks core upgrade 14 | refuses to save a notecard and to copy out of one, and logs the MySQL error: run `hc-database --upgrade --type core` first ([upgrading.md](../upgrading.md)) |

Nothing logs a notecard's text, an embedded item's name or an asset's bytes: IDs and exception types only.

## `CanCopyObjectInventory`

The permission hook `CanCopyObjectInventory` answered true for everyone and its only caller was the old `CopyInventoryFromNotecard`, which is why a visitor could copy
out of a notecard in someone else's object. Stage 1 replaced the call with the transfer's own tests (`CanViewNotecard` for an inventory notecard, `CanEditNotecard`
for one in an object). Nothing in `src/` read the hook after that (a search for `CopyObjectInventory` finds only its own delegate, event, wrapper, registration and
handler), so it was removed with the rest.

## Known limits and follow-ups (the stage 3 review)

- **An attachment is an object like any other.** A notecard in an object that someone else is wearing can be saved by a member of the object's group when the object's
  group mask, the item's group permissions and the item's own permissions allow it (the in-world meaning of sharing with a group); nothing here treats a worn object
  differently.
- **The uploader a ticket creates stays registered until its bytes arrive.** `UpdateNotecardTaskInventory`, like the older uploaders (`UpdateNotecardAgentInventory`,
  `UpdateScriptTask`, `NewFileAgentInventory`), registers a handler for a ticket and removes it only when a POST comes; a ticket that is never used is not removed, and
  tickets are not rate limited. The URL is a random capability the agent alone was given. A clean-up of uploaders that were never used, and a limit on how many an
  agent may hold, is a follow-up for all of them together, not done here.
- **The UDP path and the capability now agree on who may replace a task notecard's asset** (`CanEditNotecard`, and the upload's stored type must match the item's
  type), but the UDP path still accepts a name or permission change of such an item from anyone who may change the object's contents.
- **A task notecard or script is served only as the item's own asset** (`HandleTransferRequest`); a viewer that has no asset ID for an item a group owns asks with a
  zero ID, which is resolved to the item's asset for an editor.

