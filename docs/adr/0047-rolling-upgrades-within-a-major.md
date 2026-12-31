# 0047. Rolling upgrades within a major: the databases, then the grid services one copy at a time, then the regions; a minor only adds

- Status: Accepted (2026-11-23), with every recommended answer to its five questions ("The owner's decisions" below). The owner's decisions it rests on are not open: the version is 10.0.0 with no date revision, rolling upgrades within a major are wanted, several regions per process stay, and nothing in 10.x may assume one region per process.
- Date: 2026-11-22
- Decided by: the owner, on acceptance (handoff brief 65 item R2; the design is the worker's)
- Refines: 0032 (the scaling principle is what lets a grid service be rolled; regions stay exempt), 0028 (readiness and the SIGTERM drain are the rolling step), 0017 (the compatibility contract gains a version promise)
- Read with: 0045 (its stages 63c-1 to 63c-4 come in a minor, under the neighbour constraint below), 0034 (the shared store's values are a wire format too)

## Context

Halcyon 10.0.0 follows 0.9.45. The owner set the scheme on 2026-11-22: **major.minor.patch**, no fourth field. A **major** is where the operator has to act: a data migration that cannot be rolled back, a setting, route or column renamed or removed, or processes of two versions that cannot run in one grid. 10.0 is one: an 0.9.x grid stops, upgrades its databases and every process, and starts. A **minor** brings features and schema upgrades that are additive and safe on a live grid. A **patch** brings fixes only: no schema change and no setting change. The owner asked whether a grid can then upgrade from one minor to the next **while it runs**. This record says on what conditions it can, and makes those conditions rules.

What the grid already has for it (read 2026-11-22):

- **The grid services can be rolled.** ADR 0032 makes every process other than a region run as several copies behind a balancer with no affinity; readiness turns 503 first on SIGTERM and the copy drains (ADR 0028 point 5, `shutdown_drain_seconds`, [service-host.md](../service-host.md)); shared state is in MySQL or the shared store (ADR 0034). Replacing one copy at a time is therefore already how a service restarts without a gap, as long as the old and new copies can share the state and each other's callers. The exception is the messaging server, whose presence table is per copy and is rebuilt only by logins ([scaling.md](../scaling.md)): restarting it costs what it costs today.
- **Regions cannot be rolled.** A region is one process's (ADR 0029 point 3, ADR 0032 "What this does not require"). A region process restarts (`POST /v1/process/restart`, exit 63, with a countdown and alerts) or a region is taken offline in one process and brought online in another (`DELETE` and `POST /v1/running-regions`, ADR 0037 stage 2); either way its residents lose it for that time. The simulator has no drain. Today a process runs one region at a time (`409 too_many_regions` on the online route); that is a limit of today's code, not an assumption this record makes.
- **The schema is upgraded by numbered scripts**, `database/upgrades/core/` and `rdb/`, applied once each by `hc-database --upgrade` and recorded in `schema_version` ([database.md](../database.md)). **No process reads `schema_version`**: a process on a database that was not upgraded fails somewhere in the middle. Most scripts add (a table, a nullable or defaulted column, a view, rows with `INSERT IGNORE`). Seven did not, and needed the grid stopped or changed what old code reads: core 2 (`MODIFY` a column's type), core 5 and rdb 1 (`MODIFY` 49 columns to `utf8mb4`), core 6 (a primary key added, a column widened: the table is rebuilt), core 11 (two columns widened), core 15 (rows deleted), core 19 (the name columns to `utf8mb4`: `users` and `regions` copied by MySQL, "run it with the grid stopped").
- **Processes check each other's version once**: the grid server refuses a region whose `major_interface_version` differs (`GridXmlRpcModule`, exact equality). Handoff brief 65 item R1 makes that number the product major, so across a major the refusal is clean and within one it never happens. Nothing else compares versions.
- **Whether a reader tolerates what a newer writer adds was never written down.** It was checked for this record, reader by reader, below.

## Decision

### 1. The promise

**Within a major, a grid upgrades from the previous minor to the current one while it runs, in this order:**

1. **The databases**: `hc-database --upgrade` of the new minor, once (it is not guarded against two runs at once: [scaling.md](../scaling.md)), on the core database and on every region database, while the previous minor's processes run on them.
2. **The grid services, one copy at a time**: the user server, grid server, messaging server, inventory service, Aperture, the offline message service, the grid pages, and any service built later. Each copy is stopped by SIGTERM (readiness first, the drain), replaced and started; the next is touched only when the replaced one answers `/health/ready`. A service run as one copy has a gap the length of its restart; a service run as two or more has none (ADR 0032). The messaging server's restart loses presence as it does today, until presence is shared state.
3. **The regions**, each restarted on the new minor or moved to a process already on it (point 5).

**Rolling back one minor works on the newer schema**, because a minor only adds (point 2): the code goes back in the reverse order (regions, then services); the databases stay as they are, and `hc-database` of the older minor run on them does nothing (it applies only scripts it knows and has not run). Data written through the newer minor's additions is then lost as point 4 says.

What it does not promise: **a step of more than one minor** (a grid on 10.1 goes to 10.3 through 10.2, or stops the grid); **a major** (11.0 starts from the newest 10.x minor, with the grid stopped, as 10.0 starts from 0.9.45); **zero downtime for a region** (point 5). Patches of one minor run together in any mix (they change no format, no schema and no setting). The promise is made from the newest patch of the previous minor, which is what point 6 tests.

### 2. Schema: a minor's scripts are additive and safe on a live grid

**A minor's upgrade script may:**

- create a **new table** (`CREATE TABLE IF NOT EXISTS`, `utf8mb4` as AGENTS.md rule 5 says);
- add a **column** that is nullable or has a default, **last in the table** (no `AFTER`, no `FIRST`: a reader that reads by position, such as the website toolkit's page, keeps its positions), with `ALGORITHM=INSTANT` stated, so that MySQL 8.4 refuses the statement instead of copying the table;
- add a **non-unique index**, with `ALGORITHM=INPLACE, LOCK=NONE` stated, for the same reason;
- create a **new view** (`CREATE OR REPLACE VIEW` of a view no earlier script created);
- insert **new rows** with `INSERT IGNORE` (seed data, as core 20's reserved names);
- check `information_schema` first and choose between a whole statement and `DO 0`, as every script does today.

**A minor's script may not**: drop, rename or change the type, length, character set, collation, nullability or default of anything that exists; rebuild a table (`ENGINE=`, `ROW_FORMAT=`, `FORCE`, `OPTIMIZE`, a primary key, `CONVERT TO`); add a unique key, a foreign key or a trigger to an existing table (an older writer's statement would start to fail); replace an existing view; update or delete existing rows (a backfill is done by the code, as the user server fills `name_skeletons` at start-up after core 20); or build DDL with `CONCAT` (the one thing that needed it, restating a column's own type, is a `MODIFY`). All of that is a **major's**, run with the grid stopped. **A drop happens in the next major**, once the minors between have stopped reading the column: 10.x stops reading, 11.0 drops.

**Where the code writes whole rows, a new column waits.** A writer that names no columns (`insert into estate_map values (...)`, `MySQLEstateData`) fails as soon as the table gains one, and a `REPLACE INTO` resets every column it does not name to its default (core: `inventoryitems`, `estate_settings` in `MySQLEstateData` and `EstateRoutes`, `telehubs`, `LoginHistory`, `cachedbakedtextures`; rdb: `land`, `regionsettings`; the script engine's `StateData` is a local SQLite file of the process, not a shared table). So in 10.x **a new attribute of a row in one of those tables goes in a table of its own keyed by the same id**, which is what the branch already does (`display_names`, `region_environment`, `region_terrain_materials` beside `regionsettings`), until the writer names its columns in an upsert: a table may gain a column from the minor **after** the one in which its last whole-row writer was converted (the previous minor still writes it whole). The `estate_map` insert names its columns before 10.0 (below).

**The script runs on a live grid**, so the minor's `hc-database` sets a short `lock_wait_timeout` for its own session: an `ALTER` that cannot take its metadata lock (a long transaction on the table) fails and is run again, instead of queueing every statement of the grid behind it.

**The rule is enforced by a test, not by review** (`tests/Halcyon.Database.Tests`, built with R3):

- `database/upgrades/majors.toml` records, for each major, the highest script of each series that belongs to that major's own (stop-the-grid) upgrade:

  ```toml
  [10]
  core = 21   # the highest core script at the 10.0 freeze
  rdb = 4
  ```

  Until the 10.0 freeze every new script belongs to 10.0 and its commit raises the line; the freeze commit fixes it, and from then on the line of 10 does not move.
- **Every script numbered above the newest major's line is a minor's** and is checked: split with `SqlScript.Split` (the tool's own splitter), comments removed, and every statement, and every string literal that a `SET @halcyon_sql := IF(..., '<statement>', 'DO 0')` executes, must be one of the allowed forms above (a short grammar: the statement kinds, the stated `ALGORITHM`, a column that is nullable or defaulted and not `AUTO_INCREMENT`, no `AFTER`/`FIRST`, a view name no earlier script created); anything else fails the test with the script, the statement and this record's number. It is a list of what is allowed, not of what is not, so a form nobody thought of fails.
- **A script of the next major says so on its first line**: `-- halcyon-upgrade: major 11`. The test accepts the marker only when 11 is the product major of the build (`VersionInfo`, which R1 ties to the version) and is above the newest major in `majors.toml`; so a destructive script cannot land in 10.x by being marked, and in 11.0's preparation the marked scripts run with the grid stopped. 11.0's freeze adds `[11]` with its line.
- **The rules are tested against history**: run over the scripts at or below 10's line, the checks must reject core 2, 5, 6, 11, 15, 19 and 21 and rdb 1, each for the reason above (a `MODIFY`, a primary key, a `DELETE`; core 21 since the economy part of 10.0 was put into it, a `MODIFY` and a trigger), so that a change to the grammar that stops catching them fails.
- R3 uses the same listing of `database/upgrades/` for its own constants (point 8).

### 3. Wire: within a major every message between processes changes only by addition

**The rules**, for everything one Halcyon process sends another, and for what it leaves in the shared store or a row for another to read:

- **A new field is optional**, and its reader gives the old behaviour when it is absent (the older writer never sends it).
- **A reader ignores a field it does not know.** The table below is where that is true today, and what must change before 10.0 where it is not.
- **A new endpoint, route, XML-RPC method or verb has a fallback**: the caller treats "not there" (a `404`, a `405`, an XML-RPC "method not found" fault, a connection the peer closes) as a peer of the previous minor, and does what the previous minor did. It never reads a missing endpoint as an answer of the new protocol.
- **Nothing changes meaning**: a field's type, unit or values, a route segment, a protobuf field number. A protobuf field number is never reused; a field that is no longer written keeps its number reserved, in a comment, until the next major removes it. A new value of an existing enum or code is sent only to a peer that is known to understand it (it said so, or every reader's handling of an unknown value was checked and is safe); an older reader of protobuf or JSON receives an undefined number without an exception, and what its code then does is the question.
- **A stored value that more than one version rewrites gains no member within a major**: a reader that rewrites a value from what it understood drops what it did not (protobuf-net drops unknown fields when it serializes again, measured below; the admin API's token record is rewritten from three known fields on every refresh). New state goes under a key or in a table of its own. A value written once and never rewritten (a token document, an idempotency record) may gain members.
- **The admin API refuses an unknown member in a request body**, on purpose (`UnmappedMemberHandling.Disallow`: a field the route does not know is refused rather than half-applied). In the R2 order its callers are never newer than it (the regions call the user server's routes and are upgraded after it), and an operator's `halcyon-admin` should be of the older minor, or of the newer one only against processes already upgraded; a newer client against an older process gets `400` for a new field and `404` for a new route, which is the honest answer. Responses are read by name and tolerate new members.

**The readers, checked 2026-11-22.** "Spike" means a throwaway program (not committed) that fed the reader's library what a newer writer would send: protobuf-net 3.4.40, XmlRpcCore 3.2.0.2 with Halcyon's conversion of structs to `Hashtable`, `XmlSerializer` and `System.Text.Json` of .NET 11. Its results: protobuf-net skips unknown fields (scalar, string and nested message), passes an undefined enum number through, does not enforce `IsRequired` on read, and **drops the unknown fields when the object is serialized again**; XmlRpcCore keeps an extra struct member and an extra parameter, and reads a value type it does not know (`i8`, `nil`, `long`) as a string or null without an exception; `XmlSerializer` ignores an unknown element and **throws for the whole document on an enum name it does not know**, flags enums included; `System.Text.Json` ignores an unknown member and accepts an undefined enum number.

| Channel | Reader (file) | Format | Verdict | Before 10.0 |
| --- | --- | --- | --- | --- |
| Region and the grid, user and messaging servers | `XmlRpcWire.DeserializeRequest` and `DeserializeResponse` (`src/Halcyon.Framework/XmlRpcWire.cs`); the handlers index a `Hashtable` by name (`GridXmlRpcModule`, the user server's and messaging server's handlers, `OGS1GridServices`, `GridClient`) | XML-RPC | **Tolerant** (spike): extra members and parameters are kept and ignored; no handler found counts the members or the parameters | nothing |
| Region to region: `/agent2/` PUT and `/object2/` POST | `ProtoBuf.Serializer.Deserialize<AgentPutMessage>` and `<ObjectPostMessage>` (`RESTInterregionComms.cs`), the object inside through Thoosa (`src/Halcyon.Region/Thoosa/`) | protobuf-net | **Tolerant on read** (spike); **lossy when re-written**: an object that crosses on, or is saved, by an older region loses what it did not know (point 4) | nothing |
| Region to region: `/agent/` POST and PUT | `RegionClient.GetOSDMap`, `AgentCircuitData.UnpackAgentCircuitData` | LLSD as JSON | **Tolerant**: an `OSDMap` read by key | nothing |
| The friends list between the user server, the messaging server and a region | `FriendsListRequest`, `FriendsListResponse` (`MessageService.cs`, `OGS1UserDataPlugin.cs`) | protobuf-net | **Tolerant** (spike) | nothing |
| A script's run state, with an object that crosses | `SerializedRuntimeState` (protobuf-net) and `RuntimeStateValidator` (`src/Halcyon.Phlox/VM/`) | protobuf-net | **Tolerant on read**, but the state is checked against the receiving region's own compile of the source only for its bounds: the bytecode no longer travels, and the compile cache (`PhloxConstants.COMPILE_CACHE_DIR`) is keyed by the script's asset alone. A minor whose compiler emits different code for the same source would run a state on code it was not captured on (the validator keeps it from crashing the engine; the script may misbehave) | recommended: a compiler-output version in the cache's key and in the state, and a state of another version starts the script fresh (question 2) |
| Region to inventory service control | `ControlEndpoints.cs` (`ADDCAP`, `REMCAP`, `TEST`) | path segments, no body | **Tolerant by construction**: a new query parameter is ignored; a new verb is a new route with a fallback (`TEST` answers `OK 1`) | nothing |
| Region to Aperture control | Aperture's control routes (`docs/aperture/api.md`), sent by `ApertureControl` | path segments, no body | **Tolerant by construction**, as above. `LIMIT` and `ADDCAP`'s bandwidth come only from a region of the previous minor; they are checked and answered and change nothing, until 11.0 ([ADR aperture/0001](../aperture/adr/0001-downloads-share-one-limit-per-process-not-the-viewers-setting.md)) | nothing |
| Region to the offline message service, and its replies | `OfflineJson` (`src/Halcyon.OfflineMessages/OfflineJson.cs`); `OfflineMessageServiceClient` (region) | JSON, `JsonDocument`, `TryGetProperty` per field | **Tolerant** both ways | nothing |
| A region reading its definitions from the admin API | `RegionLoaderAdminApi.Parse` (`src/Halcyon.Framework/RegionLoader/AdminApi/`) | JSON, `JsonDocument`, by name | **Tolerant** of new members; it requires every member it knows, which an older server always sends | nothing |
| Admin API request bodies | `AdminApiServer.cs` (`UnmappedMemberHandling.Disallow`) | JSON | **Not tolerant, on purpose** (the rule above) | nothing: kept |
| Admin API responses, read by `halcyon-admin` | `AdminCli.cs`, `AdminCli.Operations.cs`, `ApiClient.cs` (`tools/Halcyon.Admin/`) | JSON, `JsonNode` and `JsonDocument`, by name | **Tolerant** | nothing |
| Shared store: inventory registrations, `halcyon:invreg:*` | `RespRegistrationStore.TryParse` (`src/Halcyon.InventoryServer/`) | text `<uuid>:<uuid>` | **Not tolerant**: exactly 73 characters or "not registered". If a minor added anything to the value, every copy of the previous minor would refuse every capability a new region registered, and viewers would lose their inventory for the window | **change**: accept `<uuid>:<uuid>` followed by nothing or by `:` and anything up to the value bound, and ignore the rest; a test |
| Shared store: the registry of messaging servers, `halcyon:msgsrv:*` | `MessageServerStores.Parse` (`src/Halcyon.UserServer/Modules/`) | JSON, `TryGetProperty` | **Tolerant** of new members (1,536 bytes in all: `SharedKeys.MessageServerMaxValueBytes`) | nothing |
| Shared store: admin API token documents and records | `TokenRules.DeserializeDocument`, `DeserializeRecord` (`src/Halcyon.AdminApi/Tokens/`) | JSON, `System.Text.Json` web defaults | **Tolerant** of new members. `PrincipalKind` is a string enum (`JsonStringEnumConverter`, `PrincipalDocument.cs`): a kind an older copy does not know fails the parse and the token reads as absent there (`401`), which fails closed; a new kind is a major's or comes with a fallback. The record is rewritten from its known fields on every refresh (`RespTokenStore`): the rewrite rule above | nothing |
| Shared store: idempotency records, counters, the registry's index | `IdempotencyStore.cs` (JSON, `SET NX`, never rewritten); the throttle and rate counters (integers); `halcyon:msgsrvidx:0` (a sorted set of ids) | | **Tolerant** / no members | nothing |
| Rows in MySQL | every reader reads by column name (the ordinal reads found come with an explicit select list); the writers above | SQL | **Tolerant of a new column on read**. `insert into estate_map values (...)` (`MySQLEstateData.cs`) names no columns and fails when the table gains one; the `REPLACE INTO` writers reset a newer column (point 2) | **change**: `estate_map`'s insert names its columns |
| Configuration | `Halcyon.Configuration` (`src/Halcyon.Framework/HalcyonConfiguration/`) | TOML, environment, command line | **Tolerant**: a key a process does not know is not refused; a removed key is warned about (`ObsoleteSettings`). So a configuration that sets a newer minor's key starts the older minor, which a rollback needs | nothing |
| Object XML: archives, and objects stored as XML before Thoosa | `SceneObjectPart.FromXml` (`XmlSerializer`), `SceneObjectSerializer`; `LandData` | XML | **Not tolerant of a new enum name** (spike): `PrimFlags`, `ScriptEvents`, `ProfileShape`, `HollowShape`, `PhysicsShapeType`, `ParcelCategory`, `ParcelStatus` are written by name, and one the reader does not know loses the whole object. Unknown elements are ignored. Between running regions objects travel as Thoosa protobuf, so this matters for archives only | nothing; the rule: **an archive written by a newer minor is not promised to load in an older one**, and a new member of an enum an XML root type writes is listed with the release (point 4) |

**What must change before 10.0 for the promise to be true from 10.0 on** (anything a 10.0 process reads, it reads for the whole of 10.x): the inventory registration reader, and the `estate_map` insert. Every other reader in the table already ignores what it does not know, or refuses it on purpose.

### 4. What a mixed window may lose: accepted, and listed per release

**Decision: accept the loss and list it in each minor's release notes**, under a heading of its own ("While regions of the previous minor still run"): which stored feature, and what an older region does with it. The rule for a new stored feature is the one the animated-object mark and PBR materials already meet ([upgrading.md](../upgrading.md)): **an older region reads it without harm and saves the object without it**. A stored feature whose loss would harm more than itself (an existing field read differently, an object that no longer loads, a permission that changes) is not a minor's: it waits for a major.

Why not hold a new stored feature off until every region is on the new minor:

- **The window is the operator's, and short**: regions are the last step of point 1, and an operator who moves them (point 5) or restarts them in one sweep makes it minutes. The loss needs an object made or changed with the new feature on a new region, and then saved by an old one: a crossing, a take and rez, or a region rolled back.
- **A viewer sees each region's own features**: a region announces what it supports (`SimulatorFeatures`), so a resident on an older region cannot make the new thing there.
- **A hold-off needs a grid-wide signal Halcyon does not have**: which minor every region runs. Regions are exempt from ADR 0032 and are not counted anywhere by version; the grid server would have to keep that list, every feature would gate on it, and a stuck or forgotten region would hold the feature off for the grid. The other form, a switch the operator turns after the rollout, is ADR 0032 point 3's last resort (an operator has to keep it true), for every feature, for ever.
- **What already exists covers a feature that must wait**: a feature with a setting of its own (as `[AnimatedObjects] Enabled`) can ship turned off in its first minor and on in the next; that is the feature's choice, made in its brief, not a mechanism of this record.

The list includes, for a release that changes it: a new member of an enum an XML root type writes (archives of the new minor do not load in the previous one), a compiler change that makes a script's state start fresh (if question 2 is taken), and any new column written through a table of its own while an older region runs.

### 5. Regions are restarted, not migrated

Residents on a region lose it while it restarts (they are logged out by the countdown or the restart). **Zero downtime for a region is not promised.** Two ways, both existing:

- **Restart in place**: `POST /v1/process/restart` with a countdown, the supervisor starts the new image or binary. The gap is the process's stop and start and the region's load.
- **Move to a process already on the new minor**: start a process of the new minor beside the old one, then `DELETE /v1/running-regions/{id}` in the old process (persists, logs the agents out, deregisters; **deletes nothing**), point the definition at the new process (`PUT /v1/regions/{id}`, its `httpPort` and addresses), and `POST /v1/running-regions` in the new one. The gap is the offline job and the region's load in a process that is already up (shorter by the process's own start; not measured: point 6 measures both). The old process is stopped afterwards.

**Several regions per process stay**, and nothing in this record assumes one: the rolling unit is a process with all its regions, a move is per region, and the schema gate (point 8) is per database. Today the online route refuses a second region in a process (`too_many_regions`), so a move targets a process with no region running; lifting that limit is an addition and may come in any minor.

### 6. The test that makes the promise real

**A container test, `RollingUpgradeComposeTests` in `tests/Halcyon.ContainerTests`, with some processes on the previous minor's images from GHCR and the rest from the build, is a release gate from 10.1 on** (`mise run test:containers:rolling`, in the candidate gates of every minor). It cannot exist before 10.1: there is nothing earlier in 10.x to run against. Its run, in phases:

1. **The previous minor alone**: `halcyon-tools:<previous>` creates the databases; the whole Compose grid on `<previous>` images, with the inventory scale overlay (two copies behind the balancer) and the seed world of the previous release. State is made: an account logged in, inventory items, an offline message waiting for an account that is offline.
2. **The databases**: the build's `hc-database --upgrade` on core and on both region databases while the previous grid serves a viewer that walks and fetches inventory; nothing fails, and the previous processes keep working on the newer schema.
3. **The services, one copy at a time**, each to the build's image, each waiting for `/health/ready`; with one inventory copy new and one old behind the balancer, the viewer's inventory requests reach both.
4. **The mixed window**: `region-a` on the build, `region-b` on the previous minor. Login to each; crossings both ways on foot, flying and in the seed's vehicle; inventory fetch, create and move through each region; an offline message stored through one region and claimed at a login to the other, both ways; an instant message from one region to the other.
5. **The new minor alone**: `region-b` moved to a process of the build (point 5, timed against a restart in place of `region-a`); every check again.
6. **Rollback**: `region-b` and then one service back to the previous images on the newer schema; they start (point 8 never refuses a newer schema of its major) and the checks pass.

**What 10.0 must prepare**, so that 10.1 can build it:

- **Images tagged by version on GHCR**, as `cd.yaml` already pushes them (the version and `sha-<commit>`, never `latest`), the `halcyon-tools` image included, and with R1's split of a release candidate tag into `VersionPrefix` and `VersionSuffix`.
- **The deployment contract of an image stays fixed within the major**: `/config` and its file names, `HALCYON_DATA_DIR` and `HALCYON_CONFIG_DIR`, the `HALCYON__SECTION__KEY` variables, the ports, the health endpoints (ADR 0028, AGENTS.md rules 10 and 11). The 10.1 test runs 10.0 images on 10.1's Compose files and configuration, which is also what an operator does.
- **The seed archives of the release are kept**: `cd.yaml` attaches `region-a.oar`, `region-b.oar` and `manifest.json` from `mise run seed:build` to the release, so that phase 1 seeds the previous grid with its own world (an archive of the newer minor is not promised to load in the older one, point 3). Without them the test makes its own objects and leaves the vehicle out.
- **Nothing in the Compose file changes for it**: every image line already takes `${HALCYON_REGISTRY}` and `${HALCYON_TAG}`, and 10.1 adds an overlay (`compose.previous.yaml`) that sets chosen services to `${HALCYON_PREVIOUS_TAG}`.

### 7. Renames within a major are a two-step

The branch's rule "no compatibility shim for a renamed setting" ends at 10.0. **Within 10.x a rename of a setting, a route or a column is a two-step**: the minor that renames adds the new name and still reads the old one, with one warning that names the new one; the old one is removed in the next major. A column rename is a new column (point 2) that the code writes beside the old one and reads first, and the old column is dropped in the major. A route rename serves both paths. **`LegacyIniConfigSource` stays through 10.x and goes in 11.0**, and so does every other reader that the documents say is kept "for one release" (`aperture.cfg`, the obsolete settings that are ignored with a warning, the inventory control protocol's "an incompatible change adds a route and keeps this one for a release"): in 10.x "one release" means "until 11.0", and the documents say so (question 3).

**The constraint on ADR 0045's stages 63c-1 to 63c-4**, which come in a minor: each must work with a neighbour region of the previous minor, both ways:

- **The new region entered, the old region left**: the update carries no authority epoch (protobuf reads it as 0); 0 means a crossing of today's kind: no provisional root, no forwarded controls, simulated from the root, and it is never compared with an epoch the region holds for the avatar.
- **The new region left, the old region entered**: the old region ignores the epoch and the suspended time (unknown fields). The region entered says it took the epoch in a way an old leaving region ignores (a response header on the `/agent2/` answer, whose status and body stay as they are); **without that acknowledgement the leaving region does what it does today for that crossing**: no forwarding, no cancel, no epoch query, and its release time-out as today. A `404` from the forwarding, cancel or query endpoint is a neighbour that lacks it, **never "epoch unknown"** (which ADR 0045 point 6 answers with a rollback).
- **A crossing that touches an older region ends the epoch's chain** for that avatar: the region that sent to it or received from it forgets the avatar's epoch record, and the next crossing between new regions starts a fresh epoch. Within a mixed window the protection is today's, never less.

> [!NOTE]
> **Correction 2026-12-07 (factual; the rule is unchanged):** a region of 10.0.x does not answer the new crossing calls with a `404`. It answers the forwarding `PUT /agent2/<agent>/<handle>/controls` with a `400`, because it reads the body as an agent update, and a `DELETE` with a `400`, because it has no route for it, and it reads a `GET` on the crossing path as a wait for a presence. The build therefore sends the forwarding, cancel and query calls only to a region that acknowledged the epoch, and counts a `400` or a `404` from them as no answer: never "epoch unknown". The rule above ("never less") holds as written; only the status it expects was wrong.

### 8. The schema gate at start-up (handoff brief 65 item R3)

The rule R3 builds:

1. **Each process declares the lowest core and rdb upgrade it needs.** In 10.0 every process needs the highest script of each series in its own build: one pair of constants in the framework (for example `SchemaRequirements.Core` and `.Rdb`), held by a test to the highest numbers in `database/upgrades/` (adding a script without moving the constant fails the build). Under the order of point 1 the databases are upgraded first, so this refuses nothing the promise needs, and it cannot drift. A process that needs less may declare less, beside the code that needs it; none does in 10.0. Both constants are at least the 10.0 line of `majors.toml` (a 10.x process never runs on less than 10.0's schema).
2. **At start-up, before it listens on its service ports and before any region loads**, the process reads `schema_version` once on each database it opens, for the series it reads there (the core series through the core, inventory and estate connections; the rdb series through the region storage connection; a schema made with `--type both` has both), with the account it runs as (`SELECT` is enough). The level of a series is the highest version **below the first one missing** (a hole counts as not had).
3. **It refuses to start below its level**: one log line that names the series, the level found and the level needed, and says to run `hc-database --upgrade --type core` (or `rdb`); never the connection string, the host, the schema's name or SQL. The exit code is **1**, the configuration code of every Halcyon process: a restart does not help, the operator has to act. On the service host this is a start-up check of its own that exits 1, not the 3 of a failing hosted service.
4. **It never refuses a newer schema of its own major**: a level above its own is accepted silently (that is the rollback).
5. **It refuses a database of a newer major**: `hc-database --init` and `--upgrade` record the tool's product major as a row of `schema_version` (series `major`, version the major, name the tool's version) and `--upgrade` refuses a database whose `major` row is above its own; a process refuses a database whose `major` row is above its own major, with the same exit code. A database with `schema_version` and no `major` row is 10's. This is in 10.0 because only a 10.x binary can carry the check that keeps it off an 11 database.
6. **A database with no `schema_version` table** (an 0.9.x database, or one that was never upgraded) is refused with the same message.
7. **A database that cannot be reached** during the check is handled as the process handles an unreachable database at start-up today; the gate adds no new failure mode for it.
8. **No health probe reads the database** (AGENTS.md rule 10): the gate is a start-up step, finished before `/health/startup` can answer 200, and never repeated by a probe. A region brought online later in a running process opens no new database today, so it is not checked again; a 10.x change that lets a region name a database of its own checks that database when the region is brought online.
9. **Who**: the simulator (a step in `HalcyonBase.RunStartupSteps`), the user server, grid server, messaging server, inventory service, offline message service and grid pages; the instant-message bridge too while it exists. `hc-database` and `halcyon-admin grid init` are the upgraders and are not gated.
10. **Tests**: below the level, equal, newer within the major, a newer major, a hole, no `schema_version` table, no `major` row; and the constants against `database/upgrades/`.

## What this record changes before the 10.0 freeze

The freeze rule (anything to be removed or renamed lands before 10.0) applies to wire tolerance too: what a 10.0 process cannot read, it cannot read for the whole of 10.x.

| Change | Why | Where | Size |
| --- | --- | --- | --- |
| The inventory registration reader accepts and ignores a suffix | the one shared-store value with a strict reader (point 3) | `RespRegistrationStore.TryParse`, a test | small |
| `estate_map`'s insert names its columns | a writer with no column list fails on any new column (point 2) | `MySQLEstateData` | one line |
| The schema gate, the `major` row and its refusal | point 8; only 10.0 binaries can carry it | R3 | one session |
| `majors.toml`, the additive-script test and the marker, the 10.0 line set at the freeze | point 2 | R3, with the gate | in R3's session |
| `hc-database` sets a short `lock_wait_timeout` for an upgrade | point 2: a minor's script runs on a live grid (needed by 10.1's tool; cheap to land with R3) | `SchemaUpgrader` | small |
| The release attaches the seed archives | point 6 | `cd.yaml` | small |
| "For one release" becomes "until 11.0" in the documents and comments that say it | point 7 | `LegacyIniConfigSource`, `ObsoleteSettings`, `docs/configuration-migration.md`, `docs/compatibility.md`, `docs/inventory/api.md`, and wherever else it is written | small (R10) |
| The version promise and the order in the upgrade guide | the owner's scheme | `docs/upgrading.md` (R10) | in R10 |
| Recommended: a compiler-output version in the Phlox compile cache's key and in a script's run state; a state of another version starts the script fresh | point 3, question 2 | `Halcyon.Scripting` (`PhloxConstants`, `StateManager`, `ScriptLoader`), `Halcyon.Phlox` (`SerializedRuntimeState`: a new optional field) | small to medium |

Not needed: any change to the protobuf, XML-RPC, LLSD and JSON readers listed as tolerant, to the Compose file, or to the admin API's refusal of unknown request members.

## Alternatives considered and not taken

- **Hold every new stored feature off until all regions are on the new minor** (point 4): needs a grid-wide list of region versions or a switch the operator turns; not taken, for the reasons there.
- **Carry unknown protobuf fields through an older region** (protobuf-net's `Extensible`, with the unknown bytes kept on the scene object from read to write), so that an older region would not drop a newer stored feature: the snapshot types are built from and into live scene objects, so every one would have to stash and re-attach opaque bytes, and an older region that changes the object (its faces, its links) would keep data that no longer agrees with it. Not taken; point 4's rule ("saves without it") is the safe form.
- **A per-process list of exactly the scripts each needs** instead of the highest in the build (point 8): it would let a process start on a database a few scripts behind, which the order of point 1 never produces, at the price of a constant per process that a test cannot check against the code that uses it. Kept as the option the rule allows ("may declare less"), not the default.
- **A blacklist of destructive statements** instead of the allowed grammar (point 2): most scripts build their DDL in strings, and a list of forbidden words misses the form nobody thought of. Not taken.
- **Version negotiation between processes** (each side announces its minor and the other adapts): additive messages with fallbacks give the same result without a handshake to keep in step, and the one place it matters (ADR 0045's epoch) gets an acknowledgement in the answer it already sends.
- **Zero-downtime regions** (a region handed live from one process to another): it is a migration of a running scene and its viewer circuits, which no part of Halcyon does; ADR 0032 exempts regions for that reason. Not promised.

## Consequences

- Every brief of a 10.x minor states, beside its scaling position, its **upgrade position**: its schema scripts (each additive, or none), its wire changes (each an addition with its fallback), and its row for the release's mixed-window list, or "none".
- `docs/database.md` gains the rules of point 2 and the marker; `docs/upgrading.md` gains the promise, the order and the rollback (R10); each minor's release notes carry the mixed-window list.
- AGENTS.md rule 5 ("stored formats are contracts") is read with point 3: within a major a format changes only by addition.
- R1's `MajorInterfaceVersion`, the product major, keeps the grid server's exact check: two majors never run in one grid, and within one the check never fires.
- The rolling-upgrade test runs for every minor's candidate from 10.1 on; until it is green the minor makes no rolling promise.

## Questions for the owner

1. **Point 4: accept and list the mixed-window loss per release** (an older region reads a new stored feature without harm and saves without it), rather than holding features off until every region is on the new minor? Recommendation: accept and list; a hold-off needs a grid-wide version signal or an operator switch per feature, and the window is short and the operator's.
2. **The Phlox compiler stamp before 10.0** (the compile cache keyed by a compiler-output version, the version in the run state, a state of another version starting the script fresh)? Recommendation: yes. Without it a compiler fix in 10.x that changes the code emitted for existing scripts cannot be detected by 10.0 regions, and a region whose cache was filled by an older compiler would run states captured on newer code; with it the cost is a script restarting once, which the release lists.
3. **The readers documented "for one release"** (`aperture.cfg`, the obsolete settings ignored with a warning, the INI reader): keep them through 10.x, as the owner decided for `LegacyIniConfigSource`, or remove them before 10.0? Recommendation: keep them through 10.x for one rule everywhere; each is small and warns.
4. **A widening (a longer `VARCHAR`, as core 11) in a minor**: forbidden, as point 2 says, or allowed when MySQL does it in place? Recommendation: forbidden; older code may still cut or validate at the old width, so a widening changes behaviour, and it is rare enough to wait for a major or to go in a column of its own.
5. **The seed archives on the release** (point 6), so that the rolling test can seed the previous grid with its own world? Recommendation: yes; it is a step in `cd.yaml`.

## The owner's decisions (2026-11-23)

All five recommended answers, accepted:

1. **The mixed-window loss is accepted and listed in each minor's release notes** (point 4); no new stored feature is held back until every region is upgraded.
2. **The Phlox compiler stamp lands before 10.0** (the compile cache keyed by a compiler-output version, the version in the run state, a state of another version starts the script fresh).
3. **The readers documented "for one release" stay through 10.x** (`aperture.cfg`, the obsolete settings ignored with a warning, the INI reader) and go in 11.0.
4. **A widening (a longer `VARCHAR`) in a minor is forbidden**; it waits for a major.
5. **The seed archives are attached to the release** (a step in `cd.yaml`), so the rolling test can seed the previous grid with its own world.

Done before the freeze when this record was accepted: the inventory registration reader's tolerance and the `estate_map` column list (brief 65 R12), the schema gate, the `major` row, `majors.toml`, the additive-script test and the `hc-database` lock wait (R3). Done on 2026-11-23, after acceptance: the Phlox compiler stamp (`PhloxConstants.CompilerOutputVersion`, in the compile cache's key as `cache/v<N>/` and in a saved state as protobuf field 22; a state of another version starts its script as a new one, and a state with no version counts as version 1; `PhloxCompilerOutputGoldenTests` fails when the compiler's output changes without a bump), the seed archives step in `cd.yaml` (`halcyon-seed-<version>.tar.gz`, a folder `seed/` with the two region archives and the manifest), "for one release" reworded to "until 11.0" where the documents and warnings said it, and a warning from `grid init --emit compose --im-bridge` that the bridge image is not published. Still to do: the version promise and the upgrade order in the upgrade guide (R10).

Done in 10.1 (handoff brief 123 item G4): every `REPLACE INTO` of the table above is an upsert that names its columns (`inventoryitems`, `estate_settings`, `telehubs`, `regions`, `agents`, `LoginHistory`, `avatarappearance`, `botappearance`, `cachedbakedtextures`, `land`, `regionsettings`), and a guard test fails the build when one comes back. So these tables may gain a column from 10.2 on (point 2).

## Amendment 2026-11-24, the owner: a saved state keeps its compiled program

Point 3's rule, recorded above, was that **a state of another compiler-output version starts its script as a new one** (the script loses its variables and its current state). Moving the version from 1 to 2 (the `list.key`
instruction) made that cost real for every script of a 0.9.x install on its first start of 10.0. The owner's question was whether it follows that the old compiled result cannot go on being interpreted as it was saved. It does
not, and **this amendment replaces the drop rule**: the engine keeps interpreting the compiled program a state was saved on, so that a major upgrade (0.9.x to 10.0) and any later compiler change loses no script state.

**The facts.** A saved state holds the program position, the stacks and the globals, not the code. The code is loaded by script asset id from the compile cache (`ScriptEngines/Phlox/cache/v<N>/<prefix>/<asset>.plx`), or compiled
from the asset text by the current compiler. Before the stamp the cache was the flat directory `ScriptEngines/Phlox/cache/<prefix>/<asset>.plx`, which is what a 0.9.x install holds: the compiler, the byte compiler and the
serialisation of a program did not change between that build and the one that became version 1, so a flat entry is a version-1 program in the same file format as `cache/v1/`. A state with no version counts as version 1. Brief 69's
`list.key` instruction only adds: a version-1 program contains none, and the VM runs it unchanged.

**The decision.**

1. **Loading.** A script's saved state is read first, and its version N decides the program: a state of the current version is restored onto the program the loader finds or compiles for the asset, as before; a state of an older
   version N is restored onto **the compiled program of version N**, looked for in this order: already loaded, recently unloaded (in memory), `cache/v<N>/`, and for N = 1 the flat `cache/` directory. The program must pass
   `RuntimeStateValidator` against that state. The state is **not used, and the script starts as a new one on the current compiler's program (logged once at Info, with the item, the version and the reason)**, when: the old program
   is not in the cache or does not read; the validator refuses the state against it; the state is newer than this build's compiler (a downgrade); or N is older than `PhloxConstants.OldestSupportedCompilerOutputVersion` (1).
   **The loader never compiles to fit a state**: an asset is compiled only by the current compiler, for a script that has no state it can use.
2. **Program identity.** The loader's table of loaded programs, its reference counts and its cache of recently unloaded programs are keyed by (asset id, compiler-output version), and the compiled script carries the version
   (`CompiledScript.CompilerOutputVersion`, set by the loader from the directory it read, not serialised), so an old-version instance and a current-version instance of the same asset, two items holding one asset, run side by side.
3. **Saving.** Every saved state (the periodic save, the shutdown save, a take, a crossing) is stamped with **the version of the program the script runs**, not the current compiler's: a script restored on version 1 goes on saving
   version 1, so the next start finds the version-1 program again. A script moves to the current version when its program is replaced: its asset changes (an edit is a reload with no state), it is a new item or a new copy
   (rezzed with no state), or its state is dropped for one of the reasons above. **A reset (`llResetScript`, the viewer's Reset) resets the script in place, on the program it runs**, and does not move it: `llResetScript` happens
   inside the script's own tick, the program is the same asset, nothing a script can observe differs, and a reset that had to fetch and compile first would leave the script stopped whenever the asset service is slow or away.
4. **Crossings and copies.** A state that crosses to another region, or is copied with an object, carries its version; no bytecode travels (brief 64b, `RemoteObjectRules.DropWireBytecode`), so the receiving region applies point 1 with
   its own cache. It will usually find no program of an older version there and restart the script; the Info line of point 1 says so (the program of that version "is not in the cache of this region").
5. **The standing rule, with a guard.** Within a major the VM executes every compiler-output version from `OldestSupportedCompilerOutputVersion` to the current: the instruction set only grows. Bumping `CompilerOutputVersion` no
   longer drops states. A compiler change whose output the VM cannot run the way it ran the old one (an instruction that changes meaning, is removed or renumbered) is a **major-version event**, and raises
   `OldestSupportedCompilerOutputVersion`. The guard: `tests/Halcyon.Phlox.Tests/CompiledV1` holds 40 programs compiled by the version-1 compiler with the record of each run on the version-1 VM, and 12 saved version-1 states with what
   the version-1 build did from them; `CompiledV1Programs` runs every program on the current VM and requires the same record, and fails when an instruction of the version-1 table is removed or renumbered;
   `ScriptLoaderOlderProgramTests` restores the states through the real loader. They stay green for as long as version 1 is supported, and a later bump adds its own fixtures beside these. `PhloxCompilerOutputGoldenTests` and
   `PhloxCompilerStampTests` are unchanged: they still fail when the compiler's output changes without a bump.

**What still falls back to a restart**, and why: the old program is gone (the cache was cleared, a state moved to a region that never ran that asset: the program is not in the saved state and putting bytecode on the wire is
refused); a state crosses to a region without the program (the same); a state is newer than the build reading it (a rollback: it was written by code this build does not have); the state does not fit the program it names. These are
the cases the drop rule covered, and they are now the exception.

**What an operator must not do.** **Do not clear `ScriptEngines/Phlox/cache/` before an upgrade**, and do not delete the flat entries of a 0.9.x install or the `v<N>` directories of older versions while scripts saved on them
may load: the old compiled programs are what the saved states run on. (Before this amendment the old entries were "never read again and can be deleted"; that is no longer so.) Space is the only cost: a program is a few kilobytes.

**What a script can see.** A key literal or a `(key)` value that an old program puts in a list carries no key mark, because the program has no `list.key` instruction: `llGetListEntryType` answers `TYPE_STRING` for it until the script is
recompiled (an edit, or a new copy). That is the owner's no-heuristics rule applied to old code; the text of the entry is unchanged and so is everything else the program does.

## Evidence

- The scripts: `database/upgrades/core/0001` to `0021`, `rdb/0001` to `0004`, and their rows in [database.md](../database.md) (core 5, 6, 11 and 19 on copying tables and stopping the grid); `tools/Halcyon.Database/SchemaUpgrader.cs` (`Apply`: only scripts it knows and has not run) and `SqlScript.cs`.
- The readers: the files named in the table of point 3, read 2026-11-22; the `REPLACE INTO` and column-list writers found by searching `src` (`MysqlStorageImpl.cs`, `MySQLEstateData.cs`, `EstateRoutes.cs`, `MySQLUserData.cs`, `MySQLRegionData.cs`).
- The spike, 2026-11-22: a throwaway console program against protobuf-net 3.4.40, XmlRpcCore 3.2.0.2 (with the conversion `XmlRpcWire` applies), `XmlSerializer` and `System.Text.Json` on .NET 11, not committed; its results are in point 3.
- The services' rolling: ADR 0028, 0032 and 0034, [service-host.md](../service-host.md) (the drain, the exit codes), [scaling.md](../scaling.md) (the messaging server's presence, `hc-database` not guarded against two runs).
- The regions: ADR 0037 stage 2, [admin-api.md](../admin-api.md) ("A region offline and online": deletes nothing, `too_many_regions`).
- The images and the test grid: [containers.md](../containers.md), `deploy/compose/compose.yaml`, `deploy/docker/docker-bake.hcl`, `.github/workflows/cd.yaml`.
- The version check: `GridXmlRpcModule` (`major_interface_version`), `VersionInfo.MajorInterfaceVersion`.
- ADR 0045 (the epoch, the forwarding window, point 6's rollback on "unknown") for point 7's constraint.
