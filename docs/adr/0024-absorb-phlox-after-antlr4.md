# 0024. Phlox moves into this repository after its ANTLR 4 upgrade; it stays its own assembly

- Status: Accepted (decided; the import waits for the owner's signal and is handoff brief 21)
- Date: 2026-11-12
- Will supersede: 0013, when the import lands

## Context

Phlox, the LSL compiler and virtual machine (ADR 0002), has its own repository. ADR 0013 copied its library source into this repository so it could be built against LibreMetaverse 3. That copy has neither the grammars nor the test suite, so the language cannot be changed here, and every fix has to be carried between the two repositories by hand.

Facts checked on 2026-11-12:

- Nothing other than Halcyon is known to use Phlox. On this machine the only consumers are Halcyon's scripting engine (`InWorldz/InWorldz.Phlox.Engine`, project `Halcyon.Scripting`) and five other files; no NuGet package of Phlox exists. The owner knows of no other users.
- The Phlox repository is being modernized by the owner on branch `modernization/dotnet-mise-ci`: SDK-style projects, mise, central packages, its own ADRs, the namespace renamed to `Halcyon.Phlox`, `HAL*` constants with `IW*` aliases. It holds the ANTLR 3 grammars, a test suite of about 89 test cases with serialized-state fixtures, a container-based integration test, a command-line compiler and grammar tooling. The ANTLR 4 port is planned there.
- The vendored copy differs from its source commit (Phlox `960b40d`) in three substantive ways: `using OpenMetaverse` became `using LibreMetaverse`; a quaternion conjugate is rebuilt instead of mutated (LibreMetaverse 3's structs are immutable); and `Util/Clock.cs` uses `Environment.TickCount64` instead of a Windows-only call with a Linux fallback that wraps after about 24.9 days. **All three are already on the Phlox modernization branch**, so nothing would be lost by importing it.
- The Phlox library references only Antlr3.Runtime, StringTemplate3, LibreMetaverse.Types and protobuf-net. It references nothing in Halcyon.

The project follows a YAGNI rule on boundaries (ADR 0012: no boundary without something it is for).

## Decision

1. **The Phlox repository comes into this one, with its history**, as Halcyon's own code: library, grammars, tests, tools, documentation and decision records. Afterwards the standalone repository is archived with a pointer here (by the owner). One repository, one build, one CI, one version, and the language can be changed and tested in one place.
2. **When:** after the owner finishes the ANTLR 4 upgrade in the Phlox repository and says so. The import is then a single brief (21). Until then ADR 0013 stays in force: changes the next briefs need in Phlox go in their own minimal commits here and are listed for carrying into the Phlox repository.
3. **Phlox stays its own assembly.** A second repository with one consumer is pure cost. An assembly boundary is not, in this case: Phlox depends on nothing in Halcyon, and keeping it separate is what keeps it that way (the language runtime cannot reach into the simulator), keeps its tests runnable without a simulator, and costs nothing at run time. This is the YAGNI test applied: the boundary enforces something real. **If Phlox ever needs a Halcyon type, or the engine and Phlox need each other's internals, merge the assemblies instead of adding an abstraction to keep them apart.**

## Consequences

- One copy of Phlox, with its safety net next to the code that uses it. Briefs that add LSL functions or generate the script editor's syntax file (15, 20) and the ANTLR 4 port's follow-up work become ordinary changes.
- Phlox's Apache-2.0 licence and notices travel with its directory.
- Phlox's decision records stay Phlox's: they live in `docs/phlox/adr/` under their own numbers (0000 to 0006) and are cited as `ADR phlox/NNNN`. Records that duplicate this repository's (modern .NET, mise, packages and tests) stay there as history and are marked as superseded by the corresponding Halcyon record.
- Until the import, two copies exist, as now.

## Evidence

- `InWorldz/InWorldz.Phlox/` compared file by file with Phlox commit `960b40d` (whitespace and line endings ignored), 2026-11-12, and the three changes found checked against `phlox` branch `modernization/dotnet-mise-ci` (`Source/Halcyon.Phlox/Util/Clock.cs` line 13, `VM/Interpreter.Actions.cs` line 1577, 14 files using `LibreMetaverse`).
- `phlox/Source/Halcyon.Phlox/*.csproj` (its four package references), `phlox/AGENTS.md`, `phlox/docs/migration.md`, `phlox/docs/adr/0000` to `0006`.
- Owner's decision of 2026-11-12: import after the ANTLR 4 upgrade.
- Related: 0002, 0012, 0013, handoff brief 21.
