# Running a new grid with systemd

This guide runs a whole grid on one Linux machine from the release archive, with a systemd unit for each process that `halcyon-admin grid init` writes for you. Part of [Setting up a new grid](README.md).

## What you need

- A **Linux machine** (x86-64) with **systemd 254 or later** (an older one works, but restarts a failing process every 10 seconds instead of backing off).
- **[MySQL 8.4](mysql.md)** and its administrator's password.
- **[A WHIP server](whip.md)**, its address and its password.
- **[A Valkey or Garnet server](shared-store.md)** for the shared store, and its password. With systemd you run it yourself.
- Your choices from [the options](README.md#the-options). The Compose-only choices (`--shared-store compose`, `--metrics compose`, `--tls caddy`) are not available here; use your own Valkey, your own OTLP receiver, and `--tls external` with your own proxy.

## 1. Install the programs

Download the Linux archive of the release you want from the [releases page](https://github.com/HalcyonGrid/halcyon/releases), check it, and unpack it into `/opt` (it unpacks into a `halcyon` folder):

```sh
curl -LO https://github.com/HalcyonGrid/halcyon/releases/download/v10.0.2/halcyon-10.0.2-linux-x64.tar.gz
curl -LO https://github.com/HalcyonGrid/halcyon/releases/download/v10.0.2/SHA256SUMS
sha256sum --ignore-missing -c SHA256SUMS
sudo tar xzf halcyon-10.0.2-linux-x64.tar.gz -C /opt
```

Every program is self-contained: no .NET or other runtime needs installing. `/opt/halcyon` is the default `--install-dir`; if you put it elsewhere, say so to `grid init`.

Create the account the processes run as, with no login and no home:

```sh
sudo useradd --system --no-create-home --shell /usr/sbin/nologin halcyon
```

## 2. Give it the passwords

```sh
export HALCYON_INIT_DATABASE_ADMIN_PASSWORD='...'   # MySQL's administrator; used once, stored nowhere
export HALCYON_INIT_ADMIN_PASSWORD='...'            # the grid's first administrator, 8 to 128 characters; only its hash is stored
export HALCYON_INIT_WHIP_PASSWORD='...'             # WHIP's; kept in the grid's secret files
export HALCYON_INIT_SHARED_STORE_PASSWORD='...'     # your Valkey's or Garnet's password
```

Leave any of them out and `grid init` asks for it at the terminal, without echo.

## 3. Run `grid init`

```sh
/opt/halcyon/halcyon-admin grid init \
  --database-host 127.0.0.1 \
  --whip-host 127.0.0.1 \
  --admin-name "Grid Owner" --admin-email owner@example.org \
  --grid-name "My Grid" --grid-nick mygrid \
  --public-address grid.example.org \
  --regions 2 --region-location-x 1000 --region-location-y 1000 \
  --shared-store 127.0.0.1:6379 \
  --emit systemd --output /srv/halcyon
```

Change the parts that are yours: the addresses of MySQL, WHIP and the shared store as this machine reaches them, the administrator's name, the public address viewers use (see [Public address and TLS](public-address-and-tls.md)), and how many regions to start with. With systemd, `--output` must be an absolute path. `--install-dir` and `--service-user` default to `/opt/halcyon` and `halcyon`. Add `--metrics <OTLP URL>` to send metrics to your own receiver ([guide](metrics.md)), or `--website-schema` for the website toolkit ([guide](website-toolkit.md)).

`grid init` checks everything before it writes anything, creates the databases and the first administrator, writes the configuration and the units, and prints a summary with the exact commands that go on. Read its warnings. It is safe to run again.

What it wrote:

```text
/srv/halcyon/
  config/<process>/                  each process's configuration
  secrets/                           mode 0700: secrets.env (every secret) and one file per process
  systemd/halcyon-<process>.service  one unit per process
  systemd/halcyon.target             starts and stops them all
```

## 4. Install the units and start the grid

The summary prints these commands with your paths; they are:

```sh
sudo install -d -o halcyon /srv/halcyon/data/userserver /srv/halcyon/data/gridserver ...   # the summary lists every process
sudo cp /srv/halcyon/systemd/*.service /srv/halcyon/systemd/halcyon.target /etc/systemd/system/
sudo systemctl daemon-reload
sudo systemctl enable --now halcyon.target
```

`enable` makes the grid start at boot; leave it out to start it by hand. Each process may write only to its own `data/<process>` directory; the `halcyon` account must also be able to read `/srv/halcyon/config`. The secret files are read by systemd as root and handed to each process in its environment.

Check it:

```sh
systemctl list-units 'halcyon-*'
journalctl -u halcyon-userserver -f
```

Then open the firewall for the public ports: the login (8002), Aperture (8000), the inventory service (8004), the grid pages (8009) and each region's port, TCP and UDP (9000, 9001, ...). With `--tls external`, your proxy takes the TCP ports instead ([guide](public-address-and-tls.md)).

**Next:** [After the first start](after-the-first-start.md): log in as the administrator, connect a viewer, and check the grid.

## Running it from day to day

| Task | Command |
| --- | --- |
| The whole grid | `sudo systemctl start halcyon.target`, `stop`, `restart` |
| One process | `sudo systemctl restart halcyon-region-9000` |
| A process's log | `journalctl -u halcyon-region-9000` (the processes log to the journal, not to files) |
| A process that failed too often | fix the cause the journal names, then `sudo systemctl reset-failed halcyon-region-9000` and start it |

A unit restarts its process after a crash or the admin API's restart command, and leaves it stopped after `systemctl stop` or the shutdown command. A region gets 60 seconds to save its objects when it stops.

**Keep each region's `data` directory.** It holds the region's scripts' saved states and compiled programs. Back it up with the database.

**Adding regions.** Run `grid init` again with the same answers, a larger `--regions` and `--force`, then repeat step 4 (the new data directories, copying the units, `daemon-reload`) and start the new units.

**Moving to a new release.** Stop the grid, move the old programs aside (`sudo mv /opt/halcyon /opt/halcyon-10.0.1`), unpack the new archive into `/opt` as in step 1, and start the grid. Nothing the grid writes is in `/opt/halcyon`, so nothing is lost, and the old folder is your way back. A minor release also has a database step that comes first; follow its release notes and [upgrading.md](../../upgrading.md).

## How the units are locked down

Each unit runs its process as the `halcyon` account with the file system read-only except for its own data directory, no access to home directories, devices or kernel settings, and no capabilities. The full list, and why each restart setting is what it is, is in [setting-up-a-grid.md](../../setting-up-a-grid.md#what-the-units-let-a-process-do).
