# Brief 79c progress (wind): resume file, deleted in the last commit

Branch `brief79c`, from `modernize/dotnet11` at `8ff601d5`. One commit per stage; update this file at every commit.

## Stages

| Stage | State | Commit |
| --- | --- | --- |
| 1 names proposed | done | see `git log` |
| 2 every wind plugin feeds the physics; default wind; currents' strength a setting | done | see `git log` |
| 3 sleep rule, load cadence, gauge | open | |
| 4 per-object controls (members 32 to 37), hal functions, round-trip test | open | |
| 5 operator controls: route, CLI, openapi | open | |
| 6 guards and docs for the hal rule; iw deprecated in the script docs | open | |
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

## Next step

Stage 3: the sleep rule and the load cadence (`JoltPrim.air.cs` `ApplyAir`; a gauge in the physics metrics class, `docs/metrics.md`).
