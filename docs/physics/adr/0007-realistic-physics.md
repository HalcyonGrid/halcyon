# 0007. Realistic physics: real SI numbers instead of caps

- Status: Proposed
- Date: 2026-11-24

## Context

ADR physics/0005 bounded the avatar's push and weight with four fixes because the old behaviour "didn't feel right". The base numbers under them are not real ones: the avatar's
physics body weighs about 10 kg, every material has the density of water (since the units amendment of physics/0005), a ball cannot spin faster than 28 rad/s, nothing rolls
to a stop but by damping, and nothing models the air or the sea. On 2026-11-24 the owner decided that realistic physics wins over Second Life's numbers and over the old
fixes, and asked for a design. This record is that design. It rests on six spikes (below) that ask whether each part works in Jolt at all, and on readings of Halcyon as it is.

### The owner's decisions (2026-11-24)

1. **Real SI behaviour.** "I'm going to explicitly abandon support for fixed numbers - people should not assume mass." A script that applies a fixed impulse or force number,
   rather than one scaled by `llGetMass()`, is not supported.
2. **Densities and the material table are in scope.** "I want realistic physics to win over traditional mistakes and bugs", also where physics/0005 aligned a number with Second Life.
3. **"Avatar mass should be computed from appearance sliders in a predictable manner."**
4. **Walk speed comes from leg length.** "If people want to move faster they'll run or fly."
5. **Air acts on objects**: one approximate model for drag, lift, the torque that turns an arrow point-first, spin decay and the Magnus force.
6. **Buoyancy is realistic, in air and in water**, the atmosphere thins with height, and **a region's water is ocean: salt water.**
7. **Wind is on by default and controllable by script**; its cost is held down by letting bodies sleep and by updating the air forces less often as load rises.
8. **Vehicles are exempt from the air model.**
9. **New script functions and constants take the `hal` / `HAL_` prefix**; no `iw` names are added.
10. **The viewer's physics edit sets density, friction and gravity**, not only the restitution.
11. **Close enough for fun, and tunable by script.** Linksets and hollow prims are not assumed to be enclosed; every value a script may want for fine tuning can be set by script.
12. **Avatars feel wind and drag only when falling** (in the air and not flying), on purpose, for the user experience.
13. **Sea currents act** on objects in the water.
14. **Zephyr wind is used as it is** for now.
15. **The default wind is low:** some chaos for falling things, no large changes.
16. **The gravity multiplier is in question**: still useful, or reinterpreted close to its purpose.

### The coordinator's readings, recorded here (the owner may correct them)

- (a) **The mass unit stays kilograms.** This closes the open unit decision of the physics/0005 units amendment: no x100 alignment with Second Life; scripts scale by `llGetMass()`.
- (b) **One avatar mass**: `llGetObjectMass(avatar)` answers the mass the physics uses (supersedes the 94.43 kg a metre law of the physics/0005 avatar-mass amendment).
- (c) **Flying keeps its current speed in m/s**; it is no longer tied to the walk speed (today 4 x the walk).
- (d) **Jump height and step-up height** are realistic and scale with the body.
- (e) **Avatars stay out of water physics for now** (a near-neutral human body in water would start a swimming feature); in the air an avatar feels drag and wind only while falling.
- (f) **A scripted buoyancy overrides the physical one.** A nonzero `llSetBuoyancy` is the object's whole buoyancy: physical buoyancy, in air and water, is skipped for it; drag
  and wind still act. 0 means no override. `llSetHoverHeight` and `llGroundRepel` stay as they are. **Vehicles are exempt from all physical buoyancy** (`VEHICLE_BUOYANCY`
  writes the same stored field as `llSetBuoyancy`).
- (g) **Sea level is the region's water height**; air density follows the International Standard Atmosphere from there; the sea's density and viscosity are seawater's.
- (h) **The fluid is data**: density, viscosity, surface plane and velocity are inputs read from the region's water body, never a constant spread through the code.
- (i) **The `hal` prefix conflicts with phlox ADR 0010**, which makes `hal*` names aliases of `iw*` originals "with no warning and no deprecation". See "For the owner".
- (j) **The volume that displaces a fluid is the volume that has mass**: a hollow prim displaces its hollowed volume, a linkset the sum of its prims', even where the collision
  shape is one solid hull.

### Stored data

