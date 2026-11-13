# Architecture

(Imported from the Phlox repository; paths are adapted to this repository. See
`InWorldz/Halcyon.Phlox/README.md`.)

Phlox compiles Linden Scripting Language (LSL) source into its own bytecode and
executes that bytecode in an interpreter. The repository also includes an
assembler front end, host integration interfaces, a command-line runner, and
developer tooling.

## Components

- **Grammar and generated parser code:** `InWorldz/Halcyon.Phlox/grammar/Lsl.g4` is the ANTLR 4
  grammar; its generated lexer and parser are checked into `Compiler/Parsing` (ADR phlox/0007).
- **Compiler:** `InWorldz/Halcyon.Phlox/Compiler`: `Parsing/LslAstBuilder` turns the parse tree
  into the AST (`LSLAst`), the symbol table and scopes record definitions, and `Passes/` holds
  the passes over the AST, in order: `DefinitionPass` (symbols and scopes), `TypePass` (types
  and semantic checks), `ControlPathPass` (do all paths of a function return) and
  `AssemblyEmitter` (the bytecode assembly).
- **Bytecode assembler:** `InWorldz/Halcyon.Phlox/ByteCompiler`: `Assembler` reads the textual
  assembly and `BytecodeGenerator` writes the bytecode, constant pool and event table.
- **Runtime:** `InWorldz/Halcyon.Phlox/VM` interprets compiled scripts, manages
  runtime state, and dispatches events and functions.
- **Types and serialization:** `Types` defines runtime values, listeners,
  syscall contracts, events, and opcodes. `Serialization` represents script,
  stack, and runtime state for persistence.
- **Host integration:** `Glue` connects compiler entry points and host-facing
  system APIs. A host supplies syscall and listener implementations; Phlox
  does not provide a concrete world/server service itself; Halcyon's is
  `InWorldz/InWorldz.Phlox.Engine` (project Halcyon.Scripting).
- **Executables:** `tools/Halcyon.Phlox.CompilerRunner` is the command-line
  compiler. The LSL function tables (`Types/Defaults.cs`, `Glue/SyscallShim.cs`,
  `Glue/ISystemAPI.cs`) are maintained by hand; a test checks they agree.
- **Tests:** `tests/Halcyon.Phlox.Tests` covers compiler and bytecode behavior,
  runtime paths, and state save/load fixtures, and holds the golden corpus
  (`Corpus/`: every script's diagnostics, assembly and bytecode, pinned); the compiler runner is also
  exercised in a container by `tests/Halcyon.IntegrationTests/Phlox`.

## Data flow

```text
LSL source -> LslLexer/LslParser (ANTLR 4) -> LslAstBuilder -> AST
    -> DefinitionPass -> TypePass -> ControlPathPass -> AssemblyEmitter -> assembly text
    -> Assembler -> BytecodeGenerator -> CompiledScript -> VM
                                                           |
                                                    host syscalls/events
```

The compiler, VM, host callbacks, and serialized state form the main behavior
and compatibility boundaries. Public syscall signatures, opcode values,
numeric/string semantics, and persisted state should be changed only with
focused regression coverage and an explicit compatibility decision.

## Current modernization boundary

The projects are SDK-style `net11.0` projects built with the repository's
mise-managed toolchain. The compiler moved from ANTLR 3 (tree grammars and
StringTemplate output) to an ANTLR 4 parser and C# passes in 2026-11 (ADR 0025,
handoff brief 22), with byte-identical bytecode for a corpus of 472 scripts.
Status and remaining work are in [migration.md](migration.md).

