# ADR physics/0008: progress (deleted in the last commit of this branch)

Branch `brief79d-part1`, from `modernize/dotnet11` at `d6b24987`. Spikes are `[Explicit]` tests in `tests/Halcyon.Physics.Tests/Spike79d/` (category `Spike79d`); no production code changes.

Run one: `mise exec -- dotnet test tests/Halcyon.Physics.Tests --filter "FullyQualifiedName~Spike79d_D1" --logger "console;verbosity=detailed"`.

## Done

- Rig (`Spike79d/Rig.cs`): option (a) put on the production avatar from the test (a second contact subscriber, the impulse after each step), option (c) (Jolt's controller push), the three bodies. `f15a098d`.
- Spike code for D2 to D6 written (candidates put on the production avatar through its private fields between frames). `27826050`.
- D1 standing hits measured (next commit). Option (a) with the avatar's speed taken from its own state (`_vForces + _vGravity + command`), not the reported velocity: single hits match (1 + e) m_p v / (m_p + m_a) to 0.2% (10 kg at 5 m/s on 70 kg: 0.795 for 0.796; 100 kg at 2: 1.498 for 1.499; light 10 kg at 5: 1.945 for 1.948; heavy 10 kg: 0.361 for 0.361), the prim's rebound likewise (-0.569 for -0.573), momentum 50.0 before and after. A 1000 kg box at 1 m/s (under Jolt's 1 m/s restitution threshold, e 0): 0.935 = 1000/1070, then carried 0.97 m. A 1 kg ball at 10 m/s: 0.163 (its approach slowed by the ground to about 9.6); held by the heavy avatar (12.7 N s within its grip over the step, 17.1). Today: the avatar never moves, every prim bounces as off a wall. Option (c): a 10 kg box at 5 m/s carries the 70 kg avatar 13.3 m at its own speed (an infinite-mass push), a 1 kg ball does nothing. Two variants that lost: the reported velocity (penetration recovery reads as the avatar's speed: a 1000 kg box at 1 m/s gave 1.64 and carried it 1.46 m) and an inner body moving with the avatar between moves (the avatar left behind or not moved: 0.000 m for 100 and 1000 kg boxes).

- D1 finished (next commit): no feedback holds (walking into 10, 32, 300 kg crates: no backward speed; without the rule -0.22, -0.58, -1.43 m/s). Presses: a frictionless 10 kg box pressed by 300 N holds the middle avatar, 600 N pushes it (light pushed at 300, heavy held to 1500); a 50 kg wooden box (its own friction 268 N static) held at 300 and 600 N, pushed at 1000 N (3.6 m/s^2 against (F - 219 - 412) / 120 = 3.07) and 1500 N (14.4 m/s at 2 s against 14.5). Needed: the press less the prim's own friction on the ground, and an additive correction of the prim (the solver's friction kept) capped at the avatar's speed. A box dropped on the head: the avatar not moved, the box off the head (as today). A walking avatar's push is cancelled by its key (DecayForces), a jumping one's rise by any touch in the air (SyncWithPhysics): both must change in Part 2.
- D2 done: flight off at 15.36 m/s with the whole vector kept follows the ballistic path with drag within 2 to 3 % (level 7.54 / 14.56 / 26.96 m at 0.5 / 1 / 2 s against 7.42 / 14.34 / 26.91), slides v^2 / (2 mu_k g) on landing (9.66 against 9.82); today every case loses the vector (0 m horizontal). Ledge: today a run let go at the edge lands 0.53 m out, the candidate 2.58 (2.46 ballistic). Stacks: A (five 600 kg wood boxes, 3 t) does not move at a walk, a run or flying, today or with the airborne shove; B (four 307 kg crates) loses its top two to a flying avatar with the airborne shove, nothing otherwise.
- D3 done: today a still avatar slides on every slope (0.26 m in 5 s at 10 degrees to 1.28 at 60, ground and wood alike); the candidate holds to 30 (terrain atan 0.648 = 32.9, wood 30.6) and slides above; the ground sit holds at 60. Walk-up-then-slide: yes at 40 to 60 (2.2 m back in 3 s). No ground loss counted while sliding (the crouch is not seen in the physics: owner to look).
- D4 done: today the pushed avatar moves at the walker's speed whatever the masses (light pushes heavy 1.98 m in 4 s). Grip against grip: no avatar pushes an equal one (check 18 fails); passive (mu_k) did not either in this run; heavy pushes light 4.82 m. To be resolved in the ADR (check 18).
- D5 done: the region lifts and lowers the avatar with each 0.3 m step within one physics step, never loses the ground, sends no vertical speed: the jitter is not in this design (viewer interpolation of placed steps and the update timing). Stop on item 9.
- D6 done: today a downward skim ends flight on every move (100 of 100) and, with the viewer's flag re-applied, launches the avatar 2 m/s up each time; the candidate (flight is the viewer's control alone) 0 and 0; the down-key landing works either way.

- D4 rerun with the character's zeroing of a slow own velocity (0.079 m/s) undone: the passive rule (stander resists with mu_k) keeps check 18 (middle pushes middle 2.79 m in 4 s at a walk, 5.07 running; light cannot push heavy; heavy pushes light 4.82; a ground-sitter is never moved); grip against grip still pushes no equal avatar.
- D7 (for "What a crossing needs"): today an avatar on a platform moving at 1 m/s lags 1.07 m (the one-second rule), and a new character made on it (a crossing) 1.02 m; riding from the first touch: 0.07 m (the settle); a new character seeded with the velocity as its own and riding at once: 0.07 m ahead (its own velocity on top of the ride until friction takes it): seed the velocity relative to the floor.

## Next

- Write ADR physics/0008 (Proposed), the README row, the pointer in 0005; STATUS entry; delete this file in the last commit.

## Open findings

- A contact callback must not call `JoltScene.ActorForBody`: it asks Jolt's locking body interface and deadlocks the step (the first D1 run hung). Part 2's callback resolves the prim as `ResolveSide` does (the body's own user data).
