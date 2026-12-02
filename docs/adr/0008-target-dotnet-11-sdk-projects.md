# 0008. Target .NET 11 with SDK-style projects; drop .NET Framework and Mono

- Status: Accepted
- Date: 2026-11-10

## Context

Halcyon built against .NET Framework 4.7.1, x64 only, from 2008-format project files with explicit file lists and references into a `bin/` directory that a script filled from `lib/`. Linux support meant Mono, which is no longer developed, and the README described Linux as building but perhaps not running. The 2023 devcontainer experiment still installed Mono and msbuild.

## Decision

Target `net11.0` only. Every project is SDK-style. Shared settings live in `Directory.Build.props`, package versions in `Directory.Packages.props`, and build output goes to `artifacts/`. The solution file is `Halcyon.slnx`. The version (`0.10.0`, with the days-since-2000 revision kept as the fourth field) is set in `Directory.Build.props`; the T4 template that generated `VersionInfo.cs` is gone.

No multi-targeting: .NET Framework and Mono are not supported.

## Consequences

- Linux is a first-class platform. Windows should work but has not been built or run on this branch.
- APIs that did not survive were removed or replaced: .NET Remoting (an unused inter-region module, script lifetime sponsors), `BinaryFormatter` helpers, `Delegate.BeginInvoke` (three call sites, now thread-pool work), `System.DirectoryServices` (operating-system password login for remote admin now always refuses; JWT is the way in), the OpenID 2.0 provider endpoint.
- `Delegate.BeginInvoke` compiles and then throws at run time on modern .NET. It was found by tests, not by the compiler. Expect other run-time-only differences; the simulator has been started but not exercised.
- A documented list of legacy warning categories is suppressed in `Directory.Build.props` so that new warnings are visible.
- Operators must install the .NET 11 runtime, or use a self-contained publish.

## Evidence

- Commits db93d334 (conversion), 9b198559, d21a1f6a, 7c851804 (port), e09bd4cb (run-time fixes).
- `Directory.Build.props`, `Directory.Packages.props`, `Halcyon.slnx`.

## Amendment (2026-11-22)

The version is no longer `0.10.0` with a days-since-2000 revision as its fourth field: it is `10.0.0`, three fields and no revision, and the interface version is the product major (handoff brief 65 R1; [upgrading.md](../upgrading.md#what-a-version-number-promises)).
