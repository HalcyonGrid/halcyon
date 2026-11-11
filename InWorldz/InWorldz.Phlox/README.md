# Phlox

The LSL compiler and virtual machine that runs every script in a Halcyon region.
`InWorldz.Phlox.Engine` hosts it inside the simulator and supplies the LSL API.

## Provenance

This directory is a vendored copy of the `InWorldz.Phlox` project from
<https://github.com/HalcyonGrid/phlox> (taken from the `kf6kjg/phlox-1` fork at
commit `960b40d`), licensed under the Apache License 2.0; see `LICENSE` here.

It is vendored because no NuGet package of Phlox exists, and the prebuilt
`InWorldz.Phlox.dll` that Halcyon used to reference was compiled against
LibreMetaverse 1.x, whose `OpenMetaverse.*` types no longer exist in
LibreMetaverse 3. The only source changes made on import are the
`OpenMetaverse` to `LibreMetaverse` namespace rename and whatever the newer
ANTLR and protobuf-net packages required; see the git history of this directory.

If Phlox is published as a package built against current LibreMetaverse, this
copy should be replaced by a `PackageReference`.

## Layout

- `Compiler/` ANTLR 3 generated lexer, parser and tree walkers for LSL. The
  grammars (`*.g`) live in the Phlox repository, not here; regenerate there.
- `ByteCompiler/` assembler from the textual bytecode the compiler emits.
- `VM/` the interpreter and its runtime state.
- `Types/`, `Serialization/` LSL value types and script state serialization.
- `Glue/` the front end the engine calls.
- `ByteCode.stg` the StringTemplate group the code generator renders through.
  It is read from the simulator's working directory at run time, so the project
  copies it to the output directory.
