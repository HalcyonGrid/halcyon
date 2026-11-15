# 0002. Jolt Physics replaces PhysX

- Status: Accepted (engine chosen and proven by a spike; the port finished on 2026-11-14, and what to check in a viewer is [docs/physics-validation.md](../../physics-validation.md)); the decision to keep basic physics is superseded by [physics/0003](0003-jolt-is-the-only-physics-engine.md)
- Date: 2026-11-12
- Supersedes: physics/0001

## Context

Halcyon's physics engine was NVIDIA PhysX 3.2, reached through PhysX.Net, a C++/CLI wrapper. C++/CLI exists only on Windows, so the engine could never run on Linux, and Linux regions fell back to "basic physics", which is a stand-in, not an engine (ADR physics/0001).

Moving to PhysX 5 was investigated and is a dead end from .NET: the only P/Invoke binding, MagicPhysX, was archived upstream in 2025, has one release from 2023, and its NuGet package contains no native library at all.

The requirements, taken from what the existing 18,000-line plugin actually uses: dynamic and static rigid bodies; compound bodies (a linkset is one body with many shapes, each with its own material); box, sphere, capsule, convex hull and triangle mesh shapes; a 256 by 256 terrain; a capsule character controller for avatars; contact begin/continue/end events with contact points; phantom volumes that report but do not collide; ray casts and overlap queries; continuous collision detection for fast objects; collision filtering by group; per-body gravity scale, locked axes and velocity limits; sleeping. Vehicles are Halcyon's own force-based model and need only forces, torques and ray casts from the engine. Joints, cloth, fluids and GPU simulation are not used.

It must run natively on Linux and Windows on current .NET, come from NuGet, and be alive.

## Options considered

State as of 2026-11-12, from nuget.org and the upstream repositories.

