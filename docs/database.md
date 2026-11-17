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
| `--init` | Create a database. |
| `--upgrade` | Bring a database made by an older version up to date: run the upgrade scripts it has not had (below). Takes the same `--type`, `--host`, `--user`, `--password` and `--schema`. Safe to repeat. |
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

## Upgrading a database

`--init` only ever creates. A database made by an earlier version is brought up to date with the same account and the same
options, `--upgrade` in place of `--init`:

```sh
./hc-database --upgrade --type core --host localhost --user root --password secret
```

The changes are scripts, one file each, in [`database/upgrades/<series>/`](../database/upgrades) (`core` for the core database,
`rdb` for a region database; the tool embeds them). They are numbered `0001`, `0002` and so on without gaps, applied in order, and
each is recorded as a row of the `schema_version` table (`series`, `version`, `name`, `applied`) when it succeeds, so it
runs once. A script usually adds (a column, a table) and checks `information_schema` first, because MySQL has no
`ADD COLUMN IF NOT EXISTS`; core 5 and region 1 are the exception: they change the character set of columns in place (see
[Character sets](#character-sets)), and no value changes. Every script checks first, so a run that stopped half way, or a database whose
`schema_version` table is missing, is repaired by running the tool again. The base dump already contains everything up to the highest script and records it, so a new database has nothing
to upgrade. `--upgrade` on a database with no tables is refused: that is what `--init` is for.

| Script | What it adds |
| --- | --- |
| `core` 1, `users-argon2id` | `users.passwordHash2 varchar(255)`, `users.passwordScheme tinyint`, `users.passwordMarker char(32)`, all nullable: the Argon2id password storage ([ADR 0021](adr/0021-argon2id-password-storage.md), [security.md](security.md)). The login server will not start on a database without them. |
| `core` 2, `offline-bucket-text` | `offlines.binaryBucket` from `varchar(45)` (or the `varchar(80)` of the website toolkit's own schema, or a hand-made `varchar(128)`) to `text NOT NULL`: an offline message's bucket is base64 text, and a group notice's is 56 characters or more, so it was refused (strict mode) or cut (otherwise). Changes no row and no other column; `osgroupnotice.BinaryBucket` was already `text`. |
| `core` 3, `bot-outfit-attachment-source` | `botattachments.source tinyint NOT NULL DEFAULT 0` (0: the object is an item of the owner's inventory, as every row so far; 1: it is rezzed from the stored asset, because it was added from a prim's inventory by `botOutfitAdd`) and `botattachments.name varchar(255) NOT NULL DEFAULT ''` (the item's name, which `botOutfitRemove` matches). Both have defaults, so no existing row changes meaning. |
| `core` 4, `adminapi-pending-revocations` | A new table, `adminapi_pending_revocations` (`userId`, `notBefore`, `recorded`): admin API token revocations that could not reach the token store when a permission changed, kept until the store answers, so a restart does not lose them ([admin-api.md](admin-api.md)). Nothing existing is touched; a grid that does not host the admin API never writes to it. A grid that does host it should run this upgrade: without the table the process still starts, but a revocation the token store cannot take is then kept in memory only (a restart loses it) and the log says so. |
| `core` 5, `utf8mb4-resident-text` | 39 columns in 20 tables that hold a resident's text change from `utf8` (three bytes a character) to `utf8mb4` with the collation `utf8mb4_unicode_520_ci`: inventory item and folder names and descriptions, group, role and notice text, offline messages, profile text, notes, picks, classifieds, events, mute names, bot outfit names, payment descriptions, estate and telehub names, object e-mail, and the two tables an external search feed fills. Types, lengths, nullability and defaults are kept (each statement restates the column's own type from `information_schema`), no value changes, and names of accounts and regions, UUIDs, hashes, URLs and keys do not change. One `ALTER TABLE` per table, so the table is copied once at most. See [Character sets](#character-sets). |
| `core` 6, `offline-messages` | The offline message service's columns on `offlines` and its rate counter ([docs/offline-messages/api.md](offline-messages/api.md), [ADR offline-messages/0001](offline-messages/adr/0001-offline-messages-service-and-storage.md)): `offlines.id bigint unsigned AUTO_INCREMENT` as the **primary key** (the table had none), added after the last column, so nothing the website toolkit's page reads by position moves; `expiresAt int unsigned NULL` (with an index), `claimId char(36) NULL`, `claimUntil int unsigned NULL` and `attempts tinyint unsigned NOT NULL DEFAULT 0`; `fromAgentName` from `varchar(36)` to `varchar(64)` (the statement restates `utf8mb4` and `utf8mb4_unicode_520_ci`: a bare `MODIFY` would put it back to three bytes); and a new table `offlinesenderrate (fromAgentId, hourBucket, attempts)`. The new text columns and the table are `utf8mb4` / `utf8mb4_unicode_520_ci` from the start. No existing row is read, rewritten or removed; the table is rebuilt once (writes wait for seconds). The toolkit's page names its fifteen columns in every statement and goes on working; rows it wrote have a null `expiresAt`. |
| `rdb` 1, `utf8mb4-resident-text` | The same for a region database: 10 columns in 4 tables (`prims` name, hover text, description, sit and touch names; `primitems` name and description; `land` name and description; `regionenvironment.llsd_text`). Run it on **every** region database with `--upgrade --type rdb --schema NAME`. |

A change to a table is therefore three things in one commit: the base dump, a new numbered script, and a row in this table.
Run it with an account that may `ALTER` tables (the administrative one, not the limited one that runs Halcyon).

## Character sets

A resident's text (the names and descriptions of items, objects, parcels, groups, roles, events, picks and the like, profile text, notes,
messages, payment descriptions) is `utf8mb4` with the collation `utf8mb4_unicode_520_ci`, so an emoji or any character outside the Basic
Multilingual Plane (four bytes) is stored whole. Until core 5 and region 1 these columns were MySQL's three-byte `utf8`: a loose `sql_mode` cut the value
at the first emoji (the session said `utf8`) or stored a question mark in its place (a session that says `utf8mb4`), and a strict one refused the write.

- **Identifiers stay three-byte** (`utf8` with `utf8_general_ci`): UUIDs, hashes, salts, URLs, enum words, and the account and region names
  (`users.username`, `users.lastname`, `regions.regionName` and their copies). The login lookup, the unique key on the two name columns and the
  rule that trailing spaces do not count depend on that collation, so an emoji in an account name or a region name is still not stored.
  `tests/Halcyon.IntegrationTests/TextColumns.tsv` classifies every character column of both schemas, and `TextColumnTests` fails by name for a column that is in
  neither list, a `text` column that is not `utf8mb4_unicode_520_ci`, an identifier that moved, an index key over 3072 bytes or a table that is not `DYNAMIC`.
- **Why `utf8mb4_unicode_520_ci`.** It keeps the old behaviour (case and accent insensitive, trailing spaces ignored) and tells two emoji apart:
  `utf8mb4_general_ci` treats every four-byte character as equal to every other, so a key made of an outfit name would hold one outfit named
  with one emoji and refuse another; MySQL 8's default `utf8mb4_0900_ai_ci` does not ignore trailing spaces and does not exist in MariaDB. It also treats
  `ss` and the sharp s, `AE` and the ligature, and a zero-width space as the old collation did not.
- **A new table, or a column an `ALTER` changes.** A new table that holds text is created `DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci`, both
  written out, never the server's default (MySQL 8's is `utf8mb4_0900_ai_ci`, and a join between two collations of one character set is error 1267). An
  `ALTER ... MODIFY` of a converted column must restate `CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci`: without them the column goes back to the table's
  default, `utf8`. Add a row to `TextColumns.tsv` for every character column.
- **Connections.** `ISimpleDB` (every service and region module that reads and writes the core and the inventory data) runs `SET NAMES utf8mb4 COLLATE
  utf8mb4_unicode_520_ci`; the region and estate stores use a plain MySqlConnector connection, which is `utf8mb4` always. No connection string needs a
  `CharSet`: MySqlConnector ignores it. `hc-database --init` creates a database as `utf8mb4` with that collation; an existing database's default is not changed.

**Upgrading.** Back the databases up first. The change is made while the grid is stopped: the new software against an unconverted database stores a question
mark in place of an emoji (a strict `sql_mode` refuses the write), and old software against a converted database reads an emoji as a question mark and writes
the question mark back if it saves that row, so convert first and run no older region afterwards.

```sh
./hc-database --upgrade --type core --host localhost --user root --password secret
./hc-database --upgrade --type rdb --schema halcyon_rdb --host localhost --user root --password secret   # every region database
```

If two stored names differ only by a character the new collation treats as equal (`Strasse` and the sharp s spelling), the `ALTER` of that table stops with MySQL's
`Duplicate entry` and the table is unchanged (the tables before it are converted); rename one and run the tool again.

*Cost (one run each on a developer machine, MySQL 8.4 in Docker, SSD; yours will differ).* Whether a table is copied depends on the column. A `varchar` whose
longest value needs a two-byte length (more than 255 bytes) at four bytes a character and one byte at three, that is `varchar(64)` to `varchar(85)`, is
rewritten: `inventoryitems.inventoryName`, `inventoryfolders.folderName` and `estate_settings.EstateName`. Reads work during the copy, writes wait, and it needs
disk for a second copy of the table: the core script took 69 seconds with 2,000,000 `inventoryitems` rows (1,127 MB with indexes), and nothing else in the core
database is large. Every other converted column keeps its storage format, so MySQL changes the definition without copying: the region script took 0.2 seconds with
300,000 `prims` (675 MB, with blobs) and 1,000,000 `primitems` (223 MB). Expect replicas to replay a copy. A grid that cannot stop for the time can run an online schema change tool
(`gh-ost`, `pt-online-schema-change`) on `inventoryitems` and then `hc-database --upgrade`, which skips what is already converted.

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
