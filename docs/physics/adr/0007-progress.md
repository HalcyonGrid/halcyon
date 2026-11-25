# ADR physics/0007: progress of brief 79 part 1 (delete when the ADR is ready for the owner)

Resume file for the session that writes ADR physics/0007 (Proposed). Updated at every commit.

Branch: `brief79-part1`. Spike code: `tests/Halcyon.Physics.Tests/Spike79/`, every test `[Explicit]`, category `Spike79`.
Run one spike: `mise exec -- dotnet test tests/Halcyon.Physics.Tests --filter "FullyQualifiedName~Spike79.S1"` (results are printed to the test output; add `--logger "console;verbosity=detailed"`).

## Spikes

| | Done | One-line answer |
| --- | --- | --- |
| S1 push without the four fixes | yes | **Fails.** Jolt's own push and weight (70 kg, MaxStrength 480 N) bound nothing: 0.6 m balls of 1 g to 1 kg leave at 3 to 357 x v (Jolt's 500 m/s limit) spun at the 28 cap; a stepped-on 1 g/10 g ball is driven down at 500 m/s (weight = m g dt whatever the prim); a 10 kg box at 1.58 v; boxes above MaxStrength/(mu g) = 109 kg still move (125 kg 0.57 to 0.97 v, 300 kg 0.17 to 0.54 v); a free 2 kg board jumps 0.15 m at 10.5 m/s (the 50 kg platform holds). Needed instead: Halcyon's own push and weight with the real mass: the candidate (KickOrRideOnPrim's weight at 70 kg with the 1 m/s guard, Jolt's push off) holds the board to 0.9 mm and 0.06 m/s, the platform still, a stepped-on gram ball pinned (down at most 0.4 m/s); the shove's force limit should become foot grip mu m g |
| S2 spin limit | no | |
| S3 static and dynamic friction per contact | no | |
| S4 air model | no | |
| S5 sea buoyancy | no | |
| S6 wind cost | no | |
| Halcyon before readings | no | |

## ADR sections written

None yet.

## Next step

S2 (spin limit). Notes for later spikes, from the API dump (`Spike79/ApiSurface.cs`):
- `MotionProperties` has no MaxAngularVelocity setter (only `BodyCreationSettings`): a spin-limit spike makes its own bodies.
- The binding exposes only the surface-plane `ApplyBuoyancyImpulse` (Body and BodyInterface; native `JPH_Body_ApplyBuoyancyImpulse` and
  `JPH_BodyInterface_ApplyBuoyancyImpulse`), not the total/submerged-volume overload. Reading j can still be met: pass
  buoyancy = rho_fluid x V_displacing / m (Jolt's fluid density is buoyancy x m / V_shape, and the force is that x V_submerged_of_shape x g).
- `CharacterVirtual.Mass` and `MaxStrength` are settable on a live controller; contact callbacks are multicast with a shared `ref` settings.
