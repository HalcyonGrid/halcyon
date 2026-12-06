# Halcyon 10 against v0.9.45, measured

On 2026-12-04 the last release of the old line, v0.9.45 (PhysX 3.2, the old Phlox, .NET Framework), was built, started and measured headless on the same machine as Halcyon 10's `master`, with the same harness, content and probes on both sides. Before this, every "last release" number in the physics ADRs was read from v0.9.45's constants, and the crossing baselines of [crossings.md](crossings.md) had never been taken on it. This page has the method, the results, how each difference is classed, and the limits. The harness, the raw results and the patch live on the branch `legacy-comparison`. Nothing there is merged.

> [!IMPORTANT]
> **What was found.**
> - **No crossing regression.** Every avatar, vehicle and script crossing is clean on both versions, apart from cases v0.9.45 also fails. Scripts keep their whole state on both (timers, listens, globals), silent for about 0.51 s.
> - **v0.9.45 had defects that Halcyon 10 doesn't:**
>   - an autopilot that walks through a wall, and two permission bugs on giving objects away
>   - a run that drops to walking speed at a border
>   - a child prim's mass of -214748.4
>   - a lock on rotation that leaks
>   - stacks that fall apart as they are made
>   - a volume-detect pad that reports non-physical prims
>   - an avatar push with no bound on speed
> - **Every other physics difference comes from an ADR,** and most of the values the ADRs predicted were met.
> - **The ADRs' readings of v0.9.45 from its constants were wrong in several places.** A box starts to slide at 38 to 45 degrees, not 31. A ball rolls without skidding. No speed limit applies. Corrected in the amendment to [ADR physics/0007](physics/adr/0007-realistic-physics.md).
> - **No regression stands.** Of the four candidates, two were diagnosed on 2026-12-05 (see "Diagnosed"): the vehicle bounce-backs were collisions with a post of the test world, and most of the later first update after an avatar's crossing comes from how it is measured. The other two are known differences, subject to change in a later revision (see "Known differences").

## Method

### What ran

| Side | What | Build |
| --- | --- | --- |
| v0.9.45 | tag `v0.9.45` (`04a8ba0b6`) on branch `legacy/v0.9.45-baseline` (worktree `halcyon-v0.9.45`) | `dotnet msbuild Halcyon.sln -p:Configuration=Release -p:Platform=x64 -p:TargetFrameworkVersion=v4.8`, no Visual Studio |
| current | `master` at `3cc516848`, with the harness of `legacy-comparison` (`fd5126673` to `4542759c`) on top | `mise run build` |

Every change to v0.9.45 is listed with its reason in `BASELINE.md` at the root of the baseline branch. There are three:
- **A retarget** from 4.7.1 to 4.8 on the command line, because only the 4.8 reference assemblies are installed.
- **Two changes so it runs headless without administrator rights:**
  - the HTTP listener's host comes from `HALCYON_HTTP_LISTEN_HOST`, `+` when it is unset
  - the grid servers use a line console when their output is redirected

  Neither touches physics, scripts or the protocol.
- **The physics clock and test tick for the rig** (below). Its diff is `eng/legacy/legacy-clock.patch` on `legacy-comparison` (SHA-256 `de55fa08b7b8…`). Outside the rig, every clock read it changes reads the same clock as released.

The v0.9.45 grid runs the tag's own binaries: MySQL 5.7, the user, grid and messaging servers, `Aperture.exe`, one `Halcyon.exe` per region (`InWorldz.PhysxPhysics`), and WHIP in the image the current harness uses. Its region writes its version as 0.9.41.9834, the number the tag's `VersionInfo` template produces.

**Machine:**
- AMD Ryzen 9 5950X (32 threads), 128 GB, Windows 10 Pro 19045, Docker 20.10.17
- the same run of the machine for both sides, fixtures interleaved (v0.9.45 then current, fixture by fixture)

**Headless only.** Nothing needed a person logged in. The viewer is LibreMetaverse 3.3.0, driven by the viewer tests (`tests/Halcyon.ViewerTests`) with `HALCYON_GRID=legacy` choosing the v0.9.45 grid.

### The four sets

1. **Crossings** (`CrossingSmoothnessTests` OnFoot, Flight, SlowVehicle and FastVehicle; `CrossingBridgeTests`; `CrossingSmoothnessTargetsTests`; `CrossingPlatformTests`; `NeighbourTests`) through the same harness on both grids.
   - Ten crossings each way per scenario (three for the platform and the targets), with the guards reporting instead of asserting (`HALCYON_CROSSING_GUARDS=report`).
   - The crossing scripts time themselves in chat (`llGetTimestamp`), because v0.9.45 writes no `[CROSSING]` lines of today's form.
   - A new fixture, `ScriptStateAcrossCrossingTests`, sends a scripted physical box across, alone and with its owner seated on it, ten times each.
