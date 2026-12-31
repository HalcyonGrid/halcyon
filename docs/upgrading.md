# Upgrading

What a Halcyon version number promises, what every upgrade asks of an operator, and the steps from each release to the next. What each release changes is in its [release notes](release-notes/); [compatibility.md](compatibility.md) lists what operator tooling depends on.

## What a version number promises

A Halcyon version is `major.minor.patch` and nothing else (no revision, no date). It is what a script reads with `llGetEnv("sim_version")`, what a viewer is told, and what a process reports.

- **Major (`10.0.0` to `11.0.0`): the operator has to act.** A data migration that cannot be rolled back, a setting, route or column renamed or removed, or processes of two versions that cannot run in one grid. Moving to a new major means stopping the grid, upgrading every process and the databases, and starting it again. A region and a grid server of different majors refuse each other (below).
- **Minor (`10.0.0` to `10.1.0`): features, and database upgrades that only add and are safe on a live grid.** A grid upgrades to the next minor **while it runs**, in this order ([ADR 0047](adr/0047-rolling-upgrades-within-a-major.md)): the databases first (`hc-database --upgrade` once on the core database and on every region database, while the previous minor's processes keep running on them); then the grid services one copy at a time (the user server, grid server, messaging server, inventory service, Aperture, the offline message service and the grid pages: each is stopped by SIGTERM, which drains it, replaced, and the next is touched only when the replaced one answers `/health/ready`; a service run as one copy has a gap the length of its restart, a service run as two or more has none); then the regions, each restarted on the new minor or moved to a process already on it (a region is restarted, never migrated, and its residents lose it while it restarts). **Rolling back one minor works on the newer schema**, because a minor only adds: put the code back in the reverse order and leave the databases. What a mixed window may lose is listed in each minor's release notes (an older region saves an object without a feature it does not know). What it does not promise: a step of more than one minor (10.1 to 10.3 goes through 10.2, or stops the grid), a major (11.0 starts from the newest 10.x minor with the grid stopped, as 10.0 starts from 0.9.45), and zero downtime for a region. The container test that runs the promise (`RollingUpgradeComposeTests`, `mise run test:containers:rolling`) is a gate of every minor's candidate.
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

## Upgrading from 10.1.0 to 10.1.1

A patch that holds a security fix: replace the binaries or the container images of every region, in any order and one process at a time if you like; 10.1.0 and 10.1.1 run together. There is no database upgrade (`hc-database --upgrade` finds nothing to do) and no setting is added, renamed or removed. What it fixes is in the [10.1.1 release notes](release-notes/10.1.1.md).

## Upgrading from 10.0.x to 10.1.0

**10.1.0 is a minor, so the grid is upgraded while it runs** ([ADR 0047](adr/0047-rolling-upgrades-within-a-major.md), and "What a version number promises" above): processes of 10.0.x and of 10.1.0 run together in one grid, in any mix, for as long as the upgrade takes. A region and the grid server accept each other because the interface version is the product's major, 10, in both. Start from the **newest 10.0 patch**: the promise is made from it. A step of more than one minor is not promised (a grid on 10.1 goes to 10.3 through 10.2, or is stopped). The order is the databases, then the grid services one copy at a time, then the regions. What the release changes is in the [10.1.0 release notes](release-notes/10.1.0.md); a citation such as [row 134](compatibility.md) is the row of [compatibility.md](compatibility.md) that lists what operator tooling or a script depends on.

Nothing in the configuration has to change: a minor only adds settings, each with a default, and a process ignores a key it does not know, so one configuration file serves 10.0.x and 10.1.0 while they run together and for a rollback. **One exception: a region that reads the sample (`-config_master=.../Halcyon.sample.toml`) and relied on the examples it used to set now gets the documented default of each** ([row 374](compatibility.md)): set in your `Halcyon.toml` or the environment the ones you used, `[Startup]` `storage_connection_string`, `core_connection_string`, `rdb_connection_template` and `aperture_server_caps_token` (a region with no storage connection string or no token stops at start-up and says so), `[Network]` `hostname`, `grid_server_url`, `user_server_url`, `messaging_server_url`, `asset_server_url` and `shard`, `[GridInfo]` `login`, `gridname` and `gridnick`, `[Profile] ProfileConnString`, `[SimulatorFeatures]` `MapImageServerURI` and `SearchServerURI`, and `[GuestModule] GuestRegionName`; the sample's `[Wind] wind_update_rate` of 30 and `[Trees] tree_density` of 1000 are the defaults 150 and 50 now. The Compose grid and a grid written by `halcyon-admin grid init` set what their regions need.

### 1. Before you start

1. **Back up the databases** (the core database and each region database). A minor's database scripts only add, so the backup is not what a rollback needs, but it is what you want if something else goes wrong.
2. **Have the previous release's images or binaries at hand** for a rollback: container images are tagged by version, never `latest`.
3. **Do not clear the script compile cache** (`ScriptEngines/Phlox/cache/`): the compiler-output version is unchanged in 10.1.0, so no saved script state restarts ([row 68](compatibility.md)).

### 2. The databases

Run `hc-database --upgrade` of **10.1.0**, once on the core database and once on every region database, while the grid still runs on 10.0.x (the commands are in "Every upgrade" above):

```sh
./hc-database --upgrade --type core --host localhost --user root --password secret
./hc-database --upgrade --type rdb --schema halcyon_rdb --host localhost --user root --password secret   # every region database
```

It applies the numbered scripts the database has not had and says so when there is none. **10.1.0 has four for the region databases, `rdb` 5 to `rdb` 8, and six for the core database, `core` 22 to `core` 27**; [database.md](database.md#upgrading-a-database) lists them. **A minor's script only adds** (a table, a nullable or defaulted column last in a table, a non-unique index, a new view, seed rows: [database.md](database.md#what-a-minors-script-may-do)), so the 10.0.x processes keep working on the upgraded database. The tool sets a lock wait of 10 seconds for its own session, so a statement that cannot get its lock (a long transaction has the table open) fails instead of holding up the grid: nothing is recorded, and running it again is safe. It is not guarded against two runs at once. Run it **before** the processes of 10.1.0 start: a process refuses to start, with exit code 1, on a database that lacks a script its build needs ([database.md](database.md#the-schema-gate-a-process-does-not-start-on-a-database-it-was-not-built-for)).

### 3. The grid services, one copy at a time

Replace the user server, the grid server, the messaging server, the inventory service, Aperture, the offline message service and the grid pages, **one copy at a time**: stop the copy with SIGTERM (readiness turns 503 first and the copy drains, `shutdown_drain_seconds`), start the new one, and touch the next copy only when the new one answers `/health/ready`. A service run as two copies or more has no gap; a service run as one copy has a gap the length of its restart; **the messaging server's presence is rebuilt only by logins**, so restarting it costs what it has always cost ([scaling.md](scaling.md)). Under Compose or Kubernetes this is a rolling update of each service with the new image tag. The 10.0.x regions keep using the 10.1.0 services meanwhile, and the 10.1.0 regions use whatever mix is up: a new field is optional and a reader ignores one it does not know ([ADR 0047](adr/0047-rolling-upgrades-within-a-major.md) point 3).

- **Replace every copy of the user server, and of the processes that host the admin API, before you rely on a login rule.** While copies of 10.0.x and 10.1.0 share one counter store they count a name that is no account's under different keys.
- **The ways of getting in are off until their setting is set** ([getting-in.md](getting-in.md)): sign-up (`[SignUp] modes`), terms (`[Terms] require`), two-factor login (`[TwoFactor] enabled`), password reset by the resident (`[PasswordReset] channels`), the signed-in browser (`[WebSession] enabled`) and the sign-in page (`[WebSession] sign_in_page`). Run 10.1.0 on **every user server copy and every grid pages copy** before you set one of them. A grid that sets none behaves as 10.0 did.
- **Two-factor login needs a key** (`halcyon-admin grid init` writes it; the user server does not start without one when the switch is on). Switch it on on every copy before any resident turns a second factor on. **A user server with the switch off does not start while any account has a second factor**, and a copy left on the old setting refuses such an account's login, so a password alone never lets one in. **Do not roll a grid where residents turned two-factor login on back to 10.0.x**, which does not know the tables and logs such an account in with the password alone: reset every account first with `halcyon-admin user reset-all-two-factor`.
- **The signed-in browser** needs the account service token, an `https` `[GridPages] public_url`, no web profile address and no region on the pages' host name; the user server says once, naming the setting, which does not hold. Give several user server copies a `[SharedStore]`; on a store with an ACL, allow the user server's user the hash commands, `SET NX PX` and `GETDEL`, and the patterns `halcyon:websigninstep:*` and `halcyon:websessiongen:1`.
- **The old web login page** (the user server's `/?method=login` page) is throttled and deprecated; it needs nothing from you.
- **A website's account jobs** ([rows 376 to 380](compatibility.md), [ADR 0052](adr/0052-a-websites-account-jobs-through-the-admin-api.md)) need nothing from a grid that does not use them. A grid whose website uses them does this **after every copy of the user server is on 10.1.0**, because a 10.0.x copy refuses the name of the new scope and its `hc-database` does not know it:
  1. **Re-apply the `administrator` template** to each administrator (`hc-database --access-apply administrator --account "First Last" ...` on the server, or `POST /v1/users/{id}/scopes:apply` with `{"template": "administrator"}`). A template reaches nobody until it is applied again, and this is what gives an existing administrator `grid:read`, the scope of `GET /v1/grid/counts`. Applying `administrator` never grants `users:authenticate`.
  2. **Give the website a dedicated account**, one that holds `auth:login`, `tokens:admin` and the scopes its jobs need, and grant it the password check on the server: `hc-database --access-grant users:authenticate --account "First Last" ...`. Then log in as that account and make its service token with `halcyon-admin token create --scope ...` ([the map for a website's developer](admin-api.md#a-website-through-the-api)). Give `users:authenticate` to no other account.
  3. **The website falls back during a rolling upgrade.** While user server copies of both minors are behind one balancer, the new routes answer `404`, or `405` where the path exists for other verbs, from a 10.0.x copy; the website treats those two answers as a copy of the previous minor and does what it did before for that request.
- **A grid on a small connection sets Aperture's send limit** ([row 373](compatibility.md)). **Only on a small connection** (a grid hosted on a home connection, or any whose upload the downloads could fill): set `[Server] MaxSendBytesPerSecond` in each Aperture's `aperture.toml` below the upload speed, leaving room for the regions' live traffic, and divide it between the instances if you run several ([aperture/README.md](aperture/README.md#limiting-what-it-sends)). It is off by default; a 10.0.x Aperture ignores the key, so the file serves a rollback too. Any other grid does nothing.

### 4. The regions

A region is **restarted, never migrated**, and its residents lose it while it restarts; there is no drain. Two ways ([admin-api.md](admin-api.md), `halcyon-admin`):

- **Restart in place**: `POST /v1/process/restart` with a countdown (a restart ends the whole process and every region in it, exit code 63) with the 10.1.0 image or binary in its place. The gap is the process's stop and start and the region's load.
- **Move to a process that is already on 10.1.0**: start a process of 10.1.0, take the region offline in the old one (`DELETE /v1/running-regions/{id}`: it saves, logs the agents out and deregisters, and **deletes nothing**), point the region's definition at the new process (`PUT /v1/regions/{id}`: its port and addresses), and bring it online there (`POST /v1/running-regions`). A simulator process with no region definition does not start, so the new process is started after the region is offline and not before. **The neighbours need no restart**: a region of 10.0.2 or 10.1.0 forgets the address it had for a neighbour when that neighbour says it is down or up, and asks the grid server again ([10.0.2 release notes](release-notes/10.0.2.md#fixes)). If both messages are lost, the neighbour's next heartbeat, within five minutes, does the same. This is one reason to start from 10.0.2: a region of 10.0.0 or 10.0.1 keeps calling the old address for up to 15 minutes, and only a restart of it clears that.

Each region of 10.1.0 starts a job pool of its own for its physics and holds up to 8 threads for it (half the processors the process may use); they cost only their stacks when idle. A reverse proxy or a firewall that filters by method between regions must allow `PUT` on `/agent2/<agent id>/<region handle>/controls` and on `/object2/<object id>/<region handle>/scriptevents`, and `GET` and `DELETE` on `/agent2/<agent id>/<region handle>/crossing/...`. A region tells a map tile service what changed only with `[MapNotices] base_url` and a key set ([map-change-notices.md](map-change-notices.md)); it sends nothing otherwise.

Scripts always cross with their object. Delete `[Startup] AllowScriptCrossing` from your settings: a region of 10.1.0 ignores it, whatever its value, and warns once.

A region receives script mail only while `[SMTP] enabled` is `true`. If yours has an `inbound_storage_connection` and `enabled` is `false` or not set, set it to `true` to go on receiving; that also lets scripts send, through the server the section names.

### 5. While regions of the previous minor still run

What a mixed window loses or shows differently is listed in [the release notes](release-notes/10.1.0.md#while-regions-of-the-previous-minor-still-run) ([ADR 0047](adr/0047-rolling-upgrades-within-a-major.md) point 4). **A script that uses a name new in 10.1.0 does not compile on a 10.0.x region**, so it does not run there; it runs again on a 10.1.0 region. **An object saved by a 10.0.x region loses what that region does not know**: the time an item came to a prim, a prim's reflection probe, sit flags, damage and health, a timed entry of a parcel's pass or ban list; an avatar that crosses through such a region loses its animation overrides and its health. A parcel's privacy settings are not obeyed by a 10.0.x region. Keep the mixed window short, and move a region to 10.1.0 only after the services.

### 6. Verification

1. Every service copy answers `/health/ready`, and the start-up log and `show version` of each process say `10.1.0` (a script reads it with `llGetEnv("sim_version")`).
2. Log in, walk, fly and cross a region border on foot and in a vehicle, in both directions, between a 10.1.0 region and a 10.0.x one while both run.
3. Fetch, create and move an inventory item through a 10.1.0 region and through a 10.0.x one.
4. An instant message sent to an agent who is offline is stored through one region and delivered at the login through the other, both ways.

### 7. Rollback

Rolling back one minor works on the newer schema, because a minor only adds ([ADR 0047](adr/0047-rolling-upgrades-within-a-major.md) point 1): put the code back **in the reverse order**, the regions first (restarted on the 10.0.x image, or moved back to a process of it) and then the grid services one copy at a time, and **leave the databases as they are**. `hc-database` of 10.0.x run on them applies nothing, and a 10.0.x process never refuses a newer schema of its own major. The configuration of 10.1.0 starts 10.0.x unchanged. What 10.1.0 stored through its additions is lost as step 5 says. A region moved back to a process at another address is found there as in step 4. A 10.0.x user server skips a grant of `users:authenticate` at login with one log line and answers `404` or `405` to a website's calls of the new routes, so the website falls back as step 3 says. **Before the user server goes back, take the password check away from the website's account**: revoke the account's tokens (`POST /v1/tokens/revoke-all?user=<its account id>`), then remove the grant with 10.1.0's tool (`hc-database --access-remove users:authenticate --account "First Last" ...`). A 10.0.x user server does not count a scope it does not know when it decides who may take over an account, so with the grant left in place an administrator could take the website's account over (set its password, block it). Reset the second factors first, as step 3 says, if residents turned two-factor login on.

## Upgrading from 10.0.1 to 10.0.2

A patch: replace the binaries or the container images, in any order and one process at a time if you like; 10.0.0, 10.0.1 and 10.0.2 run together. There is no database upgrade (`hc-database --upgrade` finds nothing to do) and no setting is added, renamed or removed. What it fixes is in the [10.0.2 release notes](release-notes/10.0.2.md).

## Upgrading from 10.0.0 to 10.0.1

A patch: replace the binaries or the container images, in any order and one process at a time if you like; 10.0.0 and 10.0.1 run together. There is no database upgrade (`hc-database --upgrade` finds nothing to do) and no setting is added, renamed or removed. What it fixes is in the [10.0.1 release notes](release-notes/10.0.1.md).

## Upgrading from 0.9.45 to 10.0

Follow the guide, [Upgrading a grid from 0.9.45 to 10.0](guides/upgrade-from-0.9.45.md), which takes the work in order from taking stock and backing up to checking the result and rolling back; [Moving a grid's database from MySQL 5.6 to MySQL 8.4](guides/mysql-5.6-to-8.4.md) is its database step. What 10.0 brings, for operators and for scripters, is in the [10.0.0 release notes](release-notes/10.0.0.md).
