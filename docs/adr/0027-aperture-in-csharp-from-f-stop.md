# 0027. Aperture comes into this repository as C#, from f-stop; the C++ server is retired

- Status: Accepted; point 4 replaced by [ADR aperture/0001](../aperture/adr/0001-downloads-share-one-limit-per-process-not-the-viewers-setting.md)
- Date: 2026-11-13
- Refines: 0018 (Aperture is no longer a separate project the upgrade guide only points at); replaces what 0017 point 6 said about Aperture

## Context

Aperture is the HTTP server that sends textures and meshes to viewers. Each region server runs one, on port 8000 by default. The simulator hands viewers `GetTexture` and `GetMesh` capability URLs that point at it, and drives it over a small HTTP control protocol: `/CAPS/HTT/ADDCAP`, `REMCAP`, `PAUSE`, `RESUME` and `LIMIT`, each carrying a shared token (`OpenSim/Region/CoreModules/Capabilities/AssetCapsModule.cs`, keys `use_aperture_server`, `aperture_server_port`, `aperture_server_caps_token`). Pausing is how a region crossing stops texture traffic for an avatar in transit (`docs/transit/avatar_transit_sequence.txt`). `LIMIT` applies the viewer's bandwidth slider.

On 2026-11-13 the owner said that Aperture is the way textures and meshes are served. Second Life no longer serves assets from its regions, and the region's own asset serving may be removed. Aperture should be extended to serve the modern `ViewerAsset` capability, rather than the simulator serving it (issue 103 on GitHub). Until then the plan had been to drop the prebuilt `bin/aperture.exe` and document Aperture as a separate project (ADR 0017 point 6, brief 05 item 6).

Two implementations exist:

- **Aperture**, `HalcyonGrid/aperture` (master `fa9c7b1`, 2018-11-08, Apache-2.0): about 6,750 lines of C++14 on Boost.Asio, with its own C++ WHIP client and a Rackspace Cloud Files reader. It is built with Conan 1 from the Bintray remotes, which shut down in 2021, against Boost 1.66, protobuf 3.5 and curl 7.56. Its last commit was a CI workaround because the Ubuntu build was broken. It has no releases or tags on GitHub; the only binary anyone has is the Windows `bin/aperture.exe` in this repository.
- **f-stop**, `kf6kjg/f-stop` (master `2d2104d`, 2018-02-20, MIT, 83 commits): the owner's re-implementation of Aperture in C#, on .NET Framework 4.6.1, reading assets through Chattel 2.1. It implements the asset route with HTTP Range, all five control routes, pausing with queued requests, and a negative cache. It has unit tests, and HTTP API tests that host it in-process against a Chattel local store. Its one open issue (#1) says bandwidth limits are stored but not applied. Its HTTP layer is Nancy, whose repository has been archived since 2021, and its configuration is Nini.

The owner does not want a C++ toolchain in this repository. Halcyon already contains everything Aperture reimplements in C++: Chattel, the WHIP client and the disk cache (ADR 0026).

## Decision