Every behaviour this record adds is a function of stored state only (`PhysicsProperties`, the material, the visual params), so a restored object behaves as it did when the same
version stored it. Presets resolve to the code's table at load (`Material.ToLocalMaterial`), so the new densities and pairs reach every stored preset object at its next load; a
custom material keeps its stored values. New per-object state takes new `ProtoMember` numbers from 32 (never 3, 5, 9, 11, 17 or 29); an absent field means the default. The OAR
and phantom round-trip gaps the brief found are fixed in implementation brief 79a.

## What the spikes found

Each spike is `[Explicit]` test code in `tests/Halcyon.Physics.Tests/Spike79/` (category `Spike79`), run against the native Jolt of JoltPhysicsSharp 2.23 at Halcyon's 15 ms step.
None changes production code. Numbers are as measured on 2026-11-24 on this branch (`16af5e27` and the spike commits after it).

**S1. Jolt's own avatar push and weight, at a real mass, without the four fixes: fails.** A production `JoltCharacter` was given 70 kg and a `MaxStrength` of 0.7 m g = 480 N,
allowed to push what it touches, and had `KickOrRideOnPrim`'s shove and weight switched off (its ride-on logic kept). Walking (1.4 and 3.2 m/s) and running (6.4 m/s) into 0.6 m
balls of 1 g, 10 g, 0.28 kg and 1 kg in four phases of the step, the balls left at 3 to 357 times the avatar's speed (Jolt's 500 m/s limit) and spun at the 28 rad/s cap; 10 kg
boxes reached 1.58 v; boxes heavier than MaxStrength / (mu g) = 109 kg still moved (125 kg at 0.57 to 0.97 v, 300 kg at 0.17 to 0.54 v; 1000 kg held); a stepped-on 1 g or 10 g
ball was driven down at 500 m/s (Jolt applies the weight as m g dt whatever the prim's mass, the flaw physics/0005 found in Halcyon's own code); a free 2 kg board jumped 0.15 m at
10.5 m/s under a standing avatar (a 50 kg platform held). **What is needed instead**: Halcyon's own shove and weight, given the real mass. The candidate (Jolt's push off as today,
`KickOrRideOnPrim`'s weight at 70 kg with its 1 m/s guard) held the 2 kg board to 0.9 mm and 0.06 m/s, the platform still, and a stepped-on gram ball pinned (down at most 0.4 m/s).

**S2. A spin limit above 28 rad/s: stable for rolling and stacks; tunnels thin fast spinners at one collision step.** On a box floor a ball rolls at up to the limit with no slip
and no loss (r 0.05 m at 5 m/s, 100 rad/s: velocity and spin kept); the slip v - w r appears only where v/r is above the limit. Stacks behave the same at 28, 62.8, 100 and 200 (no
NaN). A 1 m rod spinning at the limit and moving at 1 m/s into a 0.1 m wall passed through it in 1 of 8 starts at 62.8 and at 100, 6 of 8 at 200, never at 28; with 2 collision
steps never at any limit. Two findings that are not the limit's: the terrain's height field slows a small fast ball (r 0.05 at 5 m/s lost 23% and slipped 0.96 m/s in 0.5 s; none of
that on a box floor), and a 20-box stack of 0.5 m stone jitters at one collision step (in the production scene 0.59 m/s and a 0.64 m shift of the top; in a bare world 4 steps settle it).

**S3. Static and dynamic friction per contact: works.** The contact callback sets the static coefficient while the contact's tangential slip is under a threshold and the dynamic one
above it. With mu_s 0.6 and mu_k 0.4 a 0.5 m box starts to slide between 31 and 32 degrees (atan 0.6 = 31.0) for thresholds of 0.01, 0.03 and 0.05 m/s alike, and a slide decelerates
at 4.00 m/s^2 (mu_k g = 3.92); an 8-box stack shows no chatter. **The trap**: Jolt calls the contact callback after it has added the step's gravity to the velocities, so a body at
rest reads a slip of g dt (0.15 m/s) and the static coefficient never holds until that is taken out; the slip must be the velocities the previous step ended with.

