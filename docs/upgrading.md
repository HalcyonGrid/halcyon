# Upgrading

What an operator does, and what they will notice, when they move a grid to a newer Halcyon. Each deliberate change to something an operator, or the tooling an
operator runs, can see adds an item here in the same commit as the change ([compatibility.md](compatibility.md) is the list of what that tooling depends on; the
release notes name each item). The page starts with the guide from 0.9.45 to 10.0.0 and the changes a script sees, then the items of each release, newest first inside it. This page started with the notecard item below; changes made before it are in
[compatibility.md](compatibility.md) and [configuration-migration.md](configuration-migration.md) until they are moved here.

## What a version number promises

A Halcyon version is `major.minor.patch` and nothing else (no revision, no date). It is what a script reads with `llGetEnv("sim_version")`, what a viewer is told, and what a process reports.

- **Major (`10.0.0` to `11.0.0`): the operator has to act.** A data migration that cannot be rolled back, a setting, route or column renamed or removed, or processes of two versions that cannot run in one grid. Moving to a new major means stopping the grid, upgrading every process and the databases, and starting it again. 10.0 is one: a grid of the old `0.9.x` line stops, upgrades every process and the databases, and starts. A region and a grid server of different majors refuse each other (below).
- **Minor (`10.0.0` to `10.1.0`): features, and database upgrades that only add and are safe on a live grid.** A grid upgrades to the next minor **while it runs**, in this order ([ADR 0047](adr/0047-rolling-upgrades-within-a-major.md)): the databases first (`hc-database --upgrade` once on the core database and on every region database, while the previous minor's processes keep running on them); then the grid services one copy at a time (the user server, grid server, messaging server, inventory service, Aperture, the offline message service and the grid pages: each is stopped by SIGTERM, which drains it, replaced, and the next is touched only when the replaced one answers `/health/ready`; a service run as one copy has a gap the length of its restart, a service run as two or more has none); then the regions, each restarted on the new minor or moved to a process already on it (a region is restarted, never migrated, and its residents lose it while it restarts). **Rolling back one minor works on the newer schema**, because a minor only adds: put the code back in the reverse order and leave the databases. What a mixed window may lose is listed in each minor's release notes (an older region saves an object without a feature it does not know). What it does not promise: a step of more than one minor (10.1 to 10.3 goes through 10.2, or stops the grid), a major (11.0 starts from the newest 10.x minor with the grid stopped, as 10.0 starts from 0.9.45), and zero downtime for a region. The container test that runs the promise (`RollingUpgradeComposeTests`) can only exist from 10.1, when there is an earlier 10.x to run against, so **10.0.0 states the promise and has not yet tested it across two releases.**
- **Patch (`10.0.0` to `10.0.1`): fixes only.** No database change, no setting change.

Anything that is to be removed or renamed lands in a major: after 10.0, a removal costs 11.0, and additions may come in any minor. **Deprecations** follow the same rule: the `iw` functions and `IW_` constants are deprecated in the script documentation from 10.0 and are removed on or after 11.0, never in a 10.x release; `LegacyIniConfigSource` (the reader of the old `.ini` files), `aperture.cfg` and the settings that are ignored with a warning are read through all of 10.x and removed in 11.0. A rename inside 10.x is a two-step: the minor that renames reads both names and warns about the old one, the next major drops it.

A **release candidate** is `10.0.0-rc.1`; a build from a checkout that is not a release is `10.0.0-dev` followed by `+` and the commit it was built from (`10.0.0-dev+3b24102a...`). The start-up log, `show version` and the file properties carry that full text; scripts, viewers, the status replies and the metrics carry the three fields. A release build is made by the release workflow, which passes `-p:HalcyonRelease=true` (and `-p:VersionSuffix=rc.1` for a candidate): without it the build is a `-dev` one. The workflow reads the version from the tag: `v10.0.0` or `v10.0.0-rc.1`.

The **interface version** a region and the grid server compare when the region registers (`major_interface_version` in `simulator_login`) is the product's major, 10, and changes with the major and with nothing else. Within a major, messages between processes change only by addition.

## Every upgrade

1. **Back up the databases** (the core database and each region database) and keep the previous binaries.
2. **Run the database upgrade before starting the new regions**, with an account that may `ALTER` tables (the administrative one, not the limited one that runs
   Halcyon):

   ```sh
   ./hc-database --upgrade --type core --host localhost --user root --password secret
   ./hc-database --upgrade --type rdb --schema halcyon_rdb --host localhost --user root --password secret   # every region database
   ```

   It applies the numbered scripts the database has not had, records each one, and is safe to repeat ([database.md](database.md#upgrading-a-database) has the list).
3. **Read the items below** for the release you are going to, then start the grid servers and the regions.

## Upgrading from 0.9.45 to 10.0.0

This is the operator's path, in order, for a grid that runs `0.9.45` (the last release of the old line) and goes to `10.0.0`. **10.0 is a major**: processes of the two versions cannot run in one grid, so the grid is stopped, every process and every database is upgraded, and the grid is started again. Each step says what to run and links the item further down that holds the detail; a citation such as [row 4](compatibility.md) is the row of [compatibility.md](compatibility.md) that lists what operator tooling (the website toolkit, a launch script, a monitoring probe) depends on at that step, and every row of that table is cited here. After 10.0 an upgrade is a restart of one minor to the next, as "What a version number promises" says above.

**Plan for an evening, not a minute.** Allow time for the database copies (step 3: from a second to a minute for a typical grid, longer for a very large inventory table), and read steps 4 and 5 before you stop anything: they list what stops a region or a server from starting.

### 1. Back up

1. Dump the **core database** and **every region database** (`mysqldump`, or the provider's snapshot). Step 3 changes the character set of text columns and deletes nothing, but it cannot be undone from inside the database: the dump is the rollback ([rows 1, 64](compatibility.md); see "Rollback" below).
2. Keep the **old binaries**, the old `Halcyon.ini`, every `Region.ini` and the grid servers' `*_Config.xml` files where they are (the converter in step 4 never edits or overwrites them) ([row 6](compatibility.md)).
3. Keep each region's **script compile cache**, `ScriptEngines/Phlox/cache/` under the region's data directory (`/data/` in the container images). Do not clear it, before or after: a script saved by 0.9.x carries on from where it was **only** if the program it was saved on is still in it ([the compiler-output item](#scripts-carry-a-compiler-output-version-a-saved-script-state-keeps-running-on-the-program-it-was-saved-on-adr-0047), [row 68](compatibility.md)).
4. Run `SELECT COUNT(*) FROM users WHERE godLevel >= 250` and keep the number: step 3 grants the administrator's access to the admin API to every one of those accounts ([row 12](compatibility.md)).

### 2. Stop the whole grid

Stop every region, the user, grid and messaging servers, Aperture, and the website toolkit's tools if they write to the database. A region and a grid server of different majors refuse each other (the interface version is the product's major, 10 against the old 4: [the version item](#the-version-is-1000-three-fields-no-revision-and-the-interface-version-is-the-major-handoff-brief-65-r1), [row 59](compatibility.md)), so there is no way to upgrade the servers first and the regions later. The grid keys in step 5 are the same whole-grid change.

### 3. The databases first

The databases are upgraded with the new `hc-database` (`hc-database.exe` on Windows, `hc-database` on Linux; in the release archives, self-contained). It takes the old tool's command line with every spelling it accepted, and adds `--upgrade` ([rows 7, 1](compatibility.md); [database.md](database.md#running-it)).

1. **MySQL 8.4 is the supported server; MariaDB is refused** (`--init` and `--upgrade` stop before they change anything on a server that says it is MariaDB: [database.md](database.md#character-sets)).
2. Use an account that may `ALTER` tables (the administrative one, not the limited one Halcyon runs as), and run it on the **core database first, then on every region database**, with the grid stopped:

   ```sh
   ./hc-database --upgrade --type core --host localhost --user root --password secret
   ./hc-database --upgrade --type rdb --schema halcyon_rdb --host localhost --user root --password secret   # once for every region database
   ```

   (`hc-database.exe` and the same options on Windows; `--type both` when the core and the region tables share one schema, as a website-toolkit grid's do.) It applies the numbered scripts the database has not had, records each in `schema_version`, and is safe to repeat; if it stops, read the message, fix what it names, run it again. A lock that cannot be taken within 10 seconds stops the script and records nothing ([the schema-gate item](#a-process-refuses-to-start-on-a-database-that-was-not-upgraded-handoff-brief-65-r3-adr-0047)).

   **The starting point is the schema of a 0.9.45 database.** A database from an earlier 0.9.x release that never had the tables and columns later 0.9 releases added (the bot tables, `asset_creators`, `emailmessages`, `emailregistrations`, `telehubs`, `user_count.unique_user_count`) stops at core upgrade 3 with a message that names the missing table, and records nothing for that script: add what is missing from the base files of 0.9.45 (`bin/halcyon-core-base.sql` and `bin/halcyon-rdb-base.sql` of that release list every table and column), then run the upgrade again. Tables of your own in the same schema are left alone. **A dump made on MySQL 5.1 or 5.5 may not load into MySQL 8.4 as it is:** the `regions` table of such dumps carries `ROW_FORMAT=FIXED` on an InnoDB table, which MySQL 5.7 and later refuse; delete that option from the dump before loading it. Measured once on a 100 MB dump of a single-schema grid (52,000 prims, 9,000 inventory items, 24 accounts) on a desktop machine: core upgrades 3 to 21 and region upgrades 1 to 4 took about 14 seconds in all, a second run changed nothing, no row was lost, and the schema ended at core 21, region 4 and major 10.

   **Table names must have the letter case of the base schema.** A dump made on a Windows MySQL server can carry lower-case table names (`loginhistory`, `inventorymigrationstatus`, `rdbhosts`, `regionrdbmapping`, `validinboundmoneysources`); a Linux MySQL server (the default, `lower_case_table_names=0`) treats those as different tables from `LoginHistory`, `InventoryMigrationStatus`, `RdbHosts`, `RegionRdbMapping` and `ValidInboundMoneySources`, and the upgrade stops at core upgrade 11 naming `LoginHistory`. `hc-database --upgrade` now finds these before it applies anything, names each one and prints the `RENAME TABLE` statement (it never renames anything itself; [Table names and letter case](database.md#table-names-and-letter-case)). Rename the five tables to the spelling above (`RENAME TABLE loginhistory TO LoginHistory, ...`) and run the upgrade again; or run the Windows server (case-insensitive) as before. A dump that holds only data (`REPLACE INTO` statements with column lists and no `CREATE TABLE`) is loaded into a database made from the 0.9.45 base files first, then upgraded. Measured on three real dumps of single-schema grids (a 2017 dump of 52,000 prims, a 2023 dump of 64,000 prims and 12,000 inventory items, and a data-only dump of 11,000 prims): every upgrade took 9 to 14 seconds, a second run changed nothing, and no row or text value was lost; a grid with separate region databases was not available to test.
3. **What the upgrades are, by number** (a database made by 0.9.45 has none of them; the table is [database.md](database.md#upgrading-a-database)):

   | Series and number | What it does | Item |
   | --- | --- | --- |
   | core 1 | the password columns for Argon2id; accounts upgrade at their first login ([rows 2, 1](compatibility.md)) | step 6, point 6 |
   | core 2 | `offlines.binaryBucket` becomes `text` (a group notice's bucket did not fit in 45 characters) | [row 1](compatibility.md) |
   | core 3 | `botattachments.source` and `name` (additive) | [row 1](compatibility.md) |
   | core 4 | table `adminapi_pending_revocations` | [row 1](compatibility.md) |
   | core 5, rdb 1 | **49 text columns become `utf8mb4`** with `utf8mb4_unicode_520_ci`: a resident's text can hold an emoji | [Unicode everywhere](#unicode-everywhere-run-core-upgrade-19-handoff-brief-62-part-a), [row 1](compatibility.md) |
   | core 6 | the offline message service's columns on `offlines` (a primary key and five columns, `fromAgentName` widens to `varchar(64)`: **the table is rebuilt once**) | [row 1](compatibility.md); "The offline message service", step 6 |
   | core 7 | the admin API's scope tables; **grants every scope to every account of god level 250 or more** | [row 12](compatibility.md), step 6 |
   | core 8 | `region_definitions` (a region's settings served by the admin API) | [row 3](compatibility.md) |
   | core 9, 10, 12 | the experimental instant-message bridge's table and two views | [the bridge item](#the-experimental-instant-message-bridge-is-built-from-source-handoff-brief-65-r9), [row 58](compatibility.md) |
   | core 11 | `agents.agentIP` and `LoginHistory.session_ip` widen to 45 characters (an IPv6 client address) | [row 1](compatibility.md) |
   | core 13 | `gridsettings`: the login level and message of the day, and other settings an operator changes while the grid runs, are rows | [typed admin operations](#typed-admin-operations-regions-sessions-moderation-and-the-grids-settings-handoff-brief-43-stage-2) |
   | core 14 | the notecard record tables: items embedded in notecards | [notecards](#items-embedded-in-notecards-core-upgrade-14), [row 17](compatibility.md) |
   | core 15 | deletes the grants of the removed console scopes | [the remote console](#the-remote-console-is-removed-handoff-brief-43-stage-5), [row 19](compatibility.md) |
   | core 16 | `display_names` | [display names](#display-names-run-core-upgrade-16-one-new-settings-section-handoff-brief-20), [row 24](compatibility.md) |
   | core 17, 18 | `friend_offers`, `group_bans` | [invitations and bans](#invitations-offline-messages-and-group-bans-run-core-upgrades-17-and-18-handoff-brief-20-session-b), [rows 27, 29](compatibility.md) |
   | core 19 | **account names and region names become `utf8mb4`** | [Unicode everywhere](#unicode-everywhere-run-core-upgrade-19-handoff-brief-62-part-a), [rows 36, 37](compatibility.md) |
   | core 20, 21 | the look-alike name tables and the reserved first-name patterns; the user server fills the name keys at its start-up | [look-alike names](#look-alike-names-run-core-upgrade-20-handoff-brief-62-part-b), [rows 38, 39](compatibility.md) |
   | rdb 2, 3 | the extended environment tables and the script overrides column | [extended environments](#extended-environments-eep-region-upgrade-2-handoff-brief-16), [llSetEnvironment](#llsetenvironment-run-region-database-upgrade-3-handoff-brief-16), [row 40](compatibility.md) |
   | rdb 4 | `region_terrain_materials` | [terrain PBR](#terrain-pbr-run-region-database-upgrade-4-handoff-brief-61), [rows 48, 50](compatibility.md) |

4. **The cost is the character sets** (core 5, core 19, rdb 1). MySQL changes most columns in place, and **copies the table for six columns** in a database made by Halcyon (`inventoryitems.inventoryName`, `inventoryfolders.folderName`, `estate_settings.EstateName` and three small ones). Reads work during a copy, writes wait, and it needs disk for a second copy of the largest table. Measured once on a developer machine (SSD, MySQL 8.4 in Docker): 69 seconds for 2,000,000 `inventoryitems` rows (1,127 MB); 0.2 seconds for a region database of 300,000 prims. **A database that descends from the website toolkit's own schema** has most tables in `latin1`: every converted table is copied and its text re-encoded (38 seconds for 300,000 prims and 1,000,000 prim items, measured). Count the rows of `prims`, `primitems` and `inventoryitems`, allow the disk, and run it with the grid stopped. If two stored names differ only by a character the new collation folds, the tool stops with `Duplicate entry`, prints the queries that list the pairs and the statements that rename one outfit of each ([database.md](database.md#upgrading-and-what-happens-when-software-and-database-do-not-match)). The toolkit reads and writes the same tables and columns afterwards; an account name or a region name written by it is unchanged ([rows 1, 2, 36](compatibility.md)).
5. **A process of this release refuses to start on a database that was not upgraded**: one fatal line that names the series, the level found, the level needed and the command (`The core database schema is at upgrade 12 and this program needs upgrade 21. Run: hc-database --upgrade --type core ...`), exit code 1, so a supervisor's restart loop is the sign. A database made by a newer major is refused by the tool and by every process ([row 64](compatibility.md), [ADR 0047](adr/0047-rolling-upgrades-within-a-major.md)).
6. A grid that keeps the toolkit's offline message page and has messages waiting: let them be delivered or expire first ([rows 1, 28](compatibility.md); [offline-messages/toolkit-coexistence.md](offline-messages/toolkit-coexistence.md)).

### 4. Configuration

Halcyon reads **TOML** now (`Halcyon.toml`, `Region.toml`, `config/*.toml`); the setting names are the same and case no longer matters. **Nothing has to be converted today**: if there is no `Halcyon.toml` but there is a `Halcyon.ini`, the old file is read and the process logs a warning on every start. `LegacyIniConfigSource` stays through all of 10.x and is removed in 11.0 ([configuration-migration.md](configuration-migration.md), [ADR 0047](adr/0047-rolling-upgrades-within-a-major.md) point 7, [row 4](compatibility.md)). Convert when you are ready, as many files as you like, beside the originals (the tool never edits or overwrites a file, keeps comments and order, and reads its result back and compares it):

```sh
Halcyon --convert-config Halcyon.ini config/*.ini Region.ini     # Halcyon.exe on Windows; writes Halcyon.toml and so on beside them
```

1. **The launch line the toolkit gives each region still works**: `Halcyon.bat --inimaster=..\Halcyon.ini --inifile=Region.ini` (and the other spellings): the master is read first, the region file overrides it. They are the old names of `config_master` and `-config` ([row 4](compatibility.md)). The region XML a website serves (`region_info_source = "webserver"`, `regionload_webserver_url`) works as it always did ([row 3](compatibility.md)); the new `region_info_source = "adminapi"` is the first-party way.
2. **`aperture.cfg` is still read** through 10.x ([row 8](compatibility.md)). **The grid servers' `UserServer_Config.xml`, `GridServer_Config.xml` and `MessagingServer_Config.xml` are unchanged in shape** ([row 6](compatibility.md)), and take the grid key (step 5).
3. **Removed settings are ignored with one warning each until 11.0** (delete them when you see them; [configuration.md](configuration.md#settings-that-are-read-and-ignored) lists them): `[Startup] use_aperture_server` ([row 9](compatibility.md)); the remote console, the XML-RPC remote admin, the JWT code and `[AdminApi] admin_min_god_level` and `console_passthrough` ([rows 11, 12, 19](compatibility.md)); `Stats_URI` and the statistics JSON ([row 13](compatibility.md)); the region's six HTTPS listener settings ([row 18](compatibility.md)); `[Statistics.Binary]` and the packet loggers ([row 63](compatibility.md), [the item](#packet-logging-is-retired-debug-packet-and-statisticsbinary-handoff-brief-65-r7)); `[StandAlone]` keys, `storage_plugin`, `database_provider` and the others [row 14](compatibility.md) and [row 15](compatibility.md) name; `object_capacity` and `[Economy] ObjectCapacity` ([rows 66, 67](compatibility.md), [the prim limit items](#a-regions-prim-count-limit-and-its-prim-size-maximums-are-two-settings-handoff-brief-65), [prim_limit](#a-regions-prim-count-limit-is-prim_limit-and-object_capacity-is-removed-handoff-brief-65)); `[RegionReady]`, which nothing ever read ([click-to-walk and the dead chains](#click-to-walk-works-and-the-dead-chains-and-files-are-removed-handoff-brief-65-owner-decisions-2026-11-23), [rows 70, 71](compatibility.md)). Dead code and the keys no code read are gone from the sample ([the item](#dead-code-removed-before-the-100-freeze-handoff-brief-65), [row 69](compatibility.md)).
4. **Renamed and stopped settings** (no alias on this branch): the script engine's section is `[Phlox]` and the serialization engine's `[Thoosa]`, `[Jolt]` replaces `[InWorldz.PhysxPhysics]`, four `[Modules] Setup_` keys and twelve more that were class names changed ([rows 15, 16](compatibility.md); [the list, old to new](configuration-migration.md#upgrading-to-the-halcyon-names)). **A log4net file of yours must name `Halcyon.Framework.Console.AnsiConsoleAppender, Halcyon.Framework`** and a `<logger name>` filter must use the Halcyon namespaces ([row 16](compatibility.md)). **A region with no `storage_connection_string` stops**; **`[Startup] gridmode = false` stops the simulator** (standalone mode is gone: [row 14](compatibility.md)); a `[StandAlone]` library setting moves to `[Library]`. Set `estate_connection_string` to the core database if your region's `storage_connection_string` names a region-only schema ([the schema-gate item](#a-process-refuses-to-start-on-a-database-that-was-not-upgraded-handoff-brief-65-r3-adr-0047)).
5. **Changed defaults** a grid that set nothing now sees: the grid name `Halcyon` ([row 15](compatibility.md)); the currency symbol `hal$` and the prim limits announced to viewers ([the item](#the-currency-symbol-is-hal-a-per-grid-setting-and-simulatorfeatures-announces-each-regions-prim-limits-handoff-brief-53), [row 60](compatibility.md)); `[Startup] serverside_object_permissions` is `true` ([the item](#security-serverside_object_permissions-now-defaults-to-true-review-of-llsetenvironment), [row 41](compatibility.md)); `[Mesh] AllowMeshUpload` is on ([the item](#mesh-upload-is-on-by-default-mesh-allowmeshupload)); `[AgentProfile] MaxImageDimension` is 512 ([row 26](compatibility.md)); the wind is 1 to 2 m/s and the sea's current is a setting ([the wind item](#realistic-physics-the-wind-and-the-controls-handoff-brief-79c), [ConfigurableWind](#configurablewinds-default-wind-falls-to-zephyrs-handoff-brief-81), [row 96](compatibility.md)); new accounts are dressed in a default outfit ([the item](#new-accounts-are-dressed-in-a-default-outfit-library-default_outfit)); one client address holds a share of the login gate ([the item](#one-client-address-holds-only-a-share-of-the-login-gate-security-login_max_pending_per_address)).
6. **New settings and sections** you will meet: `[SharedStore]`, `[AdminApi]`, `[InventoryService]`, `[OfflineMessages]`, `[GridPages]`, `[Metrics]`, `[NamePolicy]`, `[DisplayNames]`, `[AgentProfile]`, `[AnimatedObjects]`, `[PbrMaterials]`, `[Wind]`, `[Network] public_url`, `[Startup] seed_oar`, `outside_ip` that may be a DNS name ([the items](#the-simulator-does-no-tls-a-proxy-and-network-public_url-adr-0030), [outside_ip](#outside_ip-may-be-a-dns-name-and-is-checked-at-start-up-adr-0030-handoff-brief-31), [seed_oar](#a-region-can-load-an-archive-into-itself-once-startup-seed_oar-handoff-brief-32), [GridInfo keys](#gridinfo-keys-set-from-the-environment-reach-a-viewer-in-lower-case-adr-0030-handoff-brief-31), [rows 10, 18, 23, 25](compatibility.md)). Every setting can be set as `HALCYON__SECTION__KEY` in the environment, which keeps a password out of a file ([configuration-migration.md](configuration-migration.md#environment-variables), [configuration.md](configuration.md)). **The simulator does no TLS**: a proxy in front and `[Network] public_url` give viewers `https` addresses ([the item](#the-simulator-does-no-tls-a-proxy-and-network-public_url-adr-0030), [row 18](compatibility.md)).

### 5. The grid key and the changes that stop a region or a server from starting

Read this before you start anything ([the first item](#security-a-region-or-server-with-no-grid-key-or-the-key-null-no-longer-starts-handoff-brief-64-stage-a), [row 52](compatibility.md), [security.md](security.md)).

1. **The grid key has no default, and a process with no key, or the key `null`, refuses to start** (one fatal line that names the setting). Give every process of the grid the same long random secret: `openssl rand -hex 32` (`halcyon-admin grid init` writes one). In a region it is `[Network] grid_send_key` and `grid_recv_key` (or `HALCYON__NETWORK__GRID_SEND_KEY` and `..._RECV_KEY`; **a value that begins with `$` is refused**, nothing expands it); in the three `*_Config.xml` files it is `grid_send_key`, `grid_recv_key` and the `user_*`, `asset_*` and `sim_*` pairs you have. The grid server's `sim_recv_key` must equal the regions' `grid_send_key`, and its `sim_send_key` their `grid_recv_key`. A key under 16 characters starts with a warning. A throwaway grid on one machine may set `allow_insecure_grid_key = true`.
2. **Every call to a region's interregion endpoints carries the grid key**, so a process that is not Halcyon at this version is refused: the old line's user server cannot log anyone in to a new region, and the website toolkit's calls to those methods get `401` ([row 52](compatibility.md); [the stage-a item](#security-a-region-or-server-with-no-grid-key-or-the-key-null-no-longer-starts-handoff-brief-64-stage-a)). Nothing the toolkit reads or writes in the database changes.
3. **A region checks what another region tells it**: an arriving avatar is checked against the user server's record of its session, an object whose owner the user server does not know is refused, a neighbour the grid server has not registered is never a neighbour, compiled script bytes no longer travel (a script is compiled again on arrival, its state crosses), and attachments are checked item by item ([the stage-b item](#security-a-region-checks-what-another-region-tells-it-handoff-brief-64-stage-b), [the loose ends](#security-loose-ends-of-the-grid-key-work-handoff-brief-64-follow-up), [rows 54, 55, 57](compatibility.md)). Upgrade the regions and the user server together.
4. **Every capability request body is bounded and a viewer's UDP asks are narrower**: [rows 50, 44, 45, 47, 49, 51](compatibility.md) and the items [legacy viewer paths retired](#legacy-viewer-paths-retired-handoff-brief-19), [a UDP link request](#security-fix-a-viewers-udp-link-request-made-items-of-any-type-nothing-to-run-handoff-brief-17-review), [upload URLs](#upload-urls-are-unguessable-used-once-and-expire) and [a user with no presence](#security-a-user-with-no-presence-who-is-not-in-a-group-is-no-longer-a-member) ([row 42](compatibility.md)) change what a modified viewer can do, and nothing a supported viewer does. A login with no Aperture answering is refused ([row 49](compatibility.md)).
5. **A login, a service token and a scope are the admin API's access**: it follows granted scopes, never god level ([row 12](compatibility.md), step 6).

### 6. Services

The grid is a set of processes. The release archive carries ten programs (the simulator, the user, grid and messaging servers, Aperture, the inventory service, the offline message service, the grid pages, `halcyon-admin` and `hc-database`) and the container images carry the same; the experimental instant-message bridge is built from source and is not in either ([the item](#the-experimental-instant-message-bridge-is-built-from-source-handoff-brief-65-r9), [row 58](compatibility.md)). To set a grid up from scratch use `halcyon-admin grid init` ([setting-up-a-grid.md](setting-up-a-grid.md)); an existing grid keeps its processes and adds these.

1. **The user, grid and messaging servers** are the same programs from the same release, with the grid key (step 5). The grid status poll `/simstatus/` is unchanged (`OK`); `get_grid_info` on the user server now says `mode: grid` ([rows 6, 13, 14](compatibility.md)). The health endpoints `/health/live`, `/health/startup` and `/health/ready` exist on every process, and a restart loop is a failed start ([AGENTS.md rule 10](../AGENTS.md)).
2. **Aperture is mandatory.** The simulator serves no `GetTexture` or `GetMesh` of its own and does not start without `[Startup] aperture_server_caps_token`; run an `aperture` on every region server host (several instances behind a balancer are supported). A login that finds no Aperture answering is refused ([rows 8, 9, 10, 49](compatibility.md); [aperture/README.md](aperture/README.md)).
3. **The shared store.** A grid that runs the admin API, or more than one copy of any service, needs a Valkey or Garnet server (`[SharedStore] connection`); one copy of everything with no admin API needs none ([admin-api.md](admin-api.md#setting-up-the-token-store), [scaling.md](scaling.md), [row 11](compatibility.md)).
4. **The admin API replaces the remote console.** The XML-RPC remote admin (`/xmlrpc/RemoteAdmin`, `Console.Command`), the remote console and the JWT code are gone with no shim ([the item](#the-remote-console-is-removed-handoff-brief-43-stage-5), [rows 11, 19, 20](compatibility.md)). The website toolkit's grid manager page must be changed to log in with a **service token** and call the typed routes on each region's admin API address (`POST /v1/process/alerts`, `/v1/process/restart`, `/v1/process/shutdown`), a different port from the region's HTTP port: make the token with `halcyon-admin token create --label website --scope announce:write --scope process:control --scope diagnostics:read --expires-at <date> --token-out <file>` ([admin-cli.md](admin-cli.md), [admin-operations.md](admin-operations.md)). **Access follows granted scopes**: core upgrade 7 grants every scope to every account of god level 250 or more (the count you took in step 1); an administrator you want in a lower band, and an owner of a toolkit grid set up after the change, get a role with `hc-database --access-apply administrator --account "First Last"` ([row 12](compatibility.md)). A role is a template copied onto an account, not a level. Restart the token store or `POST /v1/tokens/revoke-all` after the upgrade so everyone logs in again; **a token made with the removed `console:execute` works for nothing and must be replaced** ([rows 12, 19](compatibility.md)). Statistics are metrics now: set `[Metrics] otlp_endpoint` ([row 13](compatibility.md), [metrics.md](metrics.md)). The typed operator routes: [regions, sessions, moderation, grid settings](#typed-admin-operations-regions-sessions-moderation-and-the-grids-settings-handoff-brief-43-stage-2), [archives, terrain, estates](#typed-admin-operations-archives-terrain-and-estates-handoff-brief-43-stage-3), [diagnostics](#typed-admin-operations-diagnostics-handoff-brief-43-stage-4), [edit scale and debug scene](#edit-scale-is-deleted-and-debug-scene-has-a-typed-route-console-leftovers-2026-11-18) ([row 20](compatibility.md)).
5. **Region definitions.** The toolkit's website can go on serving region XML (`region_info_source = "webserver"`: [row 3](compatibility.md)). The admin API can serve the same document and hold the definitions (`POST /v1/regions`, `GET /v1/regions/by-port/{port}?format=regionxml`, a token per region process): give an existing region its definition before you move to it ([row 3](compatibility.md)).
6. **Accounts and passwords.** A registered or reset account (the website's `md5(md5(password) + ":" + salt)`) is upgraded to **Argon2id at its first successful login**, never in bulk; the old hash is replaced by a random placeholder, a website reset still takes effect at the next login, the blocking markers (`NoPass`, `passwordSalt = email`) still work. **What stops working**: a site that **verifies** a password itself with the old formula, for an account that has logged in since ([rows 2, 1](compatibility.md); [security.md](security.md)). Economy tables are read and written as before ([row 5](compatibility.md)). A first name alone makes a single-name account ([row 36](compatibility.md)).
7. **New processes** to add if you want them (nothing breaks without them): the **inventory service** (the viewer's inventory capabilities; regions register with `[InventoryService] control_url`: [docs/inventory/api.md](inventory/api.md)), the **offline message service** (built-in offline messages with a time to live, so a grid is complete without the toolkit's page: [offline-messages/api.md](offline-messages/api.md), [configuration-migration.md](configuration-migration.md#the-offline-message-service-and-the-sample)), and the **grid pages** (splash, terms, about, help, destinations and status: [grid-pages.md](grid-pages.md)). A grid that keeps the toolkit's offline page must set `OfflineMessageService = ""` in its own file, because the sample now sets the service's address ([rows 1, 28](compatibility.md)); a grid runs the built-in offline service **or** the instant-message bridge, never both ([the item](#the-instant-message-bridge-and-the-built-in-offline-message-service-are-exclusive-adr-messaging0001-amendment-5)).
8. **The rest of what the grid servers do now** is in the items: [XML-RPC is UTF-8](#xml-rpc-calls-between-halcyon-processes-are-utf-8-and-say-so), [the event queue resends](#the-event-queue-sends-a-batch-again-until-the-viewer-acknowledges-it-adr-0030), and the container images for `linux/amd64` and `linux/arm64` ([the item](#the-container-images-are-built-for-linuxamd64-and-linuxarm64)); the Compose test grids' conveniences ([a second account, a group and a Test Kit](#the-compose-test-grids-make-a-second-account-a-group-and-a-test-kit-handoff-brief-59), [the Test User's password](#the-compose-test-grids-test-user-has-the-password-password)) are for test grids only.

### 7. Regions

1. Start the regions last, each with its `Halcyon.toml` or old files and the compile cache of step 1. A region that cannot start says why: no grid key, no `aperture_server_caps_token`, a database not upgraded, `gridmode = false`, a missing `storage_connection_string` (steps 3 to 5).
2. **Region definitions on disk**: `Regions/*.toml`, one per file, are the form now; `Regions/*.xml` is still read ([configuration-migration.md](configuration-migration.md#what-changed)).
3. A region's HTTP port no longer answers `get_grid_info`; the toolkit reads the user server's ([row 14](compatibility.md)). The region's own admin API address is a different port ([row 11](compatibility.md)).
4. Crossings are timed (three new metrics), a running avatar keeps its speed across one, and an avatar flying towards -x no longer goes twice as fast ([rows 53, 56](compatibility.md)).
5. Loading an archive (`load oar`, the admin API's `archives:load`): an object made by OpenSim keeps its floating text's colour (it came in black), the log counts the objects left out for the copy permission apart from the ones that already existed and says how to load them (`--allow-reassign`), and an object that repeats a part's id is read ([the item](#loading-an-archive-an-opensim-object-keeps-its-text-colour-a-load-says-what-it-left-out-and-an-object-that-repeats-a-part-id-is-read-handoff-brief-89), [row 98](compatibility.md)).
5. Content that a restart used to lose is kept: a prim's physics shape type, the worn-attachments list, a script's Running box ([the item](#content-loss-fixes-a-physics-shape-type-the-worn-list-and-a-scripts-running-box-handoff-brief-65-r8), [row 65](compatibility.md)). A region **does not** need an `iw`-to-`hal` edit; scripts keep working (see "What 10.0.0 changes for a script" below).
6. **A grid that overrides `AssetSets.xml` adds the set `EnvironmentPresetsAssetSet`** (the viewers' five sky presets and the default sky's cloud noise; [the item](#the-default-skys-clouds-are-a-seamless-noise-the-viewers-five-sky-presets-load-and-a-viewer-that-asks-for-the-environment-early-is-answered-handoff-brief-90), [row 99](compatibility.md)), and holds the viewers' own moon, halo and rainbow ([the item](#the-skys-moon-halo-rainbow-and-star-bloom-are-halcyons-own-images-and-the-cloud-and-moon-pictures-of-unknown-origin-are-replaced-handoff-brief-93), [row 100](compatibility.md)). **The textures Halcyon generates are regenerated in the layout a viewer decodes** ([the item](#the-textures-halcyon-generates-are-in-the-layout-a-viewer-decodes-the-sky-textures-and-the-starter-outfits-two-are-regenerated-handoff-brief-94), [row 101](compatibility.md)): delete the old copies from the asset store to get them.
7. **Group notices older than 14 days are deleted at the first purge** unless the grid sets `[Groups] NoticeTtlDays` itself (the default was 0, for ever, and is now 14, the number the viewer's dialog tells residents): to keep your notices set `NoticeTtlDays = 0`, or a larger number of days, **before the regions start** ([the item](#a-group-notice-is-kept-for-14-days-by-default-handoff-brief-97), [row 102](compatibility.md)).
8. **An estate manager no longer changes the environment of a parcel it has no right on**, by the viewer or by `llSetEnvironment` (a parcel's owner, a member of the owning group with power 46 and a god still do; an estate manager who is one of those still does; the region's own environment stays the estate manager's): [the item](#an-estate-manager-no-longer-changes-the-environment-of-a-parcel-it-has-no-right-on-handoff-brief-98), [row 103](compatibility.md).
9. **A terrain material needs no copy permission and no item**: the estate tools' Terrain tab applies any stored, valid material to the terrain, a no-copy one included, as any texture id was always accepted there; withdrawn for now and may come back ([the item](#terrain-materials-a-no-copy-material-applies-as-any-texture-id-does-handoff-brief-98), [row 104](compatibility.md)).
10. **Halcyon stores nothing under an id a viewer has built in, and every sky names Halcyon's own five texture ids**: nothing to run on a new grid; **a grid that stored the old entries keeps serving them until you delete them** from its asset store (the ids are in [the item](#the-sky-names-halcyons-own-five-textures-and-nothing-is-stored-under-an-id-a-viewer-has-built-in-handoff-brief-100), [row 105](compatibility.md)), and a viewer's own built-in default sky now gets a `404` for its moon, halo, rainbow, cloud noise and star bloom, which is expected.
11. **The water's normal map is Halcyon's own, and nothing is stored under the id a viewer has built in for its water**: nothing to run on a new grid; **a grid that stored the old file and the default water keeps serving them until you delete them** from its asset store (the ids are in [the item](#the-water-normal-map-is-halcyons-own-and-nothing-is-stored-under-the-id-a-viewer-has-built-in-for-its-water-handoff-brief-100-item-6), [row 106](compatibility.md)), and a viewer's own built-in default water now gets a `404` for its normal map, which is expected.
12. **The cloud noise is a finer, broader texture under a new id** (`ac0087d7-7494-56c7-87c9-fa57a060731d`, 512 by 512): nothing to run on a new grid; **a grid that stored the old noise and the skies that name it keeps serving them until you delete them** from its asset store (the ids are in [the item](#the-cloud-noise-is-a-finer-broader-texture-under-a-new-id-handoff-brief-102), [row 107](compatibility.md)), and the viewer's cache is cleared to see the change.
13. **The default skies take the cloud values measured in a Second Life day cycle** (the detail layer 0.12, the viewer's own scroll, the night's moon 0.5 and stars 500): nothing to run on a new grid; **a grid that stored the default sky, the default day cycles or the five presets keeps their old content until you delete them** from its asset store (the same ids as step 12, in [the item](#the-default-skies-take-the-cloud-values-measured-in-a-second-life-day-cycle-handoff-brief-103), [row 108](compatibility.md)), restart a region and clear the viewer's texture cache.

### 8. What residents and scripters will notice

By area, one line each; the details are in the item it links.

**Viewers and content**
- Bakes on Mesh: a viewer bakes eleven slots, and rebakes once ([item](#bakes-on-mesh-nothing-to-run-every-viewer-bakes-once-handoff-brief-15), [row 22](compatibility.md)). Animated mesh ([item](#animated-mesh-nothing-to-run-one-new-settings-section-handoff-brief-15), [row 23](compatibility.md)).
- PBR (glTF) materials: stored, uploaded, applied and shown to other viewers ([storage](#pbr-materials-storage-nothing-to-run-handoff-brief-17-stage-a), [documents](#pbr-materials-documents-nothing-to-run-handoff-brief-17-stage-b), [items](#pbr-materials-material-items-nothing-to-run-handoff-brief-17-stage-c), [applying](#pbr-materials-applying-a-material-one-optional-section-nothing-else-to-run-handoff-brief-17-stage-d), [overrides](#pbr-materials-overrides-to-the-other-viewers-nothing-to-run-handoff-brief-17-stage-e), [row 31](compatibility.md)); terrain PBR ([row 48](compatibility.md)). **A grid that rolls back loses PBR on every object it saves.**
- Extended environments (EEP) and `llSetEnvironment` ([EEP](#extended-environments-eep-region-upgrade-2-handoff-brief-16), [row 40](compatibility.md)); the sky's moon, halo, rainbow and star bloom are Halcyon's own images ([item](#the-skys-moon-halo-rainbow-and-star-bloom-are-halcyons-own-images-and-the-cloud-and-moon-pictures-of-unknown-origin-are-replaced-handoff-brief-93), [row 100](compatibility.md)); the default sky's clouds, the viewers' five sky presets and an early environment request ([item](#the-default-skys-clouds-are-a-seamless-noise-the-viewers-five-sky-presets-load-and-a-viewer-that-asks-for-the-environment-early-is-answered-handoff-brief-90), [row 99](compatibility.md)); the legacy Windlight capability is retired ([row 46](compatibility.md)).
- A parcel's environment is changed by its owner, a member of the owning group with power 46 or a god, **not by an estate manager as such** ([item](#an-estate-manager-no-longer-changes-the-environment-of-a-parcel-it-has-no-right-on-handoff-brief-98), [row 103](compatibility.md)).
- Terrain materials: **a no-copy material applies to the terrain**, with no look at the manager's inventory ([item](#terrain-materials-a-no-copy-material-applies-as-any-texture-id-does-handoff-brief-98), [row 104](compatibility.md)).
- Halcyon's skies use Halcyon's own moon, clouds, halo, rainbow and stars, and **nothing is served under the ids a viewer's own default sky asks for**: a viewer's built-in default sky shows its missing-texture placeholder or nothing in those slots, a `404` that is expected ([item](#the-sky-names-halcyons-own-five-textures-and-nothing-is-stored-under-an-id-a-viewer-has-built-in-handoff-brief-100), [row 105](compatibility.md)). The same for the water: Halcyon's water has its own normal map, and a viewer's built-in default water gets a `404` for its own, which is expected ([item](#the-water-normal-map-is-halcyons-own-and-nothing-is-stored-under-the-id-a-viewer-has-built-in-for-its-water-handoff-brief-100-item-6), [row 106](compatibility.md)).
- The clouds of Halcyon's skies no longer repeat as the same blobs: the cloud texture is a finer, broader noise (512 by 512, soft edges, no lattice) under a new id ([item](#the-cloud-noise-is-a-finer-broader-texture-under-a-new-id-handoff-brief-102), [row 107](compatibility.md)).
- The default clouds are as measured in Second Life (a weak fine layer; the scroll is the viewer's own default (0.2, 0.01), which with the fixed detail layer makes the lower clouds reform) and the night sky has a dimmer moon (0.5) and brighter stars (500) ([item](#the-default-skies-take-the-cloud-values-measured-in-a-second-life-day-cycle-handoff-brief-103), [row 108](compatibility.md)).
- Profiles, estate and region capabilities, the avatar picker and offline messages by capability: [profiles](#profiles-by-capability-nothing-to-run-one-new-settings-section-handoff-brief-20), [estate capabilities](#estate-and-region-capabilities-nothing-to-run-handoff-brief-20-session-c), [the avatar picker](#the-avatar-picker-finds-display-names-nothing-to-run-handoff-brief-20-session-c), [its review fixes](#review-fixes-to-the-estate-capabilities-and-the-avatar-picker-nothing-to-run-handoff-brief-20-session-c-review) ([rows 25, 26, 28, 30, 32, 34, 35](compatibility.md)); friendship offers are recorded and answered once, and a group has a ban list ([item](#invitations-offline-messages-and-group-bans-run-core-upgrades-17-and-18-handoff-brief-20-session-b), [rows 27, 29, 30](compatibility.md)).
- The library's owner is Second Life's library owner id and the library opens in Firestorm ([owner](#the-librarys-owner-is-second-lifes-handoff-brief-59-follow-up-adr-inventory0005), [opens](#the-library-opens-with-its-items-in-firestorm-a-library-folders-version-follows-what-it-holds-handoff-brief-59), [row 21](compatibility.md)). A click on an item embedded in a notecard copies from a record made at save, and a copy no longer carries export ([item](#items-embedded-in-notecards-core-upgrade-14), [row 17](compatibility.md)).
- The UDP texture path serves baked textures only ([row 62](compatibility.md)), the UDP transfer of an asset by id, the UDP inventory fetch and writers are retired ([rows 44, 45, 47, 51](compatibility.md)); a viewer's "Go here" walks the avatar by rules ([item](#click-to-walk-works-and-the-dead-chains-and-files-are-removed-handoff-brief-65-owner-decisions-2026-11-23), [row 70](compatibility.md)); the physics a viewer reports for an avatar against a wall ([item](#avatars-what-the-region-reports-about-one-that-pushes-against-something-and-on-slopes)); the script editor knows Halcyon's functions ([item](#the-script-editor-knows-halcyons-functions-nothing-to-run-handoff-brief-20-session-c), [row 33](compatibility.md)).

**Names and Unicode**
- Account names, region names and everything a resident types hold any character, including emoji; names that are unique are unique by **look-alike skeleton**, so a name that looks like another is refused, and an existing name is never affected ([Unicode everywhere](#unicode-everywhere-run-core-upgrade-19-handoff-brief-62-part-a), [look-alike names](#look-alike-names-run-core-upgrade-20-handoff-brief-62-part-b), [rows 36, 37, 38, 39](compatibility.md)); every Han ideograph and the small and historic kana are allowed in an account name ([item](#account-names-may-hold-every-han-ideograph-and-the-small-and-historic-kana-handoff-brief-65-r5), [row 61](compatibility.md)); display names exist ([item](#display-names-run-core-upgrade-16-one-new-settings-section-handoff-brief-20), [rows 24, 25](compatibility.md)).
- An object's name and description are limited in code points, not bytes ([item](#an-objects-name-and-description-are-limited-in-code-points-not-bytes-handoff-brief-70), [row 84](compatibility.md)); strings are counted in code points ([row 80](compatibility.md), "What 10.0.0 changes for a script").

**Physics** (the full numbers are in "What 10.0.0 changes for a script"): objects have real densities, friction pairs and rolling resistance, the air and the sea act on them, the wind is on and low, and an avatar has a real mass and a gait made from its legs: [rows 85, 86, 87, 88, 89, 90, 91, 92, 93, 94, 95, 96](compatibility.md); **an avatar is a body in the world**: a physical object that hits it moves it by both masses, it keeps its momentum in the air, friction holds it on a slope, a ground sit is held, avatars push avatars by mass, and flying ends on a landing, not on a touch ([item](#lsl-behaviour-changes-realistic-physics-the-avatar-is-a-body-in-the-world-handoff-brief-79d), [rows 109, 110, 111, 112](compatibility.md)). A very large link set links in linear time, and a physical object linked past 256 convex hulls gives its owner one alert with a count and stays physical ([item](#linking-a-very-large-set-is-fast-and-a-link-past-the-256-hull-cap-alerts-once-with-a-count-handoff-brief-85), [row 97](compatibility.md)). Content with **prim stairs of tall risers** and **fixed-number impulses** is the content to look at first.

**Scripts**: the compiled program a script was saved on keeps running (step 1); the language gained 26 functions and more, a number of answers changed to Second Life's; `llGetEnv("sim_version")` is `10.0.0`: see the next section ([rows 59, 68](compatibility.md)).

### 9. Verification

A short checklist once the regions are up:

1. No process is in a restart loop (`docker ps` shows no rising restart count; the log has no fatal line: a schema, grid key or `aperture_server_caps_token` line names its fix).
2. Every process answers `GET /health/ready` with `{"status":"Healthy"}` and 200; the user server's `/simstatus/` answers `OK` ([row 13](compatibility.md)).
3. The start-up log names the version `10.0.0` and every configuration layer it used (`[CONFIG] Layer: ...`); a `Halcyon.ini` still in use is warned about on each start ([row 4](compatibility.md)).
4. A viewer logs in (a toolkit-registered account too, [row 2](compatibility.md)), sees the region, rezzes an object and an inventory fetch works; an offline message stored for an account that is out arrives at its next login ([rows 1, 28](compatibility.md)).
5. In world, `llGetEnv("sim_version")` answers `10.0.0` ([row 59](compatibility.md)); `GET /v1/process` answers the same in its `Version`.
6. A restart of a script-holding object keeps its scripts' state (the compile cache is in place: step 1).
7. The toolkit's own tools: an account registers through the website, a password reset logs in, a region loads from the region XML, the grid manager's three actions work through the admin API ([rows 2, 3, 11, 19](compatibility.md)).

### 10. Rollback

**Before you start the grid on the upgraded databases, restoring the dumps and the old binaries is a full rollback.** After that:

- **The databases do not roll back from inside.** The character-set changes, the deleted console grants (core 15), the rebuilt `offlines` and the new tables stay; restore the dump from step 1 and lose what was written since.
- **An account that has logged in on 10.0 cannot log in to 0.9.x**: its old hash is replaced by a placeholder that nothing can use to log in; a password reset by the website writes an old-format hash again, which an 0.9 server honours ([row 2](compatibility.md)).
- **A script saved by a newer compiler than the build reading it restarts** if a region goes back; a script that uses a function added in 10.0 fails to compile on 0.9 ([the compiler-output item](#scripts-carry-a-compiler-output-version-a-saved-script-state-keeps-running-on-the-program-it-was-saved-on-adr-0047), [the PBR LSL item](#pbr-materials-lsl-nothing-to-run-handoff-brief-17-stage-f)).
- **A region of 0.9.x drops what it does not know** when it saves an object (PBR materials and overrides, the animated-mesh mark, the physics fields the wind change added), and it refuses a grid server of another major ([rows 22, 23, 31, 59, 91](compatibility.md)).
- After 10.0, within 10.x, **rolling back one minor works on the newer schema**, because a minor only adds ([ADR 0047](adr/0047-rolling-upgrades-within-a-major.md) point 1).

### 11. After 10.0: the deprecations

- **The `iw` functions and `IW_` constants are deprecated in the script documentation, and nowhere else**: they keep working exactly as they do, no script is told anything, and they are removed **on or after 11.0, never in a 10.x release**. New functions are `hal...` and `HAL_...` only ([lsl-coverage.md](lsl-coverage.md#the-iw-names-are-deprecated-new-names-are-hal--hal_)).
- **`LegacyIniConfigSource`, `aperture.cfg`, and the settings ignored with a warning** are read through all of 10.x and removed in 11.0 ([ADR 0047](adr/0047-rolling-upgrades-within-a-major.md) point 7, [rows 4, 8](compatibility.md)).
- **The two stored formats tolerate what a later minor adds** ([item](#two-stored-formats-tolerate-what-a-later-minor-adds-handoff-brief-65-r12)), and a Phlox compiler change within a major keeps old scripts running (the compiler-output item).
- A removed route or setting costs 11.0; a rename inside 10.x is a two-step (the minor that renames reads both names with a warning, the next major drops the old one).

### 12. For tool authors: what the canaries recorded since 0.9.45

The tests that pin what operator tooling depends on ([compatibility.md](compatibility.md); AGENTS.md "Canaries for operator tooling") were written after `0.9.45` and have been changed on purpose only as follows. Everything else in them is unchanged, so a tool that read and wrote those tables, columns and files before still does.

- **`SchemaContract.tsv`** (the 22 tables and every column's type; additive changes pass): three lines changed, all widenings: `offlines.binaryBucket` from `varchar(45)` to `text` (core 2), `offlines.fromAgentName` from `varchar(36)` to `varchar(64)` (core 6) and `agents.agentIP` from `varchar(16)` to `varchar(45)` (core 11; `LoginHistory.session_ip` widens with it and is not in the contract). Added without a changed line: `users.passwordHash2`, `passwordScheme` and `passwordMarker` (core 1), the `schema_version` table, `offlines.id` as primary key with four more columns (core 6) and the tables of the later upgrades ([rows 1, 2](compatibility.md)).
- **`TextColumns.tsv`**: 49 text columns changed character set from `utf8` to `utf8mb4` with `utf8mb4_unicode_520_ci` (core 5, rdb 1), 28 of them columns the toolkit reads or writes; types, lengths and defaults are the same ([row 1](compatibility.md)); core 19 does the same for account and region names ([rows 36, 37](compatibility.md)).
- **`WebsiteAccountTests`** (an account the toolkit registers logs in, resets and blocks as it expects): its cases and assertions are unchanged; its logins now run through the grid login only, because standalone mode is gone ([rows 2, 14](compatibility.md)). `PasswordStorageTests` is the new canary for the Argon2id upgrade.
- **`LaunchLineTests`** (`--inimaster=..\Halcyon.ini --inifile=Region.ini`): kept passing on the TOML loader (it builds its switches through the loader's `CreateArgumentSource`), which reads the old `.ini` files with a warning ([row 4](compatibility.md)). **`RegionLoaderWebServerTests`** and **`EconomyTests`** were not changed on purpose ([rows 3, 5](compatibility.md)).
- **`OfflineMessagesTests` and `ToolkitOfflineStatements`**: the toolkit's offline page runs its four statements verbatim on the extended `offlines` table ([rows 1, 28](compatibility.md)).
- **Canaries added for changes that were made on purpose**: `AdminApiToolkitRecipeTests` and `AdminApiNoConsoleTests` (the grid manager's three actions through the admin API; the removed console answers `404`), `ObsoleteSettingsTests` (settings ignored with one warning), `GridModeSettingTests`, `CapabilityCanaryTests` with `capability-names.txt` (a capability is added on purpose) ([rows 9, 11, 14, 19](compatibility.md)).

## What 10.0.0 changes for a script

Every change a script can see, grouped, one line each, with the item that holds the table of before and after answers. **A script that has been saved keeps running**: the function table only grew (no existing number moved), and the program a script was saved on keeps being the program it runs ([the compiler-output item](#scripts-carry-a-compiler-output-version-a-saved-script-state-keeps-running-on-the-program-it-was-saved-on-adr-0047), [row 68](compatibility.md)). What changes is what some calls answer, what a recompile accepts, and how things move. A script with no emoji, no rare CJK, no physical objects and no JSON sees almost nothing. Scripts written for Second Life that scale impulses by `llGetMass()` are unaffected by the physics changes; **a script that applies a fixed impulse, force or torque number is not supported** (below).

### The version a script reads

- `llGetEnv("sim_version")` is three fields, `10.0.0` (it had four, `0.10.0.9999`); `short_version` and `long_version` are `Halcyon 10.0.0`; `DATA_SIM_RELEASE`, the `llHTTPRequest` user agent (`Halcyon LSL/10.0.0 (Mozilla Compatible)`) and the status replies carry the same. A check written for the old numbering (`major == 0`) needs rewriting ([item](#the-version-is-1000-three-fields-no-revision-and-the-interface-version-is-the-major-handoff-brief-65-r1), [row 59](compatibility.md)).

### New functions and constants

- **26 Second Life functions Halcyon lacked**, table entries 549 to 574: `llOrd`, `llChar`, `llReplaceSubString`, `llHash`, `llXorBase64`, `llList2ListSlice`, `llListFindStrided`, `llListFindListNext`, `llListSortStrided`, `llComputeHash`, `llHMAC`, `llSHA256String`, `llsRGB2Linear`, `llLinear2sRGB`, `llGetInventoryDesc`, `llGetObjectLinkKey`, `llName2Key`, the day, region day and time-of-day functions, and the sun and moon rotations ([item](#lsl-gap-check-26-new-functions-nothing-to-run), [row 43](compatibility.md)); `llGetRegionSunDirection`, `llGetMoonDirection` and `llGetRegionMoonDirection` are entries 575 to 577 ([item](#lsl-behaviour-changes-what-a-script-now-sees-handoff-brief-67), [row 72](compatibility.md)).
- **Link sound**: `llLinkPlaySound`, `llLinkStopSound`, `llLinkSetSoundQueueing`, `llLinkSetSoundRadius` and `llLinkAdjustSoundVolume` (590 to 594), the constants `SOUND_PLAY`, `SOUND_LOOP`, `SOUND_TRIGGER`, `SOUND_SYNC` and `PRIM_COLLISION_SOUND`, and four sound functions that used to answer "not implemented" and work now: `llLoopSoundMaster`, `llLoopSoundSlave`, `llPlaySoundSlave` and `llTriggerSoundLimited` ([item](#lsl-link-sound-five-new-functions-four-that-did-nothing-now-work-nothing-to-run), [row 113](compatibility.md)).
- **PBR from LSL**: `llSetRenderMaterial`, `llSetLinkRenderMaterial`, `llGetRenderMaterial`, `llSetLinkGLTFOverrides`, `llIsLinkGLTFMaterial` (543 to 547), the rules `PRIM_RENDER_MATERIAL` and `PRIM_GLTF_*` and their constants ([item](#pbr-materials-lsl-nothing-to-run-handoff-brief-17-stage-f), [row 31](compatibility.md)). **Animated mesh**: `llStartObjectAnimation`, `llStopObjectAnimation`, `llGetObjectAnimationNames` (540 to 542; [row 23](compatibility.md)).
- **`llSetEnvironment`** and its constants (`SKY_*`, `WATER_NORMAL_TEXTURE`, the `ENV_*` returns); `llReplaceAgentEnvironment` is not available. It needs region upgrade 3 ([item](#llsetenvironment-run-region-database-upgrade-3-handoff-brief-16), [EEP](#extended-environments-eep-region-upgrade-2-handoff-brief-16), [row 40](compatibility.md)).
- **Controls of the air and the sea**: `halSetFluidModel` and `halGetFluidModel`, and the pairs for the air pressure coefficient, air skin friction, liquid drag, static friction and rolling resistance, with `HAL_DEFAULT` and the seven fluid-model bits ([item](#realistic-physics-the-wind-and-the-controls-handoff-brief-79c), [row 91](compatibility.md)).
- **New names are `hal...` and `HAL_...` only** ([the guide's deprecations](#11-after-100-the-deprecations)).
- The script editor of the target viewers loads Halcyon's own keyword file, so it colours and describes `iw*`, `bot*` and `hal*` and no longer knows Second Life functions Halcyon does not have ([item](#the-script-editor-knows-halcyons-functions-nothing-to-run-handoff-brief-20-session-c), [row 33](compatibility.md)).

### Answers that changed to Second Life's

- **The JSON functions** read what Second Life reads and write well-formed JSON: single quotes are read, numbers and documents come back as written (`1.50` stays `1.50`), an integer past 32 bits clamps, `llList2Json` writes floats with six decimals and escapes `/`, `llJsonSetValue` replaces the wrong-kind node instead of doing nothing; a compare against a literal written for the first builds needs a float compare ([item](#lsl-behaviour-changes-the-json-functions-script-visible-nothing-to-run-handoff-brief-68), [row 72](compatibility.md)).
- **The numbers and lists** ([item](#lsl-behaviour-changes-what-a-script-now-sees-handoff-brief-67), [row 72](compatibility.md)): `(float)"nan"` and `"inf"` are NaN and infinity (not 0.0); `llEscapeURL` writes a hyphen as `%2D`; `llXorBase64` reads each input up to its first non-base64 character; `llList2ListSlice`, `llListFindStrided`, `llListFindListNext` and `llListSortStrided` take Second Life's edge cases; `llGetSunDirection` follows the day; `llGetObjectAnimationNames` lists a built-in animation by its key.
- **A string is a string**: `llGetListEntryType` says `TYPE_KEY` only for an entry the script made a key (before, any entry that looked like a UUID), and `TYPE_STRING` for the rest. A PBR read gives `""` for a value the face does not override and the texture's key for a texture; `llSetRenderMaterial(NULL_KEY, face)` keeps the override's transforms; `llSetLinkRenderMaterial(1, ...)` on a one-prim object does nothing ([item](#uuid-looking-strings-stay-strings-and-a-pbr-material-reads-as-second-life-reads-it-handoff-brief-69), [row 73](compatibility.md)).
- **Names**: `llGetDisplayName` and `llRequestDisplayName` answer the display name, `llGetUsername` and `llRequestUsername` the lower-case user name (`ada.lovelace`, `joe`), a bad key answers an empty string; compare with `llKey2Name` for "First Last" ([item](#lsl-names-llgetdisplayname-and-llgetusername-answer-what-second-life-answers-script-visible-nothing-to-run), [display names](#display-names-run-core-upgrade-16-one-new-settings-section-handoff-brief-20), [row 24](compatibility.md)).
- `llScriptProfiler` profiles only for exactly `PROFILE_SCRIPT_MEMORY` ([item](#llscriptprofiler-starts-profiling-only-for-exactly-profile_script_memory)).
- **A recompile rejects what it used to compile wrongly**: a relational operator between two keys, vectors, rotations or lists, and an assignment to a predefined constant, are now errors; a stored script keeps its bytecode and is affected only when its source is compiled again ([item](#phlox-rejects-scripts-it-used-to-compile-wrongly)).
- **`serverside_object_permissions` defaults to `true`**, so a script's `llSetEnvironment`, and every estate and parcel test, is checked ([item](#security-serverside_object_permissions-now-defaults-to-true-review-of-llsetenvironment), [row 41](compatibility.md)).

### Strings, names and limits in code points

- A string is counted and cut in **code points**, as in Second Life: `llStringLength` of an emoji is 1 (it was 2), `llGetSubString`, `llDeleteSubString`, `llInsertString`, `llSubStringIndex` and `iwSubStringIndex` index by code point, `llOrd` and `llChar` take code points, an emoji is never cut ([item](#lsl-behaviour-changes-strings-are-counted-and-cut-in-code-points-handoff-brief-80), [rows 80, 81](compatibility.md)). A script with no character above U+FFFF sees no difference; one that counted two for an emoji must count one.
- `llStringTrim` removes ASCII white space only (a no-break space stays); `llUnescapeURL` turns each byte that is not UTF-8 into `?` ([rows 82, 83](compatibility.md)).
- An object's name is at most 63 code points and a description 127 (Second Life's limits are bytes); an inventory item's and folder's name and description are limited in code points too ([item](#an-objects-name-and-description-are-limited-in-code-points-not-bytes-handoff-brief-70), [row 84](compatibility.md)).

### Physics: realistic physics changes what a body does

**Halcyon's physics uses real numbers instead of Second Life's.** The items hold every table; the before and after numbers a script is most likely to meet:

**A prim and a linkset** ([items](#lsl-behaviour-changes-realistic-physics-the-world-handoff-brief-79a), [rows 85, 86, 87, 88, 89, 90](compatibility.md))
- **Mass is real.** Materials have the density of what they are made of: stone 2700, metal 7850, glass 2500, wood 600, flesh 1050, plastic 1200, rubber 1150 kg/m^3, where every material was 1000 (and before that the old PhysX multiples). A stone object is 2.7, a metal one 7.85 and a wooden one 0.6 times as heavy as before; `llSetPhysicsMaterial(DENSITY, ...)` takes 0.1 to 22587 (it was 1 to 22587; outside it is refused whole, as in Second Life) so a balloon can be lighter than air ([rows 75, 85](compatibility.md); [density item](#lsl-behaviour-changes-mass-density-and-material-of-a-prim-handoff-brief-74)). A hollow prim's mass is its hollowed volume's: 7.3 kg for a wooden 0.5 m box hollowed to 0.95, where it was 75 ([row 86](compatibility.md)). `llGetMass()` answers kilograms.
- **`llGetMass()` in a child prim** is that prim's own mass (it answered infinity); `llGetObjectMass(key)` of a child is that child's mass; a root's is the whole linkset ([item](#lsl-behaviour-changes-the-mass-of-a-linkset-and-of-a-child-prim-handoff-brief-75), [row 76](compatibility.md)).
- **`llSetPhysicsMaterial` changes the calling prim alone** for every value its mask names (gravity, restitution and friction went to every prim of the linkset): a script that made a whole object slippery from the root must now run in each prim ([item](#lsl-behaviour-changes-llsetphysicsmaterial-changes-the-calling-prim-alone-handoff-brief-77), [row 77](compatibility.md)). `STATUS_BLOCK_GRAB` blocks a grab that lands on the prim that holds the script, `STATUS_BLOCK_GRAB_OBJECT` every prim of the object, `STATUS_ROTATE_*` set from a child locks the body, and the viewer's physics-shape edit acts on the selected prim ([item](#lsl-behaviour-changes-the-grab-flags-the-axis-lock-and-the-viewers-physics-shape-edit-follow-the-calling-prim-rule-handoff-brief-78), [row 78](compatibility.md)).
- **On a physical object nobody has selected, `llSetRot`, `llSetRegionPos` (which answers 0), `PRIM_POSITION`, `PRIM_ROTATION` and `PRIM_SIZE` do nothing**, as in Second Life; turn physics off, place it, turn it on, or use `llMoveToTarget` or an impulse. `llSetTorque` works and acts every step ([item](#lsl-behaviour-changes-the-position-rotation-and-size-setters-of-a-physical-object-handoff-brief-72), [row 74](compatibility.md)).
- **A fixed-number impulse, force or torque is not supported**: mass is in kilograms and no longer 1000 per cubic metre, so a fixed number moves a stone object 2.7 times and a wooden one 0.6 times as far as before; `llApplyImpulse` has no cap (it was cut at 20000) and a body is held to 500 m/s. A `llSetForce` or hover set from the old mass is wrong until the script sets it again ([rows 85, 87](compatibility.md)).
- **Friction and bounce**: static friction holds a thing until it slips (a box on a wooden ramp holds to 26.6 degrees; it slid at 30), dynamic friction slides it, from a pair table and the geometric mean for other pairs; a wooden ball dropped 2 m on the terrain bounces about 0.30 m (0.175 before); the spin limit is 100 rad/s (it was 28) and a round body has rolling resistance, so a ball rolls to a stop ([rows 85, 88](compatibility.md)). The viewer's physics panel sets density, friction and gravity (only the restitution took effect before) ([row 87](compatibility.md)). A prim that goes phantom keeps its physics properties ([row 90](compatibility.md)).
- **Earlier fixes kept from the old engine**: an avatar's push of a prim is bounded, what a script sends a prim while it is being linked is applied, an axis lock holds from the first step, vehicles that turn toward their velocity while pitched and yawed move a little differently ([item](#physics-behaviours-kept-from-physx-are-fixed), [item](#avatars-what-the-region-reports-about-one-that-pushes-against-something-and-on-slopes)).

**Linking** ([item](#linking-a-very-large-set-is-fast-and-a-link-past-the-256-hull-cap-alerts-once-with-a-count-handoff-brief-85), [row 97](compatibility.md))
- **`llCreateLink` of a group of many prims, a viewer's link and `llBreakLink(LINK_ROOT)`'s rebuild cost time in proportion to the size of the set** (it was its square); link numbers, order and weights are unchanged. A physical object linked past 256 convex hulls (hulls, not parts) stays physical with the extra children out of its body, its Physics flag stays set (`llGetStatus(STATUS_PHYSICS)` answers `TRUE`; it answered `FALSE`), and its owner gets one alert with the count.

**The air, the sea and the wind** ([items](#lsl-behaviour-changes-realistic-physics-the-world-handoff-brief-79a), [wind](#realistic-physics-the-wind-and-the-controls-handoff-brief-79c), [rows 89, 91, 96](compatibility.md))
- **The air acts on every physical object that is not a vehicle**: drag by shape (a 1 m stone cube has a terminal speed of about 200 m/s, a 1 m wooden sheet falls flat at 9 m/s), lift, the torque that turns an arrow point-first, spin decay and the Magnus force on a spun ball; the air thins with height. A body lighter than the air rises (a 1 kg/m^3 cube rises below 2064 m). Jolt's damping stays for vehicles. A body in the **sea** (salt water, 1025 kg/m^3, to the region's water height) floats or sinks by its material (wood floats 59% under, stone and metal sink) and drifts with the current.
- **`llSetBuoyancy`**: a nonzero value is the object's whole buoyancy; the gravity multiplier scales the object's own weight and nothing else.
- **The wind is on, low, and acts on objects**: the default is 1.0 to 2.0 m/s (`avg_strength` 1.5, `var_strength` 0.4; it was a mean of 5 and a variation of 5, up to 11.7 m/s, felt only by the viewer and by vehicles that react to wind); the sea's current is a setting (`avg_water_strength`, `var_water_strength`, default 0.2 and 0.2); `ConfigurableWind`'s defaults fell to Zephyr's ([item](#configurablewinds-default-wind-falls-to-zephyrs-handoff-brief-81), [row 96](compatibility.md)). A light object that falls or floats is blown; a script switches the wind off for an object with `halSetFluidModel(HAL_FLUID_AIR_WIND, FALSE)`.

**An avatar** ([item](#lsl-behaviour-changes-realistic-physics-the-avatar-handoff-brief-79b), [rows 79, 92, 93, 94, 95](compatibility.md))
- **Mass comes from the appearance sliders**: 67.8 kg with every slider in the middle, 22.7 kg at the minimum, 166.3 kg at the maximum (`llGetObjectMass(avatar)` was 94.43 kg for each metre of height, 150 kg at 1.59 m; before that about 9 kg, [item](#lsl-behaviour-changes-llgetobjectmass-of-an-avatar-follows-its-height-handoff-brief-76)). `llPushObject` on an avatar gives about seven times less speed; a pushed avatar on the ground slows at a steady 5.9 m/s^2; a falling avatar feels the air's drag and falls at about 58 m/s (it was held to 55).
- **The gait comes from the legs**: walking speed is sqrt(0.25 g L) with L the hip height, 1.57 m/s at the middle (it was 3.86), running twice that, 3.14 m/s, flying 15.36 m/s as before; a jump is half the hip height, 0.50 m at the middle (0.01 to 0.36 m before), and the viewer's walk animation plays at about half its old rate. **Step-up is a third of the hip height** (0.30, 0.45 and 0.60 m measured), so **prim stairs with tall risers can no longer be walked up** (a riser of 0.18 m or less always works). Walking into a physical prim pushes with at most the foot's grip, 465 N at the middle: a crate of about 90 kg of wood on the terrain is not moved.
- A bot's speed (`SpeedModifier`) multiplies the gait's speed.

**An avatar is a body in the world** ([item](#lsl-behaviour-changes-realistic-physics-the-avatar-is-a-body-in-the-world-handoff-brief-79d), [rows 109, 110, 111, 112](compatibility.md))
- **A physical object that hits an avatar moves it, by both masses**, and `llGetVel` of the avatar shows it: a 100 kg crate at 2 m/s carries a 70 kg avatar along at 1.5 m/s, a 10 kg box at 5 m/s gives it 0.8 m/s, a small ball hardly anything. The object rebounds as off a person, not as off a wall. A script that presses an object into an avatar with a force over about 465 N pushes it; below that the avatar holds.
- **An avatar keeps its momentum in the air**: turning flight off at speed, running off a ledge and a jump all carry on ballistically, and `llGetVel` shows the speed (it showed none after flight was turned off); the avatar slides a little on landing. **An avatar that is not on the ground gives what it moves its momentum**: a flying avatar moves a heavy crate it flies into.
- **A still avatar holds on a slope** below 33 degrees on the terrain (31 on wood) and slides down above it; it can still walk up it. **An avatar sitting on the ground is held**: slopes, other avatars, prims and **`llPushObject` do not move it**. An avatar standing on a moving physical platform rides it from the first touch.
- **Avatars push avatars by mass** (a heavy one moves a light one; two of the same mass push one along at a walk when the one pushed has no key down), and **flying ends on a landing**, not on a touch.
## 10.0.0: the items

One item for each deliberate change since `0.9.45` that an operator, a scripter or the tooling an operator runs can see, newest first. The guide above links every one of them from the step where it matters; a change adds its item here in the same commit. The next release's items go under a heading `## 10.1.0: the items` above this one.

### The default skies take the cloud values measured in a Second Life day cycle (handoff brief 103)

[row 108](compatibility.md). **Nothing to run on a new grid**; no database upgrade, no setting. **A grid that stored the default sky, the default day cycles or the five presets keeps serving their old content until the operator deletes them** (below). The owner read the cloud, sun, moon and atmosphere values of one Second Life day cycle in its sky editor (facts, no asset copied) and Halcyon's skies now carry the cloud ones and the night's moon and stars.

- **What changed.** In every sky Halcyon makes (the default sky and day cycle of both versions, the five presets): `cloud_scale` 0.4199 (was 0.4), `cloud_shadow` 0.2699 (was 0.25), `cloud_variance` 0, `cloud_pos_density1` (1, 0.526, 1) and `cloud_pos_density2` (1, 0.526, **0.12**) (both were (1, 0.5, 1)), and **`cloud_scroll_rate` (0.2, 0.01) (was (0.25, 0.02)): the viewer's own default**. The night keyframe (and the Midnight preset) has `cloud_pos_density1` z 0.88, `moon_brightness` 0.5 (was 0.8) and `star_brightness` 500 (was 250). The other hours' moon and star values are unchanged. The scroll is one constant (`DefaultEnvironments.CloudScrollRate`). The owner's Second Life cycle reads (0, 0), but the viewer scrolls only the large layer (`cloud_pos_density1`) through the fixed detail layer, so a non-zero scroll is what makes Second Life's lower clouds reform; (0.2, 0.01) is the viewer's own default and the owner may choose another value.
- **Why.** The cloud shader adds a read of the cloud texture at sixteen times the frequency weighted by `cloud_pos_density2` z (the sky editor's Detail D). Halcyon's skies had 1 (the viewer's code default), the measured value is 0.12, so the layer where a repeat of the texture shows was at full strength against 12 percent ([environment.md](environment.md#why-the-clouds-are-as-they-are)).
- **What an operator who already stored the old settings has to do (or not).** The settings assets keep their ids (the content is unreleased, as in briefs 100 and 102) and an asset store never replaces one, so delete from the asset store itself (**Halcyon has no command or admin route that deletes an asset by id**), restart a region so the sets store what they now hold, and clear the viewer's texture cache. The ids are the settings assets of [the cloud noise item](#the-cloud-noise-is-a-finer-broader-texture-under-a-new-id-handoff-brief-102), now also because the cloud values changed: the default sky, version 2, `f3c17b89-6e71-5833-b1cd-992a5df4fa4a`; the default day cycle, version 2, `44928d3b-c6de-5c5f-8d76-7c349e8cf782`; the first release's sky `7b3a4999-6a36-5378-879c-a5bf2557841f` and day cycle `513448de-c4fb-55a6-8207-0588766a03f2`; and the five presets, `01e41537-ff51-2f1f-8ef7-17e4df760bfb`, `c46226b4-0e43-5a56-9708-d27ca1df3292`, `6c83e853-e7f8-cad7-8ee6-5f31c453721c`, `084e26cd-a900-28e8-08d0-64a9de5c15e2` and `8a01b97a-cb20-c1ea-ac63-f7ea84ad0090`. A region that saved its own environment keeps its own values. A grid that stored none of these, and a new grid, has nothing to do.

### The cloud noise is a finer, broader texture under a new id (handoff brief 102)

[row 107](compatibility.md). **Nothing to run on a new grid**; no database upgrade, no setting. **A grid that stored the old noise, and the skies that name it, keeps serving them until the operator deletes them** (below). Found by the owner's walk of 2026-11-27 (the same viewer, the cache cleared for each world, Halcyon against Second Life at night): Halcyon's cloud layer showed the same soft dark blobs again and again across the sky with crisp edges, and Second Life's showed no repeat. The sky settings were not the cause (the default sky's cloud scale, densities, scroll and shadow are the viewer's own defaults or within a hair of them); the texture was.

- **Why it repeated.** The viewer's cloud shader samples the one texture twice, once about one tile across the cloud dome and once at sixteen times that frequency (about fifteen tiles across the dome), adds the two, multiplies the sum by ten and smooths it ([environment.md](environment.md)): whatever the tile holds is repeated fifteen times over the sky, and a narrow range of the texture values turns into a hard edge. The first generator's noise was **256 by 256, five octaves of 8 to 128 cells with a standard deviation of 0.17, built on a weak one-round integer hash**: its lattice rows were alike, which showed as a cross of bright spots at every eighth of the tile, nearly half of its variance sat in one band of feature size, and under a seventh of the sky was in the gradual part of the shader's ramp.
- **What Halcyon ships now.** A new noise, `SkyTextures.CloudNoise`, **512 by 512** (93 365 bytes; 1024 by 1024 would be about four times that, and the viewer shows the second sample shrunk about seven to one, so the extra detail would not be seen): seven octaves of periodic gradient noise of 2 to 128 cells with weights 0.4, 0.6, 0.85, 1, 0.65, 0.3 and 0.12, each octave's lookup moved by two fields of the octave below it (domain warping), a well mixed hash, a standard deviation of 0.10, the same grey in all three channels as before (the shader reads the red one), a bare codestream in the layout a viewer decodes. The repeat, measured as the root mean square of the autocorrelation at shifts of a half, a quarter and an eighth of the tile, falls from 0.194, 0.123 and 0.094 to 0.060, 0.062 and 0.055, and the share of the variance in the busiest band of feature size from 0.44 to 0.28; the share of the sky in the gradual part of the shader's ramp rises from 0.15 to 0.25. How it is made is in [environment.md](environment.md#the-texture-ids-a-sky-names) and where it comes from in [asset-provenance.md](asset-provenance.md).
- **A new id.** An asset store never replaces an asset by id, and a grid stored the old noise, so the new one has its own id, `ac0087d7-7494-56c7-87c9-fa57a060731d` (a version 5 name, `texture:cloud-noise:2`, inside Halcyon's namespace, as the other four). `EnvironmentPresetsAssetSet` no longer lists `b49c653b-99f8-530a-8980-788734103cea`. Every sky Halcyon ships names the new id: the default sky and day cycle (version 2), the five presets, and the first release's sky and day cycle (version 1, changed in place for the reason brief 100 gave: no release holds it). The first release's cloud id `dc4b9f0b-d008-45c6-96a4-01dd947ac621` (`TexturesAssetSet/cloud.jp2`, which no sky names now) holds the same new file in this build.
- **What an operator who already stored the old entries has to do (or not).** **Halcyon has no command or admin route that deletes an asset by id** (neither `halcyon-admin` nor the admin API has one), so delete from the asset store itself (the asset server's own tools, or the file in the local asset directory), restart a region so the sets store what they now hold, and clear the viewer's texture cache. The ids:
  - The old noise, no longer shipped (delete it so it is no longer served): `b49c653b-99f8-530a-8980-788734103cea`. Until the settings assets below are deleted, a sky stored by the old build still names it, so **delete the old noise only after them**.
  - Settings assets that name the old noise and are stored under ids that did not change (delete them so a region stores the new content, which names the new id): the default sky, version 2, `f3c17b89-6e71-5833-b1cd-992a5df4fa4a`; the default day cycle, version 2, `44928d3b-c6de-5c5f-8d76-7c349e8cf782`; the first release's sky `7b3a4999-6a36-5378-879c-a5bf2557841f` and day cycle `513448de-c4fb-55a6-8207-0588766a03f2`; and the five presets, `01e41537-ff51-2f1f-8ef7-17e4df760bfb`, `c46226b4-0e43-5a56-9708-d27ca1df3292`, `6c83e853-e7f8-cad7-8ee6-5f31c453721c`, `084e26cd-a900-28e8-08d0-64a9de5c15e2` and `8a01b97a-cb20-c1ea-ac63-f7ea84ad0090`.
  - Halcyon's own id that may hold the first noise (delete it to store the current one): `dc4b9f0b-d008-45c6-96a4-01dd947ac621`, which the login response still names for legacy viewers.
  - A region that saved its own environment (a day cycle or sky edited in a viewer) keeps naming whatever noise it named; it shows the old noise while that is stored and a missing-texture placeholder once it is deleted. Edit its cloud texture to the new id.
  - A grid that stored none of these, and a new grid, has nothing to do.
- **What an operator can see.** One new asset in the asset store (the noise, under its new id), one asset no longer in the set, the changed `cloud_id` in the settings assets above, a larger `cloud-noise.j2c`, `cloud.jp2` (twice) in the texture sets, and the changed entry of `tests/Halcyon.Framework.Tests/Fixtures/library-and-asset-set-ids.txt`.

### The water normal map is Halcyon's own, and nothing is stored under the id a viewer has built in for its water (handoff brief 100 item 6)

[row 106](compatibility.md). **Nothing to run on a new grid**; no database upgrade, no setting. **A grid that stored the old file keeps serving it until the operator deletes it** (below). The same owner decision as [the sky's](#the-sky-names-halcyons-own-five-textures-and-nothing-is-stored-under-an-id-a-viewer-has-built-in-handoff-brief-100) (2026-11-27): the 404s are the cost of not serving another party's id and not corrupting the texture caches of other grids.

- **Why.** A viewer has the id of its default water normal map built in (`822ded49-9a6c-f61c-cb89-6df54f42cdf4`), and its texture cache is one directory keyed by the id alone, shared by every grid. Halcyon stored a file under it and its default water named it, so that file sat in a resident's cache and was drawn in the default water of a different grid, and the id is not Halcyon's to use. The brief 100 sky item missed it.
- **What Halcyon ships now.** A normal map drawn by Halcyon (`WaterTextures.NormalMap`), under Halcyon's own id `60c1bc21-3363-5e73-a52b-06e527c48a78` (a version 5 name, `texture:water-normal:1`, inside Halcyon's namespace, as the sky's textures), in `EnvironmentPresetsAssetSet/water-normal.j2c`: 256 by 256, three components as the file it replaces had, a bare codestream in the layout a viewer decodes (brief 94's guards pass for it), soft overlapping waves that tile without a seam (how it is drawn is in [environment.md](environment.md#the-texture-ids-a-sky-names)). The default water (`calm-water.llsd` of the first release's set and the water frame of both day cycles) names it; the water's own asset id (`bba468d9-d840-557b-825f-eba336ecb704`) and the day cycles' ids did not change. The first release's set was changed in place for the reason brief 100 gave for the sky: no release holds it. A legacy Windlight row that names the viewer's id converts to Halcyon's own normal map, and any other id a row names is kept. `5748decc-f629-461c-9a36-a35a221fe21f` (the blank texture, the water's `transparent_texture`) **stays**: it is the documented `TEXTURE_BLANK` constant of LSL, which scripts name.
- **What a viewer shows where it uses its own default water.** A viewer's built-in default water, a water converted from a Second Life file and a water saved from Second Life name the viewer's own id, and Halcyon has nothing under it: the asset request is a `404` and the viewer's normal-map slot for the water is missing (what it draws then is the viewer's choice, not Halcyon's). **This is expected and not an error.** Halcyon's own water (the region's default, the library's Settings folder and the day cycles) names Halcyon's normal map and shows it. A water whose stored copy names the viewer's id (for instance a region's own day cycle saved from the default water earlier) keeps naming it until its normal map is edited to the id above.
- **What an operator who already stored the old file has to do (or not).** The asset store never replaces an asset and never removes one by id, and **Halcyon has no command or admin route that deletes an asset by id** (checked again: neither `halcyon-admin` nor the admin API has one), so delete from the asset store itself (the asset server's own tools, or the file in the local asset directory), restart a region so the sets store what they now hold, and clear the viewer's texture cache. The ids:
  - Not Halcyon's to serve: `822ded49-9a6c-f61c-cb89-6df54f42cdf4` (the old normal map).
  - Settings assets that name the old id and are stored under ids that did not change (delete them so a region stores the new content): the default water `bba468d9-d840-557b-825f-eba336ecb704`, the default day cycle (version 2) `44928d3b-c6de-5c5f-8d76-7c349e8cf782` and the first release's day cycle (version 1) `513448de-c4fb-55a6-8207-0588766a03f2` (which [the sky item](#the-sky-names-halcyons-own-five-textures-and-nothing-is-stored-under-an-id-a-viewer-has-built-in-handoff-brief-100) already lists for its own reason).
  - Settings assets regenerated in place under unchanged ids (delete them so a region stores the new content, which names Halcyon's own texture ids): the default sky, version 2, `f3c17b89-6e71-5833-b1cd-992a5df4fa4a`, which a library item and a new region use. A grid that stored an earlier copy keeps one that names the old bloom (`3c59f7fe-...`, a `404` now) and the first release's cloud. The version 1 sky and day cycle, the default water and the version 2 day cycle are listed above and in the water item.
  - A grid that stored none of these, and a new grid, has nothing to do.
- **What an operator can see.** One new asset in the asset store (the normal map, under its new id), one asset no longer in the texture set, the changed `normal_map` of the water in the three settings assets above, and the changed entries of `tests/Halcyon.Framework.Tests/Fixtures/library-and-asset-set-ids.txt`. [docs/asset-provenance.md](asset-provenance.md) says where the image comes from.

### The sky names Halcyon's own five textures, and nothing is stored under an id a viewer has built in (handoff brief 100)

[row 105](compatibility.md). **Nothing to run on a new grid**; no database upgrade, no setting. **A grid that stored the old entries keeps serving them until the operator deletes them** (below). Owner decision, 2026-11-27: the 404s are the cost of not serving another party's ids and not corrupting the texture caches of other grids.

- **Why.** A viewer has the ids of its default sky textures built in (the moon, the cloud noise, the star bloom, the rainbow, the halo and the sun), and its texture cache is **one directory keyed by the id alone, shared by every grid** it visits. A picture Halcyon served under one of those ids sat in a resident's cache and was drawn in the default sky of a different grid, and the ids are not Halcyon's to use. A sky Halcyon ships now names ids Halcyon made, and Halcyon serves nothing under the viewer's.
- **What every sky names now.** The default sky and day cycle (version 2), the five presets, and the first release's sky and day cycle (version 1, see below) all name: star bloom `22b8a443-20a6-52e1-9c6e-3b6ee897e5eb`, halo `6b75aad1-9104-5419-9b0e-5dfb90faa342` and rainbow `fe784f4a-c6c3-57bf-933c-d5668547eb84` (new: version 5 names inside Halcyon's namespace, `DefaultEnvironments`, stored in `EnvironmentPresetsAssetSet`, drawn by `SkyTextures`), the cloud noise `b49c653b-99f8-530a-8980-788734103cea` (since replaced by a finer noise under `ac0087d7-7494-56c7-87c9-fa57a060731d`: [row 107](compatibility.md)) and the moon `ec4b9f0b-d008-45c6-96a4-01dd947ac621` (an older id, unchanged; the moon is the texture set's `moon.jp2`). The sun has no texture and keeps the null id. The skies named **no** `halo_id` and `rainbow_id` before, so the viewer used its own: they are named now. The Halcyon bloom, halo and rainbow images are the ones of brief 93, regenerated under their new ids (the pixels and the bytes did not change: a file's id is its only change).
- **What was removed from the asset sets.** `EnvironmentPresetsAssetSet` no longer stores anything under `d07f6eed-b96a-47cd-b51d-400ad4a1c428` (moon), `12149143-f599-91a7-77ac-b52a3c0f59cd` (halo), `11b4c57c-56b3-04ed-1f82-2004363882e4` (rainbow) or `1dc1368f-e8fe-f02d-a08d-9d9f11c1af6b` (cloud noise), and `TexturesAssetSet` no longer holds `3c59f7fe-9dc8-47f9-8aaf-a9dd1fbc3bef` (the star bloom; its file `IMG_BLOOM1.jp2` is now `bloom.j2c` in `EnvironmentPresetsAssetSet`, under the bloom's own id). The viewer's five sky preset ids (the `Sunrise`, `Midday`, `Midday (Legacy)`, `Sunset` and `Midnight` **settings** assets) are a different matter and stay: a viewer's World, Environment menu loads those by id and says so when the grid has nothing there; they hold Halcyon's own skies. A test (`ViewerBuiltInTextureIdsTests`) lists the viewer's six texture ids once and fails if any asset set entry, settings asset, library file or asset file name holds one.
- **What a viewer shows where it uses its own default sky.** A viewer's built-in default sky, a sky it converts from a legacy Windlight file and a sky saved from Second Life name the viewer's own ids, and Halcyon has nothing under them: the asset request is a `404`, the viewer logs a fetch failure for each and shows its missing-texture placeholder or nothing in those slots (that is the viewer's choice, not Halcyon's). **This is expected and not an error**; Halcyon's own skies (the region's default, the library's Settings folder, World, Environment's presets) name Halcyon's textures and show them. A grid that wants a sky saved from Second Life to show Halcyon's textures edits the sky's five texture ids to the ones above.
- **The first release's sky and day cycle (version 1) were changed, because "frozen" did not bind.** `EnvironmentAssetSet` holds version 1 (`7b3a4999-6a36-5378-879c-a5bf2557841f` and `513448de-c4fb-55a6-8207-0588766a03f2`). It was called frozen so that a stored environment or an item that names it keeps working, and an asset store never replaces an asset by id. But it was introduced on the 10.0 development line (brief 16, 2026-11-19), no release holds it (the last release, `0.9.45`, has no settings assets and this guide starts there), and the asset ids did not change, so nothing that names it is broken: its files now name the same five texture ids as version 2. **A grid that already stored version 1 keeps its stored copy**, which names the old bloom (`3c59f7fe-...`, a `404` after this change) and the cloud and moon of the first release; to store the new content, delete those two settings assets and restart a region.
- **What an operator who already stored the old entries has to do (or not).** The asset store never replaces an asset and never removes one by id, so on a grid that stored an older build of 10.0 or an older texture set the old entries stay in the store and **are still served** until they are deleted. **Halcyon has no command or admin route that deletes an asset by id** (checked: neither `halcyon-admin` nor the admin API has one); delete from the asset store itself (the asset server's own tools, or the file in the local asset directory), then restart a region so the set stores what it now holds, and clear the viewer's texture cache. The ids:
  - Not Halcyon's to serve (delete them so they are no longer served): `d07f6eed-b96a-47cd-b51d-400ad4a1c428`, `12149143-f599-91a7-77ac-b52a3c0f59cd`, `11b4c57c-56b3-04ed-1f82-2004363882e4`, `1dc1368f-e8fe-f02d-a08d-9d9f11c1af6b` and `3c59f7fe-9dc8-47f9-8aaf-a9dd1fbc3bef`.
  - Halcyon's own ids that may hold an older picture (delete them to store the current one): `ec4b9f0b-d008-45c6-96a4-01dd947ac621` (the moon: the 2015 import was a photograph of one moon, and every sky names this id now), `dc4b9f0b-d008-45c6-96a4-01dd947ac621` (the first release's cloud: a picture of one cloud; no sky names it now, the login response still names it for legacy viewers) and `b49c653b-99f8-530a-8980-788734103cea` (the cloud noise: a development build stored it as a JP2 file a viewer cannot decode, see [the layout item](#the-textures-halcyon-generates-are-in-the-layout-a-viewer-decodes-the-sky-textures-and-the-starter-outfits-two-are-regenerated-handoff-brief-94)).
  - A grid that stored none of these, and a new grid, has nothing to do.
- **What an operator can see.** Three new assets in the asset store (the bloom, the halo and the rainbow, under their new ids), five assets no longer in the set, the new `halo_id` and `rainbow_id` keys in every sky, and the changed entries of `tests/Halcyon.Framework.Tests/Fixtures/library-and-asset-set-ids.txt`. [docs/environment.md](environment.md#the-texture-ids-a-sky-names) says what each id is for and [docs/asset-provenance.md](asset-provenance.md) where each image comes from.

### Terrain materials: a no-copy material applies, as any texture id does (handoff brief 98)

[row 104](compatibility.md). **Nothing to run**; no setting, no database change. A rule relaxed.

- **What changed.** The estate tools' Terrain tab (`texturedetail`) used to refuse a PBR terrain material that the manager had no item of in their own inventory, or no copy permission on (ADR 0043 point 4, rule 3). It now accepts **any stored material that passes the checker**: the manager's inventory and the library are not read, and a no-copy or no-transfer material applies. The permission to change the terrain is unchanged (the estate owner, an estate manager, a god).
- **Why.** The terrain for a viewer without PBR terrain takes any texture id from an estate manager with no check, a material is shown to every viewer in view whatever its permissions, and Second Life could not be measured. The owner decided this "for now" and may reinstate the check ([ADR 0043](adr/0043-terrain-pbr.md), "Note after brief 98").
- **Unchanged.** All four slots must be materials or the whole message is refused with "The terrain materials could not be set."; an id that is not stored, is not a material, or fails the checker is refused; 10 messages a minute for each manager; a material on a prim's face keeps its own rule.

### An estate manager no longer changes the environment of a parcel it has no right on (handoff brief 98)

[row 103](compatibility.md). **Nothing to run**; no setting, no database change. A changed rule, the same for the viewer and for a script.

- **What changed.** An estate manager (and the estate owner) used to be able to change the environment of **any** parcel in the region, through the `ExtEnvironment` capability (About Land > Environment) and through `llSetEnvironment`, because the check every parcel rule shares ends in an estate-manager clause. It no longer does: a parcel's environment is changed by **a god, or, while the estate allows parcel environments, the parcel's owner or a member of the owning group holding the group power "Modify environment settings and day cycle" (power 46)**; an estate manager changes it only if one of those holds for them. Second Life behaves so (measured 2026-11-27 on group-owned land: an estate manager who is a plain member of the owning group sees every control disabled, and a script of theirs gets `-9`).
- **Unchanged.** The region's own environment is still changed by an estate manager, the estate owner and a god. A god still changes any parcel's, whatever the estate's switch says. With "Parcel Owners May Override" off a parcel's environment is still hidden and refused for everybody but a god. Every other parcel rule (land options, bans, media, and so on) still gives an estate manager the run of the region's parcels; only the environment changed.
- **Not measured.** A parcel owned by a resident (not by a group). Halcyon applies the same rule: its owner and a god.
- **What breaks.** A script of an estate manager that sets a parcel's environment on land the manager neither owns nor holds power 46 on now gets `ENV_NO_PERMISSIONS` (`-9`); a manager who needs to do it holds the group power, or is given the parcel, or asks a god. A viewer's request is refused `403` ("You may not change the environment of this parcel.").

### A group notice is kept for 14 days by default (handoff brief 97)

[row 102](compatibility.md). **Read this before the first start of the new version: a grid that never set `[Groups] NoticeTtlDays` now deletes its group notices older than 14 days at its next purge.** No database upgrade; one setting's default changed.

- **What changed.** The viewer's own notices dialog tells every resident "Notices are kept for 14 days", and Halcyon kept them for ever unless `[Groups] NoticeTtlDays` was set (its default was `0`). The default is now **14** ([configuration.md](configuration.md), [groups.md](groups.md)). A value an operator set is kept as it is, and **`0` still means for ever**. A value that is negative or not a number means the default, 14 (it meant `0`); a value above 3650 (ten years) means 3650 (it meant `0`).
- **What happens to an existing grid with no setting.** Every region runs the purge once at start-up and then daily. The first purge on the new version **deletes every notice older than 14 days** from `osgroupnotice` (500 rows at a time, on the database's clock) and logs `[GROUPS]: Removed n expired group invitations and notices`; the group's notice list and a single notice's detail stop showing older notices at once, even before the purge reaches them. The item a deleted notice carried stays in the group's inventory. **A deleted notice cannot be brought back except from a database backup** (step 1 of the guide took one).
- **How to keep your notices.** Before the new version starts, set `NoticeTtlDays = 0` in the `[Groups]` section of `Halcyon.toml` (keep them for ever) or a larger number of days (for example `365`), on every region (the setting is read by each). The start-up log says which life is in force and whether it is the default: `[GROUPS]: Group notices older than 14 days are deleted by the purge that runs at start-up and then daily (the default, as the setting is not set; ...)`.
- **Unchanged.** A group holds at most **200 notices in all**, the oldest deleted when the 201st is added; there is no per-day count. Invitations still last 90 days.

### The sky's moon, halo, rainbow and star bloom are Halcyon's own images, and the cloud and moon pictures of unknown origin are replaced (handoff brief 93)

[row 100](compatibility.md). **Superseded in part by [the item of brief 100](#the-sky-names-halcyons-own-five-textures-and-nothing-is-stored-under-an-id-a-viewer-has-built-in-handoff-brief-100): the images below are Halcyon's own and stay, but they are no longer stored under the viewer's ids (the moon `d07f6eed-...`, halo `12149143-...`, rainbow `11b4c57c-...`, bloom `3c59f7fe-...`); the skies name Halcyon's own ids.** **Nothing to run if the grid uses the shipped `AssetSets.xml`**, no database upgrade, no setting; a grid that overrides `AssetSets.xml` already adds `EnvironmentPresetsAssetSet` (step 7.6), and the new assets are in that set. [docs/asset-provenance.md](asset-provenance.md) says where every shipped binary asset comes from and which are of no recorded origin.

- **The viewers' own moon, halo and rainbow exist.** A viewer's built-in sky, a legacy sky it converts and a sky saved from Second Life ask for a moon (`d07f6eed-b96a-47cd-b51d-400ad4a1c428`), a halo (`12149143-f599-91a7-77ac-b52a3c0f59cd`) and a rainbow (`11b4c57c-56b3-04ed-1f82-2004363882e4`) by ids the viewer has built in, and drew nothing (a 404) when the grid had none. `EnvironmentPresetsAssetSet` now stores Halcyon's own under them. The **moon** is one 512 by 512 image of two discs on a transparent background, the Moon's near side large (360 pixels across, low on the left) and its far side small (154 pixels across, high on the right), projected from the global colour map of NASA's Scientific Visualization Studio "CGI Moon Kit" (public domain; credit NASA's Scientific Visualization Studio); the **halo** (a faint ring at 22 degrees around the sun) and the **rainbow** (a soft spectrum arc) are drawn by code. The default sky's own settings keep `moisture_level` and `ice_level` at 0, which turns the rainbow and the halo off.
- **The star bloom is a glow drawn by code.** The texture a viewer draws for each star, `3c59f7fe-9dc8-47f9-8aaf-a9dd1fbc3bef`, shipped in `TexturesAssetSet` as an image of no recorded origin; the file is now a soft white radial glow Halcyon draws (`SkyTextures.Bloom`). **A grid that stored the texture set before keeps the old bloom**: an asset store never replaces an asset by id. To get the new one, delete that asset from the asset store and restart a region (it is stored again from the set); nothing else uses it.
- **The first release's cloud and moon pictures are replaced; the ids and the settings assets stay.** The files `cloud.jp2` (id `dc4b9f0b-d008-45c6-96a4-01dd947ac621`, a picture of one cloud, the cause of hard-edged, tiled clouds) and `moon.jp2` (id `ec4b9f0b-d008-45c6-96a4-01dd947ac621`, a photograph of the Moon) were imported in 2015 with no recorded origin. They are now the generated seamless cloud noise and the two-disc moon image above, under the same ids, so **a new grid never holds the old pictures**, and the first release's default sky and day cycle (version 1, frozen: a stored environment, a settings item or a script that names them) show soft clouds and the new moon. **A grid that stored `TexturesAssetSet` before keeps what it stored**: an asset store never replaces an asset by id, so its `dc4b9f0b-...` and `ec4b9f0b-...` stay the old pictures until you delete those two assets from the asset store and restart a region (they are stored again from the set). The unreferenced copies of the two files in `bin/assets/HalcyonAssetSet` are replaced too.
- **What an operator can see.** Three new assets in the asset store (the moon, halo and rainbow), the bloom's file changed, the new entries of `tests/Halcyon.Framework.Tests/Fixtures/library-and-asset-set-ids.txt`.

### The textures Halcyon generates are in the layout a viewer decodes: the sky textures and the starter outfit's two are regenerated (handoff brief 94)

[row 101](compatibility.md). **Nothing to run on a new grid** (the ids in this item that are a viewer's own are no longer stored: [the item of brief 100](#the-sky-names-halcyons-own-five-textures-and-nothing-is-stored-under-an-id-a-viewer-has-built-in-handoff-brief-100)); a grid that stored the old assets keeps them until they are deleted (below). No database upgrade, no setting.

- **Why.** A viewer's JPEG 2000 reader opens its decoder as a **raw codestream** decoder (`opj_create_decompress(OPJ_CODEC_J2K)` in the viewer's `llimagej2coj.cpp`), so a **JP2 file** (the boxes `jP`, `ftyp`, `jp2h`, `jp2c` in front of the codestream) does not decode: the viewer logs `DECODE FAILED` and `Fetch failure, setting as missing` and shows its grey placeholder. Every texture Halcyon generated until now was a JP2 file (the library's own default writes one), so a real viewer showed none of them: not the moon, halo, star bloom, cloud noise or the starter outfit's shirt and trousers (the headless test viewer decodes both forms and could not tell). [docs/aperture/api.md](aperture/api.md#the-jpeg-2000-layout-a-viewer-reads) has the viewer's source lines.
- **What changed.** `Halcyon.Framework.J2K.Encode` (the one entry point, so also the textures the dynamic-texture, vector-drawing and load-image-from-URL script functions make) writes the layout the viewer decodes: a bare codestream, progression LRCP, 5 decomposition levels, 64 by 64 code blocks, 5 quality layers, one tile, the alpha as the fourth component; the reversible 5/3 for lossless, the irreversible 9/7 for the smooth pictures. The cloud noise, the halo, the rainbow, the star bloom, the moon (and the first release's cloud and moon files under their old ids) and the starter outfit's two textures are regenerated that way; the ids of the sky textures are unchanged. A test now fails for a texture file under `bin/assets` that is a JP2 file.
- **The starter outfit is revision 2** (`deploy/starter-outfit/outfit.toml`: an asset store never replaces an asset, so changed textures need new asset ids): the library items keep their ids and now point at new assets (the wearables, as well as the two textures, have new asset ids; the content of the other four is as before). **An account that was dressed before keeps the items it was given, which name revision 1's texture assets (the JP2 files)**; they show as grey in a viewer. A new account is dressed with revision 2. To repair an existing account, delete the old shirt and trousers items and wear the library's again.
- **A grid that stored the old assets keeps them** (an asset store never replaces an asset by id): delete the assets `d07f6eed-b96a-47cd-b51d-400ad4a1c428`, `ec4b9f0b-d008-45c6-96a4-01dd947ac621`, `12149143-f599-91a7-77ac-b52a3c0f59cd`, `11b4c57c-56b3-04ed-1f82-2004363882e4`, `3c59f7fe-9dc8-47f9-8aaf-a9dd1fbc3bef`, `b49c653b-99f8-530a-8980-788734103cea`, `1dc1368f-e8fe-f02d-a08d-9d9f11c1af6b` and `dc4b9f0b-d008-45c6-96a4-01dd947ac621` from the asset store and restart a region (they are stored again from the sets), then clear the viewer's texture cache (a viewer keeps a failed texture as missing for the session and may keep the data). A texture a script made before is stored as it was made (a JP2 file); a script that sets the texture again writes a new one.
- **The eight imported JP2 files are bare codestreams too (2026-11-27, owner decision).** The five `Avatar/Newruth` files, `peaches.jp2` (in `HalcyonAssetSet` and in `TexturesAssetSet`) and `TexturesAssetSet/default_alpha.jp2` were imported in 2015, never generated here, and did not show in a viewer either. Each file is now the payload of its `jp2c` box, the raw codestream (it starts `FF4F FF51`), byte for byte: no re-encoding, the same decoded components (checked with OpenJPEG on every file, before and after: all samples identical), no change to a file name, an asset id or an asset-set entry. `TextureLayoutGuardTests` has no exemption any more. **Their origin is still not recorded** ([docs/asset-provenance.md](asset-provenance.md)). **A grid that stored them before keeps the old JP2 files** (an asset store never replaces an asset by id): only `TexturesAssetSet/default_alpha.jp2` is listed in a shipped asset set (the default alpha texture, `1578a2b1-5179-4b53-b618-fe00ca5a5594`); the other seven files (`Avatar/Newruth` and the two `peaches.jp2`) are in no set `AssetSets.xml` lists, so no grid has stored them. To have the default alpha texture stored again from the set, delete that asset from the asset store and restart a region, then clear the viewer's texture cache; a grid that stores the set for the first time gets the new file. Nothing else about the texture changes.

### The default sky's clouds are a seamless noise, the viewers' five sky presets load, and a viewer that asks for the environment early is answered (handoff brief 90)

[row 99](compatibility.md). **Add the new asset set if you override `AssetSets.xml`; otherwise nothing to run** (the cloud noise is no longer stored under the viewer's own cloud id: [the item of brief 100](#the-sky-names-halcyons-own-five-textures-and-nothing-is-stored-under-an-id-a-viewer-has-built-in-handoff-brief-100)), no database upgrade, no setting. Found by the first walk with a stock Firestorm 7.2.5 on a region that never had an environment set.

- **The viewers' five sky presets work.** World, Environment holds Sunrise, Midday, Midday (Legacy), Sunset and Midnight; a viewer loads each by an asset id it has built in and showed "Could not load the settings for ... from the database" when the grid had nothing under that id. The new set `bin/assets/EnvironmentPresetsAssetSet` (listed in `AssetSets.xml`, stored once at the next start, like any new set) holds five skies of Halcyon's own under those ids. The ids are identifiers only; no Linden Lab content is in the repository. **A grid that overrides `AssetSets.xml` adds the set to its own** (`<Section Name="Environment Presets AssetSet"><Key Name="file" Value="EnvironmentPresetsAssetSet/EnvironmentPresetsAssetSet.xml"/></Section>`); until it does, the menu fails as before.
- **The default sky's clouds are drawn from a seamless noise.** The first release's cloud texture was a picture of one cloud; the viewer's cloud shader reads the red channel as a height field that repeats, so the clouds came out as hard-edged blobs in a tiled pattern. The default sky and day cycle are now **version 2** (asset ids `f3c17b89-6e71-5833-b1cd-992a5df4fa4a` and `44928d3b-c6de-5c5f-8d76-7c349e8cf782`) and name a noise texture Halcyon draws itself (`b49c653b-99f8-530a-8980-788734103cea`, a generated, seamless 256 by 256 image; the same image is also stored under the id of the viewer's own default cloud, `1dc1368f-e8fe-f02d-a08d-9d9f11c1af6b`, which a legacy sky a viewer converts and a sky saved from Second Life name). Version 1 stays where it was, as shipped: a settings item, a stored region or parcel environment or a script that names it is unaffected, and it still draws the old clouds. The library's Settings folder and a new settings item now name version 2; `llGetEnvironment` of a region with no environment of its own reads the new cloud texture id. A region that has a day cycle of its own keeps it.
- **A viewer that asks for the environment early is answered.** A viewer asks for the region's environment as soon as it has its capabilities, which on a fast link is before its circuit opens; it drops an answer whose `region_id` is not its region's (it learns that id from the `RegionHandshake`) and does not ask again until a `RegionInfo` arrives, so it kept its built-in sky. `ExtEnvironment` now answers an agent that has no presence in the region yet with a null `region_id`, which the viewer takes, and every later request with the region's id as before ([environment.md](environment.md#extenvironment)).
- **What an operator can see.** The new set's assets in the asset store; the library item ids are unchanged, two of them name the version 2 assets; `tests/Halcyon.Framework.Tests/Fixtures/library-and-asset-set-ids.txt` lists them.

### Linking a very large set is fast, and a link past the 256-hull cap alerts once, with a count (handoff brief 85)

[compatibility.md](compatibility.md) row 97; [physics-validation.md](physics-validation.md#large-link-sets-and-the-256-hull-cap-brief-85) says what the cap is and how to check it. **Nothing to run: no database upgrade, no setting, no limit on the prims of a link set, nothing announced to a viewer, no stored field.**

- **What changed: the cost of a link.** The time to link a set grew with the square of its size: after every prim that joined, the physics engine worked the root's mass, centre of mass and inertia out over every part so far, and the scene went over every prim linked so far (numbers, bounding box, prim weights, update marks). A viewer's link of 1000 kinematic boxes held the physics thread for 0.59 s and the region thread for another 0.28 s; 10000 held them for 76 s and 35 s (a Ryzen 9 5950X, Release build). Both are done once for a link now: 1000 boxes take 6 ms of the physics thread and 4 ms of the region thread, 10000 take 0.32 s and 0.13 s (what is left of the physics thread's is Jolt's own `AddShape`, which is not changed). `llCreateLink` of a group of many prims and the rebuild `llBreakLink(LINK_ROOT)` makes are the same. What a link produces is unchanged: the link numbers (the group linked last is numbered first, the prims that were there come after, each in its order), the order of the prims, the bounding box, the prim weights, the root's mass, centre of mass and inertia and which parts are in the body are those of linking one at a time, and the `changed` event still comes once, after the whole link.
- **There is no limit** on the prims of a link set in Halcyon: the viewer's own (10000 off Second Life) is the limit, and `OpenRegionInfo` announces none.
- **What the owner is told changed.** Linking children onto a physical object past 256 convex hulls (a limit of the body, counted in hulls and not in parts: [physics-validation.md](physics-validation.md#large-link-sets-and-the-256-hull-cap-brief-85)) leaves them in the link set and out of the body, as before. The owner used to get one alert for each child left out (each twice, because the region subscribed to the event twice for a prim made physical from a viewer: a 300-box link gave 88 alerts for the 44 left out), each reading `Object was too complex to be made physical: Object was too complex to be made physical: (257 of 256 convex hulls)`. The owner now gets **one alert for the link**: `Object is too complex to be physical as a whole: 44 linked parts are left out of its physical body (the limit is 256 convex hulls).` (`1 linked part is left out` for one). Making an object physical when its whole set is over the cap is refused whole, as before, with its text as before (`Object was too complex to be made physical: (257 of 256 convex hulls)`), now once and not twice. A toolkit or monitoring script that matched the old per-child text must match the new one.
- **The physical flag is true again.** The old handler cleared the Physics flag of every prim of an object linked past the cap, though nothing told the engine and the body stayed physical: a viewer showed the object as not physical while it fell, `llGetStatus(STATUS_PHYSICS)` answered `FALSE`, and the cleared flag was what the next save kept, so the object came back static after a restart. The object stays physical, so the flag stays set, and it comes back from a restart physical with its first 256 hulls. The refusal of a whole object still clears the flag (the body is not physical there).
- **What did not change.** A child linked past the cap is a child of the link set with no collision and no mass of its own in the body; making 257 boxes physical at once is refused whole; a stored physical object over the cap rezzes with its first 256 hulls (no alert: nobody is there to read it).

### Scripts carry a compiler-output version: a saved script state keeps running on the program it was saved on (ADR 0047)

[phlox/architecture.md](phlox/architecture.md#the-compiler-output-version), [adr/0047-rolling-upgrades-within-a-major.md](adr/0047-rolling-upgrades-within-a-major.md) (the amendment of 2026-11-24). **Nothing to run, and no script state lost, when you upgrade to 10.0, if you keep the script compile cache**; the same holds for every later change of the compiler within a major.

- **What changed.** The compiled-script cache is now in a directory per compiler version, `ScriptEngines/Phlox/cache/v<N>/` (a 0.9.x install holds it directly under `cache/`, in three-character directories), and every saved script state carries the version of the compiled program the script was
  running (a new optional field; the stored script state format is otherwise unchanged and an older build still reads a newer file).
- **A saved script state is a position in the compiled program of one compiler, so it is restored onto that program.** On the first run of 10.0 a script whose state was saved by 0.9.x (a state with no version counts as version 1) is
  restored onto the version-1 program the loader finds in the old, flat `cache/` directory (or in `cache/v1/`, for the builds of this branch before the compiler moved to version 2), and carries on from where it was: its global variables, its
  current state, its timers, listens and sleeps are as they were saved. It goes on saving states as version 1 for as long as it runs that program, so that the next start finds the program again. Nothing is compiled for it.
  Scripts that have no saved state, new copies, and scripts whose asset you edit are compiled by the current compiler (into `cache/v2/`) and run on that.
- **What an operator must do: keep the compile cache.** It is `ScriptEngines/Phlox/cache/` under the region's data directory (the working directory of the region process; `/data/` in the container images, [containers.md](containers.md)).
  **Do not clear it before or after an upgrade, and do not delete the flat entries a 0.9.x install made directly under `cache/` or the `v<N>` directories of older compilers** while scripts that were saved on them may still be loaded:
  they are what the saved states run on. (Earlier notes said the old entries were never read again and could be deleted; that is no longer so.) A program is a few kilobytes. Moving a region to another host takes its `ScriptEngines/Phlox/` with it.
- **A script restarts, as if it had just been rezzed or reset (its global variables take their initial values and `state_entry` runs), only when the program it was saved on cannot be used.** That is: the old compiled program is not in the cache of that region (the cache was cleared;
  or the script's state arrived from another region that never ran that asset, see the next bullet); the state does not fit the program (it is damaged); or the state was saved by a newer compiler than the build reading it (a region rolled back to an earlier release).
  Nothing else is lost (the script's source, its inventory item, the object and the script's Running box are untouched). The region logs **one Info line per script that restarts, with the item, the version and the reason**.
- **An object that crosses between regions, or is copied with its scripts,** carries its scripts' states and the version of each; no compiled code travels. The receiving region looks in its own cache for the program of that version: found, the script goes on; not found
  (a 0.9.x program that this region never ran), the script starts as a new one on the current compiler's program, with the Info line above.
- **A script on an old program sees one difference.** The version-1 compiler had no `list.key` instruction (the change of brief 69 below), so a key literal or a `(key)` value that such a program puts in a list carries no key mark: `llGetListEntryType` answers `TYPE_STRING` for it (and for the keys
  already in the lists of a restored state) until the script is recompiled, which an edit of the script or a new copy does. The text of the entry, and everything else the program does, is unchanged. A `llResetScript` does not recompile: the script is reset on the program it runs.
- **For whoever changes the compiler:** a change that alters the compiled output of any script of the golden corpus makes `PhloxCompilerOutputGoldenTests` fail; bump `PhloxConstants.CompilerOutputVersion`, add the new hash, add the fixtures of the version you leave (`tests/Halcyon.Phlox.Tests/CompiledV1` is the model),
  and say so here. **The VM must keep running the old programs**: the instruction set only grows, and a change it cannot run for old programs is a major-version event that raises `PhloxConstants.OldestSupportedCompilerOutputVersion` (and says so in this guide).

### LSL behaviour changes: the JSON functions (script-visible; nothing to run; handoff brief 68)

[lsl-json.md](lsl-json.md), [scripting/adr/0001](scripting/adr/0001-system-text-json-for-lsl-json.md) (amendment of 2026-11-23). No database upgrade and no stored data changes. The five functions `llJson2List`, `llList2Json`, `llJsonGetValue`, `llJsonSetValue` and `llJsonValueType` read what Second Life reads and answer what Second Life answers, wherever its answer is sound, as measured on its beta grid on 2026-11-23; everything they write is well-formed JSON. These answers changed against the first 10.0 development builds (the second column of each row is today's; the first is what a script saw before):

| Call | Before | Now |
| --- | --- | --- |
| `llJsonGetValue("{'a':'b'}", ["a"])`, `llJson2List("['x']")` (single quotes) | `JSON_INVALID`; the text itself | `b`; the list `["x"]` |
| a raw newline, tab or control character inside a JSON string | `JSON_INVALID` | read as that character |
| `llJson2List("[.5,5.,1.e5]")`, `llJsonGetValue("[.5]", [])` | the text itself; `JSON_INVALID` | the floats 0.5, 5.0 and 100000.0; `[0.5]` |
| `llJson2List("[2147483648]")`, `llJson2List("[-99999999999]")` | the float `2147483648.0`; a float | the integer 2147483647; the integer -2147483648 |
| `llJsonGetValue("[1.50,1e5]", [])` and the number members of a container | `[1.5,100000.0]` | `[1.50,1e5]`: numbers and the document come back as written |
| `llJsonGetValue("{\"a\": 1.50}", ["a"])` | `1.5` | `1.50` |
| `llJsonGetValue("[1e400]", [])`, `llJson2List("[1e400]")` | `JSON_INVALID`; the text itself | `[1e400]`; the float Infinity |
| `llJsonGetValue("[ 1, 2 ]", [])` | `[1,2]` | `[ 1, 2 ]` (a document that is strict JSON comes back as typed; a forgiving read comes back rewritten) |
| `llJson2List("true")`, `llJson2List("false")` | the text `true`, `false` | `JSON_TRUE`, `JSON_FALSE` |
| `llJson2List("   ")` (blank) | the text itself | the empty list |
| `llJson2List("{\"a\":1,\"a\":2}")` | `["a", 2]` | `["a", 1, "a", 2]` |
| `llList2Json(JSON_ARRAY, [1.5, 0.1])` | `[1.5,0.1]` | `[1.500000,0.100000]` (six decimals, as LSL prints a float) |
| `llList2Json(JSON_ARRAY, [<1,2,3>])` | `["<1, 2, 3>"]` | `["<1.000000, 2.000000, 3.000000>"]` |
| `llList2Json(JSON_ARRAY, ["a/b"])` | `["a/b"]` | `["a\/b"]` |
| `llList2Json(JSON_ARRAY, [" [1.50] "])`, `llList2Json(JSON_ARRAY, ["[1e5]"])` | `[" [1.50] "]`; `[[100000.0]]` | `[[1.50]]`; `[[1e5]]` (a bracketed string is embedded as given, spaces around it ignored) |
| `llJsonSetValue("[1,2]", ["a"], "x")` | `[1,2]` (nothing set) | `{"a":"x"}` (the array is replaced) |
| `llJsonSetValue("{\"a\":1}", [0], "x")` | `{"a":1}` | `["x"]` |
| `llJsonSetValue("5", ["a"], "x")`, `llJsonSetValue("{\"a\":1}", ["a","b"], "x")` | `JSON_INVALID` | `{"a":"x"}`, `{"a":{"b":"x"}}` |
| `llJsonSetValue("[1]", [], "5")`, `llJsonSetValue("", [], "x")` | `JSON_INVALID` | `5`, `"x"` |
| `llJsonSetValue("{}", ["a"], "1e5")`, `"3.50"`, `"-0"` | `{"a":100000.0}`, `{"a":3.5}`, `{"a":0}` | `{"a":1e5}`, `{"a":3.50}`, `{"a":-0}` |
| `llJsonSetValue("", ["a", 1], "x")` (an index past the end of an array that is being made) | `{"a":["x"]}` | `JSON_INVALID` |
| `llJsonSetValue("[1,2]", [JSON_APPEND], JSON_DELETE)`, `llJsonSetValue("", [JSON_APPEND], JSON_DELETE)` | an array with the constant appended | `JSON_INVALID` |
| `llJsonGetValue("[10,20]", ["1"])` | `JSON_INVALID` | `20` |
| `llJsonValueType("{'a':1}", [])`, `llJsonValueType(".5", [])` | `JSON_INVALID` | `JSON_OBJECT`, `JSON_NUMBER` |

**What to change:** a script that compared an `llJsonGetValue` number or `llList2Json` text with a literal written for the first builds (`1.5`, `[1.5]`) will no longer match: compare as floats (`(float)` of the text), or write what Second Life writes, which is what Halcyon now writes. A script that relied on `llJsonSetValue` leaving a wrong-kind document alone now has the wrong node replaced (as in Second Life). What still differs from Second Life is on purpose and listed in [lsl-json.md](lsl-json.md#where-halcyon-differs-on-purpose): a `\u00e9` escape is decoded (Second Life leaves the text `u00e9`), half a surrogate pair and text that is not JSON are `JSON_INVALID`, `llJsonSetValue` on text it cannot read is `JSON_INVALID` (Second Life starts a new document), and `llList2Json` writes `null` for NaN and infinity and `JSON_INVALID` for a bracketed string that is not JSON.

### LSL behaviour changes: what a script now sees (handoff brief 67)

[compatibility.md](compatibility.md) row 72. Nothing to run: no database upgrade, no setting, no stored data and no function table entry that moved. A script compiled before keeps working; what changes is what some calls answer, so that they answer what Second Life answers (each measured on the Second Life beta grid on 2026-11-23: [lsl-coverage.md](lsl-coverage.md) names the cases). A script written against an earlier build of this branch that depended on the old answer needs the change below.

| Call | A script saw before | A script sees now |
| --- | --- | --- |
| `(float)"nan"`, `(float)"inf"`, `(float)"infinity"`, in any case and with a sign (also `llList2Float` of such a string) | `0.0` | NaN and the infinities, as C's `strtod` reads them (text after the word is ignored, as after a number: `(float)"nancy"` is NaN) |
| `llGetListEntryType` of the double-sided entry of `llGetPrimitiveParams([PRIM_GLTF_BASE_COLOR, face])` | `0` (the entry read as a string `"0"` or `"1"`) | `TYPE_INTEGER` |
| `llGetObjectAnimationNames()` while a built-in animation (started by name, any case) runs | its upper-case name, `WALK` | its key, as a string; an animation from the prim's inventory is still listed by its name |
| `llEscapeURL` | a hyphen stayed `-` | a hyphen is `%2D` (`gap-desc` is `gap%2Ddesc`); `llUnescapeURL` reads both |
| `llXorBase64` | spaces, tabs and line breaks were skipped; text that was not base64 gave the empty string and an error on the debug channel | each input is read up to its first character that is not base64 and the rest is ignored (`SGVs`, a newline and `bG8` xored with `S0VZ` is `AyA1`; `not base64 !!` is read as `not`); nothing is shouted |
| `llList2ListSlice` | a stride of 0 was read as 1, and an entry past the end index was taken when its stride started inside the range (`(l, 0, 3, 3, 1)` on seven entries gave `1, 4`) | a stride of 0 gives the empty list, and an entry must lie inside the range (`1`) |
| `llListFindStrided` | an empty test list gave 0, and a start before the start of the list was moved to the first stride position | an empty test list gives the start of the range (and -1 for an empty list or a start past the end), and a start before the list is -1 |
| `llListFindListNext` | an empty test list gave the instance as the index, however large, and 0 in an empty list | the instance, no larger than the length of the list, and -1 in an empty list |
| `llListSortStrided` | ascending for any non-zero flag | ascending only for exactly 1; 0, 2 and -1 descend (records with equal keys still keep their order, which Second Life's sort does not) |
| `llGetSunDirection` | the vector the estate tools last set on the region (the day cycle never moved it) | the forward axis of `llGetSunRotation`, which is what Second Life returns, so it follows the day |
| `llGetRegionSunDirection`, `llGetMoonDirection`, `llGetRegionMoonDirection` | not in the language | **new**, table entries 575 to 577: the forward axis of the rotation function beside each; no delay; `<1, 0, 0>` over no parcel or without an environment module |

Not changed here, so that a script may still see the difference from Second Life: `llOrd` and `llChar` count UTF-16 code units (their code-point behaviour waits for the string functions' own change), the order in which `llGetObjectAnimationNames` lists animations (start order), and the order of records with equal keys in `llListSortStrided`.

### UUID-looking strings stay strings, and a PBR material reads as Second Life reads it (handoff brief 69)

[compatibility.md](compatibility.md) row 73. **The compiler-output version is now 2, and no script state is lost by it** (see "Scripts carry a compiler-output version" above: a script saved by a 0.9 build, or by a build of this branch before this change, is restored
onto the version-1 program it was saved on, found in the old compile cache, and carries on; keep that cache. Only a script whose old program is not in the cache starts as a new one, with its global variables at their initial values and `state_entry` running). The first change below changes what the compiler emits,
which is why the version moved; programs compiled from now on use the new instruction, programs already compiled are run as they were. No database upgrade and no setting.

The owner's rule (2026-11-23): "I'm no fan of automatic heuristic data conversion." **A string is a string, whatever its text looks like; a key is what the script, or the function it called, made a key.** Before, `llGetListEntryType` answered `TYPE_KEY` for any list entry that parsed as a UUID.

| Call | A script saw before | A script sees now |
| --- | --- | --- |
| `llGetListEntryType` of an entry that is a string holding a UUID (`[(string)id]`, `[s]` for a string `s`, `llGetRenderMaterial(0)` answering `NULL_KEY`, a name or a key read by `PRIM_TEXTURE`, an element of `llJson2List`, `llParseString2List`, `llCSV2List`, a string that was `llList2String`) | `TYPE_KEY` (4) | `TYPE_STRING` (3) |
| `llGetListEntryType` of an entry whose type in the script is `key` (`[id]`, `[(key)s]`, `[NULL_KEY]`, `[llGetOwner()]`, a key appended with `+` or `+=`, `(list)id`) | `TYPE_KEY` | `TYPE_KEY`, through every list function (`llList2List`, `llListInsertList`, `llListReplaceList`, `llDeleteSubList`, `llListSort`, `llListSortStrided`, `llListRandomize`, `llList2ListStrided`, `llList2ListSlice`, `iwReverseList`, `iwListRemoveDuplicates`, `iwListRemoveElements`) |
| `llGetListEntryType` of an entry of `llGetObjectDetails` (`OBJECT_OWNER`, `_GROUP`, `_CREATOR`, `_ROOT`, `_LAST_OWNER_ID`), `llGetAgentList`, `llGetParcelDetails` (owner, group, id), `llGetParcelPrimOwners`, `llGetAnimationList`, `llGetAttachedList`, `llCastRay`'s hit, `llParcelMediaQuery`'s texture, the bot lists and `botGetProfileParams`' image | `TYPE_KEY`, except `OBJECT_LAST_OWNER_ID`, which the function put in the list as a UUID object (the type function did not know it: `0`) | `TYPE_KEY` for every one of them |

A list a script saved keeps which of its entries are keys (the saved list has an optional field for them); a list saved without one has none. **A script that is restored on its old, version-1 program does not make the second row's keys: that program has no `list.key` instruction, so the keys it puts
in a list read as `TYPE_STRING` (the third row's, which the host makes, are keys for every program) until the script is recompiled by an edit or a new copy.** Owner's rule: no guessing from the text.

PBR materials (the check `17-gltf`, 201 cases, now answered as Second Life answered them; [pbr-materials.md](pbr-materials.md) "What a script sees"):

| Call | A script saw before | A script sees now |
| --- | --- | --- |
| `llGetPrimitiveParams` of `PRIM_GLTF_NORMAL`, `_EMISSIVE`, `_METALLIC_ROUGHNESS`, `_BASE_COLOR` for a value the face does not override | the glTF default (`1.0`, `<0,0,0>`, `NULL_KEY`, `0.5`, `0`) | the empty string `""` (the texture transforms still read their defaults); the tint and the alpha of a base colour are both `""` or both set |
| the texture of that read | the item's name, else its key text (a string) | the texture's key, of type key, the null key for an override to no image; never the name |
| `PRIM_RENDER_MATERIAL` / `llSetRenderMaterial` / `llSetLinkRenderMaterial` with a key that names no material the object holds, or a texture's key | an error on the debug channel, nothing set | accepted as it is; a read gives the name of the prim item that holds the asset (any type), else the key; **the region reads nothing for a key** |
| a face below -1 (`-2`), in a set and in a get | a set did nothing, a get was empty | `ALL_SIDES` |
| a get of a face past the last one | an empty list | the values of a face with nothing set for a `PRIM_GLTF_*` rule (4, 5, 6 or 9), still none for `PRIM_RENDER_MATERIAL` |
| repeats and offsets of a `PRIM_GLTF_*` rule beyond ±10000 and ±1 | clamped | kept as given (to a magnitude of a million) |
| `llSetRenderMaterial(NULL_KEY, face)` | removed the material and the face's whole override | removes the material and keeps the override's repeats, offsets and rotation |
| a `PRIM_GLTF_*` rule on a face with no material | an error, nothing set | applies the repeats, offsets and rotation only; no error; `llSetLinkGLTFOverrides` of a factor on such a face keeps nothing |
| a texture name no texture item has, or a material's name, in a `PRIM_GLTF_*` rule | an error and nothing set | an error on the debug channel and the rule applied with the texture an override to no image |
| `llSetLinkRenderMaterial(1, ...)` on an object of one prim | set the prim | does nothing (link 0 and `LINK_THIS` still set it) |

A face with no material can now hold an override of nothing but texture transforms; a viewer, an object save and a script that reads it all handle it as any override. Not changed: the JSON functions beyond the typing of what they return (brief 68), and everything else that a list holds.

### LSL behaviour changes: the position, rotation and size setters of a physical object (handoff brief 72)

[compatibility.md](compatibility.md) row 74; [physics/adr/0005](physics/adr/0005-physx-behaviours-kept-are-fixed.md) "Amendment 2026-11-24" has the measurement call by call. No database upgrade, no setting.
**Measured in Second Life (the beta grid, 2026-11-24, 96 cases): on an object that is physical and that nobody has selected, a script's setters of position, rotation and size do nothing.** Not a move, not a turn,
not a resize, no change of velocity or spin, the object stays physical, and `llSetRegionPos` answers 0; hovering or resting on the ground made no difference. On an object that is not physical every one acts at once.
Halcyon already did this for `llSetPos` (brief 70); it now does it for all of them.

| Call, on the root prim of a physical object nobody has selected | A script saw before | A script sees now (as in Second Life) |
| --- | --- | --- |
| `llSetRot`, `llSetLocalRot`, `PRIM_ROTATION`, `PRIM_ROT_LOCAL` (by `llSetPrimitiveParams`, `llSetLinkPrimitiveParams` and the `Fast` form) | the object turned at once, kept its speed | nothing: no turn, no update sent |
| `llSetRegionPos`, `PRIM_POSITION`, `PRIM_POS_LOCAL` (the same three functions) | the object was put at the place at once, kept its speed | nothing: no move, no update sent; **`llSetRegionPos` answers 0** (it answered 1 when it moved the object as asked) |
| `llSetPrimitiveParams([PRIM_SIZE, v])`, `llSetScale(v)`, the link forms | the object was resized (and its body rebuilt) | nothing: the object keeps its size |
| `llSetPos` | nothing (brief 70) | nothing |
| `llSetTorque(t, local)` and `llGetTorque()` (**a control, not a setter**) | `llSetTorque` did nothing at all and `llGetTorque` always answered `<0,0,0>` | the torque is kept and acts every step until it is set to zero, as `llSetForce` does: a hovering cube given `llGetMass() * 0.1` about Z spun up to about 2.9 rad/s in 1.5 s, as Second Life's did; `llGetTorque` answers what was set |

What is the same: the forced delays (0.2 s for the non-`Fast` forms, none for `llSetRegionPos` and the `Fast` forms); a **selected** physical object (being dragged or edited in a viewer) and an object that is
**not physical** are moved, turned and resized as before, at once; a **child** prim of a physical object is placed, turned and resized as before (Second Life was asked about the root only); the viewer's own edit tools
still move a physical object (the physics layer's placement is untouched); `llMoveToTarget`, `llApplyImpulse`, `llRotLookAt` and `llLookAt` still move and turn a physical object (checked against the readings: within a few percent),
and do nothing to one that is not physical except that `llRotLookAt` and `llLookAt` turn it at once. A script that placed a physical object with `llSetRot`, `llSetRegionPos` or `PRIM_POSITION` now has to turn it off
(`llSetStatus(STATUS_PHYSICS, FALSE)`), place it and turn it on again, or move it with `llMoveToTarget` or an impulse (`llMoveToTarget` and `llApplyImpulse` were measured to move it in Second Life; the turn-off, place, turn-on way is the usual one there, not measured). A script that grew a physical object with `PRIM_SIZE` must do the same
(a shrink was measured afterwards, brief 74: nothing, as a growth, up to 11 m). **Not aligned, for the owner:** `llGetMass` answers kilograms, a hundred times Second Life's number (171.6 for a cube Second Life reports as 1.716); the two agree
on `llApplyImpulse(llGetMass() * v)` and differ on an impulse of a fixed number (see the next section).

### LSL behaviour changes: mass, density and material of a prim (handoff brief 74)

**Superseded in part by [realistic physics, the world](#lsl-behaviour-changes-realistic-physics-the-world-handoff-brief-79a): the presets have real densities again, not 1000, and the minimum density is 0.1.**
[compatibility.md](compatibility.md) row 75; [physics/adr/0005](physics/adr/0005-physx-behaviours-kept-are-fixed.md) "Amendment 2026-11-24 (units)" has the measurement. No database upgrade, no setting.
**Measured in Second Life (the beta grid, 2026-11-24, 91 cases): a prim's mass is its volume times its density, the material does not change the density, and `llSetPhysicsMaterial` sets the density from 1 to 22587 and refuses
a value outside.** Halcyon now does the same.

| What a script does | A script saw before | A script sees now (as in Second Life) |
| --- | --- | --- |
| `llSetPrimitiveParams([PRIM_MATERIAL, m])` (and the link forms, the viewer's material menu) on a **physical** object | the mass changed with the material: stone 2.4 times, metal 2.7, glass 2.5, flesh 1.4, rubber 1.1 and plastic 0.9 times a wooden object's | the mass does not change: every material has a density of 1000 (`llGetPhysicsMaterial()` answers 1000 for all eight); the friction and restitution still follow the material |
| the same, with `PRIM_MATERIAL_LIGHT` | friction 0.6 and restitution 0.5 (wood's) | 0.2 and 0.7 (glass's, as measured) |
| an object stored before with a preset material (stone, metal, glass, flesh, plastic or rubber) that is physical | its density was the material's | its density is 1000 at its next load, so its mass changes by the ratio in the first row (a density a script set with `llSetPhysicsMaterial` is stored as it was and kept) |
| `llGetMass()`, `llGetMassMKS()` and `llGetObjectMass(key)` of an object that is **not physical** | the mass at the default density, whatever `llSetPhysicsMaterial` said; **a cylinder, a torus or any other prim whose solid is a mesh answered 0** | the mass the object would have at its density: volume times density, for every shape, so the density a script set counts and a cylinder is pi/4 of the cube's |
| `llSetPhysicsMaterial(DENSITY, ..., d)` with `d` above 22587 | brought down to 22587 silently | **refused whole**: nothing changes and the debug channel says `ERROR: Failed to set material properties.` (Second Life's text) |
| the same with `d` under 1 (or negative) | brought up to 1 silently | refused the same way (the minimum is Second Life's documented one: only the maximum was measured) |
| `llSetPhysicsMaterial(DENSITY, ..., d)` with `d` from 1 to 22587 on an object that is **not physical** | the mass did not change | the mass is the volume times `d` (0.125 kg for the 0.5 m cube at 1, 125 at 1000, 2823 at 22587), as it was for a physical one |

What is the same: `PRIM_SIZE` and `llSetScale` do nothing to a free physical object, shrinking or growing, up to 11 m (measured in the same check: 10 cases; brief 72), and resize a non-physical one at once (11 cases, down to 0.01 m);
`llLookAt` turns the object's **+Z axis** to the target and levels it (+X down for a target on the horizon), for a physical and a non-physical object, which is what Halcyon did and what Second Life's five poses show.

**Not aligned, for the owner: the unit.** `llGetMass` and `llGetObjectMass` answer kilograms, **a hundred times Second Life's number** (Second Life's `llGetMassMKS` is Halcyon's `llGetMass`; Halcyon has both), and an impulse, force or
torque is divided by kilograms, so the same number moves a Halcyon object a hundredth as far as in Second Life (`llApplyImpulse(<0,0,10>)` on the 0.5 m cube: 0.08 m/s here, 8 m/s there). Scripts that scale by `llGetMass()`
(`llApplyImpulse(<0,0,20.0 * llGetMass()>)`, every library sample) behave the same in both. The measurement shows this is the whole difference between the two (17 cases replayed); the decision, its blast radius and the recommendation
(align, in one change at the scripting layer) are in the ADR. Until it is made, a script written for Second Life with a fixed impulse is 100 times too weak and one with `llGetMass()` thresholds reads a hundred times too much.

### LSL behaviour changes: the mass of a linkset and of a child prim (handoff brief 75)

[compatibility.md](compatibility.md) row 76; [physics/adr/0005](physics/adr/0005-physx-behaviours-kept-are-fixed.md) "Amendment 2026-11-24 (linkset mass)" has the measurement. No database upgrade, no setting, no stored data changes.
**Measured in Second Life (the beta grid, 2026-11-24, a three-box linkset read from the root script): `llGetMass` of the root script is the sum of the prims, `llGetObjectMass` of the root's key is the whole object and of a child's key that
child's own mass, an unknown key is 0, and a density a script sets with `llSetPhysicsMaterial` is the density of the prim that holds the script.** Halcyon now does the same. All the numbers below are in the unit each function
answers (Halcyon's `llGetMass` is still kilograms, a hundred times Second Life's: that decision is separate, and nothing here changes with it).

| What a script does | A script saw before | A script sees now (as in Second Life) |
| --- | --- | --- |
| `llGetMass()` in a **child** prim's script | **infinity** (a prim with no physics body at all: 0) | that prim's own mass (a 0.5 m box: 125 kg), Second Life's documented rule (the check could not put a script in a child, so this half is not measured) |
| `llGetObjectMass(key)` with the key of a **child** prim (from `llGetLinkKey(n)`) | infinity | that child's own mass, as measured (the root's key still gives the whole object) |
| `llGetMass()` in the root's script, `llGetObjectMass(llGetKey())`, `llGetMassMKS()` | the whole linkset | the same (375 kg for three 0.5 m boxes) |
| `llSetPhysicsMaterial(DENSITY, ..., d)` in the **root's** script of a linkset | every prim of the linkset took density `d`: three boxes at 5000 weighed 1875 kg | only the root's prim does: 625 + 125 + 125 = 875 kg, as in Second Life (8.75 in its unit); the children keep their density |
| the same in a **child's** script | every prim took it | only that child takes it |
| `llSetPhysicsMaterial` with a friction, restitution or gravity multiplier, and the viewer's physics-shape edit of a linkset | every prim took the calling prim's whole material, which also overwrote a child's own values of what was not asked | for the script call, **superseded by the next section** (every value is the calling prim's alone); for the viewer's physics-shape edit, the restitution it asks for reaches every prim and nothing else of any prim changes |

The avatar's mass was left for a probe and is changed in the section on `llGetObjectMass` of an avatar below. `NULL_KEY` and a key of nothing answer 0 in both.

### LSL behaviour changes: `llSetPhysicsMaterial` changes the calling prim alone (handoff brief 77)

[compatibility.md](compatibility.md) row 77; [physics/adr/0005](physics/adr/0005-physx-behaviours-kept-are-fixed.md) "Amendment 2026-11-24 (calling prim)". No database upgrade, no setting, no stored data changes.
**Owner rule (2026-11-24): a script function acts on the prim that holds the script unless it accepts a link number; one that accepts a link number does as the LSL wiki documents (`LINK_THIS`, `LINK_ROOT`, `LINK_SET`, `LINK_ALL_OTHERS`, `LINK_ALL_CHILDREN`, a link number).**
`llSetPhysicsMaterial` and `llGetPhysicsMaterial` take no link number. Second Life was measured for the density only (the root's script sets the root's density and no other prim's; brief 75), and the same rule now holds for the other
three values the mask names.

| What a script does | A script saw before | A script sees now |
| --- | --- | --- |
| `llSetPhysicsMaterial(mask, gravity, restitution, friction, density)` from any prim of a linkset | the density went to the calling prim only; the **gravity multiplier, restitution and friction went to every prim of the linkset** | every value the mask names goes to the calling prim only, whether it is the root or a child; the other prims keep all of theirs |
| `llGetPhysicsMaterial()` | the calling prim's own values | the same (a prim that was never given any answers the home values: gravity 1.0, restitution 0.5, friction 0.6, density 1000, as measured in Second Life for the root) |

A script that set a friction or a restitution once from the root to make a whole object slippery or bouncy now has to set it from each prim (a script in each, or `PRIM_MATERIAL` through `llSetLinkPrimitiveParams` with a link number, which sets
a material's friction and restitution on the prims it names). The gravity multiplier of an object is the root's (the object falls as one body): a gravity multiplier set from a child's script is kept for that prim and does not change how the
object falls. The viewer's physics-shape edit is not changed (it acts on the viewer's selection, as before).

### LSL behaviour changes: the grab flags, the axis lock and the viewer's physics-shape edit follow the calling-prim rule (handoff brief 78)

[compatibility.md](compatibility.md) row 78; [physics/adr/0005](physics/adr/0005-physx-behaviours-kept-are-fixed.md) "Amendment 2026-11-24 (calling prim, leftovers)". No database upgrade and no setting; one new field in the stored body properties (older data reads it as clear). The owner's rule is the one of the previous section.

| What a script or a viewer does | Before | Now |
| --- | --- | --- |
| `llSetStatus(STATUS_BLOCK_GRAB, TRUE)` | blocked click-and-drag and spin of the **whole object** (the same flag as `STATUS_BLOCK_GRAB_OBJECT`) | blocks a grab that lands on **the prim that holds the script**; a flag on the root does not stop a drag of a child |
| `llSetStatus(STATUS_BLOCK_GRAB_OBJECT, TRUE)` | the same flag as above | blocks a grab of **every prim of the object**, set or read from any prim's script; `llGetStatus` answers each of the two from its own flag |
| `llSetStatus(STATUS_ROTATE_X / _Y / _Z, FALSE)` from a **child's** script | nothing happened (it locked the child's own, inert, record) | locks the physical object's body, as from the root; `llGetStatus` of the three reads the object's lock from any prim |
| the viewer's physics-shape edit (Edit, Features, Physics) of one prim of a linkset | the shape type went to the selected prim, the restitution to **every prim** | both go to the selected prim only |

**What to change:** a script that put `STATUS_BLOCK_GRAB` in the root to keep a whole linkset from being dragged should use `STATUS_BLOCK_GRAB_OBJECT` (an object stored with the old flag on its root is now blocked for the root prim alone). Not changed: the viewer's friction, density and gravity fields
are still not applied by the server (only the restitution is); a gravity multiplier set from a child's script is kept for that prim and the object falls by the root's.

### LSL behaviour changes: `llGetObjectMass` of an avatar follows its height (handoff brief 76)

**Superseded by [the avatar change below](#lsl-behaviour-changes-realistic-physics-the-avatar-handoff-brief-79b): an avatar's mass is now computed from its sliders (about 68 kg at the middle), not 94.43 kg a metre of height.** [compatibility.md](compatibility.md) row 79; [physics/adr/0005](physics/adr/0005-physx-behaviours-kept-are-fixed.md) "Amendment 2026-11-24 (avatar mass)" has the measurement. No database upgrade, no setting, no stored data changes.
**Measured in Second Life (the beta grid, 2026-11-24, the owner's avatar at four heights and eight other avatars): the mass of a standing avatar is exactly 0.94430 times its height in `llGetObjectMass`'s unit, whatever its sex or
attachments, and `llGetAgentSize` is `<0.45, 0.6, height>`.** Halcyon now answers that. The number is in the unit each function answers (`llGetMass` is still kilograms here, a hundredth of Second Life's: that decision is separate and
this change follows it, because it goes through the same conversion as every other mass).

| What a script does | A script saw before | A script sees now (as in Second Life) |
| --- | --- | --- |
| `llGetObjectMass(avatar)` of an avatar of the region, 1.59 m high | the physics character's mass: about 9 kg (`7.54 x (height - 0.4)`; 10.6 kg at 1.8 m) | **94.43 kg for each metre of height**: 150 kg at 1.59 m (Second Life's 1.5023), 133 kg at 1.41 m, 182 kg at 1.93 m |
| `iwGetObjectMassMKS(avatar)` | the same character's kilograms | the same law, in kilograms (Second Life's `llGetMassMKS` number) |
| `llGetObjectMass(avatar)` of an avatar with no physics body | 0.01 | the same law, whatever the body |
| `llGetObjectMass(avatar)` of a child agent, `NULL_KEY`, a key of nothing | 0.01, 0, 0 | the same |
| `llGetAgentSize(avatar)` | `<0.45, 0.6, height>` | the same (it already answered what Second Life does) |

A script that told heavy avatars from light ones or divided something by an avatar's mass (a push, a cart's load) now reads a number 15 times larger, in proportion to the height, as in Second Life. **Not changed:** the physics
character's own mass, which the simulator uses for pushes, jumps and the weight on a seat (about 10 kg for 1.8 m), so how an avatar pushes and jumps is as before. **Known difference:** a *sitting* avatar measured 0.9531 of the law in
Second Life (one avatar, cause not known); Halcyon answers the standing law for it.

### LSL behaviour changes: realistic physics, the world (handoff brief 79a)

[compatibility.md](compatibility.md) rows 85 to 89; [physics/adr/0007](physics/adr/0007-realistic-physics.md) has the design, the numbers and their sources. No database upgrade, no setting, no new stored field.
**Halcyon's physics uses real numbers instead of Second Life's: materials have the density of what they are made of, surfaces have a static and a sliding friction, the air and the sea act on objects, a ball rolls to a stop.** This is the world; the avatar (its mass, push, gait, jump and step-up) and the wind come in
the next two changes and are not described here. **A script that applies a fixed impulse, force or torque number instead of one scaled by `llGetMass()` is not supported**: mass is in kilograms and no longer 1000 per cubic metre
for everything, so a fixed number moves a stone object 2.7 times and a wooden one 0.6 times as far as before.

| What a script or a person does | Before | Now |
| --- | --- | --- |
| the mass of a physical or non-physical object: `llGetMass()`, `llGetMassMKS()`, `llGetObjectMass(key)` | every material 1000 kg/m^3 | the material's: stone 2700, metal 7850, glass 2500, wood 600, flesh 1050, plastic 1200, rubber 1150, light (as glass) 2500. A stone object is 2.7, a metal one 7.85 and a wooden one 0.6 times as heavy as before. Scripts that scale by `llGetMass()` are unaffected. `llGetPhysicsMaterial()` answers the material's density, friction and restitution, and `PRIM_MATERIAL` changes the mass again |
| an object **stored** with a preset material | the preset's old values | the new ones at its next load (a preset resolves to the code's table); an object whose material a script set with `llSetPhysicsMaterial` keeps what it stored |
| `llSetForce`, `llSetTorque` and a hover that a script set from the old mass | right for the old mass | **wrong until the script sets it again** (a region restart does not rerun `on_rez`): a force of `m g` is `m g` for the old mass only |
| `llApplyImpulse` with a large number | cut at a magnitude of 20000 | **no cap**: a script that scales by `llGetMass()` works on a 1 m metal cube (7850 kg). **A body is held to 500 m/s by Jolt's own speed limit, and an avatar by the same 500 m/s in Halcyon's own code** (an attachment's impulse or force reaches the avatar's controller, which Jolt's limit does not bound; brief 82) |
| `llSetPhysicsMaterial(DENSITY, ..., d)` | `d` from 1 to 22587 | `d` from **0.1** to 22587 (a helium balloon is lighter than air, 1.225); outside it is refused whole as before |
| friction and bounce between two things | the average of the two dynamic frictions and of the two restitutions | **static** friction holds a thing until it slips (a slip speed of 0.03 m/s), **dynamic** friction slides it, both from the pair table (wood on wood 0.5 and 0.4, steel on steel 0.74 and 0.42, glass on glass 0.9 and 0.4, rubber on the terrain 1.0 and 0.8), and **the geometric mean** of the two sides' values for any pair the table does not list (a slippery side dominates), custom materials included; restitution the geometric mean too. A box on a wooden ramp holds to 26.6 degrees (it slid at 30) and a wooden ball dropped 2 m on the terrain bounces back about 0.30 m by the table (0.175 before); a force that gives a resting thing more than 0.03 m/s in one 15 ms step is already sliding it |
| `llSetPhysicsMaterial(FRICTION, ...)` | sets the static value and a sliding value a 1.75th of it | unchanged: `llGetPhysicsMaterial()` answers the static value |
| how fast a body spins | at most 28 rad/s | **at most 100 rad/s**, so a ball rolls without slipping to `v / r = 100` (a 0.1 m ball to 10 m/s); a long thin body spinning at the limit may pass through a thin wall in one start of eight (as at Second Life's 62.8) |
| a ball sent rolling | rolls until Jolt's damping stops it | **rolls to a stop** in `(1 + I / (m r^2)) v^2 / (2 C_rr g)`: 1.4 times the textbook distance for a solid ball, 5/3 for a thin shell; C_rr is the larger of the two materials' (metal 0.0012, rubber 0.012, glass and light 0.001, stone 0.002, wood and plastic 0.005, flesh and the terrain 0.05; a material made by `llSetPhysicsMaterial` 0.005). A 0.2 m wooden ball at 3 m/s on a soft floor stops in 12.9 m. The terrain's own triangles slow a small fast ball more than this does (a pre-existing loss) |
| anything falling or flying | Jolt's damping of 0.02 and 0.05 a second, the same for every mass and shape | **the air acts on every physical object that is not a vehicle**: drag by the object's shape (a 1 m cube of stone has a terminal speed of about 200 m/s, a 1 m sheet of wood falls flat at 9 m/s), lift (a sheet tilted 10 degrees glides), the torque that turns an arrow point-first, spin decay and the Magnus force of a spun ball (a ball 0.22 m across thrown at 20 m/s with 30 rad/s of spin curves about 2 m in a second). The air thins with height by the International Standard Atmosphere from the region's water height (1.225 kg/m^3 at the water, 0.81 at 4096 m, 0.51 at 8192 m). Light, thin objects are slowed and blown by it; a gram sheet floats down. Jolt's damping is off for these (the air's drag is the drag) |
| buoyancy in the air | none | **a body lighter than the air rises** (the air's buoyancy is a change of its weight): a 1 kg/m^3 cube rises below 2064 m, a balloon of 0.1 rises at about 4 m/s |
| `llSetBuoyancy` | a nonzero value held an object in the air and floated it in a region's water | **a nonzero value is the object's whole buoyancy**: no physical buoyancy, in the air or the sea, is added to it (an object held by `llSetBuoyancy(1.0)` stays where it is, in the air or the sea, whatever its density); drag still acts, so an object held by `llSetBuoyancy(1.0)` is slowed by the air. 0 means none: a script that sets it back to 0 gets the real buoyancy. Vehicles are exempt from the air model and from every physical buoyancy, and keep Jolt's damping |
| the gravity multiplier (`llSetPhysicsMaterial(GRAVITY_MULTIPLIER, ...)`, the viewer's panel) | scales the weight, folded with `llSetBuoyancy` | **scales the object's own weight and nothing else**: the air's and the sea's buoyancy do not scale with it, and with a scripted buoyancy `DG = multiplier - buoyancy` stays the object's whole vertical rule. See the finding at the end |
| an object in a **region's water** | fell through it as through air | **the sea is salt water** (1025 kg/m^3, viscosity 1.08e-3 Pa s) to the region's water height: a physical object floats or sinks by its material alone (wood floats 59% under; flesh, plastic, rubber, glass, stone and metal sink), with Jolt's drag and the face model's both, so a keel resists sideways motion and a floating body **drifts with the region's current**. A hollow prim is not treated as enclosed (the volume that displaces is the volume that has mass: a hollow box is a tube, a linkset the sum of its prims), so a closed hull or a pontoon needs a density set by script or `llSetBuoyancy`. Vehicles and avatars have no sea buoyancy. The sea is flat: nothing but the current moves the water. A body in the sea does not fall asleep until it has been still for 1.5 s |
| the mass of a **hollow** prim | a box or cylinder hollowed to 0.94 or more was a solid's mass (75 kg for a wooden 0.5 m box); other hollow prims the hulls' | **the volume it has**: the prim's own hollowed volume times its density (7.3 kg for that box hollowed to 0.95), its centre and its inertia, so a hollow ball spins up as a shell |
| the viewer's physics panel (Build, Edit, Features) | set the restitution; the density, friction and gravity reverted | **sets all four on the selected prim**, with `llSetPhysicsMaterial`'s ranges and refusals (a density outside 0.1 to 22587 refuses the whole material change, the shape type still applies); a value equal to the prim's own is no change, so a preset stays a preset. The viewer's physics query answers the prim's **real gravity multiplier** (it answered 1.0) |
| a prim that goes **phantom** and comes back, not physical | came back with default physics properties | **keeps them** (a scripted buoyancy, a material of its own, vehicle parameters, a force) |
| an OAR, the objects inside one, an inventory object and a crossing | carried the physics properties (the part's `SerializedPhysicsData`) | unchanged, now tested together with the database and a duplicate: a stored object behaves after ten seconds as a copy that was never stored |

**Found, for the owner.** (1) A body whose gravity multiplier is 0 in the sea is pushed up by its displaced water's weight against none of its own and, as it surfaces, **is not held on the surface**: it reaches it at the speed the water's drag
allows (3 to 4 m/s for a 0.5 m wooden block), has no weight to stop it, and flies on up. The record expected it to rest on the surface. (2) Jolt scales the buoyancy of its own call by the body's gravity factor; Halcyon sets the factor to 1 for the call so that the sea's
buoyancy does not depend on the weight trim or the air's buoyancy. (3) A physical object lighter than the air with no scripted buoyancy rises, as a balloon does: content that held a light prim down by its weight now floats it
up (give it a density, or `llSetBuoyancy`). (4) The model's flat plates have no centre-of-pressure shift: a plate exactly on edge does not flutter, and wings and keels give the wrong lift at small angles (a glider will not fly properly, a keel boat will not sail close to the wind); the faces of the hulls
of a decomposed concave shape feel the air as well, interior ones included, **and so do the faces between linked prims: a linkset's faces are all collected, and a face between two linked prims whose normal points along the motion takes full pressure, as if it were exposed** (a pair of linked 1 m cubes in a row loses about 1.7 times the speed of a single 2 x 1 x 1 m box of the same mass, 12 faces against 6; a rod or arrow built of N prims in a row has about N times the pressure drag along its axis, and a linkset wakes in less wind than it should). It is a **known limit of the air model, close enough for fun** (decision 11); nothing drops the faces that touch. (5) The air is still until the wind change feeds it (done: [below](#realistic-physics-the-wind-and-the-controls-handoff-brief-79c)); the sea's currents were Zephyr's (1 to 3 m/s, strong for a sea) and are now a setting with a default of 0.2 and 0.2.

### Realistic physics: the wind and the controls (handoff brief 79c)

[compatibility.md](compatibility.md) row 91; [physics/adr/0007](physics/adr/0007-realistic-physics.md) item 6 has the design and "Amendment 2026-11-25 (brief 79c)" what building it found; [admin-api.md](admin-api.md#the-wind-of-a-region) has the route. **No database upgrade and no schema change; new stored data is additive**:
the object's physics data gains optional fields (members 32 to 34, 36 and 37 of the physics protobuf; 35 is retired; an object stored before has none and reads as the defaults, and a region of the previous minor reading one ignores them). Two new `[Wind]` settings.
**Halcyon's wind is on, low, and acts on objects**: the air model of the last change had the air still; now it blows. Wind changes a region's feel only where something is light or in the air, which is the point.

| What a script, an operator or a person sees | Before | Now |
| --- | --- | --- |
| the default wind | `ZephyrWind` with a mean of 5 and a variation of 5 m/s (0 to 11.7 m/s); only the viewer felt it (clouds and trees), and vehicles that react to wind | **1.0 to 2.0 m/s** (`avg_strength` 1.5, `var_strength` 0.4), the same field for the viewer and for **every physical object that is not a vehicle** (the three zones, bilinear in 16 m cells, no height profile). A grid that set its own `avg_strength` and `var_strength` keeps them: a wind of 5 and 5 would slide a 6 kg box of 0.5 m at its peak |
| the sea's currents | fixed at a mean of 1 and a variation of 2 m/s (0 to 3), felt by vehicles | **a setting**, `[Wind] avg_water_strength` and `var_water_strength`, **default 0.2 and 0.2 m/s (0 to about 0.4)**; a body in the sea drifts with the current. A grid that set its own keeps them (none existed: the old values were constants, so every grid has the new default until it sets them) |
| `ConfigurableWind` and `SimpleRandomWind` | made a field for the viewer only | **the same field goes to the physics** (aloft equal to the ground, no currents), so the plugin chosen decides the wind the viewer shows and the objects feel. **`ConfigurableWind`'s defaults are now Zephyr's, an `avg_strength` of 1.5 and a `var_strength` of 0.4** (they were 5 and 5, up to 11.7 m/s; brief 81), because its field now reaches every light object; a grid that set its own values keeps them, and a grid that relied on the old default and wants it back sets `avg_strength = 5` and `var_strength = 5`. `SimpleRandomWind`'s default `strength` of 1 (each component -1 to 1, at most 1.42 m/s) is under Zephyr's high end of 2 m/s and is unchanged. **A vehicle that reacts to wind or currents under either plugin now gets that plugin's wind**; it got none |
| a light object falling or floating in the air | no wind | **it is blown**: a falling sheet lands further downwind (a few decimetres in a 30 m fall at 2 m/s), a balloon drifts (about 8 m in 6 s at 2 m/s). **An object floated by a scripted buoyancy** (`llSetBuoyancy(1.0)`) **is moved by the wind unless its script switches the wind off** (`halSetFluidModel(HAL_FLUID_AIR_WIND, FALSE)`) |
| a resting object in the wind | not touched | **stays asleep while the wind's largest push on it is under what holds it** (static friction times its weight; for a round body the rolling resistance times its weight), looked at again after 2 s or at once when the wind there changes by 0.25 m/s; a body the wind wakes is in the model until it sleeps again. At the default wind nothing resting moves; in an explicit gale of 20 m/s light boxes slide and tumble and wooden ones stay |
| the cost of the air | one impulse a body a step | the air's forces are applied **every 1, 2, 4 or 8 steps** as an impulse of that many steps, by how long the physics frame takes: it doubles when the frame's mean over about a second is over 15 ms and halves when it is under 7.5 ms. The interval in use is the gauge `halcyon.physics.air.interval` ([metrics.md](metrics.md)), 1 on a region with room. A balloon drifts the same at 8 as at 1 (0.5% apart) and a falling sheet within 13% |
| a script's fine tuning | the density, `llSetBuoyancy` and the gravity multiplier | **six pairs of `hal` functions and eight constants**: `halSetFluidModel(flags, on)` / `halGetFluidModel(flags)`, `halSetAirPressureCoefficient` / `halGetAirPressureCoefficient`, `halSetAirSkinFriction` / `halGetAirSkinFriction`, `halSetLiquidDrag` / `halGetLiquidDrag`, `halSetStaticFriction` / `halGetStaticFriction`, `halSetRollingResistance` / `halGetRollingResistance`, and `HAL_DEFAULT` (-1.0, which returns a multiple, the rolling resistance or the static friction to its default) and the seven bits of the fluid model (below). (Handoff brief 81 replaced the unreleased `halSetFeelsWind`, `halSetMagnus` and `halSetWaterDrag` pairs by the first and the third of these; none of them was ever in a release, so there is no alias.) The multiples take 0 to 100, the rolling resistance 0 to 1. They are the object's (any prim of the linkset sets the root's body), stored with the object, and with the density, `llSetBuoyancy` and the gravity multiplier **they are the whole set**. **The fluid model is a set of bits, as `llSetStatus` is** (owner, 2026-11-25): `halSetFluidModel(flags, on)` switches the bits it names on (TRUE) or off (FALSE) and leaves every other bit as it was, and `halGetFluidModel(flags)` is TRUE when every named bit is on. The bits, one group for the air and one for the liquid with the same three effects in each: `HAL_FLUID_AIR_WIND` (1), `HAL_FLUID_AIR_DRAG` (2), `HAL_FLUID_AIR_BUOYANCY` (4), `HAL_FLUID_AIR_MAGNUS` (8), `HAL_FLUID_LIQUID_CURRENT` (16), `HAL_FLUID_LIQUID_DRAG` (32) and `HAL_FLUID_LIQUID_BUOYANCY` (64). Every bit is on until a script switches it off; each bit switches only its own effect (a ball may feel the drag and not the wind: the air is then still air; a raft may be carried by the current and not buoyed). Jolt's own air damping applies exactly while `HAL_FLUID_AIR_DRAG` is off, so the drag is never counted twice and never missing; with every air bit off a body is out of the air as before, and with every liquid bit off it is not buoyed, not dragged and not carried by the sea (new). The wind acts through the faces' drag and so does the current: with `HAL_FLUID_AIR_WIND` on and the drag off nothing pushes the body, and likewise for the current. A body that is not round has no Magnus whatever the bit says; a scripted buoyancy still overrides the physical buoyancy in both media; vehicles stay exempt. A bit that is not defined is ignored on a set and a get naming one is FALSE. **There is no "all" and no "none" constant, and bits are only ever added: a bit's value and meaning never change and are never reused.** What is stored is the bits switched **off** (member 32; none off when absent), so an object stored or a script compiled before a bit was added has the new bit on. The earlier unreleased `halSetFeelsWind(FALSE)` also took the body out of the wind and drag but left the sea, which is `halSetFluidModel(HAL_FLUID_AIR_WIND | HAL_FLUID_AIR_DRAG | HAL_FLUID_AIR_BUOYANCY | HAL_FLUID_AIR_MAGNUS, FALSE)` now. `halSetStaticFriction` sets the static friction apart from the dynamic one and makes the material a custom one, as `llSetPhysicsMaterial` does; `halSetStaticFriction(HAL_DEFAULT)` (any negative number) gives that up, and the static friction is the dynamic one again (the material stays a custom one; it was clamped to 0). A control set on a prim that is not physical is kept and the object is marked to be saved, so a restart before anything else saves it does not lose it, and it is in effect when the prim becomes physical. **`llWind` keeps its one name; no function reads the wind but it.** No `iw` name was added: the `iw` names are deprecated in the script documentation ([lsl-coverage.md](lsl-coverage.md#the-iw-names-are-deprecated-new-names-are-hal--hal_)), with no notice in world, and go on or after 11.0, never in a 10.x release |
| the operator's control of the wind | the console's `wind` commands (deleted with the remote console) | `PUT /v1/running-regions/{id}/wind` (`regions:control`) and `running-region wind` in `halcyon-admin`: strength and variation, direction and variation, the two rates and the currents' strength, now and **not stored**; `GET` and `running-region wind-show` read them. **No scripted local sources** (a fan, a gust) |

**Found, for the owner.** (1) At a **region border** each region's wind runs on its own clock and terrain, so a balloon crossing it meets the neighbour's field at once: a step in its wind. **Recorded, not fixed** (decision 14); at the default strength it is under 2 m/s. (2) The wind is Zephyr's field as it is: it has no height profile and does not shelter, so a body behind a wall feels the same wind. (3) A body asleep in the sea is looked at against the current and the sea's density, not the air's. (4) **A prim with no physics body (phantom) keeps none of the controls**, as `llSetBuoyancy` keeps none; its getters answer the defaults.

### `ConfigurableWind`'s default wind falls to Zephyr's (handoff brief 81)

[compatibility.md](compatibility.md) row 96. **No database upgrade, no new setting.** The `ConfigurableWind` plugin's `[Wind] avg_strength` and `var_strength` default to **1.5 and 0.4 m/s** (a wind of 1.0 to 2.0), the same as `ZephyrWind`'s; they were 5 and 5 (0 to 11.7 m/s). The plugin's field reaches every light object since [the wind change](#realistic-physics-the-wind-and-the-controls-handoff-brief-79c), and a wind of 5 and 5 would slide a 6 kg box of 0.5 m at its peak. **A grid that set its own values keeps them**; a grid that relied on the old default and wants it back sets `avg_strength = 5` and `var_strength = 5` (`bin/Halcyon.sample.toml`, [configuration.md](configuration.md)). `SimpleRandomWind`'s `strength` defaults to 1, each component of its field being -1 to 1 times it (at most 1.42 m/s), under Zephyr's high end of 2 m/s, so it is unchanged.

### LSL behaviour changes: realistic physics, the avatar (handoff brief 79b)

[compatibility.md](compatibility.md) rows 92 to 95; [physics/adr/0007](physics/adr/0007-realistic-physics.md) has the design, the numbers and their sources, and an amendment of 2026-11-25 for the weight guard. No database upgrade, no setting, no new stored field.
**An avatar is a person of real mass now, and walks, runs, jumps and steps up by its legs.** The mass comes from the appearance sliders (body mass index times the height squared) and is never stored; the gait comes from the hip height the leg sliders make.

| What a script or a person does | Before | Now |
| --- | --- | --- |
| `llGetObjectMass(avatar)`, `iwGetObjectMassMKS(avatar)`, an attachment's `llGetMass()` and `llGetMassMKS()` | 94.43 kg for each metre of the avatar's height (150 kg at 1.59 m); an attachment of an avatar without a physics body answered 0 | **the avatar's mass from its sliders**: 67.8 kg with every slider in the middle, 22.7 kg at the minimum and 166.3 kg at the maximum (BMI 22 +/- the body fat, thickness and muscle sliders, held to 15 to 40, times the height without shoes squared). Attachments add nothing. The physics uses the same number (it used about 10 kg). A child agent still reads 0.01 and a key that is no avatar's 0 |
| a **bot's** mass | the same as an avatar's | the same, from its stored appearance |
| `llPushObject` on an avatar | the impulse over the 10 kg physics body | the impulse over the real mass: **about seven times less speed** than before |
| walking into a physical prim | a shove of up to 500 N for each m/s of the avatar's speed (1.6 kN at a walk) | **at most the foot's grip, 0.7 x m x g** (465 N at the middle): a light prim is still brought to the avatar's speed and no faster, a crate that the avatar's foot cannot hold against its own friction (about 90 kg of wood and more on the terrain) is not moved |
| standing on a prim | the weight of a 10 kg body | the real weight, with the guard that a move never changes the prim's vertical speed by more than **0.5 m/s** (it was 1 m/s: at 1 m/s a 2 kg board under a 70 kg avatar was pumped through the terrain once 79a gave the terrain a restitution). A platform of 1000 or of 50 kg, and a floating raft of 50 kg, carry an avatar (check 19) |
| an avatar pushed by a script or a collision | slowed by 2 a second of its speed on the ground, 1 a second in the air | **on the ground a steady 5.9 m/s^2** (the foot's friction, 0.6 x g), so it stops; **in the air by the drag** |
| an avatar that falls | held to 55 m/s | **the air's drag on its bounding box: about 58 m/s** at 70 kg (53 to 56 is a skydiver's). Only while it falls (in the air and not flying, a jump's airborne phase included); walking, running, standing and flying feel no drag |
| walking speed | 3.84 m/s asked, 3.86 achieved (a viewer measured 3.2) | **sqrt(0.25 g L), L the hip height**: 1.57 m/s at the middle sliders (1.22 at the minimum, 1.85 at the maximum) |
| running speed | twice the walk (7.7 m/s) | twice the walk: **3.14 m/s** at the middle (2.44 to 3.69) |
| flying speed | 4 times the walk: 15.36 m/s | **15.36 m/s**, a constant of its own (no longer tied to the walk) |
| a **bot's** speed (`SpeedModifier`) | multiplied the walk (and so the run and the fly) | multiplies the gait's speed: the walk, the run and the fly |
| jump | a vertical speed asked for as long as the viewer repeated the key: **0.01 to 0.36 m** (measured: a target of 8.4 m/s held one move or a quarter second gave 0.01 and 0.16 m; 11.5 m/s gave 0.02 and 0.36 m), whatever the avatar's size | **half the hip height as one impulse**, at sqrt(2 g x 0.5 L): **0.31 m at the minimum, 0.50 m at the middle, 0.70 m at the maximum (measured)**, however long the key is held; an avatar in the air cannot jump again |
| step-up | the controller was asked for 0.45 m for everyone; steps up to about 0.5 m were climbed | **0.33 L is asked** (0.20, 0.33 and 0.46 m); a sharp-edged step is climbed to about 0.12 m more (**0.30, 0.45 and 0.60 m** at hip heights 0.61, 1.006 and 1.4, measured). **Prim stairs with tall risers can no longer be walked up**: a riser of 0.18 m or less always works, a knee-high prim does not for a short avatar |
| the viewer's walk animation | played at the old walking speed's rate | **plays at about half its old rate** (the viewer scales the animation by the speed; 1.57 and 3.14 m/s are inside its limits) |

**What to change:** a script that read an avatar's mass and expected 94.43 kg a metre (a cart's load, a push scaled by it) reads about 68 kg at the middle and a number that depends on the sliders; scripts that scale by it are unaffected. A build that relied on a tall step (a knee-high platform, a stair with 0.4 m risers) needs lower risers or a ramp.
**Found, for the owner.** (1) The weight guard is 0.5 m/s where the record kept 1 (see the amendment at the end of ADR 0007: the measured sweep of the guard against the restitution). (2) The shove limit uses the avatar's own 0.7, the number of the record's 465 N, and not the pair with the terrain (0.65). (3) The old jump height the record gives ("several metres") is not what the code did: it was 0.01 to 0.36 m for a held target. (4) The avatar's push of a heavy crate stops at about 90 kg of wood on the terrain: a person cannot push a half-tonne crate, as in life.

### LSL behaviour changes: realistic physics, the avatar is a body in the world (handoff brief 79d)

[compatibility.md](compatibility.md) rows 109 to 112; [physics/adr/0008](physics/adr/0008-the-avatar-is-a-body-in-the-world.md) has the design, the spikes' numbers and the owner's answers of 2026-11-28; [physics-validation.md](physics-validation.md) has the checks (63 to 67) and the comparison table. No database upgrade, no setting, no stored field changes: everything is computed in the physics step. The avatar's capsule stays upright and is pushed, never knocked over; vehicles are exempt as in ADR physics/0007; wind on a standing, walking or flying avatar stays as it was (a contact is not wind).

**An avatar was not a body in the world: it moved only where its own controller sent it, a prim that hit it bounced off as off a wall, it had no momentum of its own and no friction held it.** Now:

| What a script or a person does | Before | Now |
| --- | --- | --- |
| a physical prim hits an avatar | the prim bounces as off a wall; the avatar does not move | the two exchange momentum with both real masses and the pair's restitution: **the avatar's change in speed is (1 + e) m_p v / (m_p + m_a)**, `llGetVel` of it shows the push, it slides and slows by the foot's friction (5.9 m/s^2), the prim rebounds as off a 70 kg body |
| a prim pressed into an avatar by a script's force | the avatar never moves | **below the foot's static grip, 0.7 x m x g (465 N at the middle sliders), the avatar holds; above it, it is pushed** (the friction of what the pressing prim rests on is taken off the press) |
| a wall, rail or cargo that moves with the platform an avatar rides | (the avatar was not moved by anything) | **nothing happens**: the avatar's speed in the exchange includes the floor's; a wall that moves into it relative to the deck pushes it |
| an avatar walks into a prim | the foot's grip limits the shove | the same: and **no reaction pushes the avatar back** |
| a hit on a jumping avatar, or any touch in the air | the avatar's own velocity was zeroed (a jump cut from 0.50 to 0.44 m) | it loses only what ran into the touched thing |
| a held key and a push on the ground | the key cancelled the push at once | the key adds the walk; **the push slows by the foot's friction only** |
| flight turned off at 15.36 m/s, keys let go | the avatar fell from rest (0 m across in 2 s) | **it keeps its whole velocity** and follows the ballistic path with the air's drag: 14.6 m across and 5.2 m down in the first second, level; it slides about 10 m after landing |
| a jump from a moving platform; a teleport within the region | the jump kept none of the platform's speed (it landed 1.8 m behind a platform at 3 m/s); a teleport kept nothing to drop | **the jump keeps the platform's speed** and lands on the platform; **a teleport (and any position set more than 8 m away) drops the momentum** |
| walking or running off a 3 m ledge, a key let go in a fall | the key held: 2.65 m beyond the edge; the key let go: straight down | **2.6 m beyond the edge either way; keys let go keep the speed** |
| the shove of an avatar that is falling, jumping or flying into a prim | the foot's grip, 14 N s over a move (it has no grip) | **its momentum, m_a times its speed into the prim**: flying at 15 m/s into a 300 kg crate gives it about 3.5 m/s |
| a still avatar on a slope | slid down every slope (0.26 m in 5 s at 10 degrees) | **holds below atan(mu_s) of its pair** (the terrain 32.9 degrees, wood 30.6), slides above at g (sin theta - mu_k cos theta); it still walks up slopes to 65 degrees and slides back once it stops |
| an avatar sitting on the ground | slid down slopes, was moved by anything | **held**: no slope, avatar or prim moves it, and **`llPushObject` and the sitter's own attachment's `llApplyImpulse` do nothing to it**; a constant force (`llSetForce`) set during the sit is kept for when it stands and does not act while it sits |
| an avatar on a moving physical platform | carried after standing on it for a second (it lagged 1.07 m behind 1 m/s) | **carried from the first touch** (0.07 m of settling) |
| an avatar walks into another | the other was displaced by the walker's overrun whatever the masses | **by mass**: the shove is limited by the walker's grip, the stander resists with its sliding grip (a key down: its static grip); two of the middle sliders push one along (2.8 m in 4 s), a heavy avatar moves a light one, a light one cannot move a heavy one |
| flying and a touch of the ground or a prim | flight ended on the touch, and the viewer's control launched the avatar up each time | **flying ends when the viewer lands it**, not on a touch; **a bot that stops on the ground stops flying** (it has no viewer) |

**What to change:** nothing is required. A script that `llPushObject`s a ground-sitting avatar, or an attachment of the sitter that calls `llApplyImpulse`, now does nothing to it (a constant force from `llSetForce` waits for the sitter to stand); a script that read `llGetVel` of an avatar after a hit or after flight was turned off reads a speed. A build that relied on an avatar being immovable by a physical object (a barrier of physical blocks, a ball game) now moves the avatar: make the blocks non-physical. A test or tool that counted on a still avatar sliding on a slope, or on flying ending at the ground, sees the new behaviour.

**For the owner, as decided (2026-11-28):** the ground sit is held against prims and `llPushObject` as well as slopes and avatars; walking up a slope that cannot be stood on stays; a stander with no key down resists an avatar with its sliding grip; the seed's box stack of region A is now eight boxes of 0.3 m (16 kg each, a walk topples them; 0.5 m boxes of 75 kg stand against a walk and a run and fall only to an avatar flying into them); the elevator's jitter is not in this design and nothing was built for it in 10.0. **Known limits:** (1) walking off the edge of a moving platform carries only part of the floor's speed (the controller spends about 0.45 s on the edge contact, riding in alternate moves; as before this change); (2) the take-off of a jump counts the floor's velocity twice for one move (a jump on a 3 m/s floor lands 0.07 to 0.115 m ahead); (3) landing gives back the velocity of the floor the avatar took off from, not the one it lands on: a floor that stops mid-jump leaves the avatar still on landing, and landing on a different riding floor loses momentum the same way; (4) an avatar standing within the controller's contact offset (about 1.5 cm) of a wall that moves with the deck it rides lags behind the deck, a limit of the character controller that is older than this change.

### LSL behaviour changes: strings are counted and cut in code points (handoff brief 80)

[compatibility.md](compatibility.md) row 80 and later; [unicode.md](unicode.md#lsl) has the table. No database upgrade, no setting, and **no stored data changes: a saved script state holds strings, never an index** (checked: the
state serializer writes a string as its text). Measured in Second Life (the beta grid, 2026-11-23): a string is counted and cut in **code points**, so no cut can fall inside a character. Halcyon counted UTF-16 units.

| What a script does | A script saw before | A script sees now (as in Second Life) |
| --- | --- | --- |
| `llStringLength(emoji)` | 2 | **1** (`e` and a combining accent are still 2; a composed `é` 1) |
| `llGetSubString(emoji, 0, 0)`; `llGetSubString(emoji, 1, 1)` | half of the emoji (U+FFFD); the other half | **the emoji; the empty string** |
| `llGetSubString("ab" + emoji + "cd", 2, 3)` | the emoji only (units 2 and 3) | **the emoji and `c`** |
| `llDeleteSubString(emoji + "x", 0, 0)`; `llInsertString(emoji, 1, "-")` | half an emoji remained; the text went between the halves | **`x`; the emoji and `-`** |
| `llSubStringIndex("ab" + emoji + "cd", "cd")` | 4 | **3** |
| `iwSubStringIndex(text, pattern, offset, caseSensitive)` | the offset and the result in UTF-16 units | **in code points**, like `llSubStringIndex` |
| `llOrd(emoji, 1)`; `llOrd(emoji, -1)`; `llOrd("a" + emoji + "b", 2)` | 63 (half of the emoji); 63; 63 | **0; the emoji's number (128512); 98** (`iwChar2Int` is the same, and 0 where it threw below the start) |
| `llStringLength(llChar(0x1F600))` | 2 | **1** |
| `llStringTrim` of a string with a no-break space (U+00A0) or an ideographic space (U+3000) at an end; `iwParseString2List`'s trim option | those spaces were removed (and U+0085, U+2003 and the other Unicode spaces) | **they stay**; only ASCII white space (space, tab, newline, vertical tab, form feed, carriage return) is removed |
| `llUnescapeURL("%E9")`; `llUnescapeURL("%F0%9F%98")` (an emoji cut short) | `%E9` and `%F0%9F%98`, left escaped | **`?`; `???`**: every byte that is not part of a valid UTF-8 sequence is one `?` |
| An inventory item's or folder's name (64 code points; 63 over AISv3) and an item's description (127) | counted in UTF-16 units: 31 emoji of a name, 63 of a description | **counted in code points**: 63 emoji of a name and 127 of a description are kept whole |
| `iwGetNotecardSegment(name, line, offset, length)`, `llGetNotecardLine` (`NotecardLineReadCharsMax`, 255) | UTF-16 units: a segment could end inside an emoji | **code points**; an emoji is never cut |

A script with no character outside the Basic Multilingual Plane (no emoji, no rare CJK, no mathematical letters) sees **no difference at all**: below U+10000 a code point is a UTF-16 unit. A script that handled an emoji by
counting two for it (a loop to `llStringLength(s) * 2`, a hard-coded offset) must count one. Negative indexes, an index outside the string, an inverted range and an insert past either end keep the rule these functions always had,
applied to code points (Second Life's probes asked none of them). A lone surrogate (a script cannot make one; a value from outside the script may be one) counts as one code point, and a search never finds a half inside a pair.
The inventory change touches no stored name (the limit applies when a name is set), widens no column (`varchar(64)` and `varchar(255)` in `utf8mb4` count characters) and shows a viewer at most 254 bytes of a name in its UDP lists, cut between characters.
**Not changed:** the limits of chat, instant messages, dialogs and hover text (UTF-16 units, cut between characters), and what `llToUpper`, search, sort, base64 and `llEscapeURL` do (equal already).

### Dead code removed before the 10.0 freeze (handoff brief 65)

[compatibility.md](compatibility.md) row 69. No database upgrade and no stored data changes. Everything here was either unreachable or had no sender in this repository; the freeze rule is that a removal lands before 10.0, because after it a removal costs 11.0.

- **The grid server's old REST routes `GET` and `POST /sims/<uuid>` and `GET` and `POST /regions/<uuid>` are gone** (`GridRestModule`, with `GridDBService.CheckReservations` and the grid-location reservation lookup only it used). A request to them now gets the HTTP server's `404`. Nothing in this repository, the compose files, the admin API or the website toolkit recipes sent to them, and a registration through them skipped the checks `simulator_login` makes (the grid's registration switch, the interface version, the key checks and the check that the region can be reached), so a region registers only through `simulator_login`, as every Halcyon region does. **If a hand-written tool of yours registered or read a region through these routes, use `simulator_login` (a region process) or the [admin API](admin-api.md) (the region definitions) instead.** The `reservations` and `logs` tables the old code named are not in Halcyon's schema, so no database change goes with this (the grid server's old log writer, whose only caller was the removed route, is gone too).
- **`bin/Halcyon.sample.toml` no longer lists nine keys that no code reads** (the `[WorldMap]` section, `[Startup] DrawPrimOnMapTile` and `TextureOnMapTile`, `[Messaging] MuteListURL`, `[Economy] CurrencyServer`, `LandServer` and `EconomyBaseAccount`: [configuration.md](configuration.md#the-sample-and-the-code)). A file of yours that carries them loads exactly as before: they were never read, so there is no warning and nothing to change.
- **Code nothing called was deleted** (about 80 files and 11,700 lines: classes, methods and commented-out blocks of the old OpenSim framework that had no caller in the source, the tools or the tests). No setting, route, console command, table, stored format or log line is involved; the build and the unit tests are unchanged.

### Click-to-walk works, and the dead chains and files are removed (handoff brief 65, owner decisions 2026-11-23)

[compatibility.md](compatibility.md) rows 70 and 71, [viewer-support.md](viewer-support.md) (the click-to-walk row). No database upgrade, no stored data changes, no setting added. The freeze rule is that a removal lands before 10.0.

- **A viewer's "Go here" now walks the avatar by rules.** It moved the avatar before, through the code written for a scripted attachment's `llMoveToTarget` (2.1 m/s on a test walk, loosely on the line, with no stuck check, time limit or request limit). The `autopilot` generic message (three decimal strings, the target's global position) now makes the region walk the avatar in a straight line to the target and stop within 0.75 m, running when Always Run is on and flying when the avatar is flying; it ends on the avatar's own movement key, a sit, a teleport, a crossing, a new request, three seconds without progress or a time limit. **There is no path-finding** (a wall in the way stops the avatar in front of it; a target in another region is walked towards up to the border only; wayfinding is a future item). A double click on the ground is the viewer's own movement and is unchanged, as is a script's `llMoveToTarget` from an attachment.
- **The `[RegionReady]` section of a region file is no longer read** (the `RegionReady` region module is removed). The message it was meant to send ("the region has finished starting", on `channel_notify`) hung on an event no code ever raised, so no region ever sent it; a file that still has the section loads as before and the section is ignored (no warning): delete it. A script that listened on that channel never heard anything, so none can depend on it.
- **Dead chains are gone.** The viewer-statistics path that nothing fed (`LLClientView.PopulateStats`, `IClientAPI.OnNetworkStatsUpdate`, `OnUnackedTerrain`, the UDP client's `OnPacketStats` and its counters); eight `EventManager.Trigger*` methods nobody called, the events they alone raised and the handlers that could then never run (`OnPermissionError`, `OnBackup`, `OnNewInventoryItemUploadComplete`, `OnRequestChangeWaterHeight`, `OnRequestParcelPrimCountUpdate`, `OnScriptTimerEvent`, `OnEmptyScriptCompileQueue`, `OnAllAvatarsFinishedCrossingOnGroup`); eleven `RegionCommsListener.Trigger*` methods nobody called and the grid-comms events and handlers that hung on them; the physics prim's never-raised `OnNeedsPersistence`; private fields that were assigned and never read; and code compiled out by a symbol nobody defines (the region environment data class and its store methods, a temporary-profile interface method). No stored data, setting, route or console command changes: the statistics the viewer shows for packets still read 0 as they did.
- **`share/` in the repository keeps only `RegionLoading`.** `share/junkCA` (a test certificate authority with its private key, and signing notes), `share/php` (a user-creation helper) and `share/Schemas` (two `xsd.exe` outputs of an old object part that the object XML no longer matches) are deleted. **None of them was ever in a release archive or an image** (`cd.yaml` copies `assets`, `inventory`, `data`, `database`, the licences, the sample file, `LICENSE` and `README.md`), so an operator has nothing to do.

### A region's prim count limit and its prim size maximums are two settings (handoff brief 65)

[viewer-support.md](viewer-support.md#the-size-maximums-and-the-prim-count-limit), [configuration.md](configuration.md#region-files). No database upgrade and no stored data changes. **Read this if a region file or a region definition sets `nonphysical_prim_max`, or if residents build prims larger than 256 m (or physical prims larger than 10 m):**

- **What was wrong.** A region file's `nonphysical_prim_max` was loaded as the region's prim **count** limit and the same number was taken as the largest prim in **metres**, so one number was both: a definition that said 15000 (the website toolkit's) held the region to 15000 prims and let prims be 15000 m on a side, and one that said 256 (which `grid init` and the Compose test grid wrote) gave the whole region room for 256 prims. `[Startup] NonPhysicalPrimMax` and `PhysicalPrimMax` took effect for no region.
- **The count keeps its key, and the key's name is misleading.** `nonphysical_prim_max` (and the admin API's `nonphysicalPrimMax`) is the region's prim **count** limit, as every existing definition already meant by it, and stays that (it is now also spelled `prim_limit`: [below](#a-regions-prim-count-limit-is-prim_limit-and-object_capacity-is-removed-handoff-brief-65)). A definition with 15000 keeps its 15000 prims. Nothing changes for the website toolkit's definitions, the admin API or the region XML.
- **The sizes have keys of their own.** The largest non-physical prim is the region file's `max_prim_size`, else `[Startup] NonPhysicalPrimMax`, else 256 m; the largest physical prim is the region file's `physical_prim_max` (it always meant a size), else `[Startup] PhysicalPrimMax`, else 10 m. A value of 0 or less is "not set". A size never depends on the count. `SimulatorFeatures` announces these two numbers, as before.
- **A region that sets a large `nonphysical_prim_max` is now held to 256 m prims**, where it was held to that many metres. **If residents rely on bigger prims, set the size**: `max_prim_size` (and `physical_prim_max`) in the region file, or `[Startup] NonPhysicalPrimMax` and `PhysicalPrimMax` for every region of a process (the admin API's definition has `physicalPrimMax` but no per-region non-physical size; the `[Startup]` setting is the way). Nothing already larger is shrunk: an object keeps its size until someone resizes it.
- **A region file written by an earlier `grid init`, or copied from the Compose test grid, says `nonphysical_prim_max = "256"`**: that is a count of 256 prims for the whole region (a parcel holds its share of 256), and it has been since the file was made. **Delete the line** (or set the count you want): with none, the region holds 45000 prims. A new `halcyon-admin grid init` and the Compose test grid write no prim limits.
- **The 45000 default is unchanged**, as is a scenic region's 5000.

### A region's prim count limit is `prim_limit`, and `object_capacity` is removed (handoff brief 65)

[viewer-support.md](viewer-support.md#the-size-maximums-and-the-prim-count-limit), [configuration.md](configuration.md#region-files), [admin-api.md](admin-api.md#region-definitions-through-the-api). No database upgrade and no stored data changes. **Nothing to do: an old region file, a website toolkit definition and an admin API client keep working as they are (one that sends `objectCapacity` is told so, below).** What changed:

- **The count has a clear name.** The region file's key is `prim_limit` (the admin API's field is `primLimit`); it is the region's prim **count** limit and nothing else. `nonphysical_prim_max` (`nonphysicalPrimMax`) was a misleading name for the same count and is **still read, as the count, when `prim_limit` is absent or 0**, silently (no warning: the website toolkit and the admin API's region XML keep writing it, and an operator cannot change what the toolkit writes). A definition or file that has both uses `prim_limit`. The loader writes neither key into a region file that lacks it, so a file with only the old key is not rewritten with both; `grid init` and the Compose test grid write neither.
- **The admin API** gives `primLimit` and `nonphysicalPrimMax` (equal) in every region definition and accepts either; **a request that sends both uses `primLimit`**. The region XML stays the toolkit's document and carries the count as `nonphysical_prim_max`. `halcyon-admin region create` and `update` have `--prim-limit` and keep `--nonphysical-prim-max` as its old name.
- **`object_capacity` is removed.** It limited nothing. A region file or definition that still has the key loads and the key is ignored; the admin API's `objectCapacity` field is gone (a request that sends it is `400`, as for any unknown field; a response no longer has it). The database column `objectCapacity` stays in the table and nothing reads or writes it.
- **`[Economy] ObjectCapacity` is removed** (one warning at start-up if a file still sets it; delete the line). It did nothing but feed the economy data message a constant.
- **A region's statistics message and its economy data now tell the viewer the region's real count limit**, where both carried a constant 45000: a region with `prim_limit = "15000"` reports 15000. The viewer takes the smaller of the statistics message's number and a parcel's capacity for the capacity it shows (About Land, Build tools, object weights, buy land), so a region whose count is above 45000 no longer shows its capacity cut to 45000, and one below it shows the limit, not more.

### The currency symbol is `hal$`, a per-grid setting, and SimulatorFeatures announces each region's prim limits (handoff brief 53)

[configuration.md](configuration.md#the-currency-symbol), [viewer-support.md](viewer-support.md#prim-limits-per-region-handoff-brief-53). No database upgrade. **Do this if your grid ever showed `I'z$` or `OS$`, or sets `[Economy] CurrencySymbol`:**

- **The default symbol is `hal$`, in both places that say it.** The region's `[Economy] CurrencySymbol` defaulted to the InWorldz `I'z$` and the user server's `currency_symbol` to empty, so a grid that set neither showed `I'z$` in chat and the viewer's own `OS$` on the login screen and in every price. Both now default to `hal$`, and the region also announces it to the viewer (`OpenSimExtras.currency` in `SimulatorFeatures`), which the viewer uses in place of `OS$` once it is in a region: every price in world agrees.
- **A grid that set `[Economy] CurrencySymbol` keeps it in the messages, and must now also set the user server's `currency_symbol` to the same text** (in `UserServer_Config.xml`). Before, the login screen showed `OS$` whatever the region said. The two processes cannot see each other's setting; there is no old-name or fallback shim.
- **A `UserServer_Config.xml` written by an earlier `grid init`, or copied from the Compose test grid, says `currency_symbol=""`**, which still means "send the viewer no symbol" (it shows `OS$`). Change it to `hal$` or your symbol. A new `halcyon-admin grid init` writes `hal$` to both files (`--currency-symbol` sets another).
- **The classified-advertisement alert** ("The minimum price for a classified advertisement is ...") named `I'z$` whatever the grid set; it now uses the grid's symbol.
- **Residents:** scripts that print a symbol themselves are unchanged. Nothing stored changes.
- **Prim limits are announced, per region.** `SimulatorFeatures` now carries `MinPrimScale` (0.001), `MaxPrimScale` and `MaxPhysPrimScale` (what the region enforces: 256 and 10 for a region made by `grid init`), so a viewer's edit tool stops at the region's maximum instead of an assumed 256. **No limit changes.** What a region enforces, and the separation of the prim count limit from the size maximums made in 10.0, is in [viewer-support.md](viewer-support.md#prim-limits-per-region-handoff-brief-53) and the item above.
- **`ExportSupported` is documented; the default (true) is unchanged.** What the key does, what a grid that sets it to false changes, and what it cannot protect: [viewer-support.md](viewer-support.md#export-permission-and-exportsupported). It is in the sample, commented.

### Account names may hold every Han ideograph and the small and historic kana (handoff brief 65 R5)

[unicode.md](unicode.md#what-the-identifier-profile-allowed-and-the-widening-of-2026-11-22) has the measurement and [ADR 0044](adr/0044-names-are-unique-by-confusable-skeleton.md) the decision. No database upgrade and nothing to run; **nothing that exists changes.**

- **Names that were refused at 0.9.x can now be chosen.** A new account's first and last name (the admin API's `POST /v1/users`, the console's `create user`, `halcyon-admin grid init --admin-name`) may now hold any `Unified_Ideograph` (the whole of the CJK main block, Extensions A to J and twelve compatibility ideographs: a resident whose surname is written with a rare character, such as the Yoshida surname with U+20BB7, was told it had an invalid letter) and the small and historic kana (the small katakana, the archaic and hentaigana, the small hiragana). 82,478 more characters are allowed (33,792 became 116,270).
- **A name that exists is not touched.** Every character allowed before is allowed, no stored name is re-checked or changed, and login never checked the profile.
- **The skeleton is unchanged, so a rare variant of a taken name is the same name.** The widening lets a name be typed; it does not let two names that look alike to the data coexist: 𠮷田 (U+20BB7 is U+5409 in `confusables.txt`) and 吉田 are one name, and whichever is registered second is refused `409 name_unavailable` ("That name cannot be used."), in either order. Expect support questions of that kind for rare forms; `halcyon-admin names conflicts` lists what exists, and `[NamePolicy] Confusables = off` allows both (and every other look-alike).
- **A viewer draws a rare ideograph only with a font that has it**; a name may show as boxes in a viewer without one. That is the viewer's limit, not a rule of the server.
- **If you regenerate the look-alike data** (`mise run unicode-data:build`): the task now needs `PropList.txt` of the same Unicode release as a fourth file (`--prop-list FILE`) and passes the version-controlled `tools/Halcyon.UnicodeData/identifier-additions.txt` itself ([unicode.md](unicode.md#the-generated-data)). The generated file is committed; nobody running a release has to do this.

### An object's name and description are limited in code points, not bytes (handoff brief 70)

[unicode.md](unicode.md#where-halcyon-differs-on-purpose) has the measurement. No database upgrade, no setting; **nothing that exists changes.**

- **A name is at most 63 code points and a description 127, where Second Life's limits are 63 and 127 bytes of UTF-8.** `llSetObjectName`, `llSetObjectDesc`, `PRIM_NAME` and `PRIM_DESC` of `llSetPrimitiveParams` and
  `llSetLinkPrimitiveParams`, and the name and description a viewer sends all cut at the last whole code point that fits. Measured in Second Life: a script that sets a name of 70 `é` and reads it back gets 31 of
  them, and 15 of 40 emoji; Halcyon gives 63 and all 40. A script that reads the name back and compares it with what it set will find it equal more often, never less; one that relies on the cut falling at 63 bytes
  (a name of non-ASCII letters it expects to be shortened) will see a longer name. Before this change the limit was in UTF-16 units (an emoji counted as two) for a script and there was none for a viewer's message.
- **A name that exists is not touched**: the limit applies when a name is set, never when an object is loaded or restored.
- **A viewer is shown at most 254 bytes of a name or description** (the field of the `ObjectProperties` message): a description of more than 63 emoji is shown cut, the stored text is whole.
- **Inventory item names and descriptions kept their limits then** (63 and 127 UTF-16 units over AISv3, 64 for the item model), where an emoji counts as two; brief 80 moved them to code points too, below.

### Two stored formats tolerate what a later minor adds (handoff brief 65, R12)

[adr/0047-rolling-upgrades-within-a-major.md](adr/0047-rolling-upgrades-within-a-major.md). No database upgrade, and **nothing to do or to see**: the inventory service reads a registration in the shared store that has something after the two ids and ignores it, and the estate map's insert names its columns, so a later minor can add to either without stopping the processes of this one. Everything Halcyon writes is exactly what it wrote before.

### Packet logging is retired: `debug packet` and `[Statistics.Binary]` (handoff brief 65 R7)

[configuration.md](configuration.md#settings-that-are-read-and-ignored), [admin-operations.md](admin-operations.md). No database upgrade and nothing to run. **Nothing stops working**: no viewer, script or tool of the grid used either, and an old configuration file still loads.

- **The console command `debug packet <level>` is removed.** It printed every packet, in either direction, to the process's standard output, past the log's redaction and with no limit on volume. It is no longer a command. `debug scene`, `debug crossings` and `debug oars` stay. A developer who wants to see what a viewer and a region say to each other uses the viewer-side comparison ([wire-comparison.md](wire-comparison.md)), which needs nothing from the simulator.
- **The `[Statistics.Binary]` section is removed**: `enabled`, `collect_packet_headers`, `packet_headers_period_seconds`, `region_stats_period_seconds` and `stats_dir`. It wrote the time, circuit code, packet type and size of every packet to `packets-<time>.log` binary files that no tool of the grid read. **A configuration that still has the section starts normally and logs one warning** for the section (`[Statistics.Binary] is ignored`), whatever keys it holds, and none of them is read. Delete the section to silence it; there is no replacement setting. Remove any `packets-*.log` files it left behind, they are safe to delete. The other `[Statistics]` keys and the metrics ([metrics.md](metrics.md)) are unchanged.

### A process refuses to start on a database that was not upgraded (handoff brief 65 R3, ADR 0047)

[database.md](database.md#the-schema-gate-a-process-does-not-start-on-a-database-it-was-not-built-for), [compatibility.md](compatibility.md) (row 64). **Run `hc-database --upgrade` before you start any process of this release** (step 2 of "Every upgrade" above: that was always the order, and now a process says so).

- **No process of this release starts on a database older than it needs.** The simulator, the user server, the grid server, the messaging server, the inventory service, the offline message service, the grid pages and the instant-message bridge each read `schema_version` once when they start, before they listen and before a region loads. For an `0.9.x` database that has not been upgraded, the line in the log and on the console is, with the numbers of the first series that is behind:

  ```text
  The core database schema is at upgrade 12 and this program needs upgrade 21. Run: hc-database --upgrade --type core (with an account that may change tables; docs/upgrading.md), then start this program again.
  ```

  The exit code is **1** (the configuration code), **also for the services on the service host**, where a hosted service that fails to start exits 3: a restart does not help, so a supervisor's restart loop is the sign (`docker ps` shows a rising restart count, `docker logs` shows that line). Run the command it names (`--type rdb` for a region database, with `--schema NAME`), then start the process again. The line never holds the connection string, the host or the schema's name. A database with no `schema_version` table at all is the same line with `upgrade 0`.
- **A newer schema of the same major never stops a process**: a grid whose databases the next minor upgraded can run the code of the previous minor (the rollback of [ADR 0047](adr/0047-rolling-upgrades-within-a-major.md)).
- **A database made or upgraded by a newer major stops a process and the upgrade tool.** `hc-database --init` and `--upgrade` now record the product major as a `major` row of `schema_version` (10 in this release; a database with the table and no such row counts as 10), `hc-database --upgrade` refuses a database whose recorded major is higher than its own and changes nothing, and a process refuses one with a line that names both majors.
- **An unreachable database is as it was**: the check names the exception's type in one warning and the process goes on, so a service that connects to its database lazily still starts and one that connects at start-up fails where it did. The first request or start-up step that needs the database fails as before.
- **`hc-database --upgrade` gives up on a lock after 10 seconds** (`lock_wait_timeout` for its own session) instead of waiting for a long transaction and queueing the grid behind its `ALTER`. The message says what happened, the script is not recorded, and running the upgrade again is safe.
- **A region's `estate_connection_string` is checked as a core database** (the estate tables are core's), and it defaults to the `storage_connection_string`: a region whose storage string names a region-only schema and whose estate string is not set did not work before (there are no estate tables there) and now stops at the gate. Set `estate_connection_string` to the core database.
- For whoever writes upgrade scripts: [database.md](database.md#what-a-minors-script-may-do) (the rules a minor's script keeps and the test that enforces them, `database/upgrades/majors.toml`).

### Content-loss fixes: a physics shape type, the worn list and a script's Running box (handoff brief 65 R8)

Nothing to run, no database upgrade, no setting. Behaviour that lost residents' work is fixed; what it changes for an operator is below.

- **A prim's physics shape type is kept.** The type chosen in the editor (None, Prim, Convex Hull) or by `llSetPrimitiveParams([PRIM_PHYSICS_SHAPE_TYPE, ...])` was written only when something else also changed the object, so a restart reverted it, mostly seen in objects of many prims (issue 117). It is written at the next save now. An object whose type was lost before the upgrade stays as it is; set it once more.
- **An OpenSim archive's physics shapes are read.** OpenSim writes the type as an element of the part; Halcyon reads it now (it was ignored, so a mesh built to be walked through, or a decorative one set to None, came in solid). Halcyon's own archives are as before. Other differences between OpenSim and Halcyon archives remain ([issue-triage.md](issue-triage.md), issues 92 and 111).
- **Worn attachments are not forgotten.** An object attached from the world ("Attach To" on a rezzed object) was not saved in the avatar's worn list until something else saved it (only an attachment worn from the inventory was), so a log out soon after, and the next login, showed fewer items worn. And an attachment that could not be rezzed at login (the inventory or asset store slow or away) was dropped from the list by the save that follows the login; it stays now unless the inventory says its item is gone (a read that fails because the database is away does not say that; an item another avatar owns is gone for this one and is dropped from the list). The list is also whole while a login is still rezzing it: a save that fell in the middle of the rez wrote only the items rezzed so far. The item itself was never lost from the inventory; it was found there, not worn.
- **A script's Running box is kept.** A stopped script stayed stopped until a restart, then ran (its state was not saved when the box changed), and a Shift-copy of an object started every script of the copy. Both keep the box now: the copy's script is stopped, and stays stopped across a restart (its state is stored when the copy is made, and its `state_entry` runs when it is started). An object taken into the inventory and rezzed again carries each script's state, the box included (the state the take writes holds it), which is why only the Shift-copy needed the change. **A Shift-copy asks the script engine which of the original's scripts are stopped on the viewer's packet thread, and waits at most half a second for the answer**; when the engine is too busy to answer in that time, or has not loaded a script yet, that script is treated as running and the copy's runs, as every copy's did before.
- **A terrain tile loaded from a larger file** (the admin API's `terrain:load` with a `tile`) is sent to the viewers and put into physics; it was installed and neither was done until something else changed the terrain.

### The experimental instant-message bridge is built from source (handoff brief 65, R9)

[in-world-messaging.md](in-world-messaging.md), [containers.md](containers.md#building-locally), [setting-up-a-grid.md](setting-up-a-grid.md). No database upgrade. **Nothing needs doing if the grid does not run the bridge**, and a grid without it is complete: the built-in offline message service is the default.

- **The bridge (`Halcyon.ImBridge`, `halcyon-imbridge`) is experimental and no longer a release artifact.** Its brief is shelved: the code stays and is tested, but the published container images do not include `halcyon-imbridge` (it is not in the default group of `deploy/docker/docker-bake.hcl`) and the release archives do not carry `Halcyon.ImBridge`.
- **If you run it**, build it from source from a checkout of the version you run: `docker buildx bake -f deploy/docker/docker-bake.hcl halcyon-imbridge` (or `mise run images:build:imbridge`) for the image, `dotnet publish src/Halcyon.ImBridge/Halcyon.ImBridge.csproj -c Release -r linux-x64 --self-contained true -o <dir>` for the process. A project made by `halcyon-admin grid init --im-bridge` or the Compose phone overlay names the image `halcyon-imbridge` in the registry it uses (`HALCYON_REGISTRY`, `HALCYON_TAG`): build or push it under that name.

### The version is 10.0.0: three fields, no revision, and the interface version is the major (handoff brief 65 R1)

**The old line's last version is `0.9.45`; this release is `10.0.0`.** Nothing to run for the number itself, but three things change that a script author or an operator can see:

- **`llGetEnv("sim_version")` is three fields** (`10.0.0`), where it had four (`0.10.0.9999`, the last the days since 2000-01-01). A script that reads the fourth field with `llList2String(llParseString2List(v, ["."], []), 3)` now gets an empty string; a script that compares the first fields as numbers sees `10` where it saw `0`, so a check written for the old numbering (`major == 0`, or "minor at least 9") needs rewriting. `llGetEnv("short_version")` and `llGetEnv("long_version")` are both `Halcyon 10.0.0`: the trailing ` R9999` of `long_version` is gone.
- **The same three fields appear everywhere the version does**: the version the viewer is told on arrival in a region (the channel version of `AgentMovementComplete`, which Firestorm compares for equality and displays), `llRequestSimulatorData(…, DATA_SIM_RELEASE)`, the `llHTTPRequest` default user agent (`Halcyon LSL/10.0.0 (Mozilla Compatible)`; `[Network] user_agent` still overrides it), the metrics resource attribute `service.version`, and the `Version` field of `GET /v1/process` and of the grid and user servers' status replies. A dashboard or alert that matched the old four-field text needs the new one.
- **A region and a grid server of different majors refuse each other.** The interface version they compare is now the product's major (10), where it was 4 from 2015 on. A region of the `0.9.x` line that registers with a 10.0 grid server is refused with the grid server's "interface version" message (it names the version to change to); a 10.0 region registering with an old grid server is refused by that server's own check. There is no mixed grid across this boundary: upgrade every process, as the checklist above says. The interface version changes with the major and with nothing else.

For whoever builds Halcyon: the `HalcyonRevision` build property is gone (a reproducible build needs nothing now: the version has no date in it), and `-p:HalcyonRelease=true` selects the release form of the version (above). The release workflow splits its tag into `VersionPrefix` and `VersionSuffix`, so a candidate tag `v10.0.0-rc.1` builds; the container build does the same with its `VERSION`. No table, column, setting, stored format or message other than the interface version changes, and the website toolkit's canaries are untouched ([compatibility.md](compatibility.md), row 59).

### Security: a region or server with no grid key, or the key `null`, no longer starts (handoff brief 64 stage a)

**Read this one before you start anything.** The grid key (`[Network] grid_send_key` and `grid_recv_key` in a region, and the keys in `UserServer_Config.xml`, `GridServer_Config.xml` and
`MessagingServer_Config.xml`) is the grid's root secret, and its default was the literal text `null`, which nothing refused. With it, anyone who could reach a region's HTTP port could log in as any avatar and rez any
object ([security.md](security.md#the-grid-key-is-the-grids-root-secret-and-there-is-no-default-handoff-brief-64)).

- **A process whose key is unset, empty or `null` now refuses to start**, with one fatal line that names the setting (the attribute, in a server's XML file) and says how to make a key. Each of the send and the receive
  keys is checked. **Nothing to do if your configuration already sets real keys** (the Compose files, `halcyon-admin grid init` and the developer grid already do: the Compose test grid's key is a public test string,
  `halcyon-test-grid-key`, and is for the test grid only; set `HALCYON_GRID_KEY` for anything else).
- **If it stops with that line**, give every process of the grid the **same long random secret** (`openssl rand -hex 32`; `grid init` writes one): in a region `[Network] grid_send_key` and `grid_recv_key` (or
  `HALCYON__NETWORK__GRID_SEND_KEY` and `..._RECV_KEY`); in the three XML files `grid_send_key`, `grid_recv_key`, the `user_*`, `asset_*` and `sim_*` pairs you have, as `$HALCYON_GRID_KEY` or the value. The
  grid server's `sim_recv_key` must equal the regions' `grid_send_key`, and its `sim_send_key` the regions' `grid_recv_key`. A value that starts with `$` and names an environment variable that is not set is refused
  too (it used to be used as the key, text anyone can read in the file). **In a region a key that begins with `$` is refused as well**: the region's `Halcyon.toml` and its `HALCYON__NETWORK__*` overlay expand no
  `$NAME`, so `grid_send_key = "$HALCYON_GRID_KEY"` would have been sent as that literal text. Write the secret, or set it as `HALCYON__NETWORK__GRID_SEND_KEY` in the environment.
- **A key shorter than 16 characters starts the process with one warning** (never quoting the key); it is not refused. `openssl rand -hex 32` makes 64.
- **A deliberately insecure grid** (a throwaway on one machine) may set `[Network] allow_insecure_grid_key = true` in a region, or `allow_insecure_grid_key="true"` in a server's file: the literal `null` is then accepted
  and the process logs **one warning** at start. A key that is not set at all is refused even then. Prefer a real key.
- **`bin/Halcyon.sample.toml` no longer sets the keys** (they are commented out with the instructions), and `[Network] user_send_key` and `user_recv_key` have no default (nothing checks them yet).
- **Every call to a region's XML-RPC and REST interregion endpoints now carries `Authorization: Basic base64(key:key)`** with the grid key, checked before the body is read. Halcyon's own senders send it: the regions,
  the user server's `expect_user`, and the instant-message bridge, which has a new required setting, `[ImBridge] grid_key` (`HALCYON__IMBRIDGE__GRID_KEY`; a bridge without it does not start; the Compose phone overlay and `grid init --emit` set it). **A process
  that is not Halcyon at this version is refused:** the old release line's user server cannot log anyone in to a new region (`expect_user`), its regions' instant messages, friends' presence and
  `land_data` calls are refused by a new region, and the old line's `check` and the website toolkit's calls to those methods get `401`: upgrade the processes of a grid together, regions and servers at once.
  `grid_instant_message`, `presence_update_bulk`, `terminate_friend`, `land_data` and `expect_user` are reachable only at `/xmlrpc/<method>`, not as a method named in a POST to `/` (`check` was too, and is now gone: see the follow-up below).
- **A body over its bound is `413`, unread**: 32 MiB for an agent, 64 MiB for an object in XML, 32 MiB for an object in protobuf, 16 KiB for a neighbour message and the Plus calls, 1 MiB for an XML-RPC call (the bounds
  and the measured sizes are in [configuration.md](configuration.md#what-the-interregion-endpoints-of-a-region-take); no sound sender is near them).
- **The grid, user and messaging servers read at most 1 MiB** of an XML-RPC body (a body-dispatched call or one at `/xmlrpc/<method>`) or an LLSD body, and answer a larger one `413` unread; they had no bound. No sender of these servers' calls comes near it. A region's LLSD route is 16 KiB and is entered only at a path with an LLSD handler.
- **The `Send` and `SendWithGridKey` XML-RPC calls never follow a redirect** (a `3xx` is a failed call), so the key in `Authorization` cannot be carried to another host. A grid key is no longer written to the grid server's log when a region fails to register (the received and expected keys used to be in the line).
- **A fault no longer carries a stack trace or an exception's text**: the caller gets `Internal error` (XML-RPC) or `Error`; the log has the exception and the caller's address.

### Security: a region checks what another region tells it (handoff brief 64 stage b)

**Nothing to run, no table or setting changes, no stored data changes.** What a region now refuses or ignores in what the grid key gets past ([security.md](security.md#what-the-grid-key-can-still-do-and-what-a-region-now-checks-itself-handoff-brief-64-stage-b)
has the reasoning and what stays trusted). Upgrade the regions and the user server together, as for stage a. What you may notice:

- **An avatar arriving at a region over the wire (a login through `expect_user`, a teleport or a neighbour's child agent through `POST /agent/`) is checked against the user server's record of its session.** A region
  that cannot reach the user server (3 s) refuses the arrival with "This region could not verify your session. Please log in again." and logs why. The user server's `check_auth_session` now needs the grid key in
  the `Authorization` header, and a region's call carries it, so a region and a user server of different versions do not mix (the old release line never called it). A confirmed session is remembered 10 s.
- **`GET /agent/<id>/<handle>/` and the whole `/object/` endpoint are gone** (a `GET` of an agent answers as any unsupported verb, `/object/` answers `404`). No sender in this repository used either. An older
  release that sent an object to `/object/` would now see its crossing fail; every release that has `/object2/` uses that.
- **A neighbour message about a region the grid server has not registered is refused (`403`)**, and a region keeps the grid's record of a neighbour (not the message's host and ports). A neighbour that is
  not in the grid server's list (a region that was never registered, or one registered at another address than it announces) is therefore never a neighbour. If a region does not appear to its neighbours after a
  restart, check that it registered (the grid server's region list) before looking at the message.
- **Scripts in a crossing object or attachment are compiled again on the receiving region.** The regions no longer send compiled script bytes and ignore any they receive; the first time a script runs in a region
  it has to be compiled from its asset (the compiled script is shared by asset id afterwards). The script's state still crosses. For a script-holding vehicle that enters a region it has never been in, the scripts
  start a moment after the object arrives; the object itself arrives as before.
- **An object whose owner the user server does not know, or with no owner, is refused** when it crosses, whatever `[Startup] StrictAccessControl` says (that setting still decides the region and parcel rules).
  An object of more than 256 parts is refused. A cancel of an object crossing (`DELETE /object2/`) works for the crossing that was cancelled only.
- **After a crossing the active group's powers are the groups service's** (they were 0 until the viewer selected the group again), and a god level after a crossing is at most the user server's.
- **Nothing in the compatibility surface for the website toolkit changes** (no table, no endpoint it uses).

#### After the review of that stage

What changes again for an operator (no table, no setting; [security.md](security.md#found-in-review-of-stage-b-and-fixed) has the reasoning):

- **An attachment is never created through `/object2/`** (`400`, and the in-process path refuses it too); an avatar's attachments travel in its child agent update only, and **each must name an inventory item that is the
  avatar's own, an object, and not worn already**, or that one attachment is dropped (the avatar is not): the region logs `An attachment in the child agent update of <id> is dropped: <reason>`. A crossing or teleport
  with attachments costs one inventory read each, on the arrival's `attachments` phase ([crossings.md](crossings.md#what-the-review-of-stage-b-added-to-the-arrival-not-measured-on-a-grid)). Worn attachments are never dropped for a legitimate crossing; if one is, the log line says why.
- **A saved script state that does not fit its script is not used** (the script starts as a new one, its state entry runs, and the log has `The saved state of script item <id> ... is not used: <reason>`). A state the VM wrote always fits.
- **A `/object2/` create is answered `503` ("Busy") when 256 crossings are being handled at once** (it is not rezzed; the sender's crossing rolls back as for any failed create).
- **A neighbour's up message repeated within 5 s is answered as a heartbeat; a message about the region itself is `403` (down as well as up and heartbeat); after a failed question to the grid server, lookups are answered
  "no such region" for 2 s** (a neighbour that starts in that window is found by its next up message or heartbeat).
- **The release call to the departing region is sent to the record resolved when the avatar arrived, and when the grid server cannot be asked it is tried again for 7 s**; a viewer that arrived while the grid server was
  down no longer leaves the departing region rolling the crossing back.
- **An owner the user service does not know is remembered 60 s** (1,024 at most) when an object of theirs crosses; an owner who has just been created, or who the user server could not produce, is refused for up to that long.
  **Objects of a bot's owner that exists only in the region the bot lives in (a temporary profile), and of an owner loaded from an archive who is not an account of this grid, cannot cross.**
- **The session check makes at most 16 questions to the user server at once** and refuses the rest at once (the avatar is told to log in again).

### Security: loose ends of the grid key work (handoff brief 64 follow-up)

**Nothing to run, no table or setting changes, no stored data changes.** Upgrade the regions and the user server together, as for stages a and b ([security.md](security.md#loose-ends-of-the-grid-key-work-handoff-brief-64-follow-up)
has the reasoning). What you may notice:

- **A region's calls that carry the grid key never follow a redirect.** A neighbour, or a proxy in front of one, that answers a call with a `3xx` no longer makes the sender call the address it names: the `3xx` is the answer
  (a region reaches its neighbours at the grid's record of their address, which must be the final one).
- **A region answers `DELETE /agent/<id>/<handle>/` with `403` and does nothing when the agent is a root agent there.** Only the close of a child agent (what a region sends a neighbour when the avatar logs out or the
  neighbour leaves its view) is acted on; a teleport or crossing ends with the separate `release` call, which is unchanged. An older release that closed a *root* agent of another region this way would see it refused.
- **The XML-RPC method `check` is gone from a region** (it answered a ping with the handles and ids of the region's process; nothing in this repository sent it). A tool of yours that called it now gets a fault.
  The website toolkit does not call it, as far as its recipes in these docs go.
- **The grid server's old REST routes `POST /sims/<uuid>` and `POST /regions/<uuid>`**, which register a region and which nothing in this repository calls, now store a region only when the request's `authkey` is the
  grid's `sim_recv_key` (they stored it when the key was *wrong*), and `GET /sims/<uuid>` no longer answers with the region's stored key. If a hand-written tool of yours used them, it must send the sim receive key.
- **The user server limits the cache flush of its session check** to one per avatar per 3 s: a region's question about a session that does not match is refused at once inside that window. Before, every
  mismatch flushed the avatar's cached profile and asked again, so a stream of invented sessions naming a real avatar cost a profile reload each.

### Legacy viewer paths retired (handoff brief 19)

**Nothing to run, no table or setting changes.** Viewers are asked which of their old paths they still use ([legacy-viewer-paths.md](legacy-viewer-paths.md) has the evidence from the source of
Firestorm's OpenSim build, Cool VL Viewer and Kokua); a path goes only when every target viewer prefers the modern one. What a resident or an operator may notice, per retirement:

- **The UDP transfer of an asset by ID is gone, and a login with Aperture down is refused.** A viewer that asks for an asset this way (`TransferRequest` of source type 2) is always told the asset is missing:
  Aperture is mandatory, so every agent a region admits has `ViewerAsset`. **A region whose Aperture does not answer when an agent arrives now refuses the login** with the message "This grid's asset service is
  unavailable. Please try again later." (before, the login went ahead and the avatar was left with no textures, meshes or assets: a cloud). **To see it**, the region's log has `[APERTURE] No Aperture instance acknowledged the registration of a
  capability (...): the agent is refused a session.` (or, for one that could not be asked at all, `Could not register caps with Aperture ...`) followed by `[SCENE]: Region <name> refusing incoming root agent <name> <id>: This grid's
  asset service is unavailable. ...`; the existing two-second retry budget still applies, once per arriving agent. Start Aperture (or fix `aperture_server_port` and `aperture_server_caps_token`) and the next login works: nothing needs a restart
  of the region. The region's readiness probe does not change (it never looks outside its process). Firestorm and Cool VL Viewer ask for an asset by ID only when the region has no `ViewerAsset`, with one exception that Halcyon does not work around: Cool VL Viewer, on a grid that looks like OpenSim,
  decides when it queues a request, before it has read its capabilities, and so asks for its first terrain assets and wearables over UDP; those are answered "unknown asset", and **some early assets can be missing on a first login in Cool VL Viewer
  until they are requested again** (a viewer-side matter: [legacy-viewer-paths.md](legacy-viewer-paths.md#2-udp-asset-transfers)). A viewer old enough to have no `ViewerAsset` support cannot read those assets by ID at all any more.
  **Still served over UDP**: an item in an object or in an inventory (scripts and notecards in a prim, the script editor) and the estate covenant, and avatars' baked textures (`RequestImage`, **for baked textures only** since brief 19a: next item).
- **The UDP `LinkInventoryItem` and `RemoveInventoryObjects` messages are gone.** Firestorm's OpenSim build and Cool VL Viewer send a link request only when the region offers no AISv3 (Kokua never does), and no target viewer has `RemoveInventoryObjects`; viewers make and remove links through the inventory service. The link-only fix of the earlier "Security fix" item below has nothing left to constrain over UDP. **The current-outfit sync is removed**: `[AvatarFactory] EnableCOFSync` (default `false`) was fed by those two messages and is ignored now.
- **The legacy Windlight capability `EnvironmentSettings` is gone.** Firestorm's OpenSim build, Cool VL Viewer and Kokua ask for it only when the region offers no `ExtEnvironment`, which Halcyon always does, so a resident sees nothing. A viewer that
  has only Windlight (no EEP) shows the viewer's own default sky. **Nothing is deleted**: a region's old `regionenvironment` row is read as before to make its first EEP environment, the conversion runs at the first start after
  the region-database upgrade as in the previous release, and a restored old backup converts again. The setting `[Environment] Enabled` is ignored now (the extended environment is always on, **whatever the key says**: an `Enabled = false` kept to
  silence the legacy module no longer switches anything off) and may be removed from `Halcyon.toml`; a configuration that still sets it starts normally, with one start-up warning that names it.
- **The UDP inventory fetch is gone** (`FetchInventoryDescendents` and `FetchInventory`). Firestorm's OpenSim build sends them only when the region offers no AISv3 and no fetch capability (or when a resident switches `FSUseAis3Api` or
  `UseHTTPInventory` off in its debug settings); Cool VL Viewer and Kokua have no such message. **A region now needs the inventory service**: with no `[InventoryService]` section a region has no way to give a viewer its inventory, and logs an error at start-up.
  A viewer that still sends the retired messages gets no answer, one alert per login that says to turn on HTTP inventory, and one Debug line per message type in the region's log (not the unhandled-packet warning for each packet).
  **A resident who has switched `FSUseAis3Api` off** in Firestorm's debug settings also sends outfit links (`LinkInventoryItem`) over UDP, which are dropped now: wearing and changing an outfit then does not persist across logins. This is an
  accepted trade-off of retiring the path; the setting is on by default.
- **The five UDP inventory writers are gone** (owner decision, 2026-11-22): `UpdateInventoryItem`, `UpdateInventoryFolder`, `RemoveInventoryItem`, `RemoveInventoryFolder` and `PurgeInventoryDescendents`. Firestorm's OpenSim build and Cool VL Viewer send them
  only when AISv3 is not available, and Kokua never does; with AIS on (the default) a viewer renames, deletes, empties the trash, purges and changes the permissions of an item or folder through the inventory service, and a resident sees no difference.
  **A viewer with its AIS debug setting off can no longer update or delete inventory**: Firestorm's `FSUseAis3Api` and Cool VL Viewer's `UseAISForInventory` (in Cool VL Viewer, `UseHTTPInventory` off also stops it asking for AIS). Such a viewer's renames,
  removals, purges and permission changes of items and folders are dropped, and do not persist across logins; the viewer is told once per login, in an alert, to turn on HTTP inventory (and AIS), and the region's log has one Debug line per message type
  naming the agent (not the unhandled-packet warning for each packet). Moving, copying and creating items and folders (`MoveInventoryItem`, `MoveInventoryFolder`, `CopyInventoryItem`, `CreateInventoryItem`, `CreateInventoryFolder`) are unchanged,
  and so are the messages the region sends a viewer. **Nothing to run**: no table or setting changes (`[InventoryService]` was already required). Two small differences for a viewer that uses AIS: a refused permission change on a worn item is a `403` whose message is
  the old alert's words, and a purge of a folder that is not in the trash or lost and found is no longer refused by the region (viewers with AIS delete folders outside the trash on purpose: wearable favourites, outfits). The inventory service's rules
  for folders and items are the ones the region applied, tested through the service ([inventory/udp-writers-migration.md](inventory/udp-writers-migration.md)).
- **The UDP texture path serves baked textures only, the dead texture-download module is gone, and a metric is removed** (owner decision, 2026-11-22, brief 19a). Firestorm's OpenSim build and Cool VL Viewer fetch every avatar's baked texture from the
  avatar's region over UDP (`RequestImage`) and every other texture over HTTP from `ViewerAsset`, which Aperture serves. A region now queues a `RequestImage` only for a texture that is a bake of any avatar in the scene, one an agent now in the scene
  uploaded (`UploadBakedTexture`) or one the bake cache named to such an agent; for every other ID it answers `ImageNotInDatabase` at once and reads nothing from the asset store (one Debug line per circuit, the first time). **What a resident may notice**:
  with the viewers' defaults, nothing. A resident who has switched HTTP textures off (`ImagePipelineUseHTTP`, in both Firestorm and Cool VL Viewer) used to get scene textures over UDP from the region and now gets none (the viewer marks
  them missing and surfaces stay grey): switch HTTP textures back on. **The metric `halcyon.region.texture.blocked_requests` is removed** (only the dead texture-download module recorded it, so it always read zero; take it out of a dashboard or alert,
  where one still names it). `TextureDownloadModule` and the classes only it used are deleted (it never ran a request: `RequestImage` never raised the event it listened to); nothing configures it. **Nothing to run**: no table, setting or stored
  format changes. [legacy-viewer-paths.md](legacy-viewer-paths.md#1-udp-texture-download-kept-for-baked-textures-only) has the rule, the viewers' source it rests on, and the kept list, which stands for all of 10.x (`TransferRequest` of source 3 and 4,
  `CreateInventoryItem`, `CreateInventoryFolder`, `MoveInventoryItem`, `MoveInventoryFolder`, `CopyInventoryItem`, the UDP task inventory listing with the `RequestTaskInventory` capability beside it, every server-to-viewer inventory message).

### Terrain PBR: run region database upgrade 4 (handoff brief 61)

A region can have four PBR materials on its terrain ([ADR 0043](adr/0043-terrain-pbr.md), [pbr-materials.md](pbr-materials.md#terrain)). **Run `hc-database --upgrade --type rdb` on every region database before
starting a region of this release**: region upgrade 4 adds one table, `region_terrain_materials` (nothing existing is changed or read, no row is written, `regionsettings` is not touched; safe to run twice; a
database made from the current dump has it already). Until a region's database has had it the feature is off and not announced: the region logs one error that says to run the upgrade, serves no `ModifyRegion`
capability and does not announce `PBRTerrainEnabled` or `PBRTerrainTransformsEnabled`, and everything else in the region is as before. A region that never has a material set stores nothing new and behaves exactly as it did.

**Review fixes to terrain PBR (nothing to run).**

- **Every capability's request body is now bounded.** A capability URL is a resident's own, and a handler that took no bound read whatever was sent to it into memory before its own limits were asked. A `GET` capability refuses a body of more than 1 KiB, the small asks (an uploader, a home location, a voice account, agent preferences, a terrain or estate change) 16 KiB, the capabilities that take lists (object costs, the materials a viewer saves, object media) and `RenderMaterials` 1 MiB, an uploader's bytes and the mesh upload ask 32 MiB, the event queue poll 1 KiB and the legacy region console line 16 KiB, all with `413` and the body unread. The limits are well past what any viewer sends; a script or tool that posts a larger body to a capability URL gets `413`.
- **An archive whose settings replace the region's and whose terrain materials entry is bad (corrupt, invalid, too large, or naming an unstored or unusable material) now clears the region's material set**, as an archive with no such entry already did: the settings put back the legacy textures and a leftover set would hide them. A merge load, or an archive with no settings, leaves the set alone. The load does not fail either way, and the log says which happened.
- **A terrain material message that re-sends the region's own materials, or uses the blank material, now reads each distinct id once** to check it still names a stored, valid material (before, those ids were taken on trust); and a message that mixes textures and materials stops loading assets at its first conflict.


### Security: a user with no presence who is not in a group is no longer a member

**Nothing to do.** The permissions module treated a user the region had no avatar for (the offline owner of a script) as a member of **every** group for the checks that only ask "is a member": group-shared objects (modify,
copy, task inventory, notecards), parcels set to a group and the group-owner test for scripted returns ([security.md](security.md#a-user-who-is-not-in-a-group-is-not-a-member-of-it); every earlier release has it).
Now the groups service is asked and the answer fails closed. What you may notice: a script owned by someone who is **not in the group** can no longer modify, copy or edit the inventory of a group-shared object, and
one owned by a real member still can; a script deeded to a group returns objects with `PERMISSION_RETURN_OBJECTS` only when the granter is in the Owners role. The groups service is asked once per user and group for 15
seconds, as before; a region with no groups module has no group members at all for these checks. No setting, table or stored data changes.

### LSL link sound: five new functions, four that did nothing now work, nothing to run

**Scripts can now call `llLinkPlaySound`, `llLinkStopSound`, `llLinkSetSoundQueueing`, `llLinkSetSoundRadius` and `llLinkAdjustSoundVolume`** (function table entries 590 to 594; a script compiled before keeps working and no old entry moved), and use `SOUND_PLAY`, `SOUND_LOOP`,
`SOUND_TRIGGER`, `SOUND_SYNC` and `PRIM_COLLISION_SOUND`. **`llLoopSoundMaster`, `llLoopSoundSlave`, `llPlaySoundSlave` and `llTriggerSoundLimited` are real now**: they used to shout "Command not implemented" on the debug channel and do nothing, so a script
that called one (and was told so) now plays the sound. **No table, column, setting, stored format or message changes**: nothing to run, and the website toolkit's canaries are untouched. The script editor's keyword file (`LSLSyntax`) lists the
new names; viewers fetch it again because its id is the hash of the file.

Things a script author may notice: a sound named in these functions must be a **sound** in the script's own prim's inventory (a notecard of that name is not one) or a key; anything else is one error on the debug channel and the call does
nothing. `llLinkAdjustSoundVolume` sleeps a tenth of a second, as `llAdjustSoundVolume` does; the others have no delay. Halcyon has no per-object limit on how many sounds a script may start (Second Life averages 22 a second); see
[lsl-coverage.md](lsl-coverage.md#added-in-batch-s1-1-link-sound-function-table-590-to-594).

### LSL gap check: 26 new functions, nothing to run

**Scripts can now call 26 Second Life functions Halcyon lacked** (function table entries 549 to 574; a script compiled before keeps working, and the table numbers of the old functions did not change):
`llOrd`, `llChar`, `llReplaceSubString`, `llHash`, `llXorBase64`, `llList2ListSlice`, `llListFindStrided`, `llListFindListNext`, `llListSortStrided`, `llComputeHash`, `llHMAC`, `llSHA256String`, `llsRGB2Linear`,
`llLinear2sRGB`, `llGetInventoryDesc`, `llGetObjectLinkKey`, `llName2Key`, `llGetDayLength`, `llGetDayOffset`, `llGetRegionDayLength`, `llGetRegionDayOffset`, `llGetRegionTimeOfDay`, `llGetSunRotation`,
`llGetRegionSunRotation`, `llGetMoonRotation` and `llGetRegionMoonRotation`. None has a delay and no new constant was needed. **No table, column, setting, stored format or message changes**: nothing to run, and the website
toolkit's canaries are untouched. The script editor's keyword file (`LSLSyntax`) lists them; viewers fetch it again because its id is the hash of the file.

Things a script author or an operator may notice: strings are UTF-16 here, so `llOrd` indexes code units; `llReplaceSubString` takes its pattern as plain text; `llGetObjectLinkKey` and `llName2Key` need no permission,
as on Second Life.

What a script can see of the functions' details: `llGetRegionTimeOfDay` is the **smaller** of the seconds into the region's day and the region's uptime (so a region started ten minutes ago answers at most about 600), and the
uptime itself when the region's sun is fixed (the estate's fixed-sun setting); `llListSortStrided` ascends for a flag of **exactly 1** and descends for any other, sorts in O(n log n) with no record limit of its own (the old
refusal above 10000 records is gone) and keeps records with equal keys in their order; `llName2Key` finds an account by a decomposed spelling of its composed name (an `E` and a
combining acute finds an `É`); `llXorBase64` reads each input up to its first character that is not base64, as Second Life does. `llHMAC` uses the raw text of `private_key` as the key, as the
check request asks. [lsl-coverage.md](lsl-coverage.md) is the list of every Second Life function still missing, with the reason, and what a pass of the check decided.

### Security: `serverside_object_permissions` now defaults to true (review of llSetEnvironment)

**A configuration that never set `[Startup] serverside_object_permissions` now enforces permissions.** Until this release the default was `false`, which makes the permissions module answer yes to every
check: with it, on a region whose configuration did not set the key, any resident's script could set the region's environment with `llSetEnvironment`, and every estate and parcel permission test passed for everyone. The
shipped `Halcyon.sample.toml` has always set it `true`, and the Compose test grid and the `halcyon-admin grid init` output use that file as the master configuration, so only a hand-written configuration without the key was exposed.

- **Nothing to do if your configuration sets the key** (either way: `true` is as before, `false` stays your explicit choice).
- **If it did not set the key**, the region now enforces permissions as the sample does. If you relied on the old default on purpose, set `serverside_object_permissions = false`; the region then logs one warning at
  start: `serverside_object_permissions is false: every server-side permission check is off, including who may change the region environment, estate settings, parcels and inventory`.
- The god functions (`[Phlox] AllowGodFunctions`) still refuse to start with the key `false`.

### llSetEnvironment: run region database upgrade 3 (handoff brief 16)

Scripts can now change the environment of a region or a parcel ([environment.md](environment.md#llsetenvironment); the owner's general approval of 2026-11-20 for Second Life's LSL functions that Halcyon can
cleanly support). **Run `hc-database --upgrade --type rdb` on every region database before starting a region of this release**: region upgrade 3 adds one nullable column, `script_overrides`, to
`region_environment` and to `parcel_environment` (no row is read, rewritten or removed; safe to run twice; a database made from the current dump has it already). A region started on a database that has not had it
logs the error that says to run the upgrade and answers the `ExtEnvironment` capability with an error, as for upgrade 2.

What an operator and a resident will notice:

- **A script changes an environment as its owner could from the viewer, no more**: the region's by an estate manager, the estate owner or a god; a parcel's by its owner, a member of the owning group with the
  land-environment power, an estate manager, or a god, and only a god while the estate's "Allow parcel environment" is off. A parcel must have an environment of its own (a viewer set one once) first.
- **A script's changes are a layer on the day cycle**, shown to every viewer through the usual `ExtEnvironment` read and read back by `llGetEnvironment`; they survive a region restart; **a change a person makes
  from the viewer to that region or parcel removes them**; they are not in a region archive. The empty list takes them off.
- **A looping script is held back**: ten calls at once and two a second for a script, **twenty and four a second for all the scripts of one owner**, forty and ten a second for the region (`ENV_THROTTLE`), and the agents are told once a second at most. These are Halcyon's own numbers.
  A script that was refused for permission is answered `ENV_NO_PERMISSIONS` again without being asked again for a second, and a group lookup for an owner with no agent in the region is remembered for 15 seconds, so a refused loop is not a stream of groups-service calls; **a permission granted or a membership gained is seen by a script within 15 seconds**.
- **A region archive load removes the region's script overrides** whatever the entry says (a region on the default day with only a script's layer on it included); parcels are not in an archive and keep theirs.
- **`llGetEnvironment`'s `SKY_DOME` reads back the offset and radius a script set** (the fixed 0.96 and 15000 only when the sky holds none).
- **A script deeded to the group that owns a parcel acts as the group**, with no check of the deeder's group power 46 ([environment.md](environment.md#llsetenvironment)); this is the permissions module's rule for parcel owners and is not changed here.
- **`llReplaceAgentEnvironment` is not available** (experiences). New constants: `SKY_CLOUD_TEXTURE`, `SKY_MOON_TEXTURE`, `SKY_SUN_TEXTURE`, `SKY_BLUE`, `SKY_HAZE`, `WATER_NORMAL_TEXTURE` and the `ENV_*` returns.
  A script compiled before keeps working (the function table only grew).
- **A rollback** to a release without it leaves the column, which the older release never reads; the overrides are then simply not applied.

### Security fix: a viewer's UDP link request made items of any type: nothing to run (handoff brief 17, review)

The region's UDP `LinkInventoryItem` handler used to take the message's asset type, inventory type and old item id as they came and make an item with full permissions, so a
modified viewer could make itself a full-permission item of **any type naming any asset id it knew** (a material, a settings asset, a notecard, a script, an object, a texture).
It now makes only links (asset types 24 and 25), as the inventory service's link request always did; a stock viewer sends nothing else, so no resident notices. **There is no
database upgrade and no setting. This flaw is in every earlier release** (it is in the code the project started from), so a running grid may want the fix before the rest of this
release; **items already forged are not removed** ([security.md](security.md#a-viewers-link-request-makes-links-and-nothing-else)). **Since then** the UDP `LinkInventoryItem` handler is retired altogether
(brief 19, "Legacy viewer paths retired" above): the message is dropped, so the link-only rule has no UDP path left to apply to and the inventory service's link request is the one writer.

### PBR materials, storage: nothing to run (handoff brief 17, stage a)

A face can now keep a PBR (glTF) material and an override of its values ([pbr-materials.md](pbr-materials.md#what-is-stored), [ADR 0042](adr/0042-pbr-materials.md)). **There is no database upgrade, no setting and
nothing to run**: the material is an extra parameter inside the blob that was already stored, the override rides in the render materials record that was already stored, and an object with no PBR is stored byte for
byte as before. **A rollback loses PBR**: a region of an earlier release reads a PBR object without harm but drops the materials and overrides when it saves the object. Nothing in this stage shows to a resident;
the capabilities and messages that use the storage come in the stages that follow.

### PBR materials, documents: nothing to run (handoff brief 17, stage b)

A material asset (asset type 57) is now checked before it is stored, on every path ([pbr-materials.md](pbr-materials.md#the-material-document)): a document that holds an image which is not a texture id, scene data
or a number that is not a finite single, or that is over 8 KiB of JSON, is refused; asset types 58 and 59 are never stored; and `NewFileAgentInventory` refuses the types `material`, `gltf` and `glbin`. **There is no
database upgrade and no setting.** What an operator may notice: the blank material, `968cbad0-4dad-d64e-71b5-72bf13ad051a`, is stored as a new default asset set (`MaterialsAssetSet`) at the next start, as every
new set is; a region archive now carries the materials of the faces it saves with the textures they name, and a load skips a material asset that fails the check with one warning by id; a UDP "New Material" is refused
until stage 17c. **Material assets already in the asset server are not rewritten or removed.** Nothing shows to a resident yet: the capabilities that make and apply materials come in the stages that follow.

### PBR materials, material items: nothing to run (handoff brief 17, stage c)

A region now offers `UpdateMaterialAgentInventory` and `UpdateMaterialTaskInventory`, so Firestorm's material editor and the PBR tab of its build tool appear, and a material can be made, saved and kept in
inventory or in an object ([pbr-materials.md](pbr-materials.md#material-items-and-saving)). **There is no database upgrade and no setting.** What an operator may notice: a saved material is stored as **Halcyon's own
rewrite of the document** under a new asset id (never the bytes the viewer sent), and a "New Material" in the inventory (a UDP `CreateInventoryItem` of asset type 57 and inventory type 26) now makes an item that names the blank
material, as a new settings item names its default (it was refused by stage b). Applying a material to a face is stage d, below: **take stages c and d together**, because a
region with c and not d offers an editor that saves and a build tool that cannot apply. Nothing in any grid service changes.

### PBR materials, overrides to the other viewers: nothing to run (handoff brief 17, stage e)

A region now sends each prim's PBR **override** to the viewers that have the prim, as a `GenericStreamingMessage` ([pbr-materials.md](pbr-materials.md#telling-the-viewers)): after a change (at most one message for a prim in
`[PbrMaterials] UpdateIntervalMs`, and at most `MaxMessagesPerViewerPerInterval` messages a viewer in that interval, the rest waiting their turn), and to a viewer that is sent the prim for the first time. **There is no
database upgrade, no new setting (the two keys above were already defined), no new process and nothing in any grid service**, and no stored byte changes. A base colour or roughness set on a face in the PBR tab now shows to the
other viewers, and after a relog or for a viewer that arrives later, as the owner saw it. A viewer that does not draw PBR sends and receives nothing different.

### PBR materials, LSL: nothing to run (handoff brief 17, stage f)

Scripts can now set and read a face's PBR material and override ([pbr-materials.md](pbr-materials.md#what-a-script-sees)): five new functions (`llSetRenderMaterial`, `llSetLinkRenderMaterial`, `llGetRenderMaterial`, `llSetLinkGLTFOverrides`,
`llIsLinkGLTFMaterial`, table numbers 543 to 547), the rules `PRIM_RENDER_MATERIAL` and `PRIM_GLTF_NORMAL`, `_EMISSIVE`, `_METALLIC_ROUGHNESS` and `_BASE_COLOR` in the prim-parameter functions, and their constants. **There is no database upgrade, no setting, no new
process and nothing in any grid service**, and no existing function or number changes: a script compiled before this release runs as it did. A script names a material by the **name of a material item in its own prim** (or by a key the object already holds, or the blank
material); a key it has no right to is a debug-channel error and changes nothing. A rollback to an earlier release leaves a script that uses them failing to compile (the functions are unknown there).

### PBR materials, applying a material: one optional section, nothing else to run (handoff brief 17, stage d)

A region now offers **`ModifyMaterialParams`**, so a material can be applied to a face, removed, and given an override from Firestorm's PBR tab ([pbr-materials.md](pbr-materials.md#applying-a-material-who-may-and-which-assets)), and the
material editor and the PBR tab work end to end. **There is no database upgrade, no new process and nothing in any grid service**: a face's material and override are stored as stage a describes. Three things to know:

- **The simulator announces `PBRMaterialSwatchEnabled`** in `SimulatorFeatures` (the viewer's own preview of a material). Nothing else about the announcement changes: `GLTFEnabled` (the glTF scene switch) and the terrain
  PBR keys stay unannounced.
- **A new optional section, `[PbrMaterials]`** in `Halcyon.toml`, bounds the requests: `MaxUpdatesPerRequest` 255, `UpdatesPerAgentPerMinute` 2000, `UpdateIntervalMs` 250 and `MaxMessagesPerViewerPerInterval` 32
  ([configuration.md](configuration.md#pbrmaterials), the last two are read by the override messages of stage e). The defaults need no edit, and there is no `Enabled` switch: a grid that does not want PBR has no editor to turn off, and an
  object that carries a material still sends it. The section is new, so there is no old name and no alias.
- **A request that is refused is not an error in the log**: a viewer that asks to apply a material it has no right to (an asset id that is in none of the object, the object's contents, the agent's inventory or the library)
  is answered `{ success: false }` and the prim is sent back to that viewer alone; the region logs ids at Debug and never a document. A request that waits for an item that is still arriving in the object holds its HTTP
  thread for at most two seconds.

**A region of stage d alone showed an override only to the viewer that set it**; stage e sends it to the others (above). A viewer that does not draw PBR sees each face's legacy texture and colour as before. A rollback to an earlier release drops materials and overrides when an object is next saved, as stage a says.

### Bakes on Mesh: nothing to run, every viewer bakes once (handoff brief 15)

A region now announces `BakesOnMeshEnabled`, so Firestorm's OpenSim build and Cool VL Viewer bake eleven textures instead of six and let residents wear a Universal wearable and a mesh body made for Bakes on Mesh
([bakes-on-mesh.md](bakes-on-mesh.md)). **There is no database upgrade and no setting**: the stored appearance already held every slot, and a row from before reads as it did. What an operator will notice: each resident's
viewer **rebakes once** at its next login (it remembers whether the last region had Bakes on Mesh, and bakes again when that changes), so the grid's baked-texture uploads rise for a day; a viewer that is still baking
no longer shows its resident as unbaked to everyone else; the Universal wearable is not kept in the region's copy of the appearance (the viewer's Current Outfit folder holds it). A simulator of an older release in the same
grid ignores the five new slots.

### Animated mesh: nothing to run, one new settings section (handoff brief 15)

A region now offers animated mesh ([animated-mesh.md](animated-mesh.md)): residents can tick Edit > Features > Animated Mesh on a rigged mesh object they may edit, scripts can run animations on it with
`llStartObjectAnimation`, and every viewer that sees it draws it moving. **There is no database upgrade**: the mark is stored in the extra parameters data an object already has (and as an optional element in object
XML), and only for an object that is animated; every object that is not is stored as before. What an operator will notice: `SimulatorFeatures` announces `AnimatedObjects` with the limits of the new `[AnimatedObjects]`
section (`MaxTriangles`, `MaxAgentAttachments`, `MaxRunningObjects`, `MaxAnimationsPerPrim`, `UpdateIntervalMs`, `MaxMessagesPerViewerPerInterval`; `Enabled = false` switches it all off: [configuration.md](configuration.md)); the animations an
object runs are **not stored**, so a script has to start them again after a region restart; a region of an earlier version in the same grid reads an animated object without harm and saves it without the mark.

Two rules an operator may be asked about. **Only a mesh can be marked animated**: a resident who ticks the box on a plain prim finds it unticked again (the viewer offers the box for one; the region refuses), and so for a
mesh whose vertex count the region does not know yet (an old stored object; it is read when the mesh is next rezzed). And **a viewer is sent at most `MaxMessagesPerViewerPerInterval` (32) animation messages an interval**: a
large linkset with a script in every prim, all animating at once, is shown over a few intervals (255 prims take two seconds), not all at once; raise the setting to shorten that, lower it to spend less. A refused mark is logged at
Debug, not Info.

### Display names: run core upgrade 16, one new settings section (handoff brief 20)

Residents can now set a display name ([display-names.md](display-names.md)): a region offers `GetDisplayNames` and `SetDisplayName`, and viewers draw the display name beside the account's name.
**What you must do: run `hc-database --upgrade --type core` first.** The upgrade adds one table, `display_names`, to the core database; it changes no existing table, column or row, the website toolkit does not
know the table, and it is safe to run twice. **A region whose database lacks core upgrade 16 logs one warning when it loads and does not offer the two capabilities** (viewers show legacy names); nothing else about the region changes. The table is looked for when the region loads, so run the upgrade before the regions start, or restart a region after it. The legacy first and last
name remain what chat, instant messages, notices and logs carry (the four name functions of scripts answer differently: see [LSL names](#lsl-names-llgetdisplayname-and-llgetusername-answer-what-second-life-answers-script-visible-nothing-to-run)).

What an operator will notice: the new `[DisplayNames]` section (`Enabled`, `ChangeIntervalDays` (7), `MaxLength` (31), `CacheSeconds` (600), `MaxIdsPerLookup` (100), `LookupsPerMinute` (120),
`ChangeRequestsPerMinute` (6): [configuration.md](configuration.md#displaynames)); `Enabled = false` offers neither capability, and viewers show legacy names only. A name change is told to the viewers in the region at once and
to the rest when the name they hold expires (at most `CacheSeconds`). **There is no web page, console command or admin route to moderate a name yet**: reset or block with SQL on `display_names` (the two statements
are in [display-names.md](display-names.md#moderation)).

### LSL names: `llGetDisplayName` and `llGetUsername` answer what Second Life answers (script-visible; nothing to run)

Owner decision, 2026-11-20 ([display-names.md](display-names.md#what-a-script-sees)). Four functions answered the legacy name "First Last"; now:

- `llGetDisplayName(key)` answers the **display name** of an avatar in the region (the legacy name, without "Resident", for an account that has none; an empty string for a key that is not an avatar in the region).
- `llRequestDisplayName(key)` answers it by `dataserver` for **any avatar on the grid** (it used to be the legacy name, from the user service). An id that is not an account, or not a key, now answers an empty string; a bad key used to throw an error into the script engine.
- `llGetUsername(key)` and `llRequestUsername(key)` answer the **user name**: lower case, `first.last`, and the first name alone for the last name "Resident" (`ada.lovelace`, `joe`), no longer "Ada Lovelace".
- The forced delay of the two requests is 0 (the wiki's), not 0.1 s.

**What to change:** a script that compared the result of `llGetDisplayName` or `llGetUsername` with a stored legacy name ("First Last") will no longer match. For an avatar in the region `llKey2Name(key)` still gives
"First Last". There is no function for the legacy name of an avatar who is not in the region. A display name is not unique and the resident chooses it: **never use it to identify anyone** (use the key); the user name is the
stable text. A region with `[DisplayNames] Enabled = false` (or without the table) answers the legacy name from `llGetDisplayName`, as the viewers show. A change of display name through this region is seen by its scripts at once, one made in
another region within 30 seconds.

### Profiles by capability: nothing to run, one new settings section (handoff brief 20)

A region now offers the `AgentProfile` and `UploadAgentProfileImage` capabilities ([profiles.md](profiles.md)), which the current viewers use to read and save a profile and to set its picture. **There is no database upgrade
and the stored data is the profile's own**: the texts and pictures the UDP messages already wrote, the notes and the picks. The UDP messages are kept and agree with them. What an operator will notice: the new
`[AgentProfile]` section (`Enabled`, `MaxImageBytes`, `MaxImageDimension`, `ReadsPerMinute`, `WritesPerMinute`, `ImageUploadsPerHour`: [configuration.md](configuration.md#agentprofile)); a profile text is now cleaned of
control and bidirectional override characters and refused over 65000 bytes (notes 65530), on both paths; every profile picture a resident uploads is a **new** texture asset kept for ever (so the asset store grows by one for
each upload, at most `ImageUploadsPerHour` an agent), described as uploaded by that agent. A profile is not hideable from search: the viewer's "Show in search" and "Hide age" settings are accepted and not stored.

**Changed after review (the same release): `[AgentProfile] MaxImageDimension` now defaults to 512, not 1024.** The viewer sends a picture of at most 256 by 256 pixels, so nothing a current viewer sends is
affected; a grid that wants larger pictures sets the key (up to 2048). A picture must also have tiles of at least 64 pixels (unless the picture is smaller) and at most 256 of them, a body that reaches its end, and a free
decode slot (new `MaxConcurrentImageDecodes`, 2; **`503`** when none frees within a second: the viewer asks for a new ticket). **What is stored is the bare JPEG 2000 codestream**, cut at its end marker; a JP2 wrapper or
trailing bytes the sender added are dropped. Private notes are bounded by the new `NotesMaxBytes` (**4096**, not 65530; the viewer's own field takes 65530, so a longer note is refused with `400`) and `MaxNotesPerAgent`
(1000 notes an agent; a new note past it is `409`), and a note about an id that is no account is `404`. Display names are stored in NFC and refuse the blank-looking fillers (U+3164 and its kin) and stacks of more than
three combining marks.

### Invitations, offline messages and group bans: run core upgrades 17 and 18 (handoff brief 20 session B)

A region now offers `AcceptFriendship`, `DeclineFriendship`, `AcceptGroupInvite`, `DeclineGroupInvite`, `ReadOfflineMsgs` (with the built-in offline message service only) and `GroupAPIv1`
([invitations.md](invitations.md), [offline-messages/viewer-capability.md](offline-messages/viewer-capability.md), [groups.md](groups.md#the-ban-list)). **What you must do: run `hc-database --upgrade --type core` first.** It adds two
tables to the core database, `friend_offers` (upgrade 17) and `group_bans` (upgrade 18); it changes no existing table, column or row, the website toolkit does not know them, and it is safe to run twice.

**A region whose database lacks upgrade 17 logs one error when it loads and refuses friendship offers and their answers** (a friendship is now made only by answering an offer on record, so nothing can be checked without
the table), and a resident is told offers are temporarily unavailable; **a region without upgrade 18 does not offer `GroupAPIv1`** and bans nobody. Nothing else about the region changes.

**A behaviour change you may be asked about.** Until now the UDP `AcceptFriendship` made two accounts friends for whatever account it named, whether or not an offer had been made, so any logged-in resident could befriend any
account. It now needs an offer made to the accepting account, answered once, within `[Friends] OfferTtlDays` (30), and a decline of an offer that was never made tells nobody. **Offers made before the upgrade have no record and
cannot be accepted**: the offering account offers again. New settings: `[Friends]` (`OfferTtlDays` 30, `MaxOffersPerAgent` 200, `RequestsPerMinute` 60: [configuration.md](configuration.md#friends)).

Two limits changed for a large group: **`GroupMemberData` answers a page of at most 1000, and with no page size a group of more than 5000 members is cut at 5000** (the viewer's default is no page size; groups that large
needed one answer with a user-service call for every online member before). A ban stops an account joining a group (it does not remove a member); `GroupAPIv1` is the capability behind the viewer's Banned Residents tab.

**Review fixes to the same change (handoff brief 20 session B review), what an operator sees.** No new table and no new upgrade.

- **Offline message text loses more characters.** U+FFFE, U+FFFF and the Unicode non-characters U+FDD0 to U+FDEF are removed from a message's text and a sender's name, as the control characters already were, when the service
  stores a message **and when it hands one out** (so a row stored before this is cleaned at the claim: nothing in the table is rewritten), and the region removes them again when it builds the `ReadOfflineMsgs` answer and in the text it
  posts to the website toolkit's page. One such message used to make a whole `ReadOfflineMsgs` answer invalid XML and the batch was acknowledged and deleted with it ([offline-messages/viewer-capability.md](offline-messages/viewer-capability.md)).
- **One new setting**, `[Messaging] OfflineMessageReadBudgetSeconds` (8, 2 to 30): the claims of one `ReadOfflineMsgs` share it, so the answer reaches a viewer that gives up after 30 seconds ([configuration.md](configuration.md#messaging)).
  A read that fails to write its answer now frees its guard (before, it could block the agent's offline messages until the region restarted).
- **`[Friends] OffersPerMinute`** (10, 1 to 600): an agent that makes more friendship offers in a minute has the rest dropped (it is told); an offer to an id that is no account is no longer recorded
  ([configuration.md](configuration.md#friends)). A friendship that fails to be made after its offer was accepted puts the offer back.
- **`GroupMemberData` order and paging.** The list is now ordered **owners first, then the members who hold a power beyond the Everyone role's, then the rest**, so a group larger than 5000 asked for with no page size keeps
  its owners and officers inside the cut; and **a repeat of the same paging request within 60 seconds is answered with the next page**, so a viewer with Firestorm's `UseGroupMemberPagination` on reads a large group to the end
  instead of page one for ever ([groups.md](groups.md#the-ban-list)). The page size you ask for is still the page you get; the repeat is what changed.
- **Group bans.** A ban of an id that is no account is `404` for the whole request; a database failure reading the list or lifting a ban is `500` (it was an empty list, and "not there"); an invitation to a banned
  account is refused with the neutral text "That resident cannot be invited to the group." (it used to say the resident is banned).

### Estate and region capabilities: nothing to run (handoff brief 20 session C)

A region now offers `EstateAccess`, `EstateChangeInfo`, `DispatchRegionInfo`, `AttachmentResources` and `LandResources` ([estate-capabilities.md](estate-capabilities.md)). **Nothing to run, nothing to set, no schema change.**
What an operator sees: the viewer's estate tools now send an estate change and a region-tab change through the capabilities instead of the old `EstateOwnerMessage` methods (the methods stay and do the same); the
region-tab's "Block parcel search" is now stored (the old message could not carry it); the land's "Scripts..." button and the "My Scripts" panel now work and **list objects and attachments with no memory or URL number**
(Halcyon has none to give: a size of 0 KB beside an entry means "not known", and the totals are blank). **One changed bound on the old path as well:** a region-tab agent limit outside 0 to 255 is brought inside it (300 used to
become 44), and an object bonus that is not a number from 0 to 100 is ignored.

### The avatar picker finds display names: nothing to run (handoff brief 20 session C)

With display names on ([display-names.md](display-names.md)) a region also offers `AvatarPickerSearch`: the viewer's avatar picker (the dialog behind "Add friend", "Invite to group", "Pay" and so on) finds residents by display name as
well as by name, 20 searches a minute at most. Nothing to run, nothing to set, no schema change; with `[DisplayNames] Enabled = false` the viewer uses the message and finds legacy names only, as before.

### Review fixes to the estate capabilities and the avatar picker: nothing to run (handoff brief 20 session C review)

**Nothing to run, nothing to set, no schema change.** What an operator sees:

- **"Block Land Show in Search" now does something.** The region tab's switch (`block_parcel_search`) was stored and announced and never enforced. **A region that has it set no longer appears in the Search floater's
  Places and Land tabs**, whatever its parcels' own "Show in search" boxes say (a grid that had the box ticked will see those regions' parcels disappear from search); unsetting it lists them again at once. Events,
  Classifieds and People are not affected ([estate-capabilities.md](estate-capabilities.md#block-land-show-in-search-block_parcel_search)).
- **A search by name with nothing to search for finds nothing, on the UDP message too.** The user data layer turned a text with no ASCII letter or digit in it ("!!", "%%", "__", an accented name alone, an empty text) into the pattern
  `LIKE '%'` and listed the first 100 accounts; it now finds nothing, and an empty word is dropped ("!! smith" is searched as "smith", and a text with a leading space as the word after it). This changes the
  `AvatarPickerRequest` message and the people search as well as the capability. The capability also refuses a text with fewer than 2 such characters after cleaning. A display name that begins with a letter outside ASCII is searched
  by the text after it ([display-names.md](display-names.md#searching-by-name-avatarpickersearch)). **If the user server is down the capability gives display-name matches only (and the region logs a warning), not an error.**
- **The avatar picker's display-name scan is limited**: it is made only when the legacy half did not fill the page, and at most four at once in a region process (a fifth search is told `429` and retries). The scan reads
  `display_names` (no index on the name: roughly 10 to 30 ms for 100,000 rows, estimated); an index is the next step for a grid with a very large number of names.
- **`LandResources` answers `404` for a parcel the agent may not list** (it was `403`), the same as for a parcel that is not there; a parcel id naming a point outside the region is `404` (it was `500` and a warning in the log).
- **`EstateAccess` is cut at 20000 entries a list and 1 MiB in all** (it was 5000), with one Info line of counts in the region log when it is; null and zero-id bans are skipped, as the message skips them.
- **`sun_hour` is 0 or 6 to 30** (the viewer's encoding); a number between 0 and 6 is refused with `400`. The `estatechangeinfo` message ignores a sun parameter it cannot have been sent (neither 0 nor 0x1800 to 0x7800),
  where it used to set a sun position of millions of hours.
- **"Allow parcel environment" that cannot be changed** (no environment state, or the store refused): the `EstateChangeInfo` capability answers `500` and applies nothing, where it answered success; the message applies its
  other flags and both write one Warn line.
- **`RemoteParcelRequest`** (About Landmark, place information) accepts a location of integers as well as reals and answers a zero parcel id, not an exception, for a request it cannot read.

### The script editor knows Halcyon's functions: nothing to run (handoff brief 20 session C)

A region now announces `LSLSyntaxId` in its simulator features and offers `LSLSyntax` and `ScriptDefinitions` ([script-editor-syntax.md](script-editor-syntax.md)). **Nothing to run, nothing to set.** The viewers' script
editor then colours, completes and describes what Halcyon compiles (the Halcyon-only `iw*`, `bot*` and `hal*` functions and constants are known, and a Second Life function Halcyon lacks is not) instead of using Second Life's
list; a function shows its signature and no description. The file is generated from the compiler's tables, so it follows Halcyon's releases by itself: a viewer fetches it once for each new version.

### Look-alike names: run core upgrade 20 (handoff brief 62, part B)

Account names are Unicode, and a name can now be refused for looking like another ([unicode.md](unicode.md#look-alike-names) is the design). What an operator does and notices:

1. **Run core upgrades 20 and 21** (`hc-database --upgrade --type core`; 20 adds two tables and seeds nine reserved patterns, 21 seeds seven more, `admin.*` and its kind, so that a first name that is a staff word is reserved whatever the last name; neither changes an existing table and both run in a moment). **Run it before you start the new software:** with the policy on (the default) a database without the tables cannot create an account or a group (the log says so), until you run it or set `[NamePolicy] Confusables = "off"` ([configuration.md](configuration.md#namepolicy)). The website toolkit does not know the tables and `users` gets no column.
2. **A new account's first and last name** are NFC, 1 to 32 characters, letters, marks and digits of any script (the UTS 39 identifier profile, Unicode 18.0.0, widened on 2026-11-22 by every Han ideograph and the small and historic kana: see [Account names may hold every Han ideograph...](#account-names-may-hold-every-han-ideograph-and-the-small-and-historic-kana-handoff-brief-65-r5)), with no whitespace and no colon in either and no dot in the first name. The old rule (2 to 32 ASCII letters or digits) is gone; **today's viewers still only type ASCII at the login field**, so a resident whose name is not ASCII needs a client that does not filter it ([unicode.md](unicode.md#account-names)). Existing accounts are never re-checked.
3. **Names are unique by skeleton**, each set on its own: accounts (the user name: `first.last`, or `first` for a single-name account), groups, regions and estates. "B0b" beside "Bob", "Mary‐Jane" (U+2010) beside "Mary-Jane" and a Cyrillic "а" for a Latin "a" are refused: `409 name_unavailable` ("That name cannot be used.") from the admin API, "That group name cannot be used." to a viewer. An exact duplicate keeps `409 name_taken`. **Only the choosing of a new name is checked: a name that exists is never affected** (two accounts or regions whose names already look alike stay as they are, log in and update as before; a region update that sends its own name back, or the same name differing only by case, is not checked). **`[NamePolicy] Confusables = "warn"`** allows the name and logs it, `"off"` checks nothing.
4. **Reserved name patterns** (`*halcyon*`, `*linden*`, `admin`, `administrator`, `staff`, `operator`, `moderator`, `system`, `support`, and your grid's `[GridInfo] gridname`) stop whole families of names. Read and edit the list with `halcyon-admin names reserved-list`, `reserved-add` and `reserved-remove`; every process sees an edit within five seconds. To make the grid's real staff accounts, create them with `--allow-reserved-name` (the scope `names:override`; **re-apply the `administrator` role to the accounts that should use the new routes**: `names:read`, `names:write`, `names:override`).
5. **Existing names are not changed.** The user server records the skeleton keys of the accounts and the groups that hold none, in the background, **at every start** (paged, with a pause between pages; it logs "N of M account names have no key" when it begins and when it ends), so a run that stopped halfway, an account made before it ran and a grid that ran in `warn` and moved to `refuse` are completed by a restart. `halcyon-admin names status` counts, over the whole sets, the names that hold no key of their own and the keys whose owner is gone (`halcyon-admin names orphans` lists those and `names release SET KEY` frees one). Run `halcyon-admin names conflicts --set accounts` (and `groups`, `regions`, `estates`) to see any that look alike or match a pattern; accounts the website toolkit makes later bypass the check, and `halcyon-admin names backfill --set accounts` records them. An existing conflict is reported and left as it is.
6. **The people search's legacy half** keeps letters, marks and digits of any script (and the apostrophe and hyphen-minus), so an account in another script is found by it.
7. **Regions** are composed to NFC when the admin API creates or renames one, and a name that looks like another region's is refused. A region definition read at start-up, a region registering with the grid server and an estate named after its region only log a warning (a region is never refused its name at start-up).
8. **Review fixes (core upgrade 21 and behaviour you can see).** (a) **Two names look alike exactly when the sets of their two keys intersect**: regions, estates, the display-name search and the Resident check were as strict as accounts and groups only for most pairs; now they are for every pair ("Il" and "iI" were allowed beside each other as regions and refused as accounts). A region or an estate that was allowed before may now be a look-alike of another; existing names are not re-checked. (b) **A first or last name needs a letter or a decimal digit**: a name that is only punctuation (`-`, `'`, `_`, `.`, the middle dot) is refused, and **the Arabic-Indic digit zero (U+0660, U+06F0) is refused in an account name** (its skeleton is the full stop: "Joe" + that + "Smith" would pass for `Joe.Smith`). Existing accounts are never re-checked. (c) **A first name that is `admin`, `administrator`, `staff`, `operator`, `moderator`, `system` or `support`** ("Admin Smith") is reserved like the single name; use `--allow-reserved-name` for your real staff accounts. (d) **`*linden*` refuses the real surname Linden and Lindenberg, and a short `[GridInfo] gridname` refuses every name that contains it** (a grid called "Ark" refuses Clark and Parker): the user server, the simulator and the grid server log one Warn line at start-up when the grid name is under 5 characters; remove `*linden*` with `halcyon-admin names reserved-remove` if you do not want it. (e) **`halcyon-admin names status`, `names orphans` and `names release`** are new; `names conflicts` ends its first page with `unrecordedTotal`.

### Unicode everywhere: run core upgrade 19 (handoff brief 62, part A)

Halcyon takes, stores, shows and returns any Unicode text wherever a person communicates, [unicode.md](unicode.md) is the audit. What an operator does and notices:

1. **Run core upgrade 19** (`hc-database --upgrade --type core`, with the grid stopped and a backup taken: MySQL copies `users` and `regions`, reads continue and writes wait). It moves `users.username`, `users.lastname`, `regions.regionName` and the `simname` of `classifieds`,
   `events` and `userpicks` from `utf8mb3_general_ci` to `utf8mb4_unicode_520_ci` ([database.md](database.md)). No value changes. **Convert first, then start the new software, and run no older region afterwards** (the rule of core upgrade 5: an old process
   against a converted name column reads an emoji as `?`). Two accounts that differ only in what the new collation ignores (and have the same last name) would collide: the ALTER stops with `Duplicate entry` and leaves `users` as it was; make the names differ and run it again.
2. **The collation of an account name is the rest of resident text's.** Case, trailing spaces and accents are still ignored (`Jose` and `Jos` with an accent are one name, as before); canonically equal spellings are now one too (a decomposed login finds the account stored composed), and some more characters
   are equal (the sharp s and `ss`, kana of either type, full-width forms: [database.md](database.md#character-sets)).
3. **The rules for a new account name do not change in this release (part A; part B changes them, [below](#look-alike-names-run-core-upgrade-20-handoff-brief-62-part-b)):** 2 to 32 ASCII letters or digits. The columns can hold more; which characters an account name may use, and the check that keeps one from posing as another (look-alike letters from other scripts), is the next part of the brief and is not built.
4. **Single-name accounts.** `POST /v1/users`, `halcyon-admin user create` and the console's `create user` take a first name alone: the account is stored with the last name `Resident`, which viewers, display names and the LSL name functions show as the first name alone. A last name that is `Resident` in other letters (`resident`, `RESIDENT`) is refused.
5. **Region archives (OAR) written before this release** have `?` where an object's name had a non-ASCII character (the tar writer wrote ASCII): that text was lost when the archive was written and cannot be recovered; archives written now keep it, and an archive is read as UTF-8 as it always was.
6. **Scripts.** `llSubStringIndex`, `iwSubStringIndex` and `iwMatchString` (include, head and tail) search by code unit (a zero-width character in the text or the pattern is no longer skipped, and a composed letter is no longer its decomposed spelling); `iwParseString2List` splits at a delimiter by code unit (a delimiter that matched only by the culture's rules, a zero-width character or a decomposed spelling, split the string wrongly and could throw) and its `capitalize` option and option names do not depend on the culture, `llJsonGetValue` and its relatives strip a leading "ÿþ" or "þÿ" as two characters (under ICU they stripped four), and `llToUpper` and `llToLower` give the same answer in every culture (an `I` is an `i` under a Turkish locale
   now as everywhere); a name, a description or a chat line cut at its limit is cut between characters. What Second Life does with a non-ASCII character in these functions is not claimed here: [unicode.md](unicode.md#lsl) says what is Documented, what is Recalled and what the check request asks.
7. **Viewers.** The object, inventory item and folder names a viewer sends over UDP are read as text when they are UTF-8 (a prim renamed with an accent or an emoji in Firestorm used to be named by a hex dump of the field). The avatar picker finds a display name that begins with a non-ASCII letter by that letter.
8. **Terminals and logs.** The console and the tools read and write UTF-8 whatever the locale says; the log files are written as UTF-8 with no byte order mark (what a log4net file appender does on .NET when it has no `<encoding>` element; **do not add `<encoding value="utf-8" />` to a log4net configuration you wrote yourself, it makes log4net write a byte order mark at the start of every new and rolled file**, which breaks `grep '^20'` and fail2ban-style filters on the first line).
9. **`halcyon-admin` prints a zero-width joiner and non-joiner and the two direction marks** as they are (an emoji family and an Arabic or Hebrew line with a number in it used to print `?` in their place). Every other format character is still replaced by `?`: the bidirectional overrides, embeddings and isolates, the zero-width space, the word joiner, the invisible operators, the soft hyphen, the byte order mark and the tag characters. A script that matched `?` for a joiner in the tool's output will see the character.
10. **A region archive's entry names are at most 4096 bytes in UTF-8.** The reader has always refused a longer one; the writer now refuses it too, with an error that names the length, instead of writing an archive that cannot be read. An object's own name limit leaves an entry name far under it.
11. **`hc-database --upgrade` and a duplicate name.** When core upgrade 19 stops with `Duplicate entry` for `users.usernames` (two accounts the new collation counts as one) or for a unique key over `regions.regionName` that an operator added, the tool prints the query that finds the rows and what to do (rename one, then run it again: the second run finishes the tables that remain); it did before for outfits and groups only.

### Upload URLs are unguessable, used once and expire

The URL a viewer is given to send an upload to (a notecard or script save, a settings save, a new file, a baked texture) used to be the agent's capability path followed by a four-digit
number, or by a GUID, and stayed registered until it was used. It is now `/CAPS/UL/` followed by 128 random bits that have nothing of the agent's capability path in them, it takes one
post, it is removed after ten minutes if nothing was posted, a viewer holds at most 32 at once (the oldest goes), and all of an agent's go with its capabilities. A viewer only ever posts to the URL it was given, so
**there is nothing to do**; a reverse proxy that forwards `/CAPS/` keeps working. The same release draws circuit codes from the operating system's generator and no longer writes a `/CAPS/` path, a seed
capability or an uploader URL to the log ([security.md](security.md#bearer-urls-and-where-their-randomness-comes-from)).

### Extended environments (EEP): region upgrade 2 (handoff brief 16)

A region now offers the `ExtEnvironment`, `UpdateSettingsAgentInventory` and `UpdateSettingsTaskInventory` capabilities, so the current viewers' sky, water and day-cycle editors work ([environment.md](environment.md)).
**Run `hc-database --upgrade --type rdb --schema NAME` on every region database** (region upgrade 2 adds the tables `region_environment` and `parcel_environment`; nothing existing is changed): a region whose
database has not had it still starts and serves everything else, logs an error that says so, and answers `ExtEnvironment` with an error. A region that had Windlight settings saved through the legacy
`EnvironmentSettings` capability has them converted to an extended environment **once**, at its first start after the upgrade (the old `regionenvironment` row is left as it was); a Windlight viewer that saves
afterwards has its save converted too. The legacy capability `EnvironmentSettings` has since been retired (brief 19, "Legacy viewer paths retired" above). The default sky, water and day cycle ship as assets in
`bin/assets/EnvironmentAssetSet` (listed in `AssetSets.xml`: a grid that overrides `AssetSets.xml` adds the set to its own); a region without them still answers every viewer, from the defaults it carries.
A new settings item a viewer makes before the set is loaded names an asset that is not in the store until the set is loaded at the next start.

**Session 2 (the same upgrade; nothing more to run).**

- **The estate's "Allow parcel environment" checkbox works** and a region announces region flag bit 9 while it is on (it is on until an estate manager clears it; stored per region in the region's `region_environment` row, no schema change).
  **While it is off, parcel environments are refused for everyone but a god and hidden from every viewer** (an estate manager can no longer change a parcel's environment then, as the viewers have it); switching it
  back on shows them again.
- **The legacy `EnvironmentSettings` capability answers from the region's extended day**, not from the old Windlight row, once the region has one: a lossy reverse (the ground-level sky track and the first water keyframe only; see [environment.md](environment.md)).
  A Windlight viewer that saves and reads back sees its day as converted, which is not always byte for byte what it sent.
- **The size limit of a settings document is 512 KiB** (it was 256 KiB in session 1); a request body over 1 MiB and an upload over 512 KiB are refused with `413`; a day cycle must have keys on its water track and its ground-level
  sky track.
- **The library has a new Settings folder** (the three defaults): every viewer fetches the library once more after the upgrade (the root's version changed). A grid that overrides `Libraries.xml` adds the `Settings Library`
  section to its own. A settings item can also be created through AISv3.
- **Region archives written by this release carry the region's environment** (`environment/<region>.xml`); an older simulator ignores the entry, and an older archive loads here without one.
- **`llGetEnvironment`** is available to scripts (function table entry 539; a script compiled before keeps working). `llSetEnvironment` is available too (function table entry 548; see the section on it at the top of this page); `llReplaceAgentEnvironment` is not (it is for experiences).
- A parcel's environment goes with the parcel when the region's land is reset; a subdivided parcel starts with none.
- **Setting an environment from a settings asset needs an item of your own that names it** (or a shipped default, or the asset the region already holds); a settings day cycle whose keyframe has only a `key_id`
  and no `key_name` is refused, as the viewers never play one; names lose the direction marks and zero-width characters; a document is held to 152000 values ([environment.md](environment.md)).

### `llScriptProfiler` starts profiling only for exactly `PROFILE_SCRIPT_MEMORY`

`llScriptProfiler(flags)` used to start memory profiling for any odd value (it tested the memory bit), so `llScriptProfiler(3)` or `llScriptProfiler(-1)` profiled. In Second Life only
`PROFILE_SCRIPT_MEMORY` (1) itself profiles and every other value stops profiling (measured 2026-11-19), and Halcyon now does the same. A script that passes anything other than `PROFILE_NONE` (0)
or `PROFILE_SCRIPT_MEMORY` (1) and relied on it profiling must pass 1. Nothing to do for a script that uses the two constants.

### The library's owner is Second Life's (handoff brief 59 follow-up, ADR inventory/0005)

[inventory/api.md](inventory/api.md), [ADR inventory/0005](inventory/adr/0005-library-owner-is-second-lifes.md). No database upgrade, no setting, no schema change.

**What you will notice**

- **The library's owner id is `ba2a564a-f0f1-4b82-9c61-b7520bfcd09f`**, Second Life's library owner (it was `11111111-1111-0000-0000-000100bba000`). It is in the login response's `inventory-lib-owner`, on every library folder and item
  every service returns, and as the creator of every library item. Firestorm therefore asks `LibraryAPIv3` for the library (the agent's capability still answers it, as a fallback), and the viewers' library-specific
  behaviour applies to Halcyon's library as it does to Second Life's (a library PBR material can be applied to a face without full rights, a library item is dragged as a library item).
- **A viewer that has logged in before fetches the library once more.** A viewer's library cache file is named by the owner id, so the first login after the upgrade finds none and fetches every library folder, as the version change of
  the release before did. Nothing to do; the old cache file stays unused on the viewer's disk until it is cleared.
- **Items an account already copied from the library are not changed.** An item copied before (the default outfit included) keeps the old id as its creator. The name service answers both ids with the library's name ("Mr Halcyon"), so
  no creator shows blank; a library notecard copied before still opens its embedded items; an OAR that names either id as a creator or owner loads. To move every stored row to the new id, run
  `UPDATE inventoryitems SET creatorID = 'ba2a564a-f0f1-4b82-9c61-b7520bfcd09f' WHERE creatorID = '11111111-1111-0000-0000-000100bba000'` on the core database; nothing needs it. That update leaves
  `notecard_embedded.creator_id` and the regions' `prims` and `primitems` creator columns on the old id; that is harmless too, because the name answer covers both ids, so do not run a similar update on them.
- A copy out of the library is the agent's and never holds a right the library item's own base does not: the shipped library lists full rights, so nothing changes for it; a library file you wrote with a next-owner mask beyond its base mask now copies with
  the base. A grid that added its own library under `Libraries.xml` gets the same owner on it: a library has no owner of its own to name, and there is no setting for it.
- The starter outfit's six wearable assets were regenerated: their text names the new id as creator and owner. Their asset ids did not change, and the outfit's `revision` was not raised, so **the six `.dat` files changed bytes
  under the same asset ids**. An asset store never replaces an asset it holds: a grid that already loaded the outfit keeps the old text (the old id inside), and a new grid gets the new text. Nothing parses a wearable's text for an
  owner, so both work the same; no action is needed.
- **Upgrade the user server, the inventory service and the regions together.** A mixed set shows the change half applied: the user server logs an account in with the new library owner id while an older inventory service or region still
  answers with the old one. The library keeps working (the agent's capability answers library ids, as the fallback), but the viewers' library-specific behaviour (`from_library`, the library's drag source and menus) is inconsistent for
  the items the old process owns, and an older region's UDP fetch (`HandleFetchInventory`) does not recognise the new id as the library's. A rolling upgrade is therefore fine only as a short step; finish it before relying on either.

### The Library opens with its items in Firestorm; a library folder's version follows what it holds (handoff brief 59)

[inventory/api.md](inventory/api.md). No database upgrade, no setting.

**What you will notice**

- **The Library shows its items.** Firestorm fetches inventory through AISv3 (`InventoryAPIv3`, which Halcyon offers and its setting `FSUseAis3Api` turns on by default), and its AIS fetch
  asks the *library* capability (`LibraryAPIv3`) for a folder only when the folder's owner is Second Life's library owner, which Halcyon's library was not (its owner id was
  `11111111-1111-0000-0000-000100bba000`; it is Second Life's now, see the next section). So Firestorm asked the agent's own capability for every library folder, and the inventory service answered `404`: the viewer retried, gave the
  folder the version 0 and left it empty, and fetched it again at every login (a viewer saves a folder to its cache only when it knows its version and holds all it says it holds):
  "Library: folders but no items". The agent's own capability, `InventoryAPIv3`, now also reads the library: a `GET` of a library folder (`category/{id}/children`) or item
  (`item/{id}`) is answered from the library, the same answer `LibraryAPIv3` gives, with the library's owner; every other method against a library id is `403` (the library stays read-only),
  and an unknown id, or another agent's, is still `404`. Restart the inventory service (a Halcyon build with this change), log in, and open the Library: its folders list their items. If
  one still shows none, clear the viewer's cache once (a viewer that had stored an empty library folder keeps it until its version changes or the cache is cleared).
- A library folder's version is now made from its own items and subfolders (2 or more, the same in every process that reads the same library files); every library folder used to say
  version 1 whatever it held. This is a hardening for viewers that fetch by `FetchLibDescendents2` (the legacy path), which trust a cached folder whose version they still see: one that had
  cached a library folder without its items, or before the library gained some, was never told otherwise. A viewer fetches a folder again when what it holds changes, and the first login
  after this upgrade refetches the whole library once (every version changes). Nothing to do. The two copies of the library (the user server's login skeleton and the inventory service's
  answers) must use the same `LibraryName`: the name is part of the root folder's version, and a mismatch gives one extra refetch of the root at every login.
- `FetchLibDescendents2` (and `FetchInventoryDescendents2` asked for a library folder) now lists a library folder's subfolders and counts them in `descendents`; it answered none.
  `LibraryAPIv3` already did.

### The Compose test grids make a second account, a group and a Test Kit (handoff brief 59)

[deploy/compose/README.md](../deploy/compose/README.md#log-in), [developing.md](developing.md). No database upgrade; only the test grids.

**What you will notice**

- The user server's start-up command file makes **Test Friend** (password `HALCYON_TEST_PASSWORD`, fixed UUID `5d8a2c10-0000-4000-8000-000000ac0002`) beside Test User and runs the new console command
  `ensure test-data`, which makes the two friends with every right, puts both in the group "Halcyon Testers" and gives each a "Test Kit" inventory folder. Every part does nothing when it is
  already there; a grid whose volumes were made before gets all of it at its next start, and nothing a resident owns is changed (an item moved out of the kit, to the Trash or elsewhere, is left where it is). The command
  refuses, with a log line and nothing made, accounts that do not have the two fixed ids, so a resident called "Test Friend" on a grid that runs the file is never given any of it; each part
  (the friendship, the group, each kit) runs on its own, so one that fails does not skip the others. A grid made by `halcyon-admin grid init` has none of it.
- The test grids' `[GridInfo]` names the grid (`gridname` "Halcyon Test Grid", `gridnick` "halcyon-test"). A viewer stores a grid's information when the grid is added, so refresh the grid in the
  viewer's grid manager to see the name.

### Mesh upload is on by default: `[Mesh] AllowMeshUpload`

[configuration.md](configuration.md#mesh), the sample `bin/Halcyon.sample.toml`. No database upgrade.

**What you will notice**

- The documentation always said `AllowMeshUpload` defaults to `true`; the code defaulted to `false`, so a region whose configuration had no `[Mesh]` section did not offer mesh upload (the `MeshUploadFlag` capability was missing and `MeshUploadEnabled` was announced as false). Now the default is on: such a region lets users upload mesh, at its next start. The sample file already set `true`, so a grid started from it sees no change. To keep uploads off, set `AllowMeshUpload = false` under `[Mesh]`.

### The Compose test grid's Test User has the password `password`

[deploy/compose/README.md](../deploy/compose/README.md#log-in), [developing.md](developing.md). No database upgrade; only the test grids.

**What you will notice**

- The default of `HALCYON_TEST_PASSWORD` is now `password` (it was `halcyon-test-pass`), for the Compose test grid and the developer grid. It is a test default and must never be used on a grid that is reachable from outside. `ensure user` leaves an existing account alone, so a grid whose volumes were made before keeps the old password until `grid:down -- -v` (or `reset user password`); set `HALCYON_TEST_PASSWORD` to keep the old one on a new grid. A grid made by `halcyon-admin grid init` has no Test User account.

### The container images are built for linux/amd64 and linux/arm64

[containers.md](containers.md#other-platforms). No database upgrade, no configuration change.

**What you will notice**

- Each image published by the release workflow is a manifest list of `linux/amd64` and `linux/arm64`; a node pulls the one that matches it, and an amd64 node sees no difference. The images are not yet tested on arm64 hardware.
- A local `mise run images:build` still builds your machine's own platform. To build the other: `docker buildx bake -f deploy/docker/docker-bake.hcl --set '*.platform=linux/arm64'` (running it needs the binfmt emulators; building does not).

### Physics: behaviours kept from PhysX are fixed

[physics-validation.md](physics-validation.md). No database upgrade and no setting. Content that depended on the old behaviour (see each item) may act differently, so look at physical objects that avatars walk into,
vehicles, locked axes and scripted physical objects after the upgrade.

**What you will notice**

- **An avatar's push is bounded and no longer spins what it pushes (check 17).** Walking into a physical prim used to throw a light one at several times the avatar's speed (a 0.3 m ball left at 300 m/s)
  and a heavy one across the room, spinning both at the engine's 28 rad/s limit: the force was applied at the wrong point, in the wrong frame, and the avatar's moving body pushed the prim again. Now a prim is
  moved at about the avatar's speed and no faster, by a force of at most 500 N for each metre a second the avatar moves at, at a point that turns it only a little when the hit is off-centre. Games and
  contraptions built on avatars knocking physical objects about (football, bowling, bumper boxes) will see objects move much less far and much less violently; a prim heavy enough that friction holds it
  (around 300 kg and more for a walking avatar: computed as 1.6 kN divided by the friction coefficient times g, not measured) is no longer shifted at all. Prims up to half a metre high are stepped onto rather
  than pushed. Neither the avatar's push nor the weight it puts on a prim it steps onto gives a prim more speed than the avatar has (a gram ball once left at 38 m/s when an avatar stepped on it): the
  weight changes a prim's vertical speed by at most 1 m/s in a move. There is no setting.
- **What a script sends to a prim while it is being linked is applied (check 10).** The engine builds a linkset asynchronously, and a position, a material or a collision subscription sent to the
  child in that time was dropped, so a freshly linked prim could sit where it was linked, keep its old material and never report a touch. They are now held and applied, in order, as soon as the link is
  done. Scripts that worked around the loss (a `llSleep` after linking, setting everything twice) are not harmed; content that relied on the loss, which would be odd, is not expected.
- **Vehicles that turn toward their velocity while pitched and yawed move a little differently (check 23).** The Euler angles `PhysUtil.Rot2Euler` returned had a wrong Z angle whenever X or Y was
  not zero (1.2 came back as 0.985 for X 0.3, Y -0.4), and the vehicle code's angular deflection pushes the vehicle round by those angles. It is right now. Deflection in yaw alone or pitch alone, and the
  other two places the vehicle code reads the angles (spike detection and the vertical attractor use only X and Y), do not change. A vehicle moving off its heading in both pitch and yaw (a plane diving
  into a turn) is pushed along an axis up to about 13 degrees different from before (2 to 4 degrees nearer the true one) and swings a little differently. Nothing was re-tuned.
- **An axis lock (`llSetStatus(STATUS_ROTATE_X, Y, Z, FALSE)`) holds from the first step (check 33).** It was applied after each step, so an object spun or struck got one frame of turn about a locked axis (1/66
  of a radian at 1 rad/s) before it was cleared, which a hinge or a rail built on locked axes showed as a twitch. The locked turn is now taken out before the step and what the step does about the axis
  (a contact's torque) is put back after it, so no pose is ever turned about a locked axis, and a lock set on an object that is already spinning stops that spin at once. An object being grabbed is still
  free of its locks while the grab lasts. Content that relied on the twitch is not expected; a locked object pressed hard by a contact may sit against it a little differently, since the turn the contact asked
  for about the locked axis is not allowed.
- **`llSetPos` still does nothing to a physical object that is not selected; `llSetRot` now turns one (check 25). (Superseded 2026-11-24: measured, Second Life does nothing for `llSetRot` and the other setters too, and so does Halcyon now; see "LSL behaviour changes: the position, rotation and size setters of a physical object".)** The PhysX plugin changed the region's idea of where such an object was and left the physics
  body where it was, so the object seemed to move and then settled back; `llSetRot` did the same. Second Life was measured on the beta grid (2026-11-23): `llSetPos` on a physical object that nobody has
  selected has no effect at all, whether the object rests, falls or moves, and its velocity is untouched. Halcyon now does the same, and sends no update for it (an earlier state of this branch, from
  2026-11-18 to 2026-11-23, placed the body at the target; that is withdrawn). The call still waits its 0.2 s. A selected physical object (being edited) and a non-physical prim are moved as before. `llSetRot`
  on a free physical object now turns it at once, wakes it and leaves its velocity alone (Second Life's answer for it was not measured). Moving an object by `llMoveToTarget` or forces is unchanged. **A prim that is not
  physical, and a selected physical one, are now placed at the position too, where they were swept there:** nothing between the two points was touched before either, but an object overlapping the
  mover's old place, or lying against it, was thrown at the speed of the whole move (500 m/s for a 5 m step) and is now left where it was. An avatar standing on a platform that a script raises in steps
  is still carried up (tested for steps of 0.3 m and 1 m); what a platform of non-physical prims carries is otherwise as before (check 19). This follows an informal observation of Second Life (the
  owner, 2026-11-18, one run): a visible slide of about 0.2 s, no effect on physical objects between the points, and an edited object teleports. Recalled, not measured, and unverified: that the
  slide is the viewer's own smoothing of the single update it is sent. **A placement is checked, and bounded.** A rotation is normalised (one of no length is the identity); a rotation or position with a
  NaN or an infinity is refused and the object keeps its pose; a position farther than 8192 m from the origin on any axis is refused the same way (the first refusal for a prim is logged at debug). The
  bodies a placement overlaps are pushed out by the engine, and are held to 2 m/s for the next ten steps (0.15 s) however heavy the placed object is, unless they were already moving faster: a settled
  pile of boxes is shifted aside, not scattered by a heavy mover dropped into it.
- **`llSetRegionPos` answers 0 when it clamps the move, and a physical ring is held to Second Life's hole sizes (ADR physics/0006, check 28b).** The function always answered 1. It now answers 1 when the object
  is moved where the script asked and 0 when the request was changed first: raised to the ground, pulled to the region's edge, or held to 8192 m (the highest place the physics layer puts a body; it
  refused a placement beyond it and left the object's body behind). Second Life answers 0 and does not move the object in those cases (and above 4096 m, where Halcyon still moves it and answers 1: a
  wider range than Second Life's, kept on purpose); Halcyon moves a clamped request, as before. A hollow of 0.99 and a torus hole size below 0.05 are stored and drawn as asked, as before, but a **physical** torus,
  tube or ring whose hole size is outside 0.05 to 1 in x or 0.05 to 0.5 in y collides as if it were in that range (the hulls of a 0.01 hole collapsed to a sheet a few millimetres thick); a hole of 0.01 in x
  collides 0.1 m thick on a 2 m ring. Its visible and static shape are unchanged.

### Avatars: what the region reports about one that pushes against something, and on slopes

[physics-validation.md](physics-validation.md#avatars) (checks 16 and 17). No database upgrade and no setting.

- **An avatar held against a wall (or a heavy prim) is reported at the velocity it has, which is zero, not the velocity its keys ask for.** It used to be reported at the commanded velocity with
  no further update, so a viewer walked its avatar on through the wall while the key was held and snapped it back when it was let go. A slide along a wall is reported as the slide. The update sent when
  an avatar is stopped, or an avatar's velocity changes by a metre a second or more in one step, goes out at once and carries the avatar's position as of that step (it carried the scene's last heartbeat's).
- **A viewer is told again when it has drifted 0.1 m from the avatar**, at most ten times a second (before, only when the velocity changed), and the vertical speed of a walkable slope is reported (0.31 m/s
  at a walk on a 4.6 degree ramp). Movement the velocity does not carry (a climb, a ride, a push) is now followed, so a ramp no longer shows the avatar sinking and snapping up.
- **An avatar walks and runs at exactly the speed its keys ask for.** The step took at least two timesteps (31 ms) however little time had passed, so avatar movement that ran on schedule (every 30 ms)
  went about 4 percent faster than the viewer's. A walk of 3.84 m/s is now 3.84 m/s. A very small ball pushed or stepped over by a walking avatar may be moved a little less far.
- **An avatar crossing onto a slope, or a seam in a mesh, keeps reporting that it is on the ground** (for up to 90 ms, when it has not gone up or down by more than 5 cm): the flag used to drop for
  one step at the foot of a ramp.

  owner, 2026-11-18): the slide a viewer shows is the viewer's, and an edited object teleports.
- **A twisted prim has its top (check 28a).** The prim mesher dropped the last layer of a straight path to rounding whenever its step count made the sum of the steps a hair over 1: a box or cylinder
  with a twist of 0.45 or 0.5 either way (the viewer's 81 to 90 degrees, and the seed world's "Box, twisted") lost its top layer and its end cap, so its collision was open on top and 0.18 m short of a
  2 m prim. An avatar could climb the twisted side, walk onto the top and fall into the prim. The collision is closed and full height now: a restart is all it takes for a static prim (it is meshed when the region loads it), and there is no setting.
  **A physical twisted prim was short of its top layer too, and its hulls are cached on disk:** a region that has run before keeps the old hulls of such a prim in `hacd_hulls.cache.db3` (in the
  region's working directory) and goes on using them. Stop the region and delete that file to have every physical prim's hulls made again as they are next needed (the cost is the decomposition, on first
  load of each prim shape; nothing else is kept in the file).
- **A solid non-physical prim is a solid from both sides (check 28a).** Jolt ignores the back of a mesh triangle for a physical body, so a physical prim could pass through a one-sided mesh (a floor or
  wall made of single triangles) from behind, or out of a closed mesh it had been placed inside; PhysX's meshes were solid both ways. Every static mesh now holds its triangles facing both ways, which doubles
  the mesh's triangles in memory (a prim's mesh is a few hundred; a large mesh asset's physics shape is as many as it is) and makes a ray from inside a mesh hit it. Avatars were already stopped from both sides.
- **Still as before:** an avatar inside a solid prim (a prim rezzed or moved over it, or a teleport into one) is not pushed out: Jolt has no inside for a triangle mesh, so the avatar stays where it
  is, as it did. A twisted cube's corner can be climbed: it is a steep spiral ramp under the 65 degree limit of what an avatar walks up.

### New accounts are dressed in a default outfit: `[Library] default_outfit`

[inventory/new-accounts.md](inventory/new-accounts.md), [configuration.md](configuration.md). No database upgrade; nothing needs doing unless the grid keeps its own older `Libraries.xml` (below).

**What you will notice**

- **A new account starts wearing the library's default outfit**, not the empty appearance a viewer shows as a cloud. Every way of making an account does it, once, as the account is made: the admin
  API's `POST /v1/users`, the console's `create user` and `ensure user` (the Compose test account), and `halcyon-admin grid init`'s first administrator. The account's inventory gains six wearables (Body Parts,
  Clothing), six links in Current Outfit and one folder with six links under My Outfits (22 folders, 18 items); its appearance row is stored with serial 1.
- **Accounts that already exist are not touched**: no retroactive dressing. An existing account without an appearance still shows a cloud until its owner wears something.
- **The shipped outfit is a placeholder**: the six basic starter assets that were already in `bin/assets` (`Initial Outfits/Default` in the library, new files `bin/inventory/InitialOutfitsLibrary/`, listed
  in `Libraries.xml`). A grid that edited `Libraries.xml` keeps its file: add the new `Initial Outfits Library` section from the shipped one, or set `default_outfit` to a folder of its own library. The library
  gains two folders and six items, so a viewer's Library shows an `Initial Outfits` folder.
- **A grid with its own older `Libraries.xml` and no `Initial Outfits Library` section gets one warning per new account and no outfit**, because the setting's default still names the shipped path
  (`Initial Outfits/Default`) and that folder is not in the grid's library. Copy the new section from `bin/inventory/Libraries.xml` (with the `InitialOutfitsLibrary` folder beside it), or set
  `default_outfit = ""` to turn the outfit off.

- **The shipped outfit is original, made by this repository** ([starter-outfit.md](starter-outfit.md)): a shape about 1.72 m tall with an average, androgynous build, a neutral skin, short dark-brown hair, brown
  eyes, and a plain shirt and trousers with textures drawn by code (not the old basic starter assets, which stay in `bin/assets` and are not worn by anyone). It is `Initial Outfits/Default` in the library (new files
  `bin/inventory/InitialOutfitsLibrary/`, listed in `Libraries.xml`) and its assets are the new asset set `bin/assets/StarterOutfitAssetSet` (named in `AssetSets.xml`). A grid that edited `Libraries.xml` keeps its
  file: add the new `Initial Outfits Library` section from the shipped one, or set `default_outfit` to a folder of its own library; one that edited `AssetSets.xml` adds the `Starter Outfit AssetSet` section. The library
  gains two folders and six items, so a viewer's Library shows an `Initial Outfits` folder. An operator changes how it looks by editing `deploy/starter-outfit/outfit.toml` and running `mise run starter-outfit:build`.
- **A grid that has run before loads the new asset set by itself at its first region start; nothing needs doing.** The marker file (`AssetSets.xml.loaded`, in `HALCYON_DATA_DIR` when that is set, otherwise
  beside `AssetSets.xml`) used to be an empty file saying the default asset sets had been stored. It now names the sets stored (one line each), and a start stores the sets the marker does not name: the marker
  an older version wrote is empty, so that first start tries every set once, and **an asset the store already holds is kept as it is** (nothing is duplicated, replaced or deleted); from then on only a set added to
  `AssetSets.xml` is stored, the others are not read. A set that could not be stored in full (a missing file, an unreachable asset store) is left out of the marker and tried again at the next start, with a warning. A
  new grid needs nothing. Do not delete the marker to make this happen: it is not needed any more (deleting it only makes the next start try every set again). A Compose grid that was started before this one keeps its
  volumes and loads the set at its first region start.
- **A grid that wants no outfit** sets `[Library] default_outfit = ""` (in the user server's `Halcyon.toml`, or `HALCYON__LIBRARY__DEFAULT_OUTFIT=` for the environment). A setting that is not a path of 1 to 4
  folder names stops the user server's start-up naming the key; a folder that is not in the library is a warning when an account is made, and the account starts undressed.
- **The library files are read by the user server**: its image already carries `bin/inventory`. The user server has no asset connection, so it does not check that the outfit's assets exist: they are loaded
  into the asset store with the other default asset sets when the first region starts.

### One client address holds only a share of the login gate: `[Security] login_max_pending_per_address`

[security.md](security.md#bounding-logins-checked-at-once), [configuration.md](configuration.md), [metrics.md](metrics.md). No database upgrade; nothing needs doing unless many people log in from one address.

**What you will notice**

- **`login_max_pending_per_address` is new, and it has a default that is on.** Of the `login_max_pending` logins a process checks at once, one client address (the address the login throttle counts: the client behind a
  proxy listed in `[UserServer] trusted_proxies`, an IPv6 address by its /64) may hold at most **a quarter, and at least 2** (16 of the default 64 on an eight-processor host). An address over its share is told the
  server is busy (a viewer) or gets `503` with `Retry-After: 1` (the admin API), as for a full gate, and takes no slot from anyone else. Before, one address that held `login_max_pending` logins open at once made every
  other login busy; now it can only fill its own share. `0`, or leaving the key out, is that default; `login_max_pending` itself is the same as before.
- **Behaviour change for a large NAT.** A school, a campus, a convention or a carrier-grade NAT puts many people behind one address. If a region restart or an event brings more of them in at the same moment than the share, the
  rest are told the server is busy and their viewers try again. Raise `login_max_pending_per_address` (and `login_max_pending` with it) to what such a site can reach; setting it equal to `login_max_pending` gives
  an address the whole gate, which is how it was.
- **Behind a proxy that is not in `trusted_proxies`, the whole grid shares one address** (the proxy's), and so one share: list the proxy ([security.md](security.md#the-callers-address-and-a-load-balancer)); the throttle needs it too.
- **A value above `login_max_pending`, or below 0, stops start-up** with the key named.
- **A new outcome in the login metric**: `halcyon.login.attempts{halcyon.outcome="busy_address"}` counts the logins refused for their address's share, apart from `busy` (the whole gate full). The address is not a label. The
  log names the address in a warning at most once every 30 seconds, with a count of the refusals without a line.

### `edit scale` is deleted and `debug scene` has a typed route (console leftovers, 2026-11-18)

[admin-api.md](admin-api.md#the-lag-storm-lever), [admin-operations.md](admin-operations.md), [ADR 0037](adr/0037-typed-operations-in-the-admin-api.md) ("Console leftovers, 2026-11-18"). No database upgrade and no setting.

1. **The console command `edit scale <name> <x> <y> <z>` is gone.** It resized every object of that name in every region with no owner check. Nothing replaces it; a startup command file that runs it gets the console's ordinary "no such command" for that line and carries on.
2. **`PUT /v1/running-regions/{id}/debug` is new**: the operator's lag-storm lever, which stops or starts one running region's scripts, script collision events and physics (`{ "scripting": false, "physics": false }`; `true` runs; at least one). It needs `regions:control`, which `administrator` already holds (a custom template or a token that should use it needs `regions:control`; `observer` does not have it); `GET` on the same path reads the state with `diagnostics:read`. `halcyon-admin running-region debug REGION_ID --scripting off --physics off`. It is **not stored**: a region that starts again runs everything its settings allow. It takes no `confirm`, because it deletes nothing.
3. **The local console's `debug scene <scripting> <collisions> <physics>` stays** for a developer at a terminal (there is no remote console) and runs the same code as the route; `true` is on. Two things differ from what it did before: its `collisions` argument now works (it used to do nothing), and while scripts are off no script starts (a script rezzed while it was off used to start anyway).
4. **The estate manager's region-debug tab now disables script collision events too**, and a region whose stored settings say "disable collisions" starts with those events off, as it already did for scripts and physics. Nothing else about the tab changed.
5. **The console command `show modules` is gone** (the module list is fixed in the code, and `modules list` prints the same; `modules list` and `modules unload` stay). A startup command file that runs it gets the console's ordinary "no such command" for that line and carries on.

### Phlox rejects scripts it used to compile wrongly

[phlox/migration.md](phlox/migration.md). No database upgrade. A script already stored in a grid keeps the bytecode it was compiled to and runs as before: only a **recompile** (the script's source compiled again, for instance saved again from a viewer) is affected, and a script that compiled before because of one of these defects now **fails to compile** with an error, instead of compiling to code that does not do what it says.

1. **`<`, `<=`, `>` and `>=` compare integers and floats only.** A script that compared two keys, two vectors, two rotations or two lists with one of them (`if (v1 < v2)`, `if (llGetOwner() > id)`) used to compile and emit no code for the
   comparison at all, operands included, which left the script's stack short. It is now an error such as `line 12:8 '<' is not a valid operation between vector and vector`. Look for a relational operator between two operands that are not both
   numbers; compare the parts you meant (`v1.x < v2.x`, `llVecMag(v1) < llVecMag(v2)`, `llGetListLength(a) < llGetListLength(b)`), or keys with `==`. Equality (`==`, `!=`) between like types is unchanged, and so is every comparison of integers and floats.
2. **A predefined constant cannot be assigned to, incremented or decremented.** `TRUE = 1;`, `TRUE++;`, `--FALSE;`, `PI *= 2;`, `STATUS_PHYSICS = 3;` and `ZERO_VECTOR.x = 1.0;` used to compile, to a store at an
   impossible global index (-1) instead of a variable. Each is now an error such as `line 5:4 'TRUE' is not assignable`. Look for a constant on the left of `=`, `+=`, `-=`, `*=`, `/=`, `%=`,
   `<<=`, `>>=`, or next to `++` or `--`; usually the script meant a variable of its own (`integer on = TRUE; ... on = FALSE;`). A local variable or parameter that happens to take a constant's name is a variable
   in its own scope and is unaffected. Reading a constant is unchanged.

### XML-RPC calls between Halcyon processes are UTF-8 and say so

A call a region or a grid server makes to the user, grid or messaging server (`XmlRpcWire.Send`) used to turn every character outside ASCII into a literal `?`: an avatar name, a group name or an instant message with an accented letter, an emoji or a non-Latin script arrived damaged. It is now sent as UTF-8 and declared `encoding="utf-8"`, and every server reads it as UTF-8, so the text arrives as written. The XML declaration of the other XML-RPC text Halcyon writes (the string forms) said `utf-16` over UTF-8 bytes; it says `utf-8` now. Nothing to do: a Halcyon process on either side of a call must be this version for the accent to survive, and an older peer reads the new body as UTF-8 as it always read bodies. Text already stored with a `?` in it stays as it is.

### The remote console is removed (handoff brief 43 stage 5)

[admin-api.md](admin-api.md#there-is-no-remote-console), [admin-operations.md](admin-operations.md), [ADR 0037](adr/0037-typed-operations-in-the-admin-api.md) (decision 14 and "Stage 5 as built"), [ADR 0019](adr/0019-one-admin-api-opaque-tokens.md) (Amendment 3). **Breaking, no shim.** **A database upgrade** (core upgrade 15) and **a token to replace**, in this order:

1. **The admin API has no console.** `POST /v1/console/commands` and `GET /v1/console/stream` are gone on every process (the simulator, the user server and the grid server; the messaging server never hosted any): a request for either is the ordinary `404`.
   Every operator task they were used for has a typed route ([admin-operations.md](admin-operations.md) says which, command by command); the process's log is `GET /v1/diagnostics/log`. The console of each process at its own terminal is **unchanged**: it is the developer's tool.
2. **The scopes `console:execute` and `console:read` no longer exist.** `hc-database --access-grant console:execute` is refused like any other name that is not a scope; `administrator` never held either. **Run `hc-database --upgrade --type core`** (core upgrade 15): it deletes
   every grant of either scope (core upgrade 7 had given both to every account of god level 250 or more) and every custom template's row that names either. It changes no table and nothing else; it is safe to run twice, and it **cannot revoke a token**.
3. **A token or a template that still names a removed scope is not an error.** A service token or a login token issued before the upgrade is read back **without** the removed names and works for the scopes it has left (a token that held only `console:execute` is valid and can do nothing but `whoami` and log out);
   a custom role template, or a grant row, that still names one (written by hand, or by a copy of the old code that was still running when the upgrade ran) is read without it and applies without it. The process names each removed scope **once** in its log (`[ADMIN API]: A token names the scope console:execute, which was removed ...`).
   Nothing needs deleting by hand, and nothing the removal leaves behind can grant anything. If you want such a row gone anyway (an old binary that was still running during a rolling upgrade can write one after the upgrade), **remove it by name**:
   `hc-database --access-remove console:execute --account "First Last" ...` or `DELETE /v1/users/{id}/scopes/console:execute` (the names of the two removed scopes, spelled exactly, are accepted for removal and refused for granting; it needs no scope beyond `access:write`, and `--access-remove all` and `DELETE /v1/users/{id}/scopes` take them with the rest).
   The upgrade deletes scope rows only: a custom role template that named a console scope beside a real one keeps the real one, and a template that named **only** console scopes stays as an empty template (a header row with no scopes: it applies nothing, and `DELETE /v1/role-templates/{name}` removes it if you want the list tidy).
4. **The website toolkit's token must be replaced** (a service token cannot be edited). Its grid manager's three actions are now typed calls with **three narrow scopes**: re-apply `administrator` to the account that makes tokens (`hc-database --access-apply administrator --account "Grid Admin" ...`, so the account holds `announce:write`, `process:control` and `diagnostics:read`),
   log in, make a new service token with exactly those three scopes, give it to the toolkit, and **revoke the old one** (`DELETE /v1/tokens/{tokenId}`, or `POST /v1/tokens/revoke-all?user=<the account's id>` for everything that account made). The upgrade does not do this for you.
5. **A god-level estate manager's viewer console no longer runs commands.** The in-world region console (`SimConsoleAsync`) answers `help` only; `set console on` and every other line get "Unknown command" and nothing reaches the process's console (it ran any console command for a god-level estate manager before; use the admin API or the terminal).
6. **`[AdminApi] console_passthrough` is removed.** A configuration that still sets it (the file or `HALCYON__ADMINAPI__CONSOLE_PASSTHROUGH`) **starts, with one warning** naming it, in the simulator, the user server and the grid server, until 11.0. There is no alias and no replacement. Delete the line.
7. **Console commands that are gone** (the owner decided they serve something Halcyon does not have, or do nothing): the XML and XML2 object formats (`save xml`, `load xml`, `save xml2`, `load xml2`, `save prims xml2`; a region's content is an OAR, `archives:load` and `archives:save`) and the `export` commander (`export save`, `export save-all`), the inventory archives (`load iar`, `save iar`: the
   help said "EXPERIMENTAL, PLEASE DO NOT USE YET"), the `sun`, `wind` and `tree` commands (the same settings are `[Sun]`, `[Wind]` and `[Trees]` keys read at start; a console change was lost at restart), `trust reload` (a restart rereads `trustednetworks.txt`), `terrain effect`, and `show queues` (its per-client report has been empty for a long time; statistics are metrics, [metrics.md](metrics.md)).
   A start-up or shutdown command file (`startup_commands.txt`) that runs one of them now gets the console's ordinary "no such command" for that line and carries on.

### A region can load an archive into itself once: `[Startup] seed_oar` (handoff brief 32)

[configuration.md](configuration.md) (`seed_oar`), [deploy/compose/README.md](../deploy/compose/README.md#the-test-world). No database upgrade; nothing changes unless you set the key.

**What you will notice**

- **`seed_oar` is new and off by default.** With it set, a region that has no objects and the terrain a new region is given loads that archive at start-up, once, and writes `seed/<region UUID>.done` under
  `HALCYON_DATA_DIR`; a region with content, or one that has the marker, is left alone and nothing is ever deleted for it. It is for a test grid's ready-made world (the Compose grid sets it unless
  `HALCYON_SEED=0`); a production grid does not set it. A process that runs more than one region and sets it does not start.
- **An archive load (`load oar`, the admin API's `archives:load`) gives physics the archive's terrain at once**, when the terrain is applied, not at the scene's next terrain tick a second or so later. Physical objects in
  an archive that is loaded over a very different terrain used to fall through the new ground and be returned as objects that went off the world.
- **The Compose test grid's regions are owned by `Test User`**: both `master_avatar_uuid` are its fixed UUID, so the estate of a grid started from nothing is Test User's (it was the null UUID). A Compose grid
  that already has its volumes keeps the estate it made.

### The instant-message bridge and the built-in offline message service are exclusive (ADR messaging/0001 Amendment 5)

[in-world-messaging.md](in-world-messaging.md), [configuration.md](configuration.md#the-instant-message-bridge), [containers.md](containers.md#the-instant-message-bridge-and-its-xmpp-server-in-a-grid). No database upgrade. **Nothing needs doing if the grid does not run the bridge.**

**What changed.** A grid runs **either** the bridge **or** Halcyon's built-in offline message service, never both (a region cannot use `OfflineMessageService` and `OfflineMessageURL` together). The bridge's `offline_upstream = "service"` mode, which stored offline IMs in the built-in service behind the bridge, is **removed**. That mode was **unreleased** (it existed on the development branch only, never in a release), so no released grid uses it; it is removed with no compatibility alias, and so is `offline_upstream_token` (and `offline_upstream_token_file`, `HALCYON__IMBRIDGE__OFFLINE_UPSTREAM_TOKEN`). Only `none` and `legacy` remain.

**What you must do, on a grid that runs the bridge from the development branch**

- **A settings file that says `offline_upstream = "service"` stops the bridge at start-up** with one error that names the key and the allowed values (`none`, `legacy`). Change it to `none` or `legacy` (with `offline_upstream_url`) and remove `offline_upstream_token`.
- **Stop running the built-in `offlinemessages` service beside the bridge.** The Compose overlay `compose.phone.yaml` no longer runs it (it is in a profile nothing enables); `halcyon-admin grid init --im-bridge` no longer plans the service, its token or its configuration, and writes `offline_upstream = "none"`. A grid you generated earlier keeps its old files: run grid init again with `--force`, or delete the `offlinemessages` service by hand.

**What you will notice**

- **With `none`, an IM for a resident who is not logged in and has no linked phone is not stored**: the sender sees "Message not saved", and a phone's message to an avatar who is not online is answered "not online". To keep offline IMs on a grid with the bridge, run your own store that speaks the legacy offline protocol and set `offline_upstream = "legacy"` and `offline_upstream_url` (in-world-messaging.md section 12.4, "Your own store").
- `halcyon-admin grid init` refuses (exit 2, one line) any plan that holds both the service and the bridge. The region's own rule is unchanged: both keys set turns its offline module off with one error.

### `outside_ip` may be a DNS name, and is checked at start-up (ADR 0030, handoff brief 31)

[configuration.md](configuration.md#region-files), [containers.md](containers.md#running-with-a-public-hostname-the-proxy-tier-tls). **Nothing needs doing if `outside_ip` is unset or an IPv4 address.**

A region's `outside_ip` (the address viewers send UDP to) may now be **a DNS name** as well as an IPv4 address. The region resolves the name itself, once each time it registers with the grid server (at
start-up, and when a region is brought online inside its process), and sends the grid server the address it found: the stored `outside_ip`, the login reply, the neighbour lists and every message to a
viewer carry an address and never a name. The name must resolve to **exactly one IPv4 address** or the region does not start (or come online), with a message that names `outside_ip` and not the value;
nothing re-resolves while the region runs. A name that resolves to a private, loopback, link-local or carrier-grade NAT address is a warning. The same applies to the admin API's region definitions
(`outsideIp`, 64 characters at most) and to `HALCYON_REGION_IP` and `halcyon-admin grid init --region-ip` (both keep their names; a name is now accepted where an address was required).

**What can stop a start that worked before:** the value is now checked at start-up whichever form it takes. Before, a name passed the configuration load, failed at its first use and was sent to the grid server
and to viewers as text; an IPv6 address was accepted by the admin API and could never have worked. Both are now refused when the region reads its definition (a message naming `outside_ip`, not the value), and
an admin API definition with an IPv6 `outsideIp` that already exists stops the region that loads it. Change it to an IPv4 address or a name. The grid server does not change and takes no new field.

### `[GridInfo]` keys set from the environment reach a viewer in lower case (ADR 0030, handoff brief 31)

[configuration.md](configuration.md#gridinfo). **Nothing needs doing** unless you set a `[GridInfo]` key from the environment in upper case: `HALCYON__GRIDINFO__LOGIN` used to reach a viewer as
`<LOGIN>`, which no viewer reads (the configuration keeps the spelling it is first given, and an environment variable's name is upper case), so the grid had no login address in `get_grid_info`. A key written
entirely in upper case is now published in lower case, so it reaches a viewer as `login`. A key you wrote with any lower-case letter, in the file or in the variable's name
(`HALCYON__GRIDINFO__login`), is published as it was. Check `get_grid_info` if you set a key this way: an upper-case key you relied on being upper case in the reply (nothing known reads one) is now lower case.

### The simulator does no TLS: a proxy and `[Network] public_url` (ADR 0030)

Handoff brief 31, [ADR 0030](adr/0030-viewer-facing-urls-are-configured-and-tls-terminates-at-a-proxy.md), [configuration.md](configuration.md#network),
[security.md](security.md#do-put-tls-on-the-login-url). **Nothing needs doing if you never set the `http_listener_ssl` keys.**

**What you must do if you set any of `[Network] http_listener_ssl`, `http_listener_sslport`, `http_listener_cn`, `http_listener_ssl_cert`, `http_listener_ssl_passwd`
or `https_ssl_protocol`:** they are removed and each is **ignored with one warning** until 11.0 (through all of 10.x) (no value is quoted in the log: one is a password). The simulator's
HTTPS listener could not work on Linux and failed without a word (the handshake fails and nothing is logged), so there is nothing to keep. **The simulator does no TLS.**
Put a TLS-terminating proxy (Caddy, an ingress with cert-manager, nginx, HAProxy) in front of each viewer-facing port and set `[Network] public_url` (and
`[Startup] aperture_server_url`, `[InventoryService] public_url`) to the proxy's `https://` addresses; keep the plain ports off the internet.
**On Windows**, an operator who bound a certificate with `netsh http add sslcert` may have had a working HTTPS port: replace it with a proxy and `public_url`.
`Halcyon --convert-config` no longer carries the six lines into the TOML it writes: it comments them out (without their values) and says so.

**New, optional: `[Network] public_url`.** The address viewers are handed for everything the region serves itself (`scheme://host[:port][/prefix]`: the prefix is stripped by your proxy
and only put in front of every path handed to a viewer). Unset, every address a viewer is handed is what it was. A bad value stops the simulator at start-up with a message that
names the setting. A region sends it to the grid server (`public_uri` in `simulator_login`), which stores it in `regions.serverURI` (a column that was in the schema, unused by this code: no
schema change, no core upgrade; **a database migrated from the OpenSim lineage may hold the region's own `http://ip:port/` in it**, which the grid server reads as no public address, so nothing needs cleaning, but you can `UPDATE regions SET serverURI = NULL` to be tidy) and returns it with every region it describes, so the seed capability in the login response and in a teleport to another region is the public address
too. **Run the grid server and the user server from this release for that**: an older grid server ignores the field (the seed is then `http://host:port`, as before), and an older region
sends none. A region whose `public_url` is `https` while `aperture_server_url` or `[InventoryService] public_url` is not logs one start-up warning naming both, and so does a region
whose `public_url` has the same host as `[GridPages] public_url` (put the regions on a host name of their own: [security.md](security.md#the-regions-are-on-a-host-of-their-own)).

**A TLS proxy tier in the Compose grid and in `grid init`.** `deploy/compose/compose.tls.yaml` is an overlay that puts Caddy (ACME certificates) on port 443 in front of every viewer-facing
listener, routed by host and path prefix: `HALCYON_PUBLIC_HOST` (the grid's name: `/login`, `/aperture`, `/inventory`, the grid pages) and `HALCYON_REGION_HOST` (the regions' name: `/region-a`,
`/region-b`, one route per region process) are both required and neither is derived from the other, and so is `HALCYON_REGION_IP`, the address viewers send UDP to. Each process's `public_url` is
the host and prefix of its route; the plain TCP viewer ports are no longer published; the user server trusts the proxy's one address for `X-Forwarded-For` (`[UserServer] trusted_proxies`). Without
the overlay the Compose grid is unchanged. **New in the Compose test grid's region files:** `outside_ip = "$HALCYON_REGION_IP"` (empty by default, so unset as before); a grid of your own that copies
those files needs nothing. `halcyon-admin grid init --tls none|caddy|external` (default `none`) writes the same for a grid of your own, with `--region-address`, `--region-ip`, `--acme-email` and
`--trusted-proxies`, and a routing table in `config/proxy/Caddyfile`. The proxy is the only new thing to run; the viewer's UDP circuit and every call from one Halcyon process to another are not
covered by TLS. Nothing needs migrating: no schema, no stored format.

**`llRequestSecureURL` now works when `[Network] public_url` is `https`** (a deliberate LSL change: it answered `URL_REQUEST_DENIED` always in practice before). It returns
`{public_url}/lslhttps/<key>/`, served by the region's one listener. Without an `https` `public_url` it answers `URL_REQUEST_DENIED`, as before, so a script that handled
the denial is unaffected on a grid with no `https` `public_url`. `llRequestURL` is unchanged (`http://` on the region's own address). Script authors should know that
`/lslhttps/` is also reachable on the region's plain internal port, like every other capability URL: the key in the path is the secret, and a script that must only be
called over TLS has to be behind a proxy that is the only way to the port.

**For the website toolkit's author** (to send on): nothing it reads changes.

### The event queue sends a batch again until the viewer acknowledges it (ADR 0030)

**Nothing needs doing.** A viewer's event-queue poll carries an `ack`, the id of the last batch it received; the region used to ignore it and lose a batch that a cut connection
had in flight. It now keeps the last batch until an `ack` names its id and sends it again under the same id when the `ack` is older ([scaling.md](scaling.md#the-proxy-tier)). A viewer
or bot that does not send an `ack` at all (from before acks) is sent its first batch up to three times and then nothing is kept for it: a chat line may reach such a client up to three times.
The region cannot tell such a client from a viewer whose first responses were lost, so the state is provisional: the first poll whose `ack` names a batch the region sent clears it and batches
are kept again (the region logs the change and the clearing, with the agent and the region, never the events). At most 4096 events wait for a viewer that has stopped polling; the oldest are
dropped past that, with one warning in the log (before, the queue grew without a limit).

### Typed admin operations: regions, sessions, moderation and the grid's settings (handoff brief 43 stage 2)

[ADR 0037](adr/0037-typed-operations-in-the-admin-api.md), [admin-api.md](admin-api.md). No database upgrade: the new settings are rows of the `gridsettings` table of core upgrade 13.

**What you must do**

- **Re-apply `administrator`** (`POST /v1/users/{id}/scopes:apply`, or `hc-database --access-apply administrator --user "First Last"`) to the accounts that should use the new routes: `regions:control`, `sessions:write`,
  `moderation:write` and `grid:write` are new scopes and **no existing account gains one**. `observer` gains none. A service token's scopes are fixed when it is made: make new ones.
- A service token may now hold up to **32** scopes (it was 16).
- **`set_login_params` is gone** (the user server's XML-RPC method that an avatar's password and god level 200 opened). Use `PUT /v1/grid/login` with a token holding `grid:write`
  (`halcyon-admin grid set-login`). The grid server's `enable|disable registration` and the user server's `default regions|logins` now set shared data and need core upgrade 13.

**What you will notice**

- **The console's `remove-region` no longer deletes the region's objects**, and `delete-region` deletes the region file only: a region taken out of a process keeps everything in the database, so it can be
  loaded by another process. To delete content use `POST /v1/running-regions/{id}/nuke` (one owner, one region) or `blacklist:purge`, each with `confirm`.
- **`blacklist.txt` is under `HALCYON_DATA_DIR`** (it was in the process's working directory, which a container cannot write): copy an existing file over. The console's blacklist commands still delete matching
  objects when they add an entry; the typed `POST /v1/process/blacklist` does not.
- **Registration**: a `registration_enabled` row is `true` or `false` in any case; anything else is ignored with a warning every minute and the configured `allow_region_registration` applies. Off, the grid server
  refuses every simulator login request, a registered region that restarts included.
- `PUT /v1/process/logins` is the region process's memory: a restart turns logins on again.

### Typed admin operations: archives, terrain and estates (handoff brief 43 stage 3)

[ADR 0037](adr/0037-typed-operations-in-the-admin-api.md), [admin-api.md](admin-api.md#content-archives-and-terrain). No database upgrade.

**What you must do**

- **Re-apply `administrator`** to the accounts that should use the new routes: `content:read`, `content:write`, `estates:read` and `estates:write` are new scopes and **no existing account gains one**. `observer` gains `content:read` and `estates:read` once it is applied again (read-only). A service token's scopes are fixed when it is made: make new ones.
- **Mount a volume at the content folder** of a region process that will load or save archives: `[AdminApi] content_directory`, `admin-content` under the data directory by default. An administrator puts an archive there
  and collects one by their own means; the API moves no file bytes and one process's folder is not another's ([containers.md](containers.md)).

**What you will notice**

- **The console's saves are written whole or not at all**: `save oar` and `terrain save` write a temporary file (`.partial-*`) next to the name and rename it when complete, so a failed save leaves the old file (it used to truncate it first),
  and `terrain save` to an extension with no format is an error (it did nothing).
- **What the atomic save does not do, that the old one did** (the console's `save oar` and `terrain save` write a temporary file next to the name and rename it over it):
  - **A symbolic link at the name is replaced, not written through**: the target file is no longer overwritten (the link becomes a file).
  - **A single-file bind mount fails** (`EBUSY`: a file mounted into a container cannot be renamed over); mount the directory instead.
  - **A directory that is not writable fails**, even where the file itself was (the temporary file is made in the directory), and so does a **pipe or device such as `/dev/stdout`** (it is replaced by a regular file, or the rename is refused).
  - **A name over about 200 characters fails** (the temporary name adds 42 and a file system refuses over 255).
  - **A crash or a kill mid-save leaves a `.partial-*` file** beside the name (the content folder removes them at start-up; the console's saves do not, and nothing cleans outside the content folder): delete them by hand.
  - **Free space for a second copy** is needed while the save runs when it replaces a large file.
- **`terrain rescale` of a flat heightmap is an error** (it divided by zero), and its maximum was wrong when the first height was the highest.
- **An archive load applies the archive's terrain and region settings with its objects**, after the whole archive has been read (the console's load applied them as it read); a load that fails while reading no longer leaves the terrain replaced.
- **The estate data layer is in `Halcyon.Framework`** (namespaces `Halcyon.Data.MySQL`, `Halcyon.Data`); the XML-RPC and database behaviour are unchanged. A running region keeps the estate it loaded until it is taken offline and brought online again:
  `PUT /v1/estates/{id}/regions/{regionId}`, `/owner` and `/managers` change the tables, and a region reads them when it loads.

### Typed admin operations: diagnostics (handoff brief 43 stage 4)

[ADR 0037](adr/0037-typed-operations-in-the-admin-api.md), [admin-api.md](admin-api.md#diagnostics). No database upgrade.

**What you must do**

- **Re-apply `administrator`** to the accounts that should set the log level: `diagnostics:write` is a new scope and **no existing account gains it**. `observer` does not hold it (it is a write); it already holds `diagnostics:read`, which now also reads
  **the process's log** and a region's owners, so an observer can read a (cleaned) log: if that is more than a role should have, make a custom template without `diagnostics:read` and apply it instead of `observer`. A service token's scopes are fixed when it is made: make new ones.

**What you will notice**

- **The log is an API route**: `GET /v1/diagnostics/log` (server-sent events; `halcyon-admin log tail`) in the simulator, the user server and the grid server, each its own process's log. It is the console appender's lines, so the level of the console appender is its level, and **every line is cleaned of what looks like a secret** (capability paths, tokens, connection strings, password hashes, emails) before it is kept or sent. A command's output is never in it.
- **`PUT /v1/diagnostics/log-level`** sets the console appender to `DEBUG`, `INFO`, `WARN` or `ERROR` (`halcyon-admin log set-level`); `ALL`, `FATAL` and `OFF` stay at the local console. The log file's level is not touched.
- **New reads**: `GET /v1/running-regions/{id}/owners`, `.../objects/{uuid}`, `.../agents/{agentId}/capabilities` (names, never paths) and, on the user server, `GET /v1/users/password-stats`; the agents list carries the region's id.
- **`show queues` has nothing to show** (its report was empty) and has no route; `show threads` was deleted; `show stats` is the metrics' (ADR 0038).
- **Audit lines are always shown**: the admin API's audit lines (`[ADMIN-API] user ...`) reach the console, `docker logs` and the log stream at **any** console level, including after `PUT /v1/diagnostics/log-level` or the console's `set log level` raised it; a level change writes its own line first (`outcome started`, then `outcome ok`). If your log shipping matches `outcome ok|refused|failed` exactly, allow `started`.
- **No session id or circuit code is logged** any more (the duplicate and failed `UseCircuitCode` warnings, the agent/session mismatch warnings, the circuit code in the incoming-agent lines): a mismatch names the agent only. A log alert that matched on those texts needs the new wording.
- **`GET /v1/users/password-stats`** is a rate-limited read with a 5-second cache; **`running-regions/{id}/owners`** names at most 100 owners per request (the rest show `(name not looked up)`; narrow with `minPrims`).
- **What `observer` sees** is stated in [admin-api.md](admin-api.md#diagnostics): the cleaned log (administrators' login addresses, user ids, token ids), resident names and the position of any part, attachments included. The template is unchanged; a role that should not have it is a custom template without `diagnostics:read`.

### Items embedded in notecards (core upgrade 14)

Handoff brief 48, [ADR inventory/0004](inventory/adr/0004-notecard-embedded-items.md), [inventory/notecards.md](inventory/notecards.md).

**What you must do: run `hc-database --upgrade --type core` first.** The upgrade adds two tables, `notecard_checked` and `notecard_embedded`, to the inventory
database (the core database, unless `[Inventory] inventory_connection_string` names another). **A region whose database lacks core upgrade 14 refuses to save a
notecard and to copy an item out of one**, and logs the database's error; nothing else about the region changes. The upgrade adds tables only: it changes no
existing table, column or row, the website toolkit does not know the new tables, and it is safe to run twice.

**What residents will notice**

- **A copy out of a notecard has the permissions of a give**, not full permissions with export: the next owner's masks, never export (the one who saved the notecard
  keeps their own masks, still without export). Copies made before the upgrade are left as they are.
- **An item embedded in a notecard that its saver did not hold, or held without the right to copy, modify and transfer it, stays in the notecard's text but cannot be
  copied out.** A save is never refused for it.
- **A notecard saved before the upgrade** is checked once, on the first copy of one of its items, against the notecard item's creator (the library, for a library
  notecard). If the creator does not hold the item it is **refused**: the resident sees "That item is not available from this notecard." There is no exception for
  any item type. An item that passes is recorded and stays copyable even after its creator deletes the original; a refusal is remembered for five minutes per notecard, so a creator who comes
  to hold the item has it bridged within five minutes. Nothing is scanned or rewritten in advance.
- **A notecard too large to save is refused** with "That notecard is too large to save." The limits are yours to set (below).
- A viewer that uses the capabilities (the Linden viewer, and Firestorm when it chooses to) now saves a notecard in an object through
  `UpdateNotecardTaskInventory`, which the region offers from this release. Notecards in objects keep their text through a relog either way.

**Settings** (the `[Inventory]` section of the region's configuration; both are optional): `notecard_max_bytes` (default 262144, from 71680 to 16777216) and
`notecard_max_embedded_items` (default 256, from 0 to 4096). A value out of bounds is not used and the region logs one warning. See
[configuration.md](configuration.md).

**For the website toolkit's author** (to send on): nothing it reads changes; it may ignore the two new tables.
- **(d) The faces between linked prims count as exposed (review finding F2).** Item 3 says the hulls' faces are "merged per linkset", which a reader takes as leaving out the faces where two linked prims touch. They are not left out: every part's faces are collected, and a face between two linked prims whose normal points along the motion takes full pressure. In a weightless scene at 30 m/s for 2 s with equal mass (200 kg) and equal frontal area (1 m^2), a single 2 x 1 x 1 m box loses 5.44 m/s and two linked 1 m cubes in a row lose 9.09 m/s, 1.67 times as much (12 faces against 6); a rod or arrow built of N prims in a row has about N times the pressure drag along its axis. The sleep rule's largest face `A_max` sums the same faces, so a linkset also wakes in less wind than it should. The same holds between the hulls of one decomposed concave shape. **This is a known limit of the air model, close enough for fun (decision 11), and is not changed:** a merge that dropped coincident opposed faces would be the fix, and no code change is made here.

### Loading an archive: an OpenSim object keeps its text colour, a load says what it left out, and an object that repeats a part id is read (handoff brief 89)

[row 98](compatibility.md). Nothing to run, no database upgrade, no setting. Three loose ends of loading an archive, found by loading real OpenSim and Halcyon 0.9 archives; nothing stored changes shape.

- **An OpenSim object keeps its hover text colour.** An archive made by OpenSim writes the colour of a part's floating text as `Color` (`R`, `G`, `B`, `A`); Halcyon read only the element it writes itself, `XmlColorType`, so every floating text of an OpenSim object came in black. `Color` is read when the part has no `XmlColorType`; Halcyon's own archives are read as before and a save writes Halcyon's form only. A `Color` that is not four whole numbers from 0 to 255 is ignored and the object is still read.
- **`load oar` and `archives:load` say what they left out.** A load has always left out an object whose contents hold an item without the copy permission (a no-copy note, a no-copy script) unless it reassigns owners; this is OpenSim's rule, and it is kept on purpose, because it stops one person's archive from duplicating no-copy objects. The log used to call those objects `Ignored n scene objects that already existed in the scene`. It now writes each kind apart: `Restored n scene objects to the scene`, then, only when there are some, the warning `Left out n scene objects because their contents hold an item without the copy permission. To load them too, load the archive with --allow-reassign (the admin API's allowReassign); that can duplicate a no-copy object when the archive is not your own.` (the ids of those objects in the archive are in a debug line; names and positions are never printed) and `Ignored n scene objects that already existed in the scene`, which is true now. To load the left-out objects use the option the load already has: `load oar --allow-reassign <file>` at the console, `"allowReassign": true` in the body of `archives:load` (`halcyon-admin archive load ... --allow-reassign`), and read its warning: it can duplicate a no-copy object when the archive is not your own. The job result of `archives:load` gains `objectsSkippedNoCopy` and `objectsAlreadyExisted` next to the fields it had.
- **An object asset that repeats a part's id is read.** An object in a prim's contents (or in an inventory item, or a coalesced one) in which one part's id appeared twice could not be read at all: it could not be rezzed from the contents and a save of the region gathered nothing from it (15 of 840 object assets in one real archive). The first part of an id is kept now and the later one dropped, and the log says so once for the asset, with its id and the number dropped: `Object asset <asset id> repeats a part's id: the first part of each id is kept and n later part(s) was/were dropped.` Nothing is rewritten in advance; the asset in the store is as it was, and what is saved from the object holds no repeat.
