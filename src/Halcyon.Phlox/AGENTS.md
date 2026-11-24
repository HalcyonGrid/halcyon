# Working on Halcyon.Phlox

Phlox is the LSL compiler and bytecode virtual machine (ADR 0002, 0024, 0025). This
file adds to the root [AGENTS.md](../../AGENTS.md); it came with Phlox from its own
repository and was adapted to this layout.

## Layout

- `src/Halcyon.Phlox/` (here): compiler (`Compiler/`), bytecode assembler
  (`ByteCompiler/`), runtime (`VM/`), values, listeners, syscall contracts and opcodes
  (`Types/`), script and state serialization (`Serialization/`), and the host-facing
  glue (`Glue/`).
- `grammar/`: the ANTLR 4 grammar `Lsl.g4`; see [grammar/AGENTS.md](grammar/AGENTS.md).
- `tests/Halcyon.Phlox.Tests/`: compiler, bytecode, VM and serialized-state tests, with
  the state fixtures. `tests/Halcyon.IntegrationTests/Phlox/`: the container test.
- `tools/Halcyon.Phlox.CompilerRunner/`: command-line compiler. `tools/phlox-corpus/`: the
  scripts that built and measure the golden corpus.
- `tests/Halcyon.Phlox.Tests/Corpus/`: the golden corpus (see its README).
- `docs/phlox/`: architecture, migration status and bytecode notes. Phlox's own decisions are in `docs/phlox/adr/`; decisions that bind all of Halcyon are in `docs/adr/`.

## Working agreements

- Keep user-visible behaviour, LSL semantics, bytecode interpretation and serialized
  runtime-state compatibility stable unless a change explicitly addresses them and
  records the compatibility impact. Scripts and saved script state in existing grids
  depend on them.
- Prefer small, reviewable changes. When changing architecture or a lasting technical
  direction, add or update a record in `docs/phlox/adr/` (or in `docs/adr/` if it binds more than Phlox).
- Keep documentation factual. Mark future work as planned and historical decisions as
  retrospective when the original rationale is not in the record.
- Use `mise` for the SDK and tools; no machine-specific tool paths. Keep dependencies on
  maintained compatible releases, versions in `Directory.Packages.props`.
- Run the build and the relevant tests, and report the exact commands and any
  environmental limits. `mise run test` runs the Phlox tests; they must stay
  deterministic and isolated. Use Testcontainers only for tests that need a real
  external service (`mise run test:integration`).

## Source guidance

- Public interfaces, syscall names, bytecode values and serialization contracts are
  compatibility-sensitive. Check callers (`src/Halcyon.Scripting`) and the
  fixtures in `tests/Halcyon.Phlox.Tests/StateTests` before changing them, and document an
  intentional break in an ADR and `docs/phlox/migration.md`.
- Keep the compiler front ends, bytecode generation, the interpreter and the host's
  syscall and listener implementations distinct.
- Phlox depends on nothing in Halcyon, and keeps it that way (ADR 0024). If it ever needs
  a Halcyon type, merge the assemblies instead of adding an abstraction.
- Avoid new runtime dependencies unless required.
- Do not hand-edit generated lexer or parser code (`Compiler/Parsing/Lsl*.cs` except
  `LslAstBuilder.cs`): change `grammar/Lsl.g4`, run `mise run phlox:grammar`, and check with
  `mise run phlox:grammar:check`.
- The golden corpus is the compatibility net: every compiling script must keep byte-identical
  bytecode, and every diagnostic its text. A change that moves a golden is either a bug or a
  deliberate decision, made in its own commit with the goldens re-recorded
  (`PHLOX_GOLDEN_UPDATE=1`) and the reason in the message. Add a corpus script, recorded
  before the change, for any behaviour you are about to touch that the corpus does not cover.
- **A change to what the compiler emits bumps `PhloxConstants.CompilerOutputVersion`** (`src/Halcyon.Scripting`, ADR 0047
  point 3, [architecture.md](../../docs/phlox/architecture.md#the-compiler-output-version)). The version is in the compile
  cache's key and in every saved script state (the version of the program the script runs). **A bump does not drop saved
  states: a state goes on running on the compiled program of the version it was saved on** (ADR 0047, amendment
  2026-11-24), while that program is in the cache.
  `PhloxCompilerOutputGoldenTests` (in `tests/Halcyon.Scripting.Tests`) compiles this corpus with the real compiler and fails,
  saying so, when the output differs from its committed hash: bump the version and add the hash for it in the same commit as
  the goldens.
- **The VM runs every compiler-output version from `PhloxConstants.OldestSupportedCompilerOutputVersion` to the current
  within a major, and the instruction set only grows.** A new opcode goes at the end of `OpCode`; an existing one is never
  removed, renumbered, or given another meaning, nor is the way the VM reads a constant pool, an event table or a
  stack frame changed for programs that exist. A compiler change that the VM cannot run for old programs is a
  **major-version event** that raises `OldestSupportedCompilerOutputVersion`, and until then the fixtures of
  `tests/Halcyon.Phlox.Tests/CompiledV1` (programs of the version-1 compiler with the record of their runs on the
  version-1 VM, saved states, the instruction table) must stay green: `CompiledV1Programs` fails when the current VM does
  something else with a version-1 program, or an instruction of the table moves. Do not regenerate them to make a test
  pass: a moved result is a broken saved script. When you bump the version, add the fixtures of the version you leave,
  made by that compiler and VM (its README says how), if it is to stay supported.
- The LSL function tables (`Types/Defaults.cs`, `Glue/SyscallShim.cs`, `Glue/ISystemAPI.cs`)
  are maintained by hand, in step; `FullTests/FunctionTables.cs` checks they agree. A new
  function takes the next `TableIndex`; existing ones never change, compiled scripts store them.
  The script editor's syntax file (`LSLSyntax`, `ScriptDefinitions`) is generated from these tables and the constants and events
  (`Halcyon.Scripting/LslSyntax`, [docs/script-editor-syntax.md](../../docs/script-editor-syntax.md)): a new function or constant
  needs no edit there, a **new event** needs its argument names in `LslSyntaxDocument.EventArgumentNames` and a new god
  function an entry in `GodModeFunctions`; `LslSyntaxDocumentTests` fails until they are there.
- Keep tests on observable language semantics, bytecode behaviour, runtime state and
  compatibility.
