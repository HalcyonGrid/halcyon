# Phlox corpus tools

Scripts used to build and measure `tests/Halcyon.Phlox.Tests/Corpus` (see its README).
None of them runs in the build.

- `oracle.cs`: a file-based program that compiles LSL files with the current Phlox and prints
  OK/FAIL and every listener message. `mise exec -- dotnet build tools/phlox-corpus/oracle.cs -o artifacts/phlox-oracle`.
- `matrix.py ORACLE WORKDIR OUTDIR`: writes one script per operator/type combination, compiles
  them all with the oracle, and groups them into the `matrix/` files.
- `extract_inline.py OUTDIR PREFIX FILE...`: pulls LSL scripts out of C# string literals.
- `grammar_coverage.py COV.xml GENERATED.cs... [--uncovered]`: alternative coverage of ANTLR 3
  generated code from a Cobertura report, for example
  `dotnet-coverage collect -f cobertura -o cov.xml "dotnet test tests/Halcyon.Phlox.Tests --filter FullyQualifiedName~Golden"`
  (`dotnet-coverage` is a .NET tool, installed separately). It reads the
  `// Grammar.g:line:col:` comments ANTLR 3 writes, so it stops being useful with ANTLR 4.
