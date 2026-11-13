# 0017. A compatibility contract with the operator tooling around Halcyon

- Status: Superseded by 0018 (the findings stand as evidence; the "contract" is now a set of canary tests, and breaking changes are allowed)
- Date: 2026-11-12
- Refines: 0016 (points 5 and 7), and constrains the replacement of `hc-database` and `aperture`

## Context

Halcyon is not run on its own. Grids run it with tooling the project does not own. The first such toolkit the owner asked to support is a public-domain, community-maintained **website toolkit** for Halcyon grids, written in VB.NET for IIS or a Linux web server, built for an online school's 3D learning environment, and the way most grids are set up today. Its source (version 0.9.7) and setup documents were read on 2026-11-12. It does not use any Halcyon library or API. It works through the database and through files, and what it relies on is therefore the de facto public interface of Halcyon, whether or not anyone wrote it down:

1. **The grid database schema, read and written directly.** The website's SQL touches these tables of the grid database, all of which have columns identical to the base schema in `bin/halcyon-core-base.sql` / `halcyon-rdb-base.sql` (compared column by column, 17 tables): `users`, `agents`, `osagent`, `regions`, `regionsettings`, `land`, `prims`, `primitems`, `inventoryfolders`, `inventoryitems`, `userfriends`, `userpreferences`, `offlines`, `events`, `osgroup`, `osgroupmembership`, `osgrouprolemembership`, `osrole`, `economy_transaction`, `economy_totals`. It **writes** `users`, `inventoryfolders`, `inventoryitems` and `userpreferences`: it registers accounts by inserting a `users` row whose `passwordHash` is `md5(md5(password) + ":" + passwordSalt)`, creates the starting inventory folders itself, resets a password by updating the hash and salt, and blocks an account with `passwordHash = 'NoPass'` or `email = passwordSalt`. It keeps its own tables (`regionxml`, `serverhosts`, `serverports`, `usereconomy`, `accountbal`, page tables) in a separate `mysite` database.
2. **Region definitions served over HTTP.** Each region is started with `region_info_source = "webserver"` and `regionload_webserver_url = "<site>/Regxml.aspx?Port=[Port]"`, and the website returns `<Regions><Root><Config sim_UUID="…" sim_name="…" sim_location_x="…" internal_ip_port="…" external_host_name="…" master_avatar_uuid="…" …/></Root></Regions>`, built from its `regionxml` table. This is read by `OpenSim/Framework/RegionLoader/Web/RegionLoaderWebServer.cs`.
3. **Command-line switches and layered ini files.** Windows launchers run `Halcyon.bat --inimaster=..\Halcyon.ini --inifile=Region.ini`: a shared master file with a per-region override, both placeholders (`%RegionServerIP%`, `[Port]`) replaced by the operator's scripts before use.
4. **The three grid servers and their XML files** (`GridServer_Config.xml`, `UserServer_Config.xml`, `MessagingServer_Config.xml`), run from the same release.
5. **`hc-database --init --type=core --host=… --schema=… --user=… --password=…`** to create the grid database, then SQL `grant` statements for a limited user.
6. **`aperture`**, configured by `aperture.cfg`, on port 8000 of each region server, and WHIP (`Whip.zip`, `WhipUbuntu.zip`).
7. **The economy** through `AvatarCurrency` and the `economy_*` tables, with a bank account configured in `[Economy]`.

On 2026-11-12 the modernization branch had changed none of the schema (the SQL files are untouched) and had kept the web region loader, so nothing is broken yet. Several decisions already taken, however, would have broken this toolkit: ADR 0016 planned to convert region definitions to TOML with only a one-release fallback for the XML a website serves, and to rename `inifile` and `inimaster` with only a warning period for the old forms; brief 05 planned to replace `hc-database.exe` with a POSIX shell script, which does not run on the Windows servers this ecosystem is built on.

## Decision

The following is the **operator-facing contract**. A change to any item is a breaking change: it needs its own ADR, a release note, and, where it can be done, a compatibility path. Tests for each item live in the repository (brief 09), so a breaking change fails a build instead of surprising an operator.

