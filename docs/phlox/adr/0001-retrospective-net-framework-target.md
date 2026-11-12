# 0001. Retrospective: target .NET Framework 4.7.1

- Status: Superseded by [ADR phlox/0004](0004-target-modern-dotnet.md)
- Decision period: 2018
- Record type: Retrospective; original rationale was not recorded

## Context

The checked-in legacy projects are non-SDK MSBuild projects and set
`TargetFrameworkVersion` to `v4.7.1`. The history includes commit `c4d0408`
(`Update to .NET 4.7.1 and upgrade NuGet library versions`). This documents
what the project selected at that time; the commit message does not explain
why.

## Decision observed

The 2018 project targeted .NET Framework 4.7.1. This is a historical record,
not a recommendation for new development.

## Consequences observed

Project references use framework-era assemblies, `packages.config`, and
framework-specific project metadata. The modernization replaces that build
baseline with the current .NET target; the legacy behavior and serialized data
formats remain compatibility concerns to evaluate during that work.

