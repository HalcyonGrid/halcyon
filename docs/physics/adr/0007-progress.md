# ADR physics/0007: progress of brief 79 part 1 (delete when the ADR is ready for the owner)

Resume file for the session that writes ADR physics/0007 (Proposed). Updated at every commit.

Branch: `brief79-part1`. Spike code: `tests/Halcyon.Physics.Tests/Spike79/`, every test `[Explicit]`, category `Spike79`.
Run one spike: `mise exec -- dotnet test tests/Halcyon.Physics.Tests --filter "FullyQualifiedName~Spike79.S1"` (results are printed to the test output; add `--logger "console;verbosity=detailed"`).

## Spikes

| | Done | One-line answer |
| --- | --- | --- |
| S1 push without the four fixes | yes | **Fails.** Jolt's own push and weight (70 kg, MaxStrength 480 N) bound nothing: 0.6 m balls of 1 g to 1 kg leave at 3 to 357 x v (Jolt's 500 m/s limit) spun at the 28 cap; a stepped-on 1 g/10 g ball is driven down at 500 m/s (weight = m g dt whatever the prim); a 10 kg box at 1.58 v; boxes above MaxStrength/(mu g) = 109 kg still move (125 kg 0.57 to 0.97 v, 300 kg 0.17 to 0.54 v); a free 2 kg board jumps 0.15 m at 10.5 m/s (the 50 kg platform holds). Needed instead: Halcyon's own push and weight with the real mass: the candidate (KickOrRideOnPrim's weight at 70 kg with the 1 m/s guard, Jolt's push off) holds the board to 0.9 mm and 0.06 m/s, the platform still, a stepped-on gram ball pinned (down at most 0.4 m/s); the shove's force limit should become foot grip mu m g |
| S2 spin limit | yes | **Up to 200 rad/s is stable for rolling and stacks, but needs 2 collision steps against tunnelling.** On a box floor a ball rolls at up to the limit with no slip and no loss (100 rad/s, r 0.05, 5 m/s: v and w kept); slip appears only where v/r is above the limit. Stacks are the same for every limit (no NaN). A 1 m rod spinning at the limit, 1 m/s into a 0.1 m wall, passes through with 1 collision step in 1 of 8 starts at 62.8 and at 100, 6 of 8 at 200, never at 28; with 2 steps never at any limit. Pre-existing, not the limit's: the height field slows a fast small ball (r 0.05 at 5 m/s: 23% lost and 0.96 m/s slip in 0.5 s; none on a box floor); a 20-box stack of 0.5 m stone jitters at 1 step (scene: 0.59 m/s, top shifts 0.64 m; bare world 1 step collapses, 2 steps 0.39 m/s, 4 steps 0.06 m/s). Cost of 2 steps: measured with S4's 1000 bodies |
| S3 static and dynamic friction per contact | no | |
| S4 air model | no | |
| S5 sea buoyancy | no | |
| S6 wind cost | no | |
| Halcyon before readings | no | |

## ADR sections written

None yet.

## Next step

S3 (static and dynamic friction). Notes for later spikes, from the API dump (`Spike79/ApiSurface.cs`):
- `MotionProperties` has no MaxAngularVelocity setter (only `BodyCreationSettings`): a spin-limit spike makes its own bodies.
- The binding exposes only the surface-plane `ApplyBuoyancyImpulse` (Body and BodyInterface; native `JPH_Body_ApplyBuoyancyImpulse` and
  `JPH_BodyInterface_ApplyBuoyancyImpulse`), not the total/submerged-volume overload. Reading j can still be met: pass
  buoyancy = rho_fluid x V_displacing / m (Jolt's fluid density is buoyancy x m / V_shape, and the force is that x V_submerged_of_shape x g).
- `CharacterVirtual.Mass` and `MaxStrength` are settable on a live controller; contact callbacks are multicast with a shared `ref` settings.
