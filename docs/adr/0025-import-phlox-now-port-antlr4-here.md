# 0025. Import Phlox now, unfinished modernization included; port it to ANTLR 4 here

- Status: Implemented: the import and the two defect fixes (merge commit ea950531; handoff brief 21), and the ANTLR 4 port (handoff brief 22, 2026-11-12, ending at the commit that removed ANTLR 3; ADR phlox/0007 records how the parser is generated).
- Date: 2026-11-12
- Supersedes: 0024 point 2 (the timing). 0024's other points stand: Phlox moves into this repository with its history, and stays its own assembly.

## Context

ADR 0024 planned to import Phlox after the owner finished its modernization and ANTLR 4 upgrade in the Phlox repository. The owner has since said that work will not be committed or pushed there: it was started before the decision to bring Phlox in, and should simply come in.

The state of that work, checked on 2026-11-12 in `/home/kf6kjg/develop/dev_halcyon/phlox` (branch `modernization/dotnet-mise-ci`, no commits beyond `master`): 47 modified, 15 deleted and 21 untracked paths. They include SDK-style projects for .NET 11, mise, central packages, `AGENTS.md` files, seven decision records, architecture and migration notes, a container-based integration test, GitHub workflows and a Dockerfile. It **builds** (no errors) and **87 of its 89 tests pass**. The two failures are new tests in the untracked `Source/CompilerTests/FullTests/ModernCompiler.cs`, and both expose real defects:

- `FloatLiteralUsesDotDecimalUnderFrenchCulture`: a float literal such as `1.25` fails to compile when the thread's culture uses a decimal comma, because the code generator calls `float.Parse(floatLiteral)` without a culture (`Compiler/Gen.cs` line 172, the same in Halcyon's vendored copy). Halcyon is exposed: `Culture.SetCurrentCulture()` sets only the calling thread's culture (`OpenSim/Framework/Culture.cs`), not the default for new threads, so scripts compiled on worker threads of a server with, for example, a French or German locale can fail.
- `InvalidLexicalCharacterRejectsTheScript`: a script containing a character the lexer does not recognise still compiles, instead of being rejected.

ANTLR 3 and StringTemplate are dormant: Antlr3.Runtime, StringTemplate3 and StringTemplate4 last released in 2018, and StringTemplate3 restores only as a .NET Framework package under the compatibility shim (warning NU1701 in the Phlox build). ANTLR 4 is active (antlr/antlr4 pushed 2026-10-30; the C# runtime package `Antlr4.Runtime.Standard` 4.13.1 dates from 2023-09; `Antlr4BuildTasks` 12.14.0 from 2026-01). Phlox's grammars are ANTLR 3: a parser grammar, several tree grammars (definition, types, analysis, generation), an assembler grammar, tooling grammars, and StringTemplate output templates for bytecode. ANTLR 4 has no tree grammars, so the port rewrites those passes as visitors and replaces the templates with a C# emitter.

## Decision

1. **Import now.** The source is the Phlox repository **including its uncommitted working tree**, captured in a scratch clone as one commit on top of its history (the real clone is not touched), then brought in with history as ADR 0024 describes. Its stashes and old branches are reviewed during the import; anything worth keeping is ported as its own commit, crediting where it came from.
2. **The two defects are fixed during the import**, each with its test: literal parsing and formatting in the compiler use the invariant culture; the lexer reports unrecognised characters as errors so the script is rejected. Halcyon also sets the default culture for all threads (`CultureInfo.DefaultThreadCurrentCulture` and the UI culture) at start-up, so no worker thread inherits the operating system's culture.
3. **Then port Phlox to ANTLR 4 in this repository** (brief 22), with a safety net built first: golden outputs of the current compiler for a corpus of scripts, and the requirement that the port produces **byte-identical bytecode** for all of them, so that saved script state and running scripts are unaffected. StringTemplate goes with it. The Phlox briefs' rule of carrying changes over to another repository ends with the import.

## Consequences

- The owner's unfinished work is kept, verified and finished here instead of being lost or redone.
- A latent bug that breaks scripts on servers with non-English locales is fixed before the release.
- The ANTLR 4 port is a large piece of work (the tree grammars are a rewrite) but is protected by the existing tests, the new golden corpus and the byte-identical rule. Until it lands, Phlox still depends on the dormant ANTLR 3 packages.

## Evidence

- `git status` and `git log master..HEAD` in the Phlox clone, 2026-11-12; `mise exec -- dotnet build Phlox.sln` (0 errors) and `dotnet test Source/CompilerTests` (87 passed, 2 failed, with the messages above), same day.
- `InWorldz/InWorldz.Phlox/Compiler/Gen.cs` line 172; `OpenSim/Framework/Culture.cs` (`SetCurrentCulture`); `InWorldz/Halcyon/Application.cs` line 111.
- nuget.org registration data and GitHub repository data for the packages named above, 2026-11-12.
- Owner's statement, 2026-11-12: the Phlox upgrade will not be committed or pushed there; bring it in.
- Related: 0002, 0012, 0013, 0024, handoff briefs 21 and 22.
