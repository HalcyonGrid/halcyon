# Halcyon.Phlox

The LSL (Linden Scripting Language) compiler and the bytecode virtual machine that runs
every script in a Halcyon region. `InWorldz/InWorldz.Phlox.Engine` (project
`Halcyon.Scripting`) hosts it inside the simulator and supplies the LSL API.

It can also be used on its own: to compile and run LSL, or to build tools on the compiler
(code completion, refactoring). It depends on Antlr4.Runtime.Standard, LibreMetaverse.Types
and protobuf-net, and on nothing in Halcyon (ADR 0024).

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

- `Compiler/` the LSL compiler: `Parsing/` (the ANTLR 4 lexer and parser generated from
  `grammar/Lsl.g4`, and `LslAstBuilder`, which turns the parse tree into the AST), the AST
  (`LSLAst`), the symbol table, and `Passes/` (definitions, types and checks, control paths,
  and `AssemblyEmitter`, which writes the bytecode assembly).
- `ByteCompiler/` the assembler (`Assembler`, hand-written) and the bytecode generator.
- `VM/` the interpreter and its runtime state.
- `Types/`, `Serialization/` LSL value types and script state serialization (protobuf-net).
- `Glue/` the front end the engine calls (`CompilerFrontend`) and the syscall contracts.
- `grammar/Lsl.g4` the grammar, and the script that regenerates its C#.

## Build, test, regenerate

```sh
mise run build
mise run test                 # includes tests/Halcyon.Phlox.Tests
mise run test:integration     # includes the container test of the command-line compiler
mise run phlox:grammar        # regenerate the parser from grammar/Lsl.g4 (needs Java, fetched by mise)
mise run phlox:grammar:check  # fail if the generated code is stale
```

Read [AGENTS.md](AGENTS.md) before changing it, and [../../docs/phlox/](../../docs/phlox/)
for the architecture and migration notes.
