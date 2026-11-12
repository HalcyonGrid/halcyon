# 0004. Target modern .NET

- Status: Accepted
- Date: 2026-11-12

## Context

The repository's projects target .NET Framework 4.7.1, use legacy non-SDK
project files and `packages.config`, and depend on hand-managed ANTLR binaries.
The old framework target and build model make current tooling and maintained
package releases difficult to use. As of this decision, .NET 11 is the latest
stable .NET release.

## Decision

Modernize the projects to SDK-style .NET and target `net11.0`. Keep library,
runner, and tooling boundaries recognizable during the migration. Keep
language behavior and runtime-state compatibility as explicit constraints;
record any intentional public API or persisted-format break separately.

## Consequences

Project metadata and dependency declarations move to SDK conventions. The
build must work with the .NET 11 SDK on supported platforms. Framework-specific
APIs and packages require compatibility review. This target decision does not
itself imply a completed build, test, or ANTLR migration; those are tracked in
`docs/migration.md`.

