# Architecture

(Imported from the Phlox repository; paths are adapted to this repository. See
`InWorldz/Halcyon.Phlox/README.md`.)

Phlox compiles Linden Scripting Language (LSL) source into its own bytecode and
executes that bytecode in an interpreter. The repository also includes an
assembler front end, host integration interfaces, a command-line runner, and
developer tooling.

## Components

- **Grammar and generated parser code:** `InWorldz/Halcyon.Phlox/grammar/` contains ANTLR3
  grammars and templates. Generated lexer/parser classes are checked into
  `InWorldz/Halcyon.Phlox/Compiler` and `InWorldz/Halcyon.Phlox/ByteCompiler`.
- **Compiler:** `InWorldz/Halcyon.Phlox/Compiler` contains the LSL parsing,
  abstract syntax tree, semantic analysis, symbols, and code generation.
- **Bytecode assembler:** `InWorldz/Halcyon.Phlox/ByteCompiler` parses textual
  assembly and generates bytecode.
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
  compiler, and `tools/Halcyon.Phlox.Tools` contains function-prototype/shim
  generation tooling.
- **Tests:** `tests/Halcyon.Phlox.Tests` covers compiler and bytecode behavior,
  runtime paths, and state save/load fixtures; the compiler runner is also
  exercised in a container by `tests/Halcyon.IntegrationTests/Phlox`.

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

The projects are SDK-style `net11.0` projects built with the repository's
mise-managed toolchain. The architecture remains ANTLR3-based until the grammar
sources, generation process, outputs, and runtime dependencies are actually
migrated together (ADR 0025, handoff brief 22). Status and remaining work are in
[migration.md](migration.md).

