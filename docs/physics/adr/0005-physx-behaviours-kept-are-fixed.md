# 0005. The PhysX behaviours the port kept are fixed

> **ADR physics/0008 (Accepted, 2026-11-28) supersedes the immovable avatar of "An avatar's push is bounded"** (a prim's hit and press move the avatar by both masses); where this record disagrees with 0008 on that, 0008 rules.
>
> **ADR physics/0007 (Accepted, 2026-11-24) supersedes parts of this record**: the push decision and its review-fix amendment, the density part of the units amendment and
> its open unit decision, the avatar-mass amendment, and item 3 of the calling-prim leftovers amendment. Where this record disagrees with 0007 on those, 0007 rules; the rest of this record stands as written.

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
  `LLClientView.CreateImprovedTerseBlock`); for a free physical object the same, with whatever velocity the body kept. **Observed again** (the owner, 2026-11-19, Firestorm 7.2.5, Second Life Server 2026-10-21.39669442371, region Great Controversy, informal): in Second Life repeated `llSetPos` shows the object
  sliding, jumping away fast and slowing on arrival, and an object being edited jumps until the edit lock is released; Halcyon, watched the same way, looks identical. **Documented** (Firestorm 7.2.5,
  `lldrawable.cpp` `updateMoveDamped`, `llviewerobject.cpp` `markMoved`): the slide is the viewer's own, an exponential smoothing with a 0.06 s time constant on a volume object that is not selected and has
  zero velocity, for a move of up to 10 m; a selected or moving object is not smoothed. That Second Life's server sets the position at once is not yet measured (request 50 with its probe script). Halcyon
  adds no interpolation, no velocity and no intermediate positions. The decision above (place at once, one terse update) is supported by this, not changed. A physical object that already has a velocity is
  not smoothed by the viewer, so a physical `llSetPos` looks like a jump on both grids.
- **Riding.** What carries an avatar on a prim is unchanged. A large physical platform is ridden through the character's ground velocity (check 19). A rising non-physical elevator lifts an avatar by
  contact, and a placed platform is at the same pose at the end of the step as a moved one was, so the avatar is lifted as before (tested: steps of 0.3 m and 1 m carry the avatar the whole 3 m). A
  single 3 m placement leaves it behind, and so did the swept move. A non-physical platform does not carry an avatar sideways, before or after.

**Consequences.** `docs/upgrading.md` and `docs/physics-validation.md` (check 25) say the same. If the formal check shows that Second Life does something other than a placement (a short server-side
translation, or pushing), a new record replaces this amendment.

**Evidence.** `tests/Halcyon.Physics.Tests/JoltPrimTests.SetPosition.cs` (nothing between the points is disturbed; an object overlapping the old place is not thrown, red before the change for the
non-physical prim that had been moved and for the selected one; an object overlapping the new place is resolved by the engine; the terse update at once with no velocity; an avatar is lifted by a raised
platform; an object lying on a platform is not flung), `tests/Halcyon.Region.Tests/SetPositionUpdateTests.cs` (the one terse update), `JoltScene.cs` (`ApplyKinematicTargets`).

## Amendment 2026-11-18, review fixes: what a fresh-context review found

A review of the five fixes found that three claims in this record were too strong or wrong, and a few guards were thin. What changed:

**The push bound ("nothing is ever given more than the avatar's own speed") was false for very light prims, and the review's cause was not the cause.** A ball of 0.6 m and 1 g left at 38.6 m/s when an avatar
walked into it at 3.2 m/s in two of four phases of the step, 10 g at 10.3 m/s. The review put it down to the shove's lever (a point impulse's spin does not depend on the mass). Tracing the impulses showed
the lever is not it: a hit at the lever's scale spins a sphere at most about 0.625 v/R, a rolling speed, whatever the mass, and a bound on the spin changed no number. The cause was the avatar's weight: when
the avatar steps onto the ball (the controller's sweep hits it from above, its normal pointing up) `KickOrRideOnPrim` applied the avatar's weight for the move as an impulse, 8.7 kg x 9.8 x 15 ms = 1.3 N s,
whatever the prim's mass, which is 1300 m/s on a gram ball: it was driven into the terrain and came out at 38. The weight now changes the prim's vertical speed by at most `WEIGHT_MAX_SPEED_CHANGE`
(1 m/s) in a move; a prim of more than about 1.3 kg feels the whole weight, as before. **The rule, stated:** no push gives a prim's centre more than 1.5 times the avatar's speed, and its spin no more than
1.5 times the avatar's speed at the surface (spin x radius; a ball that rolls at the avatar's speed has exactly that, and 2 x the speed at its top relative to the world, which is not a speed anything was
given). The peaks measured over 1 g, 10 g, 50 g, 280 g and 1 kg balls, at 3.2 and 6.4 m/s, in four phases of the step, are within 1.05 times the avatar's speed on both counts; 1.5
leaves room for the engine's contact dynamics at phases and densities not tried, and is still far below the 12 times the bug gave. The lever's spin is bounded by its geometry (a sphere 0.625 v/R, a rod's end 0.75 v), so no bound on the angular impulse was added: one was written and removed, since
no test could tell it from none. Separately, the engine's controller is given a token mass (`CONTROLLER_MASS`, above): an avatar brushing past a small ball with its side now has a test (given the weight of an
avatar the ball was pressed into the ground at 6 to 26 m/s).

**Placing a free physical object checks the pose.** `PutFreeDynamicAt` took the rotation as given: a rotation of zero length left NaN in the body and in the position after two seconds, a NaN position became
(0, y, 0), and a position of 1e9 or 1e30 was accepted. Callers in the scripting layer normalise first, but the physics layer cannot rely on its callers. Now, in the prim's `Position` and `Rotation` setters,
in `PutFreeDynamicAt`, and in `JoltScene.ApplyKinematicTargets` (the non-physical and selected paths): a rotation is normalised (identity when its length is below 1e-6; computed in double, so that components
up to 3e38 do not overflow), one with a NaN or an infinity is refused; a position with a NaN or an infinity, or with an axis beyond `PhysUtil.MaxPlacementCoordinate` = 8192 m, is refused. A refused pose
leaves the object where and as it was; the first for a prim is logged at debug. 8192 m is a documented constant, not the region's bounds: the physics layer does not know them before the terrain is set, a body
beyond a region's edge is legitimate until the crossing is made, and a float has its millimetre at that distance.

