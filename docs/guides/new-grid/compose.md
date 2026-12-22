# Running a new grid with Docker Compose

This guide runs a whole grid on one Linux machine from Halcyon's container images, with a Docker Compose project that `halcyon-admin grid init` writes for you. Part of [Setting up a new grid](README.md).

## What you need

- A **Linux machine** (x86-64) with **Docker Engine and the Compose plugin** (`docker compose version` answers).
- **[MySQL 8.4](mysql.md)** listening on an address the containers can reach (not `127.0.0.1`), and its administrator's password.
- **[A WHIP server](whip.md)**, its address and its password.
- Your choices from [the options](README.md#the-options): at least the public address, and the shared store.

## 1. Get `halcyon-admin`

`grid init` is a command of `halcyon-admin`, which is in the release archive. Download the Linux archive of the release you want from the [releases page](https://github.com/HalcyonGrid/halcyon/releases), check it, and unpack it:

```sh
curl -LO https://github.com/HalcyonGrid/halcyon/releases/download/v10.0.2/halcyon-10.0.2-linux-x64.tar.gz
curl -LO https://github.com/HalcyonGrid/halcyon/releases/download/v10.0.2/SHA256SUMS
sha256sum --ignore-missing -c SHA256SUMS
tar xzf halcyon-10.0.2-linux-x64.tar.gz
cd halcyon
```

Use the same version for the tool and the images: a release build of `halcyon-admin` writes its own version into the Compose project as the image tag. The archive's programs are self-contained, so nothing else needs installing.

## 2. Give it the passwords

The passwords go in the environment (or in files, with `--NAME-file`), never on the command line:

```sh
export HALCYON_INIT_DATABASE_ADMIN_PASSWORD='...'   # MySQL's administrator; used once, stored nowhere
export HALCYON_INIT_ADMIN_PASSWORD='...'            # the grid's first administrator, 8 to 128 characters; only its hash is stored
export HALCYON_INIT_WHIP_PASSWORD='...'             # WHIP's; kept in the grid's secret files
```

Leave any of them out and `grid init` asks for it at the terminal, without echo.

## 3. Run `grid init`

A grid that viewers reach at a public name, with one port per service, two regions, and a Valkey in the project for the shared store:

```sh
./halcyon-admin grid init \
  --database-host 127.0.0.1 --services-database-host 10.0.0.5 \
  --whip-host 10.0.0.5 \
  --admin-name "Grid Owner" --admin-email owner@example.org \
  --grid-name "My Grid" --grid-nick mygrid \
  --public-address grid.example.org \
  --regions 2 --region-location-x 1000 --region-location-y 1000 \
  --shared-store compose \
  --emit compose --output /srv/halcyon
```

Change the parts that are yours:

| Option | What to give |
| --- | --- |
| `--database-host` | Where **this command** reaches MySQL |
| `--services-database-host` | Where **the containers** reach MySQL: required with Compose, and never `127.0.0.1` |
| `--whip-host` | Where the containers reach WHIP |
| `--admin-name` | The first administrator's avatar name, "First Last" |
| `--public-address` | The name or address viewers use. `127.0.0.1` for a grid only this machine can use; a DNS name or public address otherwise. For `https`, see [Public address and TLS](public-address-and-tls.md). |
| `--regions` | How many region processes to start with; each takes the next port from 9000 |
| `--shared-store` | `compose` for a Valkey in the project, or `HOST:PORT` of your own ([guide](shared-store.md)) |
| `--output` | Where the project goes; it will hold the grid's secrets |

Add `--metrics compose` for Prometheus and Grafana ([guide](metrics.md)), or `--website-schema` for the website toolkit ([guide](website-toolkit.md)). `./halcyon-admin grid init --help` lists every option, and `--dry-run` shows what it would do without touching the database or writing anything.

`grid init` checks everything before it writes anything, so a wrong password or a missing answer ends the run with nothing changed. Then it creates the databases and the limited account, makes the first administrator, writes the project, and prints a summary: what it did, the secrets it made (by name, never by value), any warnings, and the exact commands to go on with. **Read the warnings.** One you will usually see says the limited database account accepts connections from any host (`%`), because containers connect from Docker's network: make sure MySQL's port is closed to everything but the grid.

Running it again with the same answers changes nothing; it is safe to repeat after fixing a problem.

## 4. Look at what it wrote

```text
/srv/halcyon/
  compose.yaml           every process, the Valkey, and the proxy or metrics if you asked for them
  .env                   the image tag and the published ports; nothing secret
  config/<process>/      each process's configuration, mounted read-only at /config
  secrets/               mode 0700: secrets.env (every secret) and one file per process
```

Every process gets only its own secrets file. Keep `secrets/` private and back it up: it holds the grid key, the database password and the tokens the processes share, and a grid cannot be rebuilt around a new grid key without editing every process.

## 5. Start the grid

```sh
cd /srv/halcyon
docker compose up --detach --wait
```

Docker pulls the images and starts every process in order; the command returns when every one of them reports healthy. The first start is the slowest, because of the downloads.

Then open the firewall for the public ports, which `.env` lists: the login (8002), Aperture (8000), the inventory service (8004), the grid pages (8009) and each region's port, TCP and UDP (9000, 9001, ...). The admin API (9701) is published on `127.0.0.1` only. If the public address is `127.0.0.1`, nothing is published beyond this machine.

**Next:** [After the first start](after-the-first-start.md): log in as the administrator, connect a viewer, and check the grid.

## Running it from day to day

| Task | Command (in the project's directory) |
| --- | --- |
| See what is running and healthy | `docker compose ps` |
| Follow a process's log | `docker compose logs -f userserver` (or `region-9000`, ...) |
| Restart one region | `docker compose restart region-9000` |
| Stop the grid | `docker compose down` |
| Start it again | `docker compose up --detach --wait` |

`docker compose down` keeps the data. **Never add `-v`**: each region's volume (`region-9000-data` and so on) holds its scripts' saved states and compiled programs, and the Valkey volume holds the admin API's tokens. A region container is stopped with a 60-second grace period so it can save its objects.

**Adding regions.** Run `grid init` again with the same answers, a larger `--regions` and `--force`. It keeps every secret, writes the new region processes, replaces the files that changed (keeping each old one as `NAME.bak`), and leaves the databases alone. Then run `docker compose up --detach --wait`.

**Moving to a new release.** A patch release (10.0.1 to 10.0.2) only needs the new image tag: set `HALCYON_TAG` in `.env`, then `docker compose pull` and `docker compose up --detach --wait`. A minor release also has a database step that comes first; follow its release notes and [upgrading.md](../../upgrading.md).

## If something does not start

- `docker compose up --wait` names the service that did not become healthy. Its log says why in its first lines: `docker compose logs region-9000`.
- **Cannot connect to MySQL or WHIP:** the address in `--services-database-host` or `--whip-host` must be reachable from inside a container, and the firewall must let Docker's networks in.
- **A region keeps restarting:** its log's fatal line names the setting or the command that fixes it.
- More in [containers.md](../../containers.md) and [setting-up-a-grid.md](../../setting-up-a-grid.md).
