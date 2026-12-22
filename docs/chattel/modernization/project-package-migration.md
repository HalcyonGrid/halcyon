# Project and package migration (2026-11-12)

The solution is SDK-style, pinned to SDK 11.0.100 with mise/global.json. Libraries target net10.0 and net11.0; tests and SpeedTests target net11.0. Package versions are central. Assembly identities and test friend assemblies are preserved. Cloud Files provider code and its exclusive package graph are removed; `StratusAsset` remains because local storage and WHIP use it.

Updated direct dependencies: protobuf-net 3.4.40, NUnit 5.0.0, NSubstitute 6.2.0, log4net 3.6.0, Microsoft.NET.Test.Sdk 18.12.0, NUnit3TestAdapter 6.3.1. JPEG 2000 and JPEG decoding use CoreJ2K.Skia 2.4.1.108 and SkiaSharp 3.119.4, matching Halcyon's proven pairing. The newer SkiaSharp 4.x line needs separate CoreJ2K compatibility validation. Obsolete framework shim packages, Newtonsoft.Json, OpenStack and signed Flurl/JsonPatch packages are gone.

`InWorldz.Whip.Client` 1.1.0.6 has only a .NET Framework asset and produces NU1701. The existing transport/fixture tests pass, but a live-server integration test remains necessary before release. The client is slated for modernization in its own repository. Do not publish 3.0.0 until that compatibility gate is resolved.

The original .sln and .nuspec files remain temporarily for legacy CI history; the active build uses Chattel.slnx and SDK packing. The legacy CI workflows need replacement (see [integration and delivery](integration-and-delivery.md)). Full `dotnet format --verify-no-changes` currently fails on the legacy tab/brace style; it reports thousands of existing whitespace findings. Nullable analysis is enabled and currently emits warnings rather than failing the build.
