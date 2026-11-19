# Halcyon

Halcyon is a 3D virtual world simulator: the server side of a grid that Second
Life compatible viewers connect to.

It began as a fork of [OpenSimulator](http://opensimulator.org/) 0.6.5 in 2009,
made to give the [InWorldz](https://web.archive.org/web/20180806205343/https://inworldz.com/)
grid a stable platform under heavy everyday load, and was released as open
source in 2015. Its script engine (Phlox), physics integration (PhysX), asset
server (WHIP) and region serialization (Thoosa) were written for that purpose
and differ from OpenSimulator's.

## Status of this branch

`modernize/dotnet11` is a breaking modernization of the code base. Be clear
about what it is before depending on it.

| Area | State |
| --- | --- |
| Build | .NET 11, SDK-style projects (the layout is in [AGENTS.md](AGENTS.md)). `mise run build` is clean on Linux. |
| Tests | Unit tests; integration tests and headless viewer tests, which start MySQL (and a Valkey store) in containers; container tests of the Compose grid. `mise tasks` lists them. |
| Simulator | Starts as a region of a grid (the user, grid and messaging servers beside it; standalone mode is removed, ADR 0040) on Linux against MySQL, with assets on local disk or a WHIP server and Jolt physics, creates its region and serves HTTP; this is checked by integration tests and by headless viewer tests. |
| Grid servers | The user, grid and messaging servers run on .NET 11 in the Compose test grid beside Aperture and the inventory, offline message and grid pages services, which the container tests start and check. |
| Physics | **Jolt Physics, not yet tried in a viewer.** PhysX could not run off Windows; its engine has been ported to Jolt ([ADR physics/0002](docs/physics/adr/0002-jolt-physics-replaces-physx.md)) in `src/Halcyon.Physics`: prims, collisions, avatars and vehicles, checked by unit tests and by the boot test. It is the only engine ([ADR physics/0003](docs/physics/adr/0003-jolt-is-the-only-physics-engine.md)), used by the region directly ([ADR physics/0004](docs/physics/adr/0004-physics-abstractions-collapsed.md)); the old `physics` setting is ignored. What to check in a viewer is in [docs/physics-validation.md](docs/physics-validation.md). |
| Windows | CI builds and unit-tests it on a Windows runner ([ci.yaml](.github/workflows/ci.yaml)); a grid has not been run there. |

The last release that runs in production is on `master` (.NET Framework 4.7.1,
Windows and Mono).

## Getting started

You need [mise](https://mise.jdx.dev) and, for integration tests, Docker.

```sh
mise install        # installs the pinned .NET SDK
mise run build
mise run test
```

`mise tasks` lists everything else.

### Running a whole grid in containers

The quickest way to a grid you can log in to is the Compose test grid: MySQL, WHIP, the three grid servers, Aperture and
two adjacent regions, from images built from this repository.

```sh
mise run images:build
mise run grid:up        # returns when every service is healthy
```

[deploy/compose/README.md](deploy/compose/README.md) says how to log in with a viewer (the grid comes with a `Test User`
account), and
[docs/containers.md](docs/containers.md) describes the images, the health endpoints every process answers and how
configuration works in a container. Grid mode only; every password in the test grid is a throwaway.

To work on the code with a grid running, `mise run grid:dev` runs the same grid from your build output: a build restarts
the services it changed, and one service can be run on your machine under `dotnet watch` or a debugger. See
[docs/developing.md](docs/developing.md).

### Setting up a grid of your own

`halcyon-admin grid init` creates a working grid in one command: the database and its schemas, a limited database account, the first administrator, every process's configuration, generated secrets in files only
their process reads, and a Compose project or systemd units. [docs/setting-up-a-grid.md](docs/setting-up-a-grid.md) is the guide, from nothing to a running grid.

### Running a simulator

A simulator needs MySQL with the Halcyon schema: a core database and a region database, which
`hc-database` creates (`mise run db:init -- --init --type core --host localhost --user root --password ...`,
or `hc-database` from a release archive; [docs/database.md](docs/database.md)). Assets
come from a [WHIP](https://github.com/HalcyonGrid/whip-server) server, or, for
development, from local disk (leave `asset_server_url` unset and set
`[Assets] LocalStoragePath`).

`tests/Halcyon.IntegrationTests/SimulatorBootTests.cs` builds a complete
working directory from the sample configuration and is the most reliable
description of a minimal setup.

1. Create a working directory and copy `bin/Halcyon.sample.toml` into it as
   `Halcyon.toml`. Copy `bin/assets`, `bin/inventory` and `bin/data` alongside.
2. Edit the connection strings (`storage_connection_string` for the region
   database; `estate_connection_string` and `core_connection_string` for the
   core database), and configure assets. The simulator is a region of a grid: it also needs the user, grid and
   messaging servers (see docs/developing.md).
3. Put a region definition in `Regions/` (a `.toml` with a `[Region]` section, or the older `.xml`; see `share/RegionLoading`).
4. From that directory: `dotnet <repo>/artifacts/bin/Halcyon/debug/Halcyon.dll`

Textures and meshes are sent to viewers by [Aperture](docs/aperture/README.md), which is required: it runs beside the
simulator on each region server host, and the simulator does not start without `aperture_server_caps_token` (the sample sets one).
Copy `bin/aperture.sample.toml` to `aperture.toml`, set `AdminToken` to the simulator's `aperture_server_caps_token`
and the WHIP server, and start `artifacts/bin/Halcyon/debug/aperture.dll` the same way.

### Administering a running grid

The remote console and the XML-RPC remote admin (`/xmlrpc/RemoteAdmin`) are removed, and so are the JWTs; **there is no remote console and no
need for one**. A running process is
administered through the **admin API**: HTTP and JSON under `/v1`, on a listener of its own that is **off by default**
(`[AdminApi] enabled = true`; `127.0.0.1:9701` unless `listen` says otherwise), with bearer tokens that can be revoked at once.
A grid needs a Valkey or Garnet server for the tokens and the other shared state (`[SharedStore] connection`); a single user server can use the
default in-process store. [docs/admin-api.md](docs/admin-api.md) has the setup, `curl` and PowerShell examples,
troubleshooting and an operator's checklist. A grid whose website toolkit used the old remote admin must change its grid
manager: [docs/website-toolkit/admin-api.md](docs/website-toolkit/admin-api.md) says how.

Settings that used to name DLLs or caches to load (`asset_database`, `clientstack_plugin`,
`inventory_plugin`, `storage_plugin` and so on) no longer select anything and are ignored with one warning each at start-up;
the region store is MySQL, always.
See [ADR 0012](docs/adr/0012-no-runtime-plugin-loading.md).

## Repository map

| Path | Contents |
| --- | --- |
| `src/Halcyon.Framework/` | Halcyon.Framework: shared by the simulator and grid servers |
| `src/Halcyon.Region/` | Halcyon.Region: the scene, region modules, client stack, persistence |
| `src/Halcyon.Scripting/` | Halcyon.Scripting: the LSL API and script engine host |
| `src/Chattel/`, `src/Chattel-AssetTools/` | Chattel, the asset library the simulator reads and writes assets through, imported with its history and still published to NuGet (see its [README](src/Chattel/README.md)) |
| `src/Halcyon.Whip.Client/` | The WHIP asset server client Chattel uses, imported with its history and published to NuGet |
| `src/Halcyon.Aperture/` | Aperture, the server that sends textures and meshes to viewers, one per region server host; imported with its history from f-stop and ported to ASP.NET Core (ADR 0027). See its [README](docs/aperture/README.md) |
| `src/Halcyon.Phlox/` | The Phlox LSL compiler and virtual machine, imported with its history (see its [README](src/Halcyon.Phlox/README.md)) |
| `tools/` | `hc-database`, which creates the grid databases ([docs/database.md](docs/database.md)), `halcyon-admin`, the admin API's command-line client ([docs/admin-cli.md](docs/admin-cli.md)), Phlox's command-line compiler and function-table generator |
| `src/Halcyon/` | The simulator executable |
| `src/Halcyon.UserServer/`, `.GridServer/`, `.MessagingServer/` | The User, Grid and Messaging servers (and, beside them, `.InventoryServer/`, `.OfflineMessages/`, `.ImBridge/`, `.GridPages/` and `.ServiceHost/`, the grid's other services) |
| `deploy/` | Container images (`docker/`) and the Compose test grid and developer grid (`compose/`); see [docs/containers.md](docs/containers.md) and [docs/developing.md](docs/developing.md) |
| `bin/` | Run-time data: sample configuration, default assets, library inventory |
| `database/` | The MySQL schema dumps `hc-database` embeds and loads |
| `docs/adr/` | Architecture decision records: why things are the way they are. Project-local ones are in `docs/<project>/adr/` |
| `docs/chattel/`, `docs/whip-client/` | Chattel's and the WHIP client's decision records, modernization notes and release runbook |
| `docs/phlox/` | Phlox's architecture, migration status and bytecode notes |
| `docs/compatibility.md` | What the common website toolkit and other operator tooling depend on, and the canary tests that fail when it changes |
| `docs/admin-api.md` | The `/v1` admin API, which replaced the remote console, the XML-RPC remote admin and their JWTs (ADR 0019): concepts, token store setup, examples, troubleshooting, operator's checklist |
| `docs/setting-up-a-grid.md` | Setting up a grid with `halcyon-admin grid init`: what you bring, the answers, what it does in order, the limited account, the first administrator, the secrets, the Compose project and the systemd units, and what it does by hand |
| `docs/admin-cli.md` | `halcyon-admin`, the command-line client of the admin API: connection, tokens and secrets, output and exit codes, every command with examples |
| `docs/website-toolkit/` | Recipes for the website toolkit's authors and operators; `admin-api.md` moves its grid manager from the removed remote admin to the admin API |
| `docs/containers.md` | The container images, the health endpoints, configuration and what a process writes |
| `docs/developing.md` | Running a grid while you work: the developer grid, one service on the host, the debugger, hot reload |
| `docs/architecture.md`, `docs/configuration.md`, `docs/database.md` | The processes and the code's structure; every setting; creating the databases |
| `docs/security.md` | How account passwords are stored (Argon2id), the `[Security]` settings, TLS on the login URL, and what a website that shares the database must know |
| `docs/bot-lsl-functions/`, `docs/transit/` | The bot LSL function reference and examples; developer notes on teleports and region crossings |

Contributors and coding agents should read [AGENTS.md](AGENTS.md).

## More

- Releases: <https://github.com/HalcyonGrid/halcyon/releases>
- Wiki (configuration and installation; parts describe the pre-.NET 11 build):
  <https://github.com/HalcyonGrid/halcyon/wiki>
- Licence: BSD 3-Clause, see [LICENSE](LICENSE); the libraries Halcyon ships and their licences are in
  [ThirdPartyLicenses](ThirdPartyLicenses/README.md). Phlox is
  Apache-2.0, see `src/Halcyon.Phlox/LICENSE`; Chattel is MIT, see
  `src/Chattel/LICENSE`; the WHIP client is Apache-2.0, see
  `src/Halcyon.Whip.Client/LICENSE`.
