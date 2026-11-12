# Halcyon.Phlox

The LSL (Linden Scripting Language) compiler and the bytecode virtual machine that runs
every script in a Halcyon region. `InWorldz/InWorldz.Phlox.Engine` (project
`Halcyon.Scripting`) hosts it inside the simulator and supplies the LSL API.

It can also be used on its own: to compile and run LSL, or to build tools on the compiler
(code completion, refactoring). It depends on Antlr3.Runtime, StringTemplate3,
LibreMetaverse.Types and protobuf-net, and on nothing in Halcyon (ADR 0024).

## Provenance

Phlox began as `InWorldz.Phlox` inside InWorldz, was published at
<https://github.com/HalcyonGrid/phlox>, and was maintained in the fork
`kf6kjg/phlox-1`. On 2026-11-12 that repository was imported here with its full history,
together with the owner's uncommitted modernization work (SDK-style projects, mise, central
packages, decision records), which is one commit titled "Phlox modernization work in
progress, imported as found". Paths were rewritten, so `git log --follow` works across the
import. ADR 0024 and 0025 are the decisions; the merge commit's message lists the path
mapping. Old branches and stashes of the Phlox repository were reviewed on import; what was
taken and what was left is in the handoff status log.

Licensed under the Apache License 2.0; see [LICENSE](LICENSE) here and
`ThirdPartyLicenses/Phlox.txt`. The rest of Halcyon is BSD 3-Clause.

## Layout

- `Compiler/` ANTLR 3 generated lexer, parser and tree walkers for LSL, with the symbol
  table and code generator. The grammars (`*.g`) are in `grammar/`.
- `ByteCompiler/` assembler from the textual bytecode the compiler emits.
- `VM/` the interpreter and its runtime state.
- `Types/`, `Serialization/` LSL value types and script state serialization (protobuf-net).
- `Glue/` the front end the engine calls (`CompilerFrontend`) and the syscall contracts.
- `grammar/ByteCode.stg` the StringTemplate group the code generator renders through; it is
  embedded in the assembly.

## Build, test, regenerate

```sh
mise run build
mise run test                 # includes tests/Halcyon.Phlox.Tests
mise run test:integration     # includes the container test of the command-line compiler
mise run phlox:grammar        # regenerate the parsers from grammar/ (needs Java, fetched by mise)
mise run phlox:grammar:check  # fail if the generated code is stale
```

Read [AGENTS.md](AGENTS.md) before changing it, and [../../docs/phlox/](../../docs/phlox/)
for the architecture and migration notes.
