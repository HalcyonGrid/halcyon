# Compatibility with operator tooling

For contributors. Halcyon grids are run with tooling this project does not own; the one the owner
asked to support first is a community **website toolkit** (public domain, written in VB.NET), which is how
most grids are set up today. It uses no Halcyon library: it reads and writes the grid database, serves region
definitions over HTTP, and launches regions from a batch file. Those are the de facto public interface.
The evidence is ADR 0017 (superseded, but its findings stand); the stance is ADR 0018.

Breaking changes are allowed in this release. They must be **on purpose, announced and documented**.
So the tests below are canaries, not guards: each fails loudly when something the toolkit can see changes.

## The rule

A deliberate change to anything in the table updates, **in the same commit**:

1. the canary test (or its data file),
2. the upgrade guide, `docs/upgrading.md` (written after briefs 07 and 05 land; until then the bullets
   below carry the lines the guide will need, each marked "Line for `docs/upgrading.md`"),
3. the release notes.

A canary that fails and was not meant to is a bug in the change, not in the test.

## What operator tooling depends on, and the canary for each

| # | Dependency | Canary |
| --- | --- | --- |
| 1 | **Database schema**, read and written directly: 22 tables, listed with every column's type in `SchemaContract.tsv`. Additive changes pass; a missing column or changed type fails. Added so far: `users.passwordHash2`, `passwordScheme`, `passwordMarker` and a `schema_version` table; changed so far: `offlines.binaryBucket` from `varchar(45)` to `text` (a widening, 2026-11-16, core upgrade 2: a group notice's offline bucket does not fit in 45 characters); `botattachments.source` and `name` are added too (core upgrade 3, additive, with defaults; not a table the toolkit reads); `agents.agentIP` and `LoginHistory.session_ip` (not a column the toolkit contract lists) from `varchar(16)` to `varchar(45)` (a widening, 2026-11-17, core upgrade 11, brief 35 stage 2: an IPv6 client address behind a load balancer; the toolkit writes an IPv4 address, which the wider column holds, and `SchemaContract.tsv` has the one changed line); `adminapi_pending_revocations`, a new table (core upgrade 4; the toolkit does not know it); **49 text columns changed character set** from `utf8` to `utf8mb4` with `utf8mb4_unicode_520_ci` (2026-11-16, core upgrade 5 and region upgrade 1, brief 42; types, lengths and defaults are the same, so `SchemaContract.tsv` has no changed line; 28 of the 49 are columns the toolkit reads or writes, listed as `toolkit = yes` in `TextColumns.tsv`; account and region names do not change); a database made by an older version is brought up with `hc-database --upgrade` ([database.md](database.md)) | `SchemaContractTests` |
| 2 | **Accounts**: a `users` row with `passwordHash = md5(md5(password) + ":" + passwordSalt)` (lowercase hex; the website always uses an empty salt), its `agents`, `userpreferences` and 18 starting `inventoryfolders`; a password reset is an update of hash and salt; `passwordHash = 'NoPass'` is a disabled account; the website blocks an account by setting `passwordSalt = email`; a registered or reset account is upgraded to Argon2id at its first login and its reset takes effect at once ([security.md](security.md)) | `WebsiteAccountTests` (its cases and assertions are unchanged since before the Argon2id work; its logins run through the grid login only since handoff brief 47), `PasswordStorageTests` |
| 3 | **Region definitions over HTTP**: `region_info_source = "webserver"`, `regionload_webserver_url`, and the `<Regions><Root><Config sim_UUID=… />` document; attributes the simulator does not know are ignored | `RegionLoaderWebServerTests` |
| 4 | **Launch line**: `--inimaster=..\Halcyon.ini --inifile=Region.ini` (and the other spellings), master read first, the region file overriding it. The `.ini` files are read in the old format, with a deprecation warning, until converted (`docs/configuration-migration.md`); the switches are the old names of `-config_master` and `-config`, kept | `LaunchLineTests` |
| 5 | **Economy**: `AvatarCurrency` and the `economy_transaction` and `economy_totals` tables (two rows per transfer, totals kept by the schema's trigger) | `EconomyTests` |
| 6 | **The grid servers and their `*_Config.xml` files**, run from the same release | not tested here; the grid-mode boot test in `tests/Halcyon.IntegrationTests` starts all three |
| 7 | **`hc-database --init --type=core …`**, with every spelling of its options (`--host=h`, `--host h`, `-h h`) | `tests/Halcyon.Database.Tests` and `HalcyonDatabaseToolTests` ([database.md](database.md)) |
| 8 | **`aperture` and WHIP**, configured by `aperture.cfg`; `aperture.cfg` is still read for one release (ADR 0027) | `tests/Halcyon.Aperture.Tests`, `ApertureTests` |
| 9 | **Aperture is mandatory** (breaking, 2026-11-16, ADR 0027): `[Startup] use_aperture_server` is gone (ignored with a warning for one release), the simulator serves no `GetTexture` or `GetMesh` of its own, and it does not start without `[Startup] aperture_server_caps_token`. A grid that ran with `use_aperture_server = no` must run an `aperture` per region server host | `AssetCapsModuleTests`, `ObsoleteSettingsTests`, `ViewerAssetTests` |
| 10 | **Several Aperture instances** (2026-11-16, ADR 0027, additive, no break): three optional `[Startup]` settings, `aperture_server_url`, `aperture_server_control_urls` and `aperture_server_resync_seconds`. With none set, the capability URL is still `http://{region host}:{aperture_server_port}/CAPS/HTT/{cap}`, the control calls still go to the one Aperture on the region's host and the wire protocol to Aperture is unchanged. Two differences even then: the region re-sends its registrations every 60 seconds (`aperture_server_resync_seconds = 0` turns it off), and a login that finds no Aperture answering waits about two seconds, not until a connection times out | `AssetCapsModuleScalingTests`, `ApertureControlTests`, `ApertureScaleTests` |
| 11 | **The XML-RPC remote admin, the remote console and JWTs are removed** (breaking, 2026-11-16, ADR 0019 point 8, no compatibility shim): no process answers `/xmlrpc/RemoteAdmin` (`Session.Login`, `Session.LoginWithToken`, `Console.Command`, the region's `Region.*` calls, the grid servers' `*.Shutdown`), no region serves `/StartSession/`, and the user server issues no JWTs (`/auth/jwt/`). **The website toolkit's grid manager**, which logs in to `/xmlrpc/RemoteAdmin` and sends `Console.Command` (`alert general`, restart, quit), stops working against this release: it must use the [admin API](admin-api.md) instead, a service token and typed calls (`POST /v1/process/alerts`, `/v1/process/restart`, `/v1/process/shutdown`; the first version of this release answered the same actions through `POST /v1/console/commands`, which row 19 removes) to **each region's admin API address**, which is a different port from the region's main HTTP port the old calls used (the recipe for the toolkit's author, with the three actions, the token, the errors and a VB.NET client, is [website-toolkit/admin-api.md](website-toolkit/admin-api.md); the upgrade guide's lines are brief 09 part 2). A grid needs a Valkey or Garnet server for the tokens ([admin-api.md](admin-api.md#setting-up-the-token-store)), and the token holds `announce:write`, `process:control` and `diagnostics:read` (row 19: the console scope the first version asked for no longer exists). The removed settings are ignored with one warning each for one release ([configuration.md](configuration.md#settings-that-are-read-and-ignored)) | `GridModeBootTests`, `ObsoleteSettingsTests`, `ObsoleteGridServerAttributesTests`; for the replacement, `AdminApiToolkitRecipeTests` (the three actions, with a token that has no console scope) |
| 12 | **Admin API access follows granted scopes, not god level** (breaking, 2026-11-16, ADR 0036, core upgrade 7): `[AdminApi] admin_min_god_level` is removed (ignored with one warning); an account logs in to the API only if it holds the scope `auth:login`, and its token holds the scopes it was granted; `whoami` and a token's details lose `godLevel`. **The upgrade grants every scope that exists (the two console scopes included, once) to every account of god level 250 or more**, so an existing grid's administrators keep their access; an account in a lower band that an operator let in gets nothing (apply `observer` with `hc-database --access-apply observer --account "First Last"`). **A toolkit grid set up after this change has an owner who cannot log in to the API** until `administrator` (and, for the toolkit's console recipe, `console:execute`) is applied to it with `hc-database` ([website-toolkit/admin-api.md](website-toolkit/admin-api.md)). **Before the upgrade run `SELECT COUNT(*) FROM users WHERE godLevel >= 250`: core upgrade 7 grants every scope, `console:execute` included (which is equivalent to every scope), to every one of those accounts.** **Tokens issued before the upgrade stay valid** (up to 12 hours for a login, until revoked for a service token) with the scopes they were issued with: after running it, restart the token store or revoke everything (`POST /v1/tokens/revoke-all`), so every account logs in again. A scope a later release adds reaches nobody until a template is applied again. The toolkit writes no grant and reads none; its `users` writes are unchanged | `SchemaContractTests`, `WebsiteAccountTests`, `HalcyonDatabaseToolTests`, `TextColumnTests`; `AuthTests` (`tests/Halcyon.AdminApi.Tests`), `AdminAccessStorageTests`, `AdminApiConsoleTests` |
| 13 | **`show stats`, `Stats_URI` and the statistics JSON are removed** (breaking, 2026-11-17, ADR 0038, no compatibility shim): the simulator no longer serves the statistics JSON at `[Startup] Stats_URI` or at the path made from its secret (both now answer what any unregistered path answers), the console has no `show stats` or `show assets`, and the hourly diagnostics log line is gone. `[Startup] Stats_URI` is ignored with one warning for one release. Statistics are exported as metrics over OTLP instead: set `[Metrics] otlp_endpoint` and read them from the receiver ([metrics.md](metrics.md)). **The website toolkit does not read any of it**: its grid manager and its grid status page poll only `/simstatus/`, which is unchanged (a plain `OK`, rule 10 of `AGENTS.md`); no canary pins the JSON and none was needed. An operator's own tool that read the JSON has to read the metrics backend instead | `ObsoleteSettingsTests`; `MetricsGuardTests` pins the catalog that replaces it |
| 14 | **Standalone mode is removed; the simulator runs only as a region of a grid** (breaking, 2026-11-17, ADR 0040, no compatibility shim): `[Startup] gridmode = false` (from the file, `HALCYON__STARTUP__GRIDMODE` or `-gridmode`), and any `gridmode` value that is not `true` or `false`, now **stops the simulator at start-up** (exit code 1, a message that names the setting and `docs/developing.md`); `gridmode = true` is ignored with one warning; an absent `gridmode` starts a grid region, which for an old standalone file (it never set the key) means a region that needs the grid servers, so any `[StandAlone]` key also gets one error-level line saying so. **Move `[StandAlone] LibraryName`, `LibrariesXMLFile` and `AssetSetsXMLFile` to `[Library]`** (the old place is still read, with one warning per key, until `[Library]` has the key). The other `[StandAlone]` keys (`accounts_authenticate`, `welcome_message`, `inventory_connection_string`, `user_source`, `asset_source`, `map_server_uri`, `profile_server_uri`, `dump_assets_to_file`), `[Network] default_location_x` and `default_location_y` and `[Modules] UserServices = "LocalUserServicesConnector"` are ignored with one warning each ([configuration.md](configuration.md#settings-that-are-read-and-ignored)). Accounts are made on the user server (its console, or the admin API). The simulator no longer has the console lines `create user`, `reset user password` and `show password-stats` (the user server keeps its own) and serves only the admin API's `tokens` and `console` routes. **What the website toolkit can see:** `get_grid_info` on the user server now reports `mode: grid` (every grid server used to say `standalone`); **a region's own HTTP port no longer answers `get_grid_info`** (the simulator used to register it in standalone mode only; the toolkit reads the user server's). The login, the account tables, the `/simstatus/` poll and the region XML are unchanged, and `WebsiteAccountTests` (the account-format canary) passes through the grid login. The easy way to try Halcyon is the Compose test grid or the developer grid ([developing.md](developing.md)) | `GridModeSettingTests`, `ObsoleteSettingsTests`, `LibrarySettingsTests`, `SimulatorBootTests`; `WebsiteAccountTests` (canary row 2) |
| 15 | **Halcyon names its own settings and defaults** (breaking, 2026-11-17, ADR 0039, brief 46 stage B, no compatibility alias): the script engine's section is `[Phlox]` and the serialization engine's `[Thoosa]` (the old `["InWorldz.*"]` names are warned about and not read), `[InWorldz.PhysxPhysics]` is no longer a fallback for `[Jolt]`, four `[Modules] Setup_` keys lose the old product's name, `[Startup] storage_plugin` and `[SMTP] internal_object_host` are ignored with one warning (the region always stores in MySQL; nothing read the mail host), a region with no `storage_connection_string` **stops at start-up** (exit code 1) and says so, and `database_provider` and `region_comms_provider` are gone from the grid servers' files (warned about). A grid that set nothing shows `Halcyon` for the grid name, `Welcome to Halcyon`, and a `Halcyon Login` page; a script's `llHTTPRequest` says `Halcyon LSL/<version>` unless `[Network] user_agent` is set. The library and asset set folders are renamed, with the same ids. **What the website toolkit can see:** nothing it reads changed: the tables, the account format, the region XML, the `/simstatus/` poll and `get_grid_info` (which has its own `[GridInfo]` values, never the default grid name) are the same. A region file that an operator or a tool wrote with an old name needs the edit in the list. The list, old to new, is [configuration-migration.md](configuration-migration.md#upgrading-to-the-halcyon-names); the logger names, the appender type and the module keys that are class names are row 16 | `ObsoleteSettingsTests`, `ObsoleteGridServerAttributesTests`, `SimulatorBootTests` (the `storage_plugin` refusal), `ResidentDefaultsTests`, `HttpRequestIdentityTests`, `GetEnvTests`, `RegionModuleCatalogTests`; `WebsiteAccountTests` (canary row 2) |
| 16 | **The code's namespaces and a few type names are Halcyon's** (breaking, 2026-11-17, ADR 0039, brief 46 stage C, no compatibility alias): an operator's own log4net file must name the console appender `Halcyon.Framework.Console.AnsiConsoleAppender, Halcyon.Framework` (the old appender type no longer exists, so a file that still names it has no console output), a `<logger name="...">` filter or level that named a namespace under the old first parts matches nothing until it names the `Halcyon` one (every class logs under its full class name), and the twelve `[Modules] Setup_<Id>` keys whose id was a full class name follow the namespace (the old key is warned about and not read: a `disabled` under it no longer disables the module). **What the website toolkit can see:** nothing it reads changed: no stored form, table, wire format, capability name, `OpenSimExtras` key or setting name the toolkit writes carries a CLR namespace (proved by `StoredFormsAreNamespaceFreeTests` and Chattel's `TestLegacyFormats`). The list, old to new, is [configuration-migration.md](configuration-migration.md#the-log4net-appender-the-logger-names-and-the-module-keys-the-namespace-rename) | `LoggingConfigTypesTests` (every appender type in the shipped log4net files resolves), `ObsoleteSettingsTests` (the class-name module keys), `RegionModuleCatalogTests`, `StoredFormsAreNamespaceFreeTests`, `TestLegacyFormats`; `WebsiteAccountTests` (canary row 2) |
| 17 | **Items embedded in notecards are copied from a record made at save** (behaviour change, 2026-11-17, brief 48, [ADR inventory/0004](inventory/adr/0004-notecard-embedded-items.md), core upgrade 14): a click on an item embedded in a notecard no longer builds the item from the lines the viewer wrote. **A copy out of a notecard no longer carries `All \| Export`**: it has the permissions of a give (the next owner's masks; never export; the saver keeps their own masks and still no export), and copies already made are left alone. **A notecard saved before this release is bridged once**, on the first copy of one of its items, against the notecard item's creator (the library, for a library notecard); an item its creator does not hold, or a notecard that is not stored as a notecard or is over the limit, **is refused** (the owner's decision: no exception for any type). **A save checks every embedded item** against the saver's inventory (and what the replaced notecard had accepted): an item that does not pass stays in the text and cannot be copied out; a save is never refused for it. **Limits**, per grid: `[Inventory] notecard_max_bytes` (default 262144) and `notecard_max_embedded_items` (default 256), see [configuration.md](configuration.md). **Linden-derived viewers save notecards through `UpdateNotecardAgentInventory` and `UpdateNotecardTaskInventory`** now that the region offers the second (they used the UDP upload before; Firestorm keeps its fallback). **A region whose database lacks core upgrade 14 refuses to save a notecard and to copy out of one**: run `hc-database --upgrade --type core` first ([upgrading.md](upgrading.md)). **What the website toolkit can see:** the two new tables only (no existing table, column or row changes); a notecard's asset bytes are stored as uploaded; the toolkit's account and region reads are unchanged | `NotecardTaskCapabilityTests`, `NotecardRecordTests`, `NotecardEmbeddedItemTests`, `CapabilityCanaryTests` (the new capability name), `NotecardEmbeddedItemsTests`, `NotecardRecordsTests` (MySQL), `HalcyonDatabaseToolTests` and `TextColumnTests` (the tables) |
| 18 | **The region's HTTPS listener is removed, and `[Network] public_url` is added** (2026-11-17, ADR 0030, breaking for the six settings, additive for the new one, no compatibility alias): `[Network] http_listener_ssl`, `http_listener_sslport`, `http_listener_cn`, `http_listener_ssl_cert`, `http_listener_ssl_passwd` and `https_ssl_protocol` are ignored with one warning each (the listener could not work on Linux and failed silently); `--convert-config` comments them out. `[Network] public_url` is the address viewers are handed (unset: `http://host:port`, as before), a proxy terminates TLS, and `llRequestSecureURL` is granted behind an `https` one (it answered `URL_REQUEST_DENIED` always before; `llRequestURL` is unchanged). Two region-to-region formats gain an optional, additive field that is absent when there is no public address: the remote presence's protobuf snapshot (field 12) and the OSD map of `RegionInfo` (`public_uri`); the region-to-grid-server `simulator_login` and the grid server's replies (the login reply, both neighbour lists, `simulator_data_request`, the map block and the region search) carry the same optional `public_uri` (a public address with an optional path prefix, validated by every reader), stored in the `regions.serverURI` column that was in the schema, unused by this code (no schema change; a migrated value that is the region's own `http://ip:port/` reads as none). A grid server or a region that does not know the field ignores it or sends none, and the seed is `http://host:port` | `PublicUrlTests`, `PublicUrlRegionTests`, `UrlModuleSecureUrlTests`, `PublicUrlGuardTests`, `ObsoleteSettingsTests`, `ConfigConverterTests` |
| 19 | **The remote console is removed** (breaking, 2026-11-18, ADR 0019 Amendment 3, ADR 0037 decision 14, handoff brief 43 stage 5, no compatibility shim): `POST /v1/console/commands` and `GET /v1/console/stream` answer `404` on every process, the scopes `console:execute` and `console:read` no longer exist (core upgrade 15 deletes their grants and the custom templates' rows; a stored token or template that names one is read without it, with one log line), and `[AdminApi] console_passthrough` is ignored with one warning. Every operator task has a typed route ([admin-operations.md](admin-operations.md)); the local console at a terminal is unchanged. A set of console commands is deleted as not relevant or dead (the XML and XML2 object formats and the `export` commander, `load iar` and `save iar`, the `sun`, `wind` and `tree` commands, `trust reload`, `terrain effect`, `show queues`, `show modules`). **What the website toolkit can see:** its grid manager's three actions are `POST /v1/process/alerts`, `/v1/process/restart` and `/v1/process/shutdown` with a service token holding `announce:write`, `process:control` and `diagnostics:read`; **a token made with `console:execute` (the first version's recipe) works for nothing and must be replaced** ([website-toolkit/admin-api.md](website-toolkit/admin-api.md), [upgrading.md](upgrading.md#the-remote-console-is-removed-handoff-brief-43-stage-5)). Nothing the toolkit reads or writes in the database changed (the upgrade deletes only rows of the admin API's own scope tables, which the toolkit does not know) | `AdminApiToolkitRecipeTests`, `AdminApiNoConsoleTests` (a `404` on the simulator, the user server and the grid server), `NoRemoteConsoleTests`, `RemovedConsoleCommandsTests` |
| 20 | **`edit scale` is deleted and `debug scene` has a typed route** (2026-11-18, ADR 0037 "Console leftovers"): the console command `edit scale <name> <x> <y> <z>` is gone (it resized every object of a name in every region with no owner check; nothing replaces it); `PUT` and `GET /v1/running-regions/{id}/debug` (`regions:control`, `diagnostics:read`) stop or start a running region's scripts, script collision events and physics, not stored; the local console's `debug scene` stays and shares the code. Nothing the website toolkit calls changed ([upgrading.md](upgrading.md#edit-scale-is-deleted-and-debug-scene-has-a-typed-route-console-leftovers-2026-11-18)) | `RemovedConsoleCommandsTests`, `SceneSwitchesTests`, `SimulatorOperationRoutesTests` (the debug routes) |
| 21 | **The library's owner is Second Life's library owner id** (behaviour change, 2026-11-19, [ADR inventory/0005](inventory/adr/0005-library-owner-is-second-lifes.md), the owner's decision): the login response's `inventory-lib-owner` and every library folder and item carry `ba2a564a-f0f1-4b82-9c61-b7520bfcd09f` (it was `11111111-1111-0000-0000-000100bba000`), so Firestorm asks `LibraryAPIv3` for the library, and a viewer's first login after the upgrade fetches it once more. **No stored row is changed and no schema changes**: an item an account copied from the library earlier keeps the old id as its creator, and the name service, the notecard bridge and the OAR loader read the old id as the library's too. A copy out of the library never holds a right beyond the library item's own base. **What the website toolkit can see:** nothing; the library is not in the database, and the creator ids of copied items are not read by it | `LibraryOwnerTests`, `LibraryOwnerNameTests`, `NotecardRecordKeeperTests`, `AisTests`, `LibraryTests` (viewer harness) |

Where they live: the database, account and economy canaries are integration tests (Docker) in
`tests/Halcyon.IntegrationTests/OperatorTooling/`; the region loader's are unit tests in
`tests/Halcyon.Framework.Tests/`; the launch line's are in `tests/Halcyon.Simulator.Tests/`. Run them with
`mise run test:integration` and `mise run test`.

Brief 07 (TOML) must keep `LaunchLineTests` passing on the TOML loader, or update it with the guide.
Brief 13 (Argon2id) kept `WebsiteAccountTests` passing unchanged: the website's registration,
reset and login were its safety net. The behaviour it added is in `PasswordStorageTests`.

## What the canaries found

Reading the toolkit's source to build them showed the following; none of it is a promise, it is what
`docs/upgrading.md` has to account for.

- **Behaviour change: embedded notecard items, notecard saves in objects and the removal of one permission hook (2026-11-17, handoff brief 48, [inventory/notecards.md](inventory/notecards.md)).** See row 17 for what an operator sees. For contributors: `UpdateNotecardTaskInventory` is a new capability (its own handler; the names are pinned in `tests/Halcyon.ViewerTests/capability-names.txt`, changed deliberately), `UpdateScriptTask` refuses an item that is not a script, a new notecard made with no transaction is an empty notecard and no longer one byte (old one-byte notecards are stored data and stay), and the `CanCopyObjectInventory` permission hook, which answered true for everyone and had no caller left, is gone. **A save the region refuses through `UpdateNotecardAgentInventory` or `UpdateScriptAgent` is now answered `state: "error"`** (it was `complete` with a zero asset, which a viewer takes for a saved notecard), as `UpdateNotecardTaskInventory` answers it (brief 48 review fix 3).
- **Canary change: `WebsiteAccountTests` logs in through the grid's login code only (2026-11-17, handoff brief 47 stage A, ADR 0040).** Each case used to run through the grid login and through the standalone simulator's own login (`LLStandaloneLoginService`); standalone mode is removed, so the second run goes. The cases, the SQL the website writes and every assertion are unchanged, and the account format the canary pins is the same.
- **Behaviour change: a failed inventory write now fails the operation (2026-11-17, handoff brief 36; [inventory/write-failures.md](inventory/write-failures.md)).** The inventory storage used to log a write that did not commit and report success; every caller now sees the failure. A viewer sees an alert, "Your inventory could not be updated. Please try again later.", once per request, and its own copy is put back where the store says (an item that was being moved or edited); an AISv3 request that fails is `503` with "The inventory store did not complete the change." (a request of several calls keeps the calls that completed). A script sees what it sees for any failed give (a null, or the reason `user` for `llGiveInventoryList`) and is never stopped. A **take or return** that cannot store its copy leaves the object in the region, visible, and deletes only the objects whose copy was stored (a script the take stopped stays stopped on an object that was put back: reset it). A **give** of a no-copy item whose delete of the original fails is not given (the recipient's copy is taken back; if that also fails one error line says "possible duplicate of a no-copy item"). A **buy** the store cannot write is refused before any charge, and a caps upload is now charged only after its asset and its item are stored. **A login can be refused** when one of the system folders it must add cannot be created (the viewer's login-failed page; the next login adds what is missing), and an account whose starting inventory cannot be created is created all the same (the admin API answers `201` with `"inventory": "pending"`; the first login builds it). A group notice whose text has no `|` is refused ("Notice could not be read."). **A limit:** a write that throws may still have committed (a connection that drops while the commit is on its way), so no caller loses a no-copy item on a failure: it prefers a duplicate. No schema change, no toolkit-visible data change: no canary changes.
- **Release note: `show stats`, `Stats_URI` and the statistics JSON are removed (2026-11-17, ADR 0038).** The console's `show stats` and `show assets`, the hourly statistics line in the log, and the statistics JSON the simulator served at `[Startup] Stats_URI` and at a path made from its secret are gone, with no replacement route in any process: set `[Metrics] otlp_endpoint` and read the numbers from a metrics backend (see [metrics.md](metrics.md); the Compose grids have a `metrics` profile with Prometheus and a starter Grafana dashboard). `Stats_URI` is ignored with one warning for one release. The viewer's statistics bar is unchanged except for two corrections written up in [metrics.md](metrics.md). The `/simstatus/` status path, which the website toolkit polls, is unchanged. (`docs/upgrading.md` does not exist yet; this line is what it should carry.)
- **Region definitions through the admin API (additive, 2026-11-17, handoff brief 11 stage 2, core upgrade 8).** A new table, `region_definitions`, holds the attributes of the region XML (canary row 3) and `/v1/regions` creates, reads, changes
  and deletes them; `GET /v1/regions/by-port/{port}?format=regionxml` serves the **same document** as the toolkit's `RegXML.aspx` for the enabled definitions (tested against the toolkit's document byte for byte), so a toolkit grid can point
  `regionload_webserver_url` at the API instead of at the website and give the token in the new `regionload_webserver_header` (`Authorization: Bearer <token>`; the setting is optional and absent by default, and a loader without it sends exactly
  what it always sent). `region_info_source = "adminapi"` is the first-party way (a list of definitions for a process, one `RegionInfo` each). Nothing the toolkit reads or writes changes: no existing table, column or row. Lines for `docs/upgrading.md`: run
  `hc-database --upgrade --type core` (the upgrade creates one table and writes nothing); a grid that wants the API's definitions makes them with `POST /v1/regions` (**give an existing region its own `id` and its owner's account id**: without the id the definition gets a random one and the region that starts is a new, empty one, with none of its stored objects; deleting a definition and creating it again with the same id re-attaches what is stored under it)
  and a token per region process with `POST /v1/regions/{id}/tokens`; the toolkit's `regionxml` table is not read by Halcyon and is not migrated by the upgrade.

- **Release note: resident text is now `utf8mb4` (2026-11-16, core upgrade 5, rdb upgrade 1; MySQL 8.4 only: MariaDB is not supported).** Group names and charters, role titles, notices, inventory item and folder names and descriptions, profile text, notes, picks, classifieds, events, mute names, bot outfit names, offline messages, payment descriptions, estate and telehub names, and in each region database prim, parcel and task-item text are stored with four bytes a character, so an emoji or any character outside the Basic Multilingual Plane is kept whole; until now it was cut at the first one. 49 columns change character set; their types, lengths and defaults do not, and names of accounts and regions, UUIDs, hashes, URLs and keys do not change at all, so the website toolkit's schema canary is unchanged (an emoji in an account or region name is still not stored). Run `hc-database --upgrade --type core` on the core database and `--type rdb --schema <name>` on **every** region database, with the grid stopped and a backup taken. **Software and database must match, for every process that reaches the database through the shared data layer (regions, the user, inventory, messaging and grid servers, and the offline message service): that software of this version against a database not yet upgraded stores `?` in place of an emoji (or, in strict `sql_mode`, refuses the write); that software of an older version against an upgraded database reads an emoji as `?` and writes the `?` back over it if it saves that row, and stores an emoji it is sent as four question marks, silently in a loose `sql_mode` (the grids' mode) and with error 1366 in a strict one. Upgrade the database first and run no older process afterwards.** The toolkit's own connection says nothing about a character set: a session that says `utf8` reads an emoji as `?` and **stores one it sends as four question marks**; text that fits three bytes is read and written as before in `utf8`, `latin1` and `utf8mb4` sessions (all three tested). Cost: a few columns need a table copy (six in a database Halcyon made, all converted tables in one that descends from the toolkit's own `latin1` schema, whose text is re-encoded); see [database.md](database.md), "Character sets". The collation also makes some more characters equal (kana of either type, full-width forms, `ø` and `o`, `ł` and `l`, `ß` and `ss`): two bot outfits that differ only so stop the upgrade, and the tool says how to find them.
- **Release note: a region of this version against a database that `hc-database --upgrade` has not brought to core upgrade 3
  sees every saved bot outfit as missing (2026-11-16, bot outfits from a prim's inventory).** The region now reads
  `botattachments.source` and `name`; without them the read of an outfit's attachments fails, `botCreateBot` and
  `botChangeOutfit` with an outfit name answer that no such outfit could be found, and `botGetBotOutfits` lists what is
  there while every one of them fails to load (the region's log says which column is missing), and saving an outfit answers an error. Nothing is lost: run
  `hc-database --upgrade --type core` (additive, with defaults, safe to run twice) and the outfits are there again. The
  same applies to a mixed-version grid: a region of an older version cannot wear an outfit that holds an object added with
  `botOutfitAdd` (it does not know the source of the row), so do not use `botOutfitAdd` until every region is upgraded.
  The user server answers a region's `add_bot_outfit` with `returnString` `FALSE` and an `error_type` (`store_failed`,
  `outfit_limit`) when it stored nothing, and a region sends `maxOutfits` with it; an older region ignores the answer's
  detail and sends none, so its saves are not limited by the user server.
- **`offlines` gains a primary key and five columns, and `fromAgentName` is wider (a deliberate change, 2026-11-16, brief 37, core upgrade 6).**
  The built-in offline message service shares the table with the toolkit's offline page, so the table gets `id` (the primary key, after the
  fifteen columns the page names), `expiresAt` (with an index), `claimId`, `claimUntil` and `attempts`, and `fromAgentName` widens from
  `varchar(36)` to `varchar(64)` (the one line that changes in `SchemaContract.tsv`; still `utf8mb4`). The page's four statements, the cap's count, the
  insert, the select and the delete, all name their columns and run unchanged against it (`OfflineMessagesTests` runs them verbatim over rows both
  writers made). What the guarantees of the service do **not** extend to: the page ignores a claim and an expiry, returns every row of an agent
  whatever its age and deletes them all, so a message the service has claimed and not yet had acknowledged is returned and deleted by the page, and
  never run both against one table at once (the coexistence guide, brief 37 stage 4, says so). **A row the service wrote is not safe for the page's reply** (review of stage 2, 2026-11-16): the service stores `<` and `&` raw, the page's reply is
  built by joining strings, so a service row that contains a `<` (or `&`) makes the page's reply not well-formed, the region drops the agent's whole queue and the page deletes it. **Drain before moving back to the page** (let every waiting
  message be delivered or expire), and see `docs/offline-messages/api.md` for the one-off conversion. Rows the page wrote have a null `expiresAt` (the service expires
  them at their timestamp plus its system time to live) and get their ids in an unspecified order at the upgrade. Line for `docs/upgrading.md`: run
  `hc-database --upgrade --type core` with the grid stopped; the upgrade rebuilds `offlines` once and removes nothing.
- **A grid that keeps the toolkit's offline page must empty the service key the sample now sets (2026-11-16, brief 37 stage 3).** `bin/Halcyon.sample.toml` sets `[Messaging] OfflineMessageService = "http://127.0.0.1:8008"` so the packaged grid has offline
  messages with no URL typed (ADR 0033 point 6). A grid whose own `Halcyon.toml` sets `OfflineMessageURL` for the page, layered over that sample, then has **both** keys: the module does not run and one error names the two keys. The fix is one line in the
  grid's own file, `OfflineMessageService = ""`. Line for `docs/upgrading.md`. The legacy protocol itself is unchanged on the wire; the region now sets a 15-second timeout on its calls, waits for the root agent before it fetches (closing the
  twelve-second path in which the region dropped what the page had already deleted), and logs that the page may have deleted the queue when it cannot read a reply. `OfflineMessageURLCompat = "toolkit"` is the opt-in for the bare-`&` hazard below.
- **Lines for `docs/upgrading.md`: the offline message service as a whole (2026-11-17, brief 37).** (1) A new process, `halcyon-offlinemessages` (`Halcyon.OfflineMessages`, port 8008, **internal: never publish it**),
  stores offline messages in the core database; a grid that wants the built-in feature runs it (one copy, or several behind a balancer) with a token of 24 to 512 characters (`HALCYON__OFFLINEMESSAGES__TOKEN` or `token_file`) and the core connection string
  (`HALCYON__OFFLINEMESSAGES__CORE_CONNECTION_STRING` or `core_connection_string_file`), neither of which the settings file may hold. `grid init` writes both and the Compose files and units start it. (2) Run `hc-database --upgrade --type core` first (core upgrade 6;
  the grid stopped: it rebuilds `offlines` once) and, in the same pass, every other upgrade of this release. (3) `bin/Halcyon.sample.toml` sets `[Messaging] OfflineMessageService = "http://127.0.0.1:8008"`; each region needs `OfflineMessageToken`
  (`HALCYON__MESSAGING__OFFLINEMESSAGETOKEN`, the same secret as the service's `token`). **A region with the service address and no token is off, with one error naming `OfflineMessageToken`**; a region whose service is not running starts, warns once per failed
  call and tells the sender "Message not saved" (or "may not have been saved" for a timeout). (4) **A grid on the website toolkit's page**: `OfflineMessageService = ""` next to your `OfflineMessageURL`, or the module does not run
  (both keys set). Consider `OfflineMessageURLCompat = "toolkit"`. (5) A grid moving to the service keeps its queue (rows older than `ttl_days_system`, 90 days from their own timestamp, expire at the first purge); moving back needs a drain. The steps, the risks and the
  guarantees are in [offline-messages/toolkit-coexistence.md](offline-messages/toolkit-coexistence.md). (6) What a resident sees: messages arrive in order, are deleted only after delivery, an emoji is kept, limits apply (200 waiting, 20 from one sender, 60 an hour), a message
  waits 30 days (90 for an offer or notice, 7 from an object) and **a teleport lure to an offline avatar is no longer stored** (the page's path still stores it). The email of offline messages is not done by the service. (7) The legacy calls now time out after 15 seconds and
  wait for the root agent; nothing on the wire changed.
- **WARNING for the upgrade guide: on a toolkit grid, one offline message with a bare `&` destroys every offline
  message of the agent it was for (found in the review of brief 33, 2026-11-16).** The toolkit's offline page
  (`offline.aspx.vb`) stores a message in `offlines.offlineMessage` replacing only `<` by `&lt;`, and writes the stored text
  into its reply to `RetrieveMessages` as it is. A `&lt;` in the reply reads back as `<`, so that direction is right; a bare
  `&` makes the reply malformed XML. The region's reader then throws, `RetrieveMessages` gives up on the whole reply, and the
  toolkit deletes that agent's `offlines` rows after writing it: every offline message of the agent is lost for good, not
  only the one with the `&`. This is the toolkit's behaviour for any ordinary IM that contains `&`. It matters more since
  core upgrade 2: a **group notice** whose text has a `&` (any URL with a query string) failed to be stored for an offline
  member on the 45-character column, and is now stored, so it now reaches this path (the replay rebuilds the notice from
  `osgroupnotice`, but only after the reply was read). **Mitigated since brief 37 (2026-11-17), in both ways the review named:**
  (a) `[Messaging] OfflineMessageURLCompat = "toolkit"` is an opt-in that writes `&` as `&amp;` in the message the region posts to
  `OfflineMessageURL` (the toolkit then stores and returns `&amp;`, which reads back as `&`; it shows a visible `&amp;` in any other
  service behind that URL that stores text correctly), and (b) the built-in offline message service, which builds no XML and
  keeps text as sent. A grid that stays on the page and does not set the opt-in still has the hazard: a `&` in an offline message
  can wipe the agent's offline queue, and group notices with `&` are the likeliest way to cause it. The region now also logs, when a
  page's reply cannot be read, that the page may have deleted the queue. The guide is
  [offline-messages/toolkit-coexistence.md](offline-messages/toolkit-coexistence.md).
- **The IM bucket of a group notice now ends with one NUL (a deliberate wire change, 2026-11-16, brief 33).** The bucket a
  viewer receives with a group notice is the flag, the type, the group id, then a space, the item's name and a NUL. The old
  writer stored a NUL after the name and then added a second when it built the IM, so viewers got `" name\0\0"`; the one
  terminator is the canonical form. A notice without an attachment is the 20-byte bucket (`" \0"`) viewers always got. The
  stored bucket of a notice (`osgroupnotice.BinaryBucket`) is read in both its old and its current layout.
- **The table list in ADR 0017 was incomplete and miscounted.** Re-deriving it from the website's SQL
  (every `from`, `join`, `into`, `update`, `delete from` target, intersected with the tables in its
  `the toolkit's schema dump`) gives 22 tables, not the 17 the ADR says: it also uses `estate_map` and `estate_settings`.
  The website also writes `agents`, `osagent`, `osgroupmembership`, `osgrouprolemembership` and
  `offlines`, not only the four tables ADR 0017 names.
- **Three columns are not identical to the toolkit's `the toolkit's schema dump`**, although ADR 0017 says they are:
  `land.LandFlags` is `int unsigned` here and `int` there; `offlines.binaryBucket` was `varchar(45)`
  here and `varchar(80)` there (it is now `text` here, since core upgrade 2, and a database the toolkit's own
  `the toolkit's schema dump` made keeps `varchar(80)` until `hc-database --upgrade --type core` runs on it; the toolkit's offline page
  stores the bucket as base64 text and reads it back as text, so it needs no change); `prims.PassTouches` is
  `tinyint(1) NOT NULL DEFAULT 0` here and `tinyint(4) DEFAULT NULL` there. `SchemaContract.tsv` records this
  repository's types.
- **The toolkit keeps everything in one database (`mydata`); Halcyon's base schemas split it.** `land`,
  `prims`, `primitems` and `regionsettings` are in the region database (`database/halcyon-rdb-base.sql`), the
  rest in the core database. The website joins `regions` to `land` in a single query, so a grid that
  runs it needs both schemas in the one database.
- **The simulator has no "blocked" account of its own.** The website blocks by setting `passwordSalt` to the email;
  the stored hash then no longer matched whatever the user typed, so login failed. Unblocking (salt back
  to empty) restores it. The marker's meaning is the website's own. Since the Argon2id work the login
  checks the marker explicitly (a non-empty salt equal to the email refuses the login, as `NoPass` does),
  because an upgraded account is no longer checked against its salt.
- **`NoPass` could be used as a credential.** The login code also accepts a password whose `$1$` form
  equals the stored hash, so a hand-built client sending `$1$NoPass` entered a disabled account. Fixed
  in both login services, and the wider clause (the stored hash accepted as a credential for any account) is gone
  with the Argon2id work (ADR 0021, amended). That includes the oldest accounts' bare `md5(password)` form, which cannot be told
  from the website's empty-salt hash; such an account needs a reset ([security.md](security.md)).
- **A password reset by the website could take minutes to reach the login.** The user manager kept the
  account in a cache for five minutes and `forceRefresh` did not bypass it for the profile, so the password
  columns the login saw could be five minutes old. The login now reads the password columns from the
  database on every attempt.
- **Saving a profile wrote the password columns back.** `UpdateUserProfile` wrote `passwordHash` and `passwordSalt`
  from the profile in memory, undoing a reset (or an upgrade) made after the profile was read. It no longer writes them;
  `SetUserPassword` does, for the operator's commands.
- **`AvatarCurrency` was broken on this branch**: every balance check and transfer threw, because
  `SimpleDB` read numeric columns with `GetString`, which MySqlConnector rejects. Fixed.
- **A failed region download threw** (server down, error status, bad XML) and an XML declaration in
  front of the document made the loader return nothing without saying why. Both now log a clear error;
  the loader returns no regions for each, and start-up stops with "no region configuration could be
  loaded" instead of a null-reference stack trace.
- **The setup guide's backslash launch line (`--inimaster=..\Halcyon.ini`) works only on Windows.**
  On Linux write `../Halcyon.ini`.
- **A login may now add folders to an account, and repairs a damaged root.** Before it reads the inventory
  skeleton, the login creates any of Favorites, Current Outfit, My Outfits, Received Items, Settings and
  Materials that the account lacks directly under its root, and an account with no root (no folder with a zero
  parent) or two gets one chosen and the stray folders moved under it. Nothing is renamed or deleted, and every
  change is logged at warning level with the agent (brief 27). New rows in `inventoryfolders` only, so the
  website toolkit still reads the account.
- **A recipient's object gets the base and owner permissions their inventory shows, at its first rez.** When an
  object given, sold or delivered is rezzed for the first time, its parts' base and owner masks are cut to the
  item's base and current permissions, not to its next-owner mask, so a recipient who set next-owner permissions
  before rezzing keeps their own. The restrictions an object's contents put on it when it was taken (a no-copy
  notecard inside makes it no-copy) are now written into its parts at that rez, with or without a slam, and the
  base is cut by the item's current mask too (a copy bought or taken from another's object has no copy in its
  current mask and no longer keeps it in its base). The everyone and group masks are not the item's: without a
  slam the parts keep the asset's everyone mask (cut by the item's current mask) and group mask, although the
  item shows both as 0 (as before). The region no longer refuses a permission change on an object it has not yet
  rezzed ("until it has been rezzed in-world by you at least once"). Nothing stored changes format (ADR
  inventory/0002 point 12).
- **A recipient's edit of a coalesced item reaches its objects, and only narrows them.** The slam bit a viewer's
  edit sets is on the item, and the rez used to read it only from each object's own stored block, so the edit was
  stored and ignored. It is read from both now, and each object's next-owner mask (and, under a slam, everyone mask)
  is the intersection of its own and the item's, never replaced by the item's.
- **A viewer's item update keeps the item's type and coalesced flag.** An update that names another inventory type, or
  clears the multiple-items flag bit, no longer changes the stored item (a changed type stopped the slam and a give
  treating an object as one; a cleared bit made a coalesced item rez as a single object and fail). The viewer's other
  flags still apply.
- **A viewer sets an item's group only to a group the agent is in.** `InventoryItemRules` takes the group and the
  group-owned flag from a viewer's item update only for a group the agent belongs to. (Firestorm's item properties
  floater has no control for either: "Share with group" changes only the group mask bits, and the floater sends the
  item's stored group and flag back on every update, which needs no check. The check is for clients that are not
  viewers.) Clearing the group, or the
  flag, is always allowed; the flag is set only for a group the agent is in, and a group-owned item with no group is
  not group-owned. A change to a group the agent is not in is not made: the item keeps its stored group and flag
  together, the rest of the update applies, and the region logs it. The region asks the agent's own client
  (`IsGroupMember`, as the rest of the region does). **The inventory service asks the group data itself (behaviour change,
  brief 38 stage 4):** it reads `osgroupmembership` in the core database, one primary key lookup on `(GroupID, AgentID)`
  with the agent of the capability, and only when an AISv3 item update sets a group other than the stored one or sets the
  group-owned flag (an update that does not touch the group, such as a rename or the viewer echoing the stored group, makes no
  query). A member's group and flag take; a group the agent is not in (a stranger's, one the agent left, a group id of another
  agent's group) is not set: the item keeps its group and flag, the rest of the update applies, and the service logs the ids at
  Info. Clearing is always allowed and asks nothing. **There is no cache**: a member who leaves a group, or is ejected, is refused
  by the next call on every copy of the service (the staleness bound is none; the region's own cache of its client's groups, up to
  30 seconds, is a different check). **A lookup that cannot be made is a refusal, not a yes**: the whole update is answered `503`
  with a fixed body, the log line has ids and the exception's type only, and nothing is stored; the viewer retries. A grid whose
  inventory service has a `core_connection_string` that does not reach `osgroupmembership` (a separate inventory database with no
  core string set) answers `503` to every such update: see [inventory/scaling.md](inventory/scaling.md). The groups' tables are the
  website toolkit's too, and it writes `osgroupmembership`: a member the toolkit adds counts at once. **Leaving a group does not unshare:** an item already
  shared to a group stays shared with it after its owner leaves or is ejected (the check is on setting a group; the owner can still clear it, and cannot set
  it again); the milliseconds between the check and the write are negligible beside that.
- **The same rule applies to an object's group and to a task-inventory item's group (behaviour change).** The region's
  `ObjectGroup` handler (the object's group, owner only as before) and `UpdateTaskInventory` (the group of an item in a
  prim) used to set whatever group the packet named, so a modified client could set any group, one the agent is not in.
  They now follow the item rule, through one helper (`InventoryItemRules.GroupChangeAllowed`, asked of the agent's own
  client by `Scene.MayChangeGroup`): clearing the group is always allowed, sending the stored group back is no change, and
  any other group is set only if the agent is in it. A refused group is logged and the object or item keeps its group; the
  rest of a task item's update applies. Neither packet carries a group-owned flag the region honours (the object
  has no such flag, and the region ignores the one in `UpdateTaskInventory`), so there is nothing more to check. Firestorm's
  group picker lists only the agent's groups, so a viewer user sees no change.
