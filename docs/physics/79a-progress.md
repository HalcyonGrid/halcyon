# Brief 79a progress (delete in the last commit)

Branch `brief79a`, from modernize/dotnet11. Update at every commit.

## Stages

1. Materials: DONE (the commit "79a stage 1")
2. Viewer physics panel and hollow prim mass: DONE (the commit "79a stage 2")
3. Spin limit and rolling resistance: DONE (the commit "79a stage 3")
4. Air model: not started
5. Sea: not started
6. Stored-data fixes and round trips: not started
7. Docs: not started

## Next step

Stage 4 (air model). When it removes Jolt damping for bodies under the model, change the damping arguments of `RollingDistance` in `JoltPrimTests.Rolling.cs` to 0 (the tests then expect the textbook distances: 12.86 m for the solid ball).

## Open findings and decisions

- Minimum density stays 1 until stage 4 tests a body of 0.1 under the air model (come back to `Material.MIN_DENSITY`, the LSL refusal in `llSetPhysicsMaterial` and the tests `ADensityOutsideTheRangeIsBroughtInsideItByThePhysicsLayer`, `ADensityOutsideTheRangeIsRefusedAndNothingChanges`).
- ADR item 2 says llSetPhysicsMaterial's friction "sets the dynamic value as today and the static one to the same". The code today sets static = friction and dynamic = friction / 1.75 (and llGetPhysicsMaterial reads the static one back). Left as it is (static f, dynamic f/1.75): no script-visible change and a realistic static/dynamic ratio. Owner to confirm.
- The avatar's row of the pair table (0.7 / 0.6 / 0.15) is in `Material.AVATAR_SHOES` and unused: `JoltCharacter.MATERIAL` is untouched (79b). The avatar's contact friction does change through the new combine rule (geometric mean, static by slip).
- Script-visible changes so far, for stage 7 (compat rows, upgrade note): preset densities and the pair table; friction combine rule (geometric mean) and static friction by slip (threshold 0.03 m/s, so a force that gives a slip speed above it in one step, about 0.2 m g at 15 ms, counts as sliding); restitution combine rule (geometric mean); llGetPhysicsMaterial of a preset prim reads the table's friction and density.
- Tests that pinned a Second Life number now use the fixture value as the record and Halcyon's real one as the expectation (JoltPrimTests.PhysicalUnits, LinksetMass, the Scripting fixtures give kit prims Second Life's home material through `GiveSecondLifeHomeMaterial`).

- Stage 2: a hollow prim's shape carries `MassVolume`, `MassCentre` and `MassInertia` (measured from the prim's own mesh on the meshing thread, `MeshingStage.SetMassVolume`, one extra mesh per distinct hollow hull shape, also for a shape received from a crossing; not serialized); `JoltPrim.AddMassPart` uses them, so a hollow ball has a shell's inertia (needed by the 5/3 rolling test of stage 3). Viewer block: values equal to the prim's own are no change (a preset stays a preset); a density outside 1 to 22587 or a non-finite value refuses the whole material change, the shape type still applies. `llApplyImpulse` cap removed. Script-visible for stage 7: the viewer panel sets density, friction and gravity; the physics-data query answers the real gravity multiplier; no impulse cap; a hollow prim's mass is its hollowed volume's.

## Test counts

Stage 1: Physics 829 (was 797), Scripting 5268 all pass, rest of `mise run test` unchanged and green.

Stage 2: Physics 843, Scripting 5280, all other projects as stage 1; all green.

Stage 3: Physics 852, Scripting 5280, Region 2400, Simulator 377, all other projects unchanged; all green.

- Stage 3 findings: MAX_ANGULAR_VELOCITY is 100. Rolling resistance: `Material.RollingResistance` (table by preset, terrain 0.05, custom material 0.005 = wood, not stored), pair = larger of the two; `PhysicsShape.IsRound` (a sphere primitive, or hulls whose points lie within 10% of one radius from the middle of their box: a cube is not round); the contact callback notes the contact carrying most weight (`JoltPrim.NoteRollingSupport`), `JoltPrim.ApplyRollingResistance` applies C_rr N r as an angular impulse for the next step (about the axes the body rolls on, never more than the spin). Solid ball on a flesh floor: 11.08 m with Jolt damping on (12.86 m textbook; test expects the closed form with damping). A hollow ball cannot be measured rolling: a hollowed sphere is a compound of hulls (24-gon facets), which lose more to their facets than to the resistance (with a single hull forced: 3.5 m against 14.9); its inertia (a shell's) is tested in stage 2 and the torque law with the solid ball. Findings, not fixed: the terrain's height field slows a ball too (a 0.2 m wood ball sent at 3 m/s on flat terrain lost about 1 m/s in the first second against 0.35 m/s from resistance): the ADR's "12.9 m on the terrain" is the formula, not what the terrain gives. Metal-on-metal 0.0012 is smaller than Jolt's damping at the speeds tested, so only the table is tested for it (stage 4 removes the damping).
- The SL fixture replays of a rotational impulse and torque (p-rimp-wz10-c05, p-tq-wz10-c05) expect Halcyon's limit (100) where Second Life capped at 62.8.