**S4. One air model: stable, within 10% of handbook drag on a body's hull, cheap with few faces.** Each face of a body is a flat plate. A face moving into the air at
u = v + w x r - wind feels 1/2 rho Cp A (u.n)^2 along its normal when u.n > 0, and a skin friction 1/2 rho Cf A |u_t| u_t along it; a spinning round body adds a Magnus force; air
density follows the ISA; air buoyancy is applied as a change of the body's gravity factor, changed only when it moves by more than 0.1%; Jolt's damping is off. With Cp 1.17 and
Cf 0.005, falling in air of 1.225 kg/m^3: a 1 m stone cube face-on settles at 5.8% under the speed the handbook Cd 1.05 gives, a 0.5 m sphere of density 50 at 9.5% under the
Cd 0.47 one on a fine hull of 256 faces and 4.6% under on a coarse one of 48, and 44% under when its faces are its box's (the expected miss, which is why the hull is used); a flat
sheet matches its own Cd by construction. (Cp 1.0 would give +1.4%, -2.3%/+3.0% and +8.2%.) The cube's 200 m drop took 6.45 s (analytic 6.44). An arrow launched 30 degrees off its
axis at 40 m/s turned to under 3 degrees in 0.45 s, then wavered between 2 and 8. A wood sheet falls flat at 9.1 m/s, glides 18.5 m when tilted 10 degrees, and, exactly on edge,
stays on edge (the model has no centre-of-pressure shift, so no flutter). A 1 g sheet stays finite and glides. A ball 0.22 m across thrown at 20 m/s with 10, 30 and 60 rad/s of
spin curves 0.96, 1.99 and 3.09 m in a second (a point-mass reference with the handbook drag and the same lift law: 1.09, 2.24, 3.48). A 1 m cube of density 1 heads for its neutral
height (2064 m) from 0 and from 8000 m without overshoot, slowly. An upright 70 kg avatar box falls at 58.0 m/s at the ground from 1000 m. The force guard never had to act in these
cases. **Cost**: about 0.17 us a face a step in managed code on one thread (1.7 us for a box, 8.2 us for a 48-face hull, 35.5 us for 256 faces), against Jolt's own 0.35 ms a step for
1000 free bodies (0.54 ms at two collision steps).

**S5. Jolt's buoyancy in a sea of 1025 kg/m^3: works through the Body entry point, with two drags together.** JoltPhysicsSharp 2.23's `BodyInterface.ApplyBuoyancyImpulse`
returns false and does nothing; `Body.ApplyBuoyancyImpulse`, under a body write lock, gives exactly the expected impulse. Only the surface-plane overload is bound (not the one that
takes the total and submerged volumes), so reading j is fed through the buoyancy ratio: buoyancy = rho_sea x V_displacing / m (Jolt takes the fluid's density as
buoyancy x m / V_shape and the force as that x V_submerged_of_shape x g). In the production scene with 10 m of sea: a 0.5 m wood block (600) floats 0.591 under with Jolt's drag
and the face model together (600 / 1025 = 0.585); with Jolt's drag alone it falls asleep at 0.576, short of its waterline, and with the face model alone it still bobs 9.6 cm after
20 s. Plastic (1050), stone, a stone box hollowed to 0.5 and one hollowed to 0.95 (one solid hull) sink; a wood box hollowed to 0.5 floats, rolled 46 degrees (a square log of that
density floats corner-down). **A wood box hollowed to 0.95 sinks, wrongly, because its mass is computed from its solid hull** (75 kg where its wood weighs 7.3): the hollow-mass fix
of brief 79a; with it the same ratio floats the box. A 50 kg raft with a 2 kg box on it floats level at a draft of 0.0127 m (expected 0.0127) and keeps the box. A linked keel boat
(wood hull 3 x 1 x 0.8 m, metal keel 2 x 0.05 x 0.6 m, 1911 kg) rolled 30 degrees rights itself to 1.4, drifts at 0.41 of a 0.5 m/s current after 20 s, and keeps 0.21 of a 1 m/s
push sideways after 2 s against 0.53 of one along its length. No NaN. A block on a region border floats as one in the middle. A stone block with `llSetBuoyancy(1.0)` hangs where it
was dropped; one with 0.5 sinks at half g.

