# Repository guidance

## Project overview

Phlox is an LSL compiler and bytecode virtual machine. The main library is under
`Source/Halcyon.Phlox`; `CompilerRunner` is a command-line host,
`Halcyon.Phlox.Tools` contains grammar/function tooling, and `CompilerTests`
contains compiler, VM, and state serialization tests. The canonical ANTLR3
grammar sources live in `grammar/`.

## Working agreements

- Keep user-visible behavior, LSL semantics, bytecode interpretation, and
  serialized runtime-state compatibility stable unless a change explicitly
  addresses them and records any compatibility impact.
- Prefer small, reviewable changes. When changing architecture or a lasting
  technical direction, add or update an ADR in `docs/adr/`.
- Keep documentation factual. Mark future work as planned and historical
  decisions as retrospective when the original rationale is not in the record.
- Use the repository's `mise` configuration for the .NET SDK and other pinned
  developer tools. Do not add machine-specific tool paths.
- Keep dependencies on maintained compatible package releases and use central
  package management where the project setup supports it.
- Run the build and relevant tests for code changes when practical, and report
  the exact commands and any environmental limits. Test suites should remain
  deterministic and isolated; use Testcontainers only for integration tests
  that need a real external service.

## Repository layout

- `Source/Halcyon.Phlox/`: compiler, bytecode compiler, runtime, serialization,
  and host-facing glue.
- `Source/CompilerRunner/`: executable runner.
- `Source/Halcyon.Phlox.Tools/`: developer tooling.
- `Source/CompilerTests/`: automated tests and serialized-state fixtures.
- `grammar/`: grammar and generator inputs; see `grammar/AGENTS.md`.
- `docs/adr/`: architecture decision records; see `docs/architecture.md` and
  `docs/migration.md` for the current architectural map and modernization
  status.

