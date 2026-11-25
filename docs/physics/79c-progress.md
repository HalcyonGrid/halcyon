# Brief 79c progress (wind): resume file, deleted in the last commit

Branch `brief79c`, from `modernize/dotnet11` at `8ff601d5`. One commit per stage; update this file at every commit.

## Stages

| Stage | State | Commit |
| --- | --- | --- |
| 1 names proposed | done | see `git log` |
| 2 every wind plugin feeds the physics; default wind; currents' strength a setting | done | see `git log` |
| 3 sleep rule, load cadence, gauge | done | see `git log` |
| 4 per-object controls (members 32 to 37), hal functions, round-trip test | done | see `git log` |
| 5 operator controls: route, CLI, openapi | done | see `git log` |
| 6 guards and docs for the hal rule; iw deprecated in the script docs | done | see `git log` |
| 7 docs, owner card 32 | open | |

## Stage 1: the proposed names (for the owner; renaming is cheap before merge)

Style: Second Life's `llSet*` / `llGet*` pairs, `hal` prefix, an upper-case letter after it, no `iw` original, no alias (phlox ADR 0010, amendment). Every control is the **object's** (a call from
any prim of the linkset sets the root's body, as `llSetBuoyancy` does) and is stored in a new `PhysicsProperties` member; an absent member means the default.

| Control (ADR physics/0007 item 6) | Setter | Getter | Argument, default, range | Stored |
| --- | --- | --- | --- | --- |
| feels the wind (off: out of the whole air model: no wind, drag, lift or air buoyancy, Jolt's damping kept) | `halSetFeelsWind(integer feels)` | `integer halGetFeelsWind()` | TRUE (default) or FALSE | member 32 |
| air pressure coefficient (a multiple of Cp) | `halSetAirPressureCoefficient(float multiple)` | `float halGetAirPressureCoefficient()` | 1.0 default, 0.0 to 100.0, `HAL_DEFAULT` returns it to 1.0 | member 33 |
| air skin friction (a multiple of Cf) | `halSetAirSkinFriction(float multiple)` | `float halGetAirSkinFriction()` | 1.0 default, 0.0 to 100.0, `HAL_DEFAULT` returns it to 1.0 | member 34 |
| Magnus (on or off; a body that is not round has none whatever this says) | `halSetMagnus(integer on)` | `integer halGetMagnus()` | TRUE (default) or FALSE | member 35 |
| water drag (a multiple of both the sea's drags) | `halSetWaterDrag(float multiple)` | `float halGetWaterDrag()` | 1.0 default, 0.0 to 100.0, `HAL_DEFAULT` returns it to 1.0 | member 36 |
| static friction apart from the dynamic one | `halSetStaticFriction(float friction)` | `float halGetStaticFriction()` | the material's own by default (`llSetPhysicsMaterial` sets both); same range as the friction of `llSetPhysicsMaterial` | the existing `Material.StaticFriction` (no new member) |
| rolling resistance C_rr | `halSetRollingResistance(float coefficient)` | `float halGetRollingResistance()` | the pair's by default; 0.0 to 1.0; `HAL_DEFAULT` returns it to the pair's; the getter answers `HAL_DEFAULT` while none is set | member 37 |

Constant (one): `HAL_DEFAULT` = -1.0 (float): "the default", passed to a float control to give up an override.

Notes for the owner:
- `halSetFeelsWind(FALSE)` is the ADR's "feels the wind off"; the name says wind but the switch also takes the body out of drag and lift (the whole air model). An alternative is `halSetAirModel` / `halGetAirModel`.
- Making a preset material's static friction differ from its dynamic one turns the object's material into a custom one, as `llSetPhysicsMaterial` does today (a preset resolves to the code's table at every load, which would undo the value).
- Nothing reads the wind: `llWind` keeps its one name.

## Findings and open points

- Stage 2: `JoltScene.AirVelocityAt` reads the ground field up to water + the cell's top + its range (at least 15 m), the field aloft above (a point under the water reads the ground field; the sea's own flow is the currents). `CellField` is the one bilinear reading, shared with `Fluid`. `PhysicsWindFeed` (Region) is what the two single-field plugins send (aloft = ground, a zero currents array, zero ranges and tops: a vehicle that reacts to wind needs all three arrays, so **vehicles under ConfigurableWind/SimpleRandomWind now get that plugin's wind, they got none before**). `JoltScene.WindVelocityAt` is a public read for tests and region checks (not a script function).
- Zephyr defaults: avg_strength 1.5, var_strength 0.4 (measured 1.03 to 1.97 m/s over the cycle); currents are `avg_water_strength` 0.2 + `var_water_strength` 0.2 (settings; was fixed 1 and 2). ConfigurableWind's own defaults (5 / 5, up to 11.7 m/s) are **unchanged** and now reach the physics: owner to decide whether they come down too.
- Shell note: a command that mixes a heredoc and git is refused as too complex in this worktree; use separate calls.

- Stage 3: the existing code returned early for a body asleep for two steps, so the air never touched a sleeping body and a gale could not wake one: the rule is the wake check (`WakeIfTheWindPushesHarderThanWhatHolds`, push 1/2 rho Cp A_max w^2 against mu m g with the pair against the terrain, C_rr for a round body, a body in the sea against the current with its weight less the sea's push; again after 2 s or when the wind at the body moved 0.25 m/s since the last look). `AirCadence` (1, 2, 4, 8; mean of ~1 s of simulate times: over 15 ms doubles, under 7.5 ms halves). **A new meter `Halcyon.Physics`** (`PhysicsMetrics`, gauge `halcyon.physics.air.interval`, attribute `halcyon.region.id`): there was no physics metrics class; added to `MetricsExport.HalcyonMeterNames`, `MetricsGuardTests.MetricsClasses` and the `docs/metrics.md` catalog.
- Stage 3 measurements (Physics.Tests, this machine): 1250 bodies at 2 m/s: 0.83 ms a whole step with the rule against 7.81 ms with the wind keeping every body awake; 0.50 ms still. Gale of 20 m/s: light boxes moved 5.7 m on average, wooden 0.04 m, balloons 128 m (S6: 5.9, stayed, 114). 1000 falling boxes, the whole step at intervals 1, 2, 4, 8: 5.93, 4.39, 3.94, 3.63 ms (the air's share about 2.3 ms at 1 and 0.3 at 8, so halving costs at most 1.5 ms, well inside the 7.5 ms margin of the cadence's hysteresis). Drift at 8 against 1: balloon +0.5%, sheet +13% (S6: 2.7%, 13%).
- A body in the sea always runs at interval 1.

- Stage 4: members 32 to 37 are nullable (`bool?`/`float?`: absent = default; `FeelsWind` and `Magnus` store only `false`). Table indexes 578 to 591 (14 functions), `HAL_DEFAULT` in `DefaultConstants` only (the `IW_`/`HAL_` constants are not in `LSL_Constants`). **Decision to confirm (the ADR is silent):** `halSetFeelsWind(FALSE)` takes the body out of the *air* (wind, drag, lift, air buoyancy, Magnus) and keeps Jolt's damping, but **not out of the sea**: it still floats and feels the currents (water drag is its own control); only vehicles are out of the sea. The sleep rule uses the control's Cp multiple. `halSetStaticFriction` acts on the calling prim as `llSetPhysicsMaterial` does; the other controls on the root body as `llSetBuoyancy` does; a phantom prim keeps nothing and its getters answer the defaults. Round-trip test: eight objects now (opted-out sheet and a sheet with all six controls, in a 12 m/s gale; the objects of those two kinds stand 6 m apart so the gale does not carry them out of the region); a scene test seam `JoltScene.PinAirInterval` pins the cadence there. Full `mise run test` green after this stage (Physics 948, Scripting 5293, Region 2407, Simulator 377, Phlox 918, Framework 2321).

- Stage 5: `GET`/`PUT /v1/running-regions/{id}/wind` (`SimulatorWindRoutes`; read `diagnostics:read`, set `regions:control`; the eight Zephyr settings with ranges; not stored; 400 for a setting the active model lacks, refusing the whole request; new error code `wind_disabled` 409 when the module is off), `IWindModule.WindParamNames`, CLI `running-region wind-show` / `wind`, docs/admin-api.md, admin-cli.md, admin-operations.md. The route count guard in `SimulatorOperationRoutesTests` went 49 to 51. There is no `docs/openapi.json` file in the repo (it is served at `/v1/openapi.json`; the CLI table test holds the routes to it), so nothing to regenerate. Applies at the model's next update (no forced refresh).

- Stage 6: `HalAliases` (Phlox tests) split into the four rules of the amendment (branch names are aliases; no iw name outside the fixed list `IwNamesOfTheAmendment`, 81 and 85; hal-only names start hal+capital or HAL_ and compile; none is an alias of an iw name); `ScriptRunHarness` logs hal calls; the syntax-file test takes hal-only names. Deprecation text is in `docs/lsl-coverage.md` (new section) and `docs/script-editor-syntax.md`; the editor's `deprecated` flag is deliberately not set (it would be a notice in the viewer). `lsl-coverage.md` links to an `upgrading.md` heading stage 7 must create: "Realistic physics: the wind and the controls (handoff brief 79c)".

## Next step

Stage 7: docs (upgrading.md with that exact heading, physics-validation.md, compatibility.md rows, configuration docs done in stage 2, ADR 0007 amendment, owner card 32), full test run, delete this file in the last commit, final STATUS entry.
