# 0008. The avatar is a body in the world

- Status: Accepted 2026-11-28
- Date: 2026-11-27 (proposed); 2026-11-28 (accepted)

## Context

On 2026-11-27 the owner saw a physical object push an avatar in Second Life. In Halcyon it does not, and the reason is in the design, not in a number:

- The avatar is a Jolt `CharacterVirtual`, which is not a body: it moves only where `JoltCharacter.Move` sends it.
- The capsule that prims collide with, its inner body, is kinematic and is placed at the controller's position after each move. To the solver it has infinite mass: a prim bounces off the avatar as off a wall.
- `JoltCharacter.OnControllerContact` turns off Jolt's own push both ways (`CanReceiveImpulses`, `CanPushCharacter`). ADR physics/0005 recorded this on purpose ("the prim hits an immovable avatar, as a falling prim should"), and check 20 of `docs/physics-validation.md` says "the avatar is not knocked over".
- **The avatar has no momentum of its own.** Each move its velocity is rebuilt from what the viewer asks for, gravity, the decaying script push `_vForces` and the constant force. Nothing carries the speed it reached into the next move, and no contact friction acts on it.

Only one direction of contact exists: the avatar pushes prims (`KickOrRideOnPrim`, limited by the foot's grip, ADR physics/0007 item 9) and other avatars (`_pushedBy`, a displacement equal to the walker's overrun whatever the masses). The owner's walk of 2026-11-22 has six notes with this cause: a still avatar slides down every slope (and crouches on a prim slope); a ground sit slides too; flying at speed and then falling keeps no momentum; the box stack will not budge and "the interactions should feel real, with physical items and avatars moving per mass, impact, and friction"; the elevator jitters; and flying that touches the ground turns into a walk.

### The owner's decisions (2026-11-27)

1. In 10.0, as part of the realistic physics of ADR physics/0007.
2. The design follows the standing rules of ADR physics/0007 (decisions 1 and 2: real SI behaviour wins over Second Life's numbers and over inherited behaviour) and "the interactions should feel real". This supersedes ADR physics/0005's immovable avatar and check 20's wording.
3. Not in scope: wind on a standing, walking or flying avatar (physics/0007 decision 12 stays; a contact is not wind), toppling or ragdolls (the capsule stays upright and is pushed, never knocked over), vehicles, tuning the flight controls, the gait, the jump and the step-up, the shove's numbers except the airborne case, and any crossing code.

## What the spikes found

Each spike is `[Explicit]` test code in `tests/Halcyon.Physics.Tests/Spike79d/` (category `Spike79d`), run against the native Jolt of JoltPhysicsSharp 2.23 at Halcyon's 15 ms step with the avatars moving every other step, as the region moves them. **None changes production code**: every candidate is put on the production `JoltCharacter` from the test, through a second subscriber to the physics system's contact callbacks and through the character's private fields between frames (`Rig.cs`). The bodies are 70 kg (the brief's middle case; the middle sliders give 67.8), 22.7 kg (every slider at its minimum) and 166.3 kg (at its maximum). The pair restitution of the test prims (wood's 0.5) with the avatar's shoes (0.15) is the geometric mean, 0.274. Numbers are as measured on 2026-11-27 on this branch.

**D1. How a prim's impulse reaches the avatar: option (a), the contact callback, meets the numbers; (b) and (c) lose.**

*Today* no hit moves the avatar, whatever its mass and speed, and every prim bounces as off a wall (a 1000 kg box at 1 m/s stops dead).

*Option (c), Jolt's own controller push* (`CanPushCharacter` on, the controller given the avatar's mass): a 10 kg box at 5 m/s carries the 70 kg avatar 13.3 m at the box's own speed for as long as it moves (an infinite-mass push), and a 1 kg ball at 10 m/s does nothing (it bounces off the inner body before it reaches the controller). It ignores both masses, as S1 of physics/0007 found it does the other way.

