# 0010. `hal*` and `HAL_*` are compiler aliases of the `iw*` functions and `IW_*` constants

- Status: Accepted. Amended 2026-11-24 (Proposed: the owner accepts), see "Amendment 2026-11-24" at the end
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

## Amendment 2026-11-24 (Proposed: the owner accepts)

The text above is unchanged. This section adds to it; where the two disagree, this section rules. Cause: the owner decided on 2026-11-24 that "the `iw` prefix is on a retirement
path" and that new LSL functions and constants take the `hal` / `HAL_` prefix. The wind and air controls of ADR physics/0007 (decision 6, "Script control") are the first such
functions, and the decision above knows `hal` names only as aliases.

### What is added

1. **A new function or constant may be defined under its `hal` / `HAL_` name alone**, with no `iw` original and no alias. It is an ordinary system function or constant of the
   tables (`ISystemAPI`, the shim and `Defaults.SystemMethods`; `DefaultConstants.Constants`) whose name starts `hal` followed by an upper-case letter, or `HAL_`. Nothing in the
   compiler changes: `HalAliases` matches only `iw` and `IW_` names, so it gives such a name no alias, and `SymbolTable` and `BytecodeGenerator` already define any system name they
   are given. Points 2 and 5 above stay true of the existing 81 functions and 85 constants; the sentence in point 3 that "a function or constant added later gets its alias" no
   longer applies, because no `iw` name is added (item 3 below).
2. **The guard test is to treat a `hal`-only name as legitimate, and to guard the new rules.** Today `NoHalNameExistsThatTheBranchDidNotHave` derives its names from the `iw`
   functions and `IW_` constants, so a `hal`-only function is outside it and passes unnoticed; point 3 above and the test's name no longer describe the rule. A later brief is to
   change it so that it: (a) keeps the check that the branch's 81 and 85 names are all aliases; (b) fails on any `iw` function or `IW_` constant that is not in a fixed list of
   today's, which makes item 3 a rule the build enforces; (c) accepts a `hal`-only name, and requires it to start `hal` + an upper-case letter or `HAL_`; (d) fails when a
   `hal`-only name equals the alias of an `iw` name (the name would be defined twice). `ALlFunctionIsNotGivenAHalName` (an `ll` function has no `hal` alias) is unchanged. Two other
   checks look only at some prefixes (`ScriptRunHarness` logs calls of `ll*` and `iw*`; `EveryHalcyonOnlyFunctionAndItsHalAliasIsInTheFile` lists `iw*` and `bot*`) and are to take
   the `hal*` names too. This amendment changes none of them.
3. **No `iw` name is added from now on**, function or constant.
4. **The existing `iw*` names and `IW_*` constants keep working, as point 4 above says, with no warning.** Their retirement is a direction, nothing more: this amendment sets no
   schedule, no deprecation warning and no removal version, because the owner has not decided any. Point 4's "no deprecation" stands until the owner decides otherwise.
5. **Whether `llWind` gets a `hal` spelling is open.** The options: (A) none: `llWind` stays the one name, as every `ll` function does (point 5 above); (B) a `halWind` that is a
   second name of the same call, an exception to point 5, so that a script using the new `hal` controls can use `hal` names throughout; (C) a `halWind` that is a new function
   with a meaning of its own, if the owner wants something `llWind` cannot return. Only this: A costs nothing and keeps point 5 whole.

### Owner questions

1. Is there to be a schedule for retiring `iw`: a deprecation warning, a date, a removal version? Not decided. The freeze rule applies: after 10.0 a removal of the `iw` names
   is a breaking change that costs a major version.
2. Does `llWind` get a `hal` spelling, and which of A, B or C in item 5?

### Acceptance

Accepted by the owner: ______ (date) ______ (any change to items 1 to 5)
