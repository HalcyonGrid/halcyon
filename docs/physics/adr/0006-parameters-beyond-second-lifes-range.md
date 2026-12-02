# 0006. Parameters beyond Second Life's range: kept, with two bounds in the physics path

- Status: Accepted
- Date: 2026-11-23

## Context

The measurement of Second Life's object limits on its beta grid (2026-11-23) found four places where Halcyon accepts more than Second Life does, and the owner decided that Halcyon may be more permissive **as long as physics is not
compromised**: the height of an object (Second Life refuses a move to more than 4096 m and answers 0), the hollow of a prim (0.95 there against 0.99 here on the script path), the hole size of a torus in x (0.05 there, none
here) and the return value of `llSetRegionPos`. The stored value is never clamped (AGENTS.md rule 5: whatever is stored is a contract), so the question for this record is only whether the physics path copes with what is
stored, and what it does where it does not.

## Decision

**Nothing is refused or clamped in the stored value, the script path or the static shape.** `llSetRegionPos` still moves an object to any height up to the bound below, a hollow of 0.99 and a torus hole size of 0.01 are
stored and shown as asked, and a prim that is not physical collides with its visible shape.

**The physics path was tried at the edges and holds, except for two things, which are bounded there and only there.**

- *Hollow.* A prim with a hollow of 0.95, 0.96, 0.99 and 1.0 (box, cylinder, torus, prism, sphere), physical and not, makes a usable shape, falls and rests: no crash, no NaN, no lost body. The mesher already held hollow to 0.95
  (`Meshmerizer`), so a stored 0.99 or 1.0 is meshed as 0.95; no change. (A box or cylinder hollowed to 0.94 or more is one convex hull, a solid, for a physical prim: pre-existing, not a fault of the edge.)
- *Hole size of a ring.* The decomposition into hulls of a physical ring outside Second Life's range (x 0.05 to 1, y 0.05 to 0.5) collapses to a sheet: hole 0.01 by 1.0 and 0.04 by 0.01 came out 0.0024 m thick, and
  0.01 by 0.5 half as thick as drawn (the static mesh was right in all of them). The body was not lost and fell and rested, but a hull a few millimetres thick is the kind that tunnels. **A physical ring is decomposed as if its
  hole size were held to Second Life's range** (`MeshingStage.HoleSizesInSecondLifesRange`: a ring is a circular path whose profile is not the half circle). A copy of the shape is made when a value is out of range; the
  prim's own shape, its visible mesh and its static shape are untouched. A physical ring of hole size 0.01 therefore collides as one of 0.05 (0.1 m thick on a 2 m ring).
- *Height.* A physical prim rezzed at 10,000 m and at 100,000 m falls and is not lost (a float step at 1e5 m is 8 mm; a 0.5 m box rests on a 0.5 m plank at that height); a non-physical prim there stays. But a placement
  (a script's move, an edit) farther than `PhysUtil.MaxPlacementCoordinate` = 8192 m from the origin on any axis is refused by the physics layer (ADR physics/0005, review fixes), which, from a script's move to 50,000 m, would leave the region believing the object was
  there while its body stayed where it was (read from the code, not run: the test scene has no parcel to move an object across). So **`llSetRegionPos` holds the height to 8192 m** (`JoltScene.MaxPlacementCoordinate`) and answers 0. Between 4096 and 8192 m Halcyon does what Second Life refuses.
  The region's own limit for an object that physics carries up (`Scene.POSITIVE_OFFWORLD_Z`, 10,000 m) is above this bound and unchanged.

**`llSetRegionPos` answers as Second Life does: 1 when the move is done as asked, 0 when it is refused or clamped.** It was always 1. Second Life, measured: 4095 and 4096 give 1; 4097, 5000, 10000 and -50, -1 give 0 and the
object does not move; 0 and 1 give 0 and the object ends at the ground. Halcyon clamps rather than refuses where it differs: a request below the ground is raised to it, one outside the region is pulled to its edge, one
above 8192 m is held to it; each answers 0. Above 4096 m, up to the bound, it is done and answers 1.

## Consequences

- A script that reads the answer of `llSetRegionPos` as "did I get there" now gets Second Life's answer wherever the two grids agree about the move; content cannot depend on being refused above 4096 m, so nothing depends on
  the difference. `docs/upgrading.md` says so; announcing the wider range to viewers (`OpenRegionInfo`) is not done by this record.
- A physical ring with a hole size below 0.05 collides thicker than it is drawn; none exists in Second Life content, since Second Life clamps at 0.05.
- A move higher than 8192 m by another route (`llSetPrimitiveParams` with `PRIM_POSITION`, repeated `llSetPos` steps) is not held to the bound by this record; the physics layer still refuses the placement as before.

## Evidence

- `tests/Halcyon.Physics.Tests/ShapeAndMeshingTests.ObjectLimits.cs` (every edge shape, physical and static, usable; the ring range; a sphere and a box not held to it), `JoltPrimTests.ObjectLimits.cs` (the same shapes simulated, and prims
  at 10,000 and 100,000 m), `tests/Halcyon.Scripting.Tests/LslSetRegionPosTests.cs` (the answers and the heights the region is told to go to).
- `MeshingStage.HoleSizesInSecondLifesRange`, `JoltScene.MaxPlacementCoordinate`, `LSLSystemAPI.llSetRegionPos`.
