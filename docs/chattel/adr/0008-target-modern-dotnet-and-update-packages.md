# ADR 0008: Target supported .NET releases and update dependencies

Date: 2026-11-12
Status: Accepted for the Chattel 3.0 migration

Chattel's .NET Framework 4.6.1 and packages.config build cannot provide supported .NET releases or a current package graph. The library now targets net10.0 and net11.0; tests and SpeedTests target net11.0. SDK 11.0.100 is pinned through mise and global.json. PackageReference versions are centralized, with 3.0.0 as an explicit package version.

Cloud Files was retired by the owner, so its provider and exclusive dependencies are removed. `StratusAsset` remains because local storage and WHIP serialize it. The imaging API returns an owned SkiaSharp bitmap. CoreJ2K.Skia and SkiaSharp are pinned to the pairing already used by Halcyon. protobuf-net 3.4.40 is gated by legacy byte fixtures.

The published WHIP client has no modern target. It remains at 1.1.0.6 temporarily, with NU1701 visible, until its separate modernization and a live-server compatibility test. The package must not be published as a completed 3.0.0 release before that gate passes.
