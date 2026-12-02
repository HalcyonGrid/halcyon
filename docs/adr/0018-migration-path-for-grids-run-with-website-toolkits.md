# 0018. Breaking changes are allowed; the upgrade path for grids run with website toolkits is a deliverable

- Status: Accepted, refined by 0027 (Aperture)
- Date: 2026-11-12
- Supersedes: 0017 (the "contract" framing; its findings stand as evidence)

## Context

ADR 0017 recorded what some website toolkits and the operator scripts around them depend on, and framed it as a contract: each item stable, changes needing an ADR and a compatibility path. The owner has since clarified two things. First, this release is a deliberate breaking change, and grids having to change things on upgrade is acceptable. Second, the point of looking at them was not to freeze Halcyon around them but that **they are how many Halcyon grids are set up today**, so the way an existing grid managed by one moves to the new release, and what Halcyon can supply directly instead of leaving to the toolkit, matters more than any single compatibility promise.

The project's own policy already fits this: `Grid-support.md` in the wiki says unavoidable breakage is noted in the release notes and is a reason to bump a major version, and that backward compatibility is mitigated where cheap.

Facts found while reading some website toolkits (see 0017 for the detail and its corrections): they read and write the grid database directly, register accounts by inserting `users` rows with `md5(md5(password):salt)`, serve region XML over HTTP to each region (`region_info_source = "webserver"`), launch regions with `--inimaster=… --inifile=Region.ini`, run the XML-configured grid servers, and set databases up with `hc-database`, whose **source** turns out to be in the owner's `halcyon-setuptools` repository (`HalcyonSetuptools/hc-database`, three C# files on .NET Framework with MySql.Data and NDesk.Options). Their setup also asks the operator to find and replace a number of `%Tag%` placeholders by hand across several config files.

## Decision

1. **The contract is demoted to canaries.** Nothing is promised forever. The tests described in brief 09 stay, but their purpose changes: they fail loudly when something a toolkit can see changes, so that the change is made on purpose, with an ADR line, a release note and an update to the upgrade guide, instead of by accident. A deliberate break updates the test in the same commit. Brief 09 is adjusted to say this.
2. **Cheap compatibility is kept by default, not by promise.** The database schema stays as it is (changing it breaks every grid website for no gain this release; changes are additive unless an ADR says otherwise). The region XML reader and the `--inimaster`/`--inifile` switches stay because keeping them costs almost nothing. The legacy `.ini` reader goes after one release, as ADR 0016 says. The grid servers' XML files are untouched this release. Any of these may change in a later major version.
3. **The upgrade of a grid run with a website toolkit is a deliverable.** `docs/upgrading.md` is written for an operator of such a grid, step by step: back up, update the Halcyon binaries per region server, convert `Halcyon.ini` and each `Region.ini` with the converter (or keep the old files for the transition release), replace `hc-database.exe` with the new tool, check aperture and WHIP, what to change in a toolkit's own setup scripts and templates. It also lists, separately, **changes a toolkit itself should make**, written so they can be sent to its author.
4. **Halcyon supplies directly what a toolkit would otherwise have to.** Ready-made templates (`Halcyon.toml` and `Region.toml` using the same `%Tag%` placeholders a toolkit's find-and-replace step already uses, and the equivalent using environment variables, which removes most of that find-and-replace) are supplied to the toolkits' authors separately and are not kept in this repository (owner, 2026-11-25). Beyond templates, which further grid-setup features Halcyon should own (account registration and password reset through a supported API instead of direct inserts, region provisioning without a website, a single command that creates the database and the configuration) is an open question for the owner and is not decided here.
5. **`hc-database` is ported, not rewritten.** The tool's source is `halcyon-setuptools/HalcyonSetuptools/hc-database`. It moves into this repository as `tools/Halcyon.Database` (the schema, its SQL and the tests that load them live here), keeping the same command line, on .NET 11 with MySqlConnector instead of MySql.Data, and ships for Windows and Linux in the release archives. `halcyon-setuptools` is the owner's; what happens to that repository afterwards (archive it with a pointer, or modernize it to hold future setup tools) is the owner's decision and is listed in the report of brief 05.

## Consequences

- Grids that run a toolkit unmodified will, on upgrade, need to run the converter and swap one tool. That is stated, with exact commands, before the release.
- Because compatibility is kept where it is free, the likely alterations to a toolkit are small: the setup guide's `hc-database` line and the `Region.ini` templates.
- The first-party-features question is what could change the shape of Halcyon's setup story most; it should be settled before the release is announced.
- The test suite carries canaries instead of guards, which is cheaper to maintain.

## Evidence

- Owner's statements, 2026-11-12: breaking changes are acceptable, supplying things directly is acceptable, and website toolkits are how many grids are set up today.
- `Grid-support.md` in `../halcyon.wiki` (Backwards compatibility).
- `halcyon-setuptools/HalcyonSetuptools/hc-database/{Program,DatabaseOperation,SqlFileRunner}.cs` (360 lines in all) and its `res/halcyon-core-base.sql`.
- Some website toolkits' setup guides (the replacement-tag table, the `hc-database` command, the launch line) and region-XML pages, read 2026-11-12.
- Related: 0016, 0017, handoff briefs 05, 07, 09.

## Amendment (2026-11-16): a deliberate non-additive schema change, `offlines.binaryBucket`

Point 2 keeps schema changes additive "unless an ADR says otherwise", and point 1 asks that a deliberate break come with an ADR line, a release note and an update to the upgrade guide. Brief 33 widened `offlines.binaryBucket` from `varchar(45)` to `text` (core upgrade 2, after the owner's 2026-11-16 stored-data decision), because a group notice's offline bucket is 56 base64 characters or more and was refused or cut. A type change is not additive, and this line is the ADR record of it: the canary (`SchemaContract.tsv`, with its comment) and `docs/compatibility.md` were updated in the same commit, the change is a widening that touches no row, and a toolkit's own insert and select work on `text` unchanged. The release note and the upgrade guide carry it through `docs/compatibility.md`, which lists it (with the known loss of a bare `&` in an offline message, found in the review of the same brief) as an item for `docs/upgrading.md`.

## Note (2026-11-16): a second deliberate non-additive schema change

Core upgrade 5 and region upgrade 1 changed the character set of 49 text columns from `utf8` to `utf8mb4` (types unchanged, so the schema canary has no changed line). The decision, the alternatives and the steps for the operator are in [ADR 0035](0035-resident-text-is-utf8mb4.md), with its release note in [compatibility.md](../compatibility.md).