*Option (a)*: prims keep hitting the kinematic inner body. In the contact callback the rig reads, for each manifold of a dynamic prim with an inner body, the normal n from the prim into the avatar, the prim's velocity at the touching point less the step's gravity (physics/0007 S3's trap), and the avatar's own velocity; after the step it makes one exchange per avatar and prim (the strongest manifold of the step). The rule is item 1's below. Measured against (1 + e) m_p v / (m_p + m_a):

| Hit (on a standing avatar) | Expected avatar dv, m/s | Measured | Prim after, expected / measured | Momentum before / after, N s |
| --- | --- | --- | --- | --- |
| 10 kg box at 5 m/s, 70 kg | 0.796 | 0.795 | -0.573 / -0.572 | 50.0 / 49.9 |
| 100 kg box at 2 m/s, 70 kg | 1.499 | 1.498 | then carried, see below | 200 / - |
| 1000 kg box at 1 m/s, 70 kg (under 1 m/s: e is 0) | 0.935 | 0.935 | carries the avatar 0.97 m | - |
| 1 kg ball at 10 m/s, 70 kg (it reaches the avatar at about 9.6, slowed on the ground) | 0.179 | 0.163 | -2.56 / -1.81 | 10.0 / 9.6 |
| 10 kg box at 5 m/s, 22.7 kg | 1.948 | 1.945 | 0.578 / 0.577 | 50.0 / 49.9 |
| 10 kg box at 5 m/s, 166.3 kg | 0.361 | 0.361 | -1.008 / -1.005 | 50.0 / 49.9 |
| 1 kg ball at 10 m/s, 166.3 kg | 0.076 | held (12.7 N s is within its grip over the step, 17.1) | bounces | - |
| 100 kg ball of wood rolled in at 2 m/s, 70 kg | 1.32 (e 0.12) | 1.114 (it reaches the avatar slower, on its lower curve) | - / 0.68 | - |

At 45 degrees (a ball off the avatar's axis, a box moving across its face) the avatar's dv along the normal matches as closely; a glancing ball keeps 7.3 of its 10 N s along its path, the rest going into the ground and into the friction of the touch, which the avatar does not receive (it is a wall for friction). The slide after a hit on the ground decelerates at the foot's mu_k g (0.042 m measured where v^2 / (2 mu_k g) is 0.054; 0.293 where 0.322).

Three forms of (a) were tried and lost before the rule held:
- *The avatar's speed in the exchange taken from its reported velocity.* That velocity carries what a move achieved beyond its command; a prim pressed into the controller is pushed out of it by Jolt's penetration recovery, which reads as speed the avatar already has. A 1000 kg box at 1 m/s gave 1.64 m/s and carried the avatar 1.46 m for nothing. The avatar's own state (`_vForces + _vGravity +` the command) is used instead.
- *The inner body moving with the avatar's velocity between moves* (a kinematic velocity, with the avatar's own move into a prim made a sensor contact): worse, the avatar left behind or not moved at all by 100 and 1000 kg boxes.
- *The prim's speed set absolutely* to its speed before the step less J / m_p: that also takes away the friction the solver gave the prim on the ground in the step, so a pressed prim with friction pushed the avatar it should not (below). The correction is additive.

*Option (b), a dynamic inner body*, was not built: (a) met the numbers first, as the brief orders. It would put the exchange inside the solver but would also give the avatar's own moves a reaction (the inner body moved into a crate pushes it, unbounded by the grip: the shove ADR physics/0005 removed), and it would need the avatar's grip on the ground in the solver as well.

*The rule of no feedback* holds: walking at 1.57 m/s into resting crates of 10, 32 and 300 kg gives no backward velocity at all with the rule; without it the avatar is kicked back at 0.22, 0.58 and 1.43 m/s. The crates are pushed exactly as today (2.60, 2.53 and 0.00 m).

*Presses.* A frictionless 10 kg box pressed by a script's constant force holds the middle avatar at 300 N and pushes it at 600 N (grip 480 N); the light avatar (grip 156 N) is pushed at 300 N; the heavy one (1141 N) holds to 600 N and is pushed at 1500 N. A 50 kg box of wood, whose own static friction on the terrain is 268 N, holds the middle avatar at 300 and 600 N (268 + 480 is more), and at 1000 N the two move together at 3.6 m/s^2 against (1000 - 219 - 412) / 120 = 3.07; at 1500 N 14.4 m/s after 2 s against 14.5. Two parts of the rule are needed for this: the press is reduced by the prim's own friction on what it rests on (the callback sees the step's forces in the prim's speed, not the friction the solver applies afterwards), and the prim's correction is never faster into the avatar than the avatar now moves away (a frictionless box pressed by 600 N, given more, slipped around the rounded capsule after 0.6 s).

*A 50 kg box dropped onto the head from 2 m*, 0.04 and 0.15 m off the axis: the avatar is not moved sideways or down, and the box slides off the head and lands 1.6 and 2.2 m away, as today.

*Two things of today's avatar defeat a push and must change*: a walking avatar's key cancels its own velocity on the ground at every move (`DecayForces`: walking away from a 100 kg box at 2 m/s, the avatar is given 1.498 m/s and keeps -0.047 m of it), and any touch in the air zeroes the avatar's own velocity (`SyncWithPhysics`, "colliding with anything but the ground"): a 100 kg box that hits a jumping avatar cuts its rise from 0.50 to 0.44 m, today as with the push. And a third, found in D4: the character zeroes an own velocity under 0.079 m/s after each move (`MIN_FORCE_MAG_BEFORE_ZEROING_SQUARED`), so a push whose net gain in a move is less never builds up.

**D2. Momentum in the air: the whole vector, carried, follows the ballistic path.** Flight turned off at 15.36 m/s, the keys let go: *today* the avatar keeps nothing (0 m across after 2 s, and it falls from rest, a dive included); a forward key held gives it the walk's 1.57 m/s in the air. *The candidate* puts the whole velocity at that moment into the avatar's own (the horizontal and upward part into `_vForces`, the downward part into `_vGravity`) and gives it no command. Against a point of the avatar's mass integrated in 1 ms steps under gravity and the avatar's drag (physics/0007 item 3):

| Flight off | At 0.5 s, measured (ballistic) | At 1 s | At 2 s | Slid after landing (v^2 / 2 mu_k g) |
| --- | --- | --- | --- | --- |
| level, 15.36 m/s | 7.54, -1.35 m (7.42, -1.23) | 14.56, -5.22 (14.34, -4.89) | 26.96, -19.70 (26.91, -19.24) | 9.66 m (9.82) |
| climbing at 45 degrees | 5.39, 4.16 (5.30, 4.18) | 10.51, 5.74 (10.34, 5.87) | 19.78, 1.67 (19.73, 1.91) | 4.41 (4.52) |
| diving at 45 degrees | 5.39, -6.82 (5.30, -6.62) | 10.51, -16.00 (10.34, -15.50) | landed at 14.82 (14.88) | 7.37 (7.51) |
| straight up | 0, 6.41 (0, 6.40) | 0, 10.20 (0, 10.25) | - | - |
| straight down | 0, -9.07 (0, -8.82) | landed | - | - |

Off a 3 m ledge at a run (3.14 m/s): today, the key held, the avatar lands 2.65 m out (the command in the air; ballistic 2.46) and runs on; the key let go at the edge, it drops straight down, 0.53 m out; walking off and letting go 0.3 s into the fall, it stops in the air, 0.79 m out. The candidate lands 2.58 m out either way and slides to 3.34 (v^2 / 2 mu_k g is 0.84); walking off and letting go, 1.40 m out, slid to 1.58. Card 36 (the owner's flight and landing measurements in Second Life) has no results yet; nothing waited for it.

*The box stacks of the seed world*, at a walk, a run and flying at 15.36 m/s into them, today and with the airborne shove of item 4: the stack of region A (five 1 m boxes of wood, 600 kg each, 3 t in all) does not move in any case (a few centimetres in flight). The crate stack of the walk field (four 0.8 m crates of wood, 307 kg each) does not move at a walk or a run, and loses its top two crates to a flying avatar with the airborne shove (nothing without it).

**D3. Slopes and the ground sit: a still avatar holds below atan(mu_s) of its pair.** The pair of the avatar's shoes with the terrain is mu_s 0.648 (atan 32.9 degrees), mu_k 0.548; with wood 0.592 (30.6 degrees) and 0.490. *Today* a still avatar with no keys down slides on every slope, ground and prim alike: 0.26 m in 5 s at 10 degrees, 0.74 at 30, 1.28 at 60 (gravity's step each move, slid along the slope by the controller). *The candidate* (the step of gravity taken back while the avatar stands still on a slope it holds; above, its own velocity along the fall line at g (sin theta - mu_k cos theta)) holds at every angle to 30 degrees on both and slides from 35 (18.1 m in 5 s on the terrain at 35 degrees against the rule's 15.3). A ground sit held at every angle to 60. **An avatar walks up a slope it would slide down once still**: walking is allowed to 65 degrees, so on the terrain between 33 and 65 degrees and on wood between 31 and 65 it climbs (4.07 m in 3 s at 40 to 60 degrees) and then slides back (2.2 m in the next 3 s; today 0.43). The character never lost the ground while sliding (0 losses at every angle, today and with the candidate), so **the crouch the owner saw on a prim slope is not the character's**: it is the scene presence's or the viewer's animation of a sliding avatar, and goes where the slide goes.

**D4. Avatar on avatar: grip against grip pushes no equal avatar; a passive avatar resisting with its sliding grip keeps check 18.** *Today* the pushed avatar moves at the walker's speed whatever the masses (2.83 m in 4 s at a walk, the 22.7 kg avatar pushing the 166.3 kg one 1.98 m, a ground-sitter pushed like a stander). With the walker's shove bringing the other to its speed by at most its grip mu_s m_w g, and the stander holding while that is within its own static grip mu_s m_s g: **no avatar pushes one of its own mass** (0 m for light, middle and heavy pairs, at a walk and a run), check 18 fails; the heavy pushes the light 4.82 m. With the stander resisting with its **sliding** grip mu_k m_s g (a person with no keys down is not braced), and the character's zeroing of a slow own velocity undone: the middle avatar pushes the middle one 2.79 m in 4 s at a walk (it reaches 1.39 m/s) and 5.07 m running; light pushes light 1.99, heavy pushes heavy 3.42, heavy pushes light 4.82; light cannot move heavy; a ground-sitter is never moved.

**D5. The elevator: the jitter is not in this design.** The walk field's elevator is a non-physical platform 2.5 x 2.5 x 0.2 m that the mover script moves 3 m in ten `llSetPos` steps of 0.3 m, one every 0.2 s (the function's script delay); each step is a placement (physics/0005, Amendment 2026-11-18), so the platform has no speed. At every physics step, for the rise and the descent: the avatar's feet are 0.3 m inside or above the floor for one physics step (15 ms) after each step and on it after that; it never loses the ground; the region reports no vertical speed (0.00 m/s throughout); 20 terse updates are asked for in 8 s, one for each step. The candidate (the platform's displacement given to a still avatar on it with its next move) changes nothing measurable. So the region follows each step at once; the brief's probable cause (the avatar dropping onto each step and catching up) is not what the region does. What the viewer shows is its own interpolation of two things placed 0.3 m at a time with no speed, told by separate messages (the platform's object update, the avatar's terse update, which waits up to `DEAD_RECKONING_MIN_INTERVAL`, 100 ms). **This item stops here** (the brief's rule): see "For the owner".

**D6. Flying ends on a landing, not on a touch.** *The viewer* (Firestorm's `llagent.cpp`, its auto-land) clears its own fly control when the down control is held, its feet are within 0.25 m (`FOOT_GROUND_COLLISION_TOLERANCE`) of what is under its pelvis (terrain or object) and it moves across at under 4 m/s (`MAX_VELOCITY_AUTO_LAND_SQUARED`); otherwise only its fly button, a sit and a stand-up animation end flight. It sends the fly control with every agent update, and the region sets the character's flying from it (`ScenePresence.HandleAgentUpdate`), launching a character that starts to fly on the ground with 2 m/s (`FLY_LAUNCH_FORCE`). The region has no message to end a viewer's flight, and its own landing rule (down held and on the ground: the land animation) waits for the viewer. Nothing in the viewer's logic contradicts item 8. *The character* ends flight itself on any touch below it. Measured over 3 s of flying with a stand-in for both: skimming the terrain at a downward 0.5 m/s, today the touch ends flight on every move (100 of 100) and, with the viewer's control applied again, launches the avatar upward each time; where the region does not apply an unchanged control again, the avatar is left walking for all 100 moves while the viewer flies. Brushing a 0.5 m prim: 37 moves. Flying along a wall: none (a side touch never ended flight). The candidate (the character never ends flight; flight is the viewer's control alone): 0 moves not flying, 0 launches, in every case. Coming down with the down control onto the terrain and onto a prim lands, today and with the candidate.

