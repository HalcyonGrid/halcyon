# 0006. Use AppVeyor for builds and tagged artifacts

- Status: Historical; owner directed replacement, implementation pending
- Decided: Introduced 2017-11-15; expanded 2018-11-04; expansion merged 2026-11-12
- Recorded: 2026-11-12

## Context

The repository needed repeatable builds and distribution. The history records
AppVeyor being introduced, then expanded on the standardizing branch.

## Decision reconstructed from configuration

Use AppVeyor to restore and build Release artifacts. The later configuration
builds on Visual Studio 2017 and Ubuntu/Mono, patches assembly versions, and
creates separate client and utility archives. Tagged builds create draft GitHub
releases. NuGet build packaging is enabled; the file does not establish a
completed NuGet push. Tests are explicitly disabled.

## Consequences

The baseline delivery depends on retired-era toolchains and has no test gate.
Build-number-derived versions and AppVeyor-specific deployment configuration
must be replaced together. An encrypted historical deployment token is not a
credential source for a new workflow.

On 2026-11-12 the owner directed migration to GitHub Workflows for checks and
release tooling. That direction is accepted; no workflow implementation is
claimed by this historical backfill. The implementation change should add a new
ADR and supersede this record when the replacement actually exists.

## Evidence

- `ea2520a`: add AppVeyor.
- `ecbf885`, `dc0300e`, `b9ad1e1`: matrix, artifact and configuration changes.
- Merge `5afae26`; baseline `.appveyor.yml`.
- [History](https://github.com/HalcyonGrid/whip-dotnet-client/commits/master/).
