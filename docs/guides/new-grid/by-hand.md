# Running a new grid by hand, or across several machines

Use this guide when neither [Docker Compose](compose.md) nor [systemd](systemd.md) fits: you have your own process supervisor, you want to see every step, or the grid will span more than one machine. Part of [Setting up a new grid](README.md).

There are two ways to do it. Most people want the first.

## Way 1: let `grid init` write the configuration, and run the processes yourself

Without `--emit`, `grid init` does everything except write a Compose project or units: it creates the databases, the limited account and the first administrator, and writes each process's configuration and secrets.

1. Prepare [MySQL](mysql.md) and [WHIP](whip.md), and unpack the Linux release archive (see step 1 of the [systemd guide](systemd.md#1-install-the-programs)).
2. Run `grid init` as in the other guides, with no `--emit`:

   ```sh
   ./halcyon-admin grid init \
     --database-host 127.0.0.1 --whip-host 127.0.0.1 \
     --admin-name "Grid Owner" --admin-email owner@example.org \
     --grid-name "My Grid" --grid-nick mygrid \
     --public-address grid.example.org --regions 2 \
     --shared-store 127.0.0.1:6379 \
     --output /srv/halcyon
   ```

3. Start each process with three things: its own configuration directory in `HALCYON_CONFIG_DIR`, a directory it may write to in `HALCYON_DATA_DIR`, and the variables of its own secrets file in its environment. For the user server, which also needs the admin API turned on:

   ```sh
   (set -a; . /srv/halcyon/secrets/userserver.env; set +a
    HALCYON_CONFIG_DIR=/srv/halcyon/config/userserver \
    HALCYON_DATA_DIR=/srv/halcyon/data/userserver \
    HALCYON__ADMINAPI__ENABLED=true \
    /opt/halcyon/Halcyon.UserServer -background=true)
   ```

   The summary `grid init` prints shows this command with your paths. The programs and their secrets files:

   | Process | Program | Secrets file |
   | --- | --- | --- |
   | User server | `Halcyon.UserServer` | `userserver.env` |
   | Grid server | `Halcyon.GridServer` | `gridserver.env` |
   | Messaging server | `Halcyon.MessagingServer` | `messagingserver.env` |
   | Aperture | `aperture` | `aperture.env` |
   | Inventory service | `Halcyon.InventoryServer` | `inventoryserver.env` |
   | Offline message service | `Halcyon.OfflineMessages` | `offlinemessages.env` |
   | Grid pages | `Halcyon.GridPages` | `gridpages.env` |
   | Each region | `Halcyon` | `regions.env` |

4. **Start them in this order**, each once the one before answers `GET /health/ready` on its port: the user server, the grid server, the messaging server, Aperture, the inventory service, then the regions. The offline message service and the grid pages need only the database and can start any time.

### What your supervisor should do

- **Stop** a process with `SIGTERM` and give it time: 60 seconds for a region, which saves its objects, and 30 for the others.
- **Restart** a process that exits with code **63** (the admin API's restart command) or crashes. Leave it stopped after exit code **0** (a stop you asked for) or **64** (the admin API's shutdown command). Exit code **1** is most often a start-up problem that its log's first lines name, but not always, so restart on it too, with a growing wait, and stop after many failures in a row.
- **Logs** go to standard output. Keep them.

The generated systemd units are a complete worked example of all of this; you can write them with `--emit systemd` just to read them. [setting-up-a-grid.md](../../setting-up-a-grid.md#exit-codes-and-the-units) explains each setting.

## Way 2: every step by hand

To understand what `grid init` does, or to do some of it differently, the steps are:

1. **The databases**, with `hc-database` from the archive:

   ```sh
   ./hc-database --init --if-empty --type core --host db --user root --password '...' --schema halcyon
   ./hc-database --init --if-empty --type rdb  --host db --user root --password '...' --schema halcyon_rdb
   ```

2. **The limited account**, with only `SELECT`, `INSERT`, `UPDATE` and `DELETE` on the two schemas ([database.md](../../database.md#which-account-to-use)).
3. **The configuration of each process**: start from `Halcyon.sample.toml` and the services' `*.sample.toml` files in the archive, and the three servers' XML files ([configuration.md](../../configuration.md#the-grid-servers)); one `Regions/<name>.toml` per region. Keep every password, key and token in the environment as `HALCYON__SECTION__KEY`, not in the files.
4. **The secrets**: one random grid key that every process shares, a token for each of Aperture, the inventory service, the offline message service and the grid pages, and the database password.
5. **The first administrator**: start the user server, create the account on its console (`create user Grid Owner <password> 1000 1000 owner@example.org`), then give it the administrator role: `hc-database --access-apply administrator --account "Grid Owner" --host db --user root --password '...'`.
6. **Start the processes** in the order of Way 1.

The full version, setting by setting, is [setting-up-a-grid.md](../../setting-up-a-grid.md#appendix-what-it-does-by-hand).

## Several machines

`grid init` writes a grid whose processes all meet on one machine. A grid can be spread out, but you change the addresses yourself. Run `grid init` once (Way 1) to get a correct starting configuration, then move processes and change these settings:

| What moves | What to change |
| --- | --- |
| **The user, grid and messaging servers** on a machine of their own | Give `--services-address` that machine's private address, so the regions are configured to reach them there |
| **Regions** on other machines | Copy each region's configuration directory and secrets to its machine. Set `external_host_name` in its `Regions/*.toml` to that machine's public name or address. Run an **Aperture on every machine that runs regions**, with the same token |
| **Internal routes across machines** | The servers accept calls to their internal routes only from the networks in `trustednetworks.txt` in their configuration directory (the built-in list covers `127.0.0.1`, `10.0.` and `192.168.`, among a few others). Add your private network if it is not covered |
| **MySQL, WHIP and the shared store** | Every machine must reach them. The limited database account's host part must allow each machine (`grid init` uses `%` when the database is not local) |
| **The firewall** | Open the grid's internal ports between the grid's machines only, and the public ports to everyone ([ports](README.md#ports)) |

To run more than one copy of a service behind a balancer (the inventory service, the offline message service, the grid pages, Aperture), see [scaling.md](../../scaling.md), which says which processes can be copied and what each copy shares.

## Windows

The Windows release archive is built and unit-tested, but a grid has not yet been run on Windows, and `grid init` takes only Linux paths. If you try it, follow Way 2, and note that each region must run as an administrator, or have a URL reservation for its port made once by an administrator (`netsh http add urlacl url=http://+:9000/ user=DOMAIN\user`), because it listens on every address.

**Next:** [After the first start](after-the-first-start.md).
