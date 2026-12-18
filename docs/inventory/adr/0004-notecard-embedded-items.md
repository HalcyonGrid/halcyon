# 0004. Items embedded in notecards: a record made when the notecard is saved, read when an item is copied out

- Status: Accepted (2026-11-17, the owner, with the answers below; open question 7 is a Firestorm run still to do)
- Date: 2026-11-17
- Concerns: GitHub issues #110 ("Embedded notecard missing from the database") and #163 (task-notecard uploads; inventory loss with newer viewers)
- Builds on: inventory/0002 (point 9, the upload a viewer names by `hash_id`; point 12, the permissions a recipient gets), [docs/inventory/write-failures.md](../write-failures.md) (a write that fails throws)

## Context

A notecard can carry inventory items: a landmark, a texture, another notecard, an object. The viewer writes them into the
notecard's asset, and anyone who can read the notecard clicks one to get a copy in their own inventory
(`CopyInventoryFromNotecard`). Issue #110 reported embedded notecards "missing from the database", and said that a nested
item "still points at the sender's inventory", which the recipient may not read, so transfers would need to copy the
embedded items. A covenant test showed new notecards "missing" after a relog while copies of existing ones stuck. Issue
#163 said a candidate fix separates task-notecard uploads (a notecard saved inside an object) and fixes "inventory loss
with newer Firestorm". The candidate fix is outside this repository and was not used: this record designs from the problem
and the code here.

### The protocol, as the viewers speak it

**The asset.** A notecard asset is text, `Linden text version 2`, in this shape (tabs as written by
`LLInventoryItem::exportLegacyStream`):

```
Linden text version 2
{
LLEmbeddedItems version 1
{
count 1
{
ext char index 0
	inv_item	0
	{
		item_id	<the item's ID in the embedder's inventory>
		parent_id	<its folder>
	permissions 0
	{
		base_mask	<hex>
		owner_mask	<hex>
		group_mask	<hex>
		everyone_mask	<hex>
		next_owner_mask	<hex>
		creator_id	<uuid>
		owner_id	<the embedder>
		last_owner_id	<uuid>
		group_id	<uuid>
	}
		asset_id	<uuid>          (or shadow_id, the asset ID scrambled, for an item that is not full permission)
		type	texture
		inv_type	texture
		flags	00000000
	sale_info	0
	{
		sale_type	not
		sale_price	10
	}
		name	<name>|
		desc	<description>|
		creation_date	<unix time>
	}
}
}
Text length <bytes>
<UTF-8 text; embedded item n is the character U+100000 + n>}
```

Everything in it, the permissions included, is **written by the viewer**. The server has never parsed it on save.

**Embedding.** The Linden viewer (and every viewer derived from it) lets an item be dropped into a notecard only when the
item's next-owner mask is modify, copy and transfer (`LLViewerTextEditor::handleDragAndDrop`, `PERM_ITEM_UNRESTRICTED`;
tooltip `TooltipNotecardOwnerRestrictedDrop`). That is a viewer rule: nothing on the server enforces it.

**Using one.** A click on an embedded texture, sound, landmark, calling card, setting or material opens it from its asset ID;
a notecard, script, wearable, object, animation or gesture asks "copy to inventory?" first (`openEmbeddedItem`,
`showCopyToInvDialog`). The copy is `copy_inventory_from_notecard` (llviewerinventory.cpp): a POST to the
`CopyInventoryFromNotecard` capability of `{notecard-id, object-id, item-id, folder-id, callback-id}`, with `notecard-id` the
notecard's item ID (in the agent's inventory, or in the object named by `object-id`), `item-id` the embedded item's
`item_id`, and `folder-id` null ("let the sim do that"). There is no UDP fallback in the current viewer. The viewer then
waits for the created item with **that `callback-id`** to run what it registered: open the copied notecard
(`LLEmbeddedNotecardOpener`), or show the copied landmark (`LLEmbeddedLandmarkCopied`).