2. **In-process engine scenarios ("the rig").**
   - **v0.9.45:** `tools/LegacyPhysxRig` on the baseline branch builds the PhysX scene as the region does and drives it through `PhysicsActor`.
   - **Current:** the twin, `tests/Halcyon.Physics.Tests/Legacy/ComparisonScenarios.cs`, builds a `JoltScene` and runs the same `RigScenarios.cs` (byte-identical on both branches).
   - Every parameter is fixed in `eng/legacy/scenarios.md`.
   - Each scenario ran under three step profiles (a fixed 15 ms; 15 and 16 ms alternating; a seeded jitter with dilated 30 ms steps), twice each.
   - Both sides are deterministic, with two exceptions on v0.9.45: its car's turn moves by 0.1% between repeats, and `AddDepenetrationForce` uses an unseeded `Random`.
3. **In-world probes.**
   - 47 LSL probes (`tests/Halcyon.ViewerTests/Legacy/Probes/`), one check each, each alone in a terrain-only region built for both versions (`probe-lab.oar` from `Halcyon.SeedBuilder`: flat ground at 25 m, a basin to 4 m under the 20 m water).
   - Every probe ran to its end on both versions; none was unsupported or timed out.
   - **Avatar checks** go through a headless viewer's controls (`Legacy/AvatarProbeTests.cs`): gait, jump, step-up, push and a long fall.
4. **An inventory of portable fixtures** on the v0.9.45 grid: which of today's viewer tests pass against it.

### How a difference is classed

