# 0001. Fork from OpenSimulator 0.6.5

- Status: Accepted
- Date: 2009-05 (approximate; see Confidence)
- Recorded: 2026-11-11, retrospectively from git history

## Context

Halcyon's git history begins with an import from InWorldz's SVN repository (65b5afe4, 2015-09-11) that dropped all earlier history: 4,279 files, `Version = "InWorldz 0.9.8 R5415"` in `OpenSim/Framework/Servers/VersionInfo.cs`. The headers in the imported source files had already been rewritten to "InWorldz Halcyon Developers" plus the OpenSimulator contributors' copyright (a follow-up commit, 21731d09, only repaired breakage from that header processing). Blob hashes therefore cannot be matched against upstream, and the README only says the project "was forked in 2010". That date is when InWorldz diverged in earnest, not the version it started from.

## Decision

Halcyon is a long-lived fork of OpenSimulator, taken from the OpenSimulator 0.6.5 code base (late May 2009) and never re-merged with upstream. The fork was made by InWorldz, before the 2015 import. Why InWorldz forked at that point is not recorded.

### Method and numbers

A research pass on 2026-11-10 compared 899 non-test `.cs` files under `OpenSim/` from the import against upstream OpenSimulator, after stripping the licence header comment, normalising line endings and trimming trailing whitespace. Number of files identical after normalisation:

| Upstream revision | Identical files of 899 |
| --- | --- |
| 0.6.4.1 | 216 |
| 0.6.5 / 0.6.5.1 | 298 (peak) |
| 0.6.6 | 260 |
| trunk 2009-03-09 | 216 |
| trunk 2009-05-05 | 270 |
| trunk 2009-05-25 | 293 |
| trunk 2009-06-01 | 290 |

Structure gives a bracket. Halcyon has `Framework/Servers/HttpServer`, `Services/UserService`, `Servers/Base`, `ServiceConnectors/User` and `RegionModulesController`, all of which upstream had by about 2009-05-05. It still has `ServiceConnectors` (upstream renamed it to `ServiceConnectorsOut` about 2009-06-14), `Services/AssetService` (layout dropped upstream 2009-06-15) and `Framework/Communications/Capabilities` (moved upstream 2009-06-18). `OpenSim/Servers/Base` was deleted from upstream trunk on 2009-05-18 but is present here and in the 0.6.5 tags, which favours the release branch over trunk. The Halcyon side was re-checked of these path claims against 65b5afe4; the upstream side and the file-match counts come from the research pass, whose upstream clone and scripts were not kept, and were not re-run for this record.

### Confidence

About 85% for "0.6.5, May 2009, give or take two weeks". Low for any single upstream commit. The tags 0.6.5-release (2009-05-25) and 0.6.5.1-release (2009-05-29) cannot be told apart by this method.

### What InWorldz removed and added by the import

Removed (in OpenSimulator 0.6.5, absent as source from 65b5afe4): the ODE, Bullet and stock PhysX physics plugins, the XEngine and DotNetEngine script engines, the SQLite, NHibernate and MSSQL data layers (OpenSim/Data holds only MySQL, Null and SimpleDB; some SQLite and NHibernate binaries remain in `bin/`), Hypergrid, the REST and RemoteController plugins, the standalone asset and inventory servers, the MXP and VWoHTTP clients, Python and MiniModule scripting, NPC, ContentManagementSystem and DataSnapshot.

Added: `Region/CoreModules/Agent/SceneView`, `Agent/BotManager`, `Region/Framework/AvatarTransit`, `Region/Framework/Connection`, `Data/SimpleDB`, and the whole `InWorldz/` tree (see records 0002, physics/0001, assets/0001, inventory/0001 and thoosa/0001).

## Consequences

- Halcyon predates OpenSimulator's ROBUST service architecture. It keeps separate User, Grid and Messaging servers under `OpenSim/Grid/` (`UserServer`, `GridServer`, `MessagingServer`, present at import and at the last pre-2026 commit 3125cc15), and its configuration, region-module and service-connector shapes are those of mid-2009 OpenSimulator.
- Upstream OpenSimulator documentation, modules and fixes after mid-2009 cannot be assumed to apply. Upstream code is not a merge source; anything wanted from it is a manual port.
- Much code still carries the `OpenSim.*` namespaces and the OpenSimulator contributors' copyright (see ADR 0003).
- Features the fork deleted (Hypergrid, XEngine, other physics engines) are not hiding in the tree waiting to be switched on.

## Evidence

- 65b5afe4 (2015-09-11, David Daeschler, "Initial import from SVN"); 707eac87 (2015-09-07, "Initial commit"); 21731d09 (2015-09-11, "Fix file breakage from header processing", touches only `ZephyrWind.cs`).
- `OpenSim/Framework/Servers/VersionInfo.cs` at 65b5afe4; `OpenSim/Grid/*` at 65b5afe4 and 3125cc15; `README.md` ("forked in 2010").
- The research notes `history-research.md` (kept outside this repository, in the halcyon-modernization working directory): the comparison table and the upstream commit references.