**Saving.** `LLPreviewNotecard::saveIfNeeded` (llpreviewnotecard.cpp, read 2026-11-17) uses the capabilities only when the
region offers **both** `UpdateNotecardAgentInventory` and `UpdateNotecardTaskInventory`
(`if (!agent_url.empty() && !task_url.empty())`); otherwise, for an inventory notecard and a task notecard alike, it takes
the old path: a UDP `AssetUploadRequest` (asset ID `UUID.Combine(transaction, secure session)`, the bytes inline or by
Xfer), then on success `onSaveComplete` updates the item with the transaction ID: for an inventory item through
`updateServer` (AISv3 `PATCH /item/{id}` with `hash_id` where the grid has AISv3; Firestorm keeps a UDP
`UpdateInventoryItem` fallback; the current Linden viewer's `updateServer` has none), for a task item through UDP
`UpdateTaskInventory` with the transaction ID.

### What was reproduced

`tests/Halcyon.ViewerTests/EmbeddedNotecardItemTests.cs` drives a real grid-mode region with headless viewers the way the
viewers above do. The fixture is `[Explicit]`, so the suite never runs it; it was run on 2026-11-17 on this branch.

| Test | Result today | What it shows |
| --- | --- | --- |
| `AnEmbeddedItemCopiedOutIsNeverMorePermissiveThanTheItemTheSaverHeld` | **fails** | Alice holds a texture copy/transfer only, next owner transfer only. She embeds it (as a modified viewer may) and copies it out of her own notecard: the copy is base and current `0x9E000` (modify, copy, transfer, move and **export**). |
| `AVisitorCannotCopyAnEmbeddedItemOutOfANotecardInSomeoneElsesObject` | **fails** | Bob, a visitor, reads the item IDs of Alice's box (`RequestTaskInventory`), posts `CopyInventoryFromNotecard` naming her notecard in it, and gets the embedded texture with full permissions and export. He cannot read that notecard. |
| `TheCopysCreateUpdateCarriesTheViewersCallbackId` | **fails** | The viewer sent `callback-id` 4242; the created item came back with callback 0. A click on an embedded notecard or landmark copies it and then does nothing. |
| `ARecipientCopiesAnEmbeddedItemAfterTheSenderDeletedTheOriginal` | passes | Halcyon's copy does not look the item up in the sender's inventory: after Alice deletes the original, Bob still copies it out of the notecard she gave him. #110's "points at the sender's inventory" is not this code's defect. |
| `ANotecardSavedTheWayALindenViewerSavesItHereSurvivesARelog` | passes | The region offers `UpdateNotecardAgentInventory` and not `UpdateNotecardTaskInventory`, so the old path is what the viewers use here. A UDP upload then AISv3 `hash_id` stores the notecard; after a new login the inventory-item transfer serves it (status 0, not -2, the viewer's "missing from database"). |
| `ATaskNotecardSavedTheWayALindenViewerSavesItHereChangesTheNotecardInTheObject` | passes | The old path for a notecard in an object (UDP upload, then `UpdateTaskInventory` with the transaction) changes the item's asset to the upload. |

Not reproduced, and why: no Firestorm or Linden viewer runs here, so "inventory loss with newer Firestorm" and the covenant
symptom are reasoned from the viewers' source below, not watched; the covenant's "unless the name was completely different"
is not explained by anything found.

### Root causes

1. **The copy trusts the viewer's bytes and grants everything.** `InventoryCapsModule.CopyInventoryFromNotecard`
   (`OpenSim/Region/CoreModules/Capabilities/InventoryCapsModule.cs` 932-952) finds the embedded item by `item-id` in the
   decoded asset and makes a new item from the asset's own `asset_id`, creator, name, type and flags, with base and current
   `All | Export`, next `All`, the embedded permissions ignored (line 947 is the commented-out base mask). The asset is the
   viewer's own text, never checked on save (`Scene.CapsUpdateInventoryItemAsset`, `Scene.Inventory.cs` 262-277, stores the
   bytes as given; so do `AssetXferUploader.StoreUploadedAsset` 201-218 and the task path in `AgentAssetsTransactions` 156-201).
   Anyone who can write a notecard can name any asset ID they have seen (the fetch capabilities send an item's `asset_id` to
   its owner, `FetchCapabilities.cs` 457, for no-modify items too) and get a full-permission, exportable item of it, with a
   creator of their choosing.
2. **A notecard in an object is not checked for readability.** For a task notecard the copy asks only
   `Permissions.CanCopyObjectInventory` (`InventoryCapsModule.cs` 908), which answers true for everyone
   (`PermissionsModule.cs` 2049-2055); the asset is then read with an internal request. Reading the same notecard needs
   `CanEditNotecard` (`LLClientView.cs` 12016-12020). The item is not null-checked either (line 910 dereferences it).
   An inventory notecard is checked only for its owner (line 920), not for its type or for `CanViewNotecard`.
3. **The callback ID is dropped.** The request's `callback-id` is never read (lines 890-894) and the item is sent with 0
   (line 966). The viewer's opener for an embedded notecard or landmark never runs.
4. **`UpdateNotecardTaskInventory` is not offered** (`InventoryCapsModule.cs` 186-202: the path is named
   `m_notecardTaskUpdatePath` and is registered as `UpdateScriptTask`, a fossil of the two once sharing a handler). Because
   of the viewer's two-capability gate, every notecard save on Halcyon, in inventory or in an object, takes the old UDP path,
   and `UpdateNotecardAgentInventory` is never used by Linden-derived viewers for notecards. If the task capability were
   simply pointed at the script handler, a notecard would be stored as an LSL asset and compiled:
   `Scene.CapsUpdateTaskInventoryScriptAsset` forces `AssetType.LSLText` (`Scene.Inventory.cs` 374) and its permission test,
   `CanEditScript`, does not look at the item's type (`PermissionsModule.cs` 1231-1240). That is the "separate the
   task-notecard upload" of #163.
5. **Before brief 18, the old path lost the save.** The region held an upload until a UDP update arrived and only then stored
   it under a random ID; with no AISv3, a viewer whose `updateServer` has no UDP fallback never sent one, so the asset was never
   stored and the item kept its old asset: a new notecard reads empty or "missing" after a relog, a notecard dragged onto the
   covenant names an asset that does not exist, and copies of notecards saved long ago keep working. Inventory/0002 point 9
   (store every upload at completion under `UUID.Combine(transaction, secure session)`, `AssetXferUploader.cs` 194-218) and the
   AISv3 `hash_id` update (`AisService.cs` 1066-1073) fixed this; the passing test above is the evidence. This is also the most
   likely reading of #163's "inventory loss with newer Firestorm" together with the folder creation that brief 18 added (#153):
   both are gone with AISv3. It needs the owner's run of a current Firestorm to be confirmed.
6. **Smaller defects found on the way:** a new notecard made with no transaction gets a one-byte asset, not an empty notecard
   (`Scene.Inventory.cs` 1131), so embedding a notecard that was never saved embeds that byte; the copy puts the item in the
   null folder the viewer sent and relies on `CachedUserInfo.AddItem` to choose one (it does, `CachedUserInfo.cs` 522-534);
   `NewFileAgentInventory` takes its asset type from the request (to be checked: whether it accepts a notecard, which would be
   one more unchecked way in).

## Options considered

The costs are rated for: data integrity (can anything be lost or half made), the permission model (can anyone get more than
they are entitled to), performance, viewer compatibility, and the migration of notecards already stored.

**A. A record of the embedded items, made when a notecard is saved and keyed by the notecard's asset; the copy reads only the
record (recommended).** Every path that stores a notecard checks each embedded item against the saver's own inventory and
writes the ones that pass to a table keyed by the notecard's asset ID; the copy builds the new item from that row with the give
rule, never from the bytes. A notecard keeps its asset ID when it is given, rezzed, dropped, attached to a notice or bought, so
the record follows it and no transfer path changes.
- Integrity: no write on any transfer; one insert-once write per save, before the item points at the new asset; a save is
  never refused because of an embedded item, so no text is lost.
- Permissions: an entitlement exists only where the saver held a copyable, transferable, modifiable item; the copy gets the
  next-owner permissions; readability is checked; the viewer's own rule becomes the server's.
- Performance: one parse and one inventory query per save, one primary-key read per copy.
- Viewers: no wire change; the callback ID and the task capability fix two viewer features.
- Migration: none of the stored notecards changes; a notecard saved before has no record and goes through a one-time bridge on
  first use (decision 7).

**B. Copy the embedded items at every transfer** (what #110's comment suggests): when a notecard crosses agents, put a copy of
each embedded item in the recipient's inventory (or a hidden folder) and rewrite the notecard to point at the copies.
- Integrity: every give becomes several writes plus a new asset, not atomic, with a no-copy original deleted at the end
  (write-failures.md policy 6 for each); a failure part-way leaves a notecard pointing at copies that are not there.
- Permissions: the recipient is sent items they never asked for (a sender pushes content into someone's inventory), and the
  content still comes from the unchecked bytes unless A's check is added as well.
- Performance: a notecard with 20 landmarks given to a group of 500 is 10,000 items and 500 assets.
- Viewers: the recipient's inventory fills with items they did not click; the notecard they hold is not the one sent.
- Migration: every stored notecard is rewritten on its next transfer; every transfer path (give, folder give, notices,
  `llGiveInventory`, task moves, buys, AISv3) has to be changed and kept changed. Rejected.

**C. Look the embedded item up live, by `item_id`, in the sender's or the creator's inventory at copy time** (the model #110
describes).
- Integrity: the copy breaks when the original is deleted, moved or changed, which is the reported bug.
- Permissions: needs a cross-agent read of someone else's inventory; "the sender" is not recorded anywhere (an item has no
  last-owner field), so it would be the notecard's creator, who need not be the embedder.
- Performance: an extra inventory read per copy.
- Viewers: no change.
- Migration: none. Rejected as the design; used once per legacy item as the bridge in A (decision 7).

**D. Harden the copy only, from the notecard's own bytes, with no record.** Check readability, send the callback ID, and give
the copy the permissions of the embedded block cut by the give rule, never export.
- Integrity: no new state.
- Permissions: closes the visitor hole and the export bit, but the saver still writes the block, so a modified viewer still
  mints full copies of anything it can name.
- Performance: none.
- Viewers: none.
- Migration: none. Not enough alone; it is stage 1 of A, shipped first because it closes the two holes anyone can use today.

**E. As A, but the trust carried inside the asset**: the server rewrites the embedded block on save and puts an HMAC over the
asset in its asset-server description.
- Integrity: no table, but the metadata is set once by whichever path stores the asset first and cannot be corrected.
- Permissions: as A while the key stays secret; one leaked key forges every notecard on the grid, and a key change
  invalidates every notecard saved before it.
- Performance: as A.
- Viewers: as A (viewers never see asset descriptions of notecards).
- Migration: as A, plus a key every region must hold for ever. Rejected: a secret is worse than a table.

## Decision

Option A, in the stages of the implementation brief. In detail:

### 1. What counts as an embedded item the server stands behind

An embedded item is **accepted** when, at the moment the notecard is saved, one of these holds:

- **(a) The saver holds it.** The saver's inventory has an item with the embedded `item_id`, owned by the saver, whose asset ID,
  asset type and inventory type are the embedded ones, whose base, current and next-owner masks all include modify, copy and
  transfer (the viewer's rule, held by the server, on all three masks so that no-copy-for-me cannot be embedded either), and
  whose type is not a link, a folder link, or a folder. A library notecard's items are checked the same way against the library.
- **(b) It was already accepted in the notecard this save replaces.** The capability paths and the UDP update paths know the
  item being saved; an embedded item with the same `item_id` and asset ID as an accepted row of that item's current asset
  keeps its row (its saver and masks unchanged). So a resident who embedded a landmark, then deleted their own copy, can still
  edit the notecard's text and save it.

Anything else is kept in the notecard as written, so the viewer still shows it, but is not accepted: a copy of it is refused.
**A save is never refused because of an embedded item.**

### 2. The record

Two tables in the core database (one core upgrade, the schema dump and `docs/database.md` together; text columns `utf8mb4`
with `utf8mb4_unicode_520_ci`):

- `notecard_checked`: `notecard_asset` (primary key), `saver_id`, `checked_at`, `embedded_count`, `accepted_count`. A row
  means the asset was checked when it was saved, even if nothing in it was accepted. Its absence means a notecard saved before
  this change (decision 7).
- `notecard_embedded`: primary key (`notecard_asset`, `item_id`), then `asset_id`, `asset_type`, `inv_type`, `flags`, `name`,
  `description`, `creator_id`, `saver_id`, `base_mask`, `current_mask`, `next_mask`, `source` (1 accepted at save, 2 bridged
  from a legacy notecard), `created`. The masks, creator, name and type are **the stored item's**, never the notecard's block.

Both are written once and never updated. A notecard asset is immutable and its ID is new for every save, so a row is true for
as long as the asset exists. Nothing is ever deleted (assets are not either).

The notecard's bytes are stored as uploaded: the server does not rewrite the embedded block. The record is the authority; the
block is what viewers display.

### 3. Every path that stores a notecard asset checks it

The check is one function, called by: `Scene.CapsUpdateInventoryItemAsset` (`UpdateNotecardAgentInventory`); the new
`UpdateNotecardTaskInventory` (decision 6); `AssetXferUploader` (UDP upload, both at completion and at create), which knows the
saver and checks rule (a) at completion, and rule (b) when the item update names its transaction; the AISv3 `hash_id` update,
which names an asset the region has already checked at completion. `CreateTaskInventoryItem` and `iwMakeNotecard` write
notecards with no embedded items and record them as checked with none; `NewFileAgentInventory` refuses a notecard. Order:
parse, check, write the record (one transaction, `INSERT IGNORE`, so a retried save writes the same rows), store the asset,
then point the item at it.

### 4. Copying an item out

`CopyInventoryFromNotecard`:

1. Reads `callback-id` and answers with it in `UpdateCreateInventoryItem`.
2. The notecard must be one the agent may read, by the same test that serves its asset: an inventory notecard is the agent's
   own item of type notecard and passes `CanViewNotecard`; a task notecard exists in the object and passes `CanEditNotecard`
   for that object (what `LLClientView.HandleTransferRequest` asks). Anything else is refused.
3. The row (`notecard asset`, `item-id`) decides. No row, and the asset was checked: refused, "That item is not available from
   this notecard." No row, and the asset was never checked: the bridge (decision 7).
4. The copy: owner the agent; creator, asset, types, flags, name and description from the row; permissions by the give rule
   (`Scene.CalcItemPermsFromInvItem` with an owner transfer: base and current cut by next, everyone and group 0, no group, the
   slam kept for an object) unless the agent is the row's saver, who gets the row's masks; export only as
   `InventoryItemRules` allows it. The folder is the request's when it is one of the agent's folders, else the default folder
   for the type.
5. The store write goes through `InventoryWriteGuard` (a failure alerts the viewer and sends nothing as created).

Copying is not idempotent on purpose: each click is a copy, as in Second Life. Every accepted item is copyable, so a duplicate
from a write that committed but was reported failed costs nothing (write-failures.md policy 1a).

### 5. What happens when a notecard crosses agents

Nothing new. A give, a folder give, an inventory offer to someone offline (delivered at give time in Halcyon), a group notice
attachment, a drop into an object, `llGiveInventory`, a rez of an object holding the notecard and a take back, a buy of a copy
or of contents, an AISv3 copy (the library only) and a copy out of another agent's inventory (refused since brief 29) all make
an item with the notecard's asset ID, and the record is keyed by that ID. **No embedded item is created in anyone's inventory
until that person asks for it.** Halcyon has no inventory mail. The recipient's permissions on the notecard decide only
whether they may read it; the embedded items' permissions come from the record.

### 6. `UpdateNotecardTaskInventory`

Offered with its own handler, not the script one: `POST {item_id, task_id}` answers `{uploader, state: "upload"}`; the upload
checks `CanEditNotecard(item, task, agent)`, that the task item exists and is a notecard (type and inventory type 7), checks
the embedded items (rule (b) against the task item's current asset), stores the asset as a notecard, sets the task item's asset
and answers `{state: "complete", new_asset, new_inventory_item}`. `UpdateScriptTask` refuses an item that is not a script.
With both notecard capabilities offered, Linden-derived viewers move every notecard save onto the capabilities; the UDP path
stays for other viewers and keeps its check. The capability list the tests pin (`capability-names.txt`) gains the name, on
purpose.

### 7. Notecards saved before this change

A notecard asset with no `notecard_checked` row is legacy. On the first copy of one of its items, the bridge checks rule (a)
against the inventory of **the creator of the notecard item being read** (or the library, for a library notecard), using the
`item_id` and asset ID of the embedded block. If it passes, a `source = 2` row is written and the copy proceeds; later copies
use the row, even after the creator deletes the original. If it fails, the copy is refused. Nothing is scanned or rewritten in
advance. A failed **read** of the record is never taken as "legacy": it refuses the copy ("try again later").

### 8. Failure, idempotency and concurrency

- Save: a record that cannot be written refuses the save (the caps path answers an empty update and the viewer is told; the UDP
  path reports the upload failed and does not store the asset, so a viewer never sends a `hash_id` for it); the item keeps its
  old asset, nothing is lost. A record that committed and was reported failed is written again identically by a retry.
- Copy: as decision 4.5; a bridge row that cannot be written is logged and the copy proceeds (it was made under the same
  check the row would record).
- Two regions bridging the same legacy item race on an insert-once row: the first wins, the second's insert is ignored.
- The check reads the saver's inventory at save time and not atomically with later changes: an embedded item is a snapshot of
  what the saver held when they saved, as in Second Life.
- All of it runs in the region; the inventory service is unchanged and holds no new state. Position: region-side, MySQL, read
  by primary key; nothing in the shared store.

### 9. Security

- **Can a recipient get an item they are not entitled to?** Only an item the saver held modifiable, copyable and transferable
  is accepted, its permissions and creator are the stored item's, the copy is cut to the next-owner mask, export follows the
  item rules, and only someone who may read the notecard can ask. Knowing an embedded `item_id` gains nothing without reading
  the notecard, because rows are keyed by the notecard's asset. A resident cannot make an item point at an asset ID they choose
  (an item's asset changes only through an upload; `hash_id` derives the ID from the secure session).
- **Can a sender make a recipient take an item they cannot see?** No: nothing is put in the recipient's inventory by a
  transfer; a copy is their own request. The name and type they see are the stored item's.
- **Denial of service.** A notecard asset over 256 KiB is refused at save (the text limit is 64 KiB); at most 256 embedded items
  are checked per notecard (the rest are not accepted); the check is one inventory query for all of them; copying reads one row
  and follows no reference, so a notecard that embeds a notecard is one level per request and a cycle costs nothing. Rows grow
  with saves of notecards that embed items, bounded by 256 per save, as assets grow with saves.
- Copies made before this change keep the `All | Export` they were given; they cannot be told apart from honest ones.

## Consequences

- Embedded items work as residents expect from Second Life, across any number of gives, and survive the sender deleting their
  original; a click on an embedded notecard or landmark opens it.
- A notecard written by a modified viewer can no longer mint permissions, and a visitor can no longer empty other residents'
  notecards.
- One behaviour change residents may notice: an item embedded in a notecard saved before the change whose creator no longer
  holds it (or never held it) cannot be copied out. The release notes say so; `docs/compatibility.md` lists it.
- The schema gains two tables (stored formats are contracts: AGENTS.md rule 5); the notecard format does not change.
- Linden-derived viewers save notecards through the capabilities once `UpdateNotecardTaskInventory` is offered; the old UDP
  path is kept and checked.

## Open questions for the owner

1. **Legacy items that cannot be bridged** (decision 7): refuse (recommended), or allow landmarks, textures, sounds and
   animations from the notecard's own block with next-owner permissions? Those four are already served to any viewer by asset
   ID, so the exception gives an inventory item and no content; it also lets a forged block choose the item's creator.
2. **Limits**: 256 KiB per notecard asset and 256 embedded items: acceptable? What Second Life uses is not known here.
3. **The masks rule**: all three of base, current and next modify/copy/transfer (recommended), or the viewer's next-owner mask
   only?
4. **The saver's own copy**: their own masks (recommended), or the give rule like everyone else?
5. **Copies already made with `All | Export`**: leave them (recommended; they cannot be told apart)?
6. **The covenant's "unless the name was completely different"**: which viewer and version, and the steps, if you still have
   them; nothing found explains the name part, and #110 should be closed only once a run on a current viewer shows it gone.
7. **Firestorm run**: confirm on your Firestorm 7 run that a notecard edited, saved, relogged and reopened keeps its text, in
   inventory and in an object, before and after `UpdateNotecardTaskInventory` is offered (the lines are in the brief).

## Answers of the owner, 2026-11-17

1. **Legacy items that cannot be bridged: refuse.** No exception for landmarks, textures, sounds or animations.
2. **Limits are per-grid settings, defaulting to 256 KiB per notecard asset and 256 embedded items.** The owner has no number of their own; the defaults stand until a grid changes them (a setting in the inventory service's and the region's configuration, documented with its default and its bounds, and stated in the upgrade notes).
3. **The masks rule: all three of base, current and next** must carry modify, copy and transfer for an item to pass.
4. **The saver's own copy keeps the saver's own masks.**
5. **Copies already made with `All | Export` are left alone.**
6. **The covenant's "unless the name was completely different":** the owner has no viewer, version or steps for it. #110 is closed only once a run on a current viewer shows the symptom gone.
7. **Firestorm run:** still to be done by the owner (the lines are in the brief).

## Evidence

- Reproduction: `tests/Halcyon.ViewerTests/EmbeddedNotecardItemTests.cs` (the table above; `[Explicit]`).
- Code: `OpenSim/Region/CoreModules/Capabilities/InventoryCapsModule.cs` (`RegisterHandlers`, `CopyInventoryFromNotecard`),
  `OpenSim/Region/CoreModules/World/Permissions/PermissionsModule.cs` (`CanCopyObjectInventory`, `CanEditNotecard`,
  `CanViewNotecard`, `CanEditScript`), `OpenSim/Region/Framework/Scenes/Scene.Inventory.cs` (`CapsUpdateInventoryItemAsset`,
  `CapsUpdateTaskInventoryScriptAsset`, `CreateAsset`, `CalcItemPermsFromInvItem`, `UpdateTaskInventory`),
  `OpenSim/Region/CoreModules/Agent/AssetTransaction/` (`AssetXferUploader`, `AgentAssetsTransactions`),
  `OpenSim/Grid/InventoryServer/AisService.cs` (`UpdateItem`, `hash_id`),
  `OpenSim/Region/ClientStack/LindenUDP/LLClientView.cs` (`HandleTransferRequest`, `SendInventoryItemCreateUpdate`),
  `OpenSim/Framework/AssetStore.cs` (`IsAssetRetrievalAllowed`: a notecard is never served by asset ID to a viewer).
- Viewer behaviour: the Linden viewer's `llpreviewnotecard.cpp` (`saveIfNeeded`, `onSaveComplete`), `llviewerinventory.cpp`
  (`copy_inventory_from_notecard`, `update_inventory_item`, `updateServer`), `llviewertexteditor.cpp` (`handleDragAndDrop`,
  `openEmbeddedItem`, `copyInventory`), and Firestorm's `llviewerinventory.cpp` (the UDP fallback of `updateServer`), read
  2026-11-17.
- Related: inventory/0002 points 9 and 12, [docs/inventory/write-failures.md](../write-failures.md); the cross-agent copy
  refusal (found 2026-11-15: the UDP `CopyInventoryItem` packet names the agent to copy from and was honoured; a source outside the library and the caller's own inventory is now refused).
