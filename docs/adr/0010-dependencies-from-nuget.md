# 0010. Dependencies come from NuGet, versions pinned centrally

- Status: Accepted
- Date: 2026-11-10

## Context

`lib/` held 99 prebuilt DLLs, many from 2008 to 2012, some Windows-native, several with no known source revision. `ThirdParty/` held source snapshots of some of them that nothing built.

## Decision

Every dependency is a `PackageReference` with its version in `Directory.Packages.props`. Where the original is unmaintained, a maintained package replaces it:

| Was | Now | Why |
| --- | --- | --- |
| LibreMetaverse 1.0.2 | LibreMetaverse 3.3.0 | Current line. See ADR 0011 for what it cost |
| MySql.Data 6.9 | MySqlConnector | Actively maintained, MIT |
| Nini 1.1 (2008 binary) | nini-core | Same API, built for modern .NET by the LibreMetaverse maintainer |
| System.Data.SQLite | Microsoft.Data.Sqlite | Script state storage |
| DotNetOpenMail | MailKit | Script email |
| zlib.net | `System.IO.Compression.ZLibStream` | In the framework |
| CSJ2K, OpenJPEG, GDI+ | CoreJ2K, SkiaSharp | See ADR 0014 |
| LitJson inside LibreMetaverse | LitJson package | LSL JSON functions depend on its exact behaviour |
| NUnit 3.11 | NUnit 5 | |

Removed with no replacement because nothing used them: Mono.Addins (ADR 0012), Thrift, NHibernate, Castle, GlynnTucker.Cache, DotNetOpenId and others.

## Consequences

- `dotnet list package --outdated` and Dependabot can see everything.
- XmlRpcCs (last published 2017) and SmartThreadPool.dll (2021) are still dependencies with no successor chosen. C5 could be replaced by framework collections. These are debts, not decisions.
- SkiaSharp is held at the version CoreJ2K.Skia is built against.
- Phlox has no package and is vendored: ADR 0013.
- `lib/` still exists because the unported PhysX project references it; it goes when that project is ported.

## Evidence

- `Directory.Packages.props`. Commits 94ea6bc4, db93d334, 9b198559.
