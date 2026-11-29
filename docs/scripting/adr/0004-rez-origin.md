# 0004. Rez origin: the rezzer's key and the start string, kept with the group

- Status: Accepted 2026-11-29 (proposed the same day); implemented 2026-11-29 and reviewed (a fresh-context security review, findings A1 to A4, fixed). The owner answered question 3 (see "Owner's answers"); AGENTS.md rule 5 asks for a record before a stored format changes and this is it.
- Date: 2026-11-29
- Decided by: the owner (handoff brief 105, batch S1-4; the design is the worker's)
- Builds on: thoosa/0001 (a new member, never a reused number), 0047 (a minor's schema script may add a nullable column last with `ALGORITHM=INSTANT`), scripting/0003 (the same place and the same rules: the root's row, a group-level element, a Thoosa group member)
- Read with: [lsl-coverage.md](../../lsl-coverage.md#added-in-batch-s1-4-rez-and-derez-function-table-622-to-625) (every rule and the permission table)

## Context

Second Life lets a script rez an object with a string (`llRezObjectWithParams`, `REZ_PARAM_STRING`, at most 1024 bytes) that any script in the new object's root prim reads with `llGetStartString`, and the wiki says it **persists through script resets, region crossings and region restarts**; and it records which object or avatar rezzed an object (`OBJECT_REZZER_KEY` of `llGetObjectDetails`, `llDetectedRezzer`). `llDerezObject` may take only an object the calling object rezzed, so the rezzer is also what a permission reads. Both facts must therefore be stored with the object: two small values, no more.

## Decision

1. **Two values belong to the group**: `SceneObjectGroup.RezzerId` (a key; the zero key is none) and `SceneObjectGroup.StartString` (at most 1024 bytes of UTF-8, cut between characters; never null). They are the group's, as the linkset data is: an unlinked child starts with none and a linked-in group's values are dropped, as Second Life documents a delinked child as having no rezzer.
2. **Stored everywhere an object is stored, and only when set**: the region database (`prims.RezzerKey binary(16)` and `prims.StartString varbinary(1024)`, both nullable, **in region upgrade 4 in place** because every 10.0 upgrade is unreleased: AGENTS.md rule 16; written on the root's row only, NULL on every other; read from the root's row only; bytes, so no collation can fold or trim what a script wrote); Thoosa `SceneObjectGroupSnapshot` **members 6** (`Guid?`) **and 7** (`byte[]`, UTF-8), omitted when empty (members 1 to 5 are taken: 5 by linkset data); the object XML as two group-level elements, `<HalcyonRezzerKey>` (a UUID in text) and `<HalcyonStartString>` (base64 of the UTF-8 bytes, so that no character can break the XML), read from a **direct child of the group** only and written only when set. **An object that has neither is stored byte for byte as before** (tested). A region of 0.9.x ignores both and loses them when it saves or sends the object on.
3. **Read defensively.** A value from a database, a body or a file is checked and a bad one is dropped alone, with one log line that names the object and the failed check and never the text: a key that is not 16 bytes or not a UUID, a string over 1024 bytes or not strict UTF-8, text over 1368 characters in an element. A database made before the columns were added to the unreleased upgrade stops the region at start with one message that says to reset it.
4. **Set by a rez, never copied from a stored object.** A script's rez (`Scene.RezObject`, the one path of `llRezObject`, `llRezAtRoot` and `llRezObjectWithParams`) sets the rezzer to the **root key of the rezzing object** and the string to the one the call gave (none for `llRezObject`); an avatar's rez from an inventory, an avatar wearing an object from an inventory and an avatar dropping a worn object to the ground set the rezzer to the avatar and no string (found by the review: without the last two, an object rezzed by A, taken, worn and dropped still named A, which could then derez it). So a take stores the values, and the next rez replaces them (what the wiki says of an object "rezzed manually": no start string). A copy in the world (Ctrl-drag, a backup) keeps both, as a copy keeps everything else.
5. **Survives**: a restart, a crossing, an archive round trip, a take and a take copy (stored, then replaced by the next rez). **Does not**: a link into another group (the group linked to keeps its own), an unlink (the child starts with none).
6. **One runtime value is not stored**: the inventory item an object was rezzed from (`RezzedFromItemId`), which `DEREZ_TO_INVENTORY` needs. It is lost with a restart or a crossing and `DEREZ_TO_INVENTORY` then answers FALSE (default-deny); the other flags do not need it.
7. **Script state**: `DetectVariables` (the pending detection data a script's state carries across a crossing) gains **protobuf member 27**, the rezzer of the detected object as text, filled when the event is posted; a state written before reads as none.

## Alternatives considered

- **A per-prim field** (every prim's own rezzer): Second Life's wiki treats the rezzer as the object's and a delinked child as having none; a per-prim field would need a rule for every link and unlink and would store 16 bytes on every row for nothing. The group's is stored once on the root's row.
- **Keeping the string in the script state** (`llGetStartParameter` lives there): the wiki says the root prim holds the string, so any script in it, added later or reset, reads it; the script state is lost when a script is removed.
- **Text columns** (`char(36)`, `varchar(1024)`): each needs a character set and a collation, a row in the text-column table, and a collation folds or trims text (a trailing space is not significant in `utf8mb4_unicode_520_ci`). Bytes are exact and cost the same.
- **One item id stored too** (so that `DEREZ_TO_INVENTORY` survives a restart): rejected for now; one more stored value for the one rare flag, and the answer without it is the safe one.

## Questions for the owner

1. **The storage above (two nullable binary columns in region upgrade 4, Thoosa group members 6 and 7, two group-level XML elements, `DetectVariables` member 27)?** Recommendation: **yes**: additive, unreleased, tested byte for byte against the old form.
2. **The rezzer of a script's rez is the root key of the rezzing object (not the key of the prim whose script rezzed it)?** It is Proposed (the wiki says "the object"); the Second Life check request asks. Recommendation: **yes**: `llDerezObject` then works from any script of the rezzing linkset.
3. **Should `DEREZ_TO_INVENTORY` survive a restart (store the item id)?** Recommendation: **no** until a scripter asks.

## Owner's answers (2026-11-29)

3. **`DEREZ_TO_INVENTORY` and a restart or a crossing: accepted for 10.0.** The item an object was rezzed from is **not stored**; `DEREZ_TO_INVENTORY` answers FALSE after a restart or a crossing (and for a copy), the other two flags do not need the item. May be revisited later (one more stored value, a Thoosa member and a column) if scripters ask.

Questions 1 and 2 stand as recommended: the storage above, and the root key of the rezzing object as the rezzer (the Second Life check request asks whether the prim's key is meant).

## Review fixes (2026-11-29)

A fresh-context security review of the build found, and the build fixed: (A1) `DEREZ_TO_INVENTORY` kept the item's old permissions, so a no-transfer item or prim put into the object since the rez, or a next-owner restriction, was washed out: it now ANDs the item's base, current and next-owner permissions with what a take of the object would write (it never loosens; chosen over refusing because a legitimate derez of an object that gained a restriction still works, and the item only gets more restricted); (A2) the `REZ_OMEGA` bound is worked out the way `llTargetOmega` computes the spin for a physical and a non-physical object; (A3) an object worn from an inventory, and a worn object dropped to the ground, record the avatar as the rezzer (point 4); (A4) a copy forgets the runtime-only item id (point 6), `REZ_FLAG_PHYSICAL` honours the region's physical size limit as `llSetStatus` does, and any asset store failure is the same silent refusal.
