# Preparing MySQL 8.4 for a new grid

Halcyon keeps its data in **MySQL 8.4**. It does not install or run the database for you: you provide a server, and `halcyon-admin grid init` creates the grid's schemas and accounts in it. This page gets that server ready. Part of [Setting up a new grid](README.md).

> [!NOTE]
> Use MySQL 8.4, not MariaDB and not an older MySQL. Halcyon refuses to create or upgrade its databases on MariaDB.

## 1. Install the server

Any of these is fine; pick what you already know how to look after:

- **Your distribution's package**, if it offers MySQL 8.4, or **MySQL's own repository** for your distribution.
- **The official container image**, `mysql:8.4`.
- **A managed MySQL 8.4** from a cloud provider.

On a dedicated machine, or on the grid's own machine, give it room: the grid's inventory and region tables grow with every resident and every object, and an upgrade can need space for a second copy of the largest table.

## 2. Configure it

Two settings matter to Halcyon:

```ini
[mysqld]
# The setting Halcyon is tested with: its test grid and integration tests run MySQL this way.
sql_mode = ""

# Where the server listens: this machine, and an address the grid's processes can reach and the internet cannot (see step 3).
bind-address = 127.0.0.1,10.0.0.5
```

Also set `innodb_buffer_pool_size` for the machine's memory: MySQL's default of 128 MB is small for a grid.

For the container image, the same settings are arguments, and the data must be in a volume:

```sh
docker run -d --name halcyon-mysql --restart unless-stopped \
  -e MYSQL_ROOT_PASSWORD='a-long-root-password' \
  -v halcyon-mysql-data:/var/lib/mysql \
  -p 127.0.0.1:3306:3306 -p 10.0.0.5:3306:3306 \
  mysql:8.4 --sql-mode=
```

## 3. Decide where the grid reaches it from

`grid init` needs two addresses for the database, and they are often different:

| Who connects | Option | Example |
| --- | --- | --- |
| `grid init` itself, run on your machine | `--database-host`, `--database-port` | `127.0.0.1`, when MySQL is on the same machine |
| The grid's processes | `--services-database-host`, `--services-database-port` | `10.0.0.5` |

**With Docker Compose, the containers cannot reach the host's `127.0.0.1`.** If MySQL runs on the same machine as the Compose project, make it listen on an address of the machine that the containers can reach, such as its private network address, and give that address as `--services-database-host`. Keep port 3306 closed to the internet with a firewall either way.

When the database is not on `127.0.0.1`, `grid init` makes every connection use TLS (`SslMode=Required`); MySQL 8.4 creates its own certificate at first start, so nothing more is needed. `--database-tls` changes this if you must.

## 4. Have an administrative account ready

`grid init` connects once as an administrator to create the two schemas, load them, create the limited account the grid runs as, and make the first Halcyon administrator. **`root` is the simplest.** Another account needs every privilege on the schemas it will create and the right to create accounts and grant (`CREATE USER` and `GRANT OPTION`).

With binary logging on, which is MySQL 8.4's default, creating the core schema's trigger needs the `SUPER` privilege. `root` has it. On a managed service where no account has `SUPER`, set the server parameter `log_bin_trust_function_creators = 1` with your provider.

You give the administrator's password to `grid init` in the environment, never on the command line:

```sh
export HALCYON_INIT_DATABASE_ADMIN_PASSWORD='a-long-root-password'
```

It is used for that one run and **stored nowhere**. Keep it safe yourself: you need it again for every database upgrade.

## What `grid init` will create

You do not need to create any of this by hand; it is here so you know what to expect in the server afterwards.

- Two schemas: **`halcyon`** (the core: accounts, inventory, groups, money, the region list) and **`halcyon_rdb`** (what the regions store: objects, terrain, parcels). `--schema` and `--rdb-schema` change the names.
- A **limited account**, `halcyon` by default, with `SELECT`, `INSERT`, `UPDATE` and `DELETE` on those schemas and nothing else. Every Halcyon process connects as it. Its password is generated and written to the grid's secret files.
- The first **Halcyon administrator**, a row in the `users` table with full access to the admin API.

How to do the same by hand is in [setting-up-a-grid.md](../../setting-up-a-grid.md#appendix-what-it-does-by-hand) and [database.md](../../database.md).

## Backups

Start backing the database up from the first day. A logical dump of both schemas is the simplest:

```sh
mysqldump --single-transaction --routines --triggers --hex-blob --databases halcyon halcyon_rdb | gzip > halcyon-$(date +%F).sql.gz
```

Run it on a schedule and keep copies off the machine. The assets in [WHIP](whip.md) are the other half of the grid and need their own backups.

**Next:** [Set up the WHIP asset server](whip.md).
