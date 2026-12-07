# 0005. Inventory acquire time: the moment an item came to its prim, kept in a table of its own, in Thoosa and in the object XML

- Status: Proposed (2026-12-07). The first stored format of a minor (10.1) to be added under ADR 0047; it is accepted by the owner before it is merged (AGENTS.md rule 5).
- Date: 2026-12-07
- Decided by: pending acceptance (handoff brief 123 item B1b; the design is the worker's, from the coordinator's proposal)
- Builds on: 0047 (rolling upgrades within a major: a minor only adds; a table that has a writer of whole rows gains no column; what an older region saves without), thoosa/0001 (a new member, never a reused number), scripting/0003 and scripting/0004 (the same shape of decision: a stored value that travels with the object, and the tests that prove an object without it is stored as before)
- Read with: [lsl-coverage.md](../../lsl-coverage.md), [database.md](../../database.md) (region upgrade 5), [upgrading.md](../../upgrading.md) (the 10.1 steps)

## Context

`llGetInventoryAcquireTime(item)` answers when an item came to the prim a script is in. It was left out of batch S1-2 because the time is not held anywhere: `TaskInventoryItem.CreationDate` is when the item was made in the inventory it came from (a notecard written in 2019 and dropped into a prim today has a creation date in 2019 and was acquired today), and a new per-item value is a stored format in three forms (AGENTS.md rule 5).

