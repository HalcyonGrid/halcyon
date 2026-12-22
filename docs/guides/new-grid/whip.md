# Setting up the WHIP asset server

Every asset of a grid (each texture, mesh, sound, animation, notecard and script's text) is stored in a **WHIP** server. Halcyon does not install or run it: you run one, and give `grid init` its address and password. Part of [Setting up a new grid](README.md).

WHIP is [HalcyonGrid/whip-server](https://github.com/HalcyonGrid/whip-server), a small C++ server. There are no published binaries or packages, so you build it from source. The recipe below is the one Halcyon's own test grid and integration tests use, so it is the one known to work with Halcyon 10.

## 1. Build it

The simplest way is a container image, built from the Dockerfile in Halcyon's repository. Check out the Halcyon release you are installing, then:

```sh
docker build -t halcyon-whip tests/Chattel.IntegrationTests/Whip
```

The [Dockerfile](../../../tests/Chattel.IntegrationTests/Whip/Dockerfile) downloads a pinned version of the WHIP source, builds it on Ubuntu 20.04 with the distribution's Boost and SQLite, and puts the server in `/server`. It is short; read it before you build.

To build on a machine instead of in a container, follow the same steps the Dockerfile runs: install `cmake`, `g++`, `make`, `libboost-all-dev` and `libsqlite3-dev`, download the same source, make the same two edits to `CMakeLists.txt` (they replace a dependency manager that no longer works with the distribution's packages), and build with `cmake`. The result is one executable, `whip`.

> [!NOTE]
> The recipe uses Ubuntu 20.04, which no longer receives standard security updates. Newer distributions have not been tried. Keep WHIP on the grid's private network, where only the grid's own processes can reach it.

## 2. Configure it

WHIP reads `whip.cfg` from its working directory:

```ini
port=32700
password=a-long-random-password
cache_enabled=0
cache_size=0
disk_storage_backend=VFS
disk_storage_root=/server/assets
debug=0
is_writable=1
intramesh_peers=none
```

- **`password`**: the grid's processes send it with every request. `grid init` writes it into a `whip://` address, so use only letters, digits and `. _ ~ + = ! * -`, at most 128 characters; it refuses `@`, `/`, `:`, `?`, `#` and `%`. Generate one with `openssl rand -hex 24`.
- **`disk_storage_root`**: where the assets are kept. This directory **is your grid's content**: put it on storage you back up.
- **`cache_enabled` and `cache_size`**: an in-memory cache, useful on a machine with memory to spare.
- **`intramesh_peers`**: other WHIP servers, for a grid that spreads its assets over several. One server is enough to start; [scaling.md](../../scaling.md) describes how Halcyon uses replicas.

## 3. Run it

As a container, with your own configuration and a volume for the assets:

```sh
docker run -d --name halcyon-whip --restart unless-stopped \
  -v /srv/whip/whip.cfg:/server/whip.cfg:ro \
  -v /srv/whip/assets:/server/assets \
  -p 10.0.0.5:32700:32700 \
  halcyon-whip
```

Or as a service on the machine: run `whip` from the directory that holds `whip.cfg`, under systemd or your own supervisor, as an account of its own that can write `disk_storage_root`.

WHIP speaks its own protocol, not HTTP, so there is no health page; to check that it is up, see that the port accepts a connection (`nc -z 10.0.0.5 32700`).

**Who must reach it:** the grid's regions, Aperture and its other processes, on port 32700. Nobody else: the password is all that protects it. With Docker Compose, as with MySQL, the containers cannot reach the host's `127.0.0.1`, so publish it on an address of the machine they can reach.

## 4. What `grid init` needs from it

| Answer | Option | Example |
| --- | --- | --- |
| Its address, as the grid's processes reach it | `--whip-host` | `10.0.0.5` |
| Its port | `--whip-port` | `32700` (the default) |
| Its password | `HALCYON_INIT_WHIP_PASSWORD` in the environment | |

`grid init` keeps the password in the grid's secret files, because the processes need it.

## Backups

Back up `disk_storage_root` on a schedule, and keep the copies off the machine. Stop WHIP, or copy from a file-system snapshot, so that no file is copied half-written. A grid restored from a database backup but without its assets shows grey textures and empty notecards; the two backups go together.

**Next:** decide the [options](README.md#the-options), then run `grid init` with [Docker Compose](compose.md), [systemd](systemd.md) or [by hand](by-hand.md).
