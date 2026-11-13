# 0015. Integration tests start real dependencies with Testcontainers

- Status: Accepted
- Date: 2026-11-11

## Context

The tests that existed were in-process unit tests, some compiled into the shipping assemblies. The data-layer tests needed a MySQL server that a developer had to provide, and were not part of the solution. Nothing ever started the simulator under test, so wiring mistakes surfaced only when someone ran it by hand.

The port to .NET 11 changed the database driver, the asset access layer and how everything is wired together. Each of those compiled and then failed at run time in ways only a real start-up shows.

## Decision

`tests/Halcyon.IntegrationTests` uses Testcontainers to start what a test needs, and everything in it carries the NUnit category `Integration`. `mise run test` excludes that category; `mise run test:integration` runs only it. Docker is the one prerequisite.

One MySQL container serves the whole run. It is loaded from the same schema files an operator uses (`bin/halcyon-core-base.sql` into a core database, `bin/halcyon-rdb-base.sql` into a region database), with the `mysql` client inside the container because the dumps use `DELIMITER`.

The central test starts the real simulator executable as a child process: standalone mode, that database, assets on local disk through Chattel, basic physics, one region. It passes when the simulator answers HTTP, creates the region and is still running without an unhandled exception ten seconds later.

## Consequences

- Writing that one test found five defects that the compiler and the unit tests had not: UUID objects passed as query parameters (the old driver stringified them, MySqlConnector refuses), the estate tables living in a different database from the region tables, a service-registry lookup that the deleted asset cache used to satisfy, a Windows-only socket control code, and a tick counter that fell back to a wrapping 32-bit value off Windows.
- The base schema loads on MySQL 8.4 with `sql_mode` cleared. The dumps predate strict mode; making them strict-clean is separate work.
- Asset access against a real WHIP server is tested: `WhipServer` builds the C++ whip-server from its public repository into a local image (no public image exists), shared with `tests/Chattel.IntegrationTests`, and `WhipAssetTests` and `SimulatorBootTests` use it. `GridModeBootTests` starts the three grid servers and a grid-mode simulator.
- Not covered: a viewer logging in, scripts running, physics beyond start-up.
- Integration tests need Docker and take about a minute, most of it the MySQL container starting. CI must run them on a Linux runner.

## Evidence

- `tests/Halcyon.IntegrationTests/` (`HalcyonDatabase.cs`, `DatabaseTests.cs`, `SimulatorBootTests.cs`).
- `OpenSim/Framework/Data/MySQL/MySqlParameterExtensions.cs`, `OpenSim/Region/ClientStack/LindenUDP/OpenSimUDPBase.cs`.
