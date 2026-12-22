# Upgrading

What a Halcyon version number promises, what every upgrade asks of an operator, and the steps from each release to the next. What each release changes is in its [release notes](release-notes/); [compatibility.md](compatibility.md) lists what operator tooling depends on.

## What a version number promises

A Halcyon version is `major.minor.patch` and nothing else (no revision, no date). It is what a script reads with `llGetEnv("sim_version")`, what a viewer is told, and what a process reports.

- **Major (`10.0.0` to `11.0.0`): the operator has to act.** A data migration that cannot be rolled back, a setting, route or column renamed or removed, or processes of two versions that cannot run in one grid. Moving to a new major means stopping the grid, upgrading every process and the databases, and starting it again. A region and a grid server of different majors refuse each other (below).
- **Minor (`10.0.0` to `10.1.0`): features, and database upgrades that only add and are safe on a live grid.** A grid upgrades to the next minor **while it runs**, in this order ([ADR 0047](adr/0047-rolling-upgrades-within-a-major.md)): the databases first (`hc-database --upgrade` once on the core database and on every region database, while the previous minor's processes keep running on them); then the grid services one copy at a time (the user server, grid server, messaging server, inventory service, Aperture, the offline message service and the grid pages: each is stopped by SIGTERM, which drains it, replaced, and the next is touched only when the replaced one answers `/health/ready`; a service run as one copy has a gap the length of its restart, a service run as two or more has none); then the regions, each restarted on the new minor or moved to a process already on it (a region is restarted, never migrated, and its residents lose it while it restarts). **Rolling back one minor works on the newer schema**, because a minor only adds: put the code back in the reverse order and leave the databases. What a mixed window may lose is listed in each minor's release notes (an older region saves an object without a feature it does not know). What it does not promise: a step of more than one minor (10.1 to 10.3 goes through 10.2, or stops the grid), a major (11.0 starts from the newest 10.x minor with the grid stopped, as 10.0 starts from 0.9.45), and zero downtime for a region. **The promise has not yet been tested across two 10.x releases.**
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

## Upgrading from 10.0.1 to 10.0.2

A patch: replace the binaries or the container images, in any order and one process at a time if you like; 10.0.0, 10.0.1 and 10.0.2 run together. There is no database upgrade (`hc-database --upgrade` finds nothing to do) and no setting is added, renamed or removed. What it fixes is in the [10.0.2 release notes](release-notes/10.0.2.md).

## Upgrading from 10.0.0 to 10.0.1

A patch: replace the binaries or the container images, in any order and one process at a time if you like; 10.0.0 and 10.0.1 run together. There is no database upgrade (`hc-database --upgrade` finds nothing to do) and no setting is added, renamed or removed. What it fixes is in the [10.0.1 release notes](release-notes/10.0.1.md).

## Upgrading from 0.9.45 to 10.0

Follow the guide, [Upgrading a grid from 0.9.45 to 10.0](guides/upgrade-from-0.9.45.md), which takes the work in order from taking stock and backing up to checking the result and rolling back; [Moving a grid's database from MySQL 5.6 to MySQL 8.4](guides/mysql-5.6-to-8.4.md) is its database step. What 10.0 brings, for operators and for scripters, is in the [10.0.0 release notes](release-notes/10.0.0.md).
