# Architecture

Phlox compiles Linden Scripting Language (LSL) source into its own bytecode and
executes that bytecode in an interpreter. The repository also includes an
assembler front end, host integration interfaces, a command-line runner, and
developer tooling.

## Components

- **Grammar and generated parser code:** `grammar/` contains ANTLR3 grammars
  and templates. Generated lexer/parser classes are checked into
  `Source/Halcyon.Phlox/Compiler` and `Source/Halcyon.Phlox/ByteCompiler`.
- **Compiler:** `Source/Halcyon.Phlox/Compiler` contains the LSL parsing,
  abstract syntax tree, semantic analysis, symbols, and code generation.
- **Bytecode assembler:** `Source/Halcyon.Phlox/ByteCompiler` parses textual
  assembly and generates bytecode.
- **Runtime:** `Source/Halcyon.Phlox/VM` interprets compiled scripts, manages
  runtime state, and dispatches events and functions.
- **Types and serialization:** `Types` defines runtime values, listeners,
  syscall contracts, events, and opcodes. `Serialization` represents script,
  stack, and runtime state for persistence.
- **Host integration:** `Glue` connects compiler entry points and host-facing
  system APIs. A host supplies syscall and listener implementations; Phlox
  does not provide a concrete world/server service in this repository.
- **Executables:** `CompilerRunner` is the interactive runner, and
  `Halcyon.Phlox.Tools` contains function-prototype/shim generation tooling.
- **Tests:** `CompilerTests` covers compiler and bytecode behavior, runtime
  paths, and state save/load fixtures.

## Data flow

```text
LSL source -> lexer/parser -> AST and semantic analysis -> bytecode -> VM
                                                                  |
                                                           host syscalls/events

assembly source -> assembler lexer/parser -> bytecode
```

The compiler, VM, host callbacks, and serialized state form the main behavior
and compatibility boundaries. Public syscall signatures, opcode values,
numeric/string semantics, and persisted state should be changed only with
focused regression coverage and an explicit compatibility decision.

## Current modernization boundary

The historical tree uses .NET Framework 4.7.1, non-SDK project files, and
ANTLR3-generated C# sources. The modernization decision targets SDK-style
`net11.0` projects and a reproducible mise-managed toolchain. Migration status
and the remaining compatibility work are tracked in [migration.md](migration.md).
The architecture remains ANTLR3-based until the grammar sources, generation
process, outputs, and runtime dependencies are actually migrated together.

