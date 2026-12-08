# Creating the databases: `hc-database`

A Halcyon grid keeps its data in MySQL, in two kinds of database:

| Type | What is in it | Who connects |
| --- | --- | --- |
| `core` | users, inventory, the grid's region list, the economy | the grid servers, and every simulator (`core_connection_string`, `estate_connection_string`) |
| `rdb` | what a region stores: prims, terrain, parcels, region settings | the simulator that runs the region (`storage_connection_string`) |

`hc-database` creates them from the schema dumps in [`database/`](../database/), which are embedded in the
tool, so it needs nothing beside itself. It is a .NET console tool built from
[`tools/Halcyon.Database`](../tools/Halcyon.Database/): `hc-database.exe` on Windows and `hc-database` on Linux,
in the release archives (`win-x64` and `linux-x64`, self-contained: no .NET needs to be installed). The command line is the one the Windows-only `hc-database.exe` of 0.9.x took.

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

(Linux runs the tool directly; `mono` is not needed.)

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
| `--upgrade-existing` | With `--init --if-empty`: when the schema already has tables, upgrade it (as `--upgrade` does) instead of leaving it as it is. Only for the Compose test grids' `db-init` step, so that a grid started on an older volume upgrades itself; a real grid upgrades its databases by hand, in the order of [upgrading](upgrading.md). |
| `-?`, `--help` | The list above. |

Every spelling `hc-database.exe` accepts works: `--host=db`, `--host:db`, `--host db`, `-h db`, `-hdb`, `-host db`
and `/host:db`. An option that is not in the table is an error, so a mistyped
`--passwrod` does not connect with no password. The exit code is 0 for success and 1 for anything else, with the reason
on standard error: `Unable to connect to the database: ...`, `Unable to create database schema: ...`,
`Unable to load CORE schema: ...`, `Unknown database type: ...`.

Two behaviours to know:

