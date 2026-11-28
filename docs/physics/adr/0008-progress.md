# ADR physics/0008: progress (deleted in the last commit of this branch)

Branch `brief79d-part1`, from `modernize/dotnet11` at `d6b24987`. Spikes are `[Explicit]` tests in `tests/Halcyon.Physics.Tests/Spike79d/` (category `Spike79d`); no production code changes.

Run one: `mise exec -- dotnet test tests/Halcyon.Physics.Tests --filter "FullyQualifiedName~Spike79d_D1" --logger "console;verbosity=detailed"`.

## Done

- Rig (`Spike79d/Rig.cs`): option (a) put on the production avatar from the test (a second contact subscriber, the impulse after each step), option (c) (Jolt's controller push), the three bodies. `f15a098d`.
- Spike code for D2 to D6 written (candidates put on the production avatar through its private fields between frames). `27826050`.
- D1 standing hits measured (next commit). Option (a) with the avatar's speed taken from its own state (`_vForces + _vGravity + command`), not the reported velocity: single hits match (1 + e) m_p v / (m_p + m_a) to 0.2% (10 kg at 5 m/s on 70 kg: 0.795 for 0.796; 100 kg at 2: 1.498 for 1.499; light 10 kg at 5: 1.945 for 1.948; heavy 10 kg: 0.361 for 0.361), the prim's rebound likewise (-0.569 for -0.573), momentum 50.0 before and after. A 1000 kg box at 1 m/s (under Jolt's 1 m/s restitution threshold, e 0): 0.935 = 1000/1070, then carried 0.97 m. A 1 kg ball at 10 m/s: 0.163 (its approach slowed by the ground to about 9.6); held by the heavy avatar (12.7 N s within its grip over the step, 17.1). Today: the avatar never moves, every prim bounces as off a wall. Option (c): a 10 kg box at 5 m/s carries the 70 kg avatar 13.3 m at its own speed (an infinite-mass push), a 1 kg ball does nothing. Two variants that lost: the reported velocity (penetration recovery reads as the avatar's speed: a 1000 kg box at 1 m/s gave 1.64 and carried it 1.46 m) and an inner body moving with the avatar between moves (the avatar left behind or not moved: 0.000 m for 100 and 1000 kg boxes).

## Next

- D1 walking, jumping, no-feedback, press and head-drop runs; D2 to D6 runs; then the ADR.

## Open findings

- A contact callback must not call `JoltScene.ActorForBody`: it asks Jolt's locking body interface and deadlocks the step (the first D1 run hung). Part 2's callback resolves the prim as `ResolveSide` does (the body's own user data).
