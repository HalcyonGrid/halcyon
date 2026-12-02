# 0006. Use maintained packages and layered tests

- Status: Accepted
- Date: 2026-11-12

## Context

The legacy projects reference older package versions, including protobuf-net
2.4.0, LibreMetaverse.Types 1.2.5.188, NUnit 3.11.0, and C5 2.5.3. The test
project exercises compiler, bytecode, VM, and state save/load behavior. The
library itself exposes host interfaces (`ISyscallShim`, `ILSLListener`, and
`ISystemAPI`) rather than owning a database or other external service.

## Decision

Use maintained compatible package releases and centralize package versions
where the SDK project layout allows it. Use the current NUnit test platform for
unit and regression tests. Use Testcontainers for integration tests only when
those tests need a real external service; do not introduce service containers
for tests that can exercise Phlox in-process.

## Consequences

Package upgrades need compatibility checks, especially for protobuf state
serialization and generated parser/runtime dependencies. Test coverage should
protect language semantics, bytecode behavior, and state compatibility. Any
Testcontainers tests require a container runtime in the relevant CI job.

