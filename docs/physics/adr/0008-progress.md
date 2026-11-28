# ADR physics/0008: progress (deleted in the last commit of this branch)

Branch `brief79d-part1`, from `modernize/dotnet11` at `d6b24987`. Spikes are `[Explicit]` tests in `tests/Halcyon.Physics.Tests/Spike79d/` (category `Spike79d`); no production code changes.

Run one: `mise exec -- dotnet test tests/Halcyon.Physics.Tests --filter "FullyQualifiedName~Spike79d_D1" --logger "console;verbosity=detailed"`.

## Done

- Rig (`Spike79d/Rig.cs`): option (a) put on the production avatar from the test (a second contact subscriber, the impulse after each step), option (c) (Jolt's controller push), the three bodies. `f15a098d`.
- Spike code for D2 to D6 written (candidates put on the production avatar through its private fields between frames). Commit after this line.

## Next

- D1 runs and numbers; then D2 to D6; then the ADR.

## Open findings

- A contact callback must not call `JoltScene.ActorForBody`: it asks Jolt's locking body interface and deadlocks the step (the first D1 run hung). Part 2's callback resolves the prim as `ResolveSide` does (the body's own user data).
