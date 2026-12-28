# Third-party licences

What Halcyon ships that is not Halcyon's own, and where each licence text is. The release archives carry this directory. Halcyon itself is BSD 3-Clause ([LICENSE](../LICENSE)); Phlox, Chattel and the WHIP client are in this repository under their own licences, and their texts are here too, because the archives do not carry the source tree: [Phlox.txt](Phlox.txt); [Chattel.txt](Chattel.txt), MIT, with the notices of its two files under other licences (`StratusAsset.cs`, BSD-3-Clause, and LibLog, MIT); the WHIP client in [Apache-2.0.txt](Apache-2.0.txt).

The list is the packages the shipped programs (the ten the release workflow [`cd.yaml`](../.github/workflows/cd.yaml) publishes: the simulator, the grid servers, Aperture, the grid pages, `halcyon-admin` and `hc-database`) restore, direct and transitive, as `dotnet list <project> package --include-transitive` shows them against [`Directory.Packages.props`](../Directory.Packages.props). Test-only packages (NUnit, NSubstitute, Testcontainers and the like) are not shipped and not listed. Where a package carries its own licence file, that file is copied unchanged; otherwise the text is the standard one for the licence the package declares, with the copyright holder it declares. When a package is added, removed or upgraded to a different licence, or an upgrade brings a new package in transitively, update this directory in the same commit. A package's own notices file (`THIRD-PARTY-NOTICES`, `THIRD_PARTY_NOTICES`) is part of its licence terms where it holds BSD or MIT notices: copy it here unchanged.

| Library | Version | Licence | Text |
| --- | --- | --- | --- |
| LibreMetaverse (and its `LibreMetaverse.*` packages) | 3.5.0 | BSD-3-Clause | [LibreMetaverse.txt](LibreMetaverse.txt) (with the libsecondlife notice it derives from) |
| ZlibCore (LibreMetaverse's zlib port) | 2.0.3 | BSD-3-Clause, with the JZlib and Lapo Luchini notices | [ZlibCore.txt](ZlibCore.txt) |
| CoreJ2K, CoreJ2K.Skia | 2.4.2.112 | BSD-3-Clause (JJ2000) | [CoreJ2K.txt](CoreJ2K.txt) |
| SkiaSharp and native assets | 4.159.0 | MIT; Skia BSD-3-Clause | [SkiaSharp.txt](SkiaSharp.txt), [SkiaSharp-native-notices.txt](SkiaSharp-native-notices.txt) |
| JoltPhysicsSharp, JoltPhysics.Native (Jolt Physics) | 2.30.0, 1.4.0 | MIT | [JoltPhysics.txt](JoltPhysics.txt) |
| XmlRpcCore | 4.0.0.4 | BSD-3-Clause | [XmlRpcCore.txt](XmlRpcCore.txt) |
| C5 | 3.0.0 | MIT | [C5.txt](C5.txt) |
| protobuf-net, protobuf-net.Core | 3.4.51 | Apache-2.0 | [protobuf-net.txt](protobuf-net.txt), [Apache-2.0.txt](Apache-2.0.txt) |
| OpenTelemetry, OpenTelemetry.Api, OpenTelemetry.Api.ProviderBuilderExtensions, OpenTelemetry.Exporter.OpenTelemetryProtocol | 1.21.0 | Apache-2.0 | [Apache-2.0.txt](Apache-2.0.txt), [OpenTelemetry.txt](OpenTelemetry.txt) |
| log4net | 3.6.0 | Apache-2.0 | [Apache-2.0.txt](Apache-2.0.txt) |
| SQLitePCLRaw, SQLite (e_sqlite3) | 3.0.5, 3.53.4 | Apache-2.0; SQLite is public domain | [Apache-2.0.txt](Apache-2.0.txt), [SQLite.txt](SQLite.txt) |
| Antlr4.Runtime.Standard | 4.13.1 | BSD-3-Clause | [MIT-and-BSD-packages.txt](MIT-and-BSD-packages.txt) |
| Tomlyn | 2.11.1 | BSD-2-Clause | [MIT-and-BSD-packages.txt](MIT-and-BSD-packages.txt) |
| MySqlConnector | 3.0.0 | MIT | [MIT-and-BSD-packages.txt](MIT-and-BSD-packages.txt) |
| BouncyCastle.Cryptography | 2.7.0 | MIT | [MIT-and-BSD-packages.txt](MIT-and-BSD-packages.txt) |
| MailKit, MimeKit.Core | 5.0.0 | MIT | [MIT-and-BSD-packages.txt](MIT-and-BSD-packages.txt) |
| Microsoft.AspNetCore.OpenApi, Microsoft.OpenApi | 11.0.1, 3.11.0 | MIT | [MIT-and-BSD-packages.txt](MIT-and-BSD-packages.txt) |
| StackExchange.Redis, RESPite | 3.4.35 | MIT | [MIT-and-BSD-packages.txt](MIT-and-BSD-packages.txt) |
| MessagePack, ZLogger, Utf8StringInterpolation, OggVorbisEncoder, Pfim | various | MIT | [MIT-and-BSD-packages.txt](MIT-and-BSD-packages.txt) |
| Microsoft.Data.Sqlite, Microsoft.Extensions.*, System.*, and the .NET runtime and ASP.NET Core in self-contained builds | 11.0.1 and others | MIT | [MIT-and-BSD-packages.txt](MIT-and-BSD-packages.txt), [dotnet-notices.txt](dotnet-notices.txt), [aspnetcore-notices.txt](aspnetcore-notices.txt) |

Not libraries:

| File | Covers |
| --- | --- |
| [Phlox.txt](Phlox.txt) | Phlox, `src/Halcyon.Phlox`: Apache-2.0 |
| [Chattel.txt](Chattel.txt) | Chattel, `src/Chattel` and `src/Chattel-AssetTools`: MIT; `StratusAsset.cs` BSD-3-Clause (InWorldz Halcyon Developers); `LibLog.cs` MIT (Damian Hickey) |
| [f-stop.txt](f-stop.txt) | Aperture, `src/Halcyon.Aperture`, imported from f-stop: MIT |
| [DefaultTerrain.txt](DefaultTerrain.txt) | Second Life viewer artwork, animations and default terrain data in `bin/assets` and `bin/data`: Creative Commons Attribution-Share Alike 3.0, with Linden Lab's notice (also `bin/data/LICENSE-README-IMPORTANT.txt`) |
| [Prototype.txt](Prototype.txt) | `bin/data/prototype.js`: MIT |
| [lsl-definitions.txt](lsl-definitions.txt) | The Second Life tooltip text in the script editor's keyword file (`src/Halcyon.Scripting/LslSyntax/SecondLifeLslText.g.cs`, which the region serves) and the parity inventory (`tests/Fixtures/lsl-second-life-names.tsv`), generated from Linden Research's `secondlife/lsl-definitions` (`lsl_definitions.yaml`, copied to `tools/Halcyon.LslDefinitions/upstream/`): MIT, Copyright (c) 2025 Linden Research, Inc. |
