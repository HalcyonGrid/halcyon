# Upgrading

What an operator does, and what they will notice, when they move a grid to a newer Halcyon. Each deliberate change to something an operator, or the tooling an
operator runs, can see adds an item here in the same commit as the change ([compatibility.md](compatibility.md) is the list of what that tooling depends on; the
release notes name each item). After the version scheme and the steps every upgrade has, the page holds the guide from 10.0.x to 10.1.0, the changes a script sees in 10.1.0 and the items of 10.1.0, then the patch guide to 10.0.1, and then the guide from 0.9.45 to 10.0.0, the changes a script sees in 10.0.0 and the items of 10.0.0, newest first inside each release. This page started with the notecard item below; changes made before it are in
[compatibility.md](compatibility.md) and [configuration-migration.md](configuration-migration.md) until they are moved here.

## What a version number promises

A Halcyon version is `major.minor.patch` and nothing else (no revision, no date). It is what a script reads with `llGetEnv("sim_version")`, what a viewer is told, and what a process reports.

- **Major (`10.0.0` to `11.0.0`): the operator has to act.** A data migration that cannot be rolled back, a setting, route or column renamed or removed, or processes of two versions that cannot run in one grid. Moving to a new major means stopping the grid, upgrading every process and the databases, and starting it again. 10.0 is one: a grid of the old `0.9.x` line stops, upgrades every process and the databases, and starts. A region and a grid server of different majors refuse each other (below).
- **Minor (`10.0.0` to `10.1.0`): features, and database upgrades that only add and are safe on a live grid.** A grid upgrades to the next minor **while it runs**, in this order ([ADR 0047](adr/0047-rolling-upgrades-within-a-major.md)): the databases first (`hc-database --upgrade` once on the core database and on every region database, while the previous minor's processes keep running on them); then the grid services one copy at a time (the user server, grid server, messaging server, inventory service, Aperture, the offline message service and the grid pages: each is stopped by SIGTERM, which drains it, replaced, and the next is touched only when the replaced one answers `/health/ready`; a service run as one copy has a gap the length of its restart, a service run as two or more has none); then the regions, each restarted on the new minor or moved to a process already on it (a region is restarted, never migrated, and its residents lose it while it restarts). **Rolling back one minor works on the newer schema**, because a minor only adds: put the code back in the reverse order and leave the databases. What a mixed window may lose is listed in each minor's release notes (an older region saves an object without a feature it does not know). What it does not promise: a step of more than one minor (10.1 to 10.3 goes through 10.2, or stops the grid), a major (11.0 starts from the newest 10.x minor with the grid stopped, as 10.0 starts from 0.9.45), and zero downtime for a region. The container test that runs the promise (`RollingUpgradeComposeTests`, `mise run test:containers:rolling`) exists from 10.1, when there is an earlier 10.x to run against, and is a gate of every minor's candidate; **10.0.0 stated the promise before there was a release to test it against.**
- **Patch (`10.0.0` to `10.0.1`): fixes only.** No database change, no setting change.

Anything that is to be removed or renamed lands in a major: after 10.0, a removal costs 11.0, and additions may come in any minor. **Deprecations** follow the same rule: the `iw` functions and `IW_` constants are deprecated in the script documentation and are removed on or after 11.0, never in a 10.x release; `LegacyIniConfigSource` (the reader of the old `.ini` files), `aperture.cfg` and the settings that are ignored with a warning are read through all of 10.x and removed in 11.0. A rename inside 10.x is a two-step: the minor that renames reads both names and warns about the old one, the next major drops it.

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
3. **Read the steps below and the release notes** of the release you are going to, then start the grid servers and the regions.

## Upgrading from 10.0.x to 10.1.0

**10.1.0 is a minor, so the grid is upgraded while it runs** ([ADR 0047](adr/0047-rolling-upgrades-within-a-major.md), and "What a version number promises" above): processes of 10.0.x and of 10.1.0 run together in one grid, in any mix, for as long as the upgrade takes. A region and the grid server accept each other because the interface version is the product's major, 10, in both. Start from the **newest 10.0 patch**: the promise is made from it. A step of more than one minor is not promised (a grid on 10.1 goes to 10.3 through 10.2, or is stopped). The order is the databases, then the grid services one copy at a time, then the regions; each step says what to run and links the item further down that holds the detail. A citation such as [row 134](compatibility.md) is the row of [compatibility.md](compatibility.md) that lists what operator tooling or a script depends on at that step.

Nothing in the configuration has to change: a minor only adds settings, each with a default, and a process ignores a key it does not know, so one configuration file serves 10.0.x and 10.1.0 while they run together and for a rollback.

### 1. Before you start

1. **Back up the databases** (the core database and each region database). A minor's database scripts only add, so the backup is not what a rollback needs, but it is what you want if something else goes wrong.
2. **Have the previous release's images or binaries at hand** for a rollback: container images are tagged by version, never `latest`.
3. **Do not clear the script compile cache** (`ScriptEngines/Phlox/cache/`), as for 10.0: the compiler-output version is unchanged in 10.1.0, so no saved script state restarts ([the compiler-output item](#scripts-carry-a-compiler-output-version-a-saved-script-state-keeps-running-on-the-program-it-was-saved-on-adr-0047), [row 68](compatibility.md)).

### 2. The databases

Run `hc-database --upgrade` of **10.1.0**, once on the core database and once on every region database, while the grid still runs on 10.0.x (the commands are in "Every upgrade" above):

```sh
./hc-database --upgrade --type core --host localhost --user root --password secret
./hc-database --upgrade --type rdb --schema halcyon_rdb --host localhost --user root --password secret   # every region database
```

It applies the numbered scripts the database has not had and says so when there is none. **10.1.0 has one for the region databases, `rdb` 5**: it adds the table `primitem_acquired` for the time an item came to a prim ([the new-time item](#lsl-llgetinventoryacquiretime-is-new-and-the-time-an-item-came-to-a-prim-is-stored-run-region-upgrade-5-handoff-brief-123-item-b1b), [row 142](compatibility.md)); the core database has none. **A minor's script only adds** (a table, a nullable or defaulted column last in a table, a non-unique index, a new view, seed rows: [database.md](database.md#what-a-minors-script-may-do)), so the 10.0.x processes keep working on the upgraded database. The tool sets a lock wait of 10 seconds for its own session, so a statement that cannot get its lock (a long transaction has the table open) fails instead of holding up the grid: nothing is recorded, and running it again is safe. It is not guarded against two runs at once. Run it **before** the processes of 10.1.0 start: a process refuses to start, with exit code 1, on a database that lacks a script its build needs ([database.md](database.md#the-schema-gate-a-process-does-not-start-on-a-database-it-was-not-built-for)).

### 3. The grid services, one copy at a time

Replace the user server, the grid server, the messaging server, the inventory service, Aperture, the offline message service and the grid pages, **one copy at a time**: stop the copy with SIGTERM (readiness turns 503 first and the copy drains, `shutdown_drain_seconds`), start the new one, and touch the next copy only when the new one answers `/health/ready`. A service run as two copies or more has no gap; a service run as one copy has a gap the length of its restart; **the messaging server's presence is rebuilt only by logins**, so restarting it costs what it has always cost ([scaling.md](scaling.md)). The 10.0.x regions keep using the 10.1.0 services meanwhile, and the 10.1.0 regions use whatever mix is up: a new field is optional and a reader ignores one it does not know ([ADR 0047](adr/0047-rolling-upgrades-within-a-major.md) point 3). Under Compose or Kubernetes this is a rolling update of each service with the new image tag. 10.1.0 upgrades the libraries under the services and the regions (the XML-RPC reader, the viewer protocol library, the protobuf library, the imaging library) with every byte they write and every stored form unchanged, which is what lets the two minors run together: [the libraries item](#libraries-upgraded-with-the-wire-and-the-stored-formats-unchanged-skiasharp-4-corej2k-242-xmlrpccore-4-libremetaverse-350-and-protobuf-net-3451-handoff-brief-123-item-d1).

### 4. The regions

A region is **restarted, never migrated**, and its residents lose it while it restarts; there is no drain. Two ways ([admin-api.md](admin-api.md), `halcyon-admin`):

- **Restart in place**: `POST /v1/process/restart` with a countdown (a restart ends the whole process and every region in it, exit code 63) with the 10.1.0 image or binary in its place. The gap is the process's stop and start and the region's load.
- **Move to a process that is already on 10.1.0**: start a process of 10.1.0, take the region offline in the old one (`DELETE /v1/running-regions/{id}`: it saves, logs the agents out and deregisters, and **deletes nothing**), point the region's definition at the new process (`PUT /v1/regions/{id}`: its port and addresses), and bring it online there (`POST /v1/running-regions`). A simulator process with no region definition does not start, so the new process is started after the region is offline and not before. **Restart the neighbours of a region you moved**: a region keeps the address it last had for a neighbour for up to 15 minutes and does not drop it when that neighbour announces itself again, so until then it keeps calling the old address ([containers.md](containers.md#the-rolling-upgrade-test) has the finding). Restarting the neighbours is what a rolling restart of the next regions does anyway.

A region on 10.1.0 simulates the contacts of a physical scene a little differently from one on 10.0.x (a vehicle that crosses from one to the other, a stack that is carried across): [the physics item](#physics-joltphysicssharp-230-jolt-570-contact-rich-scenes-move-a-little-and-each-region-owns-its-job-pool-handoff-brief-123-item-d1-part-2-adr-physics0010), [row 141](compatibility.md). Walking, running and climbing are the same on both. A 10.1.0 region starts a job pool of its own for its physics and holds up to 8 threads for it (half the processors the process may use), so a process with many busy regions uses more threads than before; they cost only their stacks when idle.

### 5. While regions of the previous minor still run

What a mixed window loses or shows differently, listed for this release ([ADR 0047](adr/0047-rolling-upgrades-within-a-major.md) point 4). **Beyond the time an item came to a prim, no object, parcel, estate, profile, inventory or script data is written in a new form by 10.1.0**, and no setting, route or message is needed by it (the one database script is step 2's), so nothing is lost beyond what is listed here:

- **A script that uses a name new in 10.1.0 does not compile on a 10.0.x region** (the constants and `llHTTPRequest` options of [the new names item](#lsl-new-names-and-what-changed-llgetagentinfo-and-the-sculpt-type-of-an-animated-mesh-now-answer-handoff-brief-123-item-b1), [row 139](compatibility.md)). The source is compiled where the script arrives: a script that arrives in a 10.0.x region (an object that crosses, or is taken and rezzed there) is compiled from its source when that region has no program of its own for it, and the source holds a name that region does not know, so the script does not run there. A script that does not use a new name is not affected.
- **A script that calls `llGetInventoryAcquireTime` does not compile on a 10.0.x region** (it is new, function table 626: [the new-time item](#lsl-llgetinventoryacquiretime-is-new-and-the-time-an-item-came-to-a-prim-is-stored-run-region-upgrade-5-handoff-brief-123-item-b1b), [row 143](compatibility.md)), and **the time an item came to a prim is lost when an object is saved or crosses through a 10.0.x region**: that region reads the object without harm and writes it without the time (the XML element and the Thoosa member are unknown to it). The table in the region's database is not touched by it, so an item that stays in an object stored by a 10.0.x region keeps its time when a 10.1.0 region loads it again; an item that crossed through a 10.0.x region answers its creation date from then on ([row 142](compatibility.md)).
- **`VEHICLE_FLAG_BLOCK_INTERFERENCE` is kept in the vehicle's stored flags as one more bit.** A 10.0.x region carries the bit in the flag word and nothing there reads it, so a rider's attachments can push the vehicle on that region.
- **Scripts answer as the region they are on answers**: `http_response` has no `HTTP_BODY_TRUNCATED` entry, a bad option still throws and `HTTP_*` options 7 to 9 fail the request there, `changed` has no `CHANGED_RENDER_MATERIAL` and `llGetAgentInfo` has no `AGENT_AUTOMATED` or `AGENT_AUTOPILOT`, and a script's write of an animated mesh's sculpt type still stores the sphere type and the flag as before ([rows 134 to 138, 144](compatibility.md)).
- **A vehicle or a pile that crosses** between a 10.1.0 and a 10.0.x region is simulated by each as that region's engine does ([row 141](compatibility.md)).

### 6. Verification

1. Every service copy answers `/health/ready`, and the start-up log and `show version` of each process say `10.1.0` (a script reads it with `llGetEnv("sim_version")`).
2. Log in, walk, fly and cross a region border on foot and in a vehicle, in both directions, between a 10.1.0 region and a 10.0.x one while both run.
3. Fetch, create and move an inventory item through a 10.1.0 region and through a 10.0.x one.
4. An instant message sent to an agent who is offline is stored through one region and delivered at the login through the other, both ways.

### 7. Rollback

Rolling back one minor works on the newer schema, because a minor only adds ([ADR 0047](adr/0047-rolling-upgrades-within-a-major.md) point 1): put the code back **in the reverse order**, the regions first (restarted on the 10.0.x image, or moved back to a process of it) and then the grid services one copy at a time, and **leave the databases as they are**. `hc-database` of 10.0.x run on them applies nothing, and a 10.0.x process never refuses a newer schema of its own major. The configuration of 10.1.0 starts 10.0.x unchanged. What 10.1.0 stored through its additions is lost as [step 5](#5-while-regions-of-the-previous-minor-still-run) says. After you move a region back to a process at another address, restart its neighbours (step 4).

## What 10.1.0 changes for a script

Every change a script can see, grouped, one line each, with the item that holds the detail. **A script that has been saved keeps running**: one function is new in 10.1.0 (`llGetInventoryAcquireTime`, [row 143](compatibility.md)), and the compiler-output version is unchanged, so a saved script state goes on from where it was ([the compiler-output item](#scripts-carry-a-compiler-output-version-a-saved-script-state-keeps-running-on-the-program-it-was-saved-on-adr-0047), [row 68](compatibility.md)). What changes is what a few calls and events answer, and which names a recompile accepts.

### The version a script reads in 10.1.0

- `llGetEnv("sim_version")` is `10.1.0`; `short_version` and `long_version` are `Halcyon 10.1.0`; `DATA_SIM_RELEASE`, the `llHTTPRequest` user agent (`Halcyon LSL/10.1.0 (Mozilla Compatible)`) and the status replies carry the same. A check that reads the minor as 0 needs rewriting ([row 59](compatibility.md)).

### New constants and options

- **Seventeen constants are new**: `OBJECT_LOCKED` and `OBJECT_SELECT_COUNT` for `llGetObjectDetails`, `AGENT_AUTOMATED` and `AGENT_AUTOPILOT` for `llGetAgentInfo`, the sensor types `AGENT_BY_LEGACY_NAME` and `AGENT_BY_USERNAME`, `MASK_COMBINED`, `PRIM_PROJECTOR`, `PRIM_SCULPT_TYPE_MESH`, `PRIM_SCULPT_TYPE_MASK`, `PRIM_SCULPT_FLAG_ANIMESH`, `CHANGED_RENDER_MATERIAL`, `VEHICLE_FLAG_BLOCK_INTERFERENCE`, `HTTP_BODY_TRUNCATED`, and the `llHTTPRequest` options `HTTP_USER_AGENT`, `HTTP_ACCEPT` and `HTTP_EXTENDED_ERROR` ([item](#lsl-new-names-and-what-changed-llgetagentinfo-and-the-sculpt-type-of-an-animated-mesh-now-answer-handoff-brief-123-item-b1), [row 139](compatibility.md)). A script that uses one does not compile on a 10.0.x region while regions of both run.

### New function

- **`llGetInventoryAcquireTime(item)`** answers when an item came to this prim, as `YYYY-MM-DDThh:mm:ssZ` in UTC ([item](#lsl-llgetinventoryacquiretime-is-new-and-the-time-an-item-came-to-a-prim-is-stored-run-region-upgrade-5-handoff-brief-123-item-b1b), [row 143](compatibility.md)). A script that uses it does not compile on a 10.0.x region while regions of both run.

### Answers that changed

- **`http_response`** carries `[HTTP_BODY_TRUNCATED, n]` in its metadata when the body was cut by `HTTP_BODY_MAXLENGTH` (it was an empty list), and the cut falls between characters ([item](#lsl-llhttprequest-has-three-new-options-http_response-says-where-a-body-was-cut-and-a-bad-option-fails-the-request-handoff-brief-123-item-b1), [row 134](compatibility.md)). **A bad `llHTTPRequest` option** (a value that is not an integer where one is needed) fails the request, with the null key, or with a key and a status 472 answer when `HTTP_EXTENDED_ERROR` is asked for; it threw an exception before ([row 135](compatibility.md)).
- **`changed`** reports `CHANGED_RENDER_MATERIAL` (4096) when a face's render material or its override changes ([item](#lsl-new-names-and-what-changed-llgetagentinfo-and-the-sculpt-type-of-an-animated-mesh-now-answer-handoff-brief-123-item-b1), [row 136](compatibility.md)). **`llGetAgentInfo`** sets `AGENT_AUTOMATED` for a bot and `AGENT_AUTOPILOT` during a click-to-walk ([row 137](compatibility.md)). **A read of the sculpt type of an animated mesh** has `PRIM_SCULPT_FLAG_ANIMESH` (32) set: mask it with `PRIM_SCULPT_TYPE_MASK` before comparing ([row 138](compatibility.md)).
- **`llSetPrimitiveParams` of an animated mesh**: a sculpt type read as 37 and written back stays a mesh (5) that is still animated, where it was stored as 33 (a sphere sculpt with a stray bit); a write of `PRIM_SCULPT_TYPE_MESH` on a prim that is a mesh stays a mesh, where it became a sphere sculpt ([item](#lsl-llgetinventoryacquiretime-is-new-and-the-time-an-item-came-to-a-prim-is-stored-run-region-upgrade-5-handoff-brief-123-item-b1b), [row 144](compatibility.md)).
- **`llSendRemoteData`** shows other error text for an answer that is well-formed XML with a value that does not parse, or that is nested more than 128 elements deep or longer than 10 MiB ([item](#llsendremotedata-a-malformed-answer-gives-other-error-text-xmlrpccore-4-handoff-brief-123-item-d1-part-3), [row 140](compatibility.md)).

### Physics

- **A scene with many contacts moves a little differently**: a vehicle's turn, a stack, a pile, a rolling object (a car's circle is 0.01 m wider in 19 m, a pile of cubes settles in another arrangement). An avatar's walking, running and climbing are identical. A script that applies a fixed number of force to such a scene is not supported, as in 10.0 ([item](#physics-joltphysicssharp-230-jolt-570-contact-rich-scenes-move-a-little-and-each-region-owns-its-job-pool-handoff-brief-123-item-d1-part-2-adr-physics0010), [row 141](compatibility.md)).

## 10.1.0: the items

### LSL: `llHTTPRequest` has three new options, `http_response` says where a body was cut, and a bad option fails the request (handoff brief 123 item B1)

**Nothing to run** (no table, column, setting, route or stored format changes, the function table and the compiler-output version are unchanged, and the website toolkit's canaries are untouched). Rows [134](compatibility.md), [135](compatibility.md) and [139](compatibility.md); the tables are in [lsl-coverage.md](lsl-coverage.md#brief-123-item-b1-what-batch-s1-2b-built-and-what-it-moved).

- **A cut body says where.** When the answer is longer than `HTTP_BODY_MAXLENGTH` (2048 bytes unless the script sets it), the metadata list of `http_response` is `[HTTP_BODY_TRUNCATED, n]`, `n` the byte at which the body was cut (`HTTP_BODY_TRUNCATED` is 0). It was an empty list. A body of exactly the limit is whole, and its list is empty. The cut is **never inside a character**: the body ends before the UTF-8 character the limit falls in, so it can be up to three bytes shorter than the limit (it used to end in half a character, and a script saw the replacement character).
- **A bad option fails the request.** `HTTP_BODY_MAXLENGTH`, `HTTP_VERIFY_CERT`, `HTTP_VERBOSE_THROTTLE` and `HTTP_PRAGMA_NO_CACHE` take an integer, and a value that was not one threw an exception nothing in the request module caught (so did a second `HTTP_PRAGMA_NO_CACHE` that was not 0). Now `llHTTPRequest` returns the null key, as it already did for an option that is not a number, an option with no value and an option it does not know; with `HTTP_EXTENDED_ERROR` it returns a key and the answer comes as an `http_response` (below). A text in `HTTP_VERIFY_CERT` never counts as "off": the request fails.
- **Three options are new.** `HTTP_USER_AGENT` (7) adds text after the agent the region sends (`Halcyon LSL/10.1.0 (Mozilla Compatible)`, or `[Network] user_agent`), up to 4096 characters and no control character. `HTTP_ACCEPT` (8) names a media range the script takes (`text/html`, `text/*`, `*/*`, with `;q=` and similar parameters), given as often as needed, sent as the `Accept` header: an answer of another content type, or with none, is not passed back, and `http_response` has status 415. `HTTP_EXTENDED_ERROR` (9), with a value other than 0, makes a request that cannot start answer with a key and an `http_response` whose status says why (420 too many requests waiting, 471 the URL is empty or not allowed, 472 an option is wrong, 473 a header a script may not set) and whose body is a problem-details JSON document (`{"type":"about:blank","title":"Parameter error","detail":"HTTP_VERIFY_CERT is not an integer","status":472}`). Without it a request that cannot start is the null key, as before.

### LSL: new names, and what `changed`, `llGetAgentInfo` and the sculpt type of an animated mesh now answer (handoff brief 123 item B1)

**Nothing to run** (no table, column, setting, route or stored format changes, the function table and the compiler-output version are unchanged). Rows [136](compatibility.md) to [139](compatibility.md). The script editor's keyword file lists the new names; a viewer fetches it again because its id is the hash of the file.

- **`CHANGED_RENDER_MATERIAL` (4096)** is in `changed`'s argument of the scripts of a prim whose face gets another render material or another override of one, from a script or a viewer's edit; setting what a face already has raises nothing. A handler that acts on any `changed` runs on it.
- **`llGetAgentInfo`** sets `AGENT_AUTOMATED` (16384) for one of Halcyon's bots and `AGENT_AUTOPILOT` (8192) while the avatar walks to a point it was sent to by a double-click.
- **`llGetPrimitiveParams([PRIM_TYPE])` of an animated mesh** answers `PRIM_SCULPT_TYPE_MESH | PRIM_SCULPT_FLAG_ANIMESH` (5 and 32, 37) where it answered 5. The flag is read only; `PRIM_SCULPT_TYPE_MASK` (7) takes it away.
- **New, and nothing else changes**: `OBJECT_LOCKED` (55) and `OBJECT_SELECT_COUNT` (37) for `llGetObjectDetails` (an avatar answers 0), the sensor types `AGENT_BY_LEGACY_NAME` (1, the same as `AGENT`) and `AGENT_BY_USERNAME` (16, the filter is the `first.last` user name, without regard to case), `MASK_COMBINED` (16, with a `MASK_*` for `llGetObjectPermMask`: the object's mask with its contents), `PRIM_PROJECTOR` (42, `[PRIM_PROJECTOR, texture, fov, focus, ambiance]`, the null key turns it off), and `VEHICLE_FLAG_BLOCK_INTERFERENCE` (1024: an attachment worn by the avatar sitting on the vehicle cannot push it with `llPushObject`; it is one more bit of the stored vehicle flags). The selection `OBJECT_SELECT_COUNT` counts is runtime state: it is never stored, and a copy, a crossing or a reload starts with nobody.
- **While regions of both minors run**, a script that uses one of these names does not compile on a 10.0.x region ([the guide](#5-while-regions-of-the-previous-minor-still-run)).

### LSL: `llGetInventoryAcquireTime` is new, and the time an item came to a prim is stored (run region upgrade 5; handoff brief 123 item B1b)

**Run `hc-database --upgrade --type rdb` of 10.1.0 on every region database before the regions of 10.1.0 start** (step 2: a region refuses to start without it; it adds one table and changes nothing else). Rows [142](compatibility.md), [143](compatibility.md) and [144](compatibility.md); the detail is in [lsl-coverage.md](lsl-coverage.md#brief-123-item-b1b-llgetinventoryacquiretime-and-the-sculpt-type-round-trip) and [ADR scripting/0005](scripting/adr/0005-inventory-acquire-time.md).

- **The function.** `llGetInventoryAcquireTime(item)` answers when the item was added to this prim's inventory, as `YYYY-MM-DDThh:mm:ssZ` in UTC, with no delay. An edit, a recompile, a reset, a copy of the object, a take and a rez, a restart and a crossing do not change it. An item that has no recorded time (it was in a prim before 10.1.0, or an older region saved the object last) answers its **creation date**, which is earlier than the true time and does not move; `1970-01-01T00:00:00Z` when that is not set either. There is no backfill. A missing item shouts an error on the debug channel and answers the empty string.
- **What is stored.** The region database gets the table `primitem_acquired` (region upgrade 5: item id, prim id, seconds since 1970); `primitems` gets no column. The time travels with the object in the object XML (an `AcquiredDate` element of the item, only when set) and in the Thoosa stream (member 23 of the item). The table's rows go with their item and with their prim. A region that loads a prim whose items an older region took out removes the rows left behind.
- **Mixed versions.** A 10.0.x region reads an object with the time without harm and saves it without it; the database table is not touched by it. [Step 5](#5-while-regions-of-the-previous-minor-still-run) says what is lost.
- **The sculpt type of an animated mesh, written back.** `llSetPrimitiveParams([PRIM_TYPE, PRIM_TYPE_SCULPT, map, type])` of a mesh with the type a read gave (37, or 5) kept neither the type nor the animation: 5 became a sphere sculpt and 37 stored the stray bit (33). It now keeps the mesh. The flag is read only.

### `llSendRemoteData`: a malformed answer gives other error text (XmlRpcCore 4, handoff brief 123 item D1 part 3)

**Nothing to run, and nothing changes on the wire**: XmlRpcCore went from 3.2.0.2 to 4.0.0.4, and every byte `XmlRpcWire` writes and every value it reads is as recorded on 3.2 (`tests/Halcyon.WireGoldens.Tests`: the request and the answer of every grid-internal XML-RPC method, the viewer's login and every value type). Row [140](compatibility.md). A 10.0.x process and a 10.1.0 one talk as before.

When the call of `llSendRemoteData` fails, the string value of the `remote_data` event is the exception's text. Three kinds of answer from the other server give other text than 10.0.x: a value that does not parse in well-formed XML (a `dateTime.iso8601` or a `base64` that is not one) gave .NET's own text (`String 'notadate' was not recognized as a valid DateTime.`) and gives `Failed to deserialize XML-RPC response`; an answer nested more than 128 elements deep (it was read) gives the same; and one of more than 10 MiB of characters (it was read) gives `The input document has exceeded a limit set by MaxCharactersInDocument.`. An answer that is not well-formed XML gives the text it always gave (`Data at the root level is invalid. Line 1, position 1.`). The other differences of the library (a struct with two members of one name keeps the last, a fault that is not a struct of a code and a text has code 0 and no text, a document over 100,000 XML nodes is read) are on no message Halcyon or a viewer sends; they are listed in the goldens' README.

### Physics: JoltPhysicsSharp 2.30 (Jolt 5.7.0): contact-rich scenes move a little, and each region owns its job pool (handoff brief 123 item D1 part 2, ADR physics/0010)

**Nothing to run** (no setting, table or stored format; a saved vehicle or object keeps every parameter). Row [141](compatibility.md); [ADR physics/0010](physics/adr/0010-the-world-owns-its-job-system-and-temp-allocator.md) has the measurements, and `JoltPrimTests.UpgradeBaseline` (`Category=UpgradeBaseline`) holds them.

- **What moves.** Jolt 5.7.0 changed the contact solver's arithmetic and where friction acts. A scene with many contacts ends a little differently: the car's 10 s straight run at 10 m/s is 86.5531 m before and 86.5536 m now; its steady circle is 19.375 m across before and 19.385 m now (yaw rate 0.8134 and 0.8129 rad/s); a ball sent at 3 m/s on terrain goes 6.205 m in 4 s before and 6.233 m now; the top of ten cubes stacked in 8 s drifts 0.26 m before and 0.08 m now; a cube on a 35 degree slab slides the same 10.944 m; a pile of twenty dropped cubes settles in another arrangement; the air model's numbers moved by up to 1.4%. The car's tighter turn than 0.9.45's (the 10.0 known limit) is neither closed nor widened.
- **What does not.** An avatar's walking, running, stepping, slopes, stairs, jump and every ledge climb are identical to the last bit.
- **Each region owns its job pool and scratch memory.** A physics world makes and disposes its own job system (threads: half the processors the process may use, at least 1 and at most 8; a container's CPU limit is what counts) and its own 8 MiB temporary allocator (the memory is not touched until a step needs it, and a step that needs more falls back to the heap). Before, one allocator served every region of the process; it is a stack that takes no lock, so regions stepping at the same moment could free from it out of order. The thread count changes the cost of a step and never its result: the same world gives the same bits with 1 or 31 workers. A process with many busy regions has more threads than before (up to 8 each, idle ones cost their stacks), and **how many are right for many busy regions in one process is not known and is a follow-up**; a disposed region gives its threads and memory back (30 regions kept 7.1 MiB each before and 1.0 MiB each now).
- **Mixed window.** A vehicle or a pile that crosses between a 10.1.0 and a 10.0.x region is simulated by each as its own engine does; nothing is stored differently.

### Libraries upgraded with the wire and the stored formats unchanged: SkiaSharp 4, CoreJ2K 2.4.2, XmlRpcCore 4, LibreMetaverse 3.5.0 and protobuf-net 3.4.51 (handoff brief 123 item D1)

**Nothing to run, and no row**: the point of these upgrades is that nothing an operator, a viewer or another process sees changes, and golden files record that. SkiaSharp 4.159.0 (with CoreJ2K 2.4.2 and its Linux native assets of the same version) keeps the pictures the region makes: the sky textures write a fully transparent pixel as transparent black, as the shipped images hold it, so no asset needs a new id. LibreMetaverse 3.5.0 and protobuf-net 3.4.51 write the bytes a viewer and another region read, and the object, script state and message contracts, as 3.3.0 and 3.4.40 did (`tests/Halcyon.WireGoldens.Tests`, recorded on the earlier versions and passing unchanged, which is what a rolling upgrade needs: [ADR 0047](adr/0047-rolling-upgrades-within-a-major.md) point 3). XmlRpcCore's one visible difference, the text a script sees from `llSendRemoteData`, is the item above.

## Upgrading from 10.0.1 to 10.0.2

A patch: replace the binaries or the container images, in any order and one process at a time if you like; 10.0.0, 10.0.1 and 10.0.2 run together. There is no database upgrade (`hc-database --upgrade` finds nothing to do) and no setting is added, renamed or removed. What it fixes is in the [10.0.2 release notes](release-notes/10.0.2.md).

## Upgrading from 10.0.0 to 10.0.1

A patch: replace the binaries or the container images, in any order and one process at a time if you like; 10.0.0 and 10.0.1 run together. There is no database upgrade (`hc-database --upgrade` finds nothing to do) and no setting is added, renamed or removed. What it fixes is in the [10.0.1 release notes](release-notes/10.0.1.md).

## Upgrading from 0.9.45 to 10.0

Follow the guide, [Upgrading a grid from 0.9.45 to 10.0](guides/upgrade-from-0.9.45.md), which takes the work in order from taking stock and backing up to checking the result and rolling back; [Moving a grid's database from MySQL 5.6 to MySQL 8.4](guides/mysql-5.6-to-8.4.md) is its database step. What 10.0 brings, for operators and for scripters, is in the [10.0.0 release notes](release-notes/10.0.0.md).