1. **Database schema is public API.** The tables and columns above (and any others the compatibility guide later lists) are stable. Changes are additive only (new nullable or defaulted columns, new tables). Removing, renaming or changing the meaning of a column needs a major-version decision. The simulator must keep accepting rows created by external software in the documented formats, including the MD5 password scheme and the `NoPass` and `email = passwordSalt` account-state markers. A stronger password scheme, if wanted, is added alongside: verify the old hash, upgrade it on successful login.
2. **The XML region format served over HTTP is a protocol, and is permanent.** The `<Regions><Root><Config …/>` document, its attribute names, unknown attributes ignored, `region_info_source = "webserver"` and `regionload_webserver_url` keep working with no deprecation. Region definitions on disk move to TOML (ADR 0016) but the simulator also reads the same XML from files without a removal date. This refines 0016, point 7.
3. **The legacy switches and file-layering semantics stay.** `--inimaster=`, `--inifile=` and `-inifile`, with `=` or a space, double or single dash, keep working and keep their meaning (master first, override second). They may be joined by new names, and a one-line notice may suggest them, but they are not removed. Old `.ini` files continue to load through the legacy reader for at least the transition release (0016, point 6); templates with unreplaced placeholders such as `%RegIntIP%` or `[Port]` must convert (quoted as strings) and typed getters must accept numeric text, which ADR 0016 already requires. This refines 0016, point 5.
4. **The grid servers and their XML files are unchanged.** `*_Config.xml` stays as it is; moving them is not part of the configuration rework. This replaces 0016, point 7's "only if they turn out to use the same machinery".
5. **`hc-database` is replaced by a cross-platform .NET tool built from source in this repository**, with the **same command line** (`--init`, `--type core|rdb`, `--host`/`-h`, `--schema`, `--user`/`-u`, `--password`/`-p`, `--port`, `--opt=value` and `--opt value`), shipped in the release archives for Windows and Linux. It is a replacement for a Windows binary of unknown source, not a new feature: the prebuilt `hc-database.exe` is removed from `bin/`. A mise task wraps it for development.
6. **`aperture` and WHIP stay separate projects**, documented with where to get and how to configure them. Their config files are not Halcyon's to change.
7. **Economy** behaviour and its tables are part of the contract in the same way as item 1.
8. **A compatibility guide**, `docs/compatibility.md`, lists this contract, how it is tested, and, for the toolkits known to depend on it (this one for now), the minor alterations an upgrade needs (for example converting `Region.ini` templates, or replacing `hc-database.exe` with the new tool in setup scripts). It is written for toolkit authors and operators.

## Consequences

- Some of the freedom of a "go for broke" modernization is deliberately not used: the database and the region XML protocol stay as they are, because every grid website and every grid running them would have to change in lockstep with the simulator, and the people who maintain those websites are not in the room. The configuration file format, which only operators touch, is the right place to break.
- Contract tests add a small, permanent cost, and make accidental breakage visible.
- The toolkit is not Halcyon's to fix. Where an upgrade needs a change in it, the guide says exactly which, and the owner may choose to tell its author (the toolkit's site says the author has not decided where to publish the source, so there is no repository to send a patch to).
- Anything not on this list remains free to change.

## Evidence

- The toolkit: the site, version 0.9.7 (84 VB files; `Register.aspx.vb` for the account insert and password formula, `ConfirmReset.aspx.vb`, `Administration/UserSelect.aspx.vb` for the account-state markers, `RegXML.aspx.vb` for the region XML, `Web.Config` for the two databases) and its documents (`HalcyonGridSetup.txt` for the launch line, `Region.ini` template, `hc-database` command and port plan; `the toolkit's schema dump` and `the toolkit's site schema dump` for its schemas), all read on 2026-11-12.
- Table and column comparison between `the toolkit's schema dump` and `bin/halcyon-core-base.sql` / `halcyon-rdb-base.sql`, 2026-11-12: identical for every table the website uses.
- `OpenSim/Framework/RegionLoader/Web/RegionLoaderWebServer.cs`; `InWorldz/Halcyon/ConfigurationLoader.cs`; `OpenSim/Region/CoreModules/Avatar/Currency/AvatarCurrency.cs`.
- Related: assets/0001 (WHIP), inventory/0001 (inventory storage), 0016 (configuration), handoff briefs 05, 07 and 09.

## Corrections (2026-11-13)

Building the canary tests (brief 09) re-derived the table list from the toolkit's SQL and compared its schema with this repository's. Three statements above were wrong:

- **The count.** The list in Decision, point 1 names 20 tables, not 17. Re-derived (every `from`, `join`, `into`, `update` and `delete from` target in the site, intersected with the tables of its `the toolkit's schema dump`), the toolkit uses **22**: also `estate_map` and `estate_settings`. It also *writes* `agents`, `osagent`, `osgroupmembership`, `osgrouprolemembership` and `offlines`, not only the four tables named.
- **"Identical columns".** Three are not: `land.LandFlags` is `int unsigned` here and `int` there; `offlines.binaryBucket` is `varchar(45)` here and `varchar(80)` there; `prims.PassTouches` is `tinyint(1) NOT NULL DEFAULT 0` here and `tinyint(4) DEFAULT NULL` there.
- **One database.** The toolkit keeps everything in a single database (`mydata`). `halcyon-core-base.sql` and `halcyon-rdb-base.sql` split it: `land`, `prims`, `primitems` and `regionsettings` are in the region schema. The toolkit joins `regions` to `land` in one query, so a grid that runs it needs both schemas loaded into the one database.

`tests/Halcyon.IntegrationTests/OperatorTooling/SchemaContract.tsv` records the 22 tables with this repository's column types, and `docs/compatibility.md` lists what else the canaries found.
