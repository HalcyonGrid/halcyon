# Grammar guidance

- `Lsl.g4` is the LSL grammar (ANTLR 4). Its generated C# is checked in under
  `InWorldz/Halcyon.Phlox/Compiler/Parsing/` (`LslLexer`, `LslParser`, `LslVisitor`,
  `LslBaseVisitor`) and must match it: after editing the grammar run `mise run phlox:grammar`
  (the pinned ANTLR 4.13.1 tool, checksum-verified; ADR phlox/0007), and
  `mise run phlox:grammar:check` before committing.
- The grammar mirrors the former ANTLR 3 `LSL.g` rule for rule, and `LslAstBuilder` builds the
  AST that grammar's rewrite rules built. Rule names, alternative order and the expression
  chain are what make the parse, the AST and the token spans (quoted in error messages) come
  out the same; read the grammar's header before changing any of them.
- Lexer rules named `ERR_` and the error strategy in `SyntaxErrorReporter.cs` reproduce ANTLR 3's
  syntax-error messages, which the golden corpus pins.
- The tool version follows the `Antlr4.Runtime.Standard` package in `Directory.Packages.props`;
  move both together, in `generate-grammar.py` (URL and SHA-256).