1. **f-stop comes into this repository with its history**, the way Chattel did (ADR 0026 point 1), and becomes Halcyon's Aperture: one project `InWorldz/Halcyon.Aperture/` (f-stop's library and executable merged), producing an executable named `aperture`, with tests in `tests/Halcyon.Aperture.Tests/`. The name operators and the simulator's configuration already use is kept; "f-stop" survives in the history.
2. **No C++ comes in, not even as history.** The C++ Aperture is the reference for behaviour, read from its own repository. It is retired, and `bin/aperture.exe` and `bin/aperture.example.cfg` are deleted. Its repository gets a `moved-to-halcyon` branch saying what replaced it, as ADR 0026 point 5 did for the others; archiving it is the owner's step.
3. **The wire protocol stays exactly as it is.** The asset route `/CAPS/HTT/{cap}/?texture_id=` or `?mesh_id=`, the five control routes and their token, the default port 8000, the content types, and Range and `Content-Range` behaviour are all unchanged, so the simulator's `AssetCapsModule` works with it unmodified. Where f-stop differs from the C++ server in a way a viewer or the simulator could notice, it follows the C++ server, unless the C++ behaviour is a defect; each difference that remains is listed in `docs/aperture/api.md`.
4. **Bandwidth limiting works.** `ADDCAP` and `LIMIT` are applied with the C++ server's algorithm: a token bucket per capability, and its rule that a request at the viewer's slider maximum (319,000) is raised to at least 625,000 bytes per second.
5. **It runs on what Halcyon runs on**: .NET 11, ASP.NET Core and Kestrel through the shared framework (the same reference brief 10 brings in for the admin API), Chattel and the WHIP client by project reference, Halcyon's logging, and Halcyon's configuration layer, so the move to TOML (ADR 0016) converts it along with everything else. Cloud Files is not carried over (Chattel 3 dropped it). Nancy, Nini, RestSharp, Flurl and the unused CSJ2K reference go.
6. **An old `aperture.cfg` still starts it, for one transition release.** If Aperture's own configuration is absent and an `aperture.cfg` is beside it, it reads `http_listen_port`, `caps_token`, `whip_url`, `cache_size` and `debug` from it, warns once, and ignores the Cloud Files keys with a warning naming them. The upgrade guide (ADR 0018) says how to move to the new file.
7. **It stays a separate process**, one per region server host as now, and is shipped in the Halcyon release for Windows and Linux. It is versioned with Halcyon and is not a NuGet package.
8. **`ViewerAsset` is served by Aperture.** It gets a route for the capability's parameter scheme and the asset types the target viewers fetch through it (ADR 0022). It never serves scripts, notecards or anything else whose access needs an inventory permission check. The simulator only registers the URL. Brief 14 item 6 is changed to match.
9. Decided on 2026-11-16, see the amendment below: Aperture is mandatory and the simulator's own `GetTexture` and `GetMesh` handlers are removed. Project-local decisions about Aperture, if any arise, start the series `docs/aperture/adr/` at 0001.

## Consequences

- One language and one build for everything a grid runs except the WHIP server. Aperture gets the same Chattel caching, WHIP connection handling and tests as the simulator, and a change that crosses the boundary (a new capability, the `ViewerAsset` scheme) is one commit.
- Grids get an Aperture binary for Linux for the first time since 2018, and one that is current on Windows.
- The texture path finally has an integration test: a simulator, Aperture and a WHIP server together, with a capability registered by the simulator and fetched with a Range.
- Operators replace `aperture.exe` with the new `aperture`. Their `aperture.cfg` keeps working for the transition release; a grid that used Cloud Files through Aperture has to move to WHIP, which no known grid does.
- The C++ server's performance is not a target. Kestrel serving cached byte ranges is not expected to be slower, but nobody has measured either one.

## Evidence

