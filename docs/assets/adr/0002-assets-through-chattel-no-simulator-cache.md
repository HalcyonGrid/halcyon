# 0002. Assets go through Chattel; the simulator caches no assets

- Status: Accepted
- Date: 2026-11-11

## Context

Region code reached assets through `IAssetCache`, whose one implementation called an `IAssetServer` (a direct WHIP client, or the Stratus router over WHIP and Rackspace Cloud Files) and received results through `IAssetReceiver` callbacks. Along that path sat several caches:

- a negative cache that remembered for five minutes that an asset was missing, so an asset uploaded through one simulator could stay invisible to another;
- in the Cloud Files client, an in-memory cache filled before the upstream write had succeeded, and a disk write-back cache that called `Environment.Exit` on an I/O error;
- a `CoreAssetCache` region module that nothing consumed.

The project owner identified this caching as the source of real timing bugs. Chattel is the owner's library for reading and writing assets against WHIP and Cloud Files, with the request coalescing and optional local storage that such access needs.

## Decision

`OpenSim.Framework.AssetStore` is the simulator's only access to assets. It holds a Chattel reader and writer and has no interface in front of it, there being one implementation. It keeps nothing between calls: every read goes to Chattel, a miss is not remembered, and storing an asset that already exists is treated as success because assets are immutable.

The checks that keep object, script and notecard assets from being handed to raw network requests moved into it unchanged.

Chattel's own local storage (a permanent on-disk copy of everything read or written) is a cache by another name and is off unless `[Assets] LocalStoragePath` is set. With local storage and no `asset_server_url`, assets live on local disk only; tests and development use that.

`[Network] asset_server_url` keeps its form (`whip://password@host:port`, or an `R:`/`W:` pair), so existing configurations keep working. `asset_database` and the Stratus section are gone.

## Consequences

- Every asset read is a round trip to the asset server unless local storage is enabled. The previous design had no positive cache on the WHIP path either, so this should not be slower than before; it has not been measured.
- Caches of data derived from assets (compiled scripts, physics hulls and meshes) are untouched. They are keyed by immutable asset ids and are a separate question.
- Chattel on NuGet (2.1.1.104, 2018) targets .NET Framework 4.6.1. It loads and works on .NET 11, verified by `AssetStoreTests` against local storage, and its WHIP client reached the socket connect in a manual start. Since 2026-11-13 it has been run against the real whip-server in a container (`WhipAssetTests`, `SimulatorBootTests`): reads, writes, misses, the two-store visibility case and the R:/W: form all work. That run found that a duplicate store was not recognised as one (`AssetServerWHIP` now maps the server's "asset already exists" answer to `AssetExistsException`). A Chattel release for modern .NET would remove the compatibility warning.
- Rackspace Cloud Files is not exposed in configuration. Chattel still supports it; wiring it up is a few lines in `AssetStore.FromConfig` if a grid needs it.
- The R/W split uses two Chattel configurations, one for the reader and one for the writer.
- Callback-style reads now run on the .NET thread pool rather than a dedicated pool.

## Evidence

- `OpenSim/Framework/AssetStore.cs`, `OpenSim/Framework/Tests/AssetStoreTests.cs`.
- Removed: `AssetCache.cs`, `WHIPAssetClient.cs`, `IAssetCache.cs`, `IAssetServer.cs`, `IAssetReceiver.cs`, `IImprovedAssetCache.cs`, `CoreAssetCache.cs`, and earlier (c8354d74) the Stratus project.
