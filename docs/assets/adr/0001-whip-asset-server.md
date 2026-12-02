# 0001. Assets are stored in WHIP

- Status: Accepted
- Date: before 2015-09-11 (exact date not recorded)
- Recorded: 2026-11-11, retrospectively from git history

## Context

OpenSimulator 0.6.5 had a standalone AssetServer (ADR 0001 lists the standalone asset and inventory servers among the things absent from the first Halcyon commit). Halcyon regions fetch and store assets (textures, meshes, scripts, sounds, notecards, object archives) through the `IAssetServer` interface in `OpenSim.Framework`. By the first Halcyon commit (65b5afe4, 2015-09-11) the implementation behind that interface was not an OpenSimulator one.

## Decision

Halcyon stores assets in WHIP, a distributed asset server written inside InWorldz. WHIP is a separate program (github.com/HalcyonGrid/whip-server, with a low-level .NET client, whip-dotnet-client). It is not part of this repository.

What exists, and since when it is visible:

- At import, `OpenSim/Framework/Communications/Cache/WHIPAssetClient.cs` implements `IAssetServer` for WHIP, and the client library is the binary `bin/InWorldz.Whip.Client.dll`. `Halcyon.sample.ini` selects it with `asset_database = "whip"` and a URL of the form `whip://password@host:32700`. A comma-separated pair gives separate read and write servers.
- The import also contains a second asset client, `InWorldz/InWorldz.Data.Assets.Stratus`, which routes between WHIP and Rackspace Cloud Files, with its own cache. Its configuration calls the WHIP path `LegacySupport` and has a `WriteTarget` setting that can be "WHIP". So by the import, InWorldz was already moving away from WHIP as the only store. When that move began is not recorded.
- The WHIP server's own README lists what it was built to do: cheap single-copy storage once a peer is full, primary with replicas, scale-out by adding servers, partitioned file-based storage for quick backup and restore, built-in read caching, easy pruning of temporary avatar-appearance assets, online addition of nodes. It says WHIP "served InWorldz very well for 5 years for the storage of immutable assets", has no deduplication, and has been "extensively tested on Windows with relatively little runtime on Linux".
- Later changes in this repository: the Stratus INI section (892877bd, 2016-10-09), WHIP client rebuilt for .NET 4.5 (7ad4a18e, 2016-10-15) and a Mono shutdown fix (332ef711, 2016-10-14). Chattel, a separate library, now reads WHIP and Cloud Files assets and can combine servers in series and parallel. The Stratus client was removed on 2026-11-10 (c8354d74) in favour of Chattel, which is part of the 2026 modernization.

Why InWorldz built WHIP instead of using the OpenSimulator asset service or an existing key-value store is not recorded. The WHIP README states that it "is not intended to compete with or be a replacement for the very robust distributed databases and key/value stores available today"; that is its authors' own caveat, not a statement of why they chose to build it. A likely reason, which is an inference, is the scale of a large grid's asset set and the cost of running a general-purpose database for write-once data.

## Consequences

- The sample configuration points regions at a WHIP server, so a grid running it as shipped needs one (or, after the Stratus era, a Chattel-supported equivalent).
- WHIP is described by its README as storage for immutable assets, so an edit to an asset should be stored as a new asset rather than an overwrite.
- Windows has been the tested platform for WHIP, per its README.
- Asset-store changes involve three repositories: this one, WHIP, and the client library.

## Evidence

- 65b5afe4: `OpenSim/Framework/Communications/Cache/WHIPAssetClient.cs`, `bin/InWorldz.Whip.Client.dll`, `bin/Halcyon.sample.ini`, `InWorldz/InWorldz.Data.Assets.Stratus/StratusAssetClient.cs`.
- 892877bd, 332ef711, 7ad4a18e, c8354d74 (confirm with `git log -1 --stat`).
- `/home/kf6kjg/develop/dev_halcyon/whip-server/README.md` and `/home/kf6kjg/develop/dev_halcyon/chattel/README.md` (sibling repositories).
