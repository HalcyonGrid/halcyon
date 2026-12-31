# Running a grid while you work

A developer grid is the [Compose test grid](../deploy/compose/README.md) run **from your build output**: no image is
built, a service restarts when you build, and any one service can be taken out of its container and run on your machine
under `dotnet watch` or a debugger. It is one definition of the grid, not a second one: `deploy/compose/compose.dev.yaml`
is an overlay on `deploy/compose/compose.yaml`. The decisions are in [ADR 0028](adr/0028-container-images-health-endpoints-and-kubernetes.md)
(11 and 12). Grid mode only, like everything that is containerised.

You need Docker with **Compose 2.32 or later** (the `restart` action of `develop.watch`; v5.7.0 was used), `mise
install` done, and nothing else on the grid's ports (below). Nothing is pulled but MySQL, the runtime image the
Halcyon images are built on, and the WHIP test server, which `compose` builds the first time (a few minutes; it
compiles the C++ server).

```sh
mise run grid:dev          # build, start the grid, wait until it is ready, then watch the build output
```

`grid:dev` is `mise run build`, `mise run seed:build` (unless `HALCYON_SEED=0`), then `docker compose -f compose.yaml -f compose.dev.yaml up --wait`, then the map lab's step (`deploy/compose/maplab/take-down.sh` stops `region-lab-09` cleanly and kills `region-lab-0a` after the grid is ready, on purpose; `mise run grid:dev:lab:offline` runs it again, and the two are not watched, so a build does not start them), then `docker
compose watch`. (`up --wait` and `up --watch` cannot be combined in Compose 5.7, so they are two steps.) When it prints
that the grid is ready, log in (below). **Ctrl-C stops the watching, not the grid**; `mise run grid:dev:down` stops the
grid and keeps its database and assets, `mise run grid:dev:reset` stops it and deletes both and the state under
`run/<service>/var`.

The tasks run `docker compose` through `hc-devgrid compose`, which sets `HALCYON_DEV_UID` and `HALCYON_DEV_GID` to your
user and group (the containers run as you, so the files under `run/` and your build output are yours; both default to
1000) and creates `run/<service>/var` first (Docker would make a missing directory as root). To run the two files by
hand, do the same: `mkdir -p run/{userserver,gridserver,messagingserver,aperture,inventoryserver,offlinemessages,region-a,region-b,region-lab-{01,02,03,04,05,06,07,08,09,0a,0b,0c}}/var`,
then `HALCYON_DEV_UID=$(id -u) HALCYON_DEV_GID=$(id -g) docker compose -f deploy/compose/compose.yaml -f
deploy/compose/compose.dev.yaml up --wait`.

## Logging in

In Firestorm (the OpenSim build), open Preferences, Opensim, Grid Manager, add a grid with the login URI
**`http://127.0.0.1:8002/`**, choose it on the login screen and log in as **Test User** with the password
**`password`** (`HALCYON_TEST_PASSWORD` changes it, before the first start). The account is made by the user
server on every start if it does not exist (`ensure user`, from a start-up command file, with the fixed UUID
`5d8a2c10-0000-4000-8000-000000ac0001`), so it is there when `up --wait` returns, and `grid:dev:reset` makes it afresh. The password `password` is a test default and
must never be used on a grid that is reachable from outside; the developer grid is for your own machine, and a production grid
(`halcyon-admin grid init`) does not make this account.
The Compose test grid has the same account. **Test Friend** (the same password) is made beside it, the two are friends and in the group "Halcyon Testers", and each has a "Test Kit" inventory folder
([deploy/compose/README.md](../deploy/compose/README.md#log-in)); log in as it in a second viewer. The grid names itself "Halcyon Test Grid" (`gridname`, `gridnick` "halcyon-test"): a viewer stores a grid's
information when the grid is added, so after the pages or the name change, refresh the grid in the viewer's grid manager (Preferences > OpenSim, Refresh). More accounts: `docker attach halcyon-devgrid-userserver-1`, then `create user
First Last password 1000 1000 you@example.com` (detach with Ctrl-P Ctrl-Q).

Both regions come with [the test world](../deploy/compose/README.md#the-test-world), loaded the first time they start (`HALCYON_SEED=0 mise run grid:dev` starts them empty; `grid:dev:reset` deletes the database and
the markers under `run/<service>/var/seed`, so the next start loads it again). A region you changed by hand is never seeded over.

If the viewer's Audio crashes after you arrive, that is FMOD, not the grid: turn the audio off.

## Ports

The developer grid shares the host's network, so its ports are fixed (the sample's defaults where there are any) and
cannot be shared with the Compose test grid, which uses some of the same ones. Stop one before starting the other.

| Port | What |
| --- | --- |
| 8002 | login (the user server) |
| 8001 | grid server |
| 8006 | messaging server |
| 8000 | Aperture, textures and meshes |
| 8004, 8005 | the inventory service: viewers (8004), the regions' control routes and health (8005) |
| 8008 | the offline message service: the regions' calls and health |
| 9000 TCP and UDP | Test Region A (1000, 1000) |
| 9001 TCP and UDP | Test Region B (1001, 1000) |
| 9002 to 9013 TCP and UDP | the map lab's regions (`region-lab-NN` at 9002 + NN - 1; [deploy/compose/maplab/README.md](../deploy/compose/maplab/README.md)) |
| 3306 | MySQL (published on `127.0.0.1` only; `HALCYON_DEV_MYSQL_PORT` moves it) |
| 32700 | the WHIP test server (published on `127.0.0.1` only) |
| 9090, 3000 | with the `metrics` profile only: Prometheus (`HALCYON_PROMETHEUS_PORT`) and Grafana (`HALCYON_GRAFANA_PORT`), published on `127.0.0.1` |

Every service answers `http://127.0.0.1:<port>/health/ready` (the inventory service on 8005, the offline message service on 8008). The processes listen on
every address, because host networking gives them the host's; do not run a developer grid on a machine whose network you
do not trust, or put a firewall in front of it. MySQL and WHIP are published on the loopback address only.

## Metrics while you work

Off unless asked. `COMPOSE_PROFILES=metrics mise run grid:dev` starts the developer grid with Prometheus (<http://127.0.0.1:9090/>) and
Grafana (<http://127.0.0.1:3000/>, user `admin`, password `halcyon-test-grafana` unless `HALCYON_GRAFANA_PASSWORD` is set) beside it; every
service pushes to the Prometheus on loopback (`HALCYON_METRICS_ENDPOINT` changes the receiver, set and empty turns the push off).
The `Halcyon overview` dashboard shows a region's frame time and time dilation, agents, objects and scripts, packets, logins by outcome,
HTTP request time by service and route, and asset time by source. `mise run grid:dev:down` stops the profile's services too. The names
and what they mean are in [metrics.md](metrics.md). The first start of Grafana can take a couple of minutes on a busy machine.

## The loop: edit, build, the services restart

Every Halcyon service runs the shared runtime image (no shell, no SDK) with `artifacts/bin/<Project>/debug` mounted
read-only at `/app`, and the run-time data (`bin/assets`, `bin/inventory`, `bin/data`) at `/work`. A Compose
`develop.watch` rule per service restarts it when its output directory changes, so:

1. Edit.
2. `mise run build` (or your IDE's build).
3. The services whose output changed restart, and come back through their health checks.

Which services depend on which output is what the build copies: a change to `Halcyon.Framework` is copied into the
output of every project that references it, so the user, grid, messaging and inventory servers and both regions restart
(Aperture does not reference it); a change to the simulator restarts the two regions only; a change to a grid server
restarts that server. The restarts are not ordered, so after a change to `Halcyon.Framework` a region can come up
while the messaging server is still restarting, and log `Failed to notify message server of region startup`. If that
matters (instant messages, presence), `docker compose ... restart region-a`.

Two things to know:

- **A commit rebuilds everything.** The first build after a commit rewrites every project's output (something in the
  build changes with the commit; an empty commit does it), so every service restarts. Correct, and a little surprising.
- **`dotnet watch` and the watched containers share the output.** While a service runs on the host under `dotnet watch`
  (below), its rebuilds also restart the containers that run the same project (region B, when region A is on the host).
  That is useful (the neighbour gets the same code) and can be surprising.

Measured on one machine (Linux, Docker Desktop), see "What was measured" below.

## One service on the host

```sh
mise run grid:host -- region-a        # stop region A's container, run it on the host under dotnet watch
mise run grid:container -- region-a   # put the container back (after Ctrl-C)
```

`hc-devgrid` (`tools/Halcyon.DevGrid`, run by the tasks) reads the compose definition (`docker compose config --format
json`), writes **`run/<service>/`**, and runs the project with `dotnet watch run`:

- `config/`: the files the container mounts at `/config`, copied (so edit the files under `deploy/compose/config/`, not
  these; they are rewritten on every start);
- `assets`, `inventory`, `data`, `Halcyon.sample.toml`: links to the run-time data, where the process looks for it (the
  container's `/work`);
- `var/`: what the process writes (the container's `/data`; the container and the host process share it, so a service
  keeps its state when you move it);
- `.env`: the environment the container has, with `/config`, `/data` and `/work` replaced by these directories, minus
  `DOTNET_EnableDiagnostics` and `TERM`, which a debugger and a terminal do not want.

The host process therefore reads the same settings as its container twin. `run/` is not in git. A service with an
interactive console (the user server) gets your terminal; the rest run as in the container (`-background=true` for the
grid servers).

**Hot reload** applies what .NET can apply while the process runs: an edit to a method body, mostly, and it says
`C# and Razor changes applied`. A change it cannot apply (a changed signature, a new base class, a field's modifiers)
restarts the process, an orderly shutdown and a start, because `DOTNET_WATCH_RESTART_ON_RUDE_EDIT=1` is set; if the new
code does not start, `dotnet watch` waits for the next edit and starts it again. It does not help with the XML and TOML
files (they are read at start) and it does not reach a service that is in a container.

`mise run grid:host -- region-a --no-watch` runs it with plain `dotnet run`.

### Attaching the debugger

`.vscode/launch.json` has a **Dev grid: ... (host)** entry per service (user server, grid server, messaging server,
inventory service, offline message service, Aperture, Region A, Region B and the map lab's regions). It is the same thing for a debugger: before it launches, a task builds
and runs `mise run grid:stage -- <service>` (the container steps aside and `run/<service>/` is written); it then launches
the build output with `cwd` and `envFile` set to that directory, so breakpoints work against the running grid; when the
session ends the container comes back. The grid has to be up first. These entries pass no `-background=true`, so the
console is in the terminal.
The existing entries (Simulator, User Server, ...) still run from `run/` as before.

To attach to something already running, "Attach to process" works on a host process (not one in a container: the runtime
image has diagnostics off, `DOTNET_EnableDiagnostics=0`, so that nothing in a container opens sockets in `/tmp`).

## Your own settings

The developer grid's user server, grid pages and regions also read an environment file of your own if it is there: `run/userserver.local.env`, `run/gridpages.local.env` and, for all the regions, `run/regions.local.env` (under `HALCYON_DEV_RUN` when that is set). Each line is one setting as `HALCYON__SECTION__KEY=value`, the form [configuration.md](configuration.md) names for the environment. `run/` is not in git, and with no file nothing changes. A key that `compose.dev.yaml` sets itself wins over the file, so two settings are variables:

- `HALCYON_DEV_PAGES_URL` moves the grid pages' address (`[GridPages] public_url`) for the user server, the grid pages and the regions. The default is `http://127.0.0.1:8009`. The regions register on `127.0.0.1`, so a signed-in built-in browser (`[WebSession] enabled`, with `allow_plain_http`) needs the pages on another host name: `http://localhost:8009`.
- `HALCYON_TWO_FACTOR_KEY` is the two-factor key (`openssl rand -hex 32`). It has no default, as in `compose.yaml`.

Set the two in your shell or in `mise.local.toml` (`[env]`, not in git). A change takes effect when the service is made again: run `mise run grid:dev` again, and the services whose settings changed restart. The viewer keeps the grid's information from when the grid was added, so refresh the grid in its grid manager after moving the pages.

To have the regions tell a map tile service on your machine what changed ([map-change-notices.md](map-change-notices.md)), put its address and key in `run/regions.local.env`. The regions share the host's network, so a service that listens on `127.0.0.1` is reached there:

```sh
HALCYON__MAPNOTICES__BASE_URL=http://127.0.0.1:6473
HALCYON__MAPNOTICES__KEY=the-key-of-your-map-service
```

## The admin API

The developer grid's admin API listens on `127.0.0.1:9701` (the user server) and on the regions' ports (9702 on). Test User holds no scope when the grid makes it, so it cannot log in to the API until it is given some. One task does both steps:

```sh
mise run grid:dev:admin-login                                 # Test User gets the administrator template, then logs in
export HALCYON_ADMIN_TOKEN_FILE=$PWD/run/admin-token          # or HALCYON_ADMIN_TOKEN_FILE = "{{config_root}}/run/admin-token" in mise.local.toml's [env]
mise run admin -- token whoami
mise run admin -- user list
```

- **Giving the template again is harmless.** It copies the template's scopes onto the account, so a run after a build that added scopes picks them up.
- **The token is a login token.** It lasts an hour idle and twelve hours in all. A command that exits with 3 (the token was refused) means it is time to run the task again.
- **The token is written to `run/admin-token`** with mode 0600. `run/` is not in git.
- **With two-factor login on for Test User**, the login asks for the code at the terminal (a recovery code works too), or reads it from `HALCYON_DEV_ADMIN_CODE` when that is set. Turning two-factor login on also ends the account's admin tokens, so run the task again after it.

The task uses the database's throwaway root password and `HALCYON_TEST_PASSWORD`, as the grid does. It is for the developer grid only; a real grid's operator logs in as their own account ([admin-cli.md](admin-cli.md#getting-a-token)).

## Resetting, and ports that are taken

`mise run grid:dev:reset` deletes the grid's volumes (MySQL, WHIP's assets) and `run/<service>/var`; the next
`grid:dev` creates both schemas and the test account again. If `up` fails with "address already in use", something has
the port: the Compose test grid (`mise run grid:down`), another developer grid, or a process from `grid:host` that was
not stopped.

**After pulling a change to an upgrade script no release holds, reset your region database.** Such a script is changed in place (AGENTS.md rule 16), so a database that already ran its earlier form does not get the change, and a region started on one can stop at its first load with one message that says so. `mise run grid:dev:reset` makes both databases again; for a database of your own, drop and create it again with `hc-database --init --type rdb`.

**What to reset.** A database, asset store or grid volume made by a build between two releases (a checkout of this branch, a `-dev` build) can hold states that no release held, and `docs/upgrading.md` describes the move between releases, not from those. A developer resets instead: (1) **a database** made by an earlier build of the branch is reset with `mise run grid:dev:reset`, or for a database of your own `hc-database --init --type core` and `--init --type rdb` into empty schemas; (2) **an asset store** that an earlier build filled keeps assets that a later build no longer ships or has changed under an unchanged id (an asset store never replaces an asset by id: the sky, day-cycle and water settings assets, the cloud noise, the starter outfit, textures written as JP2 files) and is reset the same way (`grid:dev:reset` deletes WHIP's volume; for a local asset directory, delete it); (3) **a script compile cache** from an earlier build of the branch holds programs of a compiler-output version that was changed in place and is deleted with the region's data. A grid that runs a release is never in this state.

## Unit tests that listen

`mise run test` runs the test projects as parallel processes, so a unit test that binds a port it chose itself (9000, 9201 ...)
collides with another project's test that chose the same one, and fails now and then with "Address already in use". Test
scenes therefore take **a free port per scene**: `SceneHelper.CreateScene` and `CreateFullScene` ignore their `httpPort`
argument and start the scene's HTTP server on a port from `TestPorts.Free()` (the operating system's, tried again if another
process wins the bind). A test that needs the number reads it back from the server,
`((BaseHttpServer)scene.CommsManager.HttpServer).Port`. A test that starts a listener of its own does the same with
`TestPorts.Free()`; it never names a number. Only a test of a documented port (a configuration default or a launch line) may
name one, and it must not bind it.

## The grids of the integration tests

`tests/Halcyon.IntegrationTests` starts a grid per fixture with `TestGrid.Start` (the user, grid and messaging servers as child
processes over the MySQL container; every port is free when picked). **Aperture is mandatory (ADR 0027), so a fixture whose
test logs a viewer in to a simulator of that grid calls `await grid.StartAperture()` after `TestGrid.Start`**: a region
refuses a session when no Aperture instance acknowledged its capabilities, and the login reply says "This grid's asset service
is unavailable". `StartAperture` runs the built `aperture` executable from `bin/aperture.sample.toml` on a free port against
the WHIP container, and every simulator `TestGrid.StartSimulator` starts afterwards is given that port and token (a test's own
`configure` runs after and may change them, as the dead-Aperture viewer test does). A fixture that only boots a simulator and
never logs in needs none. The headless viewer world uses the same method.

## The headless viewer tests, in shards

`tests/Halcyon.ViewerTests` starts its own grid for the whole run (MySQL, WHIP, the grid servers, Aperture, the inventory and
offline message copies, Valkey and a region) and a LibreMetaverse client logs in to it. It **does not use the developer grid
or the Compose test grid and needs none of their ports**: every port it opens (the servers, the regions' HTTP and UDP, MySQL,
WHIP, Valkey, the proxies) is free when the run picks it (`ChildProcess.FreeTcpPort`, `FreeUdpPort`, or a container's random
mapped port), so the suite runs beside a developer grid that holds 8000 to 9001, beside another run, and beside a viewer. (The
container tests and `grid:up` are the ones that need those ports.) Nothing in a run is shared with another run but the Docker
daemon.

| Command | What it does |
| --- | --- |
| `mise run test:integration` | the integration suites one after the other, this one as a single process; keeps the MySQL container for the next run (`HALCYON_TEST_REUSE_DB=1`) |
| `dotnet test tests/Halcyon.ViewerTests` | the same suite by hand; the container is removed at the end unless you set `HALCYON_TEST_REUSE_DB=1` yourself (13 s saved per run, and the container stays until `mise run test:integration:stop`) |
| `mise run test:viewer` | the same suite in shards: several `dotnet test --no-build` processes at once, each with its own MySQL and grid and a share of the fixtures |
| `HALCYON_VIEWER_SHARDS=6 mise run test:viewer` | the shard count: default `min(4, cores / 8)`; `1` is one process and the whole assembly, which is today's serial run |
| `HALCYON_TEST_TIMINGS=1 dotnet test ...` | at the end of the run, one line per fixture (tests, set-up and tear-down gap, test bodies) and the ten slowest tests, on the console and in `viewer-test-timings.txt` (`HALCYON_TEST_TIMINGS_FILE` names another file) |

How the shards work, so that you can trust or distrust them: `eng/viewer_shards.py` lists the tests (`dotnet test --list-tests`),
divides the fixtures by weight (`tests/Halcyon.ViewerTests/shard-weights.json`, seconds per fixture; **a fixture that is not in
the file gets the median weight**, so a new fixture is never left out), starts the shards with one results directory each
(`artifacts/viewer-tests/<time>/shard-N`: results, output and timing report), and then **fails when the tests that ran do not add
up to the tests that were listed, fixture by fixture**, or when any shard failed. `TlsViewerTests` and `TlsLoadMeasurementTests`
always share a shard (they start Caddy on the host network, one per host). The crossing harness against earlier releases (`CrossingPreviousWestTests`, `CrossingPreviousNorthTests`, `CrossingPreviousSouthTests`) is not run by `test:viewer` unless named with `--only`: it fetches those releases and measures, so it is a gate run of its own ([crossings.md](crossings.md)). An `[Explicit]` test is listed but never run by a filter, so the runner keeps a count of them per fixture (`EXPLICIT_TESTS`): a new one fails the totals check until it is added there. `HALCYON_TEST_REUSE_DB` is ignored with more than one
shard: several processes would race to create the one reused container. After a change that moves the time between fixtures,
refresh the weights from a finished run with `python3 eng/viewer_shards.py --update-weights artifacts/viewer-tests/<time>`
(or `--update-weights-after` on the run itself), and commit the file. The runner's own tests need no Docker: `mise run test:viewer:runner`.

Things to know about shards. A shard is a whole world, about 3 GB of memory and about 20 processes, and a shard's own start (30
to 50 s) and stop are paid by each of them, so the gain stops at a few shards; four loaded this machine's 32 cores. The tests that
measure time (the walk and crossing fixtures, `NeighbourTests`) need CPU to spare, so keep the shard count at or under cores / 8.
CI runs the suite serially (`test:integration:ci`: `test:integration` without the crossing measurements, which are the fixtures of category `CrossingMeasurement` and need a quiet machine; on a hosted runner with four cores none of them got a viewer to the neighbouring region); its runners have two to four cores. Run them with `mise run test:integration` or `dotnet test tests/Halcyon.ViewerTests --filter Category=CrossingMeasurement`. The fixtures that cross to a region of an earlier release (`CrossingPreviousWestTests`, `...NorthTests`, `...SouthTests`; setting `HALCYON_CROSSING_PREVIOUS`) are in that category too and in `CrossingPrevious`, which picks them alone; the first run fetches the release with `gh` ([docs/crossings.md](crossings.md#crossings-with-an-older-neighbour)).

The test MySQL container runs without durability: no binary log, the redo log flushed once a second, no doublewrite buffer and the
data directory in memory (`HalcyonDatabase.cs`, shared by both integration suites). A test database is thrown away at the end of
the run, and this made account creation 2.3 times faster and the database-heavy fixtures about a quarter quicker.

Where the time goes (one serial run, 349 tests, a loaded 32-core machine): about 30 s for the world's start and 10 s for its
stop, 10 to 20 s for each fixture that starts a region of its own (4 s per region), and the rest in the tests' bodies: an
account creation is about 0.3 s, a login 0.75 s, and the waits that tests ask for (a quiet window of 6 s to show that nothing
arrives, a border walk, a 200-item prim) are the long ones. `HALCYON_TEST_TIMINGS=1` shows which.

## Docker Desktop, macOS and Windows

Host networking is native on Linux with Docker Engine. **Docker Desktop** runs containers in a virtual machine, and its
"host" network is the VM's unless **host networking** is switched on: Settings, Resources, Network, "Enable host
networking" (in recent versions of Docker Desktop; it needs a restart). Without it the containers still work with one another
(they share the VM's network, and everything came up healthy that way), but your viewer and your host processes cannot
reach them, so `grid:host` does not work and the grid is not logged into. With it on, containers' ports on `127.0.0.1` are
the machine's.
This was **not tested on macOS or Windows**; on Linux with Docker Desktop the setting was left off, the containers were
checked from the VM (`docker run --network host curlimages/curl ...`), and `grid:host` was exercised with every Halcyon
service on the host and only MySQL and WHIP in containers.

## What was measured

On one Linux machine (Docker Desktop 29, Compose 5.7.0, all images present), to give a sense of the loop and not as a
promise:

| Step | Time |
| --- | --- |
| `mise run build` from nothing | 1 min 58 s |
| `docker compose up --wait` from empty volumes (MySQL initializes, both schemas load) | 67 s |
| a build that changes a grid server's output, to that server healthy again | 7.5 s |
| a build that changes the simulator's output, to both regions healthy again | 7.8 s |
| `grid:host -- region-a` from the command to `/health/ready` | 13 s |
| a method-body edit applied by hot reload (edit to new behaviour) | 1.0 s, no restart |
| an edit hot reload cannot apply (a field made `readonly`), to the region serving again | about 9 s |

`mise run test:containers` checks the Compose test grid; the developer grid's own check is `DeveloperGridTests` in the
same project (it needs `mise run build` first and the ports free).
