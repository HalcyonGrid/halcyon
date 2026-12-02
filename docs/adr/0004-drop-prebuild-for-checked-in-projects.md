# 0004. Drop Prebuild; check in the project and solution files

- Status: Accepted
- Date: 2018-05-06
- Recorded: 2026-11-11, retrospectively from git history

## Context

Until 2018 Halcyon did not keep `.csproj` and `.sln` files in version control. A single 2,600-line `prebuild.xml` at the repository root described every project, and the Prebuild tool generated Visual Studio, MonoDevelop and other build files from it. `.gitignore` excluded `*.csproj` and `*.sln`. Building meant running `runprebuild.bat`, `runprebuild2015.bat` or `runprebuild.sh` first (the wiki `Development.md` still describes this).

The tool was carried as a vendored copy. InWorldz had modified it. On 2016-06-17 Mike Dickson consolidated several diverged copies ("There are copies of Prebuild in Halcyon and LibOMV that have deviated") into `ThirdParty/Prebuild` (bd6eae84). Later changes added .NET 4.6 support (2d7e73bc, 2016-01-29) and copied the `lib/` binaries before running it (e9b737e5 and 0b321e54, 2017-03-29).

## Decision

On 2018-05-06 Ricky Curtice (kf6kjg) stopped using Prebuild. In three steps, merged as pull requests #446 and #447:

1. 7e9a6180: generate the projects one last time and commit them, "just as prebuild made them" (`Halcyon.sln` and about 70 `.csproj` files, 72 files in all), and remove `*.csproj` and `*.sln` from `.gitignore`.
2. 4873d7f0 and 4aa085fe: repair what the generated files got wrong (the case of `Microsoft.CSharp.targets`, missing `OutputPath` tags, "a prebuild artifact dependency").
3. 2654f364: delete `prebuild.xml`, `Prebuild/` and `ThirdParty/Prebuild/` (234 files, 44,068 lines). `runprebuild2015.bat` was deleted, and `runprebuild.bat` and `runprebuild.sh` were cut down to a step that copies `lib/` into `bin/`. The scripts kept their old names.

The stated reason, from the message of 2654f364: "This has been a long time in coming. Now that it is breaking builds using the msbuild engine under linux AGAIN, it's way past time to happen." That is the only rationale recorded. The "Mono and Linux build" context is consistent with commits of the following weeks (edb44fd7, 2018-05-15, Ubuntu builds on AppVeyor) but those are separate decisions.

## Consequences

- The `.csproj` and `.sln` files are the source of truth. Adding, renaming or re-referencing a project means editing them by hand. There is no central manifest to update; `prebuild.xml` is gone.
- Anything that told a developer to run Prebuild is out of date, including the wiki `Development.md`, which still describes `runprebuild`.
- Because the projects were committed as Prebuild generated them, they are old-style, verbose project files with explicit file lists, pinned to a target framework (moved to .NET 4.7.1 on 2018-08-01 in 19d407d9). New source files had to be added to the project by hand or the build would not see them. The 2026 modernization converted them to SDK-style projects (db93d334), which removes that step; that change is outside this record.

## Evidence

- 7e9a6180, 4873d7f0, 2654f364, 4aa085fe (all 2018-05-06); merges f8f86ffd (#446) and 250dbb33 (#447).
- bd6eae84, 2d7e73bc, e9b737e5, 0b321e54 (the pre-2018 Prebuild era); `prebuild.xml` and `runprebuild*.sh|bat` at 65b5afe4.
- `.gitignore` diff in 7e9a6180.
- `/home/kf6kjg/develop/dev_halcyon/halcyon.wiki/Development.md` (stale).
