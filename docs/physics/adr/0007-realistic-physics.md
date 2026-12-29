# 0007. Realistic physics: real SI numbers instead of caps

- Status: Accepted (2026-11-24), with every recommended answer to the questions of "For the owner" (the owner read it and accepted all)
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

### 3. The air model (S4)

**The face model.** Every physical object that is not a vehicle, and an avatar while it falls, feels the air through its faces. A face is a flat plate of area A, outward normal n
and centre r from the centre of mass. Its velocity into the air is u = v + w x r - wind. It feels **1/2 rho Cp A (u.n)^2 against its normal when u.n > 0** (its leeward side feels
nothing) and **1/2 rho Cf A |u_t| u_t against its tangential velocity u_t**; the sum of the faces' forces is the drag and the lift, and the sum of r x F is the torque that turns an
arrow point-first, damps a tumble and slows a spin. **Cp = 1.17** (the square plate's drag coefficient: one coefficient, never fitted per shape) and **Cf = 0.005** (unsourced).
The faces are those of the object's **convex hulls** (each prim's physics shape, which Halcyon builds itself, merged per linkset; a box prim's six faces), capped at **48 faces a
body**: the coarse sphere hull of S4 had 48 and landed 4.6% from the handbook's sphere, and the cost is about 0.17 us a face a step. A shape with more faces is reduced by merging
nearly coplanar ones (to be built and measured in 79a). The faces and their areas are computed once per shape change, in the body's frame.

**The Magnus force**: a body whose hull is nearly round (79a decides the test: the hull's extent along its axes within 10%) adds 1/2 rho A C_L |u|^2 along w x u, A its frontal
area, with Sawicki's C_L (item 1). Other shapes get no separate Magnus term (their faces give what lift they give).

**The atmosphere**: rho(h) of item 1, h the centre of mass's height above the region's water height; above 11 km the isothermal layer (Halcyon allows objects to 10 000 m, so the
stratosphere is never reached today; the formula covers it). Drag uses the same density.

**Air buoyancy** is applied as the body's gravity factor, not as a force each step: factor = GM - rho_air V / m, V the displacing volume of reading j; it is set again only when it
moves by more than 0.1%, so a resting body is not woken. With a scripted buoyancy (reading f) and for vehicles, no air buoyancy.

**Solver guards**: in one step the air's force never removes more than the body's speed relative to the air, and its torque never turns the body faster than its own spin or the
flow's speed over its reach (half its bounding diagonal), whichever is more. The guard never acted in S4's cases; it is there for the light, thin and fast shapes the spikes did not cover.

**Jolt's default damping** (linear 0.02/s, angular 0.05/s, `JoltActorFactory`) is set to 0 for every body under the air model, so drag is not counted twice. **Vehicles are exempt
from the model (decision 8)** and keep today's damping and today's wind and current handling in `VehicleDynamics` unchanged, as do bodies whose air a script has switched off (item
6), which keep Jolt's damping too, so that a body out of the model behaves as it does today.

**Avatars (decision 12)**: the drag and the wind act on an avatar only while it is falling: in the air and not flying. Its faces are its bounding box, `llGetAgentSize`'s
0.45 x 0.6 x height, upright (the physics character does not turn); with Cp 1.17 a 70 kg avatar of 1.8 m reaches 58 m/s (S4), against a skydiver's 53 to 56: **its terminal velocity
comes from the drag, and `TERMINAL_VELOCITY_GRAVITY` (55 m/s) is removed** (as a clamp below the model's own 58 it would bite first). **A jump's airborne phase** is "falling" too and
gets the same drag; at a jump's few m/s the drag is under 1% of the weight (1/2 x 1.225 x 1.17 x 0.27 x 5^2 = 4.8 N against 686 N), so a jump's height does not change measurably.
The wind does push a jumping avatar sideways by that small amount; standing, walking, running and flying are the person's alone.

**What the model gets wrong, on purpose.** A flat plate's force always acts at its centre, so the model has no movement of the centre of pressure with the angle of attack: a plate
exactly on edge does not flutter, and **lift on real wings and keels is wrong at small angles**: gliders will not fly properly and a keel boat will not sail close to the wind. The air
does not shelter: a body behind a wall feels the same wind (decision 15 keeps the default low enough that this does not show).

### 4. The sea (S5)

**Seawater**: 1025 kg/m^3 and a dynamic viscosity of 1.08e-3 Pa s (item 1). The model's drag is pressure drag and does not use the viscosity; the viscosity is carried in the data.

**The fluid is data (reading h).** The buoyancy and drag code takes a `Fluid`: density, dynamic viscosity, surface plane (a point and a normal) and velocity at a point. The region's
water body supplies it: the density and viscosity of seawater, the plane z = `RegionSettings.WaterHeight` with the normal up, and the velocity from the region's currents
(`RegionWaterCurrents`, interpolated as `VehicleDynamics.BuildWindData` does). No code reads 1025 or the water height for itself.

**The displaced volume (reading j)** is the volume that has mass: each prim's volume as its own shape parameters give it (a hollow prim's hollowed volume), summed over a linkset,
whatever its collision shape is. It is fed to Jolt as the buoyancy ratio **rho_sea x V_displacing / m** through **`Body.ApplyBuoyancyImpulse` under a body write lock**, each step,
for every body under the sea surface or touching it; the binding's `BodyInterface` form does nothing (S5) and is not used. A box or cylinder hollowed to 0.94 or more has one solid hull
and, today, a solid's mass: **79a computes its mass from the hollowed volume**, after which the ratio floats it by its material (S5: without the fix a wood box hollowed to 0.95
sinks). With a scripted buoyancy (reading f), for vehicles and for avatars (reading e), no sea buoyancy.

**Drag in the water** is **both** of S5's: Jolt's own terms in the buoyancy call at their documented values (linear 0.5, angular 0.01), which damp the heave the flat sea cannot
radiate away, **and** the face model with seawater's density for the faces whose centres are under the surface, against the water's velocity, which gives the keel its sideways
resistance (S5: 0.21 of a sideways push kept against 0.53 along) and makes a body **drift with the current**. Either alone failed S5 (Jolt's alone let a raft fall asleep short of its
waterline; the faces alone left a block bobbing). A floating body is **not allowed to sleep while its submerged volume is changing** (79a states the rule; S5's raft slept 3.6 mm high).

**Halcyon's sea is flat and has no waves.** Nothing but the current moves the water.

### 5. The spin limit (S2) and rolling resistance

**The spin limit rises from 28 to 100 rad/s**, at one collision step. A ball rolls without slip up to v / r = 100 (a 0.1 m ball to 10 m/s), stacks are unchanged, and the residual
risk is the one S2 found for a long thin body spinning at the limit: a 1 m rod tunnelled a 0.1 m wall in 1 of 8 starts at 100 as at Second Life's 62.8. 200 rad/s needs two collision
steps (6 of 8 tunnelled at one step), which cost about 50% more of Jolt's step for free bodies and more with contacts; that is the owner's option, not the default.

**Rolling resistance**: a torque of **C_rr N r** against a body's rolling, N the contact's normal force (the weight, less what the sea lifts the body with) and r the distance from the centre of mass to the contact, for every contact a
round body rolls on. C_rr belongs to the pair and is the **larger** of the two sides' values (the softer surface deforms; a modelling choice, **unsourced**): metal 0.0012 (hardened
steel on steel, sourced), rubber 0.012 (tyres on concrete, sourced), glass 0.001, stone 0.002, wood 0.005, plastic 0.005, flesh 0.05, terrain 0.05 (all **unsourced**). Under it a
rolling body stops in (1 + I / (m r^2)) v^2 / (2 C_rr g): 1.4 times v^2 / (2 C_rr g) for a solid ball, 5/3 for a hollow one, because it carries the energy of its spin too. 79a tests
the distances. Two pre-existing findings stay out of scope: the height field's losses on a small fast ball (S2), and a ball's kick at a metre line of the terrain (physics/0005).

### 6. Wind (S6)

**The wind is Zephyr's field as it is (decision 14)**: its three zones (currents under the water, ground up to the water height + the cell's highest terrain + its range, aloft above)
and its bilinear interpolation in 16 m cells, as `VehicleDynamics.BuildWindData` reads them, is the air's velocity in the face model. No height profile is added.

