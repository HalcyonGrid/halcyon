# Brief 79b progress (resume file; deleted in the last commit)

Worker: Sonnet, branch `brief79b` (worktree of modernize/dotnet11 at 8ff601d5). Design: ADR physics/0007 items 7, 8, 9 (and the avatar paragraph of item 3).

## Stages

| Stage | State | Commit |
| --- | --- | --- |
| 1 avatar mass from the sliders | done, full unit run green | c74f103c |
| 2 push and weight | done (weight guard 0.5, see below), full unit run green (Physics 1020, Scripting 5286, Region 2404, Simulator 377, 28 assemblies) | see git log |
| 3 avatar in the air model | done: drag while falling, terminal 58.5 m/s at 70 kg and 1.56 m, clamp removed; full unit run green (28 assemblies) | see git log |
| 4 gait, jump, step-up | tests written (AvatarGaitTests, JoltPrimTests.AvatarGait, AvatarGaitPresenceTests), production not started | |
| 5 docs and owner cards | not started | |

## Stage 2 decisions (controller, 2026-11-25)

- Weight guard: the experiment confirmed the cause. A 2 kg board and a gram ball under a 70 kg avatar, guard x pair restitution: at restitution 0 every guard holds (0.5 to 1.1); with any restitution the board holds only well below 1 m/s (0.5 holds for 0.1 and 0.5; 0.9 holds at 0.1, sinks at 0.5; 1.0 and above sink, 1.1 by metres). Numbers are in the ADR amendment of 2026-11-25 (end of docs/physics/adr/0007-realistic-physics.md). `WEIGHT_MAX_SPEED_CHANGE` is 0.5 m/s, a solver guard tied to Jolt's 1 m/s restitution threshold. The sweep test itself is not kept (it needed a mutable constant).
- Shove limit: mu_s = `Material.AVATAR_SHOES.StaticFriction` (0.7, the ADR's 465 N figure), not the pair with the terrain; said in a code comment. Ground decay of a pushed avatar: steady mu_k g (0.6 x 9.8 = 5.9 m/s^2); in the air nothing until stage 3.
- `JoltCharacter.MATERIAL` is `Material.AVATAR_SHOES`. Tests changed for the real push: a 32 kg crate (not 130 kg of wood, which a 47 kg avatar cannot push at mu 0.55), spin thresholds of the off-centre shove 0.03 (was 0.2: the grip limits the impulse). Pile placement tests run at wood and stone.

## Jump: measured before-numbers (record them in docs/physics-validation.md and docs/upgrading.md, not the ADR)

Today's code (`Spike79_Before_WalkJumpStep`, the simulator's target held for one move / 0.25 s): target 8.4 m/s gives a peak of 0.01 / 0.16 m; 11.52 m/s gives 0.02 / 0.36 m (v^2/2g would be 3.6 and 6.8 m). The jump is a vertical target velocity held while the viewer repeats the key. Step-up before: 0.2 to 0.5 m steps all climbed.

## Stage 3 plan

Avatar faces = `AirFaceBuilder.BoxFaces` of (0.225, 0.3, height/2) rotated by the avatar's yaw; drag from `_vGravity + _vForces` relative to `_scene.AirVelocityAt` (zero until 79c), density `Atmosphere.AirDensity(z - water height)`, Cp 1.17 / Cf 0.005, applied while `!_flying && !_collidingGround`; solver guard dv <= relative speed; `TERMINAL_VELOCITY_GRAVITY` removed. Terminal speed about 58 m/s for 70 kg (S4).

## Stage 4 plan

`AvatarBody`: hip height L = 0.6076 + 0.4124 p25 + 0.3836 p125 (table test from avatar_skeleton.xml and the bone scales of ids 33 and 692 in avatar_lad.xml), walk = sqrt(0.25 g L), run 2x (in `JoltCharacter`), fly 15.36 m/s constant, jump take-off sqrt(2 g 0.5 L) as a `JoltCharacter.Jump` impulse into `_vForces.Z`, step-up 0.33 L (`WalkStairsStepUp`; the step-down for sticking to the floor stays 0.45); `ScenePresence.AddNewMovement` takes the speeds from the appearance and the jump key test `direc.Z > 2.0` becomes a direction fraction (0.52); bots' `SpeedModifier` multiplies as before; a non-flying avatar's target has no vertical part.

## Stage 5

Docs: `docs/physics-validation.md`, `docs/upgrading.md`, `docs/compatibility.md` (next free row numbers; the controller renumbers), `OWNER-RUNBOOK.md` card 27 and a new gait card; STATUS entries; delete this file in the last commit.
