# Modernization and migration status

Phlox was moved from the 2018 .NET Framework build to SDK-style `net11.0` by its owner,
and then imported into this repository (ADR 0024, 0025). This file records where that
stands. Its decisions are ADR phlox/0001 to phlox/0003 (the history), 0008 to 0010 and 0015 (what was
decided for the whole repository, Phlox included) and 0025 (the import and the ANTLR 4 plan).

## Done

- SDK-style projects on `net11.0` for the library, the command-line runner, the tools and
  the tests; the old `packages.config`, `app.config` and `AssemblyInfo.cs` are gone.
- The .NET SDK and tools are pinned by this repository's `mise.toml`; versions of packages
  are in `Directory.Packages.props`.
- The generated parsers are reproducible on Linux: `mise run phlox:grammar` runs the ANTLR
  3.5.3 Java tool and `mise run phlox:grammar:check` confirms nothing is stale. The 2018
  .NET Framework generator (`antlr-dotnet-tool-3.3.1.7705`) and its `.bat` files were
  removed; they remain in the history.
- Phlox's own CI workflows, Dockerfile and AppVeyor file were retired; Halcyon's CI runs the
  tests. They are kept in the history (`docs/phlox/retired/` in the import's merge commit).
- 89 tests in `tests/Halcyon.Phlox.Tests` pass, including the serialized-state fixtures
  (`StateTests/v1script.plx`, `phloxstate.plxs`). One container test of the command-line
  compiler is in `tests/Halcyon.IntegrationTests/Phlox`.
- C5 was removed from the library (`RuntimeState.EventQueue` is a `LinkedList`).
- Two defects found by the new tests were fixed on import: culture-dependent number
  parsing in the bytecode assembler, and unrecognised characters not rejecting a script.

## Open

- **ANTLR 4.** Antlr3.Runtime and StringTemplate3 last released in 2018. The port is handoff
  brief 22, protected by golden bytecode output and a byte-identical rule. Do not call the
  parser ANTLR 4 before the grammars, the generation and the runtime have all moved.
- **`funcs.txt` has drifted.** `tools/Halcyon.Phlox.Tools` generates `Types/Defaults.cs`,
  `Glue/SyscallShim.cs` and `Glue/ISystemAPI.cs` from `grammar/funcs.txt`, but on the current
  files it stops with a parse error at line 450 and its output differs from the checked-in
  tables, which are the truth. Until that is repaired, new LSL functions are added to those
  three files and to `funcs.txt` by hand, in step, and `TableIndex` values never change.
- **Unmerged Phlox branches.** `phlox/hal_prefixes` (HAL* names for the `IW*` constants and
  `iw*` functions, aliased) and `phlox/euler-rotation-functions` (the Phlox half of an Euler
  rotation feature whose engine half is Halcyon's `EulerRotationFunctions` branch) were
  kept as local branches, not merged. See the handoff status log for why.

## Compatibility checklist

- Compiler output and diagnostics for existing language constructs.
- Opcode values and bytecode assembler behavior.
- Runtime numeric, string, list, event, and syscall semantics.
- Existing state serialization fixtures, including older fixture versions.
- Host integration interfaces and function names consumed by Halcyon (`InWorldz/InWorldz.Phlox.Engine`).
