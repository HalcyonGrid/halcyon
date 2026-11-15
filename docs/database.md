# Creating the databases: `hc-database`

A Halcyon grid keeps its data in MySQL, in two kinds of database:

| Type | What is in it | Who connects |
| --- | --- | --- |
| `core` | users, inventory, the grid's region list, the economy | the grid servers, and every simulator (`core_connection_string`, `estate_connection_string`, `user_source`) |
| `rdb` | what a region stores: prims, terrain, parcels, region settings | the simulator that runs the region (`storage_connection_string`) |

`hc-database` creates them from the schema dumps in [`database/`](../database/), which are embedded in the
tool, so it needs nothing beside itself. It is a .NET console tool built from
[`tools/Halcyon.Database`](../tools/Halcyon.Database/): `hc-database.exe` on Windows and `hc-database` on Linux,
in the release archives (`win-x64` and `linux-x64`, self-contained: no .NET needs to be installed). It replaces
the Windows-only `hc-database.exe` of earlier releases and takes the same command line.

## Running it

From a release archive, in the directory you extracted it to:

```dos
hc-database.exe --init --type core --host localhost --user root --password secret
```

```sh
./hc-database --init --type core --host localhost --user root --password secret
```

From a source checkout, with [mise](https://mise.jdx.dev):

```sh
mise run db:init -- --init --type core --host localhost --user root --password secret
```

(There is no `mono` any more: Linux runs the tool directly.)

| Option | |
| --- | --- |
| `--init` | Create a database. The only operation. |
| `-t`, `--type` | `core`, `rdb` or `both`. `both` loads the two dumps into one schema, which is what a grid running the website toolkit wants (its queries join across them); the two tables the dumps share, `landaccesslist` and `migrations`, then come from the region dump. |
| `-h`, `--host` | The MySQL server. Required. |
| `--port` | Its port. Default 3306. |
| `-u`, `--user` | The MySQL account. Required. |
| `-p`, `--password` | Its password. Default: none. |
| `-s`, `--schema` | The database to create (`CREATE DATABASE IF NOT EXISTS`) and load. Default `halcyon` for `core` and `both`, `halcyon_rdb` for `rdb`. |
| `--if-empty` | When the schema already has tables, do nothing and exit 0 instead of refusing. For a command that runs on every start, such as the container grids' `db-init` step. |
| `-?`, `--help` | The list above. |

Every spelling hc-database.exe accepted works: `--host=db`, `--host:db`, `--host db`, `-h db`, `-hdb`, `-host db`
and `/host:db`. An option that is not in the table is an error (the old tool ignored it, so a mistyped
`--passwrod` connected with no password). The exit code is 0 for success and 1 for anything else, with the reason
on standard error: `Unable to connect to the database: ...`, `Unable to create database schema: ...`,
`Unable to load CORE schema: ...`, `Unknown database type: ...`.

Two things differ from the old tool, both on purpose:

- **It only initializes an empty database.** The dumps drop some tables before creating them and fail on others
  that exist, so loading one into a database in use destroyed part of it and then stopped. If the schema already
  has tables, `hc-database` says so and exits 1 without touching it. To start again, drop the database first
  (`DROP DATABASE halcyon;`).
- **MySQL 8's `sql_mode` is handled.** The dumps predate strict mode, and MySQL 8.4 refuses to load them under
  its default `sql_mode`. The tool clears it for its own session; neither the server's setting nor the one the
  simulator's connections use is changed.

## Which account to use

Run `hc-database` as an administrative account such as `root`. With binary logging on, which is MySQL 8's
default, only an account with the `SUPER` privilege may create the trigger in the core schema, and the tool will
tell you so (`You do not have the SUPER privilege and binary logging is enabled`) if given an account that cannot.

Run Halcyon itself as a limited account that can read and write the databases and nothing else:

```sql
CREATE USER 'halcyon'@'%' IDENTIFIED BY 'a-long-random-password';
GRANT SELECT, INSERT, UPDATE, DELETE ON `halcyon`.* TO 'halcyon'@'%';
GRANT SELECT, INSERT, UPDATE, DELETE ON `halcyon_rdb`.* TO 'halcyon'@'%';
-- Only for a grid that runs the website toolkit, which uses a database of its own:
-- GRANT SELECT, INSERT, UPDATE, DELETE ON `website`.* TO 'halcyon'@'%';
FLUSH PRIVILEGES;
```

Use the names of the schemas you created, and `'localhost'` or the simulators' address in place of `'%'` where
the database server's firewall does not already limit who can reach it. These are the grants the website
toolkit's setup guide lists; `HalcyonDatabaseToolTests` creates a user with exactly them and checks it can read and
write a database an administrator initialized.

## Where the schema lives

[`database/halcyon-core-base.sql`](../database/halcyon-core-base.sql) and
[`database/halcyon-rdb-base.sql`](../database/halcyon-rdb-base.sql) are the single source: the tool embeds them at
build time, the integration tests load their databases from them through the tool's own code
(`tests/Halcyon.IntegrationTests/HalcyonDatabase.cs`), and the release archives carry the directory for anyone who
prefers to load them with the `mysql` client (which, unlike the tool, needs `sql_mode` cleared by hand on MySQL 8.4).
Changing a table is a migration, not an edit: AGENTS.md, rule 5, and the schema canary in
[compatibility.md](compatibility.md).
