# 0031. The admin API is its own assembly, shared by the simulator and the grid servers

- Status: Accepted
- Date: 2026-11-15
- Refines: 0012 (adds a project to the set it fixed), 0019 (where its API lives)

## Context

ADR 0012 fixed the solution at eight assemblies. It has since grown, each time for a stated reason: Phlox (0024, 0025), Chattel, Chattel-AssetTools and the WHIP client (0026), Aperture (0027), the physics engine (physics/0003) and the inventory service (inventory/0002), so that `Halcyon.slnx` now lists fourteen source projects.

ADR 0019 replaces the remote console, the XML-RPC remote admin and the JWT code with one HTTP/JSON API under `/v1`, on Kestrel, with opaque bearer tokens. The same API, with the route groups each process can serve, runs in the simulator and in the user and grid servers. Its code is the listener and its settings, the OpenAPI document, the error shape, the token store and its two implementations, authentication and authorisation, and the route groups.

Where that code could go:

- **In `Halcyon.Framework`.** Every process already references it. But the framework would then carry a framework reference to ASP.NET Core and the OpenAPI package for every one of its users, the messaging server, the tools and the region's tests included, and the admin API's security-critical code would sit among a few hundred unrelated files.
- **In each executable.** Three copies of the same listener, token checks and error handling, which would drift apart; a security fix would have to be made three times.
- **In its own library**, referenced by the processes that host it.

## Decision

1. **`InWorldz/Halcyon.AdminApi` is a library, the single home of the admin API's HTTP surface.** It has a framework reference to `Microsoft.AspNetCore.App` (part of the shared framework, not a package) and the one package the framework does not include for this, `Microsoft.AspNetCore.OpenApi`. It references `Halcyon.Framework`, for the configuration layer (ADR 0016), the console and the user data, and nothing else in Halcyon.
2. **The processes that host it reference it**: the simulator (a startup step, ADR 0012's ordered list), the user server and the grid server. `Halcyon.Region` does not, so the scene code does not see ASP.NET Core. A process passes in the route groups it can serve; the library decides nothing by discovery.
3. **It follows the Kestrel pattern already in the repository** (Aperture, ADR 0027; the inventory service): a slim `WebApplication`, log4net rather than the framework's logging, a listener built from the process's own settings, in-process HTTP tests on a free port.
4. **Its settings are one `[AdminApi]` section**, read through the configuration layer, with the same keys in every process that hosts it; the reference is `docs/configuration.md`. It is off unless `enabled = true`, and listens on `127.0.0.1:9701` by default. The simulator reads the section from its layered configuration. The user and grid servers read it **from the environment only** (`HALCYON__ADMINAPI__*`): an installation that runs them from one directory shares one `Halcyon.toml` between the simulator and the user server, and a simulator's `[AdminApi]` there must not start a second listener, on the same address, in another process.

## Consequences

- The solution has fifteen source projects. The layout table in `AGENTS.md` lists this one.
- A process that does not host the API (the messaging server, the inventory service, Aperture, the tools) does not load ASP.NET Core for it.
- The admin API's tests are one project, `tests/Halcyon.AdminApi.Tests`, run in process without the simulator.

## Evidence

- `Halcyon.slnx` on 2026-11-15 (fourteen projects under `/src/`); `InWorldz/Halcyon.Aperture/ApertureServer.cs` and `OpenSim/Grid/InventoryServer/InventoryServer.cs` for the pattern.
- `Microsoft.AspNetCore.OpenApi` 11.0.0, released 2026-11-10 (NuGet), with `Microsoft.OpenApi` 3.11.0, the newest stable release on that day.
- Related: 0012, 0019, 0027, handoff brief 10.
