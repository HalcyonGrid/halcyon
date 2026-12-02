# 0013. Vendor the Phlox compiler and virtual machine

- Status: Superseded by 0025 (the vendored copy was replaced by the imported library; see 0024)
- Date: 2026-11-11

## Context

Phlox, the LSL compiler and VM (ADR 0002), lives in its own repository and reached Halcyon as a prebuilt `InWorldz.Phlox.dll` in `lib/`. That binary was compiled against LibreMetaverse 1.x. Its public API uses `OpenMetaverse.Vector3`, `Quaternion` and `UUID`, types that do not exist in LibreMetaverse 3 (ADR 0011), so the compiler rejects it. No NuGet package of Phlox exists.

## Decision

Copy the `InWorldz.Phlox` project source into this repository as `InWorldz/InWorldz.Phlox`, from the Phlox repository at commit 960b40d, under its Apache-2.0 licence, and build it as part of the solution against LibreMetaverse 3, Antlr3.Runtime 3.5.1 and StringTemplate3 3.5.1 from NuGet.

Changes on import are limited to the namespace rename and one quaternion assignment. The directory has a README recording provenance.

## Consequences

- Halcyon controls when Phlox is rebuilt against a new LibreMetaverse.
- Fixes made here must be sent back to the Phlox repository by hand, and the reverse.
- The generated ANTLR parsers were produced by the 3.3.1 tool and now run on the 3.5.1 runtime. They compile; the compiler's own test suite, which lives in the Phlox repository, has not been run against this combination.
- The grammars are not vendored. Changing the language means working in the Phlox repository and re-importing.
- If Phlox is published as a package built for current LibreMetaverse, replace this copy with a reference.

## Evidence

- Commit 7c851804. `InWorldz/InWorldz.Phlox/README.md`.
