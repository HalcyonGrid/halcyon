# 0002. Retrospective: use ANTLR3 grammar sources and generated parsers

- Status: Superseded by ADR 0025 and ADR phlox/0007 (the compiler moved to ANTLR 4,
  handoff brief 22, 2026-11-12)
- Decision period: at least 2018
- Record type: Retrospective; original rationale was not recorded

## Context

The repository contains ANTLR3 `.g` grammar and template inputs in `grammar/`,
ANTLR 3.3.1.7705 tooling/runtime artifacts, and generated C# lexer/parser
classes under `Source/Halcyon.Phlox/Compiler` and
`Source/Halcyon.Phlox/ByteCompiler`. The grammar directory also contains the
function-prototype-to-shim generator inputs.

## Decision observed

The compiler and bytecode assembler have been maintained from ANTLR3 grammar
sources with generated C# parser/lexer outputs checked into the source tree.
The Git history records dependency packaging changes, including `c4a7aa3`
(`Converted to NuGet for deps`) and `f67ff43` (restoring ANTLR3 DLLs from the
top-level tool folder); it does not record why ANTLR3 was chosen.

## Consequences observed

Grammar source and generated parser code must be kept in sync. Replacing the
generator or grammar is a separate compatibility-sensitive effort. This ADR
does not claim an ANTLR4 migration.

