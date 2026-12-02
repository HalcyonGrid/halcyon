# 0005. Restore dependencies and distribute a NuGet library

- Status: Historical, implemented
- Decided: 2017 modernization; merged 2017-11-17
- Recorded: 2026-11-12

## Context

The imported solution committed MySQL, SQLite and OpenMetaverse DLLs. Git
contains a .NET Framework 4.5 reversion and dependency fix with February author
dates but November 2017 committer dates. Date order alone misrepresents this history.

## Decision

Restore utility dependencies from NuGet instead of committing DLLs; introduce a
nuspec and derive its version from assembly metadata. The final modernization
targets .NET Framework 4.6.1 and version 1.1.0. Keep the core client free of
third-party package dependencies; the database and metaverse packages belong
to utility projects.

## Consequences

Library and utility dependencies have distinct upgrade surfaces. packages.config,
legacy project files, obsolete dependency versions and Framework-only assemblies
remain at the baseline and require a modern migration. This record describes the
historical target, not a recommendation to retain it.

## Evidence

- `39e21cb`: remove committed DLLs and use package restore.
- `36f8721`: introduce the nuspec; `5344950` and `ab2c66b`: intermediate 4.5 history.
- `b7b8260`: target Framework 4.6.1; `4884b86`: version 1.1.0.
- `5fb1e6b`: version from DLL; merge `0b539e9`.
- [Repository history](https://github.com/HalcyonGrid/whip-dotnet-client/commits/master/).
