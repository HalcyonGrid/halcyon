# Halcyon

**A virtual world server that Second Life compatible viewers connect to.**

Halcyon is the server side of a 3D virtual world: regions that people walk, fly and build in, scripts that make those builds behave, and the grid services around them (logins, inventory, friends, groups, messages, land and money). You run it, and residents connect with a viewer such as [Firestorm](https://www.firestormviewer.org/).

It began in 2009 as a fork of [OpenSimulator](http://opensimulator.org/) 0.6.5, made to give the [InWorldz](https://web.archive.org/web/20180806205343/https://inworldz.com/) grid a stable platform under heavy everyday load, and was released as open source in 2015. Its script engine, asset server client, physics integration and region serialization were written for that purpose and are Halcyon's own. **Version 10.0** is a ground-up modernization: it runs on .NET 11 and MySQL 8.4, speaks the protocols today's viewers use, simulates physics with real units and keeps every name in full Unicode.

## What you get

### A world that looks and feels current

- **Today's viewer features.** Server-side inventory (AISv3) and the library, Bakes on Mesh, animated mesh, extended environments (sky, water and day cycles per region or parcel), PBR (glTF) materials and PBR terrain, display names, profiles, group ban lists, and the avatar picker. Firestorm (the OpenSim build) is the primary target; Cool VL Viewer is supported; the full picture is in [docs/viewer-support.md](docs/viewer-support.md).
- **Physics with real numbers.** Halcyon uses [Jolt Physics](https://github.com/jrouwe/JoltPhysics). Materials have the density of what they are made of, surfaces have friction, balls roll to a stop, and the air, the wind and the sea (salt water, to the region's water height) push on objects with drag, lift and buoyancy. An avatar has a mass that comes from its appearance sliders and walks, jumps and climbs by the length of its legs. Vehicles, large link sets (thousands of prims) and physical objects are all in. See [docs/physics/adr/](docs/physics/adr/README.md).
- **Smooth travel.** Chat carries across region borders, a running avatar keeps its speed across one, scripts keep their timers, and crossings are timed so they can be tuned ([docs/crossings.md](docs/crossings.md)).
- **Content you keep.** A prim's physics shape, worn attachments, a script's Running state and the items embedded in a notecard all survive a restart. New accounts are dressed in a default outfit, and the library opens with items in it.
- **Language for everyone.** Account names, region names, groups, inventory, chat and notecards take full Unicode. Names that are meant to be unique are unique by how they *look*, so a look-alike of an existing name is refused ([docs/unicode.md](docs/unicode.md)).

### A scripting engine that speaks Second Life's LSL

- **Phlox**, Halcyon's own LSL compiler and virtual machine, runs every script. More than nine in ten of Second Life's LSL functions are implemented, including linkset data, rez with parameters, link sounds, camera functions, JSON and RSA, and strings are counted in code points as in Second Life. [docs/lsl-coverage.md](docs/lsl-coverage.md) lists every name and its state.
- **Beyond Second Life**: controls for the fluid model and friction (`hal...` functions), and a set of bot functions for non-player characters ([docs/bot-lsl-functions/](docs/bot-lsl-functions/)).
- A saved script keeps running on the program it was saved with, through a compiler change.

### A complete grid, with no outside website required

Everything an operating grid needs is built in; a website toolkit is optional.

- **Accounts and security.** Passwords are stored with Argon2id, logins are throttled so a stranger cannot lock a name out, and every call between processes carries the grid's key ([docs/security.md](docs/security.md)).
- **Social.** Friends and calling cards, groups with roles, notices and group chat ([docs/groups.md](docs/groups.md)), profiles and picks, search, mute lists, and **offline instant messages** that are stored with a time to live and delivered at the next login ([docs/offline-messages/api.md](docs/offline-messages/api.md)).
- **Land and estates.** Parcels with sales, access and ban lists and group deeds, and estates with managers, bans, covenants, terrain tools and a telehub.
- **An economy that does not lose money.** Every payment is one checked transfer that locks both balances and cannot overdraw an account; a sale is charged before it is delivered and refunded if the delivery fails. The currency is shown as `hal$` by default. We advise against tying it to real money: it is meant for in-world play and community use, and the [release notes](docs/release-notes/10.0.0.md#known-limits) list what a real-money economy would still need.
- **Grid pages.** A splash page, terms, about, help, destinations and a status page, served by Halcyon itself ([docs/grid-pages.md](docs/grid-pages.md)).

### Built to operate

- **Small processes that scale one at a time.** The user, grid and messaging servers, the inventory service, the offline message service, the grid pages, and Aperture (which sends textures and meshes) are separate programs. The ones that can be run in numbers sit behind a load balancer with no affinity, sharing state through MySQL and a Valkey or Garnet store ([docs/scaling.md](docs/scaling.md), [docs/architecture.md](docs/architecture.md)).
- **One region or many per process.** A region can be taken offline and online without stopping its process, and moved to another process without losing its content.
- **Set up in one command.** `halcyon-admin grid init` creates the databases, a limited database account, the first administrator, every process's configuration and generated secrets, and a Compose project or systemd units ([docs/setting-up-a-grid.md](docs/setting-up-a-grid.md)).
- **An admin API instead of a console.** HTTP and JSON under `/v1`, with a route for every operator task, access by granted scopes with revocable tokens, an audit line, confirmation for destructive calls, and an OpenAPI description. The `halcyon-admin` command-line client wraps it ([docs/admin-api.md](docs/admin-api.md), [docs/admin-cli.md](docs/admin-cli.md)).
- **Container images** for `linux/amd64` and `linux/arm64`, health endpoints on every process, a clean drain on shutdown, and a Compose grid with a seeded test world ([docs/containers.md](docs/containers.md)).
- **Metrics over OpenTelemetry** from every process, with a catalog and ready-made Prometheus and Grafana definitions ([docs/metrics.md](docs/metrics.md)).
- **TOML configuration**, layered: defaults, files, environment variables and the command line. An old `.ini` file is still read, with a warning, throughout 10.x, and a converter is built in ([docs/configuration.md](docs/configuration.md)).
- **Versioned for operators.** A minor release only adds; from 10.0 on, the promise is that a running grid upgrades to the next minor one process at a time ([release notes](docs/release-notes/10.0.0.md#the-version-scheme-and-what-it-promises)).

## Good to know

- **You run the whole grid.** Every region and every service is yours; Halcyon does not link grids together or let other people's regions join yours. Regions are 256 m by 256 m.
- You need **MySQL 8.4** (MariaDB is refused) and an asset store: a [WHIP](https://github.com/HalcyonGrid/whip-server) server, or local disk for development. A grid of more than one copy of a service, or one that uses the admin API, also needs a Valkey or Garnet server.
- **Linux is the platform it is run and tested on.** CI also builds and unit-tests it on Windows ([ci.yaml](.github/workflows/ci.yaml)), and `halcyon-admin` and `hc-database` are published for Windows, but a grid has not been run there. A region on Windows listens on `http://+:port/`, which Windows allows only to an administrator or to an account given a URL reservation: run it elevated, or once as an administrator `netsh http add urlacl url=http://+:9000/ user=DOMAIN\user` ([configuration.md](docs/configuration.md)). `halcyon-admin grid init` is for Linux and refuses Windows paths.

> [!NOTE]
> Known limits and open defects are listed in the [10.0.0 release notes](docs/release-notes/10.0.0.md#known-limits).

## Try it

You need [Docker](https://docs.docker.com/get-docker/) and [mise](https://mise.jdx.dev). From a checkout:

```sh
mise install            # the pinned .NET SDK
mise run images:build   # builds the container images (a minute or two)
mise run grid:up        # a whole grid with two regions and a test world; returns when every service is healthy
```

Then connect a viewer to it (Firestorm, OpenSim version): add a grid with the login URI `http://127.0.0.1:8002/` and log in as `Test User`, password `password`. [deploy/compose/README.md](deploy/compose/README.md) has the details.

> [!WARNING]
> Every password in the test grid is a throwaway. It is for trying Halcyon, never for a grid anyone else can reach.

## Run your own grid

1. Read the [10.0.0 release notes](docs/release-notes/10.0.0.md) for what is in the release and what is not, and the [10.1.0](docs/release-notes/10.1.0.md) and [10.1.1](docs/release-notes/10.1.1.md) release notes for what the current release adds and fixes.
2. Follow the [new-grid guides](docs/guides/new-grid/README.md): from an empty Linux machine to a running grid with `halcyon-admin grid init`, in Docker Compose, under systemd or by hand, with or without TLS ([docs/setting-up-a-grid.md](docs/setting-up-a-grid.md) is the command's reference).
3. Coming from Halcyon 0.9.x (InWorldz-era builds)? [Upgrading a grid from 0.9.45 to 10.0](docs/guides/upgrade-from-0.9.45.md) is the step-by-step guide, with [the move from MySQL 5.6 to 8.4](docs/guides/mysql-5.6-to-8.4.md); the [10.0.0 release notes](docs/release-notes/10.0.0.md) say what changed, and [docs/compatibility.md](docs/compatibility.md) says what operator tooling, such as a website toolkit, depends on.

Releases: <https://github.com/HalcyonGrid/halcyon/releases>

## Documentation

[docs/README.md](docs/README.md) is the index, by who you are: grid operator, scripter, or developer. Building Halcyon from source, running the tests and finding your way around the code is in [CONTRIBUTING.md](CONTRIBUTING.md); coding agents and new contributors should also read [AGENTS.md](AGENTS.md).

## Sponsors

Halcyon is kept going by its sponsors. Most of the money pays for the AI-assisted development tools that let a small team keep up with a modernization this large; the rest covers CI and test infrastructure. To join them, see [github.com/sponsors/HalcyonGrid](https://github.com/sponsors/HalcyonGrid).

Questions and conversation are on the [Halcyon Discord](https://discord.gg/WGazKs6). Running a grid? Ask there for access to the grid-operations channel.

### Grid patrons

<!-- Logo and link for each Grid patron, newest last. -->
*Be the first: your logo and link go here.*

### Grid operators

<!-- One line per Grid operator sponsor: [Grid name](https://link), newest last. -->
*Running a grid on Halcyon? Your grid's name and link go here.*

## Licence

BSD 3-Clause, see [LICENSE](LICENSE). The libraries Halcyon ships and their licences are in [ThirdPartyLicenses](ThirdPartyLicenses/README.md). Three parts are separate packages with their own licences: Phlox is Apache-2.0 (`src/Halcyon.Phlox/LICENSE`), Chattel, the asset library, is MIT (`src/Chattel/LICENSE`) and the WHIP client is Apache-2.0 (`src/Halcyon.Whip.Client/LICENSE`).