**The sleep rule**: a body asleep on something stays asleep while the wind's largest push on it, 1/2 rho Cp A_max |w|^2 with A_max its largest face, is less than what holds it,
mu_s m g (C_rr m g for a round body); the rule is checked again after 2 s, or at once when the wind at the body changes by more than 0.25 m/s. A body the rule wakes is in the model
like any other until Jolt puts it to sleep again. **The load cadence**: the air forces are applied every 1, 2, 4 or 8 steps, as an impulse of that many steps; the region doubles the
interval when its physics frame overruns its budget and halves it when there is room again (79c sets the thresholds). S6 measured the change as at most 3% for balloons and 13% for
a falling sheet at 8. **The interval in use shows in the region's metrics** (an observable gauge in the physics metrics class, `docs/metrics.md`, rule 14).

**The default strength (decision 15): 1.0 to 2.0 m/s at the ground and aloft** (Zephyr `avg_strength` 1.5 and `var_strength` 0.4, `avg_direction` and `var_direction` as today).
At 2 m/s nothing resting moved in S6 and falling light things drift (a balloon 8.8 m in 6 s, a falling sheet 0.3 m in 30 m). Today's 5 and 5 (up to 11.7 m/s) would slide a 6 kg box
of 0.5 m at its peak. **The currents** stay Zephyr's (1 + 2 x an offset, up to 3 m/s) for now; they are not configurable today, and 79c makes their strength a setting with a
low default too (the owner's decision 15 speaks of the wind; the same reasoning applies; **owner to confirm**).

**The other two wind plugins** (ConfigurableWind, SimpleRandomWind) make a field for the viewer and do not feed the physics. **A region running one of them gets that field in the
physics as well**: 79c hands every plugin's ground field to the physics, aloft equal to ground and no currents, so that the plugin chosen decides the wind the viewer shows and the
physics feels alike; no plugin is refused.

**Region borders**: each region's Zephyr runs on its own clock and terrain, so a balloon crossing a border meets the neighbour's field at once, a step in its wind. Recorded, not fixed
(decision 14).

**Script control, at two levels.** *Per object*, through `hal` functions and constants (reading i: see "For the owner"), stored in new `PhysicsProperties` members from 32:

| Control | Default | Stored |
| --- | --- | --- |
| feels the wind (on or off; off also takes it out of the whole air model and keeps Jolt's damping) | on | 32 |
| air pressure coefficient (a multiple of Cp) | 1 | 33 |
| air skin friction (a multiple of Cf) | 1 | 34 |
| Magnus (on or off) | on for a round body | 35 |
| water drag (a multiple of both water drags) | 1 | 36 |
| static friction (apart from the dynamic one) | the dynamic one | the existing `Material.StaticFriction` |
| rolling resistance C_rr | the pair's | 37 |

With the density (`llSetPhysicsMaterial`), the gravity multiplier and `llSetBuoyancy`, these are **the whole set of fine-tuning controls a script has (decision 11)**. *The wind itself*:
the region's Zephyr settings (strength, variation, direction, rates) through the CLI and the admin API first (79c: a route of a running region, `regions:control`); scripted local
sources (a fan, a gust) later and only if the cost allows, with permission rules like those for setting the environment. **Reading the wind stays `llWind`**; a `hal` spelling of it is
the owner's call (phlox ADR 0010 gives `ll` functions no aliases).

### 7. The avatar's mass, from the sliders

**The parameters.** The appearance message carries the visual parameters of groups 0 and 3 of `avatar_lad.xml`, in the order of their ids: 253 bytes, `AvatarAppearance`'s
`m_visualparams[i]`, each a byte b with p = b / 255 running from the parameter's minimum to its maximum. The positions this record uses (computed from the `avatar_lad.xml` that
LibreMetaverse ships, and they agree with every index `SetHeight` already uses): **25 = id 33 Height, 26 = id 34 Body Thickness, 31 = id 80 male, 77 = id 198 Heel Height,
78 = id 503 Platform Height, 101 = id 637 Body Fat, 105 = id 649 Torso Muscles (female), 107 = id 652 Leg Muscles, 119 = id 678 Torso Muscles (male), 120 = id 682 Head Size,
125 = id 692 Leg Length, 148 = id 756 Neck Length.** 79b writes this map as a table in code with a test that rebuilds it from `avatar_lad.xml` and fails when it differs.

**The height without shoes** is `SetHeight`'s sum less its two shoe terms:
H = 1.23077 + 0.516945 p25 + 0.072514 p120 + 0.3836 p125 + 0.076 p148 (1.231 to 2.280 m).

**The mass is the body mass index times the height squared** (the index's definition), the index driven by three groups of sliders:
BMI = 22 + 12 (p101 - 0.5) + 5 (p26 - 0.5) + 3 (p_muscle - 0.5), held to 15 to 40, where p_muscle is the mean of p107 and the torso muscles of the avatar's sex (p119 when
p31 >= 0.5, else p105); **m = BMI x H^2**. The middle sliders give 22, the middle of the WHO's normal range (item 1); the weights 12, 5 and 3 (body fat moves the index most) are
**unsourced choices**, set so that the extremes stay human: all sliders at the minimum give 12, held to 15; at the maximum 32. **Attachments add nothing.** It is computed from the
stored visual params whenever it is used and never stored; `avatar_height` (the stored number `SetHeight` writes) is not read by it, so the two cannot disagree.

| Shape | H, m | BMI | Mass, kg |
| --- | --- | --- | --- |
| every slider at its minimum | 1.231 | 15 (12, held) | 22.7 |
| every slider at the middle | 1.755 | 22 | 67.8 |
| every slider at its maximum | 2.280 | 32 | 166.3 |
| the owner's shapes of `tests/Fixtures/sl-avatar-mass.txt`, at the middle index (their other sliders were not recorded; the heights are Second Life's `llGetAgentSize`, shoes included) | 1.412, 1.591, 1.671, 1.929 | 22 | 43.9, 55.7, 61.4, 81.9 |
| the tallest other avatar of that fixture | 2.227 | 22 | 109.1 |

**One mass (reading b).** The same mass is the physics character's (`JoltCharacter`'s mass for the weight, the push and `llPushObject`), `llGetObjectMass` and
`halGetObjectMassMKS` of the avatar's key, and `llGetMass` and `llGetMassMKS` called from an attachment (`GetAvatarMass`). Child agents (0.01) and keys that are not avatars (0) keep
their answers. Jolt's own controller keeps its token mass (item 9). **Bots** get their mass the same way from their stored appearance; their `SpeedModifier` multiplies the gait's speed
as it multiplies today's walk. **Before the first appearance arrives** the avatar has the default appearance the region gives it today, and that appearance's mass. **A shape changed
mid-session** changes the mass at the next appearance; an avatar standing on a light object then presses on it with the new weight through the weight guard of item 9, so the object
is not launched.

