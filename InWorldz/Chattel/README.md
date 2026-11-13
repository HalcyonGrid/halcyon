# Chattel

Chattel reads and writes immutable Halcyon assets through local disk and WHIP
asset servers. Chattel 3 targets .NET 10 and .NET 11. Cloud Files support has been
removed; see [CHANGELOG.md](CHANGELOG.md) for migration details.

Install the `Chattel` NuGet package for storage. `Chattel-AssetTools` adds JPEG and
JPEG 2000 decoding through CoreJ2K/SkiaSharp; `asset.ToImage()` returns an owned
`SKBitmap` that the caller disposes. Version 3.0.0 is in development and has not
been published by this modernization.

The reader checks local storage, then upstream server groups in order, querying
each group's servers in parallel and returning the first successful response.
Replica failures do not hide a healthy response. A group falls back when all its
servers finish without an asset or its deadline expires. Set
`ChattelConfiguration.ReadGroupTimeout` before creating the reader; the default
is 30 seconds per group. If no group succeeds, failures/timeouts throw; reads
that receive only missing responses return null. Successful remote reads can
populate local storage. The writer stores locally and attempts upstream delivery. When configured
with both local storage and an upstream, the write cache tracks unfinished
uploads for replay when the writer is reconstructed. Asset content is protobuf;
the local tree and write-cache formats remain compatible with legacy assets.
Applications supply configuration and choose logging through LibLog.

Run the following local-storage example with
`mise exec -- dotnet run --project samples/QuickStart`. Its source is compiled
as part of the solution:

```csharp
using System;
using System.IO;
using Chattel;
using InWorldz.Data.Assets.Stratus;

var directory = Directory.CreateTempSubdirectory("chattel-example-");
try
{
    var config = new ChattelConfiguration(directory.FullName);
    var writer = new ChattelWriter(config);
    var reader = new ChattelReader(config);
    var asset = new StratusAsset
    {
        Id = Guid.NewGuid(), Name = "example", Description = "local asset",
        CreateTime = DateTime.UtcNow, Data = new byte[] { 1, 2, 3 }
    };

    await writer.PutAssetAsync(asset);
    var loaded = await reader.GetAssetAsync(asset.Id);
    if (loaded == null || !asset.Equals(loaded)) throw new InvalidOperationException("Round trip failed.");
    Console.WriteLine($"Read {loaded!.Data.Length} bytes");

    // Compatibility callback completes on the calling thread before returning,
    // including when joining an active read. Use the task overload to avoid blocking.
    reader.GetAssetAsync(asset.Id, result => Console.WriteLine(result?.Name));
}
finally
{
    directory.Delete(true);
}
```

For WHIP, create `AssetServerWHIP` with a title, host, port and password, and pass
it to `ChattelConfiguration`. For recovery, use its constructor accepting an
existing local directory, write-cache file path, record capacity (at least two),
and upstream. Dispose the server after all operations have completed. The legacy
WHIP client still has blocking startup/send/write operations; task-based reads
wait through its callback. Read-group deadlines permit fallback and retry but do
not abort outstanding transport requests. A missing read returns null. Cancellation stops a
caller's wait; it does not roll back an accepted write. Keep the writer, backend
and asset alive and stable until the accepted operation finishes.

Build and validate on Linux:

```sh
mise install
mise run restore
mise run build:release
mise run test
mise run test:integration
mise run format
mise run pack
```

Unit tests need no external services. Integration tests use isolated temporary
directories and Testcontainers to build and start the real C++ WHIP server from
pinned upstream source. Docker with Linux containers and internet access are
required; the first build can take several minutes. A server build or startup
failure fails the suite. No grid credentials or sibling checkout is required.
Packages and symbols go to `artifacts/packages`. The formatting check covers
`tests/` and `samples/`; legacy `Source/` normalization is deferred to preserve
BOMs and line endings. See [ADR 0010](docs/adr/0010-integration-and-delivery.md).

[CI](.github/workflows/ci.yaml) builds, tests, checks formatting and packs on every
push and PR. [Delivery](.github/workflows/cd.yaml) validates version tags, repeats
those checks, packs the tag version, attaches packages to a draft GitHub release,
and publishes packages and symbols to NuGet. It is restricted to `kf6kjg/chattel`.
See [the release runbook](docs/releasing.md) for account setup, remaining release
blockers and commands the owner runs. Architecture records are in [docs/adr](docs/adr/README.md).
