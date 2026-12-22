# Moving a grid's database from MySQL 5.6 to MySQL 8.4

Halcyon 10 runs on **MySQL 8.4** and on nothing older. Most grids that ran Halcyon 0.9.45 kept their data on MySQL 5.6 (some on 5.5 or 5.7), so moving the data to MySQL 8.4 is usually the first job of the [upgrade to 10.0](upgrade-from-0.9.45.md). This page is general advice for that move. It is not Halcyon-specific except where it says so, and your MySQL vendor's documentation is the authority on the server itself.

> [!IMPORTANT]
> Do this **in the same outage as the Halcyon upgrade**, with the whole grid stopped. Halcyon 0.9.45 was never tested against MySQL 8.4, and Halcyon 10 refuses anything older, so there is no point at which one server suits both. Leave the old 5.6 server exactly as it is until the new grid has run for a while: it is your rollback.

## Choose a route

There are two ways to get from 5.6 to 8.4. For a Halcyon grid the first is almost always the right one.

| | Dump and load into a new 8.4 server (recommended) | Upgrade the server in place |
| --- | --- | --- |
| What you do | Dump the grid's schemas from 5.6, install a fresh MySQL 8.4, load the dump | Step the same data directory through every release series: 5.6 to 5.7, 5.7 to 8.0, 8.0 to 8.4 |
| Rollback | The old server is untouched | Restore from backup |
| Time | One dump and one load | Three upgrades, each with its own checks |
| Carries over | Only the schemas you dump | Everything, including accounts and settings, good and bad |
| When to choose it | Nearly always | The server holds many other databases and must keep its address and accounts, or the data is too large to dump and reload in your window |

MySQL supports an in-place upgrade only **one release series at a time**: 5.6 cannot jump to 8.0 or 8.4. A dump of the grid's own schemas, loaded into a new server, sidesteps that, because it carries tables and rows and none of the old server's system tables. It is also the route the Halcyon team tested: real dumps made on 5.x servers were loaded into MySQL 8.4 and upgraded with `hc-database`.

## Route 1: dump and load (recommended)

### 1. Set up the new MySQL 8.4 server

Install MySQL 8.4 (an LTS release) from your distribution, from MySQL's own packages, or as the official `mysql:8.4` container image. Before you start it for the first time, decide two settings, because one of them can never be changed later:

```ini
[mysqld]
# The setting Halcyon is tested with: the Compose test grid and the integration tests run MySQL this way.
sql_mode = ""

# Only if you want table names compared without regard to case (see "Table names and letter case" below).
# MySQL fixes this when the data directory is created: it cannot be changed afterwards.
# lower_case_table_names = 1
```

For the container image, pass the same as arguments: `docker run ... mysql:8.4 --sql-mode=`.

Size `innodb_buffer_pool_size` for the machine (MySQL's default of 128 MB is small for a grid's inventory tables), and give the data directory room for **at least three times** the size of your dump: the loaded data, plus a second copy of the largest table while `hc-database` changes its character set.

> [!NOTE]
> MariaDB is not a substitute. Halcyon refuses to create or upgrade a database on a server that says it is MariaDB. If your grid is on MariaDB today, move it to MySQL 8.4 the same way; a MariaDB dump may need edits this page does not cover.

### 2. Stop the grid and the website

Stop every Halcyon process and anything else that writes to the grid's databases (a website toolkit, cron jobs). A dump taken while regions are saving is not a consistent copy.

### 3. Dump the grid's schemas from the old server

Run the **5.6 server's own** `mysqldump` (the one installed beside it), as an account that can read everything, and name each of the grid's schemas: the core database, every region database, and the website toolkit's if it has one.

```sh
mysqldump --host=old-db.example.org --user=root --password \
  --single-transaction --routines --triggers --events \
  --hex-blob --default-character-set=utf8mb4 \
  --databases halcyon halcyon_rdb > grid-5.6.sql
```

- `--databases` writes the `CREATE DATABASE` and `USE` lines, so the load recreates each schema under its own name.
- `--triggers` matters: the core schema has a trigger that keeps money totals.
- `--hex-blob` writes prims, terrain and other binary columns as hexadecimal, so nothing in the file can be mangled by a character set.
- `--default-character-set=utf8mb4` reads text out without loss, whatever the columns hold.
- **Do not dump the `mysql` system schema** (or use `--all-databases`). An 8.4 server must not be given 5.6's system tables. Recreate accounts by hand (step 6).
- If the old server uses GTIDs, add `--set-gtid-purged=OFF`.

Keep the dump, compressed, beside your other backups. It is the copy of the grid you can return to.

### 4. Fix what 8.4 refuses in an old dump

Two things in dumps from 5.x servers are known to stop a load into 8.4:

