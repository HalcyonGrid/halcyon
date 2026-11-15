# 0004. The physics abstractions collapse; the region references the engine

- Status: Accepted
- Date: 2026-11-14

## Context

Physics/0003 made Jolt the only physics engine and left `PhysicsScene` and `PhysicsActor` in place, as a known exception to ADR 0012's rule that an abstraction needs two real implementations. It said collapsing them was a later phase of the port and would get its own record. `IMesher` was in the same position once the mesher selector went with the engine selector: its one implementation is `Meshmerizer`.

The abstractions lived in the region assembly (`OpenSim/Region/Physics/Manager`), with the mesher and the managed convex decomposer next to them, and the engine project referenced the region to reach them. For the region to use the engine's types, that reference had to point the other way. The engine used almost nothing else of the region: one cast to `SceneObjectPart` to read a part's name for a log line, and the `ITerrainChannel` interface.

`PhysicsActor` turned out not to be a single-implementation abstraction. `JoltPrim` and `JoltCharacter` both derive from it, and the engine treats them alike in a few places: its table of body owners, ray-cast hits (`ContactResult`) and its force command. They are two kinds of thing in one world, not two implementations competing behind one seam. About half of the base's roughly ninety members made sense for one kind only, and the other kind implemented them as empty bodies.

## Decision

- **Halcyon.Physics depends on Halcyon.Framework only, and Halcyon.Region references it.** `OpenSim/Region/Physics/Manager`, `.../Meshing` and `.../ConvexDecompositionDotNet` moved into `InWorldz/Halcyon.Physics` (as `Manager/`, `Meshing/Meshmerizer/` and `ConvexDecomposition/`). `ITerrainChannel` moved to Halcyon.Framework. Namespaces did not change, as in ADR 0012's merge. `BulkShapeData` carries the part's name, so the engine no longer casts to `SceneObjectPart`.
- **`PhysicsScene` and `IMesher` are deleted.** `Scene.PhysicsScene` is a `JoltScene`, which constructs its own `Meshmerizer`.
- **`PhysicsActor` stays as the base of `JoltPrim` and `JoltCharacter`, reduced to what both share and what code reaches through the base type:** identity (`LocalID`, `Uuid`, `PhysicsActorType`, `IsPhysical`, `Disposed`), `Position`, `Rotation`, `Velocity`, `AddForceSync`, and the position, terse-update and collision events. Everything else is on the class it belongs to. `SceneObjectPart.PhysActor` is a `JoltPrim` and `ScenePresence.PhysicsActor` a `JoltCharacter`. The owner chose this on 2026-11-14 over deleting the base outright. Deleting it would duplicate the shared event plumbing in both classes and replace the shared table with type tests, for no gain.
- **Code that could not run is removed:** NINJA joints (`SupportsNINJAJoints` was always false), the physics-crash restart event (nothing raised it), the `Null` properties, the one-argument `AddPhysicsActorTaint` (an empty method), and each class's stubs for the other kind's members.

## Consequences

- The region uses Jolt types directly. A second physics engine would mean bringing a seam back. ADR 0012 asks for that only when the second engine is real.
- `JoltPrim` and `JoltCharacter` are public. Their members whose types are internal stay internal. Region files import them by alias (`using JoltPrim = Halcyon.Physics.JoltPrim;`), because importing the `Halcyon.Physics` namespace makes `Material` ambiguous with LibreMetaverse's.
- Halcyon.Physics is still the only project with a `JoltPhysicsSharp` package reference. The package reaches the region, scripting, the simulator and the tests through the project reference.
- Behaviour does not change. Two old oddities were found and kept: `RequestPhysicsNeedsPersistence` raises the terse update, so `OnNeedsPersistence` has never been raised. The bot manager's stop called `SetVelocity` on an avatar, which was always the base's empty method, and that call is removed.
- Interfaces with one implementation that this record leaves alone: `ITerrainChannel` (`TerrainChannel`), `IMesh` (`Mesh`) and `IPhysicsProperties` (`PhysicsProperties`). `IMaterial` has two (`Material`, `MaterialDesc`).
- ADR 0012's rule now holds for physics without an exception. Physics/0003's exception is closed, and its Status line points here.

## Evidence

- Commits `2e42232c` (dependency inverted), `30b49f37` (dead joint and crash code), `0410096c` (`PhysicsScene`), `53c31a4f` (`IMesher`), `9b0d2c24`, `9e56081d` and `2eb71993` (`PhysicsActor`), each passing `mise run test`, with `mise run test:integration` passing after the dependency inversion, the `PhysicsScene` removal and the `PhysicsActor` change.
- The plan, the survey of uses outside the engine and the owner's choice are in the modernization handoff's `STATUS.md` (2026-11-14, brief 01 session 6).
- `InWorldz/Halcyon.Physics/Manager/PhysicsActor.cs`, `InWorldz/Halcyon.Physics/JoltPrim.Events.cs`, `InWorldz/Halcyon.Physics/Halcyon.Physics.csproj`, `OpenSim/Region/Halcyon.Region.csproj`.
