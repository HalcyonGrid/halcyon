# Brief 79a progress (delete in the last commit)

Branch `brief79a`, from modernize/dotnet11. Update at every commit.

## Stages

1. Materials: DONE (the commit "79a stage 1")
2. Viewer physics panel and hollow prim mass: DONE (the commit "79a stage 2")
3. Spin limit and rolling resistance: DONE (the commit "79a stage 3")
4. Air model: DONE (the commit "79a stage 4")
5. Sea: not started
6. Stored-data fixes and round trips: not started
7. Docs: not started

## Next step

Stage 5 (the sea). Reuse: `JoltPrim.DisplacedVolume` (the volume that has mass), `ApplyAir` (the face loop: wet faces take seawater's density and the water's velocity), `UsesPhysicalBuoyancy`, `JoltScene.AirVelocityAt` (the zero input of the wind; the sea takes `RegionWaterCurrents`), `Body.ApplyBuoyancyImpulse` under a body write lock (S5). The air buoyancy factor must be off for a body under the sea surface (the sea's buoyancy replaces it).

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

Stage 4: Physics 887 (new: AirModelTests, JoltPrimTests.Air, Rolling), full run in the stage commit message of the report.

- Stage 4 findings: `Atmosphere` (ISA), `AirFaceBuilder` (own incremental convex hull, coplanar triangles merged at 2 degrees, then nearest normals within 70 degrees until the budget; at most 48 faces a body, a part's share of the budget by its faces, the smallest dropped past it), `PhysicsShape.AirFaces`, `JoltPrim.air.cs` (`ApplyAir`: Cp 1.17, Cf 0.005, Magnus for a round single-shape body, the two solver guards, air buoyancy as the gravity factor changed only past 0.001; damping 0 under the model through the body's motion properties, restored for vehicles). Vehicles (`IsVehicle`: any type but none) keep damping, factor 1 and the old rules; a scripted buoyancy (nonzero) keeps the old DG rule and gets no physical buoyancy, drag still acts. Measured: cube of 20 kg/m3 falls at 16.0 m/s (handbook with buoyancy 17.1: -6.3%); a 0.5 m ball of density 50 at 21.6 m/s (handbook 23.8: -9.0%, 48 faces); a wood sheet falls flat at 9.1 m/s (+-12%); a tilted sheet glides 21 m while falling 53 m; spun ball 1.95 m sideways at 30 rad/s (S4: 1.99); an arrow turns point-first (from 30 degrees to about 10 on average from 0.3 s, best 2.9; it weathercocks 3 to 17, S4 had 2 to 8: this arrow is heavier at the point; the test pins the mean); a body of density 0.1 is finite and stable (terminal 3.9 m/s), so `Material.MIN_DENSITY` is 0.1 now. Cost: the model costs 1.8 us a box (6 faces) a step measured by a timer round it, 1.8 ms a step for 1000 bodies against the ADR's 1.7 us (S4) and 0.8 ms (S6, the sleep rule: 79c); a whole step of 1000 falling boxes is 4 ms.
- Tests changed by the model, not by a fault: the 20-box torus edge case `torus hole 0.01, 0.01 hollow 0.99` (a hoop of grams) now glides up to 12 m where it fell within 3 m (`JoltPrimTests.ObjectLimits`); `AnImpulseMovesAPrimTheExpectedDistance` expects the drag, not Jolt's damping; the avatar push test (`NothingASwiftAvatarPushesIsGivenMoreThanOnePointFiveTimesItsSpeed`) builds balls lighter than the air (a gram at 0.6 m across is 0.009 kg/m3 and would float up at 140 g) with a scripted buoyancy of 1e-6 so that it still tests the push; the rolling tests expect the textbook distances now (damping 0).
- Known approximations recorded: internal faces between the hulls of a decomposed concave shape feel the air as well (an interior face pair counts once on the windward side); a ball touching the ground feels Magnus lift (a 1 g ball at 100 rad/s lifts at several g); the air is still (`AirVelocityAt` is zero until 79c).