**D7. Riding, and a new character on a moving platform (for "What a crossing needs").** A physical platform of 1000, 50 or 2 kg, 6 x 6 m, held level and moved at 1 m/s. *Today* the avatar standing on it lags 1.07 m behind (the one-second rule of `CharacterRideOnBehavior`), and a new character made on it with the old one's velocity, as a crossing makes one, lags 1.02 m (the velocity is given as a command, which the first agent update with no keys replaces with nothing, and the ride waits a second again). *Riding from the first touch*: 0.07 m (the settling), for every mass. *A new character seeded with the velocity as its own and riding at once*: 0.07 m ahead (its own velocity on top of the ride until friction takes it): the seed is the velocity relative to the floor.

## Decision

### 1. A prim that hits an avatar moves it, by momentum (D1, option (a))

At each physics step, in the scene's contact callback, for each contact of a dynamic prim with an avatar's inner body (the strongest manifold of the pair in the step):

- n is the normal from the prim into the avatar; u_p the prim's velocity at the touching point less the step's gravity, along n; u_a the avatar's **own** velocity along n: `_vForces + _vGravity +` its command, which the impulses given since its last move are already in (never its reported velocity).
- **No feedback**: the closing speed is delta = u_p - max(u_a, 0). The avatar's own move into a prim adds nothing; its shove is `KickOrRideOnPrim`'s and its reaction is the foot's grip.
- A **press** (delta under Jolt's 1 m/s restitution threshold) of a prim resting on something is reduced by that prim's own friction on it: delta - mu g dt, with the static coefficient of its pair while the avatar is still and the sliding one once it moves.
- A touch **from above or below** an avatar on the ground (|n.z| at least cos 65 degrees, the walkable slope) goes into what the avatar stands on: it does not move the avatar, and the prim keeps the solver's result. Objects still slide off the rounded head.
- An avatar on the ground and at rest **holds** while the impulse an anchored avatar takes along the ground, (1 + e) m_p delta |n_horizontal|, is within its grip over the step, mu_s m_a g dt (mu_s the shoes' 0.7, the grip of the shove). The prim keeps the solver's result.
- Otherwise the **two-body impulse** J = (1 + e) m_p m_a delta / (m_p + m_a) goes to the avatar along n (its horizontal part on the ground, all of it in the air) through `AddForceSync` as a global impulse, so the 500 m/s bound of `MAX_SPEED` applies; e is the pair's restitution with `Material.AVATAR_SHOES` when delta is at least 1 m/s and 0 below, as Jolt itself does. The prim's speed along n is corrected after the step by the difference between what the solver gave it against an immovable body, (1 + e) u_p, and J / m_p (additively, so the solver's friction on its other contacts stays), and never to more than the avatar's new speed along n.
- On the ground the avatar then slides and slows by the foot's friction, mu_k g (compatibility row 93's rule), **whether or not a key is held**: a held key no longer cancels the avatar's own velocity; it adds the walk to it.

The contact callback reads the prim through the body's own user data, as `ResolveSide` does: `JoltScene.ActorForBody` asks Jolt's locking body interface and deadlocks the step when called from a contact callback (the spike's first run hung).

### 2. A prim that keeps pressing pushes the avatar past its grip

The same rule, step after step: below mu_s m_a g (480 N at 70 kg, 465 at the middle sliders' 67.8 kg) the avatar holds; above it the two move together, the avatar resisting with mu_k m_a g (D1's numbers). The grip is the one that limits the avatar's own shove (physics/0007 item 9), so the rule is symmetric.

### 3. The avatar keeps its momentum in the air (D2)

- At **every way into falling** (flight turned off, walking or running off a ledge, a jump's take-off, the keys let go while falling) the avatar's whole velocity at that moment, its command included, becomes its own: the horizontal and upward part `_vForces`, the downward part `_vGravity`. From then on only gravity and the air (physics/0007 item 3) act on it; on landing the horizontal part carries on and the foot's friction stops it.
- **A key held while falling** (today: the walk's speed in its direction, added every move, which cancels anything carried) keeps a use and stops cancelling: along the key's direction the avatar moves at the larger of its own speed and the walk's, and the key never adds to what is carried. A key pressed in mid-air from a standstill still gives the walk's speed, as today; letting it go keeps what the avatar has.
- **A touch in the air** no longer zeroes the avatar's own velocity: it loses only what ran into the touched thing (the controller's slide), and a prim's hit is item 1's exchange.

### 4. A moving avatar delivers its momentum

In a move in which the avatar is not on the ground (falling, jumping or flying), the shove's limit is its momentum into the prim, m_a times its speed into it before the move, instead of a grip it does not have; the shove still brings the prim to the avatar's speed and no faster. On the ground the shove stays as physics/0007 item 9 and its 79b amendment made it. A held press in flight gives little after the first touch, because the avatar is then stopped by what it touched (D2 measured the first touch's shove; the later moves are Part 2's test). The seed's stack of region A (3 t of wood) is held by its own friction at a walk, a run and in flight; the walk field's crate stack is held at a walk and a run and loses its top crates to a flying avatar (D2).

### 5. Friction holds a standing avatar on a slope (D3)

A still avatar (no command, its own velocity under one step of its friction) on a slope of angle theta with tan theta at most mu_s of its pair (the shoes with what it stands on: the terrain 32.9 degrees, wood 30.6, stone and metal by the same rule) does not move: gravity's step is not applied to it. Above that angle it slides along the fall line at g (sin theta - mu_k cos theta), as its own velocity. Walking stays allowed to `MAX_WALKABLE_SLOPE` (65 degrees), so an avatar walks up slopes it slides down once it stops: see "For the owner".

### 6. An avatar sitting on the ground is held

The scene presence tells the character of a ground sit (a new property of `JoltCharacter`, set with `SIT_GROUND_CONSTRAINED` and cleared on standing). A ground-sitter does not slide on any slope and is not moved by another avatar. **By default a prim's hit and `llPushObject` do not move it either** (the owner may change this: "For the owner"). A sit on a prim is unchanged: the avatar moves with the prim.

### 7. Avatars push avatars by mass (D4)

`_pushedBy` (a displacement whatever the masses) is replaced by the shove's rule: the walker's shove brings the other avatar to the walker's speed and no faster, by at most the walker's grip mu_s m_w g over the move, and goes into the other's own velocity. A stander with a key down (braced) holds while that is within its static grip, mu_s m_s g; **a stander with no key down resists with its sliding grip, mu_k m_s g** (the least unreal rule that keeps check 18: grip against grip, no avatar can push one of its own mass, D4); a ground-sitter is held. A heavier avatar moves a lighter one more easily, and the lighter cannot move the heavier. Check 18 holds: two avatars of the middle sliders at a walk push one along (2.79 m in 4 s). **The character's zeroing of an own velocity under 0.079 m/s goes**: on the ground the friction step stops a slow avatar by itself, and the zeroing kept a passive push from ever building up.

### 8. Flying ends on a landing, not on a touch (D6)

The character never ends flight itself. Flight is the viewer's fly control, which the region already applies at every agent update; a viewer lands by its own rule (the down control held, its feet within 0.25 m of what is under it, under 4 m/s across), and the region's landing animation rule stays as it is. Brushing the ground or a prim while moving level, or touching a wall, keeps the avatar flying.

### 9. Riding without jitter: not in this design (D5)

The region follows the elevator's placed steps within one physics step and never loses the ground: no change is made here. The cause lies in what the viewer does with placed steps and the update timing ("For the owner").

### Riding

**The one-second rule of `CharacterRideOnBehavior` goes**: an avatar standing on a physical prim larger than the ride-on size (`MIN_RIDEON_HALF_EXTENTS`, unchanged) rides it from the first touch, as the foot's static friction would hold a real person (D7: 0.07 m of settling where today the avatar lags 1.07 m). The floor's velocity stays the controller's ground velocity, added to the move as today. Check 19 holds for 79b's platforms of 1000, 50 and 2 kg (D7, held level and moved by the test); the free-platform and raft cases of `JoltPrimTests.RealAvatar` are Part 2's red tests.

### What a crossing needs

For brief 63d's stage B, which designs what of this survives a region crossing:

- **The state that makes up the avatar's momentum and its ride**, all in `JoltCharacter`:
  - its own velocity apart from the command: `_vForces` (horizontal and upward; a push, a carried flight or run, a jump's rise, a slide) and `_vGravity` (its fall). Together they are the vector of item 3;
  - its command and how far its ramp is (`_vTarget`, `_lastVelocityNonZero`), flying, always-run, the air brakes (the first two are carried today as the velocity and the flags);
  - the constant force (`_cForces`, local or global: carried today through the presence's restored constant force);
  - the floor it rides: the prim, and the floor's velocity at the handoff. With the one-second rule gone there is no "since when" to carry;
  - the ground-sit hold of item 6 (the presence's sit state, already carried with the agent);
  - nothing of the contact exchange of items 1 and 2: it lives in the step and is rebuilt by the next contact.
- **`CharacterRideOnBehavior`'s one-second rule does not survive** (above). That is what made a carried avatar "not carried again for a second" at the border.
- **A new character can be seeded with that state.** Today `JoltScene.AddAvatar`'s velocity becomes the command (`_vTarget`), which the first agent update replaces; that is the "stops dead at the line". The constructor needs the own velocity as its own argument (into `_vForces` and `_vGravity`) besides the command. The seed is the velocity **relative to the floor** the avatar rides, the floor's own velocity coming from the new region's copy of the floor through the controller's ground velocity: seeded with the whole velocity and riding at once, D7's new character ran 0.07 m ahead until friction took the floor's share away. If the floor has not arrived on the new side, the whole velocity is seeded and the foot's friction settles it when the floor arrives.

### Every constant and guard, added, kept or removed

| Constant or guard | Becomes |
| --- | --- |
| `OnControllerContact`'s `CanReceiveImpulses = false` and `CanPushCharacter = false`; `CONTROLLER_MASS` (0.001), `MaxStrength` 0 | **kept**: Jolt's controller push carries an avatar at a prim's speed whatever the masses (option (c), D1) and S1 of physics/0007 found it bounds nothing the other way. physics/0007 item 9's "Jolt's `CharacterVirtual` push and weight stay off" still holds |
| the inner body, kinematic and placed after each move (`JoltScene.ApplyKinematicTargets`) | **kept**: a body moving with the avatar between moves lost (D1) |
| the exchange's restitution threshold | **new**, Jolt's own `MinVelocityForRestitution` (1 m/s, which Halcyon does not change): the pair's e above it, 0 below |
| the hold of an avatar at rest against a prim | **new**: (1 + e) m_p delta along the ground within mu_s m_a g dt, the shoes' 0.7 over the physics step (15 ms); **a solver guard** in its use of the step's length (a real impact lasts milliseconds): the smallest hit that moves a 70 kg avatar is about 7.2 N s (a 1 kg ball at 5.7 m/s) |
| "own velocity at rest" for the hold | **new, a solver guard**: under 0.05 m/s along the ground |
| a touch from above or below goes into the ground | **new**: \|n.z\| at least cos `MAX_WALKABLE_SLOPE` |
| a press reduced by the prim's friction on what it rests on | **new**, mu of the prim's pair with its support (static while the avatar is still, sliding once it moves); the spike measured it against the terrain |
| the prim's correction no faster than the avatar's new speed | **new, a solver guard**: the inner body does not move between the avatar's moves |
| `MAX_SPEED` (500 m/s), `AddForceSync` | **kept**: every exchange comes through it |
| `DecayForces`'s cancelling of the own velocity by a held key | **removed**: the own velocity on the ground slows by mu_k g whatever the keys |
| `MIN_FORCE_MAG_BEFORE_ZEROING_SQUARED` (0.079 m/s) | **removed** for the own velocity on the ground (the friction step stops it); kept nowhere else |
| `SyncWithPhysics`'s zeroing of the own velocity on any touch in the air | **removed**: the avatar loses only what ran into the touched thing |
| `SyncWithPhysics`'s `_flying = false` on a touch below | **removed**: flight is the viewer's control (item 8) |
| `_pushedBy` | **removed**: the shove's rule of item 7 |
| the slope's gravity step for a still avatar | **new**: not applied below atan(mu_s) of the pair; a slide at g (sin theta - mu_k cos theta) above |
| `CharacterRideOnBehavior.MIN_TIME_TO_STICK_TO_OBJECT` (1 s) | **removed**: the ride starts at the first touch |
| `MIN_RIDEON_HALF_EXTENTS` (0.625 m), `WEIGHT_MAX_SPEED_CHANGE` (0.5 m/s), `PUSH_LEVER_SCALE` (0.25), the placement guards (`PlacementSpeedBound`, `PlacementWatchSteps`) | **kept** |
| the shove's limit, mu_s m g (physics/0007 item 9) | **kept on the ground**; in the air **m_a times the speed into the prim** (item 4) |
| `FLY_LAUNCH_FORCE` (2 m/s, the scene presence) | **kept**: it now acts only when the viewer starts flying on the ground |

### What this supersedes

- In **physics/0005**: the sentence of "An avatar's push is bounded" that makes the avatar immovable to prims ("The inner body is now placed, not moved (the prim hits an immovable avatar, as a falling prim should)"): the inner body is still placed, and a prim now moves the avatar by item 1. The rest of that paragraph was superseded by physics/0007 already.
- In **physics/0007 item 9**: the row "the ground decay of a pushed avatar's velocity" stays (mu_k g on the ground) but now applies whether or not a key is held; the shove's grip limit becomes the ground's case of item 4; "Jolt's `CharacterVirtual` push and weight stay off" **still holds**.
- **Check 20** of `docs/physics-validation.md` ("the avatar is not knocked over"): it stays upright and is never knocked over, but a prim's hit now pushes it (Part 2 rewrites the check). Check 18 holds with item 7's rule; check 19 holds, and the avatar rides from the first touch instead of after a second.

## What content will notice

- A physical object that hits an avatar moves it by both masses: a thrown ball nudges a person, a heavy crate carries one along, a light avatar is moved more than a heavy one. `llGetVel` of an avatar shows the push. An object that hits an avatar no longer bounces back as off a wall: it rebounds as off a 70 kg body (a 1000 kg crate hardly slows).
- A script that presses a prim into an avatar with a force above the avatar's grip (about 480 N at 70 kg) pushes it; below that the avatar holds.
- An avatar keeps its momentum in the air: turning flight off at speed carries it on, ballistically, and running off a ledge carries it out; it slides a little on landing. A key held in the air no longer stops a carried avatar.
- A pushed avatar (`llPushObject`, a hit) keeps sliding while its owner holds a movement key; before, the key cancelled the push at once.
- A still avatar no longer creeps down gentle slopes; on slopes steeper than about 33 degrees on the ground (31 on wood) it slides down, though it can still walk up them.
- A ground-sitter is not moved by slopes, avatars, prims or `llPushObject` (the default of item 6).
- Two avatars of the same mass: a walker pushes a stander with no keys down slowly along; one with a key down holds. A heavier avatar pushes a lighter one easily; a lighter cannot move a heavier.
- An avatar flying low keeps flying when it brushes the ground or a prim; it lands when the viewer lands it (the down key near the ground).
- An avatar standing on a moving physical platform rides it at once instead of after a second.

## For the owner

1. **The ground sit against prims and `llPushObject` (item 6's default).** Recommended: a ground-sitter is held against everything, as "sitting should lock me" asks. The alternative: held against slopes and avatars only, so that a script's push and a heavy object still move a sitter (Second Life's behaviour is not measured).
2. **Walk-up-but-slide-back (item 5).** With the real pairs an avatar walks up slopes between about 33 and 65 degrees on the terrain (31 and 65 on wood) and slides down them once it stops (2.2 m in 3 s at 40 to 60 degrees). Recommended: keep it (a person can scramble up a slope too steep to stand on), with the slide at the real rate. Alternatives: walking limited to atan(mu_s) of the pair (no slope is walkable that is not standable; most terrain over 33 degrees becomes a wall), or a standing avatar held to 65 degrees whatever the pair (not real).
3. **The avatar-on-avatar rule (item 7).** Grip against grip, no avatar can push one of its own mass and check 18 fails (D4). Recommended: a stander with no keys down resists with its sliding grip (mu_k: 0.6 of its weight against the walker's 0.7), a braced stander (a key down) with its static grip, a sitter not at all. Alternatives: grip against grip (only a heavier avatar pushes, check 18 rewritten), or today's displacement kept for avatars alone.
4. **The seed's box stack of region A** is five 1 m boxes of wood, 600 kg each: no person moves 3 t, at a walk, a run or in flight, and the realistic answer is that it stands. Recommended: in Part 2 the stack gets boxes a person can topple (the walk field's crates, 307 kg each, fall to a flying avatar; lighter boxes, for example 0.5 m of wood at 75 kg each, are not measured), measured before the card says what a good look is. Alternative: leave the stack as it is and say on the card that it should stand.
5. **The elevator's jitter (item 9)** is not in this design: the region lifts the avatar with each 0.3 m step within one physics step (D5). It comes from a platform placed 0.3 m at a time with no speed every 0.2 s and from the separate update timing of the platform and the avatar. Recommended: nothing in 10.0; a later look compares a viewer on the elevator in Halcyon and in Second Life (`halcyon-wire`), and the seed's elevator could move by a smooth method. The owner decides whether that is wanted.
6. **The hold threshold is per physics step** (a solver guard): a hit whose impulse is within the grip over 15 ms (about 7.2 N s for a 70 kg avatar, a 1 kg ball at 5.7 m/s) does not move a still avatar, where a real person would move a few millimetres.
7. **Unsourced numbers used**: the shoes' row of physics/0007 item 2 (0.7, 0.6, restitution 0.15), now also the avatar's resistance to hits and presses, its hold on slopes (atan 0.648 = 32.9 degrees on the terrain) and its slide.

### The owner's answers (2026-11-28)

The owner accepted the record and took every recommendation of "For the owner": (1) a ground-sitter is held against prims and `llPushObject` as well as slopes and avatars; (2) walking up a slope that cannot be stood on stays, with the slide at the real rate; (3) the avatar-on-avatar rule is the passive sliding grip; (4) in Part 2 the seed's box stack gets boxes a person can topple, measured before the walk card says what a good look is; (5) the elevator's jitter is not in this design and nothing is built for it in 10.0; (6) and (7) are noted as stated.

## Consequences

- Part 2 builds it in seven stages (the brief's): prims push the avatar (items 1 and 2), momentum in the air and the airborne shove (3 and 4), slopes and the ground sit (5 and 6), avatar on avatar (7), flying ends on a landing (8), no stage for the elevator (9), then the documents. The spikes that passed are its red tests.
- The rule of item 1 runs in the contact callback for each touch of a dynamic prim with an avatar, and a correction after the step for each prim that touched one: a few vector operations, no locking call.
- Risks Part 2 holds tests for: a press by a prim resting on another prim (the spike measured prims on the terrain); a prim carried along with an avatar (the inner body stands still between the avatar's moves: the correction's cap is the guard); riding the free platforms and the raft of 79b with the one-second rule gone; the light-ball and stepping tests of `JoltPrimTests.Pushing` and `.RealAvatar` with the zeroing removed.
- No stored format changes. `llGetVel` of an avatar after a hit and `llPushObject` on a ground-sitter are script-visible (rule 6: tests, compatibility rows and upgrade notes in Part 2).

## Evidence

- Spike code (removed in Part 2, when the rules it tried went into the production code and became tests; the spike files are in the history of the branch at commit d881bc44), `tests/Halcyon.Physics.Tests/Spike79d/` (all `[Explicit]`, category `Spike79d`): `Rig.cs` (option (a) on the production avatar, option (c), the three bodies), `D1PrimHitsAvatar.cs`, `D2AirMomentum.cs`, `D3Slopes.cs`, `D4AvatarOnAvatar.cs`, `D5Elevator.cs`, `D6FlyingAndLanding.cs`, `D7RideAndSeed.cs`. Run one with `mise exec -- dotnet test tests/Halcyon.Physics.Tests --filter "FullyQualifiedName~Spike79d_D1"` and a detailed console logger; each prints its numbers. `D1` takes `SPIKE79D_MODES` (a list of `Today`, `OptionA`, `OptionAReported`, `OptionAMoving`, `OptionC`), `D1_PressTrace` takes `SPIKE79D_FORCE` and `SPIKE79D_WOOD=1`, `D4` takes `SPIKE79D_NOZERO=1` (the zeroing undone).
- The commits of brief 79d part 1 on its branch, one per spike or group of spikes and one for this record.
- The viewer's landing: Firestorm's `llagent.cpp` (the auto-land, `MAX_VELOCITY_AUTO_LAND_SQUARED`), `llviewerinput.cpp` (the fly control), `llvoavatar.cpp` (`FOOT_GROUND_COLLISION_TOLERANCE`, the in-air test, a sit ending flight), `llviewermessage.cpp` (the stand-up animation ending flight).
- The region's side: `ScenePresence.HandleAgentUpdate` (flying from the control, `FLY_LAUNCH_FORCE`, the landing animation rule), `ScenePresence.AddToPhysicalScene` (a new character's velocity), the walk field's mover script (`deploy/compose/seed/scripts/mover.lsl`) and the seed's stacks (`tools/Halcyon.SeedBuilder`).

## Amendment 2026-11-28 (Part 2's review: what was built, and what changed from the text above)

The record above is not rewritten. The independent review of Part 2 found six points the text did not settle; the build does this:

1. **The avatar's speed in the exchange of item 1 (u_a) is its own velocity and the velocity of the floor it rides.** Item 1 said u_a is `_vForces + _vGravity +` its command. For an avatar riding a moving platform (check 19) that left out the ground velocity its move adds, so a rail, a wall or cargo that moves with the deck closed on it at the full deck speed and threw it. u_a now includes the floor's linear velocity as the step has it (read in the callback with Jolt's non-locking body interface) and the share the floor's spin gives at the avatar's feet as its last move left it. The alternative, skipping the ridden prim only, would not have helped a rail, which is not the ridden prim. A wall that moves into the avatar relative to the deck still pushes it.
2. **A relocation drops the momentum.** Item 3 says the whole velocity is the avatar's own; a teleport within the region (`ScenePresence.Teleport`) and any position set more than 8 m from the avatar's own (a sit's move, a relocation by fiat) now drop the own velocity and the slide speed (not the command), because the momentum belongs to the place the avatar was.
3. **A press is reduced by the friction of whatever the pressing prim rests on** (item 1's text: "a prim resting on something"), not only the terrain: a ray down from the prim finds the terrain or a prim under it that is static or at least as heavy as it (a lighter free prim gives no hold). The support's own part's material is used; the pressing prim's material is its root's (a link set of mixed materials is read by its root; a part's material for the pressing side is not available to the exchange, which handles the link set as one body).
4. **The floor's velocity goes with a jump or a step off a moving platform** (item 3: the whole velocity at take-off), and what was folded in is given back on landing on a floor that rides, so that it is not carried twice. Landing from rest on a moving floor still takes the floor's speed at once (the spike D7's 0.07 m settling). The seed of a new character (brief 63d, "What a crossing needs") is unchanged: it is the velocity relative to the floor, which is what the own velocity is while the avatar rides.
5. **The ground sit is held against every force**: every impulse and every constant force sent to the character is ignored while the hold is on, whoever sends it (a prim's hit, `llPushObject`, another avatar, the sitter's own attachment's `llApplyImpulse` and `llSetForce`), which "held against everything" (the owner's answer 1) means; an avatar that sits while it slides stops where it sat.
6. **A bot that stops with the ground under it stops flying.** Item 8 ends the character's own ending of flight; a viewer lands its avatar by its own rule, a bot has no viewer, so `MovementAction.StopMoving` clears the fly control of a bot on the ground (it kept the character's old landing).

Also: the hold of an avatar at rest and the press's friction use the real length of the step (a dilated step is 30 ms). **Known limit, not changed:** an avatar standing within the controller's contact offset (about 1.5 cm) of a wall that moves with the deck it rides lags behind the deck, as the character controller alternates blocked and free moves; it is older than this change (it happens with the exchange off). The crossing measurements of brief 63 (the jump into the border, the cruise numbers) may move, because the air now folds the key's walk into the avatar's own velocity.

## Amendment 2026-11-28 (the re-review of Part 2's fixes)

1. **Point 5 of the amendment above is narrowed: the hold ignores impulses, and a constant force is recorded.** `llApplyImpulse`, `llPushObject`, a prim's hit and another avatar's shove do nothing to a ground-sitter. A constant force (`llSetForce`) sent during the sit is kept (it is the one the avatar has when it stands, so that `llSetForce(ZERO_VECTOR)` during a sit is not undone by the old force coming back) but does not act while it sits; a new character of a sitting presence restores its recorded force the same way.
2. **A relocation also drops the reported velocity**, and the flight flag the character last saw is the present one, so that flight ending right after a teleport takes nothing back. The bounce back from a region edge with no neighbour and the forced position of `GetPosition` (a bot outside the region, a parcel's height limit) drop the avatar's own velocity as a teleport does. **Not changed, for brief 63d's stage B:** `TransitBeginState` (the rollback of a failed crossing) keeps the momentum; it is crossing code.
3. **Known limits, not changed:** (a) walking off the edge of a moving platform carries only part of the floor's speed (the controller spends about 0.45 s on the edge contact, riding in alternate moves; as before 79d); (b) the take-off of a jump counts the floor's velocity twice for one move (a jump on a 3 m/s floor lands 0.07 to 0.115 m ahead); (c) landing gives back the velocity of the floor the avatar took off from, not the landing floor's: a floor that stops mid-jump leaves the avatar still on landing, and landing on a different riding floor loses momentum the same way; (d) **for brief 63d:** in the air the avatar's own velocity includes the floor's speed folded in at take-off (a world-frame velocity), while on a floor it is relative to the floor: a seed for a new character must say which frame it is in.

## Amendment 2026-11-28 (the owner's decision on moving floors)

An avatar standing on a moving floor is carried rigidly by it (the ride), through any sudden stop or fast turn, without slipping: physical items on the same floor ride by friction and do slip. The owner decided this stays as it is and is documented as a **known glitch that a later version may correct** (the avatar's velocity relative to the floor kept while the floor's acceleration is within the foot's static grip, a slide at the kinetic grip beyond it); see `docs/physics-validation.md`, "Known glitch: a moving floor carries an avatar rigidly".

## Amendment 2026-11-29 (brief 111: a grounded avatar brakes like a person, not like a sliding block)

The record above is not rewritten. The owner's walk of 2026-11-29 found the avatar skidding after a landing or a shove "like a rigid object"; the owner chose **traction-limited braking**. This changes the last bullet of item 1 ("On the ground the avatar then slides and slows by the foot's friction, mu_k g, whether or not a key is held") for an avatar with no key down, and nothing else of the decision.

**The cause.** Item 1 and physics/0007 item 9 slow the avatar's own velocity on the ground at a steady mu_k g with the shoes' row (0.6): 5.9 m/s squared, the deceleration of a block sliding on the ground. A person stops with planted steps: the ground force of a braking step peaks at two to three body weights, so the friction the foot can give is that many times the weight's mu m g, and the person skids only when the surface is slippery.

**The rule.** A grounded avatar with **no movement key down** slows its own horizontal velocity at **k mu g**: `JoltCharacter.BRAKING_FACTOR`, k = **2.5**, the middle of two to three body weights, an estimate to be tuned by the owner's walk (card 37), a single named constant (change it and rebuild); mu is the sliding friction of the pair of the shoes (`Material.AVATAR_SHOES`) with what the avatar stands on, `Material.CombineDynamicFriction` with the terrain's, the prim's own material or another avatar's shoes (the terrain: 0.548, so 13.4 m/s squared). The pair, not the shoes' row alone, so that a slippery floor still skids: a floor of friction 0.05 gives a pair of 0.17 and a deceleration of 4.2 m/s squared, a 3 m/s push going 1.06 m where on the terrain it goes 0.34 m. It applies to the avatar's own velocity (`_vForces`) after a landing (a fall, a jump, flight turned off), a hit and a shove, and to a push a script gives it. `OwnVelocityDeceleration` is the one place (read from `DecayForces`), and it was written after reading each exemption in the code:

| Where k does not apply | What was read, and what happens instead |
| --- | --- |
| a movement key down | `OwnVelocityDeceleration` tests `_vTarget` (the key's command); with a key down the rate is the shoes' mu_k g, as item 1 made it, the walk adds to the push (a 3 m/s push with a key down keeps about 0.65 m/s after 0.4 s, as before: `AKeyHeldIsNotBrakingAndKeepsTheBlocksSlowing`) |
| the air and flight | the decay runs only `else if (_collidingGround)` and not while `_flying`; in the air the velocity is the whole vector of item 3 and only gravity and the air act; and the rule reads the controller's ground state of the last move, `OnGround`, so the 90 ms of ground-contact grace after leaving an edge is slowed at the block's rate, as it was, and not braked (`InTheAirTheCarriedVelocityIsStillCarried`, the momentum tests) |
| a ground sit | `_groundSitHeld`: `AddForceSync` ignores impulses, the own velocity is zero, braking has nothing to slow (`AGroundSitterIsStillHeldNotBraked`) |
| a sit on a prim | `ScenePresence` takes the avatar's physical actor out of the scene (`RemoveFromPhysicalScene` when the sit starts): there is no character to brake |
| riding a moving floor | the floor's velocity is the controller's ground velocity (`_rideVelocity`, `UpdateGroundVelocity`), added by the move and never part of `_vForces`; braking slows only the avatar's own velocity, so against the floor, never against the ground (the 79d ride tests are unchanged) |
| the slope hold | `HoldOrSlideOnSlope` is unchanged: a still avatar holds below atan(mu_s) of the pair and slides above it at the real rate g (sin theta - mu_k cos theta), **not multiplied by k**: braking steps cannot hold a body on a slope the shoes cannot grip. **Braking does not apply on a slope the shoes cannot hold, in any direction** (the code tests the slope under the avatar, `sin theta > mu_s cos theta` of the pair, and not the direction of its velocity: down the fall line, across it or up it, the own velocity is slowed at the block's mu_k g there; up it the slide's own top-up in `HoldOrSlideOnSlope` takes the velocity back to the slide's anyway; an earlier sentence of this amendment said "along the downhill direction", which the code never did: corrected in the review of brief 111); on a slope they can hold (20 degrees on the terrain) a push is braked as on the flat (`OnASlopeTheStepsBrakeOnlyWhereTheShoesCanHoldIt`) |
| a push that goes on | see "Check 18 and the presses" below |
| the impulse exchange of a hit | `ReceivePrimHit` is untouched: the avatar's change in speed, the prim's rebound, the hold within the grip and the 500 m/s bound are as they were (the exchange's tests pass unchanged); only what happens after the hit changes |

**Check 18 and the presses: decided with numbers.** Braking at k mu g in every move would make a walk unable to push an equal avatar: the walker's shove gives the other at most mu_s m_w g over the move (6.9 m/s squared at equal masses) against 13.4 m/s squared of braking, and a first run of the rule everywhere gave the pushed avatar **0 m in 4 s** (check 18 false), and a script's force of 1000 N pressing a 50 kg box of wood into the avatar moved it **0 m in 2 s** (item 2's "pushed above the grip" false, 4.6 m before). So **k does not apply while something goes on pushing the avatar**: an impulse that reaches the avatar (`AddForceSync`: another avatar's shove, a prim's exchange, **a script's `llPushObject` or an attachment's `llApplyImpulse`**) within `PUSH_MEMORY` (2) moves of the impulse before it counts as a push that goes on, and keeps the avatar resisting with the sliding grip, mu_k g, as before, until two moves pass with none (the pressing prim falls behind the avatar and catches up; a script pushes every few frames). The guard is a solver guard, the move's own cadence (an avatar and a prim are moved every other step), not a sourced number; a single impulse is a hit and is braked, and so is each of impulses more than two idle moves apart (a script pushing once a second, or every 8 frames). *Corrected in the review of brief 111, the same day: the first build counted two impulses in two moves in a row (a `PUSH_STREAK`) and only for prims and avatars, so a script that pushed 1 m/s every 5 frames moved the avatar 0.79 m, where it moved 16.1 m before braking and 15.2 m now (22 m pushing every frame, 6.7 m braked).* With it, check 18 holds with the numbers of D4: two avatars of the middle sliders at a walk push one along **2.75 m in 4 s** (2.79 before), **4.99 m** at a run (5.07), a heavy avatar pushes a light one 4.82 m, light pushes light 1.96, heavy pushes heavy 3.37, light cannot move heavy (0 m); when the walker lets go the pushed avatar is stopped within 0.15 s, having rolled on 0.14 m (a block's 0.21 m: the push is taken to go on for two moves after the last shove, then it brakes; `ThePushedAvatarBrakesWhenTheWalkerLetsGo`). The presses: a frictionless 10 kg box pressed at 600 N moves the avatar 0.15 m (0.26), the 50 kg box of wood at 1000 N 4.1 m (4.6) and at 1500 N 4.6 m (6.5): the contact is chaotic, so these vary by a few tenths with the test order, and the test's bounds are wide.

**The slide numbers** (the middle sliders, 70 kg, at Halcyon's 15 ms step; before is the block's mu_k g, after is k mu g):

| | Before, m | After, m |
| --- | --- | --- |
| a hit: 1 kg ball at 10 m/s (0.17 m/s) | 0.000 | 0.000 |
| a hit: 10 kg box at 5 m/s (0.80 m/s) | 0.042 | 0.012 |
| a hit: 100 kg frictionless box at 2 m/s (1.50 m/s; the box goes on pushing, a push that goes on) | 0.43 | 0.34 |
| a hit: 100 kg box of wood at 2 m/s (1.32 m/s) | 0.082 | 0.043 |
| a push of 2, 3 and 5 m/s (`llPushObject`, a script's impulse; before: the 3 m/s measured, the others v squared / (2 mu_k g)) | 0.34, 0.72, 2.1 | 0.12, 0.29, 0.86 |
| a jump, walking for a second and the key let go in the air (1.56 m/s on landing) | 0.18 | 0.07 |
| the same running (3.08 m/s) | 0.76 | 0.31 |
| a run off a 3 m ledge, the key let go at the edge (3.08 m/s) | 0.76 | 0.31 |
| flight turned off at 15.36 m/s, level (lands at 12.1 m/s) | 12.3 | 5.3 |
| flight turned off climbing at 45 degrees (lands at 8.3 m/s) | 5.7 | 2.4 |
| flight turned off diving at 45 degrees (lands at 9.6 m/s) | 7.7 | 3.3 |

The distance is v squared / (2 k mu g) less what the move's order costs: the friction step runs before the move, so a slide of two or three moves is about half the continuous value (the 10 kg box: 0.012 against 0.024). The avatar stops in 0.09 s from 1 m/s, 0.13 s from 2 m/s, 0.37 s from 5 m/s; a block took 0.17, 0.34 and 0.85 s.

**What this supersedes.** In item 1 the last bullet for an avatar with no key down (a key down keeps it); in physics/0007 item 9 the row "the ground decay of a pushed avatar's velocity" (mu_k g on the ground) the same way; in the table of constants and guards the entry `DecayForces`'s steady mu_k g for the avatar with no key down: it is k mu g (`BRAKING_FACTOR`), with one **new solver guard**, `PUSH_MEMORY`. Checks 63, 64, 66 and the comparison table of `docs/physics-validation.md` carry the new numbers. What content notices: `llGetVel` of an avatar after a hit, a push or a landing falls to zero in a few steps, not a stride; the avatar still skids on a slippery floor; a script that keeps pushing (an impulse every few frames) moves the avatar as it did before.

**A friction that is not a number (review of brief 111).** `GeometricMean` of a NaN is NaN and `Utils.Clamp` passes NaN through, so a script's `llSetPhysicsMaterial(FRICTION, ..., (float)"nan", ...)` on a floor froze every avatar standing on it for good (its own velocity became NaN: `speed <= NaN` is false). Fixed at the root and at the use: **a `Material` never holds a value that is not finite** (its five values are properties that turn a NaN or an infinity into the default, wood's; the stored format is unchanged), so no combine of friction, no restitution, mass or gravity factor handed to Jolt can be NaN whichever path set it (a script, the viewer's physics panel, stored data); and `OwnVelocityDeceleration` takes the block's rate for a friction that is negative or not finite (the second lock). The other consumers of the same values (restitution, density, gravity multiplier) are covered by the same setters; a density outside its range was already refused by `llSetPhysicsMaterial`.

**What the tests hold, and a limit.** The tests whose expected values are built on `BrakingOnTerrain()` follow `JoltCharacter.BRAKING_FACTOR` by design: tuning k moves them with it (their comments give the numbers at k = 2.5). The two locks against braking in the 90 ms grace after the ground has gone (the controller's `OnGround` and the steep plane at an edge) cover each other: a test that removes both fails, one that removes either alone cannot, so each is defence in depth for the other.

**A known limit, not fixed: the animation.** The avatar's stand animation keeps playing while it slides the few centimetres to a metre of the numbers above: with no movement flag and the ground under it `ScenePresence.GetMovementAnimation` returns STAND (or LAND / SOFT_LAND for a second after a fall or a jump) whatever the avatar's velocity. A person would show a stumble or a skid; the avatar animation set the region carries has no stumble, skid or hard-landing animation (the nearest are SOFT_LAND, LAND, CROUCH, FALLDOWN and STRIDE), so a better look is a new animation with a documented origin first, then a rule (a movement animation while the speed over the ground is above a walk, say), and neither is part of this change.

**For the owner.** k = 2.5 is an estimate, the middle of two to three body weights, with no better source: card 37 asks for the feel of a shove and a landing and says how to change the constant (`JoltCharacter.BRAKING_FACTOR`, a rebuild). **No stored data changes**, no setting, no schema, no version number (the physics is not a stored format).

## Amendment 2026-11-29 (brief 115: the landing animations after a fall follow what Second Life plays)

The record above is not rewritten. This amendment owns the fall-landing animations (the "known limit, not fixed: the animation" paragraph of the brief 111 amendment named LAND and SOFT_LAND; ADR physics/0009 section 6 named STANDUP). It adds nothing to the physics.

**The measurement.** The owner's fall ladder on Second Life's beta grid (46 drops, 13 heights from 0.5 to 45 m, three repeats each, and a held-key drop at seven heights; every drop a flight-off from a hover, never a walk off a platform; check "the fall ladder", card 39, 2026-11-29) gave, with no key held at touchdown:

| Fall | Fall time (s) | After touchdown |
| --- | --- | --- |
| 0.5, 1, 1.5, 2, 3, 4 and 6 m | 0.31 to 1.16 | LAND ("Landing") for 0.44 to 0.49 s, then Standing |
| 8 and 12 m | 1.29 and 1.60 | SOFT_LAND ("Soft Landing") for 1.16 s (all six drops), then Standing |
| 16, 20, 30 and 45 m | 1.84 to 3.15 | STANDUP ("Standing Up") for 2.44 to 2.47 s, then Standing; BRUSH (the dusting-off, about 1.6 s) followed in about half the drops and is the viewer's own doing (the region sends nothing) |

With a key held at touchdown: LAND was cut short at once (0.04 to 0.09 s, then the walk); SOFT_LAND (12 m) ran 1.13 s; STANDUP (20 and 45 m) ran its full 2.44 to 2.47 s. The switches lie inside two gaps the ladder did not narrow: LAND to SOFT_LAND between 6 and 8 m (a fall of 1.16 to 1.29 s, a touchdown speed of 10.4 to 11.6 m/s) and SOFT_LAND to STANDUP between 12 and 16 m (1.60 to 1.84 s, 14.7 to 16.9 m/s).

**What Halcyon did.** FALLDOWN after the flight-off; LAND held 1.0 s after more than 1 s of FALLDOWN (4.9 m since row 125; about 11 m before it) with no key held, the walk with a key held; nothing after a shorter fall; SOFT_LAND only after a jump or HOVER_DOWN; STANDUP never (the climb's ending apart). It differed from Second Life at every height.

**Decision.** By the owner's rule that Second Life's behaviour is the contract unless physics suffers (it does not: this is an animation), the landing animation is chosen by the **duration of the FALLDOWN**, the time-based approach the code already had, in three bands with named constants in `ScenePresence`:

| Constant | Value | Meaning |
| --- | --- | --- |
| `LAND_HOLD` | 0.45 s | LAND's hold |
| `SOFT_LAND_HOLD` | 1.16 s | SOFT_LAND's hold |
| `STANDUP_HOLD` | 2.47 s | STANDUP's hold after a fall |
| `SOFT_LAND_FALL` | 1.2 s | LAND to SOFT_LAND: **the midpoint of the measured gap, 1.16 to 1.29 s** (a fall of about 7 m) |
| `STANDUP_FALL` | 1.7 s | SOFT_LAND to STANDUP: **the midpoint of the measured gap, 1.60 to 1.84 s** (about 14 m) |
| `LAND_MIN_FALL` | 0.25 s | **Not measured**: just under the shortest fall of the ladder (0.31 s, which played LAND); a shorter FALLDOWN is a bump or a slope and stands |

The two thresholds are guesses inside gaps, not measured edges: a drop that falls between the rungs the owner measured may be in the neighbouring band to Second Life's. A second ladder at 6.5, 7, 7.5, 13, 14 and 15 m would narrow them; the constants are the only place to change.

With a key held at touchdown (the avatar is moving and on the ground): a fall of the LAND band plays the walk at once as before (LAND cut short); a fall of the SOFT_LAND or STANDUP band plays that animation for its full hold whatever the key does, and the walk, run or crouch follows. (A jump pressed in the hold ends it, as every jump aborts a timed animation; not measured.)

**Not changed.** The jump's landing (SOFT_LAND held 1.0 s after a JUMP or HOVER_DOWN: the ladder did not measure it), running and walking landings, water, moving platforms, a sit. **The climb's ending** (ADR physics/0009 section 6) stays STANDUP held `CLIMB_STANDUP_HOLD`, 1.0 s, a separate constant: Second Life holds the same animation **2.47 s** after a long fall, and the owner decides the climb's hold after the climb's own measurement (card 40).

**Tests.** `AvatarFallAnimationLadderTests` replays the ladder at the physics' own step: every rung, still and held, expects the band the presence's own FALLDOWN duration gives (and that duration against free fall, so no rung is fitted), the hold of each, the held-key rules, the jump's landing, and the thresholds.

## Amendment 2026-11-29 (brief 116: starting and turning on a slippery surface take longer; a rough first version)

The record above is not rewritten. The owner asked for the aim "more realistic physics" and for **no detail yet: "just rough it, we'll do the detail work when 108 lands"** (brief 108, the avatar as a dynamic body). This is the small, tested, tunable first version; the list of what is rough follows the rule.

**Before.** The walk's commanded velocity ramps from a standstill over a fixed 0.6 s (`VELOCITY_RAMPUP_TIME`, after a 30 ms head start) whatever the surface, and a change of direction with a key held is immediate. Friction acted only on slowing with no key down (brief 111), shoves and landings. So on ice an avatar started, steered and reached its walk as on dry ground and only the stop skidded.

**The rule.** A person's acceleration on the ground is limited by traction, a_max = k mu g, mu the sliding friction of the shoes with what the avatar stands on (`Material.CombineDynamicFriction(shoes, pair)`, the pair of brief 111, so the geometric mean of the two). `JoltCharacter.UpdateCommandVelocity`, once at the start of each move, moves the walk the key gives toward the ramped target by at most a_max x dt; every reader of the walk in that move sees the result (`VTargetWithRunAndRamp`). The ramp stays as it was and is the upper bound of what a person manages: the limit bites only where a_max is below the ramp's own acceleration. a_max is never below `MIN_TRACTION_ACCELERATION` (0.2 m/s squared), so a floor of no friction still lets the avatar get going (a walk takes 7.8 s there), and a friction that is not finite or negative is the shoes' row's (a `Material` already never holds a non-finite value, ADR 0008 amendment of brief 111, and a negative one combines to zero).

**k = 1.6 (`TRACTION_FACTOR`), and why.** The brief's numbers (a walk at 3.2 m/s and a run at 5.1 m/s) are not what the code asks: the walk is sqrt(0.25 g L), 1.57 m/s at the middle sliders and 1.86 at the tallest legs, and a run is twice that (3.14 and 3.71 m/s). The ramp's acceleration is the speed over 0.6 s: **2.6 m/s squared for a walk and 5.2 for a run at the middle sliders, 3.1 and 6.2 at the tallest legs**. The terrain's mu is 0.548 (shoes 0.6 against ground 0.5, geometric mean), mu g = 5.4 m/s squared, so k = 1.6 gives **a_max 8.6 on the terrain and 7.7 on wood: above every walk and run a person can have, so dry ground is not slowed** (tests: the walk and the run reach 99 per cent of their speed in 0.570 s on the terrain, the ramp's 0.564 s, for the middle and the tallest sliders, and on wood). The first step of a start, which the ramp's 30 ms head start makes the largest, is the only place the cap bites on dry ground. A bot's speed modifier above about 1.4 would ask more of the terrain than 8.6 and be limited; none is documented to do so.

**Not 0.05 as the brief says.** The mu is the pair's. A floor of friction 0.05 against the shoes' 0.6 is a pair of 0.173, a_max 2.7 m/s squared: a walk (2.6 asked) is not slowed, a run takes **1.17 s** instead of 0.57 s. A floor of friction 0.01 is a pair of 0.078, a_max 1.2: a walk takes **1.28 s** and a run **2.58 s** (the formula, v / a_max: 1.28 and 2.56 s). A floor of 0.00 takes 7.8 s to a walk. The owner's check names 0.01 as well as 0.05 for this reason.

**Turns, reversals and slowing with a key held.** The brief asks that a 90 degree turn at run speed on the terrain not be slowed, which a cap of 8.6 m/s squared on the vector change cannot give (the change is 4.4 m/s: 0.5 s). A turn pivots on a planted foot, which grips far better than the push-off of a start, so such a change (a turn, a reversal, a slowing, a run let down to a walk; the sign of its part along the walk it has, or the angle to it) has the limit **a_max x (1 + (8 - 1) s^2)**, with 8 = `TRACTION_TURN_BOOST`, s the share of the terrain's a_max (at most 1) the surface gives, squared so the pivot too goes away on a slippery surface. A turn is "on" until the walk reaches its target (a reversal passes through a standstill and its second half is still the turn). A start from rest and more speed in about the direction it has are the push-off, a_max. **The numbers**: on the terrain a 90 degree turn at a run takes 0.075 s and a reversal at a run 0.105 s (one step before: so a turn costs a few frames); on the 0.01 floor a 90 degree turn at a walk takes 1.6 s and a reversal at a walk 2.3 s (0.045 s on the terrain). An honest limit: the pivot's 8 is a number chosen so that the terrain is not slowed, not a measured one.

**Where it does not apply (stays as today).** `TractionAcceleration` is false, and the walk is the ramped target, for: flight and hover; the air (a jump or a fall keeps its momentum: the controller's `OnGround` is required, so the 90 ms grace after an edge is exempt too); a ground sit; **a slope the shoes cannot hold** (tan theta above mu_s of the pair: it uses the same test as brief 111, now one method, `ShoesHoldTheGround`); a push that goes on (`_pushGoingOn`, brief 111: the avatar resists as before and its walk is not limited while it lasts); a sit on a prim (no character). **A rider is not exempt in the way the brief's list reads**: the walk is the avatar's own on the floor and is limited by the floor's grip; the floor's velocity is added to it by the move and is not the walk, so the rider is carried at the floor's speed at once (test: 0.5 s of walk on a floor of friction 0.01 moved the rider 0.17 m across a floor that moved 3 m/s, 0.4 m by the ramp, and it stayed within 0.02 m of the floor's centre). A key let go is a zero walk at once, as before (the avatar does not skid out of a walk: the skid of a walk is the part of brief 108); and the avatar on ice still stops and starts again (a 3 m/s push on a floor of 0.05 stopped, and its run began at the formula's 1.17 s).

**Click to walk** is the same walk (the region steers it with the key's velocity toward the point and lets go at the point): on the terrain a 5 m walk arrived in 3.39 s and, on a floor of 0.01, in 3.78 s, stopping 0.06 to 0.08 m short either way (a physics-level test with the key held until the point; the region's autopilot was not driven here).

**What is rough and waits for brief 108.** (1) The limit is on the commanded velocity of the walk, not a force on a body: no per-foot contact, no weight shift, no slope effect on traction (a slope the shoes can hold has the pair's flat a_max; the slope's own pull is not in it), and no momentum of the walk after the key is let go. (2) k = 1.6 and the pivot's 8 are guesses calibrated to leave the terrain alone, to be tuned by the owner's walk (card 41). (3) The pair of the shoes is the one row of `Material.AVATAR_SHOES`: shoes with different friction (bare feet, boots, skates) wait for the avatar as a body. (4) **The animation**: the viewer plays the walk or run animation at its full pace as soon as the key goes down, so on ice the avatar shows a full stride while it moves slowly (the region has no slip animation and the walk's speed is not sent to the animation). (5) **The viewer's prediction**: the viewer extrapolates the avatar from the velocity the region reports, which is the limited walk (it rises over seconds on ice), so the extrapolation lags a little; the dead-reckoning check already corrects a drift over 0.1 m. Nothing was changed for either; neither was looked at in a viewer by the worker. (6) The key let go on ice stops the walk at once, which looks wrong beside a slow start: the skid of a walk is brief 108's.

**No stored data changes**, no setting, no schema, no version number; computed in the physics step.