- **`ROW_FORMAT=FIXED`.** Tables first made on MySQL 5.1 or 5.5 often carry this on an InnoDB table (the grid's `regions` table is the usual one), and MySQL 5.7 and later refuse it. Remove it from the dump:

  ```sh
  sed -i 's/ ROW_FORMAT=FIXED//' grid-5.6.sql
  ```

- **`DEFINER` clauses.** Triggers, views and routines in the dump name the account that made them, for example `` DEFINER=`root`@`localhost` ``. Loading as `root` on the new server works. Loading as another account fails unless that account exists on the new server or you have the privilege to name another definer; edit the clause to an account that exists, or load as `root`.

### 5. Load the dump into the new server

```sh
mysql --host=new-db.example.org --user=root --password < grid-5.6.sql
```

The dump sets its own `sql_mode` for the load, so old default values such as zero dates load even on a strict server. Watch for errors; the client stops at the first one, and it is safe to drop the half-loaded schemas and load again once you have fixed the cause.

With binary logging on (MySQL 8.4's default), creating a trigger needs the `SUPER` privilege, or the server setting `log_bin_trust_function_creators = 1`. `root` has `SUPER`. On a managed database service where no account has it, the provider's way to set `log_bin_trust_function_creators` is the usual answer, and the same applies when `hc-database` replaces that trigger during the Halcyon upgrade.

Check that every table arrived: `SELECT table_schema, COUNT(*) FROM information_schema.tables WHERE table_schema IN ('halcyon', 'halcyon_rdb') GROUP BY table_schema;` on both servers should give the same counts, and so should `SELECT COUNT(*)` of the big tables (`prims`, `primitems`, `inventoryitems`, `inventoryfolders`, `users`).

### 6. Recreate the accounts

MySQL 8.4 authenticates new accounts with `caching_sha2_password`, and its older `mysql_native_password` plugin is **off by default**. Create the account Halcyon runs as again, with the grants it needs and nothing more:

```sql
CREATE USER 'halcyon'@'10.0.0.%' IDENTIFIED BY 'a-long-random-password';
GRANT SELECT, INSERT, UPDATE, DELETE ON `halcyon`.* TO 'halcyon'@'10.0.0.%';
GRANT SELECT, INSERT, UPDATE, DELETE ON `halcyon\_rdb`.* TO 'halcyon'@'10.0.0.%';
```

Use your schema names (an underscore in a `GRANT` is a wildcard, so escape it as `\_`) and the address your grid's processes connect from in place of `10.0.0.%`. This is the same limited account [database.md](../database.md#which-account-to-use) describes; Halcyon 10 runs as it and needs nothing else. The administrative account that runs `hc-database` is a different one: `root`, or an account with every privilege on the grid's schemas (the upgrade creates tables, views and a trigger).

**Halcyon 10 connects with `caching_sha2_password`** with no further settings. **A website toolkit or other PHP tool** needs a PHP whose MySQL driver supports it; a current PHP does. If the website cannot log in after the move (an error about an unknown authentication method), either upgrade PHP, or start MySQL 8.4 with `mysql_native_password=ON` and create **that one account** with `IDENTIFIED WITH mysql_native_password BY '...'`. Do not move Halcyon's own account to the old plugin.

### 7. Point everything at the new server

Change the host in every connection string (the regions' `Halcyon.ini` or `Halcyon.toml`, the grid servers' `*_Config.xml` files, Aperture's configuration if it names a database, the website), then carry on with the [upgrade guide](upgrade-from-0.9.45.md#5-upgrade-the-databases): the next step is `hc-database --upgrade`.

## Table names and letter case

A grid whose MySQL ran on **Windows** has its table names in lower case (`loginhistory` instead of `LoginHistory`), because Windows MySQL stores them that way by default. A MySQL on **Linux** compares table names with their case by default, so to it `loginhistory` and `LoginHistory` are different tables, and Halcyon's upgrade scripts would not find five of them.

You do not need to find these yourself: `hc-database --upgrade` checks before it changes anything, names each table, and prints the one `RENAME TABLE` statement that fixes them ([database.md](../database.md#table-names-and-letter-case)). Run that statement and run the upgrade again. The other way is to create the Linux server's data directory with `lower_case_table_names = 1` (step 1), which must be decided before the server's first start. A Windows MySQL 8.4 already compares without case, and the check does not apply.

## Route 2: upgrade the server in place

Choose this only if the server must keep its identity. Each step is a full MySQL upgrade, so read the vendor's upgrade notes for each series before you start, and take a full backup (a dump, and a copy of the stopped data directory) before each step.

1. **5.6 to 5.7.** Install 5.7 over the same data directory, start it, and run `mysql_upgrade`. Fix anything it reports.
2. **5.7 to 8.0.** Run MySQL Shell's upgrade checker against the 5.7 server first (in `mysqlsh`: `util.checkForServerUpgrade('root@localhost:3306')`) and fix every error it lists; the old `ROW_FORMAT=FIXED` tables and zero-date defaults are typical. Then install 8.0. From 8.0.16 the server upgrades its own data dictionary and system tables at start-up; there is no `mysql_upgrade` step.
3. **8.0 to 8.4.** Run the upgrade checker again against 8.0, then install 8.4.

After the last step, set `sql_mode` as in step 1 of Route 1, and recreate or check the grid's account: an account carried over keeps `mysql_native_password`, which 8.4 has off, so it can no longer log in until you either turn the plugin on or re-create the account with a new password (`ALTER USER 'halcyon'@'...' IDENTIFIED WITH caching_sha2_password BY '...';`).

**Row formats carried forward.** A table made by MySQL 5.5 or 5.6 and carried through in place can keep the old `COMPACT` row format, and Halcyon's character-set upgrade then stops with `Specified key was too long; max key length is 767 bytes`. The fix is `ALTER TABLE botappearance ROW_FORMAT=DYNAMIC;` (and the same for `botattachments` and `osgroup`), then running the upgrade again ([database.md](../database.md#upgrading-and-what-happens-when-software-and-database-do-not-match)). A dump and load does not have this problem, because the new server makes every table `DYNAMIC`.

## After the move

- Keep the 5.6 server and the dump until the 10.0 grid has run long enough that you would not go back. Going back means the old server and the old Halcyon together, and losing what was written since ([rollback](upgrade-from-0.9.45.md#if-something-goes-wrong)).
- Back up the new server from the start: `mysqldump --single-transaction --routines --triggers --hex-blob --databases ...` on a schedule, or your provider's snapshots.
