# 0003. Jolt is the only physics engine; basic physics goes

- Status: Accepted; the exception it left for `PhysicsScene`/`PhysicsActor` is closed by [physics/0004](0004-physics-abstractions-collapsed.md)
- Date: 2026-11-13
- Supersedes: the sentence in physics/0002 that keeps basic physics "for tests and for regions that want no physics", and the fallback role in physics/0001

## Context

ADR 0012 lets a seam keep an interface and a configuration switch only where "at least two real implementations compete", and it listed physics (PhysX, basic) as such a seam. That was true while PhysX was a real engine. Physics/0002 replaces PhysX with Jolt, and it kept basic physics so that tests and "regions that want no physics" would still have something to run.

Basic physics is not an engine. Commit 2909f758 (2015-09-28) calls it "nearly useless" and says its purpose was to run when no real engine was available, which on Linux was always. It does not compete with Jolt; it only exists because there was nothing else.

The two reasons given for keeping it do not hold up:

- **Regions that want no physics.** Nothing in the repository, the ADRs or the modernization notes records anyone wanting this. A region that wants physics off already has `RegionSettings.DisablePhysics`, which estate tools set at run time (`EstateManagementModule.cs`), with the scene still running on the real engine. This is inferred from the code; no operator was asked.
- **Tests.** Tests that build a scene use basic physics through `tests/Halcyon.Testing/SceneHelper.cs`, and the integration boot test selects it in `SimulatorRunDirectory.cs`. A test double is a reason for a constructor argument, not for a configuration switch and a plugin manager. JoltPhysicsSharp's native library comes with the NuGet package (JoltPhysics.Native), and the 13 tests in `tests/Halcyon.Physics.Tests` already run it on Linux without setup.

## Decision

Jolt is the only physics engine.

- The simulator constructs the Jolt scene directly. `PhysicsPluginManager`, the `physics` setting and the `RegisterPhysicsEngines` hook go. A `physics` key in a configuration file is ignored with a logged notice, the same treatment ADR 0012 gives `clientstack_plugin` and the other keys that named DLLs.
- `OpenSim/Region/Physics/BasicPhysicsPlugin` is deleted. Tests that need a scene build a Jolt one.
- Basic physics stays until the Jolt plugin boots a region in the integration test. Until then it is the only engine that runs, so removing it earlier would leave the simulator with nothing.
- `PhysicsScene` and `PhysicsActor` become single-implementation abstractions. They are not removed now: `Scene`, `SceneObjectPart` and the scripting layer use them in many places, and the rewrite would be a large change on top of an engine port. Collapsing them is a later phase of the port brief and gets its own record when it is done. Until then they are a known exception to ADR 0012's rule.

## Consequences

- Unit tests that build a scene start Jolt, so they need the native library, and they are somewhat slower. If that proves a real cost, a small test double of `PhysicsScene` can be written inside the test project; it is not part of the product.
- A grid operator cannot start Halcyon without a working Jolt native library for the platform. JoltPhysics.Native 1.1.0 carries builds for linux-x64, linux-arm64, win-x64, win-arm64 and osx (and Android); any other platform needs its own build of Jolt before Halcyon will run there.
- Existing configuration files that say `physics = basicphysics` or `physics = InWorldz.PhysxPhysics` keep working; the setting no longer does anything.
- ADR 0012's list of two-implementation seams is now region storage and communications only. Its Status line points here.
- ADR physics/0001's "fallback role" is superseded; its Status line points here.

## Evidence

- ADR 0012 (the rule), physics/0001 and physics/0002 (what was kept and why).
- Commit 2909f758 (2015-09-28) message, quoted in physics/0001.
- `OpenSim/Region/ClientStack/RegionApplicationBase.cs` (`GetPhysicsScene`), `InWorldz/Halcyon/OpenSimBase.cs`, `InWorldz/Halcyon/ConfigurationLoader.cs`, `tests/Halcyon.Testing/SceneHelper.cs`, `tests/Halcyon.IntegrationTests/SimulatorRunDirectory.cs`: every place that selects or constructs basic physics, read on 2026-11-13.
- `OpenSim/Framework/RegionSettings.cs` (`DisablePhysics`) and `EstateManagementModule.cs`: the existing per-region switch.

## Note, 2026-11-17

ADR 0039 (handoff brief 46, stage B) removed the other half of "keep working" for the PhysX engine's name: the `[InWorldz.PhysxPhysics]` section was read as a fallback for `[Jolt]`, and is no longer read (the simulator warns once if a file still has it; move its keys to `[Jolt]`). The `physics = ...` setting above is still ignored with one warning. Everything else in this record stands.
