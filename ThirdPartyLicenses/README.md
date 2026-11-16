# Third-party licences

What Halcyon ships that is not Halcyon's own, and where each licence text is. The release archives carry this directory.
Halcyon itself is BSD 3-Clause ([LICENSE](../LICENSE)); Phlox, Chattel and the WHIP client are in this repository under
their own licences (`Phlox.txt`; `InWorldz/Chattel/LICENSE`, MIT; `InWorldz/Halcyon.Whip.Client/LICENSE`, Apache-2.0).

The list is the packages the shipped programs (the simulator, the three grid servers, Aperture and `hc-database`)
restore, direct and transitive, as `dotnet list <project> package --include-transitive` shows them against
[`Directory.Packages.props`](../Directory.Packages.props). Test-only packages (NUnit, NSubstitute, Testcontainers and
the like) are not shipped and not listed. Where a package carries its own licence file, that file is copied unchanged;
otherwise the text is the standard one for the licence the package declares, with the copyright holder it declares.
When a package is added, removed or upgraded to a different licence, update this directory in the same commit.

| Library | Version | Licence | Text |
| --- | --- | --- | --- |
| LibreMetaverse (and its `LibreMetaverse.*` packages) | 3.3.0 | BSD-3-Clause | [LibreMetaverse.txt](LibreMetaverse.txt) (with the libsecondlife notice it derives from) |
| CoreJ2K, CoreJ2K.Skia | 2.4.1.108 | BSD-3-Clause (JJ2000) | [CoreJ2K.txt](CoreJ2K.txt) |
| SkiaSharp and native assets | 3.119.4 | MIT; Skia BSD-3-Clause | [SkiaSharp.txt](SkiaSharp.txt), [SkiaSharp-native-notices.txt](SkiaSharp-native-notices.txt) |
| JoltPhysicsSharp, JoltPhysics.Native (Jolt Physics) | 2.23.0, 1.1.0 | MIT | [JoltPhysics.txt](JoltPhysics.txt) |
| XmlRpcCore | 3.2.0.2 | BSD-3-Clause | [XmlRpcCore.txt](XmlRpcCore.txt) |
| C5 | 3.0.0 | MIT | [C5.txt](C5.txt) |
| protobuf-net, protobuf-net.Core | 3.4.40 | Apache-2.0 | [protobuf-net.txt](protobuf-net.txt), [Apache-2.0.txt](Apache-2.0.txt) |
| log4net | 3.6.0 | Apache-2.0 | [Apache-2.0.txt](Apache-2.0.txt) |
| SQLitePCLRaw, SQLite (e_sqlite3) | 3.0.5, 3.53.4 | Apache-2.0; SQLite is public domain | [Apache-2.0.txt](Apache-2.0.txt), [SQLite.txt](SQLite.txt) |
| Antlr4.Runtime.Standard | 4.13.1 | BSD-3-Clause | [MIT-and-BSD-packages.txt](MIT-and-BSD-packages.txt) |
| Tomlyn | 2.11.1 | BSD-2-Clause | [MIT-and-BSD-packages.txt](MIT-and-BSD-packages.txt) |
| zlib.net-mutliplatform | 1.1.0 | BSD-3-Clause | [MIT-and-BSD-packages.txt](MIT-and-BSD-packages.txt) |
| MySqlConnector | 3.0.0 | MIT | [MIT-and-BSD-packages.txt](MIT-and-BSD-packages.txt) |
| BouncyCastle.Cryptography | 2.7.0 | MIT | [MIT-and-BSD-packages.txt](MIT-and-BSD-packages.txt) |
| MailKit, MimeKit.Core | 5.0.0 | MIT | [MIT-and-BSD-packages.txt](MIT-and-BSD-packages.txt) |
| Microsoft.AspNetCore.OpenApi, Microsoft.OpenApi | 11.0.0, 3.11.0 | MIT | [MIT-and-BSD-packages.txt](MIT-and-BSD-packages.txt) |
| StackExchange.Redis, RESPite | 3.4.35 | MIT | [MIT-and-BSD-packages.txt](MIT-and-BSD-packages.txt) |
| MessagePack, ZLogger, Utf8StringInterpolation, OggVorbisEncoder, Pfim | various | MIT | [MIT-and-BSD-packages.txt](MIT-and-BSD-packages.txt) |
| Microsoft.Data.Sqlite, Microsoft.Extensions.*, System.* and the .NET runtime in self-contained builds | 10.0.13, 11.0.0 and others | MIT | [MIT-and-BSD-packages.txt](MIT-and-BSD-packages.txt), [dotnet-notices.txt](dotnet-notices.txt) |
| LitJson | 0.19.0 | Unlicense (public domain), so no notice is required | (removed with the JWT code, ADR 0019) |

Not libraries:

| File | Covers |
| --- | --- |
| [Phlox.txt](Phlox.txt) | Phlox, `InWorldz/Halcyon.Phlox`: Apache-2.0 |
| [f-stop.txt](f-stop.txt) | Aperture, `InWorldz/Halcyon.Aperture`, imported from f-stop: MIT |
| [DefaultTerrain.txt](DefaultTerrain.txt) | Second Life viewer artwork, animations and default terrain data in `bin/assets` and `bin/data`: Creative Commons Attribution-Share Alike 3.0, with Linden Lab's notice (also `bin/data/LICENSE-README-IMPORTANT.txt`) |
| [Prototype.txt](Prototype.txt) | `bin/data/prototype.js`: MIT |
