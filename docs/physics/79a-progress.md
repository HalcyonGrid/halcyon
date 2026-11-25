# Brief 79a progress (delete in the last commit)

Branch `brief79a`, from modernize/dotnet11. Update at every commit.

## Stages

1. Materials: DONE (the commit "79a stage 1")
2. Viewer physics panel and hollow prim mass: not started
3. Spin limit and rolling resistance: not started
4. Air model: not started
5. Sea: not started
6. Stored-data fixes and round trips: not started
7. Docs: not started

## Next step

Stage 2.

## Open findings and decisions

- Minimum density stays 1 until stage 4 tests a body of 0.1 under the air model (come back to `Material.MIN_DENSITY`, the LSL refusal in `llSetPhysicsMaterial` and the tests `ADensityOutsideTheRangeIsBroughtInsideItByThePhysicsLayer`, `ADensityOutsideTheRangeIsRefusedAndNothingChanges`).
- ADR item 2 says llSetPhysicsMaterial's friction "sets the dynamic value as today and the static one to the same". The code today sets static = friction and dynamic = friction / 1.75 (and llGetPhysicsMaterial reads the static one back). Left as it is (static f, dynamic f/1.75): no script-visible change and a realistic static/dynamic ratio. Owner to confirm.
- The avatar's row of the pair table (0.7 / 0.6 / 0.15) is in `Material.AVATAR_SHOES` and unused: `JoltCharacter.MATERIAL` is untouched (79b). The avatar's contact friction does change through the new combine rule (geometric mean, static by slip).
- Script-visible changes so far, for stage 7 (compat rows, upgrade note): preset densities and the pair table; friction combine rule (geometric mean) and static friction by slip (threshold 0.03 m/s, so a force that gives a slip speed above it in one step, about 0.2 m g at 15 ms, counts as sliding); restitution combine rule (geometric mean); llGetPhysicsMaterial of a preset prim reads the table's friction and density.
- Tests that pinned a Second Life number now use the fixture value as the record and Halcyon's real one as the expectation (JoltPrimTests.PhysicalUnits, LinksetMass, the Scripting fixtures give kit prims Second Life's home material through `GiveSecondLifeHomeMaterial`).

## Test counts

Stage 1: Physics 829 (was 797), Scripting 5268 all pass, rest of `mise run test` unchanged and green.
