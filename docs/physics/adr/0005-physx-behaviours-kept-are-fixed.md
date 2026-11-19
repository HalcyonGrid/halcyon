# 0005. The PhysX behaviours the port kept are fixed

- Status: Accepted
- Date: 2026-11-18

## Context

The Jolt port (physics/0002) kept five behaviours of the PhysX plugin that a tester would meet, because changing them changed what existing content did, and listed them in `docs/physics-validation.md` as "kept on purpose, the owner's call": an avatar's push spun what it pushed (and sent it flying), commands sent to a prim while it was being linked were lost, `PhysUtil.Rot2Euler` returned a wrong Z angle whenever X or Y was not zero, an axis lock let one step of rotation through, and setting the position of a free physical object did nothing unless it was selected. On 2026-11-18 the owner decided to fix all five on this major-revision branch.

## Decision

**An avatar's push is bounded.** Walking into a physical prim brings it up to the speed the avatar is walking at, along the push, and no faster, with a force of at most 500 N for each metre a second (`PUSH_FORCE_PER_SPEED` in `JoltCharacter.cs`: about 1.6 kN at the viewer's walk of 3.2 m/s, twice that running). The force acts at the height of the prim's centre of mass and a quarter of the sideways way from there to where the avatar touched it (`PUSH_LEVER_SCALE`), in the world's frame, so a hit off to one side turns a prim a little and a hit through the middle does not. Measured before the fix (an 8.7 kg avatar walking at 2 to 3.2 m/s): a 0.3 m ball of 0.28 kg left at 308 m/s, a cubic metre of wood moved 5.9 m, and both spun at the engine's 28 rad/s cap. There were three causes. The kick's torque used the world position of the hit where the prim expects an offset in its own frame; its impulse was the avatar's mass times 100 times the move, whatever the prim; and two things pushed prims by themselves besides the kick: the avatar's inner body, moved to its controller's place in one step, passed at the speed of the whole move (and threw a crate up at 3 m/s when the avatar stepped onto it), and Jolt's controller adds its own weight to any body it counts as stood on (a prim beside the foot). The inner body is now placed, not moved (the prim hits an immovable avatar, as a falling prim should), and the controller has a token mass (`CONTROLLER_MASS`), the avatar's weight being applied by `KickOrRideOnPrim` as before. The numbers were chosen so that a light prim moves at walking speed, a prim that wood-on-terrain friction holds (about 300 kg and more at a walk) hardly moves, and nothing is ever given more than the avatar's own speed; the owner asked for "a push that moves the item, not one that sends it flying".

**Commands for a prim being linked wait and are applied.** `JoltScene.PrimBecameChild` no longer discards what is waiting behind the link; the link releases it, to run on the prim as a child, in order. An offset the region sets with `UpdateOffsetPosition` while the link is pending is sent to the new parent as a command that waits behind it.

**`Rot2Euler` follows `llRot2Euler`.** The three turns are applied to the vector one after the other, not as the turn by their product. The vehicle code is left reading the corrected angles: spike detection and the vertical attractor use X and Y only, which were always right; angular deflection uses all three as its torque axis, which for a turn that is yawed and pitched at once moves by up to 13 degrees, 2 to 4 degrees nearer the true rotation axis, and for a turn in yaw or pitch alone does not change. Nothing was re-tuned.

**An axis lock holds from the first step.** Before each step the scene clears the spin about the locked axes of the objects that have any, and after it takes the turn the step made about them out of the pose (about the centre of mass) and clears the spin again, before anything reads the pose. Locking the axes as Jolt degrees of freedom was tried and does not do: they are world axes, and the lock is on the object's own. A grab still overrides the lock.

**Setting the position or rotation of a free physical object puts it there.** `llSetPos` and `llSetRot` on a physical object nobody has selected put the body at the pose at once, wake it, and leave its velocity alone. A non-physical prim, and a selected physical one (kinematic), are still moved by a kinematic target and push what is in the way. *(Amended 2026-11-18, below: the last sentence is replaced, and the claim in the first draft of this record that this "matches Second Life" is withdrawn.)*

## Consequences

