# Architecture decision records

Each file here records one decision that shaped Halcyon: what the situation was, what was
decided, what followed from it, and the evidence. Records are numbered in the order they were
written, not in the order the decisions were made, and are not edited once accepted; a change
of mind is a new record that supersedes the old one. [ADR 0000](0000-record-architecture-decisions.md)
explains the format.

This series holds the decisions that bind Halcyon as a whole. A decision that concerns one project, and nobody who does not work on it, is recorded in that project's own series in `docs/<project>/adr/`, next to its documentation. Cite a record in this series by its number ("ADR 0008") and a record in a project series by series and number ("ADR physics/0002"); the number in a file name is its number within its own series. Every series is numbered without gaps.

Records 0001 to 0007 were written in November 2026 from the git history, long after the
decisions themselves. Many of the largest choices (the script engine, the physics engine, the
asset server) were made inside InWorldz before the code was published in 2015 and left no
written rationale; those records say plainly what is evidence and what is inference.

| # | Decision | Status | Decided |
| --- | --- | --- | --- |
| 0000 | [Record architecture decisions](0000-record-architecture-decisions.md) | Accepted | 2026-11-10 |
| 0001 | [Fork from OpenSimulator 0.6.5](0001-fork-from-opensimulator-0-6-5.md) | Accepted | 2009-05 |
| 0002 | [Phlox is the script engine](0002-phlox-script-engine.md) | Accepted | before 2015-09-11 |
| 0003 | [Release as open source under the name Halcyon, and keep one codebase for many grids](0003-open-source-as-halcyon.md) | Accepted | 2015-09-07 |
| 0004 | [Drop Prebuild; check in the project and solution files](0004-drop-prebuild-for-checked-in-projects.md) | Accepted | 2018-05-06 |
| 0005 | [LibreMetaverse replaces libopenmetaverse](0005-libremetaverse-replaces-libopenmetaverse.md) | Accepted | 2016-12-05 |
| 0006 | [JWT for remote admin and remote console, with a hand-written implementation](0006-jwt-for-remote-admin-and-console.md) | Superseded by 0019 | 2016-09-08 |
| 0007 | [Map subsystem removed ("killmap"), then partly restored](0007-map-subsystem-removed-then-restored.md) | Reversed | 2018-08-18 |
| 0008 | [Target .NET 11 with SDK-style projects; drop .NET Framework and Mono](0008-target-dotnet-11-sdk-projects.md) | Accepted | 2026-11-10 |
| 0009 | [mise manages the developer toolchain](0009-mise-for-developer-tooling.md) | Accepted | 2026-11-10 |
| 0010 | [Dependencies come from NuGet, versions pinned centrally](0010-dependencies-from-nuget.md) | Accepted | 2026-11-10 |
| 0011 | [Stay on LibreMetaverse 3 and adapt to its immutable structs](0011-libremetaverse-3-immutable-structs.md) | Accepted | 2026-11-11 |
| 0012 | [No run-time plugin loading; eight assemblies; an abstraction needs two implementations](0012-no-runtime-plugin-loading.md) | Accepted; physics seam amended by physics/0003; communications seam amended by 0040; "namespaces did not change" amended by 0039 | 2026-11-11 |
| 0013 | [Vendor the Phlox compiler and virtual machine](0013-vendor-phlox.md) | Superseded by 0025 | 2026-11-11 |
| 0014 | [SkiaSharp and CoreJ2K for imaging; texture layer boundaries are estimated](0014-skiasharp-and-corej2k-for-imaging.md) | Accepted | 2026-11-11 |
| 0015 | [Integration tests start real dependencies with Testcontainers](0015-testcontainers-for-integration-tests.md) | Accepted | 2026-11-11 |
| 0016 | [Configuration moves to TOML, read by a Halcyon-owned layer](0016-toml-configuration.md) | Accepted, refined by 0017 and 0018 | 2026-11-12 |
| 0017 | [A compatibility contract with the operator tooling around Halcyon](0017-downstream-compatibility-contract.md) | Superseded by 0018 | 2026-11-12 |
| 0018 | [Breaking changes are allowed; the upgrade path for grids run with website toolkits is a deliverable](0018-migration-path-for-grids-run-with-website-toolkits.md) | Accepted, refined by 0027 | 2026-11-12 |
| 0019 | [One admin API with opaque tokens in a RESP-compatible store](0019-one-admin-api-opaque-tokens.md) | Implemented (brief 10, 2026-11-16); the console routes removed by amendment 3 (2026-11-18) | 2026-11-12 |
| 0020 | [Grid setup becomes first-party: accounts, regions and a bootstrap command](0020-first-party-grid-setup.md) | Accepted | 2026-11-12 |
| 0021 | [Passwords are stored with Argon2id, upgraded on login](0021-argon2id-password-storage.md) | Accepted | 2026-11-12 |
| 0022 | [Viewer support: Firestorm's OpenSim build is the target; modern paths in, legacy paths out](0022-viewer-support-target.md) | Accepted | 2026-11-12 |
| 0023 | [Halcyon will build its own WebRTC voice, but not in this release](0023-own-webrtc-voice-later.md) | Accepted | 2026-11-12 |
| 0024 | [Phlox moves into this repository after its ANTLR 4 upgrade; it stays its own assembly](0024-absorb-phlox-after-antlr4.md) | Implemented; point 2 superseded by 0025 | 2026-11-12 |
| 0025 | [Import Phlox now, unfinished modernization included; port it to ANTLR 4 here](0025-import-phlox-now-port-antlr4-here.md) | Implemented | 2026-11-12 |
| 0026 | [Chattel and the WHIP client move into this repository; they stay published packages](0026-chattel-and-whip-client-move-here.md) | Implemented | 2026-11-12 |
| 0027 | [Aperture comes into this repository as C#, from f-stop; the C++ server is retired](0027-aperture-in-csharp-from-f-stop.md) | Accepted; point 4 replaced by aperture/0001 | 2026-11-13 |
| 0028 | [Container images, health endpoints and Kubernetes](0028-container-images-health-endpoints-and-kubernetes.md) | Accepted | 2026-11-14 |
| 0029 | [What runs in the region process, and what may move out](0029-what-runs-in-the-region-process.md) | Accepted; point 8 (split of the client stack held for later) confirmed 2026-11-18 | 2026-11-15 |
| 0030 | [Viewer-facing URLs are configured, and TLS terminates at a proxy](0030-viewer-facing-urls-are-configured-and-tls-terminates-at-a-proxy.md) | Accepted | 2026-11-18 |
| 0031 | [The admin API is its own assembly, shared by the simulator and the grid servers](0031-admin-api-assembly.md) | Accepted | 2026-11-15 |
| 0032 | [Every grid-side service other than a region scales horizontally](0032-grid-services-scale-horizontally.md) | Accepted | 2026-11-16 |
| 0033 | [Halcyon is a complete grid without the website toolkit](0033-halcyon-is-a-complete-grid-without-the-website-toolkit.md) | Accepted | 2026-11-16 |
| 0034 | [The grid has one shared state store, a Valkey or Garnet that every service uses](0034-grid-shared-state-store.md) | Accepted | 2026-11-16 |
| 0035 | [A resident's text is stored as utf8mb4](0035-resident-text-is-utf8mb4.md) | Accepted | 2026-11-16 |
| 0036 | [Admin API access by granted scopes and role templates, not god levels](0036-admin-api-access-by-granted-scopes.md) | Accepted | 2026-11-16 |
| 0037 | [Typed operations in the admin API: a route for every operator task, no remote console](0037-typed-operations-in-the-admin-api.md) | Accepted (the owner, 2026-11-17; brief 43 builds it) | 2026-11-17 |
| 0038 | [Metrics are recorded with System.Diagnostics.Metrics and exported over OTLP; the old statistics are removed](0038-metrics-through-system-diagnostics-metrics-and-otlp.md) | Implemented (brief 45, 2026-11-17) | 2026-11-16 |
| 0039 | [Halcyon names its own code](0039-halcyon-names-its-own-code.md) | Accepted (brief 46; stage A done 2026-11-17) | 2026-11-17 |
| 0040 | [Standalone mode is removed; the simulator runs only as a grid region](0040-standalone-mode-is-removed.md) | Implemented (the owner's decision of 2026-11-13, issue #35; brief 47, 2026-11-17) | 2026-11-13 |
| 0041 | [Comparing a real viewer's traffic on Second Life and on Halcyon: capture at the viewer, reduce to a secret-free signature, compare by scenario](0041-observing-viewer-region-traffic.md) | Accepted | 2026-11-19 |
| 0042 | [PBR (glTF) materials: face references in the extra parameters, overrides in the render materials record, every material document checked and rewritten](0042-pbr-materials.md) | Accepted | 2026-11-20 |
| 0043 | [Terrain PBR: a region's four materials stored beside its legacy textures, told to every viewer, their overrides served through ModifyRegion](0043-terrain-pbr.md) | Accepted | 2026-11-21 |
| 0044 | [Names that are unique are unique by confusable skeleton, each within its own set](0044-names-are-unique-by-confusable-skeleton.md) | Accepted 2026-11-22 (existing names are never affected; only new ones) | 2026-11-20 |
| 0045 | [Region crossings: authority moves with the crossing message, the controls follow the avatar, and there is no shadow simulation](0045-region-crossings-move-authority-with-the-crossing.md) | Accepted (2026-11-22; revised the same day after the owner's trust-model decision: no longer needs ADR 0046) | 2026-11-22 |
| 0046 | [Requests between regions are signed: a secret per region from the grid server, a key per pair, a time and a nonce](0046-requests-between-regions-are-signed.md) | Proposed, shelved 2026-11-22 (regions on a grid are trusted; the design for the day regions are run by other operators) | 2026-11-22 |
| 0047 | [Rolling upgrades within a major: the databases, then the grid services one copy at a time, then the regions; a minor only adds](0047-rolling-upgrades-within-a-major.md) | Accepted (2026-11-23, every recommended answer) | 2026-11-22 |
| 0048 | [A slow rider never holds a vehicle: the rider's avatar stays present and seated without its viewer, travels on with the vehicle, the viewer takes it over wherever it is, and a new login ends the waiting session everywhere](0048-a-slow-rider-never-holds-a-vehicle.md) | Accepted | 2026-12-07 |
| 0049 | [A closed parcel hides its avatars: each avatar and each object has one privacy zone, every message to a viewer and every script's view of an avatar passes one check of two zones, and the avatar sound options are obeyed for each listener](0049-a-closed-parcel-hides-its-avatars-and-the-avatar-sound-options-are-obeyed.md) | Accepted (2026-12-08; revised 2026-12-07: scripts follow the zone rule) | 2026-12-07 |
| 0050 | [A standing rider crosses a border with its ride: entry is one question asked of the region that owns the ground, answered across a border from an in-memory copy of the neighbour's access data, and an avatar's own velocity crosses with it](0050-a-standing-rider-crosses-with-its-ride.md) | Accepted | 2026-12-08 |
| 0051 | [Getting in: sign-up, terms, password reset, a signed-in built-in browser and two-factor login are each a switch that is off; the login service decides everything, and the grid pages are its web face](0051-getting-in-the-login-service-decides-and-the-grid-pages-are-its-web-face.md) | Accepted | 2026-12-08 |
| 0052 | [A website's account jobs through the admin API: a password check that goes through the login's own limits, account changes under the takeover rule, and the grid's counts, all served by the user server](0052-a-websites-account-jobs-through-the-admin-api.md) | Accepted; amended before release (counters read, not written; a ceiling per account) | 2026-12-22 |

Records from 0008 onward document the 2026 modernization.

## Project series

| Series | Covers | Records |
| --- | --- | --- |
| [phlox](../phlox/adr/README.md) | The LSL compiler and virtual machine (`InWorldz/Halcyon.Phlox`), imported with its own records. | 10 |
| [physics](../physics/adr/README.md) | The physics engines: the old PhysX plugin and Jolt Physics (`InWorldz/Halcyon.Physics`). | 5 |
| [assets](../assets/adr/README.md) | Asset storage: WHIP and Chattel. | 2 |
| [chattel](../chattel/adr/README.md) | The Chattel asset library (`InWorldz/Chattel`, `InWorldz/Chattel-AssetTools`), imported with its own records. | 12 |
| [whip-client](../whip-client/adr/README.md) | The WHIP .NET client (`InWorldz/Halcyon.Whip.Client`), imported with its own records. | 8 |
| [inventory](../inventory/adr/README.md) | Inventory storage (`InWorldz/InWorldz.Data.Inventory.Cassandra` and its MySQL replacement) and the inventory service (AISv3). | 5 |
| [thoosa](../thoosa/adr/README.md) | Protobuf serialization of scene objects (`InWorldz/InWorldz.Region.Data.Thoosa`). | 1 |
| [scripting](../scripting/adr/README.md) | The LSL API that scripts see (`InWorldz/InWorldz.Phlox.Engine`): behaviour of its functions. | 2 |
| [messaging](../messaging/adr/README.md) | In-world instant messages on a resident's phone: a stock XMPP server and a Halcyon bridge (`Halcyon.ImBridge`). | 1 |
| [offline-messages](../offline-messages/adr/README.md) | The offline message service (`Halcyon.OfflineMessages`): storage in the shared `offlines` table, claim then acknowledge, expiry and limits. | 1 |
| [aperture](../aperture/adr/README.md) | Aperture (`src/Halcyon.Aperture/`): how it sends textures, meshes and the other assets viewers fetch by id. | 1 |

## Records that changed number

Earlier notes, briefs and commit messages may use the numbers these records were first given. Moving records out to project series and closing the gaps changed them:

| Was | Now | Decision |
| --- | --- | --- |
| 0003 | physics/0001 | [PhysX is the physics engine; BasicPhysics is the fallback](../physics/adr/0001-physx-physics-engine.md) |
| 0004 | assets/0001 | [Assets are stored in WHIP](../assets/adr/0001-whip-asset-server.md) |
| 0005 | inventory/0001 | [Inventory storage: Cassandra with MySQL fallback, then MySQL only](../inventory/adr/0001-inventory-storage-cassandra-then-mysql.md) |
| 0006 | thoosa/0001 | [Thoosa: protobuf serialization of scene objects](../thoosa/adr/0001-thoosa-protobuf-region-serialization.md) |
| 0007 | 0003 | [Release as open source under the name Halcyon, and keep one codebase for many grids](0003-open-source-as-halcyon.md) |
| 0008 | 0004 | [Drop Prebuild; check in the project and solution files](0004-drop-prebuild-for-checked-in-projects.md) |
| 0009 | 0005 | [LibreMetaverse replaces libopenmetaverse](0005-libremetaverse-replaces-libopenmetaverse.md) |
| 0010 | 0006 | [JWT for remote admin and remote console, with a hand-written implementation](0006-jwt-for-remote-admin-and-console.md) |
| 0011 | 0007 | [Map subsystem removed ("killmap"), then partly restored](0007-map-subsystem-removed-then-restored.md) |
| 0020 | 0008 | [Target .NET 11 with SDK-style projects; drop .NET Framework and Mono](0008-target-dotnet-11-sdk-projects.md) |
| 0021 | 0009 | [mise manages the developer toolchain](0009-mise-for-developer-tooling.md) |
| 0022 | 0010 | [Dependencies come from NuGet, versions pinned centrally](0010-dependencies-from-nuget.md) |
| 0023 | 0011 | [Stay on LibreMetaverse 3 and adapt to its immutable structs](0011-libremetaverse-3-immutable-structs.md) |
| 0024 | 0012 | [No run-time plugin loading; eight assemblies; an abstraction needs two implementations](0012-no-runtime-plugin-loading.md) |
| 0025 | 0013 | [Vendor the Phlox compiler and virtual machine](0013-vendor-phlox.md) |
| 0026 | 0014 | [SkiaSharp and CoreJ2K for imaging; texture layer boundaries are estimated](0014-skiasharp-and-corej2k-for-imaging.md) |
| 0027 | assets/0002 | [Assets go through Chattel; the simulator caches no assets](../assets/adr/0002-assets-through-chattel-no-simulator-cache.md) |
| 0028 | 0015 | [Integration tests start real dependencies with Testcontainers](0015-testcontainers-for-integration-tests.md) |
| 0029 | physics/0002 | [Jolt Physics replaces PhysX](../physics/adr/0002-jolt-physics-replaces-physx.md) |
| 0030 | 0016 | [Configuration moves to TOML, read by a Halcyon-owned layer](0016-toml-configuration.md) |
| 0031 | 0017 | [A compatibility contract with the operator tooling around Halcyon](0017-downstream-compatibility-contract.md) |
| 0032 | 0018 | [Breaking changes are allowed; the upgrade path for grids run with website toolkits is a deliverable](0018-migration-path-for-grids-run-with-website-toolkits.md) |
| 0033 | 0019 | [One admin API with opaque tokens in a RESP-compatible store](0019-one-admin-api-opaque-tokens.md) |
| 0034 | 0020 | [Grid setup becomes first-party: accounts, regions and a bootstrap command](0020-first-party-grid-setup.md) |
| 0035 | 0021 | [Passwords are stored with Argon2id, upgraded on login](0021-argon2id-password-storage.md) |
| 0036 | 0022 | [Viewer support: Firestorm's OpenSim build is the target; modern paths in, legacy paths out](0022-viewer-support-target.md) |
| 0037 | 0023 | [Halcyon will build its own WebRTC voice, but not in this release](0023-own-webrtc-voice-later.md) |
| 0038 | 0024 | [Phlox moves into this repository after its ANTLR 4 upgrade; it stays its own assembly](0024-absorb-phlox-after-antlr4.md) |
| 0039 | 0025 | [Import Phlox now, unfinished modernization included; port it to ANTLR 4 here](0025-import-phlox-now-port-antlr4-here.md) |
