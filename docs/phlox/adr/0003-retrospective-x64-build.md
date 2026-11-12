# 0003. Retrospective: build x64 configuration

- Status: Superseded as a platform constraint by modernization
- Decision period: 2018
- Record type: Retrospective; original rationale was not recorded

## Context

The project files and solution expose `x64` Debug and Release configurations.
Commit `9c94c41` is titled `Remove all but x64`, and `.appveyor.yml` builds the
`x64` platform. The history records the selected architecture but not the
reason for limiting it.

## Decision observed

The 2018 build configuration targeted x64 only.

## Consequences observed

The old build and CI configuration were coupled to that platform setting.
Modern SDK-style .NET projects are generally architecture-neutral unless a
native dependency requires otherwise; any retained architecture restriction
should be supported by an identified requirement.