**S6. Wind on everywhere: cheap with a sleep rule.** Zephyr's speed is `avg_strength` + `var_strength` x an offset of at most 1.33 (the defaults 5 and 5 give 0 to 11.7 m/s, in
m/s; the ground zone carries the aloft speed turned by the terrain; the currents are 1 + 2 x an offset, not configurable). The rule: a resting (asleep) body stays asleep while the
wind's largest push on it, 1/2 rho Cp A_max |w|^2, is less than what holds it (mu m g, or C_rr m g for a ball), checked again after 2 s or when the wind there changes by 0.25 m/s.
1250 bodies in a bare world for 6 s (500 wood boxes, 500 boxes of density 50, 100 resting sheets, 100 resting balls, 50 balloons in the air): at **2 m/s** nothing resting moved,
balloons drifted 8.8 m, and a sheet dropped from 30 m landed 0.29 m further downwind than in still air (0.93 m at 5 m/s); in a **gale of 20 m/s** the light boxes slid and tumbled
(mean 5.9 m), wood boxes stayed, resting sheets stayed (the wind meets only their edge), balloons went 114 m. Cost a step: still air 0.07 ms of checks; 2 m/s Jolt 0.23 + air 0.53 ms
(50 bodies updated); 2 m/s without the rule Jolt 0.62 + air 3.29 ms (every body woken, and resting balls rolled 0.5 m); the gale Jolt 0.40 + air 2.11 ms. Updating the air every
1, 2, 4 and 8 steps cost 0.53, 0.26, 0.14 and 0.07 ms, and changed the balloons' drift by at most 2.7% and a falling sheet's by 13% at 8.

**Halcyon before.** *Today's branch* (`Spike79/HalcyonBefore.cs`; the push is physics/0005's own): a 0.2 m wood ball sent at 3 m/s rolls 10.8 m in 10 s and still moves at
0.73 m/s, skidding (it would need 30 rad/s); a 0.5 m box on a wood ramp starts to slide at 30 degrees for wood, 26 stone, 23 metal, 37 rubber (the averaged dynamic friction);
a 0.2 m ball dropped 2 m on the terrain comes back 0.175 m (wood), 0.471 (rubber), 0.125 (metal), 0.304 (glass); a 1 m cube falls 200 m in 6.52 s (vacuum 6.39: the 0.02/s damping
alone, a terminal speed of 490 m/s held at Jolt's 500); the walk input is 0.03 x 128 = 3.84 m/s and the avatar achieves 3.86 (the viewer's walk was measured at 3.2 in physics/0005),
run x 2, fly x 4; a jump asks for at least 8.4 m/s upwards (3 x 2.8; 11.5 straight up), and the height it gives depends on how the simulator repeats the target (not a viewer's
jump: to be measured in 79b); steps of 0.2 to 0.5 m are all climbed. *The last release* (v0.9.45, read from its constants; PhysX is not run here): densities stone 2400, metal 2700,
glass 2500, wood 1000, flesh 1400, plastic 900, rubber 1100, ground 1200; the same friction and restitution presets, PhysX using the static coefficient until a contact slid (0.05 to
0.1 higher in each preset); the same damping, 28 rad/s cap and avatar constants; an avatar's push of 100 x its mass per move with no bound on speed.

## Decision

### 1. Reference values

Every real-world number in this record is listed here with its conditions and a source a reader can follow. A number with no source found is marked **unsourced**, with the value
used; the unsourced ones are collected under "For the owner".

