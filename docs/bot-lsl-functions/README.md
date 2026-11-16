# Bot LSL functions

Reference pages (`Function Documentation/`) and example scripts (`Examples/`) for the `bot*` functions, which let a script create
and drive non-player avatars. Moved here from `doc/` on 2026-11-15, when they were checked against the code:

- All 31 example scripts compile with the Phlox compiler (`tools/Halcyon.Phlox.CompilerRunner`). That shows they use functions
  that exist and call them with the right types; it does not show that they behave as written.
- Every page but two describes a function the script engine implements (`LSLSystemAPI.cs`). The two that do not:
  `botGiveObject.txt` is the old name of `botGiveInventory(string botID, string destination, string inventory)`, whose
  page is missing; `bot_update.txt` is a changelog, not a function.
- Six implemented functions have no page: `botChangeOwner`, `botGetBotTags`, `botGiveInventory`, `botHasTag`,
  `botSearchBotOutfits` and `botSetProfile`. Their signatures are in `LSLSystemAPI.cs`.

`botOutfitAdd`, `botOutfitRemove` and `botOutfitSaveAs` (brief 23 item 6; example `bot Outfit From Prim.lsl`) build and change saved
outfits from items in a prim's inventory and from a live bot. They are Halcyon's: Second Life has no bots. They return `BOT_SUCCESS`,
`BOT_NOT_FOUND` or `BOT_ERROR`.

The behaviour of these functions is part of the LSL contract (AGENTS.md, rule 6): scripts in existing grids depend on them.