- **Groups are on by default and need no setting; an unreachable group database stops the region (behaviour change, 2026-11-17, brief 38).** With no
  `[Groups]` section, or `Enabled` unset, groups run (FlexiGroups, the `Native` provider) on `[Startup] core_connection_string`; before, the sample's
  placeholder string made groups silently do nothing and a missing section ran a stub with one fake group. A region whose group database cannot be opened at
  start-up now stops with one line that names the setting and the exception's type and never the connection string (set `[Groups] Enabled = false` to run
  without groups); an unknown `Provider`, `Module` other than `FlexiGroups` (the stub module `Default` is removed) or `NativeProviderDBType` other than
  `MySQL` is refused or turns groups off, with a line that says so. After start-up a database that goes away is an Error line once a minute and an alert
  on the five actions that can answer ("Groups are temporarily unavailable. Please try again later."); a read shows nothing. `PriceGroupCreate` of 0 or
  below, `-1` included, is free; only above 0 charges. [groups.md](groups.md).
- **Group checks that follow the viewer's meaning of each power (behaviour change, 2026-11-17, brief 38 stage 3).** A viewer's own
  group floater already stops these; the region now stops a client that does not. (1) The notice list is for a member whose roles have
  "Receive Notices and View Notice History" (`ReceiveNotices`; the Everyone role has it by default) or a god; a notice's detail needs the
  same, and a notice is no longer sent to a member whose roles lack it. (2) The role list and who holds each role are for members and gods; a
  non-member may read a group's profile, as the viewer's group search shows it, and nothing else. (3) Changing what a role may do needs
  `ChangeActions` and changing its name, title or description needs `RoleProperties`; before, `RoleProperties` alone did both. (4) Open
  enrollment and the signup fee need `ChangeOptions` and the charter, insignia and the three list and publish flags need `ChangeIdentity`;
  before, `ChangeIdentity` alone did all of it. In both, the part of a request a member may not make is left as it was and the rest applies.
  (5) The Everyone and Owners roles cannot be deleted. (6) The Owners role is given, or offered with an invitation, only by an owner. (7) A
  role is given only to a member. A grid whose members relied on one of these as it was (a role with `RoleProperties` that also edits powers,
  a manager with `ChangeIdentity` who also opens the group) gives that role the extra power. The website toolkit writes the same tables and is
  not changed by this.
