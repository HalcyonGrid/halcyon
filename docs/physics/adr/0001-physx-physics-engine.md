# 0001. PhysX is the physics engine; BasicPhysics is the fallback

- Status: Superseded by [physics/0002](0002-jolt-physics-replaces-physx.md) as to the engine (2026-11-12) and by [physics/0003](0003-jolt-is-the-only-physics-engine.md) as to the fallback (2026-11-13)
- Date: before 2015-09-11 (exact date not recorded); fallback role recorded 2015-09-28
- Recorded: 2026-11-11, retrospectively from git history

## Context

OpenSimulator 0.6.5 included several physics plugins (ODE, Bullet and a stock PhysX plugin, per the fork-point analysis in ADR 0001). None of them is present as source in the first Halcyon commit (65b5afe4, 2015-09-11). What is present is `InWorldz/InWorldz.PhysxPhysics/`, a physics plugin written inside InWorldz on NVIDIA PhysX, and a small `BasicPhysicsPlugin` stub.

## Decision

Halcyon's physics engine is the InWorldz PhysX plugin. `Halcyon.sample.ini` sets `physics = InWorldz.PhysxPhysics` (at import and at 3125cc15). There is no other full physics engine.

What exists, and since when it is visible:

- The plugin is source in 65b5afe4. It talks to PhysX through a C++/CLI wrapper, `bin/PhysX.Net.dll`, alongside the PhysX 3.x native DLLs (`PhysX3_x64.dll` and friends, in CHECKED, PROFILE and release flavours). All are 64-bit Windows binaries. A native Windows DLL, `FlatHACD.dll` (source under `InWorldz.PhysxPhysics/FlatHACD`), exports a `Decompose` function that returns convex hulls for a mesh.
- InWorldz carried its own patches to the wrapper. `InWorldz.PhysxPhysics/Docs/` holds `*.diff` files that modify wrapper source files such as `Controller.cpp` and `RigidBody.cpp` (`AddTorque.diff`, `FixTrimeshConvexLeaks.diff`, `321compatandcontrollermovefix.diff`, and others). The Halcyon README, until commit a48bcb8f (2018-08-18), linked to `github.com/InWorldz/PhysX.net` as "Halcyon PhysX.NET".
- `Docs/Overview.txt` is a design note, "a living document". It says the first design keeps physics synchronous with the scene loop, with an asynchronous mode possible if frame rate cannot be held; that external stimuli (an avatar changing direction, a vehicle applying force) are sent as messages through a producer-consumer queue pair swapped atomically, using structs to avoid garbage collection; that PhysX cannot move a static actor, so freshly rezzed prims start kinematic and are recreated as static after about five minutes unmoved; and that linked groups are held together by joints when physical. `Docs/Meshing Workarounds.txt` lists shapes (twisted or hollow tori) that crash convex decomposition.
- Commit 2909f758 (2015-09-28, Ricky Curtice) revived `BasicPhysicsPlugin` with this message: "While BasicPhysics is nearly useless, it's the only tool to use when no other physics engine is available or working ... This is important mainly on Linux where we don't at this time yet have a working PhysX implmentation."

The reason InWorldz moved from the stock OpenSimulator engines to a purpose-built PhysX plugin is not recorded. It is an inference, not a documented reason, that the aim was to replace ODE's behaviour with an engine with a character controller and mesh support; the design note says only what the plugin does, not what it replaced.

## Consequences

- Physics runs only on Windows x64. On Linux, regions can only run BasicPhysics, which the 2015-09-28 commit message calls "nearly useless" (its use is to check that the rest of the code runs). The README says as much ("seeking to assist in the development of a PhysX wrapper that works well with 64 bit Linux distros"), and the sample ini still lists `basicphysics` as the alternative at 3125cc15.
- Anyone changing physics needs the native wrapper and its patched source, which live outside this repository.
- The synchronous design from `Overview.txt` is the one in force unless a later record says otherwise. This record does not say whether the asynchronous mode was ever adopted.
- Vehicle behaviour is implemented in the plugin (`Vehicle/VehicleDynamics.cs`), not by the PhysX SDK.
- Making PhysX work on Linux is a separate decision and belongs in a later record.

## Evidence

- 65b5afe4: `InWorldz/InWorldz.PhysxPhysics/**` (including `Docs/Overview.txt`, `Docs/Meshing Workarounds.txt`, `Docs/*.diff`), `bin/PhysX*.dll`, `bin/FlatHACD.dll`, `bin/Halcyon.sample.ini`.
- 2909f758 (2015-09-28), 9906f4bc (2015-10-17, PhysX `gridmode` default), a48bcb8f (2018-08-18, README link diff), ba6cb7a6 (2018-10-20, MSVC runtimes for the PhysX DLLs).
- `bin/Halcyon.sample.ini` at 3125cc15.
