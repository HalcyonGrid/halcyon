# Architecture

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

- **The compile cache** (`ScriptEngines/Phlox/cache/v<N>/`, one file per script asset) is keyed by the version: a script is compiled, and cached, only by the current compiler, in its own `v<N>`. The directories of earlier
  versions stay where they are, and **so does the flat cache of a build before the stamp** (`cache/<prefix>/<asset>.plx` directly under `cache/`, a version-1 program in the same file format): they hold the programs that
  saved states run on, and are not to be cleared (below).
  An entry is written to a `.tmp` file beside its place, flushed to disk and renamed over its name, so what stands under a program's name is whole. One in `v<N>` of the current compiler that cannot be read
  (damaged, or held by another process), or that does not name its asset (the last thing written, so a file cut short does not have it), is logged and the script is compiled again from its source, which replaces it;
  if that fails, only that script fails. A `.tmp` file left by a killed process is never read.
- **A saved script state** (`SerializedRuntimeState`, protobuf field 22, an additive optional field) carries the version of the compiled program the script was running (not of the compiler that is current at the time of the
  save). A state with no version (field absent, read as 0) was saved by a build before the stamp, by the compiler that is version 1. **A state keeps running on the program it was saved on** (ADR 0047):
  for a state of an older version the loader (`ScriptLoader.TryStartOnProgramOfSavedState`) looks for the program of that version, loaded, recently unloaded, in `cache/v<N>/`, and for version 1 in the flat directory too, checks the
  state against it (`RuntimeStateValidator`) and restores it onto it. Loaded programs, their reference counts and the cache of unloaded ones are keyed by (asset, version), so an old and a current instance of one asset run together.
  When there is no such program, or it does not read or fit, or the state is newer than this build, or older than `PhloxConstants.OldestSupportedCompilerOutputVersion`, the state is dropped, one Info line names the item and the
  reason, and the script **starts as a new one on the current compiler's program**: its globals take their initial values and `state_entry` runs. The loader never compiles to fit a state.
- **The rule that makes this safe: the VM runs every version from `OldestSupportedCompilerOutputVersion` to the current, and the instruction set only grows.** A new instruction goes at the end of `OpCode` and only newly
  compiled programs contain it; one that is removed, renumbered or changed in meaning for programs that exist is a major-version event that raises `OldestSupportedCompilerOutputVersion`. The guard is `tests/Halcyon.Phlox.Tests/CompiledV1`
  (programs of the version-1 compiler, the record of their runs on the version-1 VM, saved version-1 states and the version-1 instruction table, README there) and the tests that run it (`CompiledV1Programs`,
  `ScriptLoaderOlderProgramTests`).
- **The test that keeps the number honest** is `PhloxCompilerOutputGoldenTests` (`tests/Halcyon.Scripting.Tests`): it compiles every `*.lsl` of the golden corpus below with the real compiler, hashes the protobuf form
  of each result and compares one hash over all of them with the committed one for the current version. A compiler change that alters any output fails it ("the compiler's output changed: bump
  `PhloxConstants.CompilerOutputVersion` and update the golden hash"); the commit that bumps the version adds the new hash beside the old ones. **A version is raised only for a release**: while a version is unreleased, a change to what the compiler emits updates the golden hash of the current version in place and does not bump it (a developer's local state is reset), so a release holds one step from the last release, not one per change made on the way. The bump is also the commit that adds fixtures of the version it left (the
  programs, runs and states of `CompiledV1`'s kind) if that version is to stay supported: the guard above only covers the versions that have fixtures.

## Which entries of a list are keys

A `key` and a `string` are both a .NET `string` at run time (`VarType.Key` exists in the compiler, not in the VM), so an entry of a list is a key only because the list says so: `LSLList` keeps, beside its entries, a mark for each one
that is a key (`IsKey`, null when none is: almost every list). `llGetListEntryType` answers `TYPE_KEY` for a marked entry and `TYPE_STRING` for every other string, **whatever its text looks like**. Where the marks come from:

- **The compiler** emits `list.key n` (an opcode added at the end of the table, one int operand, a negative `n` counting from the end) after it builds a list literal (`buildlist`), appends or prepends to a list (`list.append`, `list.prepend`, `+=`) or casts to a
  list (`lcast`), for each entry whose type in the script is `key`: a key variable or parameter, a `(key)` cast, a key constant (`NULL_KEY`, `TEXTURE_BLANK`), a function that returns a key. An entry of any other type is never marked. A script with no key in a list compiles to the same code as under version 1.
- **A host function** that builds a list puts an `LSLKeyValue` where it means a key (`llGetObjectDetails`' owner, group, creator, root and last owner, `llGetAgentList`, `llGetParcelDetails`' owner, group and id, `llGetParcelPrimOwners`, `llGetAnimationList`, `llGetAttachedList`, `llCastRay`'s hit, the bot lists,
  a PBR override's texture, `iwParseString2List`'s auto-cast); the `LSLList` constructors turn it into its text with the mark. Everything else a function puts in a list is a string.
- **Every operation that moves entries** carries the marks (`Append`, `Prepend`, `+`, `GetSublist`, `DeleteSublist`, `Sort`, `Select`, and so the list functions built on them).
- **A saved list** keeps them: `SerializedLSLList` has an optional field 2, the positions of the key entries; a list with none writes nothing new and a list saved without it has none.
- **A program of the earlier compiler** (version 1) has no `list.key` instruction and the VM runs it unchanged, so a key literal or a `(key)` value that it puts in a list carries no mark: `llGetListEntryType` answers
  `TYPE_STRING` for it, and for the keys already in the lists of a restored state, until the script is recompiled (its asset changes, or a new copy is rezzed). This is the no-heuristics rule applied to old code.

The `list.key` instruction is part of what the compiler emits at `CompilerOutputVersion` 2.

## Toolchain and compatibility

The projects are SDK-style `net11.0` projects built with the repository's
mise-managed toolchain. The compiler is an ANTLR 4 parser and C# passes (ADR 0025);
its bytecode is byte-identical to the legacy ANTLR 3 compiler's for a corpus of 472 scripts.
The state of the import and the open items are in [migration.md](migration.md).

