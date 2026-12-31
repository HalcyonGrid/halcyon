# Changelog

## Unreleased

- The package's licence expression is `MIT AND BSD-3-Clause`, not `MIT`: `CloudFilesProvider/StratusAsset.cs` has been BSD-3-Clause (InWorldz Halcyon Developers) since it was first copied in, and every earlier version said only MIT. The package now carries its licence text (`LICENSE`) and `THIRD-PARTY-NOTICES.txt` with the notices of `StratusAsset.cs` and of LibLog (MIT, Damian Hickey), which earlier versions did not carry. Chattel-AssetTools carries `LICENSE` too. No code changed.

## 3.0.0 (in progress)

- Target .NET 10 and .NET 11 instead of .NET Framework 4.6.1. Consumers must use a supported modern .NET runtime.
- Remove Rackspace Cloud Files support and `AssetServerCF`. Use the WHIP or local-storage backend.
- Replace `StratusAssetExtensions.ToImage<T>()` with `ToImage()`, which returns a disposable `SkiaSharp.SKBitmap`. Update callers to dispose the returned bitmap.
- Rename the namespace `InWorldz.Data.Assets.Stratus` to `Chattel.Stratus` (the `StratusAsset` type and its extensions). Consumers change their `using` and any fully qualified name; the stored and wire bytes are unchanged (protobuf-net field numbers, pinned by the legacy-format fixtures in `TestLegacyFormats`).
- Move to SDK-style projects and central NuGet package versions. The published `InWorldz.Whip.Client` package remains a temporary compatibility dependency pending its own modernization.

- Add cancellable task-based `GetAssetAsync` and `PutAssetAsync`, plus optional `IAsyncAssetServer` for asynchronous transports. Cancellation stops the caller's wait; accepted writes continue and may succeed afterward.
- Fix empty-ID reads invoking the handler twice and querying storage, optional write-cache null dereferences, and default-local-storage recovery initialization.
- Fix write-cache restart replay: pending assets are uploaded even when present locally, and pending records remain after upload failure. A direct upstream `AssetExistsException` confirms delivery and clears the original record; unrelated aggregate failures still fail recovery. Stored formats are unchanged.
- Callback reads complete before returning on the calling thread and propagate handler exceptions consistently. This deliberately changes legacy joining calls, which returned after queuing the handler. The consumer audit and decision are in ADR 0011. Migrate latency-sensitive consumers to the task overload.
- Return the first successful parallel read without waiting for stalled replicas. Isolate replica failures and fall back across groups; `ReadGroupTimeout` defaults to 30 seconds per group. If no group succeeds, errors/timeouts throw instead of reporting a missing asset. Late faults are observed and late results cannot overwrite the selected result.
- The WHIP adapter reports a missing asset (null) only when the server answers that it does not have it. A lost connection, a request that cannot be sent, a server-side error or a refused password now fail the read instead of passing for a miss, so an outage is no longer reported as "asset not found". Requires Halcyon.Whip.Client 2.1.0, whose `AssetNotFoundError` marks the server's not-found answer.
- Concurrent same-ID writes share the original operation's failure as well as success. Writers with no storage destination now fail instead of silently discarding the asset.

- Add `ChattelConfiguration.SetUploadExclusions(server, filters)` (kf6kjg/chattel#5): per upstream server, a list of `AssetFilter`s; an asset matching any one is stored in local storage and not sent to that server, on a write or on write-cache replay. Opt-in: with no exclusions every asset goes to every server, as before. It needs local storage and throws without it. A group whose servers are all excluded for an asset counts as done, so a fallback group is not tried. The write-cache and local-storage formats are unchanged.

- Add real-disk recovery and containerized WHIP integration tests, a compiled quick start, mise-driven CI and tag-based NuGet delivery. Replace Travis/AppVeyor and legacy solution/nuspec packaging with the SDK build.

- Add `ChattelMetrics`, a public meter named `Chattel` with one instrument, `chattel.asset.duration` (a histogram in seconds), recorded with `System.Diagnostics.Metrics` for every read and write, once per source consulted (`local`, `whip` or `upstream`) with its operation and outcome as attributes. A consumer that does not listen to the meter pays almost nothing; one that exports metrics adds `ChattelMetrics.MeterName` to its list. No new package dependency and no change to stored formats or to any existing member. This is new public surface, so it is a minor-version change once 3.0.0 has been published; it ships inside 3.0.0, which has not.
