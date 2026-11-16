# 0010. `hal*` and `HAL_*` are compiler aliases of the `iw*` functions and `IW_*` constants

- Status: Accepted
- Date: 2026-11-16 (decided 2026-11-12, owner)

## Context

Halcyon's own LSL functions and constants carry the prefix of the grid it was written for, `iw` and `IW_`. In 2018 the owner
wrote a branch, `phlox/hal_prefixes` ("iw* to hal* with aliasing for the former"), that renamed the 81 functions to `hal*` and the
85 constants to `HAL_*`, kept the old names working, and generated about 80 new methods in `ISystemAPI`, the shim and the engine
to do it. It was never merged.

Scripts in existing grids use the `iw` names and must keep working. New scripts should be able to use names that say
Halcyon.

## Decision

1. **Every function `iwName` may also be written `halName`, and every constant `IW_NAME` as `HAL_NAME`.** The set is the branch's:
   81 functions and 85 constants, the two lists in `tests/Halcyon.Phlox.Tests/FullTests/HalAliasBranchNames.cs`.
2. **The aliases exist in the compiler only.** `SymbolTable` defines each `hal` name with the signature of its `iw` original
   and each `HAL_` constant with its type and value; `BytecodeGenerator` resolves a `hal` name to the same `TableIndex`
   (`Compiler/HalAliases.cs` holds the rule). The bytecode is identical whichever spelling a script uses; nothing is added to
   `ISystemAPI`, `SyscallShim`, `Defaults.SystemMethods` or the engine, and no `TableIndex` is spent. Saved scripts and saved
   state are unaffected.
3. **The rule is mechanical.** A system function whose name is `iw` followed by an upper-case letter, and a constant starting
   `IW_`, get an alias; a function or constant added later gets its alias with no further step. `NoHalNameExistsThatTheBranchDidNotHave`
   lists such an addition so it is noticed, and asks for it to be added to the list.
4. **The `iw` names keep working, with no warning and no deprecation.** A script may mix both spellings.
5. **Only `iw` functions and `IW_` constants have aliases.** `ll*`, `bot*` and the rest are untouched.

## Consequences

- A script that declares its own function or global named exactly like one of the 166 new names (for example a user function
  `halIntRand`) now collides with the system name, as it would with `iwIntRand`. The names are unusual enough that none is known;
  the script's compile error names the symbol.
- Error messages quote the name the script used (`Function halGiveMoney() takes ...`).
- The golden corpus is unchanged except for two additions, `programs/hal-names.lsl` and `programs/hal-names-iw.lsl`, whose goldens
  differ only in the syscall names of the assembly listing, never in the compiled script.
- Tests: one generated test per function and per constant compiles a script with the `hal` name and one with the `iw` name and
  compares bytecode, constant pool and global count; the branch's lists are checked name by name.
- The editor syntax file (brief 20), if generated, should list the `hal` names too; it is generated from `Defaults` and does not
  know the aliases, so it has to read `HalAliases` as well.

## Alternatives

- **The branch's way**: separate `hal*` methods in the API, the shim and the engine for each function. About 80 new methods that
  do nothing but forward, new table indexes, and two names to keep in step for ever. Rejected by the owner (2026-11-12).
- **Rename and keep the old as the alias** (the `hal` name primary): the same code with the roles swapped; no gain, and the
  assembly listings, the error messages and every existing document would change.

## Evidence

- The branch `phlox/hal_prefixes` (commits `ba820ed2`, `42b57508`); its local copy is kept until the owner has seen this result.
- The function and constant sets are equal to the branch's: every `iw` name in `Defaults.SystemMethods` and every `IW_` constant in
  `DefaultConstants.Constants` maps to a name in the branch, except the typo `halIntRange` in the branch's `funcs.txt` (its
  `Defaults.cs` says `halIntRandRange`).
