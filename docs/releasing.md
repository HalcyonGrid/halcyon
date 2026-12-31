# Releasing Halcyon

How a Halcyon release is made: what a patch may contain and what a minor may, the branches, the version number, the tags, what the release workflow publishes, and who does what. The packages that are versioned on their own, Chattel and the WHIP client, have their own runbook: [chattel/releasing.md](chattel/releasing.md). What a version number promises to an operator is in [the 10.1.0 release notes](release-notes/10.1.0.md) and [ADR 0047](adr/0047-rolling-upgrades-within-a-major.md); this page is the maintainer's side of the same rules.

> [!IMPORTANT]
> Only the owner pushes, opens and merges pull requests, and tags. Everyone else, a coding agent included, works on a branch and stops at a commit.

## Patch against minor

A Halcyon version is `major.minor.patch`. Inside 10.x the two lower numbers mean this:

| | Contains | Must not contain | Runs beside |
| --- | --- | --- | --- |
| **Patch** (`10.0.1`) | Fixes only | A database upgrade script, a new, renamed or removed setting, a change to a stored or wire format, a new route or message | Every other patch of the same minor, in any mix of processes |
| **Minor** (`10.1.0`) | Features, and additions: new settings, routes, messages, tables, script functions | A removal or a rename (those wait for 11.0); a database script that does more than add (the list below) | The previous minor's processes, while the grid is upgraded one process at a time |
| **Major** (`11.0.0`) | Anything, including removals, renames and migrations that cannot be rolled back | | Nothing of the previous major: the grid is stopped, every process and database is upgraded, and it is started again |

What a minor may do, in short ([ADR 0047](adr/0047-rolling-upgrades-within-a-major.md) has the reasons):

