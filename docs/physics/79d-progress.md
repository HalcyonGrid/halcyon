# Brief 79d part 2: progress (deleted in the last commit)

Branch `brief79d`, from `modernize/dotnet11` at d881bc44. Design: ADR physics/0008 (accepted 2026-11-28). The elevator (item 9) is out of 10.0.

## Done

- Stage 1, prims push the avatar (items 1 and 2): commit: see `git log` (the stage 1 commit). The rule is `JoltCharacter.ReceivePrimHit`, called after the step from `JoltScene.ApplyAvatarHits`, fed by `NoteAvatarHit` in the contact callbacks. Tests `JoltPrimTests.AvatarIsHit.cs`.

- Stage 2, momentum in the air and the airborne shove (items 3 and 4): `JoltCharacter.CarryMomentumIntoTheAir` (flight off, off a ledge, a jump, a key held in the air), `TakeTheKeysWalkOffTheCarriedVelocity` on landing, the shove's momentum limit in `KickOrRideOnPrim`. Tests `JoltPrimTests.AvatarMomentum.cs`.
- Stage 3, slopes, the ground sit and riding from the first touch (items 5 and 6, "Riding"): `JoltCharacter.HoldOrSlideOnSlope`, `GroundSitHeld` (set by `ScenePresence.SetSittingGround`), the one-second rule gone from `CharacterRideOnBehavior`. Tests `JoltPrimTests.AvatarOnSlopes.cs`. `JoltPrimTests.RealAvatar`'s riding test: the upper bound on how far ahead of the platform the avatar may be is 0.25 m (was 0.1: the avatar now rides from its first touch).
- Stage 4, avatar on avatar by mass (item 7): `JoltCharacter.ShovedBy` replaces `_pushedBy`. Check 18 holds (2.79 m in 4 s at a walk). Tests `JoltPrimTests.AvatarsPushAvatars.cs`.
- Stage 5, flying ends on a landing (item 8): the character's `_flying = false` on a touch below is gone (`JoltCharacter.SyncWithPhysics`); the region's own landing rule (down held and on the ground: `StopFlying`) is unchanged. Tests `JoltPrimTests.FlyingAndLanding.cs`.

## Next

- Stage 6: none (the elevator is out).
- Stage 7: docs (physics-validation checks from 63, check 20 rewritten, compatibility rows from 109, upgrading.md, release notes, the seed's lighter box stack measured, the owner card), delete the Spike79d tests that the production code replaces, delete this file.

## Findings so far

- `OnSteepGround` counted as standing, so a prim that hit a jumping avatar's foot hemisphere cut the jump (0.50 to 0.44 m, depending on the frame the hit lands in): steep ground now counts as standing only when the avatar is not rising.
- The spike's "50 kg wood box holds at 600 N" depended on the 0.079 m/s zeroing (now removed): with a 1 cm run-up the box reaches the avatar at 0.2 m/s and moves it; the test puts the box in contact.
- The tests share one fixture instance, so `m_frame` carries over: results can depend on the frame parity a hit lands in (avatars move on even frames).
- A key down on landing would double the speed (own velocity carried plus the walk): the landing takes the key's walk off the carried velocity.
- The spike's stack-of-crates result (a flying avatar topples the top crates only with the airborne shove) did not reproduce on the production code (the touch ended flight, and the avatar's placement moves the crates); the airborne shove has its own test (a 300 kg crate).
