# 0007. Adopt Halcyon identity, Source layout and x64 builds

- Status: Historical, implemented
- Decided: 2018-11-04; merged into origin/master 2026-11-12
- Recorded: 2026-11-12

## Context

The Halcyon fork standardized its solution, paths, output directories and public
identity after the InWorldz repository's separate archive commit. The original
local master in this session predates both the package modernization and this work.

## Decision

Move the client and utilities under `Source/`, rename the solution to
`Whip-Dotnet-Client.sln`, output the library to `bin/` and utilities to
`utilbin/`, and build x64 configurations. Rename library namespaces, assembly,
project and package identity from `InWorldz.Whip.Client` to
`Halcyon.Whip.Client`.

Standardization is explicit in the commits. A technical need for x64 in the
package-free core client is not documented; native utility dependencies may
explain it, but that is an inference.

## Consequences

The rename is a source, assembly and package identity break. Consumers found
during this review still reference the published InWorldz.Whip.Client 1.1.0.6;
a dependency version bump alone cannot migrate them to the Halcyon namespace.
A modern release needs explicit identity and migration documentation.

Keep the modern branch based on the origin baseline rather than repeating the
2018 work from stale local master. The old checkout and its untracked third-party
documentation can remain intact while analysis proceeds in a separate worktree.

## Evidence

- `ecbf885`: solution rename; `d80c220`: paths and x64.
- `3d823b2`: namespace, assembly and package rename.
- [Merge 5afae26](https://github.com/HalcyonGrid/whip-dotnet-client/commit/5afae26f937afa2e21348fcee5149cca279a35da).
- `upstream/master` archive commit `1fc4c48` is a separate branch; it is not
  evidence that this fork stopped accepting changes.