| Quantity | Value used | Conditions | Source |
| --- | --- | --- | --- |
| Standard atmosphere | sea level 288.15 K, 101 325 Pa, 1.225 kg/m^3; lapse rate 6.5 K/km to 11 km; above it isothermal at 216.65 K (0.3639 kg/m^3 at 11 km) | geopotential altitude (8 km geometric is 8.010 km geopotential: the difference is ignored) | ISO 2533:1975 *Standard Atmosphere*; *U.S. Standard Atmosphere, 1976* (US GPO); the layer table as given in Wikipedia, "International Standard Atmosphere" |
| Density of air by height | rho(h) = 1.225 (1 - 2.2558e-5 h)^4.2559 kg/m^3 to 11 km (0.81 at 4096 m, 0.51 at 8192 m), then 0.3639 exp(-(h - 11000) / 6341.6) | h above the region's water height | derived from the line above (exponent g0 / (R_specific L) - 1, g0 9.80665, R_specific 287.053) |
| Seawater | density 1024.75 kg/m^3; dynamic viscosity 1.08e-3 Pa s (kinematic 1.05e-6 m^2/s) | 20 C, salinity 35 g/kg, atmospheric pressure | J&E Hall, *Sea Water, Physical Properties*, JEH-ES-02-006 Issue 01 (06/19), tables 2 and 4, which cite M. Hill (ed.), *The Sea* vol. 1 ch. 1 and vol. 4 pt. 1 ch. 18 (Wiley), and Cox et al., *Deep-Sea Research* 17 (1970) 679. Halcyon uses 1025 |
| Densities of solids | steel 7700 to 7850; glass in sheets 2500; granite 2700 to 3000; dense limestone 2000 to 2900; normal concrete 2400; timber C24 420, D30 640 (classes 350 to 1080); acrylic sheet 1200; rubber 1000 to 1700 kg/m^3 | the standard's nominal weight densities in kN/m^3, read at its convention of 10 m/s^2 | EN 1991-1-1:2002 (Eurocode 1, *Actions on structures, part 1-1*), Annex A, tables A.1 to A.5 and A.12 |
| Friction, dry and clean, static / kinetic | steel on steel 0.74 to 0.80 / 0.42 to 0.62; glass on glass 0.9 to 1.0 / 0.4; wood on wood 0.25 to 0.62 / 0.32 to 0.48; wood on metal 0.2 to 0.6 / 0.49; rubber on concrete 1.0 / 0.6 to 0.85; concrete on wood 0.62 / -; polyethylene on steel 0.2 / 0.2; PTFE on PTFE 0.04 / 0.04 | dry and clean | R. T. Barrett, *Fastener Design Manual*, NASA RP-1228 (1990), p. 16; RoyMech, "Friction Factors - Coefficients of Friction" (archived 2019-02-01); both as tabulated in Wikipedia, "Friction" |
| Rolling resistance C_rr | hardened steel balls on steel 0.0010 to 0.0015; car tyres on concrete 0.010 to 0.015 | | Wikipedia, "Rolling resistance", citing the tribology-abc.com table and T. D. Gillespie, *Fundamentals of Vehicle Dynamics* (SAE, ISBN 1-56091-199-9) p. 117 |
| Drag coefficients | sphere 0.47; cube face-on 1.05; square flat plate 1.17 | subcritical Reynolds number | **unsourced in a primary source**: the brief's values (commonly attributed to S. F. Hoerner, *Fluid-Dynamic Drag*, 1965, not checked); NASA Glenn, "Shape Effects on Drag", gives a flat plate 1.28 and a sphere 0.07 to 0.5 |
| Magnus lift coefficient | C_L = 1.5 S for S < 0.1, 0.09 + 0.6 S above, S = r w / v | a spinning baseball | G. S. Sawicki, M. Hubbard and W. J. Stronge, "How to hit home runs", *American Journal of Physics* 71 (2003) 1152 (**recalled, not re-read**: check before 79a) |
| Skin friction of a face | Cf 0.005 | turbulent flat plate, order of magnitude | **unsourced** |
| Walking | Froude number v^2 / (g L) = 0.25; leg length L = the standing height of the greater trochanter (mean 0.88 m in that study) | treadmill, 1 g | J. M. Donelan and R. Kram, "The effect of reduced gravity on the kinematics of human walking", *Journal of Experimental Biology* 200 (1997) 3193 |
| Walk to run | Froude number 0.5 | | R. Kram, A. Domingo and D. P. Ferris, "Effect of reduced gravity on the preferred walk-run transition speed", *Journal of Experimental Biology* 200 (1997) 821 |
| Hip height to stature | 0.53 | adults | **unsourced here** (D. Drillis and R. Contini, 1966, as reproduced in D. A. Winter, *Biomechanics and Motor Control of Human Movement*: not checked) |
| Skydiver's terminal speed | 53 to 56 m/s belly to earth (four of five textbooks; one 76); about 60 m/s | | G. Elert (ed.), *The Physics Factbook*, "Speed of a Skydiver (Terminal Velocity)"; arXiv:2202.10233, "A Dynamic Model of a Skydiver With Validation in Wind Tunnel and Free Fall" (not confirmed as peer-reviewed). Secondary sources only |
| Body mass index classes | 18.5 to 24.9 normal; 25 to 29.9 overweight; 30 and over obese | adults | WHO, *Obesity: preventing and managing the global epidemic*, Technical Report Series 894 (2000) (**recalled**: check) |
| Standing jump, stair riser, comfortable step | 0.4 to 0.5 m; at most 0.178 m (7 in); about 0.3 m | | **unsourced** (the 7 in riser is the International Building Code's limit as recalled, not checked) |
| Restitution | none found | | **unsourced**: every restitution below is a placeholder |

### 2. Materials

**The eight presets get real densities**, chosen inside the sourced ranges:

| Preset | Density, kg/m^3 | From |
| --- | --- | --- |
| stone | 2700 | granite, EN 1991-1-1 table A.2 (lower bound) |
| metal | 7850 | steel, table A.4 |
| glass | 2500 | glass in sheets, table A.5 |
| wood | 600 | inside the timber classes of table A.3 (C24 420, D30 640) |
| flesh | 1050 | **unsourced** (the spike's candidate) |
| plastic | 1200 | acrylic sheet, table A.5 (the spike's 1050, ABS, is unsourced; both sink in the sea) |
| rubber | 1150 | inside table A.12's 1000 to 1700 |
| light | 2500, with glass's friction and restitution | **light is glass**: content uses the preset for lamps and glowing prims, and a lamp is glass |

**A pair table.** Friction and restitution belong to the pair. Each preset, the terrain and the avatar carry their own values, which the combine rule below joins for any pair;
the pairs the literature gives are set explicitly and override the rule.

| | static | dynamic | restitution | Note |
| --- | --- | --- | --- | --- |
| stone | 0.6 | 0.5 | 0.6 | **unsourced** |
| metal | 0.74 | 0.42 | 0.8 | steel on steel, lower ends of the sourced ranges; restitution **unsourced** |
| glass | 0.9 | 0.4 | 0.85 | glass on glass; restitution **unsourced** |
| wood | 0.5 | 0.4 | 0.5 | wood on wood, inside the sourced ranges; restitution **unsourced** |
| flesh | 0.8 | 0.6 | 0.2 | **unsourced** |
| plastic | 0.3 | 0.25 | 0.6 | **unsourced** (polyethylene on steel is sourced and set as a pair) |
| rubber | 1.0 | 0.8 | 0.85 | rubber on concrete; restitution **unsourced** |
| light | 0.9 | 0.4 | 0.85 | as glass |
| terrain | 0.6 | 0.5 | 0.3 | **unsourced** (soil and grass) |
| avatar (shoes) | 0.7 | 0.6 | 0.15 | **unsourced** (the brief's 0.7 of the push spike; 0.15 is today's) |

Explicit pairs (sourced): wood on metal 0.6 / 0.49; rubber on terrain 1.0 / 0.8 (as concrete); stone on wood 0.62 / 0.5 (concrete on wood; the dynamic **unsourced**); plastic on
metal 0.2 / 0.2. **Combine rule**, for every other pair and for custom materials set by `llSetPhysicsMaterial`: the **geometric mean** of the two values, for static friction, dynamic
friction and restitution alike. The literature gives pairs, not a rule; its pairs show that a slippery side dominates (PTFE on PTFE 0.04, steel on steel 0.74, PTFE on steel 0.04 to
0.2), which the geometric mean follows (0.17) and an average (0.39, today's rule) does not. Restitution has no sourced rule; the geometric mean is a modelling choice.

Static and dynamic friction act per contact by S3's rule: the static value while the slip, measured from the velocities the previous step ended with, is under 0.03 m/s; the
dynamic one above it. A custom material's static friction is the existing stored field `Material.StaticFriction`; `llSetPhysicsMaterial`'s friction sets the dynamic value as today
and the static one to the same (no new script argument; a fine-tuning `hal` call may set them apart, item 6).

**The minimum density goes below 1 kg/m^3, to 0.1.** A helium balloon is less dense than air, and the owner's rule is "more permissive unless physics suffers". The spikes went down to
density 1 (a 1 m cube) and a 1 g sheet (density 8): both finite. 79a tests a body of 0.1 under the air model first; if it is not finite and stable, the minimum stays 1. The maximum
stays Second Life's measured 22587.

**The gravity multiplier is reinterpreted as the object's own weight trim.** Today it is one number per body, folded with `llSetBuoyancy` into `DG = GM - B` in `JoltPrim` (a
compensating force (DG - 1) g m each step; gravity switched off when DG is 0). Second Life documents a range of -1 to 28 (recalled from its function's page; **not measured**); content
uses it for floaty particles and balloons (below 1), moon jumps and heavier vehicles (above 1), weightlessness (0). In a realistic world it keeps a use close to that purpose: **it
scales the object's weight, and nothing else.** Buoyancy in air and water does not scale with it, because the fluid's weight makes buoyancy: an object with a multiplier of 0 in the
sea is pushed up by its displaced water's weight against no weight of its own, rises at the speed the water's drag allows and rests on the surface with no draft (the buoyancy goes to
nothing as it surfaces, so it is not thrown out; not spiked: 79a tests it). Drag and wind ignore it too. When a scripted buoyancy is set (reading f), today's `DG = GM - B` stays the
object's whole vertical rule. Decision 10 applies the multiplier through the viewer's panel and `llSetPhysicsMaterial` alike, with the same range and refusals, and the viewer's
physics-data query answers the real multiplier instead of 1.0.
