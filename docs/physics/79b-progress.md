# Brief 79b progress (resume file; deleted in the last commit)

Worker: Sonnet, branch `brief79b` (worktree of modernize/dotnet11 at 8ff601d5). Design: ADR physics/0007 items 7, 8, 9 (and the avatar paragraph of item 3).

## Stages

| Stage | State | Commit |
| --- | --- | --- |
| 1 avatar mass from the sliders | done, full unit run green (Physics 929, Scripting 5286, Region 2404) | c74f103c |
| 2 push and weight | **STOPPED for the controller**: the weight guard fails at the real mass (below). Tests written red (JoltPrimTests.RealAvatar.cs, committed as WIP); production code for stage 2 not started | WIP commit |
| 3 avatar in the air model | not started | |
| 4 gait, jump, step-up | not started | |
| 5 docs and owner cards | not started | |

## STOP: the weight guard does not hold the 2 kg board at the real mass (ADR item 9, S1)

S1's candidate (Halcyon's own weight at 70 kg, `WEIGHT_MAX_SPEED_CHANGE` 1 m/s a move, Jolt's push off) is said to hold a 2 kg board to 0.9 mm and 0.06 m/s. On this base (79a merged) it does not:
- `Spike79_S1_CandidateHalcyonsWeightAtTheRealMass` (existing, explicit, run as it is): 2 kg board standing: pressed 35 mm, peak speed 1.0 m/s; walking over it: the board falls 6 m (through the terrain). 50 and 1000 kg boards hold.
- My test `ARealAvatarStandsOnAFreeBoardWithoutMovingIt` (70 kg avatar, 1.4 x 1.4 x 0.02 m board of 2 kg, wood friction): board restitution 0.1: sinks 0.21 m; restitution 0.5 (wood's): sinks 1.38 m. Restitution 0: holds. The terrain's restitution is 0.3 since 79a.
- A gram ball stepped on is driven down at up to 1.43 m/s (S1: at most 0.4).
- **With `WEIGHT_MAX_SPEED_CHANGE` at 0.5 instead of 1.0 every one of these holds** (2 kg board at restitution 0.1 and 0.5, standing and walking; 50 and 1000 kg boards; rides of a 1000 kg and a 50 kg platform; the stepped-on gram ball; light balls and boxes pushed no faster than the avatar). Likely cause (not confirmed): the guard's 1 m/s a move is exactly Jolt's default threshold below which restitution is not applied.
- The ADR says the guard is "kept" at 1 m/s and the brief says not to improve a value, and to stop when the weight guard fails. Owner/controller to decide: keep 1.0 and find another cause, or set the guard to 0.5 (a solver guard; one constant, and a one-line ADR amendment).

## Rest of stage 2 (not started in production; decisions taken)

- `PUSH_FORCE_PER_SPEED` removed: the shove impulse is min(m_prim x (v - v_already), mu_s m g dt), mu_s = `Material.AVATAR_SHOES.StaticFriction` (0.7; the ADR's own number 0.7 x 67.8 x 9.8 = 465 N uses the avatar's own coefficient, not the pair with the terrain, which would be 0.648).
- `JoltCharacter.MATERIAL` becomes `Material.AVATAR_SHOES`. The ground decay of `_vForces` (2/s on the ground, 1/s in the air) becomes a steady mu_k g (AVATAR_SHOES.DynamicFriction 0.6 x 9.8 = 5.9 m/s^2) on the ground; in the air nothing until stage 3 (the drag).
- `TERMINAL_VELOCITY_GRAVITY`: stage 3. `CHARACTER_DENSITY`: gone in stage 1.
- Tests red today (9 at guard 0.5, 19 at guard 1.0): TheAvatarsMaterialIsTheShoesRow..., TheShoveIsLimitedByTheFootsGrip..., ABoxTooHeavyForTheGripStaysPut (125 and 300 kg move at walking speed under the old 500 N per m/s), APushedAvatarSlowsOnTheGroundByTheFootsFriction; plus the weight ones above at guard 1.0.
- Still to do in stage 2: the `.PlacementIntoAPile.cs` test at wood and at stone density (it uses `Material.WOOD` only, 600 kg/m3; add stone 2700); the placement guards are kept.

## Findings so far (for the report)

- avatar_lad.xml has 254 parameters of groups 0 and 3 but one id (664) twice: the message is the 253 distinct ids in id order; the ADR's positions are right.
- Stage 1 code: `src/Halcyon.Framework/AvatarBody.cs` (table, height, index, mass), `AvatarAppearance.Mass`, `ScenePresence.AvatarMass` / `ApplyBodyToPhysics`, `JoltCharacter.Mass` settable and a mass argument through `JoltScene.AddAvatar`, `SceneObjectGroup.GetAvatarMass` and `LSLSystemAPI.GetObjectMassKG` use `AvatarMass` (an attachment of an avatar with no physics body now answers the mass too, where it answered 0).
- Stage 1 tests: `AvatarBodyTests` (table rebuilt from avatar_lad.xml, example table), `AvatarBodyPhysicsTests` (Region), `LslAvatarMassTests` (rewritten; Second Life's 94.43 law kept as a record test on the fixture).
- The ADR's example table reproduces (22.7, 67.8, 166.3 kg; 43.9, 55.7, 61.4, 81.9, 109.1 at the middle index).
- Jump before (Spike79_Before_WalkJumpStep, today's code, target held for one move / 0.25 s): target 8.4 m/s gives a peak of 0.01 / 0.16 m, 11.52 m/s gives 0.02 / 0.36 m (v^2/2g would be 3.6 and 6.8 m): the ADR's "several metres" is not what the code does; the height depends on how long the target is repeated. Step-up before: 0.2 to 0.5 m steps all climbed.
- Stage 4 plan: the simulator's walk target is `0.03 x 128 x SpeedModifier` in `ScenePresence.AddNewMovement` (fly x4, run x2 in `JoltCharacter`); the jump is a Z target held while the key repeats, so a ballistic jump needs a `JoltCharacter.Jump(speed)` impulse into `_vForces.Z`; the jump key test `direc.Z > 2.0` (of 3.84) must become a direction fraction (0.52) because the walk speed falls below 2; the step-up is `STEP_OFFSET` 0.45 (static, both `WalkStairsStepUp` and `StickToFloorStepDown`).

## Next

Controller decides the guard (0.5 or another cause). Then: stage 2 production code, run the whole unit suite, commit; stages 3 to 5.