### 8. Gait

**The hip height L** comes from the viewer's skeleton (`avatar_skeleton.xml`: the hip joint 0.041 m under the pelvis, the knee 0.491 m under the hip, the ankle 0.468 m under the
knee, the sole 0.061 m under the ankle) and the two parameters that scale the leg bones' length in `avatar_lad.xml` (id 33 Height, 0.1 of the thigh and shin per unit over -2.3 to 2;
id 692 Leg Length, 0.2 per unit over -1 to 1): **L = 0.061 + 0.959 (1 + 0.1 (4.3 p25 - 2.3) + 0.2 (2 p125 - 1)) = 0.6076 + 0.4124 p25 + 0.3836 p125**. Its leg-length term is
exactly `SetHeight`'s (0.3836), which checks the derivation. L runs from 0.61 to 1.40 m; at the middle sliders **1.006 m**, inside the realistic 0.7 to 1.1. **Finding: L / H is
0.573 at the middle, 0.49 at the minimum and 0.62 at the maximum, not the human 0.53 across the range** (and 0.53 is itself unsourced here): the leg-length slider changes the body's
proportions by design, and the skeleton is what the viewer animates. This record takes the skeleton's L; see "For the owner".

**Walk and run speeds by the Froude relation**: **walk v = sqrt(0.25 g L)** (Donelan and Kram's walking Froude number) and **run = 2 x walk**, a Froude number of 1.0, above the
walk-to-run transition at 0.5 (Kram et al.; the choice of 1.0 is **unsourced**: it is a jog, and it keeps today's "run doubles the walk"). At the middle sliders: **walk 1.57 m/s, run
3.14 m/s** (today 3.84 and 7.68 as the simulator asks; the viewer's walk was measured at 3.2); at the minimum 1.22 and 2.44; at the maximum 1.85 and 3.69.

**Flying keeps today's m/s (reading c)**: 0.03 x 128 x 4 = 15.36 m/s as the simulator asks, now a constant of its own rather than 4 x the walk.

**The direction of a movement is the avatar's heading, and its vertical part is the world's** (brief 112, 2026-11-29): the horizontal keys (forward, back, left, right) are turned by the **yaw** of the viewer's body rotation alone, so that how far the camera is pitched (or rolled) steers no walk, run or flight, as in Second Life; the up key (the jump, and the climb in flight) and the down key are the world's vertical and are never turned. The jump key is the share of the movement vector's own up part, not of its rotated direction. Near straight up or down the body's forward axis is no source of a yaw, and the left axis gives it; a rotation that gives none keeps the last heading. **The one exception is a flight in mouselook** (owner card 38, 2026-11-30: camera pitch as no input overshot): while the avatar is flying and the viewer is in mouselook (the viewer's mouselook control in the update) with a movement key down, the forward and back keys go **along the look direction**, the heading turned up or down by the body's pitch, the strafe keys stay horizontal, the up and down keys stay the world's vertical and add to the look's own, and the sum is normalised to the flight speed (a pitch adds no speed). Every other state (walking, running, jumping, flying with a third-person camera or with only the left button held, crouching, sitting, an autopilot) is yaw alone, as above, and the plain jump is unchanged; the pole handling above holds for the look too. **The jump key gives this item's take-off and nothing more** (until 2026-11-29 an older 8 m/s impulse was added with it and made the jump about 3 m).

**The jump and the step-up scale with the body (reading d)**: a jump's take-off speed is **sqrt(2 g x 0.5 L)**, a jump of 0.5 L (0.50 m at the middle sliders, 0.30 to 0.70 over
the range; a standing jump of 0.4 to 0.5 m, **unsourced**), against today's target of at least 8.4 m/s; the step-up is **0.33 L** (0.33 m at the middle, 0.20 to 0.46), against
today's 0.45 m for every avatar; a stair riser is 0.18 m at most (**unsourced**), so every built stair still works and a knee-high prim no longer does.

**The viewer's walk animation** (read in Firestorm's source, `llkeyframewalkmotion.cpp`): it multiplies the walk animation's playback rate so that the planted foot's speed matches the
avatar's, smoothed with a time constant of 0.1 s and changed by at most 2 a second; the multiplier is held to **at most 1.5** (and, from 1 m/s up, at least 0.1), and speeds above
8 m/s are treated as 8. **1.57 m/s and 3.14 m/s fall inside those limits** (they ask the animation to play slower than at today's walk, which the lower bound of 0.1 allows); the
owner checks the look in Part 3.

### 9. The push and the weight (S1), and every cap and guard

**Halcyon's own push and weight stay, with the real mass and a physical limit**; Jolt's `CharacterVirtual` push and weight stay off, because S1 showed they bound nothing.

| Constant or guard | Becomes |
| --- | --- |
| `PUSH_FORCE_PER_SPEED` (500 N per m/s) | **removed**: the shove's force is limited by the avatar's grip on the ground, **mu_s(avatar, ground) x m x g** (0.7 x 67.8 x 9.8 = 465 N at the middle sliders), a physical quantity; the shove still brings a prim to the avatar's speed and no faster |
| `PUSH_LEVER_SCALE` (0.25) | **a solver guard, kept**: the shove is one impulse per move where a real push is a contact force over time, and at the contact point itself it would spin a crate at 20 rad/s |
| `WEIGHT_MAX_SPEED_CHANGE` (1 m/s a move) | **a solver guard, kept**; the weight it bounds is the real m g (S1's candidate: a 2 kg board held to 0.9 mm, a stepped-on gram ball pinned) |
| `CONTROLLER_MASS` (0.001), `MaxStrength` 0 | **kept**: they keep Jolt's own push and weight off (S1) |
| `CHARACTER_DENSITY` (60 kg/m^3 of the capsule) | **removed**: the mass is item 7's |
| `TERMINAL_VELOCITY_GRAVITY` (55 m/s) | **removed**: the drag while falling gives 58 m/s (item 3) |
| the ground decay of a pushed avatar's velocity (2/s on the ground, 1/s in the air, "badly mimic drag") | on the ground **the foot's friction, mu_k g**; in the air **the drag** of item 3 |
| `JoltScene` `PlacementSpeedBound` and `PlacementWatchSteps`; the pose checks | **kept** (solver guards: an overlap after a placement is unphysical anyway) |
| `llApplyImpulse`'s cap of 20000 | **removed**: with real masses it stops a 1 m metal cube (7850 kg) at 2.5 m/s and breaks a script that scales by `llGetMass()`; Jolt's 500 m/s speed limit is the guard |
| `JoltActorFactory.MAX_ANGULAR_VELOCITY` (28 rad/s) | **100 rad/s** (item 5) |
| Jolt's default damping (0.02 and 0.05) | **0 under the air model**, kept for vehicles and for bodies out of it (item 3) |
| the vehicle limits of `VehicleDynamics.cs` | **kept** (vehicles are exempt) |

**`llPushObject` on an avatar** keeps its energy rule; the speed it gives is the impulse over the avatar's real mass, so a 70 kg avatar moves about seven times less than the
10 kg one did. Riding is unchanged (the hand check of riding must still hold with the real weight on a 1000 kg platform, a 50 kg raft and a 2 kg board: 79b).

### 10. How far Second Life is from reality: the comparison

Second Life's column is what earlier checks measured (briefs 72 to 76, physics/0005's amendments) or "not measured"; check `79-air-water` (Part 2) fills the air, water, wind and
roll rows when it runs. The real world's is item 1's (with its unsourced marks). "Last release" is v0.9.45 read from its constants; "today" is this branch's readings above.
Part 3 copies this table into the owner's hand checks.

| Quantity | Second Life | Real world | Halcyon last release | Halcyon today | Halcyon after |
| --- | --- | --- | --- | --- | --- |
| Mass unit of `llGetMass` | kg / 100 (measured) | - | kg | kg | kg (reading a) |
| Preset densities | 1000 for every preset (measured) | wood 350 to 1080, stone 2000 to 3000, steel 7700 to 7850, glass 2500, rubber 1000 to 1700 | stone 2400, metal 2700, glass 2500, wood 1000, flesh 1400, plastic 900, rubber 1100 | 1000 for every preset | item 2 |
| Friction | not measured | static above dynamic, a pair property | static then dynamic (PhysX), averaged | dynamic only, averaged | static and dynamic per pair, geometric mean |
| Wood box starts to slide on wood | not measured | atan(0.25 to 0.62): 14 to 32 deg | atan 0.6: 31.0 deg (from constants) | 30 deg | atan 0.5: 26.6 deg |
| Wood ball from 2 m on the terrain, bounce | not measured | unsourced | e 0.275: 0.15 m (from constants) | 0.175 m | e 0.387: 0.30 m (computed) |
| Spin limit | 62.8 rad/s (measured) | none | 28 | 28 | 100 |
| 0.2 m wood ball sent at 3 m/s on the terrain | not measured | stops in 1.4 v^2 / (2 C_rr g) | damping only (from constants) | 10.8 m in 10 s, still 0.73 m/s, skidding | stops in 12.9 m (C_rr 0.05, unsourced) |
| 1 m wood cube falls 200 m | not measured | 6.62 s (Cd 1.05, unsourced) | about 6.4 s (damping) | 6.52 s | about 6.6 s (S4: the model within 1% of the analytic fall) |
| A falling body's terminal speed | not measured | where 1/2 rho Cd A v^2 = m g | g / 0.02 = 490 m/s | 490, held at 500 | from the drag |
| Lift, the arrow's turn, Magnus, wind on objects | not measured (Part 2) | yes | none | none | the face model |
| Buoyancy in the sea, air buoyancy | not measured (Part 2) | Archimedes | none | none | Jolt's buoyancy fed by reading j; a gravity factor |
| Avatar mass | `llGetObjectMass` 0.9443 x height in its unit (measured); physics not measured | 55 to 80 kg (unsourced) | physics about 10 kg | physics about 10 kg, scripts 94.43 kg a metre | BMI x H^2: 67.8 kg at the middle sliders, for both |
| Avatar's push | not measured | the grip mu m g, about 400 to 550 N (unsourced) | 100 x the mass per move, no speed bound | 500 N per m/s, at most the avatar's speed | mu_s m g, at most the avatar's speed |
| Walk | not measured | Froude 0.25: 1.47 m/s at L 0.88 | 3.84 m/s asked | 3.86 achieved (viewer 3.2) | 1.57 m/s at the middle |
| Run | not measured | above Froude 0.5 | 7.68 m/s asked | 7.7 | 3.14 m/s |
| Fly | not measured | - | 15.36 m/s asked | 15.36 | 15.36 |
| Jump | not measured | 0.4 to 0.5 m (unsourced) | at least 8.4 m/s asked | the same (height not measured: 79b) | 3.14 m/s, 0.50 m at the middle |
| Step-up | not measured | riser at most 0.18 m, a step about 0.3 (unsourced) | 0.45 m | 0.45 (0.5 climbed) | 0.33 m at the middle |
| Avatar's terminal speed | not measured | 53 to 56 m/s (secondary) | 55 (clamp) | 55 (clamp) | 58 (drag) |
| `llApplyImpulse` cap | not measured | none | 20000 | 20000 | none (500 m/s speed limit) |

### 11. What content will notice (the upgrade note's text, written in Part 3)

- Every physical object's mass changes with its material: a stone object is 2.7, a metal one 7.85 and a wooden one 0.6 times as heavy as today; scripts that scale by
  `llGetMass()` are unaffected, **scripts that apply fixed numbers are unsupported** (decision 1).
- A force or torque a script stored from the old mass (an `llSetForce` hover) is wrong until the script sets it again, and a region restart does not rerun `on_rez`.
- `llApplyImpulse` has no magnitude cap any more; `llPushObject` moves an avatar about seven times less.
- An attachment's `llGetMass`, and `llGetObjectMass` of an avatar, answer the avatar's computed mass (about 68 kg at the middle sliders), not 94.43 kg a metre of height.
- Pushes, rolling, sliding, bouncing, walking speed and jumps change: a walk of about 1.6 m/s and a run of about 3.1 at the middle sliders, jumps of about 0.5 m where today's
  reached several metres (79b measures both), balls that roll to a stop and spin up to 100 rad/s, objects that stick until they slip.
- The step-up drops to about a third of the hip height (0.33 m at the middle sliders): prim stairs with tall risers can no longer be walked up.
- Light objects feel the air and the wind; avatars feel them only while falling, and fall at about 58 m/s.
- Physical objects float or sink in the sea by their material alone: hollow prims and linksets are not treated as enclosed, so a closed hull needs a scripted density or
  `llSetBuoyancy`. Objects in the water drift with the current.
- A scripted `llSetBuoyancy` overrides the physical buoyancy, and an object floating in the air by `llSetBuoyancy(1.0)` is moved by the wind unless its script opts it out.
- The viewer's physics panel now sets density, friction and gravity (decision 10).

### What this record supersedes in physics/0005

By name: the **push decision** ("An avatar's push is bounded") **and its review-fix amendment** (the weight's speed-change rule is kept, as a solver guard, under item 9); the
**density part of the units amendment** ("Every prim material has a density of 1000") **and that amendment's open unit decision** (reading a); the **avatar-mass amendment** (the
94.43 kg a metre law, reading b); and **the open question of the calling-prim leftovers amendment, its item 3** (decision 10). The rest of physics/0005 stands.

## Consequences

- Part 3 implements this record in three briefs, as the brief plans: 79a the world (materials, pairs, air, sea, rolling, the spin limit, the stored-data fixes, the viewer's panel,
  the hollow prim's mass), 79b the avatar (mass, push, gait, jump, step-up), 79c wind (the module, every plugin's field to the physics, borders, the sleep rule and cadence, the
  `hal` controls). Each writes its tests red first from the spikes that pass, updates `docs/upgrading.md`, the owner's hand checks and the `docs/compatibility` rows, and ends
  with an owner walk on the dev grid.
- Second Life content tuned around Second Life's gaps (no buoyancy, no drag, 1000 kg/m^3 for everything) behaves differently, on purpose; check `79-air-water` records how far.
- The physics costs more where things move: about 0.17 us a face a step for each body in the air model and nothing for a body asleep under the sleep rule (S6: 0.8 ms a step for 1250
  bodies at 2 m/s).

## For the owner

1. **Unsourced numbers**, each used as stated: the cube's 1.05 and the plate's 1.17 in a primary source (NASA gives the plate 1.28); Cf 0.005; the hip-to-stature 0.53; every
   restitution; the friction of stone, flesh, plastic, the terrain and the avatar's shoes; C_rr other than metal's and rubber's; the BMI weights 12, 5 and 3; the standing jump, the
   stair riser and the comfortable step; flesh's density; Sawicki's C_L and the WHO classes as recalled (to re-read); Second Life's gravity multiplier range (recalled).
2. **The hip height does not keep 0.53 of the height across the sliders** (item 8): the skeleton gives 0.49 to 0.62, 0.573 at the middle. Recommended: the skeleton's L, since it is
   what the viewer animates; the alternative is L = 0.53 H whatever the legs look like.
3. **The spin limit**: 100 rad/s at one collision step (recommended: Second Life's 62.8 has the same residual tunnelling), or 200 at two steps for about 50% more of Jolt's step.
4. **The currents' default** (item 6): Zephyr's 1 to 3 m/s is strong for a sea; recommended low like the wind, and configurable.
5. **`hal`-only functions under phlox ADR 0010** (reading i): the controls of item 6 need new functions that have no `iw` original. ADR 0010 defines `hal` names only as compiler
   aliases of `iw` ones, and its guard test lists any `hal` name the 2018 branch did not have; a `hal`-only function cannot be added cleanly without amending it. Recommended: amend
   ADR 0010 so that a new function may be defined under its `hal` name alone, with no `iw` alias; no `iw` name is added either way. Whether `llWind` gets a `hal` spelling is part of the same call.
6. **Plastic at 1200** (acrylic, sourced) rather than the spike's 1050 (ABS, unsourced).
7. **The gravity multiplier as a weight trim that buoyancy ignores** (item 2), and an object with a multiplier of 0 resting on the sea's surface.
8. Found on the way, not decided here: JoltPhysicsSharp 2.23's `BodyInterface.ApplyBuoyancyImpulse` does nothing (S5); a 20-box stack jitters at one collision step and the height
   field slows small fast balls (S2), both pre-existing.

## Evidence

- Spike code, `tests/Halcyon.Physics.Tests/Spike79/` (all `[Explicit]`, category `Spike79`): `S1RealPush.cs`, `S2SpinLimit.cs` and `S2SceneStack.cs`, `S3StaticFriction.cs`,
  `AirModel.cs` and `S4Air.cs`, `S5Sea.cs` and `S5BuoyancyCall.cs`, `S6Wind.cs`, `HalcyonBefore.cs`, `SpikeWorld.cs` (the bare world), `ApiSurface.cs` (what the binding exposes).
  Run one with `mise exec -- dotnet test tests/Halcyon.Physics.Tests --filter "FullyQualifiedName~Spike79"` and a detailed console logger; each prints its numbers.
- The commits of brief 79 part 1 on its branch, one per spike and per section of this record.
- The last release's constants: tag `v0.9.45`, `InWorldz/InWorldz.PhysxPhysics/Material.cs`, `PhysxActorFactory.cs`, `PhysxCharacter.cs`.
- The visual parameters and the skeleton: the `avatar_lad.xml` and `avatar_skeleton.xml` LibreMetaverse ships; `AvatarAppearance.SetHeight`; Firestorm's `llkeyframewalkmotion.cpp`.

## Amendment 2026-11-25: what implementing the world found (brief 79a)

Recorded where the implementation met the record. Decisions the owner has not taken are marked.

- **Minimum density is 0.1.** A cube of 0.1 kg/m^3 is finite and stable under the air model (it rises and settles at about 3.9 m/s), so item 2's condition is met: `llSetPhysicsMaterial` accepts 0.1 to 22587.
- **A body with a weight trim of 0 in the sea is not held on the surface (does not reproduce; for the owner).** Item 2 expects it to rest on the surface "with no draft (the buoyancy goes to nothing as it surfaces, so it is not thrown out)". Built as item 4 says, it
  reaches the surface at the speed the water's drag allows (3 to 4 m/s for a 0.5 m wooden block), has no weight to stop it, and leaves the water and goes on up. Not tuned. **Open:** leave it (a weightless thing flies off, as in the air today),
  bound the speed it leaves the sea at, or give a trim of 0 a floor.
- **Jolt scales the buoyancy of its own call by the body's gravity factor**, which holds the weight trim and the air's buoyancy, so item 4's call would have made the sea's buoyancy depend on both. The factor is 1 for the call.
- **Rolling resistance of a custom material is 0.005** (wood's): it has no preset to take a value from and 79a adds no stored field (per-object coefficients are the wind brief's). A body keeps the contact that carries most of its weight, not every contact (N is not known per contact).
  The terrain's height field slows a small fast ball more than C_rr 0.05 does (S2's pre-existing finding), so "stops in 12.9 m on the terrain" in the comparison table is the formula, measured on a floor of a prim. A hollowed sphere is a compound of hulls and rolls on its facets, so its 5/3
  is checked as the shell's inertia plus the solid ball's law.
- **The mass of a hollow prim is measured from its own mesh** (volume, centre and inertia), not scaled from its hulls: a hollow ball has a shell's inertia (item 5's 5/3 needs it).
- **Item 2's friction of `llSetPhysicsMaterial`:** the record says it sets the dynamic value "as today and the static one to the same"; the code sets the static value to the friction and the dynamic one to a 1.75th of it (and `llGetPhysicsMaterial` reads the static one back). Left as it is. **Open:** whether the sliding value should be the argument too.
- **Stored data (brief 79):** the object XML of an archive, of the assets inside one and of the inventory fallback already carried the physics blob (the part's public `SerializedPhysicsData`), so no additive element was needed; the gap that was real is the phantom one (a prim that is not physical and goes phantom lost its
  body's properties), fixed. 79a adds no new `ProtoMember`.
- **Cost (item 3, S4):** the face model is 1.8 us a six-faced body a step measured in the scene (1.8 ms a step for 1000 bodies), as S4 found; one more mesh is made for each distinct hollow shape.

## Amendment 2026-11-25: what implementing the wind found (brief 79c)

Recorded where the implementation met the record. Decisions the owner has not taken are marked.

- **The sleep rule had to be built, not only tuned.** The prim's sync returned early for a body that had been asleep two steps, so the air never touched a sleeping body and no wind could wake one. The rule is the wake check: a sleeping body is woken when 1/2 rho Cp A_max |w|^2 is over mu m g (the pair with the terrain; C_rr m g for a round body; for a body in the sea the current, the sea's density and its weight less the sea's push), looked at again after 2 s or when the wind at the body has moved 0.25 m/s since the last look. A_max is the largest of the faces facing one of the body's six axis directions (each face weighted by the square of its share of the direction) and a round body's frontal circle. Reproduced S6: 1250 bodies at 2 m/s, nothing resting moved; at 20 m/s light boxes moved 5.7 m on average (S6: 5.9), wooden ones 0.04 m, balloons 128 m (S6: 114). A whole step with the rule 0.83 ms and 7.81 ms with every body kept awake (S6: 0.8 ms of checks and air against 3.9 ms).
- **The load cadence.** Faces' forces every 1, 2, 4 or 8 calls as an impulse of the time those calls came to (each body has its own phase, by its body's number); the interval doubles when the mean of the physics simulate times over 66 frames (about a second) is over 15 ms and halves when it is under 7.5 ms. The measurement that sets the half-budget hysteresis: 1000 falling boxes cost 5.93, 4.39, 3.94 and 3.63 ms a whole step at 1, 2, 4 and 8, so halving costs at most 1.5 ms, inside the 7.5 ms margin. A balloon drifts 0.5% differently at 8 than at 1 (S6: 2.7%) and a falling sheet 13% (S6: 13%). A body in the sea applies every step. The interval is the gauge `halcyon.physics.air.interval` of a new meter `Halcyon.Physics` (there was no physics metrics class).
- **A body that does not feel the wind is out of the air and not out of the sea.** The record says only that it is out of "the whole air model" with Jolt's damping kept. It still floats and drifts (the sea is a separate model, with its own water drag control); vehicles remain the only bodies out of the sea. **For the owner to confirm.** *(Replaced by brief 81, 2026-11-25: the controls "feels the wind" and "Magnus" and the water drag switch became the bits of one fluid model, one group of bits for the air and one for the liquid; every air bit off is the case this bullet describes, every liquid bit off is a body out of the sea. See "Amendment 2026-11-25: the fluid model is a set of bits (brief 81)" below.)*
- **The controls' ranges and storage.** The new members are nullable (an absent field is null, the default; member 35, the Magnus switch, was retired by brief 81 and member 32 became a mask); the multiples take 0 to 100, C_rr 0 to 1, a negative number gives an override up (the constant `HAL_DEFAULT` is -1.0), a value that is not a number changes nothing. The water drag multiple scales both of the sea's drags (the faces' in seawater and Jolt's two terms); the pressure and skin friction multiples are the air's only. The sleep rule uses the pressure multiple.
- **Every plugin's field reaches the physics.** `ConfigurableWind` and `SimpleRandomWind` send one field as the ground and aloft, a zero array for the currents and zero ranges and tops (a vehicle that reacts to wind or currents needs all five arrays): **a vehicle under them now gets that plugin's wind**, it got none. `ConfigurableWind`'s own defaults (a mean of 5 and a variation of 5) are unchanged and reach the objects now; **owner to decide** whether they come down to Zephyr's.
- **Zephyr's defaults** are a mean of 1.5 and a variation of 0.4 m/s (measured 1.03 to 1.97 over the cycle); the currents are `avg_water_strength` and `var_water_strength`, 0.2 and 0.2 (0 to about 0.4). **Owner accepted the low default for the currents (decision 15's reading).** The spiked sea currents (S5) were 0.5 m/s.
- **The operator's control** is a route of a running region and its CLI commands, not stored, applied at the model's next update; **scripted local sources of wind are not built.**
- **Names.** Fourteen `hal` functions and one constant (twelve functions and eight constants after brief 81, table indexes 578 to 589), defined under their `hal` names alone; the guard test of the compiler holds the four rules of the phlox ADR 0010 amendment; the `iw` names are deprecated in the script documentation only. Nothing reads the wind but `llWind`.
- **Region borders:** the step in a balloon's wind at a border is recorded, not fixed (decision 14).
- **Cost:** within what item 6 assumed (0.8 ms for 1250 bodies at 2 m/s); no stop was needed.

## Amendment 2026-11-25: the weight guard is 0.5 m/s (brief 79b)

Item 9 keeps `WEIGHT_MAX_SPEED_CHANGE` at 1 m/s a move, on S1's result that the guard held a 2 kg board to 0.9 mm under a 70 kg avatar. S1 ran before 79a gave the terrain a restitution (0.3) and the preset materials theirs. On the base with 79a merged the 1 m/s guard no longer holds: the weight impulse of a 70 kg avatar on a light prim reaches the guard's 1 m/s against the ground, which is Jolt's minimum approach speed for restitution (the default `MinVelocityForRestitution`, 1 m/s, which Halcyon does not change), the contact bounces and the board is pumped through the terrain. Measured (a 2 kg board of 1.4 x 1.4 x 0.02 m under a standing and then walking 70 kg avatar, and a 0.3 m ball of 1 g stepped on at 1.4 m/s; the board's restitution is the pair's, by the geometric mean):

| Guard, m/s | Restitution 0 | 0.1 | 0.5 |
| --- | --- | --- | --- |
| 0.5 | board held, ball down 0.29 m/s | held, 0.30 | held, 0.65 |
| 0.9 | held, 0.30 | held (0.9 mm walking), 0.51 | sinks 0.56 m standing, 5.9 m walking; ball 1.26 |
| 1.0 | held, 0.29 | pressed 35 mm standing, sinks 0.33 m walking; ball 1.43 | pressed 2.7 mm standing and 32 mm walking; ball 1.33 |
| 1.1 | held, 0.29 | sinks metres, ball 1.53 | sinks metres, ball 1.43 |

With the pair's restitution at zero the guard does not matter (every row holds); with any restitution the board holds only well below the threshold. **The guard is 0.5 m/s**, a solver guard tied to that threshold, not to a physical quantity: a prim of 21 kg or more still takes a 70 kg avatar's whole weight in a move. At 0.5 the 2 kg board (restitution 0.1 and 0.5, standing and walking), 50 and 1000 kg boards, rides of a 1000 kg and a 50 kg platform, a 50 kg raft in the sea and light balls and boxes pushed no faster than the avatar all hold. The shove limit is the avatar's own static friction (the shoes' 0.7, as the 465 N of item 9 is computed), not its pair with the terrain.