What Second Life documents (read on its wiki, 2026-12-07; the wiki's text is not copied): the function answers a string `YYYY-MM-DDThh:mm:ssZ` in UTC, "when the item was added to the prim's inventory", accurate to the second; it has no forced delay; for an item that is not there it shouts an error on the debug channel and the page gives no value; editing a script or a notecard, or recompiling a script, does not change the time. The page does not say what happens when the item arrives with a rezzed object, when the object is taken and rezzed again, or when the object is copied.

What Halcyon has to fit it into (read at `d606b13c`):

- **`primitems` is written by `BulkStoreObjectInventories`** (`INSERT ... ON DUPLICATE KEY UPDATE`, every column named, 128 rows a statement) and by every region of 10.0.x, which knows no column added to it. ADR 0047 point 2 sends a new attribute of a whole-row writer (`REPLACE INTO`, an `INSERT` with no column list) to a table of its own; this writer names its columns, so the rule would allow a nullable column here (see "Alternatives considered"). The design below keeps the value in a table of its own regardless.
- **An item's id is unique** (`primitems.itemID` is its primary key); an item keeps its id through an edit, a recompile and a restart, gets a new one when the object is rezzed or copied in the world (`ResetInventoryIDs`), and an older region deletes the `primitems` row of an item taken out.
- **Thoosa** carries an item as `TaskInventoryItemSnapshot` (members 1 to 22) inside the part's inventory, in every object that crosses a border, is taken to an inventory or is sent between regions; **object XML** carries it as the item's element inside `<TaskInventory>`, written by the serialiser of the item type, which ignores an element it does not know.

## Decision

1. **The time is a property of the item**: `TaskInventoryItem.AcquiredDate`, whole seconds since 1970 UTC as an unsigned number, **0 meaning no time was recorded**. It is set when the item is added to a prim's inventory (`SceneObjectPartInventory.AddInventoryItem`: an agent's drop, a give, a script's copy-in by `llGiveInventory` or a pin, a viewer's or a script's new script or notecard) and **only then**.
2. **What counts as acquired** (followed from the wiki where it speaks, and decided here where it does not): the moment the item is added to this prim. **Not acquired again**: an edit, a recompile and a save (the item is updated in place, the wiki's rule), a restart, a crossing, a take of the object and a rez of it (the items of an object rezzed from an inventory keep the time they had in the prim they were in, though their ids are new), a copy of the object (in the world, a backup copy, a duplicate: the contents of the copy are the same items). **Acquired anew**: an item given to this prim from another prim or from an inventory, a script that replaces another by a pin (a new item), and an item created in the prim. The time of an item the wiki does not cover is the one a scripter would expect of an item that is *in* the prim: the time it first came to it.
3. **The answer**: `YYYY-MM-DDThh:mm:ssZ`, UTC, to the second, invariant culture (so it sorts as text). An item **with no recorded time answers its creation date** (stored before 10.1, or last saved by a region of 10.0.x): a fixed time that never moves with a load, never later than the true acquire time, and in the same format; 1970-01-01T00:00:00Z when that is 0 as well. **A missing item is an error on the debug channel and an empty string.** No delay.
4. **Stored in a table of its own, keyed by the item's id**: region upgrade 5, `primitem_acquired(itemID char(36) primary key, primID char(36) indexed, acquired bigint)`, `utf8mb4`. A row only for an item that has a time. Written with the item's `primitems` row, **removed with the item** (the item's deletion), **with its prim** (the prim's deletion, so an object's), and, at a region's load, **removed when it has no item** (a region of 10.0.x deletes the `primitems` row and does not know this table, so it leaves the row of an item it took out). Read at a region's load: the times of the region's prims' items.
5. **Travels with the object**: Thoosa `TaskInventoryItemSnapshot` **member 23** (`uint`, omitted at 0, written last), and the object XML element `<AcquiredDate>` of the item (written only when set; `ShouldSerializeAcquiredDate`). An object that has no recorded time is stored byte for byte as before.
6. **Mixed versions** (ADR 0047 points 1 and 4):
   - A region of 10.0.x reads an object that has the time without harm (an XML element and a protobuf member it does not know are skipped) and **saves it without the time**; the table is untouched by it, so a 10.1 region that loads that region's database again finds the time of every item that stays. An item that crossed through a 10.0.x region has lost its time in the stream and answers its creation date from then on (listed in the 10.1 upgrade guide).
   - The database is upgraded first (`hc-database --upgrade`, an additive script: ADR 0047 point 2), and a 10.1 region does not start on one that lacks it (the schema gate); a 10.0.x region on the upgraded database, and rolling back, are not affected.
   - A script that calls the function does not compile on a 10.0.x region (a name that region does not know), as for every new name of a minor.
7. **Proof of the older reader**: tests read the new XML with the item serialiser's member removed, and the new Thoosa bytes with a model that declares members 1 to 22 only, and show the old reader writes exactly what this minor writes for an item with no time.

## Alternatives considered

- **A nullable column on `primitems`**: the rule of ADR 0047 allows it (the writer names its columns and a 10.0.x region's statement leaves a column it does not name alone), it would go with the row when a region of 10.0.x deletes an item (no orphan row, no sweep at a load) and it needs no second statement per batch. Not taken here, because the design was decided as a table of its own keyed by the item's id (the shape `display_names` and the other per-id tables of the branch have), which no statement of any region of 10.0.x touches; the cost is the sweep at a load and one more statement per batch. Question 1 below asks the owner to confirm the table or to prefer the column.
- **The creation date for everything**: it is not the time the item came to the prim, so a script that lists "what was added since I last looked" would be wrong for every item dropped in from an old inventory.
- **A time that is the first load's time for items with none** (stamped when a 10.1 region first sees them): a fixed time then, but a wrong one, and one an older region's save would reset; the creation date is never wrong in the direction a script cares about (it is earlier than the truth) and does not depend on a load.
- **Storing the time in the item's description or flags**: both are scripts' and viewers' to edit.

## Consequences

- The first region script of a minor: `SchemaRequirements.Rdb` is 5, a 10.1 region needs `hc-database --upgrade --type rdb` first, and the upgrade guide's step 2 says so.
- An item that is in the database from before the upgrade, or has passed through a 10.0.x region, answers its creation date. There is no backfill (a minor's script never updates rows).
- A function table entry (626) is new in 10.1.
- `llGetInventoryAcquireTime` is the only script-visible change; no existing answer changes.

## Questions for the owner

1. **The storage above (a table of its own, Thoosa member 23, an XML element), or a nullable column on `primitems` in place of the table?** Recommendation: the table, as built; the column is the simpler alternative and is allowed by ADR 0047.
2. **An item with no recorded time answers its creation date** (rather than an empty string or the time of the first load)? Recommendation: yes.
3. **A copy of an object keeps each item's time** (the wiki does not say)? Recommendation: yes: the copy's contents are the same items, and a script in a copy that sorted by age would otherwise see every item as new.