| Engine | Form | Alive? | Fit |
| --- | --- | --- | --- |
| **Jolt Physics** via JoltPhysicsSharp 2.23 | Native C++ engine (MIT). Binding plus `JoltPhysics.Native`, which ships Linux x64/arm64, Windows x64/arm64 and macOS libraries in the package. | Engine: commits daily, 12k stars, used in shipped AAA games and as Godot's 3D physics. Binding: released 2026-10-05, 142 releases. | Has every item on the list as a built-in: `CharacterVirtual`, `HeightFieldShape`, static and mutable compounds with per-sub-shape user data, sensors, `LinearCast` motion quality, a contact listener with added/persisted/removed, classic friction and restitution, gravity factor, allowed degrees of freedom. |
| BepuPhysics 2 | Pure C# (Apache-2.0), no native code. | Active, but the last stable release (2.4.0) is years old; work ships as 2.5.0 betas. | Very fast. No restitution coefficient (bounce is approximated with contact springs), no height field (terrain would be a mesh), and the character controller is sample code to copy rather than part of the library. |
| Jitter Physics 2 | Pure C# (MIT), no native code. | Very active (released 2026-11-08). | Smaller and younger. No built-in character controller or height field; less evidence at the scale of tens of thousands of static bodies. |
| Bullet | Native; .NET bindings. | Bindings dead (BulletSharp: 2018). | Rejected. |
| ODE (as OpenSimulator's ubODE) | Native C; OpenSimulator's private build. | No maintained package. | Rejected. |
| PhysX 5 | Native; MagicPhysX. | Binding archived; package has no native library. | Rejected. |

## Decision

Use Jolt Physics through JoltPhysicsSharp, as a second implementation of the existing `PhysicsScene` abstraction (the first being basic physics, which stays for tests and for regions that want no physics).

A pure C# engine would have removed native code from the picture, and that was weighed seriously. Jolt was chosen because its feature set maps one-to-one onto what the plugin does, so the port translates concepts rather than redesigning them, and because the three things the alternatives lack (a real character controller, a restitution coefficient, a height field) are exactly the things residents notice.

The risk in this choice is the binding: one maintainer, and a thin layer over Jolt's C API. Two other maintained bindings to the same engine exist on NuGet, so the engine decision does not depend on this one. All calls into the binding are to be kept inside the physics project.

A spike on Linux under .NET 11 proved, with assertions: a Z-up world; a 256 by 256 height field oriented correctly (ray casts agree with the height function to 0.2 mm); dynamic and compound bodies coming to rest and sleeping; contact added, persisted and removed callbacks arriving in managed code from Jolt's worker threads, with per-contact friction and restitution set there; a sensor volume; a capsule character standing, walking and reporting contacts; ray, point and overlap queries.

## What will behave differently

Halcyon's content was built and tuned against PhysX 3.2. A different solver cannot reproduce it exactly. Expect, and test for:

- **Resting and stacking.** Different solver, different iteration counts (Jolt: 10 velocity and 2 position steps by default). Stacks settle differently; small jitter appears in different places.
- **Sleeping.** Jolt puts a body to sleep when it has barely moved for half a second; PhysX used an energy threshold. Objects stop, and script `moving_end` events fire, at slightly different moments.
- **Friction and bounce.** Jolt combines friction by geometric mean and restitution by maximum; PhysX averaged both. The port should compute the combined values itself in the contact callback to match the old rule, which the spike shows is possible. Even so, slide distances and bounce heights will differ somewhat.
- **Spin and speed limits.** Jolt caps angular velocity near 47 rad/s and linear velocity at 500 m/s by default; PhysX 3 capped spin at 7 rad/s. Set the caps explicitly, per body, to the old values.
- **Rounded edges.** Jolt gives convex shapes a small "convex radius" (5 cm by default). Prims can be 1 cm; use a radius scaled to the shape or zero, or small objects will float and roll.
- **Fast objects.** Jolt's continuous collision (`LinearCast`) covers linear motion only. A fast spinning object can still tunnel where PhysX's swept integration caught it. Bullets and thrown objects need a test.
- **Avatars.** `CharacterVirtual` is not a body: other objects do not see it unless it is given an inner body, and it pushes dynamic objects according to its own mass and strength settings where the PhysX controller pushed nothing and Halcyon applied forces by hand. Step height, slope limit, walking into objects and standing on moving platforms will all feel different and need tuning by someone in a viewer.
- **Vehicles.** The vehicle model is Halcyon's and is kept, but it sits on the engine's contacts and friction. Vehicles that creators tuned by feel will handle differently. This is the area most likely to draw complaints.
- **Mesh and sculpt collision shapes.** Convex decomposition used a native library (HACD) that is Windows-only and unmaintained. The managed decomposer already in the tree replaces it; hulls will differ, so some meshes will sit or collide slightly differently. Cached hulls from the old engine are not reusable.
- **Terrain.** A height field instead of a triangle mesh. Fewer snags on triangle edges; otherwise the same surface.
- **Capacity.** Jolt allocates its body and contact tables up front. A region that exceeds them drops contacts rather than slowing down, so the limits are settings to size generously and to monitor.
- **Tools.** The PhysX Visual Debugger connection is gone. Jolt has its own debug recorder.

Not expected to change: gravity, units, mass from density, the script API, and collision filtering semantics (the old native filter shader's rules move into managed callbacks).

## Consequences

- Linux regions get real physics for the first time.
- `InWorldz.PhysxPhysics` is ported, not rewritten: its command queue, simulation thread, PID controllers and vehicle model are engine-independent and stay.
- The native HACD shim, the PhysX DLLs under `lib/`, and the WinForms test app go.
- Behaviour must be validated in a viewer by someone who knows how the grid's content should feel. Automated tests can assert that a box rests, a ball bounces to a height range and a character climbs a step; they cannot say whether a vehicle "feels right".
- ADR physics/0001 is superseded as to the engine. Its fallback role for basic physics stands.

## Evidence

- nuget.org package metadata and contents for JoltPhysicsSharp 2.23.0, JoltPhysics.Native 1.1.0, BepuPhysics 2.4.0 and 2.5.0-beta.33, Jitter2 2.14.1, BulletSharp 0.11.1, MagicPhysX 1.0.0; GitHub repository metadata for jrouwe/JoltPhysics, amerkoleci/JoltPhysicsSharp, bepu/bepuphysics2, notgiven688/jitterphysics2, Cysharp/MagicPhysX; all read on 2026-11-12.
- The spike program (ten assertions, all passing) is kept with the port plan and becomes the first physics test in the repository.
- The requirements list comes from an audit of `InWorldz/InWorldz.PhysxPhysics` (about 560 engine calls in 29 files).