| Class | Meaning |
| --- | --- |
| intended | an ADR or brief decided it; the record is cited |
| improvement | v0.9.45 did something wrong (against Second Life, the docs' checks or physics) and Halcyon 10 does not |
| same | within the spread of repeats and profiles |
| candidate regression | worse on Halcyon 10 with no decision behind it; listed, not fixed |
| known difference | a candidate regression accepted for 10.0 as it is, documented and subject to change in a later revision |
| probe artifact | the probe measures the wrong thing on one or both sides; recorded so it is not read as a result |

## Crossings

Cells are medians. "Pop" is the largest jump between an update and the one predicted from the update before it; "gap" is the longest time between updates in the window (see "The check" in [crossings.md](crossings.md)).

| Scenario | Outcomes v0.9.45 / current | Pop m | Speed before → change m/s | Border to first update s | Longest gap s | Class |
| --- | --- | --- | --- | --- | --- | --- |
| walk | 20 clean / 20 clean | 0.12–0.20 / 0.07–0.09 | 3.84 → 0 / 1.58 → 0 | 0.001–0.013 / 0.061–0.062 | 4.6–4.9 / 12.3 | intended (the gait, ADR physics/0007 item 8) |
| run | 20 clean / 20 clean | 0.31–0.42 / 0.20 | 7.68 → **-3.84** / 3.16 → 0 | 0.007–0.027 / 0.064–0.074 | 3.4–3.6 / 8.7 | improvement: v0.9.45 drops a run to a walk at the border (fixed in stage 63a2) |
| jump | 20 clean / 20 clean | **1.71–1.84** / 0.15–0.17 | 7.68 → -3.84 / 3.15 → 0 | 0.016–0.035 / 0.064–0.068 | 1.2 / 3.2 | improvement and intended (the jump, ADR physics/0007 item 8) |
| fly, fly boosted | 40 clean / 40 clean | 0.64–0.77 / 0.67–0.83 | 15.36 → 0 / 15.36 → 0 | 0.017–0.026 / 0.048–0.086 | the same | same; first update: how it is measured, see "Diagnosed" |
| vehicle 5 and 10 m/s | 40 clean / 40 clean | 0.22–0.45 / 0.14–0.31 | → 0.01–0.06 / → 0.01–0.10 | 0–0.003 / 0.007–0.017 | **0.09 / 1.16–1.24** | gap: known difference 1 |
| vehicle 20 and 40 m/s, 20 at 30° | 59 clean, 1 bounced back / 60 clean | 0.92–2.08 / 0.58–1.69 | → 0.06–0.28 / → 0.11–0.52 | 0–0.004 / 0–0.018 | **0.09–0.12 / 1.01–1.24** | pop improved; gap: known difference 1 |
| platform alone, seated, seated at 100 ms | 18 clean / 18 clean | 0.06–0.13 / 0.06–0.10 | | 0–0.09 / 0–0.09 | 0.09–0.11 / 0.06–0.09 | same |
| platform, standing rider | 6 left behind / 4 left behind, 1 no updates, 1 clean | 0.06–0.07 / 0.14–0.17 | | | | same (stage B of brief 63d is open) |
| targets: stops (walk and fly, open air, at the border, timed; 0, 50, 100 ms) | as current, except the walk stop timed to the crossing at 50 and 100 ms: v0.9.45 crossed, current stopped before the border | v0.9.45 higher | | | | same; the timed walk differs because the walk is slower |
| targets: vehicle turned by its driver, open air (20 m/s, 0 and 100 ms) | **3 clean, 1 bounced back, 8 stuck at the border** / 12 clean | | | | | improvement |
| targets: vehicle turned at 40 m/s in open air | 12 clean / 10 clean, **2 bounced back** | 2.1–4.1 / 1.2–2.9 | | | | probe artifact: both hit a post of the test world after a clean crossing, see "Diagnosed" |
| targets: walk with 10 attachments | 6 clean / 6 clean | 0.12–0.25 / 0.10–0.13 | | 0–0.04 / 0.11 | | same |
| bridge, neighbours | pass / pass | | | | | same |

**Script state across a crossing:**
- **Both versions:** 10 of 10 crossings per variant kept every global, the timer, the listen and the state.
- **The script's own silence:**
  - v0.9.45: 0.49–0.57 s alone, 0.49–0.52 s seated
  - current: 0.50–0.61 s alone, 0.50–0.51 s seated
- **The first ping heard after the crossing:** 0.09 s on v0.9.45, 0.06–0.10 s on current.

Class: same.

**The seated platform's one failure.** One run of current's `SeatedOnThePlatform` failed before measuring ("the platform never got 25 m into Measure B"). It ran again three times alone afterwards (with the same settings) and passed all three, so the failure was a fluke and no crossing was lost.

## Engine scenarios (the rig)

Min / median / max over the six runs (three profiles, two repeats).

| Scenario | v0.9.45 | Current | Class |
| --- | --- | --- | --- |
| wood box on a wood ramp starts to slide | 44–45° (stone 42–43, metal 38, rubber 45–46) | 27–28° (stone 33, metal 32, rubber 36) | intended (ADR physics/0007 item 2: atan 0.5 = 26.6°) |
| 0.2 m wood ball dropped 2 m, bounce | 0.13 / 0.18 / 0.21 m | 0.27 / 0.28 / 0.32 m | intended (item 2's restitution; predicted 0.30) |
| the same, metal / glass / rubber | 0.13 / 0.32 / 0.49 m | 0.50 / 0.49 / 0.49 m | intended |
| 0.2 m wood ball sent at 3 m/s on the terrain | rolls 18.8 m in 10 s, still 1.62 m/s, spinning 16.1 rad/s (rolling, no skid) | 3.8–4.3 m, stopped | intended (item 5's rolling resistance) |
| 1 m wood cube falls 200 m | 6.53 s, peak 59.8 m/s, mass 1000 kg | 6.64–6.65 s, peak 55.6 m/s, 600 kg | intended (item 3; predicted about 6.6 s) |
| spin set to 200 rad/s | 28, 27.3 after 0.5 s | 100, 99.9 | intended (item 5) |
| impulse for 600 m/s | 599.8, 598.5 after 0.1 s: no speed limit | 500, 441 after 0.1 s | intended (Jolt's 500 m/s limit and drag) |
| 0.5 m cube comes to rest / sleeps | 1.1–2.7 s / 1.4–2.8 s | 1.6–2.0 s / 2.0–2.4 s | same |
| 10 cubes stacked touching | all three profiles collapse (7–9 fallen, top 4.5 m down) | fixed 15 ms holds (0 fallen, 0.06 m); alternating 15/16 ms and jitter collapse (6 and 7 fallen) | improvement; see "Open on Halcyon 10" |
| 10 cubes stacked with 1 cm gaps | collapse (8–9 fallen) | fixed 15 ms 0 fallen; others 4 and 7 | improvement; the same open point |
| pyramid of 10, touching / with gaps | 3 fallen, 5.5 m drift / holds | holds / holds | improvement (v0.9.45 throws cubes made physical touching) |
| 5 cm ball at 50, 100, 200 m/s into a 0.1 m wall | never through | never through | same |
| 1 m cube made physical half in the ground | accepted, rises to rest, peak 1.2 m/s | the same, 1.3 m/s | same |
| car preset, motor 10 m/s straight, 10 s | 86.4 m, lateral 0.03 | 87.1 m, lateral 0.001 | same |
| car preset, motor 8 m/s and turn 1 rad/s | circle 22.4 m (22.1–26.5), yaw 0.70 rad/s | 19.7 m (19.5–21.3), 0.81 rad/s | known difference 2 |
| avatar walk / run, each side's own input | 3.89 / 7.78 m/s (asked 3.84 / 7.68) | 1.50 / 3.00 m/s (asked the same) | intended (item 8) |
| avatar walk with the same raw target 3.84 | 3.89 | 3.84 | same |
| jump, key tapped 0.1 s / held 0.5 s | apex 2.66 / 6.08 m | 0.46 / 0.46 m | intended (item 8; ADR physics/0007 amendment (d)) |
| step-up 0.2, 0.3, 0.4, 0.5 m | all climbed | 0.2 to 0.4 climbed, 0.5 not | intended (item 8: 0.33 L; ADR physics/0009) |
| avatar falls from 400 m | 10.0 s, peak 55.0 m/s (the clamp) | 11.3 s, peak 49.5 m/s (the drag, for the rig's avatar) | intended (item 3) |
| avatar walks into a 0.3 m ball | ball peaks 0.72–1.42 m/s and 26 rad/s, moves 2.3–4.9 m | 1.20–1.49 m/s (at most the walk), 10 rad/s, 0.4–3.4 m | intended (item 9) |
| avatar walks into a 1 m wood cube | cube peaks **7.3–12.8 m/s, faster than the avatar**, moves 7.4–30 m | does not move | improvement and intended (item 9: the grip bounds the push) |
| axis lock (X and Z locked), spun | leaks 1.2–2.4° in one step and keeps it | 0 | improvement (ADR physics/0005, the axis lock) |
| position set on a resting physical cube | the actor reports the target at once; the engine's body stays where it was (5.7 m away, still on the ground after 0.5 s) | body and actor at the target within 9 mm | see "What the measurements say about the docs" |

## In-world probes

The raw lines are on the branch, together with a paired table of every key (`eng/legacy/results/COMPARISON.md`). The main ones follow.

| Probe | v0.9.45 | Current | Class |
| --- | --- | --- | --- |
| masses of 0.5 m cubes by preset (`llGetMass`, physical) | stone 300, metal 337.5, glass 312.5, wood 125, flesh 175, plastic 112.5, rubber 137.5, light 125: densities 2400, 2700, 2500, 1000, 1400, 900, 1100, 1000 | 337.5, 981.25, 312.5, 75, 131.25, 150, 143.75, 312.5: the densities of item 2 | intended (item 2) |
| `llGetMass` of the same cube, not physical | 1.0 for every material | the real mass | improvement |
| linkset of three 0.5 m wood cubes: root, child | 375; children **-214748.4** | 225; 75 each | improvement (an overflow in v0.9.45) |
| `llSetPhysicsMaterial` density 0.05, 0.1, 0.5 | read back 1 (the minimum) | read back 600 (refused below 0.1, then the material's), 0.1, 0.5 | intended (item 2: minimum 0.1) |
| first slide angle, 0.5 m box on a ramp of its material (glass, flesh, plastic, light) | 35, 45, 45, 45° | 25, 30, 20, 25° | intended (item 2) |
| the same, wood on wood in 1° steps from 24° | not by 40° | 24° | intended |
| bounce from 2 m and 10 m (seven materials) | stone 0 and 0.01 m … rubber 0.48 and 2.14 m | stone 0.30 and 1.71 m … rubber 0.47 and 2.37 m | intended (item 2's restitution, unsourced placeholders) |
| `land_collision_start` on landing (14 drops) | raised in 1 of 14 | raised in 14 of 14 | improvement |
| 0.2 m wood ball rolled on the terrain | 18.5–18.7 m in 10 s, never stops (38.4 m in all) | 4.2–4.4 m, stops in about 5 s | intended (item 5) |
| speed after a velocity of 100 to 5000 m/s is asked | kept (4767 m/s for 5000) | at most 500, falling by air drag (357 m/s after 0.2 s) | intended |
| a 1 m cube of density 20 falls about 200 m | peak 59.8 m/s | peak 16.1 m/s (drag) | intended (item 3) |
| a ball spun at ±30 rad/s thrown at 20 m/s | goes straight | curves 1.8 m sideways in 1 s | intended (item 3, Magnus) |
| an arrow (four prims) launched 30° off its axis at 40 m/s | its axis never turns | turns towards its flight within 0.2 s (9°), then tumbles | intended (item 3) |
| wood, plastic, stone, hollow wood blocks dropped in 16 m of sea | all sink to the bottom | wood and both hollow woods float with 0.57 of their height under (600/1025 = 0.585); plastic and stone sink | intended (item 4) |
| `llSetBuoyancy` 0, 0.5, 1, 1.5 in air: fall in 3 s | -51, -30, -8, +11 m | the same within 0.5 m | same |
| a 1 m cube of density 1 at 500, 2000 and 3000 m above the water | falls at 34 m/s | rises at 500 m (lighter than the air there); sinks at most 1.1 m/s at 2000 and 3000 m, where the air is thinner | intended (item 3, air buoyancy) |
| `llGetObjectMass` of the avatar | 9.81 (agent height 1.70) | 47.3 (agent height 1.77; the headless avatar's appearance gives a BMI under 15, held to 15) | intended (item 7) |
| `llSetPos` / `llSetRot` / `llSetRegionPos` on a resting physical cube | `llGetPos` reads it moved 5 m; turned 90°; `llSetRegionPos` answers 1 | nothing; answers 0 | intended (ADR physics/0005, amendments 2026-11-23 and 2026-11-24) |
| `llSetScale` and `PRIM_SIZE` on a falling physical cube | resized | not resized | intended (ADR physics/0005, units amendment) |
| the same setters on a falling physical cube | nothing | nothing | same |
| volume-detect pad: a falling physical box / a non-physical box moved through it | reported / **reported** | reported / not reported | improvement ([physics-validation.md](physics-validation.md) check 13: non-physical prims are ignored) |
| phantom, `llCastRay` (ten cases), `llMoveToTarget`, `llRotLookAt`, linksets over 256 hulls refused | | | same |
| script engine: event order on rez and on a state change, timers at 0.1 and 1 s, `llGetTime` drift over 10 s, `llResetTime`, listen echo, sensor repeat, free memory | | | same (timer mean 0.110 / 0.109 s; drift -0.012 / -0.000 s; listen round trip 0.025 / 0.016 s; free memory 129920 of 131072 on both) |

**Probe artifacts.** They are recorded here so that nobody reads them as results:
- **Spin probes:** `pv07` and `pv38` read the spin with `llGetOmega`, which answers a target omega and not the body's spin, so they read 0 on both versions. The rig measures the spin limit instead.
- **Two `llLookAt` and `llRot2Euler` references:**
  - `pv25c` measures `llLookAt` against the forward axis, while it turns +Z (ADR physics/0005, units amendment). That gives 85° on both versions.
  - `adr0005-rot2euler`'s closed-form reference uses another convention. `llRot2Euler` itself is identical on both versions, with a round trip of 0.
- **Two probes never trigger their behaviour:**
  - `adr0005-axis-lock` reports that its impulse had no effect, on both versions.
  - `pv03` sees no moving-end events on either version.
- **The hover probe:** with `pv25a`'s `llSetHoverHeight` the box rests on the ground on both versions.
- **Resizes ignored on current:** `pv33a` (the 1 m cube) and `pv39`'s sheets resize a prim that is already physical. Current ignores that by design, so those rows on current are 1 m cubes, not sheets.
- **The fall times:** `spike79-fall`'s `fall_s` stops only when the cube lies flat, so it measures the bounce and settle too: 10.0 and 20.1 s on v0.9.45, 6.7 and 11.8 s on current, between runs. Its `peak_speed` (59.8 / 55.5) agrees with the rig.

## The avatar through a viewer's controls

| Check | v0.9.45 | Current | Class |
| --- | --- | --- | --- |
| walk, 6 s held | 3.84 m/s, 22.2 m | 9.2 m (1.53 m/s) | intended (item 8) |
| run | 7.68 m/s, 44.0 m | 18.3 m (3.06 m/s) | intended |
| fly, 6 s from rest | 89.5 m | 89.5 m | same |
| jump, tapped / held | peak 2.42 m (8.3 m/s up) / 4.97 m | 0.49 m (2.7 m/s) / 0.50 m | intended (item 8) |
| step-up 0.2 to 0.5 m (a box 2 × 3 m) | all climbed | 0.2 to 0.4 climbed, 0.5 stops the avatar | intended (item 8, ADR physics/0009) |
| push a 0.3 m wood ball / a 1 m wood cube | ball rolls 10.5 m, cube moves 4.3 m | ball 0.15 m, cube 0 (the avatar stops at it) | intended (item 9) |
| fall from about 117 m | landed after 4.4 s on 3 updates (faster than free fall's 4.9 s, so the timing is not used) | 5.3 s, 37.7 m/s at the last update before landing | rig figures used |

## Diagnosed

Two of the four candidate regressions were looked into on 2026-12-05. The data and scripts are under `eng/legacy/results/diag/` on the branch `legacy-comparison` (commit `41e15634`); the region's diagnostic lines that it uses are on that branch only.

### The vehicle bounce-backs: a post of the test world

**Class:** probe artifact. It was candidate 2: a vehicle turned at 40 m/s in open air bounced back in 2 of 12 crossings on current and in none on v0.9.45.

- **Both crossings were clean.** The vehicle entered region B and drove on normally for 0.13 s.
- **Then it hit a post 7.5 m inside B.** The seed world puts a border post in each region (`SeedWorld.BorderPath`): a cylinder 0.6 m across and 6 m tall, standing from 25 to 31 m. Region B's is at local (8, 146). The vehicle is a 1 m cube flying at 30.8 m, so its bottom is 0.7 m below the post's top.
- **What the series show.** At the post the vehicle's speed fell from 40 m/s to almost nothing, it was thrown off at up to 85 m/s, and it drove back over the border.
- **Only those two came near a post.** Of the 48 turning crossings on current, the two that bounced are the only ones within contact distance of a post: 0.81 m from its axis. Every other one kept 2.1 m or more away.
- **Why only on current.** The turn is tighter on Jolt (known difference 2), which puts the 40 m/s path over the post for two of the placements. On v0.9.45 the path passed elsewhere.
- **v0.9.45's own row is mostly its own.** Its 20 m/s open-air turn passed within 0.83 to 1.07 m of a post in four of its six A-to-B crossings, so up to two of its "stuck at the border" may be the post too. Its five B-to-A "stuck" crossings passed 37 m or more from either post, and its one bounce-back 5.8 m, so the improvement row above stands.
- **For the harness.** Fly the open-air turns above the posts, or move the posts out of the lanes. Not changed here.
- **Not looked into:** a vehicle that struck the post at 40 m/s left it at up to 85 m/s, faster than it came. That is a question for physics, not crossings.

### The later first update after an avatar's crossing: mostly how it is measured

**Class:** no longer a candidate regression: mostly the measurement, and causes common to both versions. About 10 to 20 ms is not apportioned. It was candidate 4: the median time from the border to the region entered's first update was 1 to 35 ms on v0.9.45 and 48 to 86 ms on current.

The figure runs from the moment the viewer's own dead reckoning puts the avatar on the line to the first update from the region entered. The diagnostic runs put the regions' events and the viewer's updates on one clock. Each row below is one cause.

| Cause | Same code in both | What it costs on current |
| --- | --- | --- |
| **The reference moved.** Since commit `0554a3470` (2026-11-18), an update the physics asks for carries the physics position. v0.9.45's carried the position the heartbeat had copied, up to a heartbeat old (`ScenePresence.SendTerseUpdateToAllClients`), so its viewer saw the line late, by about as much as the region's own check is late, and the figure hid that lag. | no: the change is Halcyon 10's, and it makes what the viewer sees more accurate | 24 to 44 ms of the figure, by run; not a delay |
| **The border check is a heartbeat late.** `ScenePresence.CheckForBorderCrossing` reads the position the previous heartbeat copied from physics, because `Update` calls it before `CheckForSignificantMovement`, which makes the copy. At detection the copy was 48 to 78 ms behind the body, 0.10 m at a run. | yes | one heartbeat |
| **On Windows the heartbeat is slow.** The timing thread's `Thread.Sleep(31)` runs on Windows' default 15.6 ms tick, so the heartbeat runs at a median 45 ms (mean 39). The region reports 25 frames a second; v0.9.45 reports 24 on the same machine. With the region asking for a 1 ms timer (`timeBeginPeriod(1)`, in a diagnostic build) the heartbeat is 32 ms, the region reports 31 frames a second, and the figure falls from 65 to 82 ms to 41 ms. On Linux, where Halcyon 10's grids run, `Thread.Sleep` is not tied to that tick; this was not measured here. | yes | about 25 ms, on Windows |
| **The handover after detection** is about the same on both. Current: 33 to 42 ms from detection to the full update going out. Of that, the flush is 16 to 31 ms: the wait for the client's next queue-empty callback, which comes at most every 30 ms. The child agent update, the wait for the viewer and the upgrade take about 7 ms together. v0.9.45: 23 to 44 ms from the start of its crossing call to the viewer's first update, from its own logs (to within 16 ms, as it times the call with `Environment.TickCount`). | yes, the same transit code | about the same as v0.9.45 |

- **What is left.** Timed from the position the border check reads, as v0.9.45's figure in effect was, current takes 21 to 49 ms as built and 14 to 18 ms with the 1 ms timer (medians by scenario). The same-day run of v0.9.45 took 4 to 35 ms. The remaining 10 to 20 ms could not be apportioned without instrumenting v0.9.45, which the baseline's rules forbid.
- **For the owner; none of these is made here.** Each would put Halcyon 10 ahead of v0.9.45:
  - **The border check on the physics position**, or called after the copy, saves about a heartbeat on every platform.
  - **On Windows, a 1 ms timer for the region**, or a high-resolution waitable timer for the heartbeat, gives 31 frames a second instead of 25 and takes about 25 ms off a crossing.
  - **The flush could end once the task queue is empty**, instead of at the next paced callback: up to 30 ms.

## Known differences

Two of the candidate regressions are accepted for 10.0 as they are. Both are documented and subject to change in a later revision.

1. **A vehicle's steady updates are about 1.2 s apart, against the 1 s rhythm [crossings.md](crossings.md) describes.**
   - **The measurements:**
     - Over all FastVehicle and SlowVehicle crossings, the longest gap in the window is 1.01 to 1.24 s on current (median about 1.2), and 0.09 to 0.12 s on v0.9.45, which sends a moving vehicle about ten updates a second.
     - The guard's limits (1.5 times 0.997 s plus a floor) are not crossed, and the pop is smaller on current.
2. **The car preset turns tighter on Jolt.** With the same `VehicleDynamics` table and motors, the circle is 19.7 m (19.5–21.3) against 22.4 m (22.1–26.5), and the yaw rate is 15% higher. The straight run agrees within 1%.
   - ADR physics/0007 exempts vehicles from the air model and keeps their limits, so a difference in handling is not decided anywhere.
   - It comes from the engine (contact and friction against the terrain), not from the vehicle code.

## Open on Halcyon 10, not regressions

- **A stack of ten touching 0.5 m wood cubes holds at a fixed 15 ms step and collapses under 15/16 ms alternating steps and under jitter.** In the alternating and jitter profiles, 6 and 7 cubes fell and bodies were still moving after 10 s. v0.9.45 collapses under every profile, so this is better than the last release. It is the same family as S2's jittering 20-box stack in [ADR physics/0007](physics/adr/0007-realistic-physics.md) ("a 20-box stack of 0.5 m stone jitters at one collision step").
- **The headless avatar's mass.** A viewer that sends LibreMetaverse's default appearance gets the lowest mass the formula allows, 47 kg at 1.77 m (BMI held to 15).

## What the measurements say about the docs

- **The "Halcyon last release" column of ADR physics/0007's table** was read from constants. The amendment of 2026-12-04 there replaces it with these measurements, marked Measured or Recalled as ADR physics/0005 does. The same column in [physics-validation.md](physics-validation.md) is a copy and points there. Three rows changed most:
  - **Sliding:** a box started to slide at 38 to 45 degrees, not 31.
  - **Rolling:** the rolling ball rolled without skidding (16.1 rad/s at 1.62 m/s on 0.1 m) and kept going for 38 m.
  - **Speed limit:** none applies; an impulse of 600 m/s is kept.
- **ADR physics/0005, amendment 2026-11-23, says "against the last release (PhysX), `llSetPos` on a free physical object is unchanged".** That holds for the engine's body only.
  - On v0.9.45 the region's idea of the object moves at once. A script's `llGetPos` reads it 5 m away after 0.5 s, and `llSetRegionPos` answers 1, while the body stays where it was (the rig: body 5.7 m from the target, still on the ground). This is what [upgrading.md](upgrading.md) describes ("the object seemed to move and then settled back").
  - For a falling object, nothing changed on v0.9.45 either.
  - So for a script, `llSetPos` on a resting physical object did change. Not edited here; for the owner.
- **Crossings:** [crossings.md](crossings.md) "Against v0.9.45" summarises the crossing results and points here.

## Portable fixtures on v0.9.45

Today's viewer fixtures, run unchanged against the v0.9.45 grid (logs `eng/legacy/results/inventory/`). A failure is classed as for the measurements, or as **not applicable** when the test needs something v0.9.45 never had, so it says nothing about behaviour.

| Fixture | Passed / run | What failed, and why |
| --- | --- | --- |
| `RegionTests` | 2 / 3 | the teleport test asserts today's test region name before it teleports (not applicable); rezzing and chat pass |
| `LoginTests` | 3 / 5 | the Argon2id store (ADR 0021; v0.9.45 has no `passwordHash2`: intended); the handshake test asserts today's region name (not applicable). Login, a wrong password and logging in again pass |
| `UnicodeCorpusViewerTests` | 2 / 6 | a long chat line is cut inside a character (improvement: `TextLimits`, AGENTS.md rule 5); folder and object names and descriptions do not come back as given for every non-ASCII entry, accented Latin included, although the bytes stored start correctly (improvement; the cause on v0.9.45 was not looked into); the scripted test needs `CreateTaskInventoryItem` (not applicable). Chat and instant messages carry the whole corpus on both |
| `CapabilityCanaryTests` | 0 / 2 | the capability list differs, as expected (intended): v0.9.45 offers the retired `FetchInventory`, `FetchInventoryDescendents`, `WebFetchInventoryDescendents`, `FetchLib`, `FetchLibDescendents`, `ObjectAdd`, `UpdateScriptAgentInventory`, `UpdateScriptTaskInventory` and `EnvironmentSettings`, and lacks among others `CreateTaskInventoryItem`, `InventoryAPIv3`, `ExtEnvironment`, `GetDisplayNames`, `AgentProfile`, `GroupAPIv1`, the friendship and group-invite capabilities and the estate ones |
| `TransferPermissionsTests` | 2 / 14 | ten need `InventoryAPIv3` (not applicable). **Two are v0.9.45 permission bugs (improvement):** a coalesced object of two given away keeps modify on each part (owner mask C, M, T where C, T is expected), and an object whose contents are no-copy keeps copy on its parts at the recipient's first rez |
| `InventoryAndAssetTests` | 2 / 2 | |
| `AutopilotTests` | 3 / 4 | **the autopilot walks the avatar through a wall** to x 128.5, past a wall at x 90 (improvement) |
| `WalkAnimationMeasurementTests` | 4 / 4 | |

## Limits

- **Platform:** Windows only, and one machine.
  - The load reading is the Windows one (processor queue and CPU); v0.9.45's crossing runs started at higher loads (1.4 to 4.0) than current's (0.9 to 3.2).
  - Region time dilation was not recorded.
- **Headless only:**
  - Nothing a person sees (animation, smoothing, the feel of a vehicle or a walk) is covered.
  - The viewer extrapolates as LibreMetaverse does, not as Firestorm does.
  - Region updates thin out when a body moves steadily, so avatar speeds on current come from distance over time.
- **In-world timing** is real time on a live region, polled by scripts at 0.02 to 0.1 s; single probe runs carry that noise (the volume-detect fall varied 0.66 to 0.98 s between two runs on v0.9.45).
- **Run counts:** ten crossings each way for the smoothness scenarios, three for the platform and targets, one run per probe.
- **What v0.9.45 is here:** the tag with the three changes of `BASELINE.md`, on .NET Framework 4.8, not on a grid of its time. Its HTTP listener binds 127.0.0.1 and its grid servers read a line console.
- **The rig drives PhysX through the region's own `PhysicsActor` API** with the clock patch. Production paces frames by a sleeping thread, and the rig steps them exactly, so real-time effects (late frames, lock contention) are covered only by the jitter profile.

## Where the data is

On the branch `legacy-comparison`:
- `eng/legacy/results/`: the rig's JSON lines; the crossing tables and their index; the script-state CSVs; the probes' lines and summaries; the avatar lines; the inventory logs; and `COMPARISON.md`, the paired tables `eng/legacy/compare.py` writes from them.
- `eng/legacy/scenarios.md`: the rig's spec.
- `eng/legacy/legacy-clock.patch`
- `eng/legacy/results/diag/`: the diagnosis of 2026-12-05, with its own README; the scripts `eng/legacy/align.py` and `eng/legacy/align_legacy.py`; the region's diagnostic lines (`CrossingDiagnosis`, on with `HALCYON_XDIAG_DIR`) and `Legacy/HeartbeatRateTests`
- the harness: `tests/Halcyon.ViewerTests/Legacy/` and `tests/Halcyon.Physics.Tests/Legacy/`

On the branch `legacy/v0.9.45-baseline`: `BASELINE.md` and `tools/LegacyPhysxRig`. To run again:
- the crossings with `HALCYON_GRID=legacy HALCYON_LEGACY_BIN=<baseline>\bin` and the usual crossing filters
- the probes and avatar checks with `bash eng/legacy/run_phase3.sh`
- the rest with `bash eng/legacy/run_rest.sh`
- the diagnosis with `bash eng/legacy/run_diag.sh` and `bash eng/legacy/run_diag_timer.sh`
