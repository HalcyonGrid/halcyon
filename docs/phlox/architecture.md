# Architecture

(Imported from the Phlox repository; paths are adapted to this repository. See
`src/Halcyon.Phlox/README.md`.)

Phlox compiles Linden Scripting Language (LSL) source into its own bytecode and
executes that bytecode in an interpreter. The repository also includes an
assembler front end, host integration interfaces, a command-line runner, and
developer tooling.

## Components

- **Grammar and generated parser code:** `src/Halcyon.Phlox/grammar/Lsl.g4` is the ANTLR 4
  grammar; its generated lexer and parser are checked into `Compiler/Parsing` (ADR phlox/0007).
- **Compiler:** `src/Halcyon.Phlox/Compiler`: `Parsing/LslAstBuilder` turns the parse tree
  into the AST (`LSLAst`), the symbol table and scopes record definitions, and `Passes/` holds
  the passes over the AST, in order: `DefinitionPass` (symbols and scopes), `TypePass` (types
  and semantic checks), `ControlPathPass` (do all paths of a function return) and
  `AssemblyEmitter` (the bytecode assembly).
- **Bytecode assembler:** `src/Halcyon.Phlox/ByteCompiler`: `Assembler` reads the textual
  assembly and `BytecodeGenerator` writes the bytecode, constant pool and event table.
- **Runtime:** `src/Halcyon.Phlox/VM` interprets compiled scripts, manages
  runtime state, and dispatches events and functions.
- **Types and serialization:** `Types` defines runtime values, listeners,
  syscall contracts, events, and opcodes. `Serialization` represents script,
  stack, and runtime state for persistence.
- **Host integration:** `Glue` connects compiler entry points and host-facing
  system APIs. A host supplies syscall and listener implementations; Phlox
  does not provide a concrete world/server service itself; Halcyon's is
  `src/Halcyon.Scripting` (project Halcyon.Scripting).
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

## The compiler-output version

A script's saved state is a position in the code the compiler emitted (an instruction pointer, call frames, a constant pool index). `PhloxConstants.CompilerOutputVersion`
(`src/Halcyon.Scripting`, ADR 0047 point 3) names that code's generation, and a change to what the compiler emits for the same source bumps it by one.

- **The compile cache** (`ScriptEngines/Phlox/cache/v<N>/`, one file per script asset) is keyed by the version: a script compiled by another compiler is not found, and is compiled again from its asset on first use.
  Directories of earlier versions (and the unversioned entries of builds before the stamp, directly under `cache/`) are never read again and can be deleted.
- **A saved script state** (`SerializedRuntimeState`, protobuf field 22, an additive optional field) carries the version of the compiler it was captured under. A state of another version, older or newer,
  is not used: the loader (`ScriptLoader.AcceptState`) drops it, writes one Debug line for the script, and the script **starts as a new one**: its globals take their initial values and `state_entry` runs, exactly as
  for a state that cannot be read or that fails the bounds check (`RuntimeStateValidator`). A state with no version (field absent, read as 0) was saved by a build before the stamp, by the compiler that is
  version 1, and is used as long as the version is 1; once the version is bumped, it is dropped like any other earlier one.
- **The test that keeps the number honest** is `PhloxCompilerOutputGoldenTests` (`tests/Halcyon.Scripting.Tests`): it compiles every `*.lsl` of the golden corpus below with the real compiler, hashes the protobuf form
  of each result and compares one hash over all of them with the committed one for the current version. A compiler change that alters any output fails it ("the compiler's output changed: bump
  `PhloxConstants.CompilerOutputVersion` and update the golden hash"); the commit that bumps the version adds the new hash beside the old ones.

## Current modernization boundary

The projects are SDK-style `net11.0` projects built with the repository's
mise-managed toolchain. The compiler moved from ANTLR 3 (tree grammars and
StringTemplate output) to an ANTLR 4 parser and C# passes in 2026-11 (ADR 0025,
handoff brief 22), with byte-identical bytecode for a corpus of 472 scripts.
Status and remaining work are in [migration.md](migration.md).