- Content that depended on the old behaviour acts differently, and `docs/upgrading.md` says how: pushed objects move much less far, a prim that friction holds is not shifted by a walking avatar, prims up to half a metre high are stepped onto rather than pushed, linked-prim commands are no longer lost, vehicles turning while pitched and yawed swing a little differently, locked axes do not twitch, and `llSetPos` on a physical object moves it.
- `docs/physics-validation.md` has no list of kept behaviours any more; checks 10, 17, 23, 25 and 33 say what is true.
- The two force constants are the place to tune a push if the owner wants a stronger or weaker avatar. A different shove model (a force over several frames, or a push that scales with the avatar's mass) would be a new record.
- Prims whose rendering shape is small and light but which a walking avatar steps onto (a ball of 0.3 m) may be walked over rather than pushed, depending on how the avatar's moves fall against the physics steps; the tests accept both and bound the speed and the spin.
- A ball rolling across a metre boundary of the terrain's height field gets a small kick there (observed, not investigated): not part of this change.

## Evidence

- Commits `8ea0a876` (push), `6c9ab691` (linking), `54912bdc` (`Rot2Euler`), `dc776453` (axis lock) and `3084d5c8` (position), each with tests that fail on the code before it.
- `src/Halcyon.Physics/JoltCharacter.cs` (`KickOrRideOnPrim`, `PUSH_FORCE_PER_SPEED`, `PUSH_LEVER_SCALE`, `CONTROLLER_MASS`), `JoltPrim.cs` (`Shove`, `UpdateOffsetPosition`, `PutFreeDynamicAt`), `JoltPrim.pid.cs` (`DoAxisLock` and the before and after step halves), `JoltScene.cs` (`PrimBecameChild`, `StopLockedSpins`, `UndoLockedTurns`, `ApplyKinematicTargets`), `PhysUtil.cs`.
- `tests/Halcyon.Physics.Tests/JoltPrimTests.Pushing.cs`, `.Linking.cs`, `.AxisLock.cs`, `.Position.cs`, `PhysUtilTests.cs`, `JoltPrimTests.Vehicles.cs`.

## Amendment 2026-11-18, the owner: llSetPos is a placement, not a sweep

**The earlier text was wrong.** The first version of this record said that placing a free physical object at once "matches Second Life". That was never measured. The
owner's first recollection ("llSetPos loops in SL are not teleports: you can see the object translate the distance") was Recalled, not Measured. The owner then looked, in one informal run in Second
Life, and saw this. **Observed (owner, 2026-11-18, one informal run in Second Life): a visible slide of about 0.2 s, no effect on physical objects between the points, and an edited object teleports.**
Read as a server-side teleport with viewer-side smoothing of the update the viewer receives. The formal check (request 50) would give numbers (how long a 1 m, 5 m and 10 m step takes to look complete, on
non-physical and physical objects); until it is done the slide is described as informally observed and nothing here claims more. A server-side smooth translation was built and discarded on the way: it
contradicted what was seen (it pushed what lay in its way, and an edited object would not have teleported).

**What replaces the old text.** `llSetPos` and `llSetRot` put the object at the pose, at once, **for every kind of body**, and nothing lying between the old pose and the new one is touched:

- A free physical object: placed, woken, velocity left alone (as decided above).
- A prim that is not physical, and a selected physical object (kinematic): `JoltScene.ApplyKinematicTargets` now **places** the body (`Bodies.SetPositionAndRotation`) where it moved it with
  `MoveKinematic`. `MoveKinematic` gives the body the velocity of the whole move over one 15 ms step (a 5 m step is 330 m/s). Measured on the code as merged, with a ball, a pole and a small object a
  hand's breadth ahead in the line, for 3, 5 and 10 m and for all four kinds of body: an object between the two points was never touched, because the engine tests contacts at the poses only. **But** an
  object that overlapped the mover's old place, or lay against it, was thrown at the speed of the whole move (500 m/s from a 5 m step, the engine's limit). Placing removes that. An object that
  overlaps the new place is pushed out by the engine's depenetration, as for a free physical object, not kicked.
- What a viewer is sent is unchanged, and is one update with the new position: a single `ImprovedTerseObjectUpdate` for the root part (`SceneObjectGroup.UpdateGroupPosition` calls
  `ScheduleTerseUpdate`; no full update) with position, rotation, and **zero velocity and acceleration** for a prim that is not physical (`SceneObjectPart.GatherTerseUpdate`,
  `LLClientView.CreateImprovedTerseBlock`); for a free physical object the same, with whatever velocity the body kept. That Second Life sends an update of this shape and that its viewer is what slides
  it is **Recalled and unverified**: the repository's packet code shows only what Halcyon sends. Halcyon adds no interpolation, no velocity and no intermediate positions.
- **Riding.** What carries an avatar on a prim is unchanged. A large physical platform is ridden through the character's ground velocity (check 19). A rising non-physical elevator lifts an avatar by
  contact, and a placed platform is at the same pose at the end of the step as a moved one was, so the avatar is lifted as before (tested: steps of 0.3 m and 1 m carry the avatar the whole 3 m). A
  single 3 m placement leaves it behind, and so did the swept move. A non-physical platform does not carry an avatar sideways, before or after.

**Consequences.** `docs/upgrading.md` and `docs/physics-validation.md` (check 25) say the same. If the formal check shows that Second Life does something other than a placement (a short server-side
translation, or pushing), a new record replaces this amendment.

**Evidence.** `tests/Halcyon.Physics.Tests/JoltPrimTests.SetPosition.cs` (nothing between the points is disturbed; an object overlapping the old place is not thrown, red before the change for the
non-physical prim that had been moved and for the selected one; an object overlapping the new place is resolved by the engine; the terse update at once with no velocity; an avatar is lifted by a raised
platform; an object lying on a platform is not flung), `tests/Halcyon.Region.Tests/SetPositionUpdateTests.cs` (the one terse update), `JoltScene.cs` (`ApplyKinematicTargets`).