- `HalcyonGrid/aperture` at `fa9c7b1`: `aperture/request_handler.cpp` (routes, Range handling, content types), `aperture/TokenBucket.cpp`, `aperture/Settings.cpp` (configuration keys), `conanfile.txt`, `appveyor.yml`. GitHub API, 2026-11-13: not archived, last push 2018-11-09, five closed pull requests, no issues, releases or tags. Local clones: `/home/kf6kjg/develop/dev_halcyon/inworldz/aperture` (current with `HalcyonGrid`) and `/home/kf6kjg/develop/dev_halcyon/aperture` (older; its unmerged branches hold build and editor configuration only).
- `kf6kjg/f-stop` at `2d2104d`: `apertureAPI.md`, `Source/LibF_Stop/F_StopRouter.cs`, its tests; issue #1. Local clones `/home/kf6kjg/develop/dev_halcyon/f-stop` and `/home/kf6kjg/develop/dev_halcyon/inworldz/f-stop`, both at `2d2104d`. The second has an uncommitted package-version change and a 2018 stash, both of which only reorder or downgrade package references.
- NancyFx/Nancy: archived, last push 2021-01-24, last release 2.0.0 (2019-04-27).
- Issue 103 on GitHub (HalcyonGrid/halcyon#103), owner's note of 2026-11-13.
- Related: 0012, 0016, 0017, 0018, 0022, 0026; assets/0001.

## Amendment (2026-11-16, the owner): Aperture is mandatory

Point 9 said that removing the simulator's own `GetTexture` and `GetMesh` handlers, and making Aperture mandatory, waited until Aperture had served real viewers. The owner has decided both.

- **The simulator serves no textures or meshes.** `GetMeshHandler` in `AssetCapsModule`, which answered a `GetMesh` request with the whole asset base64-encoded, is removed, and so is the fallback to it when Aperture could not be reached (the simulator's `GetTexture` handler had gone earlier). The region only hands viewers Aperture's capability URL, for `GetTexture`, `GetMesh` and `ViewerAsset`, and drives Aperture over the control routes of point 3. The UDP texture and asset paths are not touched by this record; handoff brief 19 retires them message by message.
- **The `[Startup] use_aperture_server` switch is removed.** Aperture is always used. The region refuses to start, with a message that names the setting, when `aperture_server_caps_token` is not set: the token is the one setting Aperture itself will not run without, and the address needs no setting of its own (it is the region's host name and `aperture_server_port`, default 8000). A configuration that still has `use_aperture_server` starts, with one warning that the key is ignored, for one release (`ObsoleteSettings`).
- **What it removes** is the setting `use_aperture_server = false`: a grid that ran without Aperture now runs one, one per region server host (`docs/aperture/README.md`). That is a breaking change, listed in `docs/compatibility.md` (ADR 0018 allows it). It also ends the race between the asset server, the region and Aperture that issue 103 ("random textures missing") reported, since only one server is left to serve an asset.

## Amendment (2026-11-16, the owner): several Aperture instances behind a load balancer

Point 7 kept Aperture a separate process, one per region server host. The owner has decided that a grid may run several
instances behind a load balancer, without changing the wire protocol of point 3 or the capability design of point 8, and
without making it the default.

**Why Aperture stays stateful.** An instance keeps, per capability, whether it is registered, its bandwidth limit (a token
bucket shared by all of one avatar's requests) and whether it is paused. Making instances interchangeable would have meant
one of two things, and both were rejected: *signed stateless capabilities* (the capability carries its own limit and expiry)
cannot express a pause or a changed limit without reissuing the URL, which the viewer holds, and still leaves the bucket in
each instance's memory; a *shared state store* (a cache or database all instances use) adds a dependency and a round trip per
request for a bucket, to hold state that is small, cheap to rebuild and already known to the region. The region knows every
avatar's capability, limit and pause state, so it is the place to keep the truth, and the instances stay as simple as they were.

**The decision.** Three settings in `[Startup]`, all optional, documented in `docs/configuration.md`; with none of them nothing
changes:

1. `aperture_server_url` is the public base URL handed to viewers (default: the region's host name and
   `aperture_server_port`); the capability URL stays `{base}/CAPS/HTT/{capability}`. It can be a load balancer.
2. `aperture_server_control_urls` lists the base address of every instance (default: the one on the region's host). The region
   sends every control verb (`ADDCAP`, `REMCAP`, `PAUSE`, `RESUME`, `LIMIT`) to all of them, directly. A capability is
   offered when at least one instance acknowledged `ADDCAP`; failures on others are logged, at most one line per instance
   per 30 seconds, and repaired by the re-sync. The verbs after the registration are queued, sent in order per capability, and
   never run on the caller's thread: the deregistration used to run inside `CapabilitiesModule`'s lock.
3. `aperture_server_resync_seconds` (default 60, 0 is off): the region re-sends, to every instance, `ADDCAP` for each avatar it
   has registered, then `LIMIT` with the current bandwidth limit (not `ADDCAP`'s bandwidth, which Aperture does not adjust for
   the slider's maximum, point 4) and `PAUSE` if paused. A restarted or late instance catches up within one interval, which also
   ends the old defect that an Aperture restart made logged-in avatars' textures 404 until they logged in again. A pass is
   single-flight and walks four avatars at a time; a re-sync is queued behind the capability's other requests and checks, when it
   runs, that the capability has not been removed, so it cannot bring back what `REMCAP` took away.

**Login with no instance answering** does not refuse the login (the UDP texture paths remain until brief 19). The region
tries `ADDCAP` on every instance at once, again after 300 ms and 600 ms, within a budget of two seconds, on the login's thread and
not the scene's frame loop; if none acknowledged it logs an error and offers no `GetTexture`, `GetMesh` or `ViewerAsset`, as
point 9's amendment does for a single instance.

**The routing rule.** The load balancer must send all requests for one capability to the same instance, so that the per-avatar
limit holds: a consistent hash of the capability, which is the fourth piece of the path `/CAPS/HTT/{capability}`, and not of
the query, which carries the asset ID. The slash after the capability is optional in what viewers send (Firestorm has it, Cool VL
Viewer has none), so the hash must not include it. When an instance leaves, the capabilities that hashed to it move to another,
which has them (every verb went to all instances) and serves them with a fresh bucket. The balancer polls each instance's
`/health/ready` (ADR 0028), which every Halcyon process has.

**The balancer in the optional Compose overlay** (`deploy/compose/compose.aperture-scale.yaml`) is HAProxy 3.4 (the long-term
supported branch, as the inventory overlay's; moved from 3.2 in 10.1; the image is pinned by digest), with `balance hash path,field(4,/)` and
`hash-type consistent`. Caddy's path-hash policy was not tried. HAProxy's plain `balance uri` was tried and rejected: run against
two stand-in backends, it left the query out (the same instance for different queries) but hashed the trailing slash, so
`/CAPS/HTT/{cap}/?...` and `/CAPS/HTT/{cap}?...` went to different instances for four capabilities in eight. `path,field(4,/)`
sent all spellings and queries of every capability to one instance. `ApertureScaleTests` (category Containers) repeats that against
two real instances in the Compose grid with its ports moved, and adds the Range request through the balancer and the
stop, fail-over and re-sync of an instance.

**Consequences.** Additive: nothing changes for a grid that sets none of the settings except the re-sync and the shorter wait
at login, both listed in `docs/compatibility.md`. A capability is registered with the instances listed when the avatar logs in, so
an instance added to the list is known to avatars who log in afterwards; restart the simulator to include the others. A restarted
instance answers `404` for the capabilities it has not yet been re-sent, for at most one re-sync interval. Aperture's own code
did not change: the instances are the same program, and `/health/ready` already existed.

## Note (2026-11-21): what brief 19 left of the UDP asset paths

The sentence "Login with no instance answering does not refuse the login (the UDP texture paths remain until brief 19)" above is out of date. Brief 19 retired the UDP transfer of an asset **by id** (source 2) with one narrow exception, and kept the UDP texture path (`RequestImage`, which viewers still use for baked textures and as a fallback), source 3 and 4 transfers (items in objects and inventory, the estate covenant) and the other kept paths listed in `docs/legacy-viewer-paths.md`. With no Aperture instance answering, a login still proceeds; the region then serves an asset by id over UDP **only** to an agent whose capabilities lack `ViewerAsset`, or whose seed capability has not yet been fetched within 60 seconds of login (Cool VL Viewer decides UDP or HTTP at request time, before its capabilities arrive); every other agent is answered "unknown asset" (`TransferInfo` status -2). The owner may still prefer to refuse the login when `ViewerAsset` cannot be registered: not decided. Recorded by the coordinator as a factual note, not a change of decision.

Note (2026-11-22): the two cases this note describes are both gone. The owner removed the grace branch (serving an agent whose seed capability had not been fetched within 60 seconds of login: Halcyon carries no workaround for Cool VL Viewer's OpenSim-era routing, [legacy-viewer-paths.md](../legacy-viewer-paths.md#2-udp-asset-transfers)), and then the no-`ViewerAsset` case with it: see the next note. A source 2 transfer is now always answered "unknown asset".

## Note (2026-11-22): Aperture is mandatory at login

The owner asserted that Aperture is mandatory: there is no UDP asset fallback, and a login with no Aperture instance answering is refused. This replaces the sentence "Login with no instance answering does not refuse the login" in the instances amendment.

As built: `AssetCapsModule` sets `Caps.RefusalReason` (the fixed text "This grid's asset service is unavailable. Please try again later.", no address or detail) when no instance acknowledges the registration after the existing retry budget; `CapabilitiesModule.CreateCaps` then removes the agent's capabilities and throws `CapsRefusedException`; `Scene.NewUserConnection` and `NewUserLogin` refuse the agent with that reason, the same way a full region or a ban is refused. `UdpAssetFallback` is deleted.