- **It only initializes an empty database.** The dumps drop some tables before creating them and fail on others
  that exist, so loading one into a database in use would destroy part of it and then stop. If the schema already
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
| `core` 2, `offline-bucket-text` | `offlines.binaryBucket` from `varchar(45)` (or the `varchar(80)` of the website toolkit's own schema, or a hand-made `varchar(128)`) to `text NOT NULL`: an offline message's bucket is base64 text, and a group notice's is 56 characters or more, so a longer one is refused (strict mode) or cut (otherwise). Changes no row and no other column; `osgroupnotice.BinaryBucket` is already `text`. |
| `core` 3, `bot-outfit-attachment-source` | `botattachments.source tinyint NOT NULL DEFAULT 0` (0: the object is an item of the owner's inventory; 1: it is rezzed from the stored asset, because it was added from a prim's inventory by `botOutfitAdd`) and `botattachments.name varchar(255) NOT NULL DEFAULT ''` (the item's name, which `botOutfitRemove` matches). Both have defaults, so no existing row changes meaning. |
| `core` 4, `adminapi-pending-revocations` | A new table, `adminapi_pending_revocations` (`userId`, `notBefore`, `recorded`): admin API token revocations that could not reach the token store when a permission changed, kept until the store answers, so a restart does not lose them ([admin-api.md](admin-api.md)). Nothing existing is touched; a grid that does not host the admin API never writes to it. A grid that does host it should run this upgrade: without the table the process still starts, but a revocation the token store cannot take is then kept in memory only (a restart loses it) and the log says so. |
| `core` 5, `utf8mb4-resident-text` | 39 columns in 20 tables that hold a resident's text change from `utf8` (three bytes a character) to `utf8mb4` with the collation `utf8mb4_unicode_520_ci`: inventory item and folder names and descriptions, group, role and notice text, offline messages, profile text, notes, picks, classifieds, events, mute names, bot outfit names, payment descriptions, estate and telehub names, object e-mail, and the two tables an external search feed fills. Types, lengths, nullability and defaults are kept (each statement restates the column's own type from `information_schema`), no value changes, and names of accounts and regions, UUIDs, hashes, URLs and keys do not change. One `ALTER TABLE` per table, so the table is copied once at most. See [Character sets](#character-sets). |
| `core` 6, `offline-messages` | The offline message service's columns on `offlines` and its rate counter ([docs/offline-messages/api.md](offline-messages/api.md), [ADR offline-messages/0001](offline-messages/adr/0001-offline-messages-service-and-storage.md)): `offlines.id bigint unsigned AUTO_INCREMENT` as the **primary key** (the table had none), added after the last column, so nothing the website toolkit's page reads by position moves; `expiresAt int unsigned NULL` (with an index), `claimId char(36) NULL`, `claimUntil int unsigned NULL` and `attempts tinyint unsigned NOT NULL DEFAULT 0`; `fromAgentName` from `varchar(36)` to `varchar(64)` (the statement restates `utf8mb4` and `utf8mb4_unicode_520_ci`: a bare `MODIFY` would put it back to three bytes); and a new table `offlinesenderrate (fromAgentId, hourBucket, attempts)`. The new text columns and the table are `utf8mb4` / `utf8mb4_unicode_520_ci` from the start. No existing row is read, rewritten or removed; the table is rebuilt once (writes wait for seconds). The toolkit's page names its fifteen columns in every statement and goes on working; rows it wrote have a null `expiresAt`. |
| `core` 7, `adminapi-access-by-granted-scopes` | Three new tables, all `utf8mb4` / `utf8mb4_unicode_520_ci` from the start ([ADR 0036](adr/0036-admin-api-access-by-granted-scopes.md)): `adminapi_account_scopes (userId, scope, granted, grantedBy, via)`, the scopes each account was granted for the admin API (primary key `userId, scope`; `via` is the role template that granted it and is informational only; `grantedBy` is the nil UUID for the upgrade and for `hc-database`); `adminapi_role_templates (name, description, created, updated)` and `adminapi_role_template_scopes (template, scope)`, the custom role templates (the two built-in ones are in the code). **The script also grants data**: every scope that exists at this release, `auth:login` and (this once) `console:execute` and `console:read` included, to every account with `godLevel >= 250`, `via = 'administrator'`, so an existing grid's administrators keep their API access. An account in a lower band that an operator let in gets nothing (apply `observer` with `hc-database --access-apply`). No existing table, column or row is changed; safe to run twice (`INSERT IGNORE` on the primary key). |
| `core` 8, `region-definitions` | One new table, `region_definitions`, `utf8mb4` / `utf8mb4_unicode_520_ci` from the start: what a region process needs to start a region (`id` the region's UUID, `name` at most 32 characters, `locX`/`locY`, `internalAddress`/`internalPort` (UDP), `externalHost`, `httpPort` (the process's `http_listener_port`: it names the process the definition belongs to), `ownerId`, the prim limits and the other attributes of the toolkit's region XML, `enabled`, `created`, `updated`). Unique keys on the name, on the location pair and on (`externalHost`, `internalPort`). Served by the admin API's `/v1/regions` routes and read by `region_info_source = "adminapi"` ([admin-api.md](admin-api.md#region-definitions-through-the-api)). No existing table, column or row is changed and none is written; safe to run twice. |
| `core` 9, `im-links` | One new table, `im_links`, `utf8mb4` / `utf8mb4_unicode_520_ci` from the start: the instant-message bridge's identity links ([in-world-messaging.md](in-world-messaging.md), [ADR messaging/0001](messaging/adr/0001-instant-messages-through-an-xmpp-server-and-a-halcyon-bridge.md)). `avatarId` (primary key: one row per avatar), `account` (the local part of the phone account's address, lowercase, unique), `state` (0 pending, 1 active, 2 revoked), `createdAt`, `activatedAt`, `lastUsedAt` and `inviteExpiresAt` (seconds from the database's clock). The bridge never stores a message body; the website toolkit does not know the table. No existing table, column or row is changed and none is written; safe to run twice. |
| `core` 10, `im-account-state` | One new **view**, `im_account_state` (`UUID`, `username`, `lastname`, `blocked`): the instant-message bridge's view of an account, so its database account needs no grant on `users` (and so none on password hashes, salts or email addresses). `blocked` is 1 exactly when `PasswordVerifier.IsBlocked` says so (the toolkit's `NoPass` marker in `passwordHash`, or a non-empty `passwordSalt` equal to `email`), compared byte for byte, as the code compares; `ImAccountStateViewTests` runs the verifier and the view over a table of rows and fails when they differ, so a change to the rule is a change to the view. `SQL SECURITY DEFINER`: it reads `users` as the account that ran the upgrade. No table, column or row is changed or written; safe to run twice (`CREATE OR REPLACE`). |
| `core` 11, `agent-ip-width` | `agents.agentIP` and `LoginHistory.session_ip` (the same address, written into the login history) from `varchar(16)` to `varchar(45)` (each statement restates the column's own `utf8mb3` collation, which an identifier column keeps: `utf8mb3_general_ci` and `utf8mb3_unicode_ci`): the user server stores the client's address, read from `X-Forwarded-For` behind a load balancer ([security.md](security.md#the-callers-address-and-a-load-balancer)), and an IPv6 address is up to 39 characters (45 with the dotted form of a mapped one). Without it a strict `sql_mode` fails the login's insert and an empty one cuts the address to 16 characters. A widening: no row is read or changed; the website toolkit's reads and writes of the column are unchanged. Safe to run twice. |
| `core` 12, `im-friend-presence` | One new **view**, `im_friend_presence` (`ownerId`, `friendId`, `username`, `lastname`, `online`): the instant-message bridge's view of who a resident may see online, so its database account needs no grant on `agents` (session ids, secure session ids, addresses) or `userfriends` (the whole friend graph). A row is a friendship that **both directions** of `userfriends` hold (the friends query of the user data layer joins a row to its opposite row; a one-sided row is an offer that was never completed). `online` is 1 only when the friend is logged in (`agents.agentOnline`) **and** has granted the resident the right to see them online (`FriendRights.CanSeeOnline`, bit 1 of the friend's `friendPerms` towards the resident, the test the messaging server and the friends module make), so the view cannot tell a phone what the viewer would not show. `ImFriendPresenceViewTests` holds the view to those rules and shows that an account with only `SELECT` on it reads it and is refused `agents` and `userfriends`. `SQL SECURITY DEFINER`. No table, column or row is changed or written; safe to run twice (`CREATE OR REPLACE`). |
| `core` 13, `grid-settings` | One new table, `gridsettings` (`name` varchar(64) primary key, `value` text, `updated` int unsigned: seconds from the database's clock), `utf8mb4` / `utf8mb4_unicode_520_ci` from the start: the settings an operator changes while the grid runs, read by every copy of the user server. Five rows: `login_level` (the minimum god level to log in to a viewer, a whole number from 0), `login_motd` (the message of the day, up to 2048 characters), `registration_enabled` (`true` or `false`: whether regions may register with the grid server, read at each simulator login request), `default_regions` and `default_logins` (one `Region/x/y/z` per line); written by the user server's and grid server's consoles and by the admin API's `PUT /v1/grid/...` routes, read by every login through a cache of 5 seconds (`[UserServer] login_settings_cache_seconds`). **No row means the value in the user server's configuration**, so the script writes none and an upgrade never reopens a grid that was closed; a row of 0 means open whatever the configuration says. It is in MySQL and not in the shared store so that a closed grid stays closed when the store restarts empty. The website toolkit does not know the table; no existing table, column or row is changed; safe to run twice. A user server whose database has not had this upgrade logs one error a minute that says to run `hc-database --upgrade --type core` and uses its configuration. |
| `core` 14, `notecard-embedded-items` | Two new tables, `notecard_checked` and `notecard_embedded`, `utf8mb4` / `utf8mb4_unicode_520_ci` from the start: the record of the items embedded in notecards ([inventory/notecards.md](inventory/notecards.md), [ADR inventory/0004](inventory/adr/0004-notecard-embedded-items.md)). A notecard is text a viewer wrote, so the region does not copy an item out of its bytes: when a notecard is saved it checks each embedded item against the inventory of the one who saved it and writes what it stands behind, keyed by the notecard's asset; a copy reads that record. `notecard_checked` (`notecard_asset` primary key, `saver_id`, `checked_at`, `embedded_count`, `accepted_count`): the asset was checked when it was saved, even if nothing in it was accepted; its absence means a notecard saved before this upgrade, whose first copy is checked once against the notecard item's creator (`source` 2). `notecard_embedded` (primary key `notecard_asset`, `item_id`): the item as the saver's inventory held it (asset, types, flags, name, description, creator, the three masks), `source` 1 (accepted at save) or 2 (bridged), `created`. The rows are written once and never updated or deleted. The tables must be in the inventory database (`[Inventory] inventory_connection_string`, the core database unless it was set otherwise). The website toolkit does not know them; no existing table, column or row is changed and none is written; safe to run twice. A region whose database has not had this upgrade refuses to save a notecard and to copy an item out of one, and says to run `hc-database --upgrade --type core`. |
| `core` 15, `remove-console-scopes` | **Deletes rows, changes no table.** There is no remote console ([there is no remote console](admin-api.md#there-is-no-remote-console), ADR 0019 Amendment 2, ADR 0037 decision 14), so its two scopes, `console:execute` and `console:read`: this deletes every row of `adminapi_account_scopes` and of `adminapi_role_template_scopes` that names either (core upgrade 7 had granted both to every account of god level 250 or more, once). Nothing else is touched: no table, no column, no other grant and no other template. It cannot revoke a token (tokens are in the shared store): a token that still names one of them works for the scopes it has left and is read back without it, with one log line per name, and a template or grant row that is there anyway is ignored the same way (the process names it once). Safe to run twice. The two-statement script is frozen with the dump (`VALUES ('core', 15, 'remove-console-scopes'`); upgrade 7's own text still grants the two scopes, because it ran on databases that have it. |
| `core` 16, `display-names` | One new table, `display_names` (`agent_id` char(36) primary key, `display_name` varchar(64), `changed_at` and `next_change_at` int unsigned: seconds from the database's clock), `utf8mb4` / `utf8mb4_unicode_520_ci` from the start: the display name an account set ([display-names.md](display-names.md)). One row per account that ever changed its name; an empty `display_name` is a reset (the row stays so that the wait does); `next_change_at` is the earliest next change, and `4294967295` blocks the account's changes. The `users` row is not changed. Written and read by the regions (`DisplayNamesModule`, one conditional statement per write, so any number of regions may race); an operator resets or blocks with SQL (there is no admin route). The website toolkit does not know the table; no existing table, column or row is changed and none is written; safe to run twice. A region whose database has not had this upgrade answers `500` to the display name capabilities and logs it; run `hc-database --upgrade --type core`. |
| `core` 17, `friend-offers` | One new table, `friend_offers` (`to_agent_id` and `from_agent_id` char(36), primary key together, `offered_at` int unsigned: seconds from the database's clock), `utf8mb4` / `utf8mb4_unicode_520_ci` from the start: the friendship offers that wait for an answer ([invitations.md](invitations.md)). A friendship needs an offer on record: an offer is written when it is made (a repeat renews it), and an accept or a decline deletes the row in the statement that checks it, so an offer is answered once, by the account it was made to, whichever region it is made or answered in. An offer older than `[Friends] OfferTtlDays` (30) is not one, and a recipient holds at most `[Friends] MaxOffersPerAgent` (200): the oldest goes. The website toolkit does not know the table; no existing table, column or row is changed and none is written; safe to run twice. A region whose database has not had this upgrade logs it once when it loads and refuses friendship offers and their answers; run `hc-database --upgrade --type core`. |
| `core` 18, `group-bans` | One new table, `group_bans` (`group_id` and `agent_id` char(36), primary key together, `banned_at` int unsigned: seconds from the database's clock, `banned_by` char(36)), `utf8mb4` / `utf8mb4_unicode_520_ci` from the start: the accounts a group has banned ([groups.md](groups.md#the-ban-list)). A ban keeps an account from joining the group, by an invitation or by open enrollment; it does not remove a member. A group holds at most 500 (the viewer's limit); a ban is added in one conditional statement. Written and read by the regions (`GroupAPIv1`, `GroupBanStore`). The website toolkit does not know the table; no existing table, column or row is changed and none is written; safe to run twice. A region whose database has not had this upgrade does not offer `GroupAPIv1` and bans nobody (and says so once when it loads); run `hc-database --upgrade --type core`. |
| `core` 19, `utf8mb4-names` | The names a person reads move to `utf8mb4` with `utf8mb4_unicode_520_ci` ([unicode.md](unicode.md)): `users.username` and `users.lastname` (the account's first and last name; the unique key `usernames` stays, 256 bytes at four bytes a character), `regions.regionName` (the grid server's region name; its index is 128 bytes) and `simname` of `classifieds`, `events` and `userpicks` (the region a classified, an event and a pick were made at, 255 characters, not indexed). Each column keeps its type, length, nullability and default; no value changes (a latin1 column of a database that descends from the website toolkit's schema is re-encoded). The collation changes from `utf8mb3_general_ci`: for the ASCII letters and digits of an account name the two compare alike (case blind, trailing spaces ignored), and for other text the new one folds more (an accent is ignored, and canonically equal spellings are one: a decomposed login finds the account stored composed). `users` and `regions` are copied by MySQL (reads continue, writes wait): run it with the grid stopped and a backup taken, as for core 5. Two names that become equal under the new collation stop the ALTER with `Duplicate entry` and leave that table as it was. The website toolkit's schema contract lists a column's type (`varchar(32)`), which does not change. The two views `im_account_state` and `im_friend_presence` show the new character set through `users`. MySQL 8.4 only, the same guard as core 5. |
| `core` 20, `name-skeletons` | Two new tables, `utf8mb4` / `utf8mb4_unicode_520_ci` from the start ([unicode.md](unicode.md#look-alike-names)): `name_skeletons` (`name_set` 1 accounts or 2 groups, `skeleton_hash` char(64) the SHA-256 of a confusable skeleton, `owner_id` char(36), `recorded`; primary key `(name_set, skeleton_hash)`, the race backstop of the look-alike uniqueness check: no name is stored in it) and `reserved_name_patterns` (`id`, `pattern` varchar(64) with a unique key, `created`, `created_by`; seeded with `*halcyon*`, `*linden*`, `admin`, `administrator`, `staff`, `operator`, `moderator`, `system` and `support`; the operator edits it with `halcyon-admin names reserved-list`, `reserved-add` and `reserved-remove`). Written and read by the user server, the regions (group names) and `halcyon-admin names`. The website toolkit does not know them and `users` gets no column; no existing table, column or row is changed; safe to run twice. Existing accounts and groups are put in `name_skeletons` by the user server at start-up and by `halcyon-admin names backfill` (an existing conflict is reported, never changed). A database that has not had this upgrade refuses to create an account or a group (the policy cannot check): run `hc-database --upgrade --type core`, or set `[NamePolicy] Confusables = off`. |
| `core` 21, `reserved-first-name-patterns` | **Two parts.** Part 1 is data only ([unicode.md](unicode.md#the-reserved-name-patterns)): seven rows in `reserved_name_patterns`, `admin.*`, `administrator.*`, `staff.*`, `operator.*`, `moderator.*`, `system.*` and `support.*`, so that a **first name** that is a staff word is reserved whatever the last name (patterns are matched against the user name `first.last`, so the whole-name seeds of core 20 stop the single-name "Admin" and not "Admin Smith"). `INSERT IGNORE` against the unique key, so it is safe to run twice (a second manual run puts back a seeded row an operator removed). Part 1 creates and changes no table or column and reads and changes no existing row; the whole-name seeds stay. `*linden*` (core 20) also refuses the real surname Linden, and a short `[GridInfo] gridname` is reserved as `*name*` and refuses every name that contains it: [unicode.md](unicode.md#the-reserved-name-patterns). **Part 2, the economy tables**, **rebuilds `economy_transaction`** (`id` and `timeOccurred` from `int` to `bigint`, one guarded `ALTER`: MySQL copies the table, writes wait, reads do not, so it takes as long as the table is large; run with the grid stopped, as for every script of 10.0's own upgrade), **replaces the trigger `upd_total_on_new_trans`** (`DROP TRIGGER IF EXISTS`, then `INSERT INTO economy_totals ... ON DUPLICATE KEY UPDATE total = total + NEW.transactionAmount`: a credit makes the account's row or adds to it, so two first credits at once both count) and **back-fills `economy_totals`** (`INSERT IGNORE ... SELECT destAvatarID, SUM(transactionAmount) ... GROUP BY destAvatarID`: an account with transactions and no row gets one; a row that exists is never touched). `hc-database --upgrade` then prints, after applying 21, the accounts whose cached total differs from the sum of their transactions (`Economy check: ...`) and changes none of them: the operator decides which number is right. Safe to run again (the `ALTER` is looked up first, the trigger is dropped if it exists, the back-fill is `INSERT IGNORE`). |
| `rdb` 1, `utf8mb4-resident-text` | The same for a region database: 10 columns in 4 tables (`prims` name, hover text, description, sit and touch names; `primitems` name and description; `land` name and description; `regionenvironment.llsd_text`). Run it on **every** region database with `--upgrade --type rdb --schema NAME`. |
| `rdb` 2, `extended-environment` | Two new tables, `region_environment` and `parcel_environment`, `utf8mb4` / `utf8mb4_unicode_520_ci` from the start: the extended (EEP) environments a viewer sets through the `ExtEnvironment` capability (handoff brief 16, [environment.md](environment.md)). `region_environment` has one row per region (`region_id`, `env_version`, `day_cycle` (the day cycle's settings LLSD as notation, at most 512 KiB, validated before it is stored; null means the shipped default), `day_asset_id`, `day_name`, `day_length`, `day_offset` (seconds), `track_alt1` to `track_alt3` (where the sky tracks change), `flags`, `allow_parcel_override`, `source` (1 a viewer set it, 2 converted once from the legacy Windlight row), `updated`); `parcel_environment` one row per parcel that ever had an environment (`parcel_id` is `land.UUID`; null `day_cycle` means none of its own and the row keeps the version rising; deleted with its parcel). `day_name` and `day_cycle` hold text a resident wrote, so both are `utf8mb4`. The legacy `regionenvironment` table is not changed (the conversion reads it, once, when a region starts without a row). No row is written; safe to run twice. A region whose database has not had it answers `ExtEnvironment` with an error and says to run `hc-database --upgrade --type rdb`. |
| `rdb` 3, `script-environment-overrides` | One nullable column, `script_overrides` (`mediumtext`, `utf8mb4` / `utf8mb4_unicode_520_ci`, last in the table), on each of `region_environment` and `parcel_environment`: what scripts set with `llSetEnvironment`, layered on the day cycle when it is shown (handoff brief 16, [environment.md](environment.md#llsetenvironment)). LLSD notation of the sky and water keys by slot, at most a few kilobytes, checked again when it is read; null means none, and a change a person makes to the environment sets it null. Every existing row keeps its meaning and none is read, rewritten or removed; a database made from the dump has the columns already, and the script looks each one up in `information_schema` first, so it is safe to run twice. A region on a database without it logs the error of upgrade 2 and answers `ExtEnvironment` with an error. |
| `rdb` 4, `terrain-pbr-materials` | One new table, `region_terrain_materials`, `utf8mb4` / `utf8mb4_unicode_520_ci` from the start: a region's four terrain PBR materials and their overrides (handoff brief 61, [ADR 0043](adr/0043-terrain-pbr.md), [pbr-materials.md](pbr-materials.md#terrain)). One row per region that ever had a material set or an override (`region_id`; `material_1` to `material_4`, the four material ids, the null id meaning none, and a row with any null id is read as no material set; `overrides`, a `blob`, a protobuf list of the override record of a face with the slot as its face, null meaning none; `updated`, seconds). No row means textures, as before: the legacy terrain columns of `regionsettings` are not touched and are never overwritten by a material id, so the website toolkit's tables, an older region binary and an older archive read what they always read. It also adds one nullable column, `LinksetData` (`mediumblob`, last in `prims`), for linkset data ([ADR scripting/0003](scripting/adr/0003-linkset-data.md), handoff brief 105 batch S2-1): the encoded store of a linkset, on the row of the linkset's root prim only (the row whose `UUID` equals its `SceneGroupID`) and `NULL` on every other row; `NULL` means an empty store. Every 10.0 region upgrade is unreleased, so the column is in this script in place and has no step of its own; the script looks the column up in `information_schema` first. It also adds two more nullable columns last in `prims` for the rez origin ([ADR scripting/0004](scripting/adr/0004-rez-origin.md), handoff brief 105 batch S1-4): `RezzerKey` (`binary(16)`: the key of the object or avatar that rezzed the object) and `StartString` (`varbinary(1024)`: the UTF-8 bytes of the string it was rezzed with), each on the root's row only, `NULL` meaning none, bytes and not text (so no collation applies and neither is a row of the text-column table), each looked up first the same way; a value that fails a check is dropped alone. A region reads the column from the root's row only, checks every byte and drops a value that fails a check (the object loads with an empty store, one log line, no text of the store). No row is written; safe to run twice. **Run it on every region database**: a region whose database has not had it logs one error that says to run `hc-database --upgrade --type rdb`, serves no `ModifyRegion` capability and announces neither terrain PBR key; everything else is as before. |
| `rdb` 5, `primitem-acquired` | **The first script of a minor (10.1): it only adds, and runs while the grid does.** One new column, the last of `primitems`: `acquiredDate`, `bigint NULL` with no default, added with `ALGORITHM=INSTANT` after a look in `information_schema` (so it is safe to run twice, and a database made from the base dump already has it). It is the time an item came to the prim that holds it, in seconds since 1970 UTC, for `llGetInventoryAcquireTime` ([ADR scripting/0005](scripting/adr/0005-inventory-acquire-time.md), handoff brief 123 item B1b); it is named and typed as its neighbour `creationDate` is. **NULL means no time was recorded** (an item stored before 10.1, or last saved by a region of 10.0.x): no value is written by the script, no load fills one in, and a script that asks gets an empty string. `primitems` is written by an upsert that names its columns (`INSERT ... ON DUPLICATE KEY UPDATE` in `BulkStoreObjectInventories`; the only other writes are two `DELETE`s, `CleanObjectInventories` and `RemoveItems`, and there is no `REPLACE INTO`), so under ADR 0047 point 2 the table may gain a nullable column: **a region of 10.0.x names the twenty old columns only and leaves this one as it was**, and an item it adds has NULL. The value is written with the row, removed with the row (with the item, the prim and the object), and read with it when the region loads; nothing is swept. The column holds a number, so it has no collation and no entry in the text-column audit. A region of 10.0.x ignores the column, so it is safe to upgrade the database first and to put 10.0.x regions back on it. |

A change to a table is therefore three things in one commit: the base dump, a new numbered script, and a row in this table.
Run it with an account that may `ALTER` tables (the administrative one, not the limited one that runs Halcyon).

### Table names and letter case

A dump made on a Windows MySQL server can carry lower-case table names (`loginhistory` for the base schema's `LoginHistory`). A Linux server compares table names
case-sensitively when `lower_case_table_names` is 0 (its default on Linux), so to it those are other tables, and
a script that names `LoginHistory` would fail. `--upgrade` therefore checks first, for the types it was asked to upgrade: a table of the base schema that is absent under its
exact name and present under a name that differs **only in letter case** stops the run **before any script is applied**, and the message names each one and prints the one statement that fixes
them:

```text
The database 'halcyon' holds 2 tables of the base schema under a name that differs from the base schema's only in letter case:
    found 'loginhistory', expected 'LoginHistory'
    found 'rdbhosts', expected 'RdbHosts'
This server compares table names case-sensitively when lower_case_table_names is 0, and its value is 0: ...
Nothing was changed, and hc-database does not rename tables. After a backup, rename them yourself with this one statement, then run the upgrade again:
    RENAME TABLE `halcyon`.`loginhistory` TO `halcyon`.`LoginHistory`, `halcyon`.`rdbhosts` TO `halcyon`.`RdbHosts`;
```

Run the statement with an account that may `ALTER` tables, then run `--upgrade` again. The tool never renames anything itself. The other way out is a server whose data directory was
initialised with `lower_case_table_names=1` (MySQL fixes the setting when the data directory is created, so it cannot be changed on an existing server). A server whose setting is 1 or 2
compares names without regard to case and the check does not apply. A table that is present under both spellings is left alone (the exact one is the one the scripts find), and a
table that is missing under every spelling gets the "not made from the dump" hint of a failed script, which adds a sentence naming the twin if there is one.
The guide to upgrading from 0.9.45 has the same steps ([guides/upgrade-from-0.9.45.md](guides/upgrade-from-0.9.45.md)).

### What a minor's script may do

A script runs on a live grid from 10.1 on (an upgrade of the databases is the first step of a rolling upgrade: [ADR 0047](adr/0047-rolling-upgrades-within-a-major.md), [upgrading.md](upgrading.md#what-a-version-number-promises)),
so a **minor's script only adds**. A **major's** script (a change to what exists) runs with the grid stopped. [`database/upgrades/majors.toml`](../database/upgrades/majors.toml) records, for each major, the highest script of each series that belongs to that
major's own upgrade (`[10]`, `core = 21`, `rdb = 4`: every script of 10.0's own, `core` 1 to 21 and `rdb` 1 to 4; `rdb` 5 is the first script of a minor, 10.1's, and sits above the line); until a major's freeze every new script belongs to it and its commit raises the line, and the freeze fixes it. **Every script numbered above
the newest major's line is a minor's** and `tests/Halcyon.Database.Tests` (`AdditiveUpgradeRulesTests`) fails the build unless each statement of it is one of these (a list of what is allowed, so a form nobody thought of fails too):

- a **new table**: `CREATE TABLE IF NOT EXISTS`, `utf8mb4` ([AGENTS.md](../AGENTS.md) rule 5), a name no earlier script or dump created, no foreign key;
- a **column that is nullable or has a default, last in the table** (no `AFTER`, no `FIRST`, not `AUTO_INCREMENT`, no key), with **`ALGORITHM=INSTANT`** written in the statement so that MySQL 8.4 refuses it instead of copying the table;
- a **non-unique index**, with **`ALGORITHM=INPLACE, LOCK=NONE`** written in the statement for the same reason (never in one `ALTER` with a column);
- a **new view** (`CREATE OR REPLACE VIEW` of a name no earlier script created);
- **new rows** with `INSERT IGNORE` (seed data, as core 20's reserved names);
- every `ALTER` guarded by a lookup in `information_schema` and run through `SET @halcyon_sql := IF(@halcyon_exists = 0, '<the whole statement>', 'DO 0')`, `PREPARE`, `EXECUTE`, as every script is written (so it is safe to run twice), the statement a string literal and never built with `CONCAT`.

A minor's script **may not**: drop, rename or change the type, length, character set, collation, nullability or default of anything that exists; rebuild a table (`ENGINE=`, `ROW_FORMAT=`, `FORCE`, `OPTIMIZE`, a primary key, `CONVERT TO`); add a unique key, a foreign key or a trigger to an existing table (an
older writer's statement would start to fail); replace an existing view; update or delete existing rows (a backfill is done by the code, as the user server fills `name_skeletons` after core 20). Where the code writes whole rows (`REPLACE INTO`, or an `INSERT` with no column list) a new
attribute goes in a table of its own, keyed by the same id, until the writer names its columns. A drop happens in the next major, once the minors between have stopped reading the column.

A script of the **next major** says so on its first line, `-- halcyon-upgrade: major 11`, and is exempt. The test accepts the marker only when 11 is the product major of the build (`VersionInfo.MajorInterfaceVersion`) and is above the newest major in `majors.toml`, so a destructive script cannot
land in 10.x by being marked. The rules are also run over the scripts at or below the line (`core` 1 to 21, `rdb` 1 to 4; `rdb` 5 is above the line and is checked as a minor's), which must be rejected where they were a major's: core 2, 5, 6, 11, 15, 19 and 21 and rdb 1 (a `MODIFY`, a primary key, a `DELETE`; core 21 since its economy part, which rebuilds a table and replaces a trigger); core 1, 3 and 4 and rdb 3 are rejected too, for a lesser reason (they
only ever added, but they predate the rule that a column states `ALGORITHM=INSTANT`, that DDL is not built with `CONCAT`, and that a new table is `utf8mb4`).

**`hc-database` sets `lock_wait_timeout` to 10 seconds for its own session** (`SchemaUpgrader.LockWaitTimeoutSeconds`), so an `ALTER` that cannot take its metadata lock (a long transaction has the table open) fails after 10 seconds instead of queueing every statement of the grid behind it; MySQL's own
default is a year. The failure says so, the script is not recorded, and running the upgrade again is safe. Ten seconds is longer than any ordinary transaction of Halcyon's (milliseconds) and shorter than a viewer's request. It is not guarded against two runs at once ([scaling.md](scaling.md)).

### The schema gate: a process does not start on a database it was not built for

**Every process that opens a database reads `schema_version` once at start-up, before it listens and before any region loads** (the simulator as the first step of its start-up, the user, grid and messaging servers, the inventory service, the offline message service, the grid pages and the
instant-message bridge): the core series through the connections it uses for core tables (the core, inventory and estate connections of a region; the one connection of each service) and the rdb series through the region's storage connection. A schema made with `--type both` is one database, read once. The check is a start-up
step and nothing else: **no health probe reads the database** (AGENTS.md rule 10), and a region brought online later in a running process opens no database of its own, so it is not checked again. `hc-database` and `halcyon-admin grid init` are the tools that make and upgrade the schema and are not checked.

- **The level of a series is the highest version below the first missing one**: a hole counts as not applied (1 to 5 and 7 is level 5).
- **A process needs the highest script of each series in its own build** (`Halcyon.Data.SchemaRequirements.Core` and `.Rdb`, held to `database/upgrades` by a test, and never below the line of 10 in `majors.toml`). Below it, the process **does not start**: one `Fatal` line that names the series, the level found and the level needed and the
  command, for example `The core database schema is at upgrade 18 and this program needs upgrade 21. Run: hc-database --upgrade --type core (with an account that may change tables; docs/upgrading.md), then start this program again.`, and the **exit code is 1**, the configuration code of every Halcyon process (a restart does
  not help; on the service host it is not the 3 of a hosted service that fails). The line never holds the connection string, the host, the schema's name or SQL.
- **A newer schema of its own major is never refused**: that is how the code goes back one minor on a database the next minor upgraded.
- **A database with no `schema_version` table** (an `0.9.x` database that was never upgraded, or one made by something else) is refused with the same line (level 0).
- **A database of a newer major is refused.** `hc-database --init` and `--upgrade` record the tool's product major as a row of `schema_version` (series `major`, version the major, name the tool's version, for example `10`, `Halcyon 10.0.0`); `--upgrade` refuses a database whose recorded major is above its own (and changes nothing), and a process
  refuses one too. A database with the table and no `major` row (made before the row, or by a stock dump) counts as 10.
- **A database that cannot be reached** while the process checks it is handled as any unreachable database is: one warning that names the exception's type (never its message) and the start goes on, so a process that opens its database lazily (the offline message service, the grid pages) still starts and one that connects at start-up fails where it fails without the gate.

The account a process runs as needs only `SELECT` on `schema_version`, which the grant in [Which account to use](#which-account-to-use) gives.

## Character sets

A resident's text (the names and descriptions of items, objects, parcels, groups, roles, events, picks and the like, profile text, notes,
messages, payment descriptions) is `utf8mb4` with the collation `utf8mb4_unicode_520_ci`, so an emoji or any character outside the Basic
Multilingual Plane (four bytes) is stored whole. In a database that has not had core 5 and region 1 these columns are MySQL's three-byte `utf8`: a loose `sql_mode` cuts the value
at the first emoji (the session says `utf8`) or stores a question mark in its place (a session that says `utf8mb4`), and a strict one refuses the write.

**Which servers.** MySQL 8.4 is the database Halcyon and these scripts are tested on. **MariaDB is not supported**: its `information_schema` returns a column's
default as SQL text (`'None'` with its quotes, the string `NULL` for no default), so the upgrade would restate every default wrong. `hc-database --upgrade` refuses a
server that says it is MariaDB before it changes anything, **and so does `hc-database --init`** (a grid started on MariaDB could never be upgraded); the two scripts, if run by hand, stop on the first statements with an error that names the reason. A by-hand run on MariaDB is unsupported, and a client that carries on after an error (`mariadb --force`, a tool set to ignore errors) is **not** a supported way around that guard: it would convert the columns and write wrong defaults. The scripts also stop in a session whose `sql_mode` has `NO_BACKSLASH_ESCAPES` (the tool clears `sql_mode` itself).

- **Identifiers stay three-byte** (`utf8` with `utf8_general_ci`): UUIDs, hashes, salts, URLs, enum words and the email address. **The names a person reads are not identifiers (core 19):** the account's
  first and last name (`users.username`, `users.lastname`), the region names (`regions.regionName`, and `simname` of `classifieds`, `events` and `userpicks`) are `utf8mb4` with `utf8mb4_unicode_520_ci` like the rest of a person's text, so an
  emoji or any character outside the Basic Multilingual Plane is stored and found (a login, a map search). `TextColumns.tsv` calls them `name-mb4`. The login lookup, the unique key on `(username, lastname)` and the rule that
  trailing spaces do not count work under the collation, which also treats canonically equal spellings (composed and decomposed) as one. `IdentifierText` refuses a lookup for a value that cannot be stored in a
  column that stayed three-byte (the email address), where the server would answer error 1267.
  `tests/Halcyon.IntegrationTests/TextColumns.tsv` classifies every character column of both schemas, and `TextColumnTests` fails by name for a column that is in
  neither list, a `text` column that is not `utf8mb4_unicode_520_ci`, an identifier that moved, an index key over 3072 bytes or a table that is not `DYNAMIC`.
- **Why `utf8mb4_unicode_520_ci`.** It is case and accent insensitive and ignores trailing spaces, as the three-byte columns were, and tells two emoji apart:
  `utf8mb4_general_ci` treats every four-byte character as equal to every other, so a key made of an outfit name would hold one outfit named
  with one emoji and refuse another; MySQL 8's default `utf8mb4_0900_ai_ci` does not ignore trailing spaces.
- **What the collation changes for text that is not an emoji** (measured against `utf8_general_ci`). Newly **equal**: hiragana and katakana
  (the two spellings of the same syllable), half-width kana, full-width Latin letters and digits (`Ａ` and `A`), compatibility forms (the `fi` ligature, circled and Roman
  numerals such as `①` and `Ⅳ`, superscripts such as `²`, `㈱`), `ø` and `o`, `đ` and `d`, `ł` and `l`, `ǆ` and `dž`, `ß` and `ss`, `Æ` and `AE`, and a zero-width
  space is ignored. Newly **distinct**: `ı` (dotless i) and `i`, `ß` and `s`. Unchanged: case, accents (`Éve` and `Eve`), trailing spaces. Consequences: a name compared with `=`
  (a muted object, an outfit, an item) treats two names that differ only in these ways as one; and two bot outfits of one owner that differ only in these ways cannot exist
  together: the upgrade stops on them (`Duplicate entry` on `botappearance`, see below), and afterwards saving an outfit under a name that equals another one's
  replaces it (`AddOrUpdateBotOutfit` goes by the key), where before they were two outfits. A grid with Japanese or Polish names is the likeliest to have such a pair.
- **A new table, or a column an `ALTER` changes.** A new table that holds text is created `DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci`, both
  written out, never the server's default (MySQL 8's is `utf8mb4_0900_ai_ci`, and a join between two collations of one character set is error 1267). An
  `ALTER ... MODIFY` of a converted column must restate `CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci`: without them the column goes back to the table's
  default, `utf8`. Add a row to `TextColumns.tsv` for every character column.
- **Connections.** `ISimpleDB` (every service and region module that reads and writes the core and the inventory data) runs `SET NAMES utf8mb4 COLLATE
  utf8mb4_unicode_520_ci`; the region and estate stores use a plain MySqlConnector connection, which is `utf8mb4` always. No connection string needs a
  `CharSet`: MySqlConnector ignores it. `hc-database --init` creates a database as `utf8mb4` with that collation; an existing database's default is not changed.

### Upgrading, and what happens when software and database do not match

**Back the databases up first, stop the grid, convert the database, then start the new software; run no older software afterwards.** "Software" is every process that reaches the database through the shared data layer, whose connection said `utf8` before core 5 and region 1: **the regions (the simulator), the user server, the inventory server (which renames items for viewers), the messaging server, the grid server, and the offline message service** (all in one release; none may stay behind). The website toolkit has its own connection and is the last row.

| Software | Database | Result |
| --- | --- | --- |
| new | converted | An emoji is stored and read whole. |
| new | **not yet converted** | Loose `sql_mode` (what the Compose grid and the test grid run): each emoji is stored as a question mark, `x<emoji>y` becomes `x?y`. Strict `sql_mode`: the write is refused with error 1366. Both are visible at once. A warning naming the upgrade is logged once at start-up by the user server (core database, on `users.profileAboutText` or `inventoryitems.inventoryName`) and once by a region on its database's first use (region database, on `prims.Name`); a database that is only reached by another process is not checked. |
| **old** (any process listed above) | **converted** | **Silent in a loose `sql_mode`.** The old process's connection says `utf8`: it reads an emoji as `?`, and **if it then saves that row (a region saving a renamed prim, a user server saving a profile, the inventory server renaming an item) it writes the `?` back over the emoji**; an emoji it is sent itself is stored as four question marks (`x????y`), not cut. In a strict `sql_mode` such a write fails with error 1366. Only rows that already hold an emoji, or text typed into an old process, are affected: run no old process after the first emoji is stored. |
| the website toolkit | converted | Its connection says nothing about a character set (it follows what its provider and the server offer). A session that says `utf8` reads an emoji as `?` and **stores an emoji it sends as four question marks (`x????y`)**, the same mechanism as an old process; text that fits three bytes is read and written as before, whatever the session (`utf8`, `latin1`, `utf8mb4`). |

```sh
./hc-database --upgrade --type core --host localhost --user root --password secret
./hc-database --upgrade --type rdb --schema halcyon_rdb --host localhost --user root --password secret   # every region database
```

(`--type both` when the core and the region tables share one schema.) If two stored names differ only by a character the new collation treats as equal, the `ALTER` of that table stops with
`Duplicate entry` and the table is unchanged (the tables before it are converted); the tool then prints the queries that list the colliding rows (`botappearance` per owner, and
`osgroup`, which can only collide in a hand-made database). **Rename one outfit of each pair in both `botappearance` and `botattachments`, in one transaction, before you run the tool again** (an outfit's attachments are found by owner and outfit name: renaming only `botappearance` leaves the renamed outfit without its attachments and gives them to the other one, and once the column is converted the two names can no longer be told apart). The tool prints the queries, including how many attachments each colliding name has, and the statements:

```sql
START TRANSACTION;
UPDATE botattachments SET outfitName = 'a new name' WHERE UUID = 'the owner' AND outfitName = 'the old name';
UPDATE botappearance SET OutfitName = 'a new name' WHERE Owner = 'the owner' AND OutfitName = 'the old name';
COMMIT;
```

Other stops carry a hint too. **`Specified key was too long; max key length is 767 bytes`** means a table kept the legacy `COMPACT` (or `REDUNDANT`) row format of a database made by MySQL 5.5 or 5.6 and carried forward in place: run `ALTER TABLE botappearance ROW_FORMAT=DYNAMIC;`, the same for `botattachments` and `osgroup`, and run the tool again (a fresh database is `DYNAMIC`, which `TextColumnTests` pins). **`Table ... doesn't exist`** or **`Unknown column`** means the database was not made from the dump or from an upgrade of it; the message names what is missing and nothing is recorded for that script.

**Cost.** MySQL changes a column's character set in place, without copying the table, only when the storage format stays the same. In a database made by Halcyon (the utf8 columns of the dump)
a table is **copied** for six columns: `inventoryitems.inventoryName`, `inventoryfolders.folderName` and `estate_settings.EstateName` (a `varchar` of 64 to 85 characters: its length prefix
grows from one byte to two), and the three that are in an index, `botappearance.OutfitName`, `botattachments.outfitName` and `osgroup.Name`. Reads work during a copy, writes wait, and it needs disk for a second copy
of the table; the last three tables are small. Every other converted column changes its definition without a copy.
*One run each on a developer machine, MySQL 8.4 in Docker, SSD; yours will differ:* the core script with 2,000,000 `inventoryitems` rows (1,127 MB) took 69 seconds;
the region script on a Halcyon-made database with 300,000 `prims` (675 MB with blobs) and 1,000,000 `primitems` (223 MB) took 0.2 seconds.

**A database that descends from the website toolkit's own schema** has most of these tables `latin1` (`prims`, `primitems`, `classifieds`, `economy_transaction`,
`estate_settings`, `events`, `mutelist`, `objects`, `offlines`, `osgroupnotice`, `osrole`, `parcelsales`, `userpicks`, `usernotes`; `users`, `inventory*`, `osgroup` and `land` are utf8). A `latin1`
column cannot be converted in place: **every converted table of such a database is copied, and its text is re-encoded** (the same characters in other bytes, `0xE9` becomes `0xC3 0xA9`; text that
was already mojibake or a question mark stays so). The same machine, a region database with `prims` and `primitems` `latin1` (300,000 and 1,000,000 rows, 482 MB and 248 MB): **38 seconds**. Count the rows of
`prims`, `primitems` and `inventoryitems` first (`SELECT COUNT(*)`), allow disk for a second copy of the largest, take a backup (`mysqldump`) and run it off-peak with the grid stopped; expect replicas to replay the copy.
A grid that cannot stop for the time can run an online schema change tool (`gh-ost`, `pt-online-schema-change`) on `inventoryitems` and `prims`, and then `hc-database --upgrade`, which skips what is already converted.

## Which account to use

Run `hc-database` as an administrative account such as `root`. With binary logging on, which is MySQL 8's
default, only an account with the `SUPER` privilege may create the trigger in the core schema, and the tool will
tell you so (`You do not have the SUPER privilege and binary logging is enabled`) if given an account that cannot.

Run Halcyon itself as a limited account that can read and write the databases and nothing else:

```sql
CREATE USER 'halcyon'@'%' IDENTIFIED BY 'a-long-random-password';
GRANT SELECT, INSERT, UPDATE, DELETE ON `halcyon`.* TO 'halcyon'@'%';
GRANT SELECT, INSERT, UPDATE, DELETE ON `halcyon\_rdb`.* TO 'halcyon'@'%';
-- Only for a grid that runs the website toolkit, which uses a database of its own:
-- (an underscore in a schema name is escaped, \_, because in a GRANT it is a wildcard)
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
