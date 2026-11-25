# Brief 79b progress (resume file; deleted in the last commit)

Worker: Sonnet, branch `brief79b` (worktree of modernize/dotnet11 at 8ff601d5). Design: ADR physics/0007 items 7, 8, 9 (and the avatar paragraph of item 3).

## Stages

| Stage | State | Commit |
| --- | --- | --- |
| 1 avatar mass from the sliders | done, full unit run green (Physics 929, Scripting 5286, Region 2404) | see git log |
| 2 push and weight | not started | |
| 3 avatar in the air model | not started | |
| 4 gait, jump, step-up | not started | |
| 5 docs and owner cards | not started | |

## Findings and decisions so far

- avatar_lad.xml has 254 parameters of groups 0 and 3 but one id (664) twice: the message is the 253 distinct ids in id order; the ADR's positions are right.
- Stage 1 code: `src/Halcyon.Framework/AvatarBody.cs` (table, height, index, mass), `AvatarAppearance.Mass`, `ScenePresence.AvatarMass` / `ApplyBodyToPhysics`, `JoltCharacter.Mass` settable and a mass argument through `JoltScene.AddAvatar`, `SceneObjectGroup.GetAvatarMass` and `LSLSystemAPI.GetObjectMassKG` use `AvatarMass` (an attachment of an avatar with no physics body now answers the mass too, where it answered 0).
- Stage 1 tests: `tests/Halcyon.Physics.Tests/AvatarBodyTests.cs` (table rebuilt from avatar_lad.xml, example table), `tests/Halcyon.Region.Tests/AvatarBodyPhysicsTests.cs`, `tests/Halcyon.Scripting.Tests/LslAvatarMassTests.cs` (rewritten; Second Life's 94.43 law kept as a record test on the fixture).
- Jump before (Spike79_Before_WalkJumpStep, today's code, held for a move / 0.25 s): target 8.4 m/s gives a peak of 0.01 / 0.16 m, 11.52 m/s gives 0.02 / 0.36 m (v^2/2g would be 3.6 and 6.8 m): the ADR's "several metres" is not what the code does; the height depends on how long the target is repeated. Step-up before: 0.2 to 0.5 m steps all climbed.

## Next

Stage 2: tests written (tests/Halcyon.Physics.Tests/JoltPrimTests.RealAvatar.cs, untracked until the stage commit), then JoltCharacter push/weight/decay/MATERIAL.
