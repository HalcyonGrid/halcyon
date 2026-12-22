# Setting up a new grid

These guides take you from an empty Linux machine to a running Halcyon grid that a viewer can log in to. Each page is one job; this page says which of them you need and in what order.

To upgrade a grid that already runs 0.9.45, follow [Upgrading a grid from 0.9.45 to 10.0](../upgrade-from-0.9.45.md) instead.

## What a grid is made of

A Halcyon grid is a set of small programs that talk to each other over HTTP, plus two servers you run beside them:

| Piece | What it does | Who provides it |
| --- | --- | --- |
| **MySQL 8.4** | Holds accounts, inventory, regions' contents, money | You ([guide](mysql.md)) |
| **WHIP** | Stores assets: textures, meshes, sounds, scripts' source, notecards | You ([guide](whip.md)) |
| **User server** | Logins, accounts, and the admin API | Halcyon |
| **Grid server** | The map: which region is where | Halcyon |
| **Messaging server** | Presence and instant messages between regions | Halcyon |
| **Aperture** | Sends textures and meshes to viewers; one on every machine that runs regions | Halcyon |
| **Inventory service** | The viewer's inventory requests | Halcyon |
| **Offline message service** | Keeps instant messages for residents who are offline | Halcyon |
| **Grid pages** | The splash page, terms, about, help, destinations and status pages | Halcyon |
| **Regions** | The simulator: one process per region | Halcyon |
| **Valkey or Garnet** | The shared store: admin API tokens and other state the services share | You, or the Compose project ([guide](shared-store.md)) |
| **A TLS proxy** | `https` for viewers and browsers on a public grid | Optional: Caddy in the Compose project, or your own ([guide](public-address-and-tls.md)) |
| **Prometheus and Grafana** | Metrics and dashboards | Optional ([guide](metrics.md)) |

One command, `halcyon-admin grid init`, does almost all of the setup: it creates the databases, a limited database account and the first administrator, writes the configuration of every Halcyon process with generated secrets, and can write a Docker Compose project or systemd units to run them. [setting-up-a-grid.md](../../setting-up-a-grid.md) is its full reference; these guides are the walk-through.

## Choose how to run it

| | [Docker Compose](compose.md) | [systemd](systemd.md) | [By hand](by-hand.md) |
| --- | --- | --- | --- |
| Runs from | The container images | The Linux release archive | The Linux release archive, or your own build |
| Starts, stops and restarts | Docker | systemd units that `grid init` writes | You, or your own supervisor |
| Shared store, TLS proxy and metrics | Can be added to the project by `grid init` | You run them | You run them |
| Machines | One | One | One or several |
| Choose it when | You want the most done for you, or you are new to Halcyon | You prefer packages and the journal to containers | You need a layout `grid init` does not write, such as several machines |

All three start the same programs with the same configuration. You can begin with one and move later.

> [!NOTE]
> **Linux on x86-64 is the tested platform.** The container images are also built for 64-bit ARM, but nothing has been run on ARM yet. The Windows release archive is built and unit-tested, but a grid has not yet been run on Windows, and `grid init` takes only Linux paths.

## The order of the work

1. **[Prepare MySQL 8.4](mysql.md)**: a server, and an administrative account `grid init` can use.
2. **[Set up the WHIP asset server](whip.md)**: its address and password.
3. **Decide the options** below, so that you give `grid init` the right answers the first time. Each can be added later by running it again.
4. **Run `grid init` and start the grid** with the guide for your choice: [Docker Compose](compose.md), [systemd](systemd.md) or [by hand](by-hand.md).
5. **[After the first start](after-the-first-start.md)**: log in as the administrator, check that everything works, make accounts, and take your first backups.

## The options

| Option | Choices | Guide |
| --- | --- | --- |
| Where viewers find the grid | A local address for testing; a public name or address with a port per service; or two public names behind a TLS proxy (`--tls caddy` or `--tls external`) | [Public address and TLS](public-address-and-tls.md) |
| The shared store | A Valkey in the Compose project (`--shared-store compose`), or your own Valkey or Garnet (`--shared-store HOST:PORT`) | [The shared store](shared-store.md) |
| Metrics | None, Prometheus and Grafana in the Compose project (`--metrics compose`), or your own OTLP receiver | [Metrics](metrics.md) |
| The website toolkit | None, or the community website toolkit beside the grid (`--website-schema`) | [Running with the website toolkit](website-toolkit.md) |
| Regions | How many region processes to start with, their names, ports and map location (`--regions`, `--region-base-port`, `--region-location-x`, `--region-location-y`, `--region-name-prefix`) | The run guides; more regions can be added later |
| The grid's name and money | `--grid-name`, `--grid-nick`, `--website-url`, `--currency-symbol` | [setting-up-a-grid.md](../../setting-up-a-grid.md#one-command) |

**Not covered here:** the instant-message bridge to residents' phones (`--im-bridge`) is experimental, is not in the release archive or the published images, and needs an XMPP server you run; it is described in [in-world-messaging.md](../../in-world-messaging.md) and [setting-up-a-grid.md](../../setting-up-a-grid.md#one-command). A Helm chart for Kubernetes does not exist yet.

## Ports

The ports the grid uses, so you can plan the firewall. "Public" means viewers or their browsers must reach it; everything else must be reachable only by the grid's own processes.

| Port | Process | Public? |
| --- | --- | --- |
| 8002 TCP | User server: the login | Yes (no TLS), or through the proxy (TLS) |
| 8000 TCP | Aperture: textures and meshes | Yes (no TLS), or through the proxy |
| 8004 TCP | Inventory service, viewer side | Yes (no TLS), or through the proxy |
| 8009 TCP | Grid pages | Yes (no TLS), or through the proxy |
| 9000 and up, TCP and UDP | One port per region process, both protocols (`--region-base-port`) | Yes: UDP always, TCP without TLS |
| 443 TCP | The TLS proxy, when there is one | Yes |
| 8001 TCP | Grid server | No |
| 8005 TCP | Inventory service, region side | No |
| 8006 TCP | Messaging server | No |
| 8008 TCP | Offline message service | No |
| 9701 TCP | The admin API of the user server | No: `127.0.0.1` only |
| 3306 TCP | MySQL | No |
| 32700 TCP | WHIP | No |
| 6379 TCP | Valkey or Garnet | No |
| 9090, 3000 TCP | Prometheus, Grafana | No: `127.0.0.1` only |
