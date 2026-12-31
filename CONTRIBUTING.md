# Working on Halcyon

For developers: how to build Halcyon, run its tests, run a grid while you work, and find your way around the code. What Halcyon is, and how to run one, is in the [README](README.md); every other document is indexed in [docs/README.md](docs/README.md).

Coding agents and new contributors should read [AGENTS.md](AGENTS.md) once at the start of a session: it is the operating brief, with the project layout in detail and the rules that are easy to break.

## Build and test

You need [mise](https://mise.jdx.dev), which installs the pinned .NET SDK (there is no system .NET to rely on) and runs the tasks, and Docker for everything except the unit tests.

```sh
mise install                # once: the pinned .NET SDK
mise run build              # dotnet build Halcyon.slnx
mise run test               # unit tests, no containers
mise run test:integration   # integration tests and headless viewer tests: start MySQL (and Valkey) in containers
mise run test:containers    # builds the images and the Compose test grid and checks it; takes minutes
mise tasks                  # lists every task
```

Build output goes to `artifacts/`, never next to the sources. Use `mise exec -- dotnet ...` for anything else. The tasks, and what each test category needs, are listed in full in [AGENTS.md](AGENTS.md#build-and-test).

## Running a grid while you work

```sh
mise run images:build   # once, and when a Dockerfile changes
mise run grid:dev       # the Compose grid, run from your build output: a build restarts what it changed
mise run grid:host -- region-a   # one service on your machine, under dotnet watch or a debugger
```

[docs/developing.md](docs/developing.md) is the guide: the two ways to run a grid, the ports, logging in as `Test User`, attaching the debugger, hot reload and resetting. [deploy/compose/README.md](deploy/compose/README.md) describes the test grid and its seed world, and [docs/containers.md](docs/containers.md) the images.

A simulator is a region of a grid and does not run alone: it needs MySQL with the Halcyon schema (`hc-database`, see [docs/database.md](docs/database.md)), the user, grid and messaging servers, Aperture and an asset store. For a minimal hand-made setup, `tests/Halcyon.IntegrationTests/SimulatorBootTests.cs` builds a complete working directory from the sample configuration (`bin/Halcyon.sample.toml`) and is the most reliable description of one.

## Repository map

| Path | Contents |
| --- | --- |
| `src/Halcyon/` | The simulator executable and its composition root |
| `src/Halcyon.Region/` | A region: the scene, region modules, the viewer client stack, persistence |
| `src/Halcyon.Scripting/` | The LSL API and the script engine host |
| `src/Halcyon.Phlox/` | The Phlox LSL compiler and virtual machine, imported with its history ([README](src/Halcyon.Phlox/README.md)) |
| `src/Halcyon.Physics/` | The Jolt Physics engine, the prim mesher and the convex decomposer |
| `src/Halcyon.Framework/` | Shared by the simulator and the grid servers: core types, configuration, HTTP, grid-level MySQL data access |
| `src/Halcyon.UserServer/`, `.GridServer/`, `.MessagingServer/` | The user, grid and messaging servers |
| `src/Halcyon.InventoryServer/`, `.OfflineMessages/`, `.GridPages/` | The inventory service, the offline message service and the grid pages |
| `src/Halcyon.ServiceHost/` | The library every grid-side service is built on ([docs/service-host.md](docs/service-host.md)) |
| `src/Halcyon.SharedStore/` | The one connection a process makes to Valkey or Garnet |
| `src/Halcyon.AdminApi/` | The `/v1` admin API |
| `src/Halcyon.Aperture/` | Aperture, the server that sends textures and meshes to viewers ([README](docs/aperture/README.md)) |
| `src/Chattel/`, `src/Chattel-AssetTools/`, `src/Halcyon.Whip.Client/` | The asset library and the WHIP client: separate NuGet packages with their own licences, imported with their history ([README](src/Chattel/README.md)) |
| `src/Halcyon.ImBridge/` | The instant-message bridge to a phone: experimental and shelved, not in the release archives or images |
| `tools/` | `hc-database` (creates and upgrades the databases), `halcyon-admin` (the admin API's client, and `grid init`), the Phlox command-line compiler, and the developer and seed-world tools |
| `tests/` | NUnit tests per project, the integration tests, the headless viewer tests and the container tests |
| `deploy/` | The container images (`docker/`) and the Compose test grid and developer grid (`compose/`) |
| `bin/` | Run-time data: sample configuration, default assets, library inventory (not build output) |
| `database/` | The MySQL schema dumps `hc-database` embeds and loads |
| `docs/` | Documentation, indexed in [docs/README.md](docs/README.md); `docs/adr/` holds the architecture decision records and each project's own are in `docs/<project>/adr/` |

## Where to start reading

- [docs/architecture.md](docs/architecture.md): the processes, who talks to whom and over what.
- [docs/adr/](docs/adr/README.md): why things are the way they are. Read the relevant record before changing something structural.
- [docs/compatibility.md](docs/compatibility.md): what operator tooling depends on, and the canary tests that fail when it changes.
- [docs/viewer-support.md](docs/viewer-support.md): the viewers Halcyon targets and what each does with it; the headless viewer tests in `tests/Halcyon.ViewerTests` check each viewer-facing capability and message.
