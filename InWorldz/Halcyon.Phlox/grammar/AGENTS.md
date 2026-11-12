# Grammar guidance

- The `.g` files in this directory are the authoritative ANTLR3 grammar and
  template sources. Generated C# lexer/parser code currently lives under
  `Source/Halcyon.Phlox/Compiler` and `Source/Halcyon.Phlox/ByteCompiler`.
- Make grammar and template edits at the source, then regenerate the matching
  artifacts with the repository's configured generator before considering
  the change complete. Keep generated outputs in sync with their inputs.
- Preserve token, AST, bytecode, and error-reporting contracts unless the
  change deliberately updates their consumers and has regression coverage.
- Do not claim an ANTLR4 migration unless the grammar, generation pipeline,
  and generated/runtime dependencies have all been migrated and verified.
- Keep generator setup reproducible through the pinned toolchain; avoid local
  executable paths or generated artifacts from a different generator version.

