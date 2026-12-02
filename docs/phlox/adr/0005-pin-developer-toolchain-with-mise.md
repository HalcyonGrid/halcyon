# 0005. Pin the developer toolchain with mise

- Status: Accepted
- Date: 2026-11-12

## Context

The former build instructions rely on Visual Studio 2017 or a recent
MonoDevelop, while CI used a hosted Visual Studio 2017 image and Ubuntu/Mono.
That does not give contributors one repository-level declaration of the SDK
and related developer tools.

## Decision

Use a checked-in `mise.toml` to declare the .NET SDK and other required
developer tools. Local instructions and CI should use the same pinned tool
versions, with the .NET SDK selected for the `net11.0` target.

## Consequences

Contributors need mise to install the declared tool versions. Keep tool
versions current through deliberate updates, and avoid duplicating or
contradicting those pins in CI configuration.