## Amendment 2026-11-25: the fluid model is a set of bits (brief 81)

The text above is unchanged except for the pointers marked in the 79c amendment. This section replaces item 6's "feels the wind", "Magnus" and "water drag" controls (members 32, 35 and 36 of the table there) before any of them shipped. Owner, 2026-11-25: "I prefer enumeration or bit masks over simple Boolean values; allows more expressiveness", and one pair of functions must serve the air and the liquid alike, not a pair for each; the shape below follows.

- **One pair of functions, in the pattern of `llSetStatus` and `llGetStatus`.** `halSetFluidModel(integer flags, integer on)` switches only the bits it names on (TRUE) or off (FALSE) and leaves every other bit; `integer halGetFluidModel(integer flags)` is TRUE when every named bit is on (also FALSE for no bit and for a bit that is not defined). "Fluid" is this record's own word for the medium.
- **The bits**, single bits with constants `HAL_FLUID_*`: air: `AIR_WIND` 1 (the wind's push), `AIR_DRAG` 2 (the faces' pressure and skin friction: drag, lift, the torque), `AIR_BUOYANCY` 4, `AIR_MAGNUS` 8; liquid: `LIQUID_CURRENT` 16 (drifting with the liquid's own velocity), `LIQUID_DRAG` 32 (the faces' drag in the liquid and Jolt's own liquid drag terms), `LIQUID_BUOYANCY` 64. The same three effects for the air and for the liquid. **Bits are only ever added: a bit's value and meaning never change and are never reused.** There is no "all" and no "none" constant and no function that sets an absolute mask: an absolute mask with an "all" default is baked into every compiled script as a constant, and a bit added by a later release would be off for every old script that set it. A script that wants everything off names the bits it knows.
- **Stored: the bits switched off** (member 32, a nullable integer; it was a nullable boolean while unreleased, and member 35 is retired). Absent means none off, so a bit added later, like one never touched, is on for every object stored before it. A test reads an object stored with the wind off by code that defines one more bit and finds the new bit on.
- **Semantics.** Each bit switches only its own effect. Jolt's own air damping (0.02 and 0.05) applies exactly while `AIR_DRAG` is off, so the drag is never counted twice and never missing; every air bit off is the former "out of the air model", every liquid bit off is, new, a body that is not buoyed, not dragged and not carried by the sea. A body that is not round has no Magnus whatever the bit says. A scripted buoyancy overrides the physical buoyancy in both media (reading f); vehicles stay exempt from all of it. A bit that is not defined is ignored on a set.
- **What each bit does alone was measured** (`JoltPrimTests.FluidBits`). Drag alone is a terminal speed in still air; air buoyancy alone floats a balloon (gravity factor near 0) with Jolt's damping; Magnus alone curves a spun ball; liquid drag alone sinks a stone that is not buoyed at the water's terminal speed; liquid buoyancy alone floats a block, which bobs for as long as it is watched because nothing damps it. **The wind and the current act through the faces' drag**, because the flow's velocity is an input of the drag (the faces' force is against their velocity relative to the flow): with `AIR_WIND` on and `AIR_DRAG` off nothing pushes the body, and `LIQUID_CURRENT` without `LIQUID_DRAG` carries nothing. With the wind off and the drag on the air is still air. **`LIQUID_DRAG` could be switched apart from `LIQUID_BUOYANCY`** although Jolt's drag terms ride inside its buoyancy call (item 4): the call's buoyancy is the density it is fed (a ratio of 0 is no buoyancy and leaves the drag terms) and its drag terms are arguments of their own (0 is no drag and leaves the buoyancy), so each bit goes through its own argument; a scripted buoyancy still skips the call as before, so Jolt's drag terms are not applied to it.
- **The liquid drag multiple** is `halSetLiquidDrag` / `halGetLiquidDrag` (was `halSetWaterDrag`, stored member 36 unchanged), for consistency with the bits. No alias: none of the old names shipped.
- **ConfigurableWind's defaults fall to Zephyr's** (owner, 2026-11-25; the 79c amendment left it for the owner): `avg_strength` 1.5 and `var_strength` 0.4, one constant each shared with `ZephyrWind`, because the plugin's field now reaches every light object. A grid that set its own values keeps them. `SimpleRandomWind`'s `strength` of 1 gives components of -1 to 1 and a speed of at most 1.42 m/s, under Zephyr's high end of 2 m/s, and is unchanged.

## Amendment 2026-11-25: corrections where measurement showed the text wrong (brief 81)

The text above is unchanged; where it disagrees with this section, this section rules. Each is a place where building or measuring showed the record's words wrong, with the owner's decision where there was one.

- **(a) A gravity multiplier of 0 in the sea does not rest on the surface.** Item 2 expected an object with a multiplier of 0 to rise and rest on the surface with no draft. It rises out of the water and flies on, as a weightless body does in the air (79a measured it; see its amendment). **Owner decision: it stays as built.**
- **(b) `llSetPhysicsMaterial`'s friction.** Item 2 says the call sets the dynamic value "as today and the static one to the same", both equal to the friction. As built, the static value is the friction and the dynamic value is the friction divided by 1.75, and `llGetPhysicsMaterial` reads the static value back. **Owner decision: it stays as built.**
- **(c) The "OAR gap" did not exist.** Brief 79 expected the physics data of an object to be missing from an OAR. `SerializedPhysicsData` is already serialised in the object XML of an archive, in the assets inside an archive and in the inventory fallback. The round-trip gap that was real is the phantom one (a prim that is not physical and goes phantom lost its body's properties), fixed in 79a. The sentence of "Stored data" that speaks of "the OAR and phantom round-trip gaps" is to be read that way.
- **(d) The "before" jump numbers.** "Halcyon before" gives a jump's height as depending on how the simulator repeats the target and leaves it to be measured. Measured in 79b: today's jump height depends on **how long the jump key is held**, from 0.01 to 0.36 m at the peak; there is no single height to compare the new ballistic jump with.

## Amendment 2026-11-25: corrections from the review of the realistic physics (brief 82)

The text above is unchanged; where it disagrees with this section, this section rules.

- **(a) Jolt's speed limit does not bound an avatar.** Item 9 says of `llApplyImpulse`'s removed cap that "Jolt's 500 m/s speed limit is the guard", and the "Halcyon after" cell of item 10's last row repeats it. That holds for a body. An avatar moves through Jolt's character controller, which has no such limit, and an attachment's impulse reaches it: an impulse of 1e9 N s put a 70 kg avatar 428 km up after one step (review finding F4). **The avatar is now held to 500 m/s in `JoltCharacter`** (`MAX_SPEED`, a solver guard): the velocity an impulse or a constant force adds, the impulse velocity it keeps and the sum of everything that moves the avatar are each limited to 500 m/s, and a value that is not a number is ignored.
- **(b) `halSetStaticFriction(HAL_DEFAULT)` gives the override up.** Item 6's table says the static friction defaults to the dynamic one, and `HAL_DEFAULT` returns the other controls to their defaults. Built so, a negative argument was clamped to 0 and made the prim custom with no static friction (review finding F15). Any negative number now sets the static friction to the dynamic value; the material stays a custom one, since a preset's own static value would resolve again at every load.
- **(c) A control set on a prim that is not physical asks for the object to be saved.** The control was kept (item 6: "a control set while the body is not physical is kept for the day it is") but only a physical body asked for persistence, so a restart before anything else saved the group lost it (review finding F19). It now asks either way.

## Amendment 2026-12-04: the last release, measured

The text above is unchanged; where it disagrees with this section, this section rules. "Halcyon before" (the last release, "read from its constants; PhysX is not run here") and the "Halcyon last release" column of item 10 were read from v0.9.45's constants. On 2026-12-04 v0.9.45 was built from its tag and run on the same machine as Halcyon 10, through the same headless harness. The method, the raw data and the limits are in the comparison's own record, whose tables have the same rows from both versions.

**How each source is labelled, as in ADR physics/0005:**
- **Measured** means one of three sources:
  - *rig*: the engine in process with a fixed or jittered step, six runs, min / median / max
  - *in-world*: an LSL probe on a running region
  - *viewer*: a headless viewer's controls
- **Recalled** means still read from constants, because nothing measured it.

The last column is Halcyon 10 measured the same way, as a check of "Halcyon after".

| Quantity | Last release, as item 10 had it | Last release | Halcyon 10, measured the same way |
| --- | --- | --- | --- |
| Mass unit of `llGetMass` | kg | **Measured** (in-world): kg, a 0.5 m wood cube 125. A prim that is not physical answers 1.0 whatever it is | kg; the real mass, physical or not |
| Preset densities | stone 2400, metal 2700, glass 2500, wood 1000, flesh 1400, plastic 900, rubber 1100 | **Measured** (in-world, from the masses of 0.5 m cubes): exactly those, and light 1000. A 1 m wood cube is 1000 kg (rig) | item 2's: stone 2700, metal 7850, glass 2500, wood 600, flesh 1050, plastic 1200, rubber 1150, light 2500 |
| Wood box starts to slide on wood | atan 0.6: 31.0 deg (from constants) | **Measured**: 44 / 45 / 45 deg (rig; stone 42 to 43, metal 38, rubber 45 to 46); 45 deg in-world. The constants under-read PhysX's static friction by 13 degrees | 27 / 27 / 28 deg (rig), 25 in-world (item 2: 26.6) |
| Wood ball from 2 m on the terrain, bounce | e 0.275: 0.15 m (from constants) | **Measured**: 0.13 / 0.18 / 0.21 m (rig), 0.18 in-world | 0.27 / 0.28 / 0.32 m (rig), 0.29 in-world (item 2: 0.30) |
| Spin limit | 28 | **Measured**: 28 (rig) | 100 |
| 0.2 m wood ball sent at 3 m/s on the terrain | damping only (from constants) | **Measured**: 18.8 m in 10 s, still 1.62 m/s, **rolling without skidding** (16.1 rad/s on 0.1 m) (rig); in-world 18.5 m in 10 s and 38.4 m before the probe stopped watching | 3.8 to 4.3 m, stopped (rig); 4.2 to 4.4 m, stopped in about 5 s (in-world) |
| 1 m wood cube falls 200 m | about 6.4 s (damping) | **Measured**: 6.53 s, 59.8 m/s at the ground (rig) | 6.64 s, 55.6 m/s (item 3: about 6.6 s) |
| A falling body's terminal speed | g / 0.02 = 490 m/s | **Recalled** for the terminal speed (not reached in these falls). **Measured: no speed limit at all.** An impulse of 600 m/s kept 598.5 m/s after 0.1 s (rig), and a velocity of 5000 m/s asked in-world gave 4767 | from the drag, under Jolt's 500 m/s (600 asked: 500, then 441 after 0.1 s) |
| Lift, the arrow's turn, Magnus, wind on objects | none | **Measured** none: a ball spun at 30 rad/s flies straight, and an arrow's axis never turns (in-world) | a spun ball curves 1.8 m in 1 s; the arrow is within 9 deg of its flight after 0.2 s |
| Buoyancy in the sea, air buoyancy | none | **Measured** none: wood, hollow wood, plastic and stone all sink to the bottom (in-world) | wood and hollow wood float with 0.57 of their height under; plastic and stone sink |
| Avatar mass | physics about 10 kg | **Measured**: `llGetObjectMass` of the avatar 9.81 at agent height 1.70 (in-world) | 47.3 for the headless viewer's default appearance (its BMI held to 15) |
| Avatar's push | 100 x the mass per move, no speed bound | **Measured**: a walking avatar sent a 1 m wood cube (1000 kg) off at 7.3 to 12.8 m/s, **faster than itself** (3.9 m/s), 7.4 to 30 m (rig). The viewer moved a 0.3 m ball 10.5 m and the cube 4.3 m | a ball at most at the walk's speed, the cube held |
| Walk | 3.84 m/s asked | **Measured**: 3.84 m/s (viewer), 3.87 to 3.99 (rig) | 1.53 (viewer, agent height 1.77), 1.50 (rig) |
| Run | 7.68 m/s asked | **Measured**: 7.68 m/s; it drops to 3.84 at a region border ([crossings.md](../../crossings.md)) | 3.06, 3.00; kept at a border |
| Fly | 15.36 m/s asked | **Measured**: 15.36 m/s | 15.36 |
| Jump | at least 8.4 m/s asked | **Measured**: viewer, key tapped 2.42 m (8.3 m/s up) and held 4.97 m; rig 2.66 and 6.08 m | 0.49 and 0.50 m (viewer), 0.46 (rig) |
| Step-up | 0.45 m | **Measured**: every step from 0.2 to 0.5 m climbed (viewer and rig) | 0.2 to 0.4 climbed, 0.5 not |
| Avatar's terminal speed | 55 (clamp) | **Measured**: 55.0 m/s falling from 400 m (rig) | 49.5 m/s at the end of the same fall (the rig's avatar) |
| `llApplyImpulse` cap | 20000 | **Recalled** (not measured) | none |

## Amendment 2026-12-07: the car's turn on the ground is tighter than the last release's, and stays so (brief 123, item A7)

The text above is unchanged; where it disagrees with this section, this section rules. The amendment of 2026-12-04 measured the car preset's circle on the terrain at 22.4 m across (22.1 to 26.5), 0.70 rad/s on the last release and 19.7 m, 0.81 rad/s here, with the same `VehicleDynamics` table and motors and the same material pair; the straight run was the same on both (86.4 and 87.1 m in 10 s).

- **The cause, verified.** The vehicle code is the same on both engines, so the difference is the engine's contact. A vehicle's turn about the vertical, with the angular motor's torque and the angular friction timescale fixed, is held against by the ground's friction on the footprint. The same car with no friction at all turns at 0.95 rad/s on Jolt, with item 2's coefficient (0.45) at 0.83 rad/s, and a coefficient that would give the last release's circle (about 0.70 rad/s) shortens the straight run by 1.4%. Jolt's contact friction resists a turn about the vertical less than PhysX's did, and no coefficient of the pair table mends that without spoiling the straight run.
- **Decision (the owner): nothing is added to make up for it.** A turning resistance about the contact's normal, with a fitted factor of 2 on the pair's friction, was built and measured (circle 22.8 m at 0.69 rad/s and 23.7 m at 0.66 rad/s, the straight run unchanged) and removed: no magic factor in the physics. A car on the ground turns in 19.04 to 19.39 m at 0.81 to 0.83 rad/s (the two ways the rig drives it), where the last release's circle was 22.4 m at 0.70 rad/s. The straight run is held within 1% of the last release's (`JoltPrimTests.TheCarsStraightRunKeepsTheLastReleasesDistance`) and the circle is pinned at today's figures as a recorded known difference (`TheCarsCircleOnTheTerrainIsTighterThanTheLastReleasesAndIsRecordedAsSuch`, `BaselineCarCircle`).
- **Planned.** More realistic vehicle physics are planned, and the car's turn on the ground is one of the points it is to settle: a vehicle's resistance to turning should come from a real contact model and not from a factor. It was recorded as a known difference of the comparison of 2026-12-04 (its difference 2).
- **What a script sees.** Nothing differs from 10.0.x here: a vehicle on the ground turns as it did in 10.0.

## Amendment 2026-12-29: a body sleeps only when it is still

Jolt puts a body to sleep when three points of it have each stayed within a sphere for half a second (the time and 3 cm/s give a sphere of 15 mm), whatever its speed is at that moment, and then sets its speed to zero. A body that turns round does stay so near one place: at an acceleration of 0.48 m/s^2, a ball's on a slope of 7 %, for about half a second, and on a gentler slope for longer. A ball pushed up a slope of 3 % slept at its highest point at 14 of 16 speeds tried, and nothing held it there.

A body has Jolt's leave to sleep (`Body.AllowSleeping`) only while its speed is under 5 mm/s and its spin under 0.01 rad/s, looked at after each step; Jolt starts its half second afresh when the leave is given, so a body sleeps when it has been still for that long. A body that gathers speed at 0.02 m/s^2 or more is not still for so long; one that gathers less, as a ball on a slope that its rolling resistance all but balances, may sleep. A body that has not got 5 mm away in 256 steps (4 s) may sleep though it is not still, so one that trembles, sways or turns where it is does not cost the region a body for ever. A vehicle that asks to stay awake does so as before.

Waking a body after Jolt had put it to sleep, with the speed it had, was tried and left: the contacts of a stack of eight boxes start from nothing then, and each waking shook the stack at up to 10 cm/s. Left awake, its sway of 18 mm/s dies away by itself, and it sleeps after about 5 s.
