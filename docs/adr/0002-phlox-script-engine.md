# 0002. Phlox is the script engine

- Status: Accepted
- Date: before 2015-09-11 (exact date not recorded)
- Recorded: 2026-11-11, retrospectively from git history

## Context

OpenSimulator 0.6.5, the code base Halcyon forked from (ADR 0001), shipped LSL script engines called XEngine and DotNetEngine. Neither is present in the first Halcyon commit (65b5afe4, 2015-09-11). The only script engine in that commit is Phlox.

## Decision

Halcyon runs all scripts on Phlox, an LSL compiler and bytecode virtual machine written inside InWorldz. It is not a plug-in choice among several engines.

What exists, and since when it is visible:

- `InWorldz/InWorldz.Phlox.Engine/` is source in the import. It is the host side: a region module (`EngineInterface`, implementing `IScriptEngine`) with an execution scheduler that time-slices scripts, an event router, a state manager and a script loader. It supplies the LSL API (`LSLSystemAPI.cs`), including InWorldz extensions with `iw` and `bot` prefixes.
- The compiler and VM are not source in the import. They arrive as the prebuilt binary `bin/InWorldz.Phlox.dll` (moved to `lib/` in 191c288a, 2018-12-09). The `InWorldz.Phlox` project is a separate repository, now at github.com/HalcyonGrid/phlox, whose README describes "a compiler for the Linden Scripting Language and a corresponding virtual machine that can run the compiled code", with ANTLR3 grammar files.
- Script memory is capped. Commit 2a96dcb9 (2015-12-31, Jim Tarber) raised the limit from 64k to 128k, with this stated reason: "some (large) scripts from Second Life may not function under Phlox, due to strings being utf-16 instead of utf-8, and provides additional memory for others."
- Commit 3d5c4028 (2015-12-20) fixed float-to-string conversion "to match SL", so compatibility with Second Life behaviour was an ongoing goal after the import.

Why InWorldz wrote its own compiler and VM instead of keeping XEngine is not recorded. No design document for Phlox exists in this repository. It is a reasonable inference, and only an inference, that the aims were Second Life script compatibility and control over scheduling and memory, because the two commit messages above point at those concerns.

## Consequences

- Script behaviour is defined by Phlox, not by upstream OpenSimulator. Bug reports about LSL semantics, memory limits or event timing go to the Phlox compiler and VM, and changes to the LSL function set usually require editing both the Phlox library (constants, stubs) and `LSLSystemAPI.cs` in this repository. The 2016 and later history shows commits that update the binary together with the API (for example 4554f519, 2016-10-19, and 433d3ca2, 2016-06-07).
- For years the compiler and VM were consumed as an opaque binary, so Halcyon could not debug into them without the other repository. As of 2026-11-11 a copy of the Phlox source is vendored into this repository (see its `README.md`), because the old binary targets a LibreMetaverse version that no longer exists.
- Scripts saved by Phlox carry its serialized bytecode and state format. Region crossings send that bytecode (record thoosa/0001).
- Scripts compiled by other engines cannot run here.

## Evidence

- 65b5afe4: `InWorldz/InWorldz.Phlox.Engine/*`, `bin/InWorldz.Phlox.dll`; absence of any XEngine or DotNetEngine directory.
- 2a96dcb9, 3d5c4028, 191c288a (`git log --stat` for each).
- `/home/kf6kjg/develop/dev_halcyon/phlox/README.md` (sibling repository).
- `InWorldz/InWorldz.Phlox/README.md` (vendored copy, added by 7c851804).
