# Modernization and migration

This document tracks the transition from the 2018 .NET Framework build to
modern .NET. The target is SDK-style `net11.0`, using the .NET 11 SDK selected
through the repository's `mise.toml`. See the related decisions in
[`docs/adr/`](adr/).

## Historical baseline

The last checked-in legacy project files target .NET Framework 4.7.1. They use
classic MSBuild project files, `packages.config`, manually referenced ANTLR3
assemblies, and x64 configurations. AppVeyor used Visual Studio 2017 on
Windows and Mono on Ubuntu. The test project is NUnit-based and includes
compiler, bytecode, VM, and state serialization fixtures.

These are facts about the legacy baseline, not instructions for a new
development environment. Existing serialized-state fixtures and observable LSL
behavior are compatibility references during migration.

## Migration work

- [ ] Convert library, runner, tooling, and test projects to SDK-style projects
  targeting `net11.0`.
- [ ] Select and pin the .NET SDK and required tools in `mise.toml`; use those
  same versions in local instructions and CI.
- [ ] Replace legacy package references with maintained compatible releases
  and central package version management.
- [ ] Resolve ANTLR3 runtime and generator packaging. Keep grammars and generated
  C# aligned; do not describe the parser as ANTLR4 unless that complete
  migration is done.
- [ ] Replace the legacy AppVeyor build with GitHub Actions build and test
  workflows for supported operating systems.
- [ ] Preserve compiler, bytecode, runtime, and serialized-state behavior with
  regression coverage. Record any intentional compatibility break in an ADR.
- [ ] Add Testcontainers-based integration tests only for real external service
  boundaries; the Phlox runtime's host interfaces are currently exercised
  in-process.
- [ ] Document verified restore, build, test, and tool-install commands after
  the SDK projects and workflows land.

## Compatibility checklist

- Compiler output and diagnostics for existing language constructs.
- Opcode values and bytecode assembler behavior.
- Runtime numeric, string, list, event, and syscall semantics.
- Existing state serialization fixtures, including older fixture versions.
- Host integration interfaces and function names consumed by Halcyon.

The checklist describes areas to validate; it does not claim that the
modernization has already passed those checks. See the repository history for
legacy context and the ADRs for decisions made during the transition.