**A placement's depenetration speed is bounded.** A placed 1 m wood cube into a settled stack of boxes gave the stack up to 1.5 m/s in the next steps, and a million-kilogram one up to 4 and, as the stack gave
way, more. (The review's 6.7 and 23 m/s were the peak over two seconds of a toppled tower falling under gravity, and are not a depenetration speed.) Jolt has no setting for it: its position correction does
not feed velocity, and `PhysicsSettings.Baumgarte` changed the peaks by less than a quarter in both directions; JoltPhysicsSharp 2.23 does not expose a maximum penetration distance. So the scene watches
each placed body (`JoltScene.WatchPlacement`): the bodies it overlaps, found at the placement and again after each of the next `PlacementWatchSteps` (10, 0.15 s: ten steps of gravity on a body at rest is 1.5
m/s, below the bound, so ordinary falling is not held back) steps, have their linear velocity clamped after the step to `PlacementSpeedBound` (2 m/s), and their spin to that speed over the body's reach
(half the diagonal of its bounding box). A body found already going faster at the placement keeps that speed as its limit.

**A link whose prim is deleted is abandoned, and its marker cleared.** `PrepChildPrimAndLinkCmd` left the child marked as being linked (`_linkingTo`) when it returned early because the parent or child had been
disposed; a second request cleared the first's marker or the first's the second's; and the second stage did not check for a deleted prim, so a parent deleted while the child was meshed was linked to by a
native call on a disposed shape, which crashed the test process. The marker is now a request object cleared by that request only, on every way out of the command (a `finally`), the second stage checks both prims,
frees the mesh and leaves the child unlinked and its commands released.

**Tests.** `JoltPrimTests.Pushing.cs` (1 g to 1 kg balls, walk and run, four phases; grazing a ball), `.Placement.cs` (the poses), `.PlacementIntoAPile.cs`, `.Linking.cs` (deleted prims and two requests),
`.AxisLock.cs` (the step in which a blow lands, with a control: it fails without the post-step undo; the earlier headline test did not), `.Vehicles.cs` (the two earlier deflection tests are named as gross-breakage
guards: they pass on the old `Rot2Euler`; a third pins the angle left for a turn pitched down and yawed to 0.435 against 0.406 with the old angles), `PhysUtilTests.cs`. Each new guard was shown red by
undoing the line it guards. One thing no test can tell: the scene's clearing of the spin before the step (`StopLockedSpinBeforeStep`) is redundant with the undo after it for every pose and spin a test could observe.

## Amendment 2026-11-23, the owner: llSetPos on a free physical object does nothing, as in Second Life

**The amendment of 2026-11-18 was wrong on one point, and the first draft's claim is measured false.** The decision that `llSetPos` puts a free physical object at the target "matches Second Life" rested on a recollection and
on one informal run, and the claim was withdrawn once already. It has now been measured (the formal check of `llSetPos`, run on Second Life's beta grid on 2026-11-23: a physical cube resting on the ground, falling, and
carrying an impulse, steps of 1, 5, 10 and 11 m, region time dilation 0.998 to 1.000). **Measured: `llSetPos` on a physical object that is not selected has no effect.** A cube resting on the ground did not move for any step
(offset 0.000 to 0.002 m in z, velocity about 0); the falling cube moved 0.05 m in x while it fell 10 m, and the cube with an impulse changed x by its own 5 m/s and not by the step: the velocity is untouched too. The same
run measured what the amendment above says for a non-physical root: the first read after the call, about 0.2 s later, already shows the whole step, velocity 0 before and after, with a forced delay of about 0.2 s, and an
11 m step on a root ends at 10 m. The PhysX plugin's old "does nothing unless selected" was Second Life's behaviour.

**Decision.** `llSetPos` does nothing for the root prim of an object that is physical, has a physics body and is not selected: no placement, no velocity change, no terse update, and the call still waits its 0.2 s.
`LSLSystemAPI.llSetPos` decides this (`IsFreePhysicalRoot`), before anything reaches the region or the physics layer. A selected physical object (kinematic) and a prim that is not physical are placed at once, as
decided above; a child prim, an attachment and `llSetPrimitiveParams(PRIM_POSITION)` are as they were.

**What stays.** The physics layer can still place a free physical body (`PutFreeDynamicAt`, with its checks of the pose and the watch on what it overlaps) and the scripting layer still reaches it by `llSetRot` (Second Life was not
asked, so `llSetRot` on a free physical object turns it at once, as the amendment of 2026-11-18 decided) and by `llSetRegionPos` and `PRIM_POSITION`, which the measurement did not cover. Nothing in the code of the
placement was removed, so the tests of the physics layer that place a free body through `JoltPrim.Position` stand; the scripting layer's test is `LslSetPosPhysicalTests`.

**Consequences.** `docs/upgrading.md` and `docs/physics-validation.md` (check 25) say the same: against the last release (PhysX), `llSetPos` on a free physical object is unchanged, and `llSetRot` now turns it.
Where this amendment and the amendment of 2026-11-18 disagree about a free physical object and `llSetPos`, this one holds; the rest of that amendment (the placement of non-physical and selected bodies, riding, the viewer's
smoothing) is not changed by it.

**Evidence.** `tests/Halcyon.Scripting.Tests/LslSetPosPhysicalTests.cs` (a free physical root is not moved, its velocity and its body untouched, no terse update, the 0.2 s delay kept; a non-physical root and a selected
physical one are moved).

## Amendment 2026-11-24, measured: every position, rotation and size setter of a script does nothing to a physical object that is not selected

**The amendment of 2026-11-23 left `llSetRot`, `llSetRegionPos`, `PRIM_POSITION` and the rest as they were "because Second Life was not asked", and said `llSetRot` on a free physical object turns it at once. That is withdrawn:
Second Life was asked, and it does nothing for any of them.** The owner (2026-11-24): "`llSetRot` I expect to behave like `llSetPos`, but we should have proof. Likewise for other such tools." The check (a probe of its own,
`physical-setters-probe 1`, driven by the test tool, on Second Life's beta grid, region channel Luau, server 2026-11-10.42914476267, 2026-11-24) made each call on one cube of 0.521 x 0.581 x 0.567 m (1.716 Lg),
which nobody selected, in three states: **H** physical and hovering (`llSetBuoyancy(1.0)`, settled 1.5 s), **G** physical and resting on the ground, **N** not physical. The cube started turned, not at the identity. It read the cube
straight after each call and 0.2, 0.5 and 1.5 s later: the move, the turn, `llGetVel` and `llGetOmega`, whether it was still physical, the return value, the call's duration, the mass and the size.

**The reading was sound.** 96 cases asked and answered; every one started where it was meant to, in the state it was meant to (`ok=1`; every H and G case read physical before and after). Region time dilation was 0.998 to 1.000,
once 0.760 (a case that did nothing). The controls moved the physical cube: `llMoveToTarget` (1 m: 0.46, 0.80 and 1.00 m at 0.2, 0.5 and 1.5 s; 5 m: 2.68, 4.01, 4.97), `llApplyImpulse` of mass x 2 (2.0 m/s, 3.0 m in 1.5 s),
`llRotLookAt` by 90 degrees (36, 66, 90), `llSetTorque` of mass x 0.1 about Z when hovering (spin 0.3, 1.0, 2.9 rad/s; 127 degrees in 1.5 s; on the ground friction held it to 0.2 degree) and `llLookAt` (turned). On the not
physical cube the same five did nothing but turn it: `llMoveToTarget`, `llApplyImpulse` and `llSetTorque` no effect at all, `llRotLookAt` turned it 90 degrees at once and `llLookAt` turned it at once. A cube that was
physical but asleep would have been the one doubt about "does nothing"; the controls moved the same cube in the same state, so a setter had the same chance.

**Measured, call by call** (`p` is the move and `a` the turn at 0.2, 0.5 and 1.5 s, all within a millimetre or a hundredth of a degree of zero in H and G; the velocity before and after, and the spin, were the same):

| Call (cases) | H and G (physical, not selected) | N (not physical) | Duration |
| --- | --- | --- | --- |
| `llSetPos` 1, 5, 6 m | nothing | the whole step at once (1.000, 5.000, 6.000 m) | 0.2 s |
| `llSetRegionPos` 1, 5, 6 m | nothing, **answers 0** | the whole step at once, **answers 1** | 0.02 s (one frame: no forced delay) |
| `llSetPrimitiveParams([PRIM_POSITION, v])` 1, 5, 6 m | nothing | at once | 0.2 s |
| `llSetPrimitiveParams([PRIM_POS_LOCAL, v])` 1, 6 m (root prim) | nothing | at once | 0.2 s |
| `llSetLinkPrimitiveParams(LINK_THIS, [PRIM_POSITION, v])` 1, 6 m | nothing | at once | 0.2 s |
| `llSetLinkPrimitiveParamsFast(LINK_THIS, [PRIM_POSITION, v])` 1, 6 m | nothing | at once | none |
| `llSetRot` 90 degrees about Z, 30 about X | nothing | the whole turn at once | 0.2 s |
| `llSetLocalRot` (root prim), the same | nothing | at once | 0.2 s |
| `llSetPrimitiveParams([PRIM_ROTATION, r])` and `[PRIM_ROT_LOCAL, r]`, the same | nothing | at once | 0.2 s |
| `llSetLinkPrimitiveParams(LINK_THIS, [PRIM_ROTATION, r])`, 90 degrees | nothing | at once | 0.2 s |
| `llSetLinkPrimitiveParamsFast(LINK_THIS, [PRIM_ROTATION, r])`, 90 degrees | nothing | at once | none |
| `llSetPrimitiveParams([PRIM_SIZE, <0.5, 0.5, 1.0>])` | **nothing: the cube keeps 0.521 x 0.581 x 0.567 and its mass (1.716 Lg)** | resized at once, mass 1.716 to 2.500 Lg | 0.2 s |

Findings, grouped: (1) **none of the setters acts on a free physical object**, hovering or resting, near or far (1 to 6 m), by any of the twelve spellings (six of position, six of rotation); nothing is queued, nothing moves later, the body is not woken to
move, its velocity and spin are untouched, it stays physical. (2) **`llSetRegionPos` answers 0 there**, 1 when it moved a non-physical cube. (3) **`PRIM_SIZE` does nothing to a free physical cube** (the one resize asked for grew its
volume from 0.172 to 0.25 m^3; a shrink was not asked). (4) The forced delays are those of the same calls on a non-physical object; `llSetRegionPos` has none. (5) The root prim equals the object for `PRIM_POS_LOCAL`,
`PRIM_ROT_LOCAL` and `llSetLocalRot` (no difference from the world forms).

**Decision.** The rule of 2026-11-23 for `llSetPos` is the rule for all of them: `LSLSystemAPI.SetPos`, `SetRot` and `SetScale` (which `llSetPos`, `llSetRegionPos`, `llSetRot`, `llSetLocalRot`, `llSetScale` and every `PRIM_POSITION`,
`PRIM_POS_LOCAL`, `PRIM_ROTATION`, `PRIM_ROT_LOCAL` and `PRIM_SIZE` rule of the three set functions reach) do nothing for the root prim of an object that is physical, has a physics body and is not selected, and
`llSetRegionPos` answers 0 there before anything else. The forced delays are kept. Not changed: a selected physical object (being edited; kinematic) and a non-physical prim are placed, turned and resized at once, as before; a child
prim of a physical object is placed, turned and resized as before (Second Life was asked about the root only); the physics layer's placement (`PutFreeDynamicAt`, its checks and the watch on what it overlaps) is untouched, so the
viewer's edit tools and a crossing can still put a free physical body somewhere. `llSetScale` takes the rule of `PRIM_SIZE`: it is the same operation, and was not measured by its own name.

**One control was different and is fixed: `llSetTorque` did nothing.** The physics layer's `Torque` setter was empty (and `llGetTorque` always answered zero, the function discarding the answer). A torque is now kept and
applied every step until it is set to zero, as the constant force is, so a hovering cube given mass x 0.1 about Z spins up as the measured one did (tested against the readings: 0.3, 1.0 and 2.9 rad/s). `llGetTorque` reads it back
(not measured). The other controls were run against the readings in the physics tests and agree to within a few percent: `llMoveToTarget`, `llApplyImpulse`, `llRotLookAt` (hovering), and the same on the resting cube agree on the move (0.95 and 4.95 m for
the target against 0.97 and 4.95; the resting cube turns further under `llRotLookAt` in Halcyon, 80 degrees in 1.5 s where Second Life's reached 50, and slides 0.44 m for the impulse where Second Life's slid 0.31: a matter of the ground's
friction, which was not part of this check, left alone).

**Left as it is, with the reason.**

- **Ambiguous, so not aligned:** whether the cube was asleep (see above: the controls had the same chance); whether a shrink of a physical object is refused too (one growth was measured; Halcyon refuses both: a refused resize is the
  physics-friendly side, and the owner's rule is permissive only where physics does not suffer); a child prim of a physical linkset; what `llLookAt` points at the target (the probe did not record the start rotation, so the final pose
  cannot be compared: its turn was at once on a non-physical cube and the cube settled to the same pose when physical; Halcyon's `llLookAt` turns the object's +Z axis to the target, and which axis Second Life's uses is not decided
  by this check); the slower turn of `llRotLookAt` and `llLookAt` on the ground.
- **Not part of the setters and not changed, but a finding:** `llGetMass` answered 1.716 for the cube in every state and the mass is the body's volume x 10 (2.5 for the 0.5 x 0.5 x 1 cube); Halcyon answers the body's mass in
  kilograms, 171.6 for the same cube, a hundred times as much, a deliberate and documented choice (`Kilograms2Lindograms`). The two agree on `llApplyImpulse(llGetMass() * v)` (both give v; measured: 2.0 m/s for mass x 2) and
  differ on any script that applies an impulse or force of a fixed number: the same number moves a Halcyon cube a hundredth as far. A separate decision.
- **Deliberate differences already on the books**, unchanged: `llSetRegionPos` above 4096 m is done and answers 1 (brief 70, decision 2); Halcyon has no forced delay for `llSetRegionPos` and
  neither has Second Life (one frame).

**Consequences.** `docs/upgrading.md` ("LSL behaviour changes: the position, rotation and size setters of a physical object") and `docs/physics-validation.md` (check 25) say the same. Where the amendment of 2026-11-23 says that
`llSetRot` turns a free physical object and that `llSetRegionPos` and `PRIM_POSITION` still reach the physics layer's placement, this amendment holds: the scripting layer does nothing; the physics layer's placement stays for the
viewer.

**Evidence.** `tests/Halcyon.Scripting.Tests/LslPhysicalSettersTests.cs` with its fixture `Fixtures/lsl-physical-setters.txt` (the 96 cases, 84 of them replayed there, and the controls of a hovering cube (not `llLookAt`) in the physics tests: 52 on a free physical cube, one test per call and state, expect no move, no turn, no
resize, no change of velocity or physics, no update sent, the return value and the delay (46 were red before the change, the six of `llSetPos` already green); 26 on a non-physical cube, expect the whole step or turn at once and the size; 6 controls on a non-physical cube; a selected physical cube
and a child prim still act), `tests/Halcyon.Physics.Tests/JoltPrimTests.PhysicalControls.cs` (the controls on a hovering cube against the readings, red before the change for `llSetTorque`),
`tests/Halcyon.Scripting.Tests/LslSetPosPhysicalTests.cs` (the earlier test, still green).

## Amendment 2026-11-24 (units), measured: mass and density, the material, the unit of an impulse, a resize and `llLookAt`'s axis

**The owner asked for proof of five things the amendment above left open:** which of `llGetMass`, `llGetMassMKS` and `llGetObjectMass` is which unit and whether the material and the density change the mass; what the unit of an
impulse, a force and a torque is; what a `PRIM_SIZE` shrink does to a free physical object; and which local axis `llLookAt` points at its target. Five probes of their own (`units-mass`, `units-density`, `units-impulse`,
`units-lookat`, `units-size`, each version 2, one `/wire check`), driven by the test tool on Second Life's beta grid (region Mauve, channel Luau, server 2026-11-10.42914476267, viewer Firestorm 7.3.0), 2026-11-24, 91 cases.
(The first form, one probe of 91 cases, ran out of a script's 64 KB before its first answer; the second used a prim rule that does not exist for the physics material and its density data was thrown away.)

**The reading was sound.** 91 cases asked and answered, `ok=1` in all 91 (every cube started where and in the state it was meant to: physical before and after where meant, not physical where meant; the three impulse cases
that ended with physics off were stopped by the probe's own safety switch after the cube had flown 4 m, which the line says); no case reached its time limit; region time dilation 0.99 to 1.00 except 0.977, 0.951,
0.725 and 0.687 in four cases whose result does not depend on time; the script's free memory never fell under 26,000 bytes. The impulse cases moved the cube, so the probes can see motion. Every answer is *Measured*.

**Mass (the cube of 0.5 m has `llGetMass` 1.25, `llGetMassMKS` 125 and `llGetObjectMass` 1.25).**

| Case | `llGetMass` | `llGetMassMKS` | `llGetObjectMass` |
| --- | --- | --- | --- |
| cubes of 0.25, 0.5, 1, 2, 4 m (not physical) | 0.1562, 1.25, 10, 80, 640 (10 x the volume) | 15.6, 125, 1000, 8000, 64000 (100 x as much) | the same as `llGetMass` |
| the 0.5 x 0.5 x 4 bar | 10 | 1000 | 10 |
| the 0.5 m cube, physical and hovering | 1.25 | 125 | 1.25 |
| a sphere and a cylinder of 0.5 m | 0.6544 and 0.9817 (10 x the volume: pi/6 and pi/4 of the cube's), **but the box's 1.25 for the first second after the shape was set** | 100 x | as `llGetMass` |
| all eight materials, 0.5 m and 1 m, not physical and physical (24 cases) | **unchanged** (`m_m0` 1.0000 in every case) | unchanged | unchanged |

So `llGetMassMKS` is the mass in kilograms (the volume times the density of 1000) and `llGetMass` is a hundredth of it (the "Lindogram" of the LSL wiki); `llGetObjectMass` of the object itself is `llGetMass`.
**The material changes the friction and the restitution and nothing else** (read back with `llGetPhysicsMaterial()` as gravity, restitution, friction, density): stone 0.4 and 0.8, metal 0.4 and 0.3, glass 0.7 and 0.2, wood 0.5
and 0.6, flesh 0.3 and 0.9, plastic 0.7 and 0.4, rubber 0.9 and 0.9, light 0.7 and 0.2; gravity 1.0 and density 1000 for all eight. **The density does:** `llSetPhysicsMaterial(DENSITY, ...)` of 1, 100, 1000, 5000 and 22587
gave the 0.5 m cube `llGetMass` 0.0012, 0.125, 1.25, 6.25 and 28.23 and the 1 m cube 1.0 (at 100) and 50.0 (at 5000): `llGetMassMKS` is the volume times the density, in a cube that is not physical. **30000, above the
maximum of 22587, was refused:** the debug channel said `ERROR: Failed to set material properties.`, the density stayed 1000, the mass did not change.

**Impulse, force and torque.** `llApplyImpulse(I)` changed the speed of a hovering cube by exactly `I / llGetMass()` at the first reading (8.0 m/s for 10 on the 0.5 m cube, 1.6 for 2, 1.0 for 10 and 4.0 for 40 on the 1 m cube, whose
mass is 8 times as much; world frame and local frame alike, the local push going to +Y for a cube turned 90 degrees), and kept that speed (no drag in 0.5 s): **the unit of an impulse is `llGetMass`'s number, so
10 / (`llGetMassMKS` / 100); against kilograms the ratio is 100**. `llSetForce(F)` held 0.5 s gave a speed of `F * t / llGetMass()` within 4 to 9 percent after a start about 0.04 s late (0.355 m/s at 0.066 s where the rate
gives 0.53), and went on at that speed when cleared. `llApplyRotationalImpulse` of 10 about Z gave the 1 m cube 5.99 rad/s, which is `I / (llGetMass() * edge^2 / 6)` within 0.1 percent (the turning inertia of a cube), and
`llSetTorque` of 10 gave it 3.0 rad/s after 0.5 s (the rate within 10 percent, the same late start); on the 0.5 m cube both reached **62.8 rad/s (20 pi) and stopped there**, the limit of a body's spin.

**`PRIM_SIZE` and `llSetScale`.** On a physical cube **nothing happened, by either call, for any size**: not `<0.25,...>` (a shrink of all three sides, of one side), not `<1.0,0.5,0.5>` or `<0.5,0.5,1.0>` (growth), not `<10,0.5,0.5>`
and `<11,0.5,0.5>`; the size, the mass and the physics flag were as before at once and 1.5 s later (10 cases). On a cube that is not physical every one resized at once (11 cases: shrinks, growths, 10 m and 11 m, 0.01 m), the
mass following within 1.5 s. `llSetPrimitiveParams` waited 0.2 s and `llSetScale` did not.

**`llLookAt(target, 1.0, 0.2)`** turned the cube's **+Z axis** to the target: the angle between the local up axis and the direction to the target was 0.00 to 0.21 degrees in all ten cases, the other axes 90 degrees. It also
levelled the cube: the +X axis points straight down for a target on the horizon, so +Y is horizontal and equal to the world Z crossed with the direction (to `<5,0,0>`: rotation `<0,0.706,0,0.707>`; `<0,5,0>`:
`<-0.499,0.499,0.499,0.5>`; `<0,-5,0>`: `<0.5,0.5,-0.5,0.498>`; `<-5,-5,0>`: `<0.653,0.27,-0.653,0.271>`; straight up from the identity: the identity). A cube that is not physical turned at once (read 0.5 s later) and one that is
physical settled to the same pose in 0.7 to 1.6 s, without moving. `llRotLookAt` of 90 degrees about Z, the control, turned it 90 degrees to 0.12 degree.

**Halcyon before, against that.** The unit: `llGetMass` answered kilograms (`Kilograms2Lindograms` returns its argument on purpose), Second Life's `llGetMassMKS`; `llGetMassMKS` and `llGetObjectMass` were there and agreed;
the physics layer divides an impulse by kilograms, so a script's number moved a body a hundredth as far as in Second Life. Replaying Second Life's 17 impulse, force and torque cases with the number times 100, **the physics layer
answers as Second Life did in every one** (speed and spin within 5 percent, a held force within 10 percent after its late start; the spin where Second Life reached 62.8 rad/s is held at Halcyon's limit of 28), so the unit is the whole
difference. **Different:** (1) the density of a prim material (stone 2400, metal 2700, glass 2500, flesh 1400, plastic 900, rubber 1100: a stone cube weighed 2.4 times a wooden one), (2) a prim that is not
physical kept Jolt's mass at its default density whatever `llSetPhysicsMaterial` said, and a non-physical mesh (a cylinder, a torus) weighed 0, (3) an out-of-range density was brought into the range silently, (4) light had
wood's friction and restitution, not glass's. **The same:** `PRIM_SIZE` and `llSetScale` on a free physical object (brief 72: nothing, both ways, so the shrink and the 10 m and 11 m cases were already Second Life's) and
on a non-physical one; the pose of `llLookAt` for all five targets (the code already turned +Z to the target and levelled the cube: its axis was never the question), the delays.

**Decision (done).** (1) Every prim material has a density of 1000 (`Material.DEFAULT_DENSITY`); `PRIM_MATERIAL` sets friction and restitution only, and an object stored with a preset material takes that density at its next load
(the mass of a stone, metal, glass, flesh, plastic or rubber physical object changes by the ratio above; a density a script set with `llSetPhysicsMaterial` is stored as it was and is kept). Light is glass's friction and restitution.
(2) The mass of a prim that is not physical is the mass it would have at its density, in a mesh by the volume it encloses (a mesh is never a physical body, so its inertia is not asked for). (3) `llSetPhysicsMaterial`
refuses a density outside 1 to 22587 (the bounds `Material.MIN_DENSITY` and `MAX_DENSITY`), whole, with Second Life's text on the debug channel, and changes nothing; the minimum is the documented one (only the maximum was measured); the
other three values are still brought into their ranges by the physics layer. (4) Nothing else changes: `llSetPhysicsMaterial`, `llGetMassMKS`, `llGetObjectMass` and the size and `llLookAt` rules were right.

**The unit of mass and of an impulse is not changed, and the decision is the owner's.** The measurement says what the choice is: **Second Life's `llGetMass` is a hundredth of Halcyon's, and every impulse, force and torque number is divided
by it.** Aligning is one change at the scripting layer, the physics layer staying in kilograms: `llGetMass` and `llGetObjectMass` answer kilograms / 100 (`llGetMassMKS` and `iwGetObjectMassMKS` stay in kilograms, as Second Life's
`llGetMassMKS` is), and `llApplyImpulse`, `llApplyRotationalImpulse`, `llSetForce`, `llSetTorque` and `llSetForceAndTorque` multiply their vector by 100 on the way in (`llGetForce` and `llGetTorque` divide on the way out;
`llPushObject`'s impulse is scaled with them). What each choice does to a script that applies `llGetMass() * v` and to one that applies a fixed number:

| Script | Today | Align (`llGetMass` / 100 and the inputs x 100) | Only `llGetMass` / 100 | Only the inputs x 100 |
| --- | --- | --- | --- | --- |
| `llApplyImpulse(<0,0,llGetMass() * v>)` (every library script that applies one) | speed `v` | speed `v` | `v / 100` (the old comment's worry) | `100 v` |
| `llApplyImpulse(<0,0,10>)` on the 0.5 m cube | 0.08 m/s (Second Life: 8) | 8 m/s | 0.08 | 8 |
| a script that tests `llGetMass()` against a number | kilograms | Second Life's | Second Life's | kilograms |
| a script written for kilograms and tuned here (fixed numbers) | as tuned | 100 times too strong | as tuned | 100 times too strong |
| a script written for Second Life (fixed numbers) | 100 times too weak | right | 100 times too weak | right |

Only "align" makes both kinds of script right (the third and fourth columns each break one of them). **What aligning touches:** the seven script functions above, `llPushObject`'s energy rule (the pusher's mass in kilograms times
the impulse), the magnitude cap `llApplyImpulse` puts on its argument (20000: whether that is a Second Life number or a kilogram one is not known), and the spin limit (Halcyon's 28 rad/s against Second Life's 62.8, which a Second Life script
reaches only after the unit is aligned). **What it does not:** vehicles (they apply `force * mass`, an acceleration, in the physics layer), the avatar's jump, fly launch and pushes (kilograms inside the physics layer), buoyancy, hover
and `llMoveToTarget` (mass-independent or scaled by the mass inside), `llGetMassMKS`, stored data (no mass is stored; a stored constant force or torque is a force in the physics layer's unit and keeps acting as it did, while
`llGetForce` and `llGetTorque` then answer a hundredth of it), region limits (none mentions mass) and the economy (nothing is priced by mass). The stock library scripts that use `llGetMass` (the impulse and force samples) multiply by it and
work either way. **Recommendation: align, in one small brief, with an upgrade note**: the measurement shows that this is the whole difference, scripts that scale by `llGetMass()` are unaffected, content that arrives from Second Life
is right afterwards, and the only losers are scripts tuned on this grid's kilograms, which the owner allowed on this branch (stored data may change; align by default). The old comment's worry ("things that moved would barely move")
is the "only `llGetMass` / 100" column, which is not the proposal.

**Left as it is, with the reason.** The unit (above). Stone's friction and restitution (0.5 and 0.05 against Second Life's 0.8 and 0.4: the preset acts mostly like the ground, for roads; a call for the owner, with a re-run of the
vehicle and road checks of `docs/physics-validation.md`). The 1 s lag of Second Life's mass after a shape or a size change (it reads the old mass for a second; Halcyon answers the new one at once: a lag of the grid, not a rule). The start
of a held force or torque about 0.04 s late (a frame of the grid's physics; Halcyon applies it at once). The spin limit (with the unit). How long `llLookAt` takes to settle (Halcyon 0.9 to 1.0 s and about 2 degrees short of the pose, Second Life 1.4
to 1.6 s and exact; the settling is tuning, not a rule). The smallest size (Second Life's 0.01 m was accepted, a smaller was not asked; Halcyon's is 0.001 m). **Not measured:** what `PRIM_MATERIAL` does to a density a script
set; the other ranges of `llSetPhysicsMaterial`; a physical object made bigger than 10 m while it is not physical and then made physical; `llGetMass` of a child prim of a linkset and the mass of a linkset (measured since: Amendment 2026-11-24 (linkset mass),
where Halcyon's answer for a child, infinity, is changed); `llGetObjectMass` of an avatar (Halcyon answers the character's kilograms; one avatar measured since, in the linkset amendment); the main grid (as the owner decided, not run).

**Evidence.** `tests/Fixtures/sl-physical-units.txt` (the 91 lines, the source in its header), `tests/Halcyon.Scripting.Tests/LslPhysicalUnitsTests.cs` (llLookAt's pose for the five targets, 21 size cases, the mass functions, the density in and
out of range and the refusal's text: the density and refusal cases were red before the change, the size and llLookAt cases already green), `tests/Halcyon.Physics.Tests/JoltPrimTests.PhysicalUnits.cs` (the mass of 9 shapes and sizes, 24 material cases and the presets' friction and restitution,
the density, the 17 impulse, force and torque cases at the number times 100, a fixed number moving a body a hundredth as far, `llLookAt`'s settling on a hovering cube).

## Amendment 2026-11-24 (linkset mass), measured: the mass of a linkset, of a child prim and of a key, and whose density `llSetPhysicsMaterial` sets

**The owner asked** ("`llGetObjectMass` might report the mass of the linkset") what the mass functions say about a linked object; the units amendment above measured single prims only. One probe (`linkset-mass-probe 1`, one script in the
root prim of a three-box linkset: the tool cannot put a script in a child), run by the test tool on Second Life's beta grid (region Mauve, channel Luau, server 2026-11-10.42914476267, viewer Firestorm 7.3.0), 2026-11-24, 11 cases
(3 prims and 8 mass cases, not physical and physical).

**The reading was sound.** 11 lines for 11 cases, `ok=1` in all, every physical case physical and every other not (`ph0` equals `ph`), no case reached its time limit, region time dilation 0.92 to 1.00; the script had 24,980
bytes free at the start (a little under the 25,000 the request asked to report) and never under 20,684. The kit is three plain boxes of 0.5 m (type box, no cut, no hollow, material wood, density 1000): the volume sum 0.375 and
every expectation exact, so no volume is corrected by hand. Every answer is *Measured* from the root script.

| Second Life, `llGetMass` unit (`llGetMassMKS` is 100 x) | Not physical | Physical |
| --- | --- | --- |
| `llGetMass()` of the root script | 3.75: **the sum of the three prims** (10 x 0.375) | 3.75 |
| `llGetMassMKS()` | 375 | 375 |
| `llGetObjectMass(llGetKey())`, the root's key | 3.75: **the whole object** | 3.75 |
| `llGetObjectMass(llGetLinkKey(n))` of a child | **that child's own mass, 1.25** (not the whole object's 3.75), except the first case below | 1.25 |
| `llGetObjectMass(llGetOwner())`, the avatar | 1.5023 (one avatar, standing; same in every case) | 1.5023 |
| `llGetObjectMass(NULL_KEY)` and of a fresh random key | 0.0 and 0.0 | 0.0 and 0.0 |
| after `llSetPhysicsMaterial(DENSITY, ..., 5000.0)` from the root script | `llGetMass` **8.75 = 6.25 + 1.25 + 1.25**: the root's density only (a whole linkset at 5000 would be 18.75); the root's key 8.75, the child keys 1.25 | the same |
| after `PRIM_MATERIAL_METAL` on the root alone, and on the children alone | **3.75, unchanged** | 3.75 |

The 0.5 s and 1.5 s readings were the same in all eight cases (the lag of the units check, after a shape or a size change, did not show for a density or a material). **One oddity, recorded as measured:** in the first case, `k-np-base`
(the linkset freshly rezzed, nothing yet changed, not physical), the two child keys answered **0.01** at 0.5 s and at 1.5 s; in every later case, not physical or physical, and in the physical base case, they answered 1.25. It is
not understood (a first reading of an untouched linkset, or the minimum mass of a part that was never given one); Halcyon does not copy it (below).

**Not measured, because the tool cannot do it:** `llGetMass` from a script **in a child prim**. Second Life's own text for `llGetMass` says "the total linkset mass if called from the root, or the individual prim's mass if
called from a child prim", and the measurement of the child's key agrees with the second half; that is **Documented**, not Measured, and is what Halcyon now answers (a hand test with the same script in a child would settle it).
The avatar's number is one avatar's: the LSL wiki says it depends on the avatar's shape and size and not on its attachments, gives no formula, and gives 0.01 for a child agent and 0 for a key not in the region (which this
measures for the last).

**Halcyon before, against that.** `llGetMass` of the root and `llGetObjectMass` of the root's key were already the sum (the root's body holds every prim's shape at its own density), `llGetMassMKS` 375, an unknown key 0, a material
no change of mass: **the same**. **Different:** (1) **a child prim: `llGetMass` in a child's script and `llGetObjectMass` of a child's key answered infinity**, not 0 as had been thought: a child has no body of its own and
`JoltPrim.Mass` is infinite for a part that is not a body (a prim that had no physics body at all answered 0); (2) **`llSetPhysicsMaterial(DENSITY, ...)` set the density of every prim of the linkset**, so the
linkset weighed 18.75 for the 5000 of the root alone (Second Life 8.75), and, more, it replaced each child's friction, restitution and gravity multiplier with the root's (the call carries the calling prim's current values for what it
does not change); (3) `SceneObjectGroup.GetMass` added the parts up, which would now count the root's whole mass and the children's shares twice (nothing called it); (4) **the avatar: Halcyon answers the character's own mass**
(60 kg per cubic metre of its capsule: about 10 kg for a 1.8 m avatar, 0.01 for a child agent or an avatar with no body), Second Life's 1.5023 being 150 kg in the unit Halcyon uses.

**Decision (done).** (1) A prim's mass for a script is the whole object's for a root and its own share for a child: `JoltPrim.OwnMass` is kept by the same computation that gives the root its mass (each part's shape at its own
density; 0 for a part that did not join the body), and `SceneObjectPart.GetMass` answers `Mass` for the root and `OwnMass` for a child, never infinity (an unmeasured body answers 0); `SceneObjectGroup.GetMass` is the root's.
So `llGetMass` in a child script is the child's mass (Documented), `llGetObjectMass` of a child's key too (Measured), the root's key and `llGetMass` of the root script the whole linkset (Measured), and `llGetMassMKS` is the same
mass in kilograms in each case. (2) The density of `llSetPhysicsMaterial` is the density of **the prim that holds the script** (Measured for the root's script; for a child's script that is the same rule, Documented), and
the other prims of the object are left as they were; **only the values asked for (the mask) reach the other prims of the object**, and the others' own values are never overwritten. A viewer's physics-shape edit, which sent
the root's whole material to every prim, now sends only the restitution it asks for. (3) The child keys' 0.01 of the first case is not copied: it reads as an artefact of a never-changed linkset, a part's mass is its
volume times its density in every other case, and "no inherited brokenness" says to answer the number the physics has. (4) Nothing about the unit is touched: every number above is Second Life's `llGetMass` unit times
Halcyon's current ratio of 100 (the tests state them as ratios to the same functions or as `llGetMassMKS`), so the owner's decision of the units amendment is neither made nor pre-empted. In Second Life's unit the table above
reads in Halcyon today as 375 for `llGetMass`, `llGetMassMKS` and the root's key, 125 for each child's, 875 after the density of 5000; after the unit change the first and third become 3.75 and 8.75.

**Left different, with the reason.** The avatar's number (a single sample with no recorded height, no formula: the mass is the physics layer's own for the character and is used for pushes, jumps and seated weight, so a scripting
number that disagrees with it would be invented from one data point). The probe was run and the script's number aligned: see Amendment 2026-11-24 (avatar mass) below. The child keys' 0.01 of the first case. Not
measured: what `llSetPhysicsMaterial` does to the gravity multiplier, the friction and the restitution **of the other prims** of a linkset (Halcyon sets the values asked for on every prim, as it did, and Second Life's rule
for these three may be the same as the density's); `llGetMass` in a child script (Documented); the main grid.

**Evidence.** `tests/Fixtures/sl-linkset-mass.txt` (the 11 lines and their source), `tests/Halcyon.Scripting.Tests/LslLinksetMassTests.cs` (the eight cases replayed on a three-box linkset read by a root script: a child key
answered infinity and the density of 5000 gave 1875 kg before, red; a child script's `llGetMass` and `llGetObjectMass`; a density from a child's script; a root's density leaving a metal child's material),
`tests/Halcyon.Physics.Tests/JoltPrimTests.LinksetMass.cs` (the parts' shares add up to the whole, a density on the root, on a child, only the values asked for reach the other prims, a child is not a body).

## Amendment 2026-11-24 (calling prim): `llSetPhysicsMaterial` changes the prim that holds the script, for every value of the mask

**The owner decided** on the open part of the linkset-mass amendment above (what `llSetPhysicsMaterial` does to the gravity multiplier, friction and restitution **of the other prims** of a linkset, which was not measured): "Keep aligned
with semantics of SL; barring that, align with the semantics of other such commands: applies to the current prim unless it accepts a link number, then negative numbers do as documented in the LSL wiki."
`llSetPhysicsMaterial` and `llGetPhysicsMaterial` take no link number. Second Life's measured answer exists for the density only (the root's script sets the root's and no other prim's, and the home values of a prim read
gravity 1.0, restitution 0.5, friction 0.6, density 1000), so for the three other values the owner's second clause is the rule.

**Decision (done).** (1) `llSetPhysicsMaterial` sets every value its mask names on **the calling prim only**, a root or a child; the other prims of the object keep all of their values. This **supersedes the second half of
Decision (2) of the linkset-mass amendment** (which let the values asked for, other than the density, reach every prim). The script call passes "not the whole object" to the physics layer, which builds the new material from the calling
prim's own current values and the masked ones. (2) `llGetPhysicsMaterial` reads the calling prim's own values (it already did). (3) The **viewer's physics-shape edit is not changed** (the owner: the viewer's edit tools act on its
selection): a restitution in its flag update still goes to every prim of the object, and nothing else of a prim changes (this has been so since the linkset-mass amendment: before it, the call replaced every prim's friction, restitution,
gravity multiplier and density with the target's).

**Consequence worth knowing.** The gravity multiplier (and buoyancy) of an object is the root's: the object falls as one body and `JoltPrim` reads the root's material for it. A gravity multiplier set from a **child's** script is kept
for that prim and read back by it, and does not change how the object falls. Friction and restitution are combined per contact from the part that touches (each part's own), so a child's values act.

**The audit of the other functions that set per-prim physics or material properties without a link argument** (the brief asked each to be checked against "the calling prim unless a link number is accepted"):

| Function | Acts on | Verdict |
| --- | --- | --- |
| `llSetPhysicsMaterial`, `llGetPhysicsMaterial` | was: calling prim for the density, every prim for the rest; read: calling prim | **fixed** (this amendment) |
| `llSetPrimitiveParams` (`PRIM_MATERIAL`, `PRIM_PHYSICS_SHAPE_TYPE`, `PRIM_COLOR`, ...) | the calling prim (`m_host.LinkNum`); `PRIM_LINK_TARGET` and the `llSetLinkPrimitiveParams` forms take a link number and resolve `LINK_THIS`, `LINK_ROOT`, `LINK_SET`, `LINK_ALL_OTHERS`, `LINK_ALL_CHILDREN`, `0` and a number as the wiki says | follows the rule (pinned by `LslCallingPrimOnlyTests`) |
| `llSetColor`, `llSetAlpha`, `llSetTexture`, `llScaleTexture`, `llOffsetTexture`, `llRotateTexture`, `llSetTextureAnim`, `llSetText`, `llSetClickAction`, `llSetObjectName`, `llSetObjectDesc`, `llTargetOmega`, `llCollisionSound`, `llPassTouches`, `llPassCollisions`, `llSetSitText`, `llSetTouchText` | the calling prim (`m_host`); the `llSetLink...` forms take a link number | follows the rule (colour, alpha, click action and name pinned) |
| `llSetBuoyancy`, `llSetHoverHeight`, `llStopHover`, `llSetForce`, `llSetTorque`, `llSetForceAndTorque`, `llSetVelocity`, `llSetAngularVelocity`, `llSetVehicle*`, `llSetKeyframedMotion`, `llGroundRepel` | the object (the root's body) | not a per-prim property in Halcyon (one body), left; doubtful only as below |
| `llSetStatus` `STATUS_PHYSICS` | the object | one body: as Second Life, left |

**Doubtful, for the owner, none changed.** (a) `STATUS_PHANTOM`, `PRIM_PHANTOM` and `llVolumeDetect` act on the whole object here; the LSL wiki describes a child prim being phantom on its own through `PRIM_PHANTOM`, and Halcyon has no
per-prim collision filtering (a design change, not a one-line fix). (b) `STATUS_BLOCK_GRAB` and `STATUS_BLOCK_GRAB_OBJECT` both set the object's flag (the grab acts on the root body); the wiki separates "this prim" from "the whole
object". (c) `STATUS_ROTATE_X`, `_Y` and `_Z` lock the axes of the **calling prim's** `PhysActor`, which has no effect from a child's script (the lock is a root-body property; Second Life documents the root). (d) `llSetBuoyancy` always
sets the root's, from any prim, as one body. (e) `LINK_FLAG`, listed in the brief, is not a constant Halcyon defines (its LSL constants are `LINK_SET`, `LINK_ROOT`, `LINK_ALL_OTHERS`, `LINK_ALL_CHILDREN`, `LINK_THIS`); not
checked against the wiki here, and a one-line addition if the owner wants it. (f) **The viewer's physics-shape edit** sends a physics block per selected prim: its shape type is set on that prim, and its restitution on **every** prim of the
object, an inconsistency inside one edit (a selection of one child changes every prim's restitution). Acting on the selected prim only would match the owner's rule for a selection-based tool; left as it is by the instruction not to touch the
viewer-driven path. The block's friction, density and gravity multiplier have never been applied by the server (only the restitution is).

**Evidence.** `tests/Halcyon.Scripting.Tests/LslPhysicsMaterialCallingPrimTests.cs` (each value of the mask from the root's script and from a child's, the other prims unchanged, and each prim reading its own; 11 of 14 red first, all but the three that the density alone or the home values satisfy: a
gravity multiplier, a restitution and a friction went to every prim), `tests/Halcyon.Scripting.Tests/LslCallingPrimOnlyTests.cs` (the audit's pins), `tests/Halcyon.Physics.Tests/JoltPrimTests.LinksetMass.cs` (a material for one prim
changes that prim's masked values alone).

## Amendment 2026-11-24 (calling prim, leftovers): the two grab flags, the axis lock of the object, the viewer's physics-shape edit

**The rule** is the owner's of the amendment above: align with Second Life; barring that, a command applies to the calling prim unless it accepts a link number. The amendment above left four doubtful cases; three are settled here, one is kept.
This **supersedes** its Decision (3) and its doubtful items (b), (c) and (f).

**(1) `STATUS_BLOCK_GRAB` and `STATUS_BLOCK_GRAB_OBJECT` are two flags.** *Reading of the references:* Second Life's constants list describes `STATUS_BLOCK_GRAB` as blocking click-and-drag grab movements "on unlinked prims or the root prim of a linkset"
and `STATUS_BLOCK_GRAB_OBJECT` as blocking them "on all prims across the entire linkset"; the LSL wiki separates "this prim" from "the whole object" the same way. Halcyon read both as the object's flag, set on the root's body. Now:
**`STATUS_BLOCK_GRAB` is the flag of the prim that holds the script** (kept in that prim's own body properties, so a child's script sets the child's), **`STATUS_BLOCK_GRAB_OBJECT` is the object's** (kept on the root's body properties, set and read
from any prim's script). `llGetStatus` answers each from its own place. **The check** is the scene's, because only it knows which prim the viewer grabbed: a click-and-drag (the grab target) or a control-shift spin of prim P is blocked when the
object's flag is set, or when P's own flag is set; it is allowed otherwise, so a flag on the root does not stop a drag that lands on a child, and a flag on a child stops a drag of that child alone. (The constants list's wording "unlinked prims or
the root prim" reads as the places the prim flag matters in Second Life; Halcyon also honours it on a child that carries it, the plain reading of "this prim". If Second Life ignores a child's own flag, the difference is that a child can be made
undraggable here; not measured.) The physics layer no longer gates grabs itself. A touch script's event is not affected by either flag (they block movement, as before). *Stored data:* the prim's flag is the existing field; the object's is a new
field of the stored body properties (older data reads it as clear). An object stored under the old reading with the flag on its root is now blocked for the root prim alone; a script that wants the whole object blocked sets `STATUS_BLOCK_GRAB_OBJECT`.
A phantom prim has no body, so neither flag can be kept on it (unchanged).

**(2) `STATUS_ROTATE_X`, `_Y` and `_Z` act on the physical object.** Second Life's list: "allows physical rotation on the object's local X-axis". The lock is a property of the body, which is the root's actor, so a script in **any** prim sets and
reads it there (it used to lock the calling prim's own actor, which did nothing from a child). A child can lift an axis the root locked.

**(3) The viewer's physics-shape edit changes the selected prim alone.** The viewer sends one physics block per selected prim; the shape type was set on that prim and the restitution on every prim of the object. The restitution now goes to that
prim only, as the shape type does and as the selection-based rule says. **Not applied, as before: the block's friction, density and gravity multiplier** (the server only ever applied the restitution). The viewer's tools panel shows all four as
editable fields of an editable object, and the server answers its physics-data query with the prim's density, friction and restitution and a gravity multiplier of 1.0 whatever the prim holds; so a viewer user can type a friction, a density or a
gravity multiplier that the server discards, and sees them revert. **Owner question (not wired up here):** apply the block's friction, density and gravity to the selected prim (and answer the real gravity multiplier), or leave them ignored.

**(4) Kept, on purpose:** a gravity multiplier set from a child's script is stored and read back for that child, and the object still falls by the root's (one body). `LINK_FLAG` is not a Second Life constant and nothing is added. Per-prim phantom and
volume detect is not in this amendment (a design change, deferred).

**Evidence.** `tests/Halcyon.Scripting.Tests/LslBlockGrabTests.cs` (the flags set and read from the root and from each child, the grab target and the spin gate for each prim and each flag), `LslRotationLockTests.cs` (from the root and from a child, read
from any prim, a child lifting a lock), `ViewerPhysicsBlockTests.cs` (a block for the root, for each child; the others keep restitution and shape type; the other three values still not applied).

## Amendment 2026-11-24 (avatar mass), measured: `llGetObjectMass` of an avatar is a constant times its height, and `llGetAgentSize` is `<0.45, 0.6, height>`

**The owner agreed to a probe** of the avatar's mass after the linkset amendment above had one sample (1.5023 for the owner's avatar, no height recorded) and Halcyon answered its physics character's mass. The probe
(`avatar-mass-probe 1`, one script in a 0.5 m box, touched once; it reads the owner and up to eight other avatars, each twice 0.5 s apart, and the owner four times one second apart; nothing is moved or changed) was run
four times by the test tool on Second Life's beta grid (region Mauve, channel Luau, server 2026-11-10.42914476267, viewer Firestorm 7.3.0), 2026-11-24: the owner's own worn shape (a height nobody
recorded), then the Appearance Height slider at the middle, the minimum and the maximum. The fixture keeps the four runs' lines.

**The reading was sound.** 4 x 10 lines for 4 x 9 avatars and 4 series, `ok=1` in all 36 avatar lines, **no mass changed between the two readings (`chg` 0.0000 in all 36) and the owner's four readings were equal in each run**
(so the mass is stable over seconds and over the reading), region time dilation 0.997 to 1.000, the script's free memory 42,454 bytes at the start and never under 38,494. The heights run in the order the
owner reports them: the minimum 1.4120 m, the worn shape 1.5909, the middle 1.6705, the maximum 1.9289, and the middle is the mean of the other two (1.67045), so the slider is linear. The viewer's own "Height:"
label was not written down, so the heights are what `llGetAgentSize` says. The other avatars (aliases `a` to `h`, in the region's list order, the same readings in all four runs; the cap of eight others cut the list
every time, with 13 to 15 agents in the region) give eight more data points: seven standing and one sitting.

**Second Life's answers.**

| Avatar | Height (`llGetAgentSize().z`) | `llGetObjectMass` | mass / height |
| --- | --- | --- | --- |
| owner, slider at the minimum | 1.4120 | 1.3333 | 0.94426 |
| other avatar `b` | 1.5456 | 1.4595 | 0.94429 |
| owner, own worn shape | 1.5909 | 1.5023 | 0.94431 |
| owner, slider at the middle | 1.6705 | 1.5774 | 0.94427 |
| `a`, `d`, `f` | 1.6968, 1.7067, 1.7620 | 1.6023, 1.6116, 1.6639 | 0.94431, 0.94428, 0.94432 |
| owner, slider at the maximum | 1.9289 | 1.8215 | 0.94432 |
| `e` (male shape), `c`, `g` (male shape) | 1.9417, 2.0823, 2.2274 | 1.8336, 1.9663, 2.1033 | 0.94433, 0.94429, 0.94428 |
| `h`, **sitting on an object** | 1.7334 | **1.5601** | **0.90005** |

- **`llGetAgentSize` is `<0.45, 0.6, height>` for every avatar**, standing or sitting, the width and the depth never changing and only the height `z` doing so (36 of 36 lines).
- **The mass of a standing avatar is in proportion to its height.** The 11 distinct standing avatars (1.4120 to 2.2274 m, male and female shapes, 0 to 14 attachments) all have a mass over height of 0.94426 to 0.94433, which is
  the four-decimal rounding of one number: a fit of `mass = k x height` through the origin gives **k = 0.94430 in `llGetObjectMass`'s unit**, and the probe's cut to four decimals leaves a feasible range for k of 0.944279
  to 0.944328 (so the sixth digit is not measured; five significant digits are). A fit with an offset gives -0.0003 for the owner's four points and -0.00006 for all eleven, nothing: **the line passes through the origin**. Mass over the height squared (0.42 to 0.67) and over the cube
  (0.19 to 0.47) are not constant. In Halcyon's unit (`llGetMassMKS`, kilograms) the law is **94.430 kg for each metre of height**: 133 kg at 1.41 m, 150 kg at 1.59 m, 182 kg at 1.93 m.
- **Sex, attachments and the model of the body do not change it**: the two male-shape avatars, the avatars with 14 and 0 attachments and the owner in four shapes (the body-shape token was 1.0 in the first file and 0.0 in
  the others, cause not recorded) all lie on the one line. The wiki's claim that attachments do not matter is now measured for this range.
- **Which solid it is.** A volume that grows with the height alone and has the fixed width 0.45 and depth 0.60: the box 0.45 x 0.60 x height would have a density equivalent of 349.7 kg per cubic metre (`k / 0.27`, in kilograms
  a metre), the elliptic cylinder 445, the ellipsoid 668; none is a round number. **A capsule does not fit**: its volume is `pi r^2 (h - 2r/3)`, a line with an offset of -0.14 to -0.19 in Second Life's unit
  (for a radius of 0.225 to 0.3), and the fitted offset is -0.0003 or less. So the law is linear in height, the cross-section does not change with it, and no simple solid gives a natural density; **Halcyon uses
  the fitted constant and not a model**.
- **One sitting avatar is off the line**: `h` (on an object, ten attachments, female shape) has 1.5601 for a height of 1.7334 (the law gives 1.6368): **0.9531 of the law**, its `llGetAgentSize` still the standing size. It is
  the only seated avatar measured, in all four runs (the same), so the cause is not known (the pose, the seat, a different rule while seated). Not copied: see the decision.

**Halcyon before, against that.** `llGetAgentSize` was already `<0.45, 0.6, the appearance's height>` for an avatar of the region and zero for a child agent: **the same**. `llGetObjectMass(avatar)` answered **the
physics character's mass**: the capsule of radius 0.2 m and height `h - 0.4` at 60 kg per cubic metre, `7.54 x (h - 0.4)` kilograms (9.0 kg at 1.59 m, 10.6 kg at 1.8 m; 8.7 kg for the test scene's 1.56 m),
0.01 for a child agent and for an avatar with no physics body: **different**, by a factor of about 15 (Second Life: 150 kg at 1.59 m in the unit Halcyon uses), the number not following the height in Second Life's way.
The character's mass is used by pushes, jumps and the weight on a seat, and was chosen for them (see the first amendment); it is **not** the number a script reads in Second Life.

**Decision (done, as the owner's rule: align with Second Life by default).** (1) **`llGetObjectMass(avatar key)` answers `AvatarMassMksPerMetre` x the height `llGetAgentSize` gives**, for an avatar standing
or sitting, with or without a physics body. The constant is in `LSLSystemAPI` (94.43, kilograms a metre: the fitted 0.94430 times Second Life's llGetMassMKS-per-llGetMass ratio of 100), and the answer goes through the
same `GetObjectMassKG` and `Kilograms2Lindograms` as every other mass: **`iwGetObjectMassMKS` of an avatar is the kilograms, Second Life's `llGetMassMKS` number, and `llGetObjectMass` is that through the unit boundary**, so a
change of the mass unit (the owner's open decision of the units amendment) moves the avatar with every prim and needs no edit here (today: 150.2 for the owner's own shape; after the change 1.5023). (2) **`llGetAgentSize` is not
changed** (it already answers the data). (3) **The physics character's own mass is not changed**: `JoltCharacter.Mass` is read by the physics layer alone, and `JoltPrimTests.Characters` pins it (about 10 kg, far from the script's
number). (4) **The child agent's 0.01 and the 0 of a key that is not an avatar** stay (the wiki's value for the first, measured for the second; neither measured for a child agent). An avatar with no appearance height
(none known) also answers 0.01. (5) **The seated lightness is not copied.** One sample, one cause unknown, and a rule built on it would be invented; Halcyon answers the standing law for a seated avatar, and the fixture
test records the difference (ratio 0.9531). A probe with the owner seated at two heights would show whether it is a pose factor (a multiple) or a fixed amount; recommended in the STATUS report, not needed to align the standing case.

**Not measured:** a flying, walking or crouching avatar (all the standing lines were standing: `st=-`; the brief read at the start only); the main grid; whether Second Life's server learns a new height only when the
appearance is saved (the three slider runs show it learns it after the viewer sends the appearance); a seated avatar except the one.

**Evidence.** `tests/Fixtures/sl-avatar-mass.txt` (the 16 lines of the four runs and the other avatars, the source in its header), `tests/Halcyon.Scripting.Tests/LslAvatarMassTests.cs` (the 11 standing avatars replayed by a script
asking `llGetObjectMass`, `iwGetObjectMassMKS` and `llGetAgentSize` of a region avatar of that height, in the unit `llGetMass` has, 13 cases red first: all 11, the seated one and the proportionality; the fit of the
constant from the fixture, the child agent and the keys that are nothing as before), `tests/Halcyon.Physics.Tests/JoltPrimTests.Characters.cs` (the character's own mass is the capsule's).
