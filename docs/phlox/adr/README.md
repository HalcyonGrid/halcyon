# Phlox: architecture decision records

The LSL compiler and virtual machine (`InWorldz/Halcyon.Phlox`), imported with its own records. Decisions that bind Halcyon as a whole are in the root series, [docs/adr](../../adr/README.md); the rules for writing a record are in [ADR 0000](../../adr/0000-record-architecture-decisions.md).

Numbers are local to this series, which has no gaps. Cite a record from anywhere else as `ADR phlox/NNNN`.

| # | Decision | Status | Decided |
| --- | --- | --- | --- |
| 0000 | [Record architecture decisions](0000-record-architecture-decisions.md) | Accepted | 2026-11-12 |
| 0001 | [Retrospective: target .NET Framework 4.7.1](0001-retrospective-net-framework-target.md) | Superseded by ADR phlox/0004 | 2018 |
| 0002 | [Retrospective: use ANTLR3 grammar sources and generated parsers](0002-retrospective-antlr3-grammar.md) | Superseded by ADR 0025 and ADR phlox/0007 | at least 2018 |
| 0003 | [Retrospective: build x64 configuration](0003-retrospective-x64-build.md) | Superseded as a platform constraint by modernization | 2018 |
| 0004 | [Target modern .NET](0004-target-modern-dotnet.md) | Accepted | 2026-11-12 |
| 0005 | [Pin the developer toolchain with mise](0005-pin-developer-toolchain-with-mise.md) | Accepted | 2026-11-12 |
| 0006 | [Use maintained packages and layered tests](0006-modern-dependencies-and-test-strategy.md) | Accepted | 2026-11-12 |
| 0007 | [Generate the ANTLR 4 parser with a pinned tool and commit the output](0007-generate-antlr4-parser-with-pinned-tool.md) | Accepted | 2026-11-12 |
| 0008 | [Retrospective: evaluate operands left to right, not in LSL's order](0008-retrospective-left-to-right-evaluation.md) | Accepted | 2018-12-09 |
| 0009 | [String escapes follow LSL; `\r` is a carriage return](0009-string-escapes-follow-lsl.md) | Accepted | 2026-11-12 |
| 0010 | [`hal*` and `HAL_*` are compiler aliases of the `iw*` functions and `IW_*` constants](0010-hal-names-as-compiler-aliases.md) | Accepted. Amended 2026-11-24 (accepted by the owner 2026-11-24) | 2026-11-16 |