- **Additions only.** Nothing is removed or renamed. A rename of a setting, route or column is a two-step: the minor that renames adds the new name and still reads the old one, with one warning that names the new one, and the old one is removed in the next major.
- **A database script only adds.** It may create a table, add a nullable or defaulted column last in a table (with `ALGORITHM=INSTANT`), add a non-unique index (with `ALGORITHM=INPLACE, LOCK=NONE`), create a new view and insert seed rows with `INSERT IGNORE`; it may not drop, rename, retype, rebuild, add a unique key, foreign key or trigger to an existing table, replace a view or touch existing rows. [database.md](database.md#what-a-minors-script-may-do) lists the forms, and `AdditiveUpgradeRulesTests` in `tests/Halcyon.Database.Tests` fails the build on anything else. A script numbered at or below the major's line in `database/upgrades/majors.toml` belongs to the major's own upgrade; a patch adds no script at all.
- **A table that still has a writer of whole rows does not gain a column.** A `REPLACE INTO`, or an insert that names no columns, resets or breaks on a new column, so the new attribute of such a row goes in a table of its own keyed by the same id. A table may gain a column from the minor after the one in which its last whole-row writer was converted to an upsert that names its columns.
- **Every new route, endpoint or message has a fallback.** A peer of the previous minor answers it with a `404`, a `405`, an unknown-method fault or a closed connection, and the new code treats that as the previous minor's behaviour: it does what it did before and does not fail. A new field on a message is optional, and a peer that does not know it ignores it.
- **A new stored feature that an older region cannot hold** is read by it without harm, and the older region saves the object without it. The release notes list each one under the heading "While regions of the previous minor still run".
- **A change to what an existing script function does** is a fix argued case by case, with a compatibility row and a note in the release notes ([AGENTS.md](../AGENTS.md) rule 6), or it waits for the next major. New functions, constants and events are additions.

A minor does not promise an upgrade across more than one minor (10.1 goes to 10.3 through 10.2, or the grid is stopped), and none of these rules makes a region restart free: a region is restarted or moved to a process already on the new version, and its residents lose it meanwhile.

> [!NOTE]
> The test that makes the minor's promise real is `RollingUpgradeComposeTests` in `tests/Halcyon.ContainerTests` (ADR 0047 point 6), run by `mise run test:containers:rolling`: the previous minor's images from GHCR (`HALCYON_PREVIOUS_TAG`, default `10.0.2`, public, no login) run on this checkout's Compose files and configuration, with the previous release's own seed world (`halcyon-seed-<version>.tar.gz` of its GitHub release, fetched with `gh release download`, or a folder named by `HALCYON_ROLLING_SEED_DIR`), and the build's images take their place step by step: the databases, the grid services one copy at a time, the regions, then a rollback. It is a gate of every minor's candidate from 10.1 on. **Set `HALCYON_PREVIOUS_TAG` to the newest patch of the previous minor** (the promise is made from it, ADR 0047 point 1). The test is not in `mise run test:containers` and not in CI (it needs the network, `gh` and about half an hour); see [containers.md](containers.md#the-rolling-upgrade-test).

## The branches

| Branch | Carries | Pull requests into it |
| --- | --- | --- |
| `master` | The newest released minor and its patches. Every change lands here first. While the next minor is still being collected on its own branch, `master` holds only the released minor, so **its patches are released from `master`**. | Branches named for the work, or for the release they collect (`release-10.1.0`, `fixes-10.0.2`) |
| `release/10.0` | The 10.0 line, for patches only, **once 10.1 is on `master`**. Cut then from the tag of the last 10.0.x; it does not exist before. A later 10.0 patch is released from here. | Branches named for the patch (`release-10.0.3`) |
| `release/<major>.<minor>` | The same for a later minor, cut from that minor's last tag once its patches are to be released | Branches named for the patch |

> [!NOTE]
> A branch named `release` and a branch named `release/10.0` cannot both exist in one git repository, because a branch is a file and a directory of the same name cannot be both. The old `release` branch is gone for that reason; do not recreate it.

**New work never goes onto `master` or onto a `release/` branch directly.** It winds up in a branch for a pull request:

- **A minor's work collects on one integration branch**, named for the version it will become (`release-10.1.0`, cut from `master`). Pieces of work are merged or committed onto it, and it becomes one pull request into `master`. Only the owner merges it.
- **A patch's fixes collect on one branch cut from `master`**, named for the patch (`fixes-10.0.2`). Each fix is merged onto it, and it becomes **one pull request into `master`**. While `master` holds only the minor being patched, the patch is tagged on that pull request's merge commit, and nothing else is needed.
- **Once the next minor is on `master`**, the same fixes are also picked onto a branch cut from `release/10.0` (`release-10.0.N`), which becomes the pull request into `release/10.0` that the patch is released from.
- A fix that is too big, or too separate, to share a branch with the rest has a branch and a pull request of its own into the same target.

The names `release-10.1.0` (a hyphen) and `release/10.0` (a slash) are different on purpose: the first is a pull-request branch that is merged and forgotten, the second is a line that lives as long as its patches do.

### The fix rule

**A fix lands on `master` first**, through its pull request. Once the next minor is on `master`, a fix is **picked onto `release/10.0` when it changes no schema, no setting and no format** (what a patch may contain, above):

1. Fix it on a branch cut from `master`, with its test. If it qualifies for the next patch, merge it onto that patch's collecting branch (`fixes-10.0.N`, cut from `master`); the owner merges the collecting branch into `master` as one pull request. A fix that does not qualify goes onto the minor's integration branch instead.
2. If it qualifies and `release/10.0` exists (the next minor is on `master`), cut a branch from `release/10.0` (`release-10.0.N`), `git cherry-pick -x` the fix's commits onto it, run the build and the unit tests there, and open the pull request into `release/10.0`. The `-x` records the original commit in the message, so `git log` shows where each patch fix came from; merge the `master` pull request with a merge commit (not a squash), so that those commits are the ones on `master`.
3. If it does not qualify (it adds a database script, a setting or a format change, or it depends on 10.1 work that is not in 10.0), it stays on `master` and ships in the next minor. A fix that can be made in two parts, the patch-safe one and the rest, is two commits.

A fix is never made on `release/10.0` first, so a patch release never contains a fix that `master` lacks, and the next minor never reintroduces a bug a patch fixed. A patch release of a line that is no longer the newest minor is for fixes that matter to the grids still on it; the project decides which lines get patches.

## The version number

`VersionPrefix` in [`Directory.Build.props`](../Directory.Build.props) is the version being worked towards on that branch. Everything reads it: the assembly and file versions (`$(VersionPrefix).0`), the version a process reports, what `llGetEnv("sim_version")` returns and the interface version's major.

- **On the next minor's collecting branch**, the first commit raises it to that minor's number (`10.1.0` on `release-10.1.0`), and the minor's pull request brings it to `master`. A build that is not a release carries the prerelease `dev` and the commit it was built from (`10.1.0-dev+<commit>`).
- **For a patch**, the patch's branch (`fixes-10.0.N` while patches are released from `master`, `release-10.0.N` once they are released from `release/10.0`) sets `VersionPrefix` to `10.0.N`, with the release notes. After the tag, nothing raises it until the next patch, or until the next minor's pull request raises it on `master`.
- **The release workflow overrides it from the tag**, so a release is exactly the tag's version whatever the file says (below). The file is kept equal to the tag all the same, so that a local build and the released one report the same number.
- **A release candidate** is a tag with a suffix (`v10.1.0-rc.1`). The workflow builds it with `VersionPrefix` `10.1.0` and `VersionSuffix` `rc.1`, and marks the draft release as a prerelease.

The packages in [chattel/releasing.md](chattel/releasing.md) have `VersionPrefix` values of their own in their project files, and nothing here changes them.

## What a release commit contains

The commit that makes a release (on the minor's pull-request branch for a minor, on the patch's branch for a patch) holds, as `083a0746` did for 10.0.1:

- `VersionPrefix` in `Directory.Build.props`, for a patch; a minor's was already raised when the previous minor shipped.
- **`docs/release-notes/<version>.md`**: what is in the release. A minor's notes have an "Upgrading from" section for the previous minor and the section "While regions of the previous minor still run" ([ADR 0047](adr/0047-rolling-upgrades-within-a-major.md) point 4), and a "Known limits" section. A patch's notes say that it is fixes only and that processes of the minor's patches run together. Look at [10.0.0](release-notes/10.0.0.md) and [10.0.1](release-notes/10.0.1.md).
- **[`docs/upgrading.md`](upgrading.md)**: the version promise, what every upgrade asks and the steps from each release to the next (a patch: replace the binaries or the images, nothing else). What an operator does and sees in a minor is in its release notes, and the rows of [compatibility.md](compatibility.md) hold anything operator tooling depends on.
- The links: the docs index ([docs/README.md](README.md)) and the [README](../README.md) point at the current release's notes.

The gates for a candidate are the tasks [AGENTS.md](../AGENTS.md) lists: `mise run build`, `test`, `test:integration`, `test:viewer`, `test:containers` and `test:containers:tls`, all green on the commit to be tagged, on a quiet machine. A minor adds the rolling-upgrade test above. [`ci.yaml`](../.github/workflows/ci.yaml) runs the build and the unit tests (on Linux and on Windows), the integration tests without the crossing measurements, and the container tests with the TLS proxy tier, on every pull request, whatever branch it targets, and on every push to `master`. A pull request's run tests the result of merging it, so a pull request into `release/10.0` is checked as well as one into `master`. What it does **not** run on is the push of a merge onto a `release/` branch: there, the pull request's run is the one that counts. Tag the commit that pull request merged only after its checks passed, or run the gates by hand.

## Tags and what each one starts

| Tag | On | Starts |
| --- | --- | --- |
| `v10.1.0`, `v10.0.2` | The merge commit of the release's pull request, on `master` or on `release/10.0` | The **CD** workflow ([`cd.yaml`](../.github/workflows/cd.yaml)): archives, the draft release, the seed world, the checksums and the container images |
| `v10.1.0-rc.1` | The candidate commit | The same, with the draft release marked a prerelease and the version `10.1.0-rc.1` |
| `whip-client/v2.1.0`, `chattel/v3.0.0` | The commit that holds that package's `VersionPrefix` | The **Packages** workflow ([`packages.yaml`](../.github/workflows/packages.yaml)): [chattel/releasing.md](chattel/releasing.md) |

The CD trigger is a push of a tag that matches `v*.*.*`. It does not look at the branch: it builds the commit the tag names. Tag an annotated tag on the commit that CI passed, push it, and watch the run. A tag pushed again after deleting it waits for its first run to finish and then publishes over it.

## What CD publishes

Written from `cd.yaml` and `deploy/docker/docker-bake.hcl`. Nothing runs until a version tag is pushed.

**It publishes only what CI has passed.** The first job, "CI passed on these files" (`eng/ci_passed.sh`), looks for a successful "CI passed" check on the tagged commit, or on a parent of it that has the same files, and the archives and the images both wait for it. The parent is the usual case: when nothing else has reached the branch meanwhile, the merge commit of a release's pull request has the files of the pull request's last commit, which CI has tested. If the job fails, let CI pass on the tagged commit (re-run what failed), then re-run the workflow. CD runs no tests itself.

**To the draft GitHub release** (named `Halcyon <version>`, created as a draft with generated notes, a prerelease if the tag has a suffix; the owner reviews it and publishes it):

- **Archives**, built on a Linux and a Windows runner: `halcyon-<version>-linux-x64.tar.gz` and `halcyon-<version>-win-x64.zip`. Each holds self-contained, Release builds of the simulator (`Halcyon`), the user, grid and messaging servers, Aperture, the inventory, offline message and grid pages services, and the two command-line tools `halcyon-admin` and `hc-database`, with the run-time data they read (`bin/assets`, `bin/inventory`, `bin/data`, `database`), `ThirdPartyLicenses`, the sample configuration `Halcyon.sample.toml`, `LICENSE` and `README.md`. The instant-message bridge is in neither the archives nor the images (it is shelved and built from source).
- **`halcyon-seed-<version>.tar.gz`**, from the Linux runner: the Compose test grid's seed world (`mise run seed:build`), kept so that the rolling-upgrade test can seed the previous release's grid with its own world.
- **`SHA256SUMS`**, a checksum of every `halcyon-*` file on the release, made after both runners finish.

**To the GitHub container registry**, from the "Publish container images" job (logged in to `ghcr.io` as the workflow's actor with the run's token; `packages: write`):

- **Nine images**, `ghcr.io/halcyongrid/halcyon-<name>` (the registry is the lower-cased repository owner): `halcyon-simulator`, `halcyon-userserver`, `halcyon-gridserver`, `halcyon-messagingserver`, `halcyon-aperture`, `halcyon-inventoryserver`, `halcyon-offlinemessages`, `halcyon-gridpages` and `halcyon-tools` (the `halcyon-admin` and `hc-database` image). That is the `default` group of the bake file. `halcyon-imbridge` is not in it.
- **Two tags per image**: the version (`10.1.0`, or `10.1.0-rc.1`, no leading `v`) and `sha-<commit>`. **Never `latest`.**
- **Two platforms**, `linux/amd64` and `linux/arm64`, as one manifest list per image.
- Each push is tried up to three times, because the registry has answered a burst of pushes with a `403` that a second attempt cleared. If all three fail, the package's access setting is the cause: the paragraph "Publishing the images" in [containers.md](containers.md) says how the owner fixes it once, per package.

**CD does not publish** the NuGet packages (the Packages workflow does, from its own tags), a release page's text beyond the generated notes, or the documentation.

## Packages versioned on their own

Chattel, Chattel-AssetTools and Halcyon.Whip.Client are packed from this repository and published to NuGet by the Packages workflow, each with its own version in its project file and its own tag (`chattel/v…`, `whip-client/v…`). Halcyon builds them from source through project references, so a Halcyon release does not wait for them and they do not move with Halcyon's version. The account setup, the validation and the publishing steps are in [chattel/releasing.md](chattel/releasing.md).

## Who does what

| Step | Who |
| --- | --- |
| Branches, commits, tests, release notes, the version | Anyone, including a coding agent, on a branch |
| Pushing a branch, opening and merging the pull request | The owner |
| Tagging and pushing the tag | The owner |
| Reviewing and publishing the draft release | The owner |
| Fixing a package access setting on GHCR, creating the `nuget` environment | The owner |

## A minor, start to finish

1. Cut `release-<version>` from `master`. Collect the minor's work on it, each piece with its tests, its documentation and the compatibility rows it needs. Its first commit raises `VersionPrefix` in `Directory.Build.props` to this minor's number. Merge `master` into it after each patch of the previous minor, so the patch's fixes and notes reach it.
2. Run the gates on a quiet machine. Write the release notes, the upgrade steps and the links.
3. The owner opens the pull request into `master`, merges it when CI is green, tags `v<version>` on the merge commit (a candidate first, if wanted) and pushes the tag.
4. The owner reviews the draft release and the images, and publishes the release.
5. If the previous minor will get more patches, cut `release/<previous major>.<previous minor>` from its last tag (the tag, not `master`, which now holds this minor). This minor's own patches are released from `master` until the next minor merges.

## A patch, start to finish

**While `master` holds only the minor being patched** (10.0.2: the 10.1 work is still on `release-10.1.0`):

1. Collect the fixes on `fixes-<major>.<minor>.<N>` from `master` (the fix rule above). Set `VersionPrefix` and write the release notes and the upgrade steps on it.
2. Build and run the unit tests. The owner opens the pull request into `master`, merges it with a merge commit when its checks pass, tags `v<major>.<minor>.<N>` on the merge commit and pushes the tag.
3. The owner reviews and publishes the draft release.
4. Merge `master` into the next minor's collecting branch, so that the fixes and the notes reach it (the next minor keeps its own `VersionPrefix`).

**Once the next minor is on `master`:**

1. Cut `release/<major>.<minor>` from the minor's last tag, if it does not exist yet.
2. Collect the fixes on `fixes-<major>.<minor>.<N>` from `master` and have them merged into `master`, as above, without a version change.
3. Cut `release-<major>.<minor>.<N>` from `release/<major>.<minor>`; `git cherry-pick -x` the fixes; set `VersionPrefix` and write the release notes and the upgrade steps in the last commit.
4. Build and run the unit tests on it. The owner opens the pull request into `release/<major>.<minor>`, merges it when its checks pass, tags `v<major>.<minor>.<N>` on the merge commit and pushes the tag.
5. The owner reviews and publishes the draft release. The release notes also reach `master` (a pull request of the notes alone is enough), so that `master` names every release.
