# Working on Halcyon.Phlox

Phlox is the LSL compiler and bytecode virtual machine (ADR 0002, 0024, 0025). This
file adds to the root [AGENTS.md](../../AGENTS.md); it came with Phlox from its own
repository and was adapted to this layout.

## Layout

- `InWorldz/Halcyon.Phlox/` (here): compiler (`Compiler/`), bytecode assembler
  (`ByteCompiler/`), runtime (`VM/`), values, listeners, syscall contracts and opcodes
  (`Types/`), script and state serialization (`Serialization/`), and the host-facing
  glue (`Glue/`).
- `grammar/`: the ANTLR 3 grammar and template sources; see [grammar/AGENTS.md](grammar/AGENTS.md).
- `tests/Halcyon.Phlox.Tests/`: compiler, bytecode, VM and serialized-state tests, with
  the state fixtures. `tests/Halcyon.IntegrationTests/Phlox/`: the container test.
- `tools/Halcyon.Phlox.CompilerRunner/`: command-line compiler. `tools/Halcyon.Phlox.Tools/`:
  function-prototype and shim generation tooling (its inputs have drifted from the
  checked-in tables; see `docs/phlox/migration.md`).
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
  compatibility-sensitive. Check callers (`InWorldz/InWorldz.Phlox.Engine`) and the
  fixtures in `tests/Halcyon.Phlox.Tests/StateTests` before changing them, and document an
  intentional break in an ADR and `docs/phlox/migration.md`.
- Keep the compiler front ends, bytecode generation, the interpreter and the host's
  syscall and listener implementations distinct.
- Phlox depends on nothing in Halcyon, and keeps it that way (ADR 0024). If it ever needs
  a Halcyon type, merge the assemblies instead of adding an abstraction.
- Avoid new runtime dependencies unless required.
- Do not hand-edit generated lexer or parser code: change the grammar, run
  `mise run phlox:grammar`, and check with `mise run phlox:grammar:check`.
- Keep tests on observable language semantics, bytecode behaviour, runtime state and
  compatibility.