- **A role change reaches the members in the same process at once (behaviour change, brief 38 stage 3).** `NotifyChange` was empty: only the
  one who made a change saw it, and the others at their next relog or region crossing. Every online member in the region process now gets
  their group data again, at most once a second for a group (the first change at once, the rest as one push a second later, so the last state is
  always the one sent), and only when a change was stored: an unauthorised or empty packet announces nothing. Members in another simulator process
  learn at their next group data update (login, region crossing).
- **What a demoted, role-removed or ejected member can still do in another process (a bound, brief 38 review).** A viewer's powers are cached by
  the region process it is logged in to (the client's own map of its groups and their powers, `IsGroupMember`/`GetGroupPowers`) and refreshed
  only by a group data update in that process: at login, at a region crossing, and when a role change is announced *in that process*. The
  announcement does not cross processes, so a member who loses a role, a power or the group (demoted, role deleted, ejected, the group's role edited)
  keeps what they had in a process other than the one that made the change **until they log in again or cross a region border**, however long that
  is. That cached map is what the *permission* side reads: land powers (`LandManagementModule`), object and item group checks (`Scene.MayChangeGroup`,
  `FastConfirmGroupMember`, the object group handlers, group deeding) and the UDP handlers that check the client's cache first. It is longer than the
  30 seconds the scene's own membership cache (`UserMembershipInfo.EXPIRY`) allows the other kind of check, and longer than the group data push's
  bound for what a viewer displays. The group module's own actions (notices, role edits, invitations, ejection, the notice list and detail) read the
  database at each call and do not have this lag. A push across processes is a later design (the shared store of ADR 0032 or the optional broker of
  ADR 0029).
- **A notice's attachment is taken once, by a member who is still allowed to (behaviour change, brief 38 review item 8).** Accepting an
  attachment checks again, at the time of the accept, that the member is still in the group and their roles still have "Receive Notices and View
  Notice History"; a member who left, or lost the power, after the notice was sent is told "You can no longer take this notice's attachment." A
  member takes a given notice's attachment once: opening the notice again and accepting again says "You have already taken this attachment."
  The record of what was taken is kept by the region process (the last 24 hours, at most 10,000), so across processes the rule is **once per
  process** (a member who takes it, moves to a region on another process within the day, and opens the notice again can take a second copy).
  The pending offers are also limited to the newest twenty a member holds and a thousand in all in a process.
- **Group checks added by the stage 3 review (behaviour changes, brief 38).** (1) A role is made, or its powers changed, only with powers the sender
  holds themselves: a power they lack stays as it was (none, for a new role) and the rest of the request applies; the Owners role's powers are the
  owners' to change; assigning a member to a role (and inviting into one) needs the sender to hold every power the role carries, so making an
  all-powers role and joining it gains nothing. (2) The group search lists only groups shown in the list, needs at least three characters, treats
  `%` and `_` as themselves and the text as text (no pattern), and answers at most 100 groups. (3) A group is activated only by one of its members
  (or none, to clear it). (4) An invitation names a role that exists and that the inviter may give; at accept the role must still be there
  ("This invitation is no longer valid."), a failed join is reported as such and not as "You have been added to the group", deleting a role also
  deletes the pending invitations to it and members' selections of it, in one transaction, and a group that cannot have its founder added is not
  left behind. **The Owners role is not given by an invitation**: the invitation row does not record who sent it, so whether the sender is still an
  owner cannot be checked at accept; the invitee joins as a member and an owner gives the role (a recorded inviter needs a new column, an upgrade
  script, and is left for the owner). (5) Messages that arrive from the grid (no client behind them) send no notice and answer no invitation, and the
  message of dialog 210 ("drop this group") is ignored. (6) A notice is stored under the sender's authenticated name, not the name in the message.
  (7) Group names, role names, titles and descriptions, notice subjects and the sender's name are written as one line without control, format
  (bidi override, zero width), unpaired surrogate, private-use or unassigned characters; a notice's body and a charter keep their newlines and lose
  the rest. The one format character kept is the zero width joiner (U+200D), and only between two ordinary characters of which at least one is a
  pictograph (emoji, regional indicator, emoji modifier), a variation selector or a combining mark, so an emoji sequence (a family, a heart on fire)
  or an Indic conjunct survives whole; **between two letters or digits it is dropped** (it is invisible, so "Adm" + joiner + "ins" would read as "Admins"),
  as it is at an end, doubled, beside another format or control character, and past the tenth in one string. (8) Limits: 50 roles, 500 pending invitations and 200 notices for a group (the oldest notices are deleted when the 201st is added; a
  refused role or invitation says why). **Making a group is not limited** by number or by rate (the owner's choice); a resident can found up to the
  100 groups anyone can be in.
- **An instant message to an avatar who is logging out is stored offline, not dropped (bug fix, brief 38 review).** The region marks an agent
  offline in the grid before it takes the presence out of its scene, and a message sent in that moment was handed to the closing client, which
  dropped it, and reported delivered. The message transfer module's two local lookups and the groups module skip a client whose `IsActive` is false,
  so the message goes on to the grid and, there being nobody, to the offline store. A bot's client (`BotClient`) is active while the bot is open and not once it is closed, so an IM to a bot is handed to it (and dropped, as a bot has no inbox) and not stored offline. The same holds for a message that arrives from another region (`grid_instant_message`): for a root presence whose client is closing the handler now answers `FALSE` and hands nothing on, so the sending region looks the agent up again and the message ends in the offline store. A group notice's time stamp is the database's clock too
  (`UNIX_TIMESTAMP()` in the insert), the expiry settings are limited to 0 to 3650 days (anything else is the default), and the purge deletes 500 rows
  a statement so that it does not hold locks against the inserts.
- **Group invitations expire (behaviour change, brief 38 stage 3).** `osgroupinvite.TMStamp` was never read, so an invitation stayed good for
  ever. It is good for `[Groups] InviteTtlDays` (90) now; an older one cannot be accepted or used to join and is deleted. `[Groups]
  NoticeTtlDays` (default 0, keep) can give notices a life as well. No column changes; the toolkit reads neither limit.
- **The viewer is no longer sent an empty group list ahead of the real one (bug fix, brief 38).** The group data update sent an empty
  `AgentGroupDataUpdate` over UDP, then the real one over the event queue; the two are not ordered, and a viewer that handled the empty one
  last showed no groups until its next update (seen in the two-process viewer test). Only the real one is sent now.
- **The export bit in an item's everyone mask follows the in-world rule.** It is kept only while the item's current and
  base permissions have it and its next-owner mask allows modify, copy and transfer, and is cleared when the
  next-owner mask is reduced (as `SceneObjectPart.UpdatePermissions` does); an item edit could set it with
  anything, and the slam wrote it onto the parts at the next rez.
- **A viewer can clear an item's everyone permissions.** The region's UDP `UpdateInventoryItem` read an everyone mask
  of 0 as "no change", so the box could be unticked but stayed ticked; a mask of 0 now means none, as it already did
  for group and next owner. The region and the inventory service apply the same item rules
  (`Halcyon.Data.InventoryItemRules`, ADR inventory/0002 point 3). Two consequences: a viewer's rename of a worn item
  that carries an everyone mask of 0 while the stored one is not 0 is now refused with the worn-item message (it used to
  go through, the 0 being read as "no change"); and a permission change on an object over UDP now stores the slam
  flag (`ObjectSlamPerm`) with the slam bit, where the viewer's own flags used to overwrite the flag. Both the UDP
  senders and the inventory service (AISv3 and the fetch capabilities) send the slam bit and flag only for objects, so a
  viewer sees no difference.
- **A viewer's UDP upload is stored when it completes**, under `UUID.Combine(transaction, secure session)`, whether or not
  the viewer asked for `StoreLocal`; the item update that follows uses that asset instead of storing a copy under a random
  ID. An upload no item ever names is now kept in the asset store. This is what lets a wearable saved through AISv3 find its
  asset (ADR inventory/0002 point 9).
- **An item can no longer be created in another agent's folder.** `CheckedInventoryStorage.CreateItem` refuses a
  destination folder the agent does not own (a viewer could name another agent's folder in `CopyInventoryItem` or
  `CreateInventoryItem`).
- **Folder versions are raised by the database and returned.** A folder move raises the folder it left once
  (it never did) and the folder it entered once (it raised it twice); an item move raises the folder it left too.
  Versions are read as 32-bit numbers, as the column is. Viewers refetch less; the schema is unchanged (ADR
  inventory/0002 point 8).
- **Scripts and notecards are stored with LF line endings only** (HalcyonGrid/halcyon#3, #5). Every save path ends in
  `AssetStore.AddAsset`, which now turns a script's or notecard's `\r\n` into `\n` (and a notecard's `Text length` header to the
  new byte count) before the asset is written. A lone `\r` (an old Mac line ending) becomes `\n` too; the escape `"\r"` written in a script is not a carriage return and is untouched. This is a stored-data
  change by the owner's decision, for assets saved from now on, and it reaches every writer of those asset types, archive loads
  included. Assets already stored keep the CRLF they have: nothing converts on read, and the compiler and the notecard reader
  already ignore the carriage returns, so they still work. Software that reads these assets from the asset store must expect `\n`
  (`TextAssetLineEndingsTests`, `TextAssetSavePathTests`).
- **`llList2ListStrided` with a negative stride reverses the list: a feature, kept on purpose** (owner, 2026-11-16, confirmed 2026-11-19 after the
  Second Life measurement). In Second Life a negative stride is taken as its absolute value and the list is scanned forwards (Measured, 2026-11-19, Second Life
  Server 2026-10-21.39669442371: `llList2ListStrided([1,2,3,4], 0, -1, -1)` is `[1,2,3,4]` and with -2 is `[1,3]`; the LSL wiki's "a stride below 1 is taken as 1"
  is wrong). Halcyon (as OpenSim before it) scans from the last element backwards, taking every `|stride|`th, so the same calls give `[4,3,2,1]` and `[4,2]`. A stride
  of 0 is taken as 1, as in Second Life. The reversal stays as a deliberate Halcyon feature: scripts written against this grid may depend on it. It is pinned by
  `LslParityTests` (the `str-neg-*` cases record both answers; the Second Life answer is an `Explicit` test) (HalcyonGrid/halcyon#113, `docs/issue-triage.md`).
- **Resizer limits differ from Second Life and are kept** (owner, 2026-11-19, after the measurement in `LslScaleReplayTests`). `llScaleByFactor` and `llGetMaxScaleFactor`:
  Second Life refuses a factor that would stretch a linkset past its link-distance limit (a maximum factor of 12.55143 for the measured linkset; the wiki's 54 m rule does
  not reproduce), where Halcyon allows factors up to 32; and Second Life's minimum prim size is 0.01 m (a minimum factor of 0.02 on that linkset) where Halcyon's is
  `MIN_PART_SCALE` (0.001 m, a factor of 0.002). Both are accepted as Halcyon's behaviour; the fixture `Fixtures/lsl-scale.txt` records both answers.
- **A prim's content items report their own everyone mask to the viewer.** The Xfer file of `RequestTaskInventory` (and so the
  contents list of every viewer) reported the everyone mask of every content item as 0, whatever it was, so a viewer showed
  "Anyone" unticked and, because a viewer sends the whole item back with every change, cleared the stored mask on the next
  edit or rename. The file and the `RequestTaskInventory` capability now carry the stored mask. The mask is no secret (it
  is what anyone may do with the item). Scripts read it with `llGetInventoryPermMask` as before.
- **`iwStringCodec` (`halStringCodec`) `"aes"` encrypts with AES-256-GCM** (HalcyonGrid/halcyon#105, ADR scripting/0002). Output now ends with the version marker `:HAL2` (a suffix, so that a combining mark at the start of a `base4096` body cannot disturb it) and is different every time; the `"vector"` is no longer used to encrypt, and text is encrypted as UTF-8, not UTF-16. The length changes: 40 bytes of nonce and tag are added and the padding goes, so short messages get longer and long ASCII text shorter (before encoding, 5 characters go from 16 to 45 bytes, 100 characters from 208 to 140). Ciphertext made by earlier versions still decrypts when the script passes its `"vector"`, for this major release; the script's owner is told, at most once an hour, when that happens. A call can still write the old, insecure CBC format with `"mode", "cbc"` (and a `"vector"`), for software outside Halcyon that has not changed yet. What breaks: scripts that compare ciphertexts or use them as keys or hashes (use a `sha256` hash with a nonce instead); web services and other software that decrypt the old AES-CBC output (they must implement version 2, described in `docs/lsl-string-codec.md`, or be given `"mode", "cbc"` meanwhile); regions on older builds, which cannot read version 2 (and, with the default `base4096` codec, stop the script that tries), so a grid upgrades all its regions before relying on it; fields sized for the old length. Errors in the parameters no longer stop the script; they report on the debug channel and return `""`. `"aes-key"` derives the same keys as before.
