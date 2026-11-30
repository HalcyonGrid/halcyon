# 0009. A jump at a ledge climbs it

- Status: Accepted 2026-11-29 (the owner's answers are under "Owner questions")
- Date: 2026-11-29 (proposed and accepted)

## Context

Brief 112 makes the jump key the designed jump of ADR physics/0007 item 8: a take-off of sqrt(2 g x 0.5 L) that lifts the feet half the hip height L. On the 10.0 branch the jump had been about 3 m (an old 8 m/s impulse added to the take-off), and residents have been jumping onto things that a jump of half the hip height no longer reaches: a 1 m wall, a table, a crate, a stage. The owner decided on 2026-11-29 that a **climb** is the remedy, and that it ships with the small jump or neither ships: a release with the smaller jump and no climb would give residents the loss with no way back up.

The idea (the owner's): an avatar that presses the jump key while it faces an obstacle with somewhere to stand on top within its reach goes up onto it instead of hopping. Second Life has no climb, so this is a Halcyon extra, not parity.

### The owner's decisions (2026-11-29)

1. **The climb is on for everyone. There is no switch**: no setting, no flag, no estate or region option. "If we get abuse or problems we can add the switch later." This record says what abuse would look like and how it would be seen (section 5), and designs no switch.
2. It ships **with the jump change** of brief 112, in 10.0, if the design is small and safe; this record gives the build estimate and a yes or no (section 8).
3. **Parcel, object and permission rules are unchanged**: an avatar that could not stand there by walking cannot climb there.
4. Not in scope: a vault over a wall, a double jump, wall running, a crouch or crawl onto a low ledge (brief 106, held for 10.x), climbing a ladder or a rope, hanging from a ledge.

### What the avatar is, in numbers

Everything below is a function of the avatar's own body as ADR physics/0007 items 7 and 8 compute it from the sliders (`Halcyon.Framework.AvatarBody`), so a short avatar climbs less and a tall one more, in the same proportions:

| | every slider at its minimum | the default appearance (every slider at 100/255) | every slider at the middle | every slider at its maximum |
| --- | --- | --- | --- | --- |
| Hip height L, m (`AvatarBody.HipHeight`) | 0.608 | 0.920 | 1.006 | 1.404 |
| Height without shoes H, m | 1.231 | 1.642 | 1.755 | 2.280 |
| Walk, sqrt(0.25 g L), m/s | 1.22 | 1.50 | 1.57 | 1.85 |
| Step-up asked of the controller, 0.33 L, m | 0.20 | 0.30 | 0.33 | 0.46 |
| Highest sharp edge walked up (measured, check 56: 0.33 L + 0.115) | 0.32 (0.30 measured) | 0.42 | 0.45 | 0.58 (0.60 measured) |
| Jump, 0.5 L, m | 0.30 | 0.46 | 0.50 | 0.70 |
| **Climb reach, 1.2 L, m (this record)** | **0.73** | **1.10** | **1.21** | **1.68** |

**The jump in words**, as brief 112's documents give it: about **0.46 m with the default shape** (every slider at 100/255, L = 0.920) and **0.50 m at the middle sliders** (every slider at 0.5, L = 1.006). This record uses the same wording.

The avatar's capsule (`JoltCharacter`) has the radius r = **0.2 m** for every avatar (the minimum `JoltCharacter` gives it; the presence sends no width) and the height the presence sends (the avatar's size); its feet are the capsule's lowest point, `Position.Z - height / 2`, which the controller holds `CONTACT_OFFSET` (0.015 m) above what it stands on.

### What the viewer has

The viewer's built-in animations (the region's `data/avataranimations.xml`, and the viewer's own list of built-in animation states, read in Firestorm 7.3.0's source on 2026-11-29) have **no climb, mantle or ledge animation**. The nearest are PREJUMP (a crouch before a jump), JUMP (the held pose in the air), HOVER_UP (a flying pose rising, arms out), SOFT_LAND and LAND, CROUCH and CROUCHWALK, STANDUP (getting up after a long fall: section 6) and SIT_TO_STAND. Every one of them is a **viewer built-in**: the region names it by its id (`bin/data/avataranimations.xml`) and ships no asset for it, as for every movement animation it sends. **Halcyon has no first-party animation of its own** (the twelve animation assets of `bin/assets/AnimationsAssetSet` are of unrecorded origin, `docs/asset-provenance.md` group G16, and none is a movement). Linden animations may not be imported: an animation is a first-party asset with a documented origin or it is not added (`docs/asset-provenance.md`).

## Decision

### 1. When a jump is a climb (the trigger)

A climb is considered **only on the jump key's edge**: the update of the viewer in which `AGENT_CONTROL_UP_POS` goes from up to down (the place in `ScenePresence.HandleAgentUpdate` where the key's movement flag is first set; the old 8 m/s impulse sat there until brief 112). A held key, a key repeated while the avatar is in the air and a bot's jump (a bot's path-following asks for one through `ShouldJump`, and it sends the key's flag too: the presence excludes bots by `IsBot`, owner question 4) are jumps. Everything that is not a climb is **brief 112's jump unchanged**, through `JoltCharacter.Jump`: a refused climb is never a smaller or different jump.

**The presence's conditions** (on the agent update's thread; a climb is asked for only when every one holds, and otherwise the jump goes ahead as today):

1. a root agent and not a bot, not a child agent, not in transit (`IsInTransit`, `IsInTransitOnPrim`), with a physics actor;
2. not sitting on a prim (`m_posInfo.Parent`), not sitting on the ground (`m_sittingGround`), movement allowed (`m_allowMovement`: an estate's freeze);
3. not flying (the fly control of this update, `m_forceFly` included);
4. no script holds the avatar: no `llMoveToTarget` of an attachment or autopilot under way (`m_moveToPositionInProgress`), no constant force on the avatar (`JoltCharacter.ConstantForce` zero); a script that took the jump control without passing it on (`llTakeControls`) already removes the key before it reaches the movement;
5. at a walk or slower: not running (always-run on with a horizontal key down is a run; a running jump is a jump, the brief's rule);
6. **never near a region edge** (section 5): the climb's whole footprint stays inside the region;
7. **never into land the avatar may not enter** (section 5).

**The character's conditions** (on the physics thread, in the same command that makes the jump, so they are read in the state the move will use):

1. not disposed, not suspended (a crossing), not flying, not held in a ground sit (`GroundSitHeld`);
2. standing: the last move's ground state `OnGround` (not steep ground, not the 90 ms ground-contact grace);
3. not being pushed: the avatar's own horizontal velocity (`_vForces`, a push, a skid, a slide) under 0.1 m/s, and, once brief 111 has merged, no push going on (its push streak, `PUSH_STREAK`);
4. at walking pace or slower: its speed over the floor it stands on at most 1.05 times its walk (the run is twice the walk);
5. the probe guard and the cooldown of section 5 allow it.

**Facing a climbable edge** is the probe's (section 3): the face must be within **r = 0.2 m** of the capsule ahead along the avatar's heading (the yaw of its body rotation, brief 112's `HeadingOf`; the camera's pitch plays no part), and turned towards the avatar within **45 degrees** (the face's normal against the heading).

### 2. How high: the reach

- **The top's height above the feet, h, must be above the highest edge the avatar walks up and at most its reach**: **h_min < h <= h_max**, with
  - **h_min = 0.33 L + r (1 - cos 65 degrees) = 0.33 L + 0.115 m**: the controller's own stair step (`AvatarBody.StepUp`, `WalkStairsStepUp`) plus what its rounded foot climbs of a sharp edge by itself (the measured walk limits of check 56: 0.30, 0.45 and 0.60 m at L 0.61, 1.006 and 1.4). Below it the avatar walks up, and the jump key there is a jump: a climb never replaces a hop onto a curb;
  - **h_max = min(1.2 L, 1.7 m)**.
- **Why 1.2 L.** It is the owner's starting number, and it reads as the jump plus a pull: the jump's own take-off brings the feet to 0.5 L, and the arms bring the body the remaining 0.7 L. Measured against the viewer's skeleton (`avatar_skeleton.xml`, the same file ADR physics/0007 item 8 takes L from, at its unscaled lengths: the waist joint `mTorso` 1.151 m above the sole, the chest joint `mChest` 1.356 m, the shoulder 1.521 m, against a hip height of 1.020 m), 1.2 L is between the waist (1.13 L) and the chest (1.33 L): a top a person puts both hands on with the elbows bent and pushes up over, a mantle, never a hang from the fingertips (the shoulder is 1.49 L). The skeleton's torso is not scaled by the leg sliders, so the proportion is a reference, not a law: **1.2 is a tunable guess**, to be tuned on the owner's card (`AvatarBody.ClimbReach`).
- **The cap of 1.7 m** is 1.2 times the largest hip height the sliders give (1.404 m), rounded up: it binds for no shape the sliders make, and it bounds the probe's lengths and anything a later body (a scaled one) could ask for. A guard, not a physical number.
- **A standable top**: the centre of the destination and four points of a footprint around it (section 3) all on something the avatar can stand on, the centre's surface no steeper than the controller's walkable slope (`MAX_WALKABLE_SLOPE`, 65 degrees; a top the avatar can walk onto, even if it then slides as ADR physics/0008 item 5 says it does above about 33 degrees), and every footprint point within the step-up (0.33 L) of the centre's height.
- **Headroom for the standing avatar**: the avatar's own capsule, at its own height, must fit at the destination 0.05 m above the top, and on the way there (section 3's sweeps). There is no crouching capsule (a crouch is an animation; brief 106 is held for 10.x), so a top with less headroom than the avatar's height is refused.
- **The controller's step height is not changed.** Tops at or below h_min stay the stair walk's; the jump lands on what it lands on; the climb covers the band between h_min and h_max. During the climb's forward phase the stair walk stays as configured, so a small thing on the top (a book, a rug) is stepped onto as by any walker.

### 3. How the region looks for a ledge (the detection)

**What counts as a surface** (the same filter the controller's own collisions use, `JoltCharacter.OnContactValidate`): the terrain, and every prim body whose collision group is `Normal`, static or physical, the avatar's own inner body excepted. **Not surfaces, ignored by every probe**: phantom prims, volume-detect prims, physical phantoms, sensors and water (the sea is not a body; a ray passes through it to the sea floor, and a ledge under water is climbed as it would be walked). **Other avatars block**: an avatar's inner body met by any probe or sweep refuses the climb (a climb never goes onto, over or through another avatar). **Moving things**: the body of the face and the body of the top must each move at under **0.1 m/s relative to the floor the avatar stands on** (the terrain is at rest; a guard: under it a body is resting or riding the same floor), so a vehicle or platform going past is refused and a crate on the deck the avatar rides is not. **A physical top lighter than the avatar** is refused: a person pulling up onto a free body lighter than themselves pulls it over instead (a statics reading: the pull on its edge is about the climber's weight, more than its own weight can hold); a static or a physical top of at least the avatar's mass is climbed.

**The queries**, in the heading frame (x along the heading, y to the left, z the world's up), from the capsule's centre p and the feet z_f. All are made on the physics thread, in the character's move, with Jolt's narrow-phase queries (`JoltWorld.RayCastAll` and a new `JoltWorld.CastShape`):

1. **The face: three rays forward** from the capsule's axis, each of length **r + 0.2 m** (the capsule's radius and the gap of section 1), at the heights z_f + h_min + 0.01 (*session 1 found 0.05 leaves a band of 0.05 m above the walked edge that no ray sees: see the note at the end*), z_f + (h_min + h_max) / 2 and z_f + h_max - 0.05. The face is the nearest surface hit by any of them whose normal n is a wall's (n.z under cos 65 degrees: steeper than walkable) and faces the avatar (-n . heading at least cos 45 degrees); x_face is its distance along the heading. No such hit: no ledge, a jump.
2. **The top: one ray down** at x_d = x_face + r + `CONTACT_OFFSET` + 0.05 (the destination's axis: the capsule wholly past the edge, by 0.05 m), from z_f + h_max + 0.05 down to z_f + h_min. The first surface hit is the top, at height h above the feet. Refused when the ray starts inside something (a hit at fraction 0: a wall taller than the reach), when the terrain at that point is above the ray's start, when nothing is hit (no top in the band: a post, a thin fence board seen edge-on, a drop behind the face), or when h is outside (h_min, h_max] or the top's normal is steeper than walkable.
3. **The footprint: four more rays down**, from the same height, at x_d +- 0.8 r along the heading and +- 0.8 r to the side (a 0.32 m cross inside the 0.4 m body). Each must hit a surface within 0.33 L of h. A rail, a fence top, the edge of a narrow shelf or a pole is refused here.
4. **The way up: the avatar's capsule swept straight up** (`CastShape`, the controller's own capsule at its own radius and height) from p to p_up = p + (0, 0, h + 0.05).
5. **The way over: the capsule swept along the heading** from p_up to p_dest = p_up + x_d heading. Any surface or avatar met by either sweep refuses the climb (a hit that only touches the capsule as it starts, at a fraction under 0.001 and a depth under 0.03 m, is ignored unless the move goes into the contact: the floor it stands on and the face it leans on are not in the way): a ceiling over the avatar, a slab over the top with less headroom than the avatar, a wall or a slot narrower than the body behind the edge, a thin wall anywhere on the way. The sweeps are swept, so a wall of any thickness is met; nothing is tested only at its ends.

The probe is **a clean refusal before anything moves**; it is not what keeps the avatar out of walls. The motion (section 4) is the controller's own swept moves, and it stops at whatever the probe did not see (something that arrived after it, a thin wall the fallback below missed), and then the climb is abandoned.

**The binding.** JoltPhysicsSharp 2.23 wraps `NarrowPhaseQuery.CastShape` (`JPH_NarrowPhaseQuery_CastShape`, as it wraps `CollideShape`); its `CollideShape` path transposes the transform it is given (`JoltWorld.Overlap`, guarded by `OverlapFindsWhatIsThere`). The build's first test is the same guard for `CastShape` (a capsule swept at a box finds it at the right fraction, a capsule swept past it does not). If the binding's cast cannot be made right, the sweeps 4 and 5 become overlap tests (`JoltWorld.Overlap`) of the capsule at stations no more than r / 2 apart along each leg: a wall thinner than that between two stations is then left to the motion's own stop, and the climb is abandoned against it instead of refused before it starts.

**What it costs, and why it stays bounded.** A probe is 8 rays and 2 capsule sweeps, and it runs only on a jump key's edge that has passed every condition of section 1 (standing, still or walking, not pushed, outside the cooldown), so an avatar probes at most once per jump, and a jump lasts 2 sqrt(2 x 0.5 L / g), 0.61 s at the default appearance. Two guards bound it whatever the viewer sends:

- **the probe guard**: at most one probe per avatar in 0.25 s (`CLIMB_PROBE_INTERVAL`, a guard; a key edge sooner is a jump with no probe);
- **the step budget**: at most **8 probes in one physics step of a region** (`CLIMB_PROBES_PER_STEP`, a budget guard, counted in `JoltScene` and reset each step); a probe over it waits for the avatar's next move (one move, 30 ms, later), and its jump or climb with it.

The build measures a probe (a test that times a thousand probes in a scene of a few thousand prims, as physics/0007's spikes measured the air); **the budget is 0.2 ms a probe**, so the worst case is 1.6 ms of the 15 ms step, once, and the usual cost is nothing.

### 4. How the avatar goes up (the motion)

**Through the controller, by velocity, never placed.** A climb is two phases of ordinary controller moves (`JoltCharacter.Move`, the `CharacterVirtual`'s swept, sliding `ExtendedUpdate`), at constant velocities:

1. **Rise**: straight up at v_climb until the feet are 0.05 m above the top (a rise of h + 0.05). Jolt's stick-to-floor pass does not act on a character that moves up, as for a jump.
2. **Over**: along the climb's heading at v_climb until the axis has gone x_d (0.48 to 0.67 m, from touching the face to the gap's far end). Then gravity resumes from zero and the avatar settles the 0.05 m onto the top as a short drop (about 0.1 s), landing as from any fall; a top that has gone by then is fallen past as any avatar falls.

**v_climb is the avatar's walk, sqrt(0.25 g L)** (Donelan and Kram's walking Froude number, the source of the gait in physics/0007 item 8): by the same dynamic similarity a climb takes a time that scales with sqrt(L / g), as a stride does. That a climber's body rises at its walking speed is a **tunable guess** (`AvatarBody.ClimbSpeed`). The duration is

**T = (h + 0.05 + x_d) / sqrt(0.25 g L)**,

about 1.1 to 1.2 s for a top at the full reach at the middle sliders (0.80 s up, 0.31 to 0.42 s over), 1.0 to 1.2 s at the minimum and 1.2 to 1.3 s at the maximum; a 0.6 m top at the middle sliders takes about 0.7 s. Constant velocities give the viewer two velocity changes to follow (the climb's start and the turn from up to over), each a change of more than 1 m/s, which `SHARP_VELOCITY_CHANGE` sends at once; the viewer's own extrapolation follows a constant velocity well.

**What else moves the avatar while it climbs**: nothing of its own. Its own velocity (`_vForces`, `_vGravity`) is zero for the climb, gravity does not build up, the air's drag has nothing to act on, and the keys' command (`_vTarget`) is kept but not applied. **A floor it started on that moves** (a platform, a ship's deck) carries it: the floor's velocity at the start (the controller's ground velocity of its last move) is added to every move of the climb, so the climb is made relative to that floor (ADR physics/0008 amendment 2026-11-28 point 4 does the same for a jump), and on arrival the top's own ground velocity takes over, as any landing does. Nothing is folded into the avatar's own velocity, so nothing is given back on arrival.

**The climb is abandoned** (the avatar lets go) when:

- **it is blocked**: a move achieves, along the phase's direction and relative to the carried floor, less than half of what it was asked, two moves in a row (`CLIMB_BLOCKED_MOVES`, 2: the moves' own cadence, as brief 111's `PUSH_STREAK`; a solver guard). Something came into the way, or the probe's fallback missed a thin wall;
- **it runs long**: 1.5 T + 0.1 s has passed (a guard);
- **anything from outside acts on the avatar**: an impulse that would move it (a prim's hit by ADR physics/0008 item 1's rule, `llPushObject`, another avatar's shove, an attachment's `llApplyImpulse`) or a constant force set (`llSetForce` of an attachment): the climber is knocked off, and the impulse or force acts on it from then on;
- **its state is changed**: flight turned on (it flies from where it is, as the fly control always does), a sit or a ground sit, a position set (a teleport, a relocation), the controller made again (a size change), suspended (a crossing begins: section 5), removed.

**Letting go**: the avatar's own velocity becomes the carried floor's (as a jump's take-off folds it in) and nothing else, gravity acts, and it falls from where it is, beside the face it was climbing, onto what is below it. The climb is counted `aborted` (section 5). It never ends inside or beyond what blocked it, because the controller never went through it.

**Control while climbing**: the keys are ignored until the climb ends (it is short); releasing the jump key does not end it (a viewer's tap lasts about a tenth of a second); the climb's heading is fixed at its start, and a turn of the body during it turns the avatar's look and not its path. The fly control is the one key that ends it (above).

**With brief 111's braking**: a climb starts only when the avatar is not pushed (section 1), it is in the air for the brakes (no braking during it), and it ends standing with no own velocity, so there is nothing to brake on arrival. **With brief 112's heading**: the climb's direction is `HeadingOf` the body rotation at the key's edge; the climb never follows the camera's pitch.

**The end state**: standing on the top, the feet on it within the controller's contact offset, own velocity zero, `CollidingGround` true, the keys' command applied from the next move (a forward key still held walks on, the walk's ramp from its start as after any standstill). A top that rides (a moving platform) carries it from the first move, as ADR physics/0008's ride does. The character marks the arrival (a one-shot flag the presence takes, `JoltCharacter.TakeClimbArrival`), and the presence ends the climb with the stand-up animation (section 6). An abandoned climb sets no flag: it lands as any fall does.

**What the scene presence and scripts read during the climb**: the character reports itself **in the air** for the climb (`IsColliding` and `CollidingGround` false), as it does during a jump, so the presence's animation stays the jump's and a script's `llGetAgentInfo` has `AGENT_IN_AIR`, as for a jump; the contacts of the climb's moves are reported as any walker's (section 6).

### 5. Safety and fairness

**Nothing an avatar could not do by walking there.**

- **Land it may not enter.** Before asking for a climb, the presence tests the land under the climb's footprint: the bounding box of the rectangle from the avatar's axis to x_d + r ahead (at most 0.87 m: the destination's far side) and r to each side. Land is in 4 m cells, so every cell that rectangle touches holds a corner of its bounding box; for each of the four corners `Scene.TestBelowHeightLimit` is asked at the avatar's own height, and any corner in land that refuses the avatar (a ban, an access list, a group-only parcel) refuses the climb. It is conservative (a top in allowed land with a banned cell within a metre is refused) and needs no round trip from the physics thread, where a parcel's access test (which may read group membership) must not run. The land module's own enforcement (the bounce of `handleAvatarChangingParcel`) is unchanged, and a climb that somehow ended in such land would be bounced as a walker is.
- **No-fly land**: a climb is not flight; it is allowed where walking is, as a stair is.
- **Objects**: Halcyon has no rule that forbids standing on an object, so there is no per-object test; the climb never makes anything phantom or skips a collision, and a prim's script sees the avatar as it sees a walker (an ejecting or bouncing script works as usual).
- **Region edges: refused near an edge, never carried across.** The presence refuses a climb when any corner of the footprint's bounding box above is within **0.5 m** of a region edge (a guard: the capsule's 0.2 m, plus the 0.0312 s look-ahead of `CheckForBorderCrossing` at the climb's speed, under 0.06 m, plus a margin), with or without a neighbour. So a climb never starts a crossing. The alternative, completing a climb across a border, would carry the climb's state in the crossing's messages: a wire change, a rolling-upgrade rule (ADR 0047) and a crossing test for 0.5 m of the region's edge; not worth it.
- **A crossing that begins anyway mid-climb** (a moving deck carrying a climbing avatar to the edge) suspends the character (`Suspend`), and **that abandons the climb** before anything is sent: the avatar crosses as a falling avatar with the floor's velocity, the state ADR physics/0008 "What a crossing needs" already carries. No climb state is ever in a crossing.
- **Moving platforms**: carried, as section 4 says; a top moving relative to the avatar's floor is refused.
- **Other avatars**: block every probe and sweep (never climbed onto, over or through), and a shove during the climb knocks the climber off.

**What abuse looks like, and what holds it.**

| Abuse | What holds it |
| --- | --- |
| Climbing through a thin wall, or into a room through a gap narrower than the body | The sweeps of section 3 meet a wall of any thickness and refuse; the motion is the controller's swept moves, so even a wall the probe missed (one that arrived after it, or the fallback's stations) stops the climber, who then lets go on the near side. Nothing is placed |
| Floating up a stack of thin prims | A climb needs a footprint (thin prims edge-on are refused), the avatar standing still or walking on a standable top, a new key edge, and a **cooldown of 1.0 s after a climb ends** (`CLIMB_COOLDOWN`, a tunable guess) before the next. A stack climbed as fast as it can be rises at most 1.2 L per (T + 1.0 s), **0.55 m/s at the middle sliders**: slower than walking up a stair of 0.18 m risers on 0.28 m treads at the walk's 1.57 m/s, which rises 0.85 m/s (both stair numbers unsourced, the building-code figures as recalled, as in physics/0007). So a stack lets no one rise faster than a staircase would, and flying (allowed wherever flight is) is far faster still |
| Getting out of an enclosure, a cage or a jail whose walls are lower than the reach | Not held, and not new: the 3 m jump of the 10.0 branch got over such walls too, and flight does. The parcel's rules are what keep an avatar out of land, and they are kept (above). Not abuse (the owner, 2026-11-29: "previous avatars could just jump over such"), and no advice to builders is given |
| Spamming the jump key to load the region | The probe guard (one probe in 0.25 s per avatar) and the step budget (8 probes a step); a refused climb is a jump, which the jump's own physics limits |
| Climbing onto someone else's avatar, a moving vehicle, a balloon | Refused by the probe's filters (section 3) |
| Climbing across a border or into banned land | Refused before the probe (above) |

**There is no switch**, by the owner's decision. **How abuse would be seen**, so that the owner can decide later whether one is needed:

- **A metric**: `halcyon.physics.avatar.climbs`, an observable counter of the `Halcyon.Physics` meter (`PhysicsMetrics`), with `halcyon.region.id` and `outcome` from the fixed list `climbed`, `aborted`, `refused` (a ledge face was found and the climb refused: too high, no footprint, too steep, no headroom, the way blocked, a moving or light top, an avatar in the way, the cooldown). The scene keeps `Interlocked` totals and the callback reads them (rule 14 of AGENTS.md; a row in `docs/metrics.md`). A region whose `aborted` share is high is a region where climbers are being knocked off or where walls are being tried; a region whose `climbed` rate is far above its avatars' is one where something is climbed in a loop.
- **Log lines**: a `DEBUG` line per climb (`[CLIMB]`: the agent's id, the outcome and its reason, the top's height and the climb's duration; never a name or a position beyond the region's metres); a **`WARN` line when one avatar completes more than 20 climbs in 60 s** (`CLIMB_WARN_COUNT`, a detection threshold and not a limit, a tunable guess), at most once per avatar in 10 minutes.
- **What would make a switch worth adding**: owners reporting climbs into places they meant to close with low walls, the `WARN` line recurring for the same agents, or the climb's cost showing in the physics frame. None of this is designed now.

### 6. Scripts and viewers

- **No new LSL**, no constant, no event, no change to any function's result. A climb is an ordinary movement to a script: `llGetPos` and `llGetVel` follow it (the climb's velocity in each phase), `llGetAgentInfo` has `AGENT_IN_AIR` during it as for a jump, `llGetAnimation` reads `PreJumping`, then `Jumping` for the climb, then `Standing Up` for a second and then `Standing` (or `Walking`, a key held; the section below), and **collision events are as usual**: the face and the top are touched by the controller's moves and reported as a walker's touches are (`collision_start` on the face prim as the avatar rises, on the top as it lands), volume-detect prims passed through on the way report as usual. A script that takes the jump control without passing it on gets no climb and no jump, as today.
- **What a viewer sees**: the avatar's terse updates (position and velocity), a climb's two velocity changes sent at once, and the animation the region sends.
- **The animation (the owner's answer 1): the jump's own sequence, ended with the stand-up of a long fall.**
  - **The rise and the move over**: PREJUMP and JUMP at the key's edge (`AddNewMovement` sends them for a jump, and a climb is asked for at the same place), and JUMP held through the climb, because the character reports itself in the air and `GetMovementAnimation` keeps JUMP until the avatar touches down. HOVER_UP for the rise was considered and not chosen: it is a flight pose, and a viewer that sees it may treat its own avatar as flying.
  - **The end: STANDUP**, the built-in animation with the state name **"Standing Up"** (id `3da1d753-028a-5446-24f3-9c9b856d9422` in `bin/data/avataranimations.xml`): Second Life's getting-up after a hard landing from a long fall (its `llGetAnimation` state "Standing Up"; recalled from Second Life's documentation of `llGetAnimation`, not re-read). The viewer registers it as a fall motion (the body aligned to the ground under it), and when it finishes the viewer sends its finish-animation control and, one time in three, asks for BRUSH (dusting itself off): read in Firestorm 7.3.0's source on 2026-11-29. Halcyon's region ignores that control (it handles no finish-animation flag) and nothing changes there.
  - **What Halcyon plays after a long fall today is not STANDUP**: `ScenePresence.GetMovementAnimation` plays **LAND** ("Landing", `7a17b059-12b2-41b1-570a-186368b6aa6f`) when an avatar that has been in FALLDOWN for more than a second touches down with no movement key, held for a second by `m_animPersistUntil`, and `StopFlying` plays LAND too; a shorter fall or a jump ends in SOFT_LAND. **Nothing in the region triggers STANDUP**: the climb is its first use. It is a viewer built-in like every movement animation the region sends, not a first-party asset; **Halcyon has no first-party animation**, so none of its own could serve.
  - **How the climb plays it**: when the presence takes the character's arrival flag (section 4), it sets STANDUP with `TrySetMovementAnimation` and holds it with `m_animPersistUntil` for **1.0 s** (`CLIMB_STANDUP_HOLD`: the same second LAND and SOFT_LAND are held for; a tunable guess, the animation's own length is the viewer's and was not measured), in place of the SOFT_LAND the jump's rules would give. Then the ordinary rules: STAND, or WALK with a key held. As for LAND today, a key pressed during that second does not cut the animation short; the avatar is free to move under it (the region does not freeze it, as Second Life is remembered to do during a stand-up). An abandoned climb is a fall and ends as falls do.
  - **A first-party suite of climb animations follows in 10.x** (the owner): each a generated asset with a documented origin (a generator in the repository with its test, as `Halcyon.StarterOutfit` makes the outfit, recorded in `docs/asset-provenance.md`), which then replaces JUMP held and STANDUP here.

### 7. What the documents say, and the tests

**The documents the build writes** (in the commit of the behaviour, as each brief's docs are):

- **`docs/compatibility.md`**: a row (the next free number when it merges), *changed behaviour*, no setting, no stored format: "**A jump at a ledge climbs it (handoff brief 113)**: the jump key pressed while standing or walking, facing a ledge whose top is above what the avatar walks up and at most 1.2 times its hip height (1.10 m with the default shape, 1.21 m at the middle sliders), with room to stand on it, climbs it in about a second instead of jumping; anywhere else, and while running, flying, sitting, pushed or held by a script, it is the jump. No LSL changes; a script sees a movement, collisions as usual, `llGetAnimation` `Jumping` during the climb and `Standing Up` at its end. Never into land the avatar may not enter, never within 0.5 m of a region edge, never through anything."
- **`docs/upgrading.md`**: an item beside brief 112's jump item, and one line in the summary list. Its text: "**Jumping no longer reaches a 1 m ledge, but a jump at a ledge now climbs it.** The jump is the designed jump, half your hip height (0.46 m with the default shape, 0.50 m at the middle sliders). In its place, press the jump key while you face a wall, a crate, a table or a stage with room to stand on top, standing or walking up to it: you climb onto it, up to 1.2 times your hip height (1.10 m with the default shape, 1.21 m at the middle sliders; 0.73 m for the smallest shape, 1.68 m for the tallest). Running, flying, sitting, or being pushed, the key jumps. You cannot climb into land you may not enter, within half a metre of a region's edge, onto another avatar or onto something moving or light enough to tip. The climb shows the jump's animation and ends with the stand-up of a long fall; climbing animations of its own come in a later 10.x release. No setting, nothing to run."
- **`docs/release-notes/10.0.0.md`**: one line with brief 112's: the jump is the designed jump, and a jump at a ledge climbs it.
- **`docs/physics-validation.md`**: a section "A jump at a ledge climbs it (brief 113, ADR physics/0009)" with one check (the next free number; 71 if brief 112's check 70 has merged): "**A jump at a ledge climbs it.** On the walk field (or with boxes you rez in the build area: 2 m wide, tops at 0.6, 0.9, 1.2 and 1.5 m, and one 3 m wall). Walk up to the 0.6 m step and press the jump key: *expect* you climb onto it in about two thirds of a second, with the jump's animation, and stand on it. Do the same at 0.9 and 1.2 m, standing still and walking; *expect* the same, slower (about a second at 1.2 m), and at the middle sliders 1.2 m is at the limit. At 1.5 m and at the wall: *expect* a plain jump (0.46 m with the default shape). Run (Ctrl-R) at the 0.9 m box and jump: *expect* a jump. Face the box at 60 degrees: a jump; at 30 degrees: a climb. Jump at the 1 m fence of the fenced pad: a jump (its top is too narrow). Put a slab over a box with less room than your height: a jump. Build a moving floor (a large physical prim a script moves slowly, with a 0.8 m box linked on top), stand on it and climb the box while it moves: *expect* you are carried and end on the box, riding. Climb twice in a row: the second within a second of the first is a jump. Ban yourself from a parcel (an alt's land) and climb a box at its line from outside: a jump. Climb a box 0.3 m from a region edge: a jump. *Say* how the climb looks (the jump's pose held while you rise, then the stand-up of a long fall on the top, sometimes followed by the viewer's own dusting-off) and whether its speed feels right. *Tune:* `AvatarBody.ClimbReach` (1.2), `AvatarBody.ClimbSpeed` (the walk), `JoltCharacter.CLIMB_COOLDOWN` (1.0 s)." The section's "How far Second Life is from reality" row: Second Life has no climb (a jump is a fixed hop), a person mantles a ledge up to about chest height (unsourced), Halcyon before the brief: none, after: 1.2 L.
- **`docs/metrics.md`**: the counter's row.
- **This record**: an "as built" amendment (what the build found), and its status in the README.

**The owner's card** (the walk card for the climb, beside brief 112's jump card), its steps: the check above, in this order, on the default appearance and then on a short and a tall shape (the sliders' Height and Leg Length at their ends), with what to report: the look of the climb, whether the speed is right, whether 1.2 L reaches what it should, and any place a climb did what walking could not.

**The tests, written red first, with real Jolt and a real presence.** Two fixtures: `tests/Halcyon.Physics.Tests/JoltPrimTests.Climb.cs` (the character in a real `JoltScene`, stepped at 15 ms with avatars moving every other step, as `JoltPrimTests.RealAvatar` does; boxes, terrain, moving bodies, three bodies: L 0.608, 1.006, 1.404), and `tests/Halcyon.Region.Tests/AvatarClimbTests.cs` (a real `ScenePresence` in `SceneHelper.CreateFullScene`, driven by `HandleAgentUpdate`, as brief 112's `AvatarJumpPhysicsTests` does). **Every refusal asserts brief 112's jump exactly**: an apex of 0.5 L within 0.01 m, so a refused climb is shown to be the jump and nothing else. Positions are sampled every step, so "never inside" is asserted on every step, not at the end.

| Case | Expect |
| --- | --- |
| **Positive** | |
| Static boxes 2 m wide with tops at h_min + 0.02, 0.6 L, 0.9 L and 1.19 L, the avatar standing 0.05 m from the face, for each of the three bodies | standing on the top, the axis x_d +- 0.05 m from the start, the feet within 0.03 m of the top; the duration T within 10%; own velocity zero; `CollidingGround` true; the climb counted `climbed` |
| The same walking into the box at the walk and jumping 0.1 m from it | the same |
| A static box at 30 degrees off the heading | climbed; at 50 degrees: the jump |
| A 300 kg physical crate of 0.9 L | climbed (the crate may shift, the avatar ends on it) |
| The forward key held through the climb | walks on along the top after arrival |
| A 6 x 6 m platform moving at 1 m/s carrying a fixed 0.8 L box, the avatar riding the platform | climbed, ending on the box riding it, within 0.1 m of where the same climb on a still platform ends (in the platform's frame) |
| The presence: the animation and the script's view | PREJUMP then JUMP at the key, JUMP throughout, STANDUP on arrival held 1.0 s, then STAND (WALK with the forward key held); an abandoned climb ends without STANDUP; `AGENT_IN_AIR` during; `collision_start` on the face and on the top (a script in each box) |
| **Refusals** (each the jump) | |
| A top at 1.25 L, a 3 m wall | too high (a top 1.2 L above the feet is climbed at 1.21 L over the ground at the middle sliders: the feet stand 0.015 m above it) |
| A curb below h_min (0.25 L) | the jump (the avatar walks up it with the forward key) |
| A rail 0.05 m wide at 0.8 L; the walk field's 1 m fence | no footprint |
| A wedge whose top is at 70 degrees | too steep |
| A slab over the top leaving the avatar's height less 0.1 m; a ceiling over the avatar below h + its height | no headroom (the over sweep; the up sweep) |
| A slot 0.3 m wide through a wall behind the edge | the way blocked |
| A phantom box and a volume-detect box of 0.8 L | not ledges: the jump (and the avatar passes through them as it does) |
| Another avatar standing on the top, and one standing between the avatar and the face (the face at 100.7 m with the second avatar at 100.46 m: the face within 0.2 m of its surface) | refused |
| A 10 kg physical box of 0.8 L | refused (lighter than the avatar) |
| A platform sliding past at 1 m/s, the avatar on the terrain | refused (the top moves) |
| The key's edge in the air, flying, sitting on a prim, sitting on the ground, an attachment's `llMoveToTarget` under way, a constant force set, a shove going on, the own velocity above 0.1 m/s, always-run with the forward key | no climb |
| A second climb within 1.0 s of the end of the first; again after 1.0 s | the jump; then climbed |
| The presence with land: the box in a parcel that bans the agent, one with an access list it is not on, a group-only one; then the same box in allowed land | the jump, three times; then climbed |
| The box 0.3 m from the east edge; at 1.0 m | the jump; then climbed, and no crossing begins (`IsInTransit` never true) |
| A held jump key, and a bot whose path asks for a jump (`ShouldJump` with the key's flag) at a ledge | the jump |
| **Aborts** | |
| A slab placed over the avatar after the climb starts | `aborted`; the avatar falls and lands on the ground below; never above or inside the slab at any step |
| A 0.01 m wall placed between the avatar and the destination during the rise | `aborted` at the wall; never beyond it at any step |
| A 100 kg box at 2 m/s hitting the climber | `aborted`; the hit's exchange acts on it |
| Flight turned on mid-climb | flies from where it is, no fall |
| A teleport mid-climb | ends; no carried velocity |
| `Suspend` mid-climb (what a crossing does), then `Resume` | the climb is gone; the avatar falls as an ordinary one |
| **Abuse** | |
| A staircase of five steps of 0.9 L each 1 m deep, climbed with key edges as fast as they are allowed | all five climbed; the ascent no faster than 0.9 L per (T + 1.0 s) |
| A 0.01 m wall standing on the top at the destination | refused; never beyond it |
| 100 key edges in 10 s at a ledge (a fake clock) | probes at most one in 0.25 s, climbs at most one per T + 1.0 s, the metric's totals equal to the outcomes, one `WARN` line once more than 20 climbs fall in 60 s |
| 20 avatars pressing the key in the same step | at most 8 probes in that step, the rest in their next moves; every one climbs or jumps |
| The cost: a thousand probes in a scene of 2000 prims | 0.2 ms a probe or less (an `[Explicit]` measurement that prints, and a loose bound that asserts) |
| **Binding** | |
| `CastShape` of a capsule at a box and past it (the guard beside `OverlapFindsWhatIsThere`) | the box at the right fraction; nothing past it |

### 8. The build

**Files.** `src/Halcyon.Framework/AvatarBody.cs` (`ClimbReach`, `ClimbSpeed`, `ClimbMinimum`, the cap); `src/Halcyon.Physics/JoltWorld.cs` (`CastShape`); a new `src/Halcyon.Physics/JoltCharacter.Climb.cs` (the class made partial: the probe, the climb's state and moves, the abandon rules) with `JoltCharacter.cs` (`Jump` becomes `JumpOrClimb`, `SyncWithPhysics`'s branch for a climbing move, the abandon hooks in `AddForceSync`, `ReceivePrimHit`, `Position`, `Flying`, `GroundSitHeld`, `Size`, `Suspend`); `src/Halcyon.Physics/JoltScene.cs` (the step budget, the totals); `src/Halcyon.Physics/PhysicsMetrics.cs` (the counter); `src/Halcyon.Region/Framework/Scenes/ScenePresence.cs` (the key's edge, the presence's conditions, the land and edge test, the request in `AddNewMovement`); the two test fixtures above and a few rows in `tests/Halcyon.Framework.Tests` for the body numbers; the documents of section 7. Optionally a labelled row of climbing boxes on the walk field (`tools/Halcyon.SeedBuilder`, `deploy/compose/README.md`), so the card has fixed objects: a small addition to the seed's tables and tests.

**Order and dependencies.** Brief 112 is merged (the climb's fallback is its `Jump`, its heading its `HeadingOf`); brief 111 (the push streak) is not yet. The three sessions are the "Build plan" at the end of this record, each test-first and committed red then green, and then the independent review the repository's briefs always get.

**Estimate: three Sonnet sessions and one review session**, on the order of 1500 to 2000 lines with the tests.

**Does it fit the 10.0 freeze? YES**, on these grounds:

- **Small and contained**: one new partial file of the character, a branch in its move, one call site and a test of conditions in the presence; no stored format, no wire field, no LSL, no setting, no schema, no new process, no crossing code (a climb is refused near an edge and abandoned at a suspend).
- **Safe by construction**: it is reachable only through the jump key's edge after a dozen conditions, and every refusal is brief 112's jump bit for bit (asserted in every refusal test); the motion is the controller's swept moves, so the worst a fault in the climb can do is let the avatar go beside a wall, never put it inside one.
- **Test-first**: every case of section 7 is a test with real Jolt and a real presence before the code.
- **The conditions**: it must merge with brief 112 or not at all (the owner's rule), after 111 and 112, within the three sessions; if the `CastShape` guard fails, the overlap fallback keeps the design and costs part of a session. The owner's answer 1 keeps the animation out of the way: two built-in animations the region already names, no new asset (a new animation first would not have fitted 10.0).

## Owner questions

1. **The animation in 10.0.** Recommended: ship with the jump's own sequence (PREJUMP, JUMP held, SOFT_LAND), the look residents had when the old jump carried them onto a ledge, and make a first-party climb animation in 10.x. Alternative: no climb without its own animation, which by the owner's rule keeps the small jump out of 10.0 too.
2. **The reach.** Recommended: 1.2 L (between the skeleton's waist and chest), capped at 1.7 m (binding for no slider shape), tuned on the card. Alternatives: a lower cap (1.5 m would shorten the reach of every shape with a hip height over 1.25 m), or a fraction of the height H instead of L.
3. **Where the climb starts.** Recommended: just above the highest edge the avatar walks up (0.33 L + 0.115 m), so that every jump at something it could not walk onto climbs it. Alternative: above the jump's own 0.5 L, so that a jump at a knee-high box stays a hop (a standing jump does not move forward and would not get onto it).
4. **Bots.** Recommended: a bot's jump (its path-following's) is a jump and never climbs: a bot is driven by a script, and "no change to what a script sees" holds. Alternative: bots climb like residents.
5. **Running.** Recommended: a running jump is a jump (the brief's rule: walking pace or slower). Alternative: a run climbs too, at the climb's own speed.
6. **The speeds and the cooldown.** Recommended: the climb at the walk's speed (about 1.1 s to the full reach) and a cooldown of 1.0 s, both tuned on the card. They are guesses; the owner's feel decides.
7. **A physical top lighter than the avatar is refused** (it would tip), and **a moving top is refused**. Recommended as stated; the alternative is to climb anything a walker could step onto.
8. **Enclosures.** A wall lower than 1.7 m with an open top no longer holds an avatar (neither did the 3 m jump). Recommended: say it in the upgrade note and change nothing. The alternative would be a per-object rule that Second Life does not have.
9. **Brief 112's "0.46 m at the middle sliders"** should read "0.46 m with the default shape (0.50 m at the middle sliders)" in its documents (the context above). Recommended: correct it in brief 112's branch before it merges.

### The owner's answers (2026-11-29)

The owner accepted the record with these answers; the text above is written to them.

- **1.** **Ship with the jump's animation sequence, but end the climb with the animation of getting up from a long fall**; a first-party suite of climb animations follows in 10.x. That animation is **STANDUP** ("Standing Up"), the viewer built-in Second Life plays after a hard landing; Halcyon itself plays LAND after a long fall and has never sent STANDUP, and Halcyon has no first-party animation of its own (section 6 says which, where and how the climb plays it).
- **2 to 7.** **Accepted as recommended**: the reach min(1.2 L, 1.7 m); the climb starts just above the highest edge the avatar walks up; bots never climb; a running jump stays a jump; the climb at the walk's speed and a cooldown of 1.0 s, both tunable guesses; light and moving tops refused.
- **8.** **No advice to builders**: "previous avatars could just jump over such". The upgrade note and the documents say nothing to builders about walls; section 5's table keeps only the neutral fact.
- **9.** **Corrected in brief 112's documents**: about 0.46 m with the default shape, 0.50 m at the middle sliders; this record uses the same wording.

## What content will notice

- A jump at a ledge that the avatar faces, standing or walking, climbs onto it when the top is between what it walks up and 1.2 times its hip height and there is room to stand; it takes about a second at the full reach, shows the jump's animation and ends with the stand-up of a long fall.
- Everywhere else the jump key is brief 112's jump.
- Scripts see a movement: position, velocity, `AGENT_IN_AIR`, the jump's animation states and collisions as usual; nothing new to call.
- An avatar cannot climb into land it may not enter, near a region edge, onto other avatars or onto moving or light objects.

## Consequences

- The jump key's edge costs a probe (8 rays and 2 capsule sweeps, budgeted at 0.2 ms) for an avatar that meets the conditions; at most 8 a step in a region.
- The presence and the character gain a climbing state that every external change of the avatar ends; the crossing code gains nothing, because a climb never crosses.
- A metric and two log lines make abuse visible; a switch, if one is ever needed, is a later decision with that evidence.
- A first-party suite of climb animations is a 10.x item (the owner's answer 1); until then the climb uses JUMP and STANDUP.
- No stored format, wire message, script function or setting changes; the record of the gait (physics/0007 item 8) and of the body in the world (physics/0008) are extended, not superseded.

## Evidence

- The body's numbers: `Halcyon.Framework.AvatarBody` (hip height, height, walk, step-up, jump) and ADR physics/0007 items 7 and 8; the walked step limits, check 56 of `docs/physics-validation.md` and the comment on `JoltCharacter.StepUpHeight`.
- The skeleton's joints: `avatar_skeleton.xml` as LibreMetaverse 3.3.0 ships it (`mPelvis` at 1.067 m, `mTorso` +0.084, `mChest` +0.205, `mCollarLeft` +0.165, `mHipLeft` -0.041, the knee -0.491, the ankle -0.468, the sole -0.061).
- The jump: brief 112's `AvatarJumpPhysicsTests` (an apex of half the hip height through the real character) and `ScenePresence.GaitTarget`, `AddNewMovement`, `JoltCharacter.Jump`.
- The braking and the push streak: ADR physics/0008, amendment of 2026-11-29 (brief 111).
- The controller: `JoltCharacter` (`CONTACT_OFFSET`, `MAX_WALKABLE_SLOPE`, `STEP_DOWN`, `OnContactValidate`, `SyncWithPhysics`, `Move`), `JoltWorld.RayCastAll`, `JoltWorld.Overlap` and the binding's `JPH_NarrowPhaseQuery_CastShape`.
- The land rules: `Scene.TestBelowHeightLimit`, `LandManagementModule.handleAvatarChangingParcel`, the 4 m land cells of `LandObject`; the crossing's trigger: `docs/crossings.md`, "What a crossing is, step by step".
- The animations: `bin/data/avataranimations.xml` (STANDUP "Standing Up", LAND "Landing", SOFT_LAND "Soft Landing"); `ScenePresence.GetMovementAnimation` and `StopFlying` (where LAND and SOFT_LAND are played; STANDUP is played nowhere); the viewer's built-in animation states and its handling of STANDUP (a fall motion; on completion the finish-animation control and, one time in three, BRUSH), Firestorm 7.3.0's source, read 2026-11-29: no climb.
- Donelan and Kram (1997) for the walk and its scaling, as cited in physics/0007 item 1.

## Build plan (three Sonnet sessions)

Each session works test-first (the tests of section 7 for its scope committed red, then the code that makes them green), on a branch that has brief 112 (merged on main as 6ba320c0). Brief 111 is a dependency of session 2 only: if it has not merged when session 2 runs, the push condition is the own-velocity test alone, with a test marked for 111's streak, and the streak's one condition is added when 111 lands.

1. **The probe (session 1, physics only; needs neither 111 nor 112).** The `CastShape` guard test beside `OverlapFindsWhatIsThere`, then `JoltWorld.CastShape` (or the overlap-station fallback if the binding's cast cannot be made right); `AvatarBody.ClimbMinimum`, `ClimbReach` (with the 1.7 m cap) and `ClimbSpeed` with their numbers tested for the four shapes of the context's table; `JoltCharacter` made partial and `JoltCharacter.Climb.cs` with the probe as a query that returns a destination or a refusal reason and moves nothing: the face rays, the top ray, the footprint, the two sweeps, the filters (phantoms, volume detect, sensors, other avatars, moving and light tops). Tests: the geometric rows of section 7 (positive tops, too high, below the walked edge, no footprint, too steep, no headroom, the slot, phantom and volume-detect boxes, another avatar, light and moving tops, the binding) in `tests/Halcyon.Physics.Tests/JoltPrimTests.Climb.cs`, and the probe's cost measurement. Files: `src/Halcyon.Framework/AvatarBody.cs`, `src/Halcyon.Physics/JoltWorld.cs`, `src/Halcyon.Physics/JoltCharacter.cs`, `src/Halcyon.Physics/JoltCharacter.Climb.cs`, the two test files.
2. **The motion (session 2, physics only; 111 for the push streak).** `JumpOrClimb` in place of `Jump` (a refusal is the jump, bit for bit), the character's conditions of section 1, the probe guard, the cooldown and the step budget (`JoltScene`), the climb's moves in `SyncWithPhysics` (rise, over, the settle, the carried floor), "in the air" during the climb, the arrival flag (`TakeClimbArrival`), every abandon rule (blocked, too long, impulse, force, flight, sit, position, size, `Suspend`), the totals and the `halcyon.physics.avatar.climbs` counter (`PhysicsMetrics`, its row in `docs/metrics.md`) and the log lines. Tests: the character's positive rows (duration, end state, three bodies, crate, forward key, moving platform), the conditions, the cooldown, every abort, the abuse rows (staircase, thin wall, key spam with a fake clock, 20 avatars in a step). Files: `src/Halcyon.Physics/JoltCharacter.cs`, `JoltCharacter.Climb.cs`, `JoltScene.cs`, `PhysicsMetrics.cs`, `tests/Halcyon.Physics.Tests/JoltPrimTests.Climb.cs`, `tests/Halcyon.Region.Tests/Metrics/` if the metrics guard needs the new instrument, `docs/metrics.md`.
3. **The presence and the documents (session 3).** In `ScenePresence`: the key's edge in `HandleAgentUpdate`, the presence's conditions (bots, sits, flight, running, scripts holding the avatar), the land test of the footprint's corners and the 0.5 m edge test, the request in `AddNewMovement` with 112's heading, and the animation: JUMP held, then STANDUP for `CLIMB_STANDUP_HOLD` on the arrival flag. Tests in `tests/Halcyon.Region.Tests/AvatarClimbTests.cs` with a real presence: the animation and script rows (PREJUMP, JUMP, STANDUP, STAND; `AGENT_IN_AIR`; `collision_start` on the face and the top), the presence's refusals (land: ban, access list, group; the region edge with no crossing begun; a bot; a held key), and one end-to-end climb through `HandleAgentUpdate`. The documents of section 7 (the compatibility row, the upgrade item and summary line, the release-notes line, the physics-validation section and check, without any advice to builders) and this record's "as built" amendment and README status. The optional walk-field row of climbing boxes goes here or is left out. Files: `src/Halcyon.Region/Framework/Scenes/ScenePresence.cs`, `tests/Halcyon.Region.Tests/AvatarClimbTests.cs`, `docs/compatibility.md`, `docs/upgrading.md`, `docs/release-notes/10.0.0.md`, `docs/physics-validation.md`, this record and `docs/physics/adr/README.md`.

## Amendment 2026-11-29: what the build found

### Session 1 findings (the probe)

Where the build differs from the text above, the build is what is true:

1. **The lowest face ray is at h_min + 0.01 m** (`CLIMB_LOWEST_FACE_RAY`), not + 0.05 m: at + 0.05 a top between h_min and h_min + 0.05 has no ray on its face and the jump key at it would have been a plain jump.
2. **A shape cast that only touches is ignored** unless the move goes into the contact: a hit at a fraction under 0.001 and a depth under 0.03 m (the floor the avatar stands on, the face it leans on) is not in the way of the sweeps, by the axis of the penetration against the move (`CLIMB_TOUCH_FRACTION`, `CLIMB_TOUCH_DEPTH`, `CLIMB_TOUCH_INTO`).
3. **"A terrain cliff is climbed" cannot exist and is dropped from the tests.** A height field's samples are a metre apart, so a step of 0.9 L is a ramp of about 42 degrees: walkable (and slid down, ADR physics/0008 item 5), never a wall for the face rays; a wall steep enough to be a face needs 2.1 m in a metre, above the reach. Terrain steps are `NoLedge`. (The reach test of the terrain's own height at the top, section 3 item 2, stays as the guard against a hill above the ray's start.)
4. **The reach is measured from the feet, which stand 0.015 m above the ground** (the controller's contact offset): the highest top climbed is 1.2 L + 0.015 m above the ground, so a top at 1.21 L over the ground is climbed at the middle sliders and the tests of a top too high use 1.25 L.
5. **The geometry of "an avatar between the avatar and the face"**: the face at 100.7 m with the second avatar at 100.46 m, so that the face is within 0.2 m of the capsule's surface (the rays are r + 0.2 m long) and the second avatar is in them.

### Session 2 as built (the motion)

`JoltCharacter.JumpOrClimb(takeOffSpeed, heading, allowClimb)` replaces the presence's call of `Jump` (session 3 makes the call: nothing in `ScenePresence` calls it yet). What the build did, and where it differs from sections 1, 4 and 5:

1. **The request is decided at the avatar's next move, not when the command runs.** The key's edge is recorded and resolved at the start of the character's next `SyncWithPhysics` (30 ms), where the state is what the move will use and where the step's budget of 8 probes is counted; a request over the budget stays until the next move (so 20 avatars press in one step and are probed 8, 8 and 4 in three moves). A refused climb falls through to the same `TakeOff` that `Jump` runs, so the refusal is the jump bit for bit: the tests compare the avatar's rise with a twin that only jumped (up to the apex: past it a plain jump differs from the twin's when the avatar has a push or a key on it, with no climb in the code).
2. **Bots and the presence's conditions: the `allowClimb` argument.** The bot flag, flight, sits, the land and region-edge tests and a script holding the avatar (`llMoveToTarget`'s autopilot: the character cannot know it) reach the character only as `allowClimb = false`, which is `Jump`. Session 3 decides there. The character's own conditions are: not flying, not ground-sitting, not already climbing, the jump's own (grounded, not rising, not falling fast), standing (the controller's last ground state `OnGround`), the own horizontal velocity under 0.1 m/s, no push going on (brief 111's `PUSH_MEMORY`: a push going on, or an impulse since the last move within the memory), no constant force, and the key's speed at most 1.05 times the walk (a run is twice it).
3. **The probe guard and the cooldown.** One probe per avatar in 0.25 s (`CLIMB_PROBE_INTERVAL`; a key edge sooner is a jump, not counted); the cooldown of 1.0 s (`CLIMB_COOLDOWN`) starts when a climb ends, **aborted or arrived**, and a key edge inside it that passed every condition is counted `refused` (no probe is made, so it is not known whether a ledge was there). The scene's budget is `JoltScene.CLIMB_PROBES_PER_STEP` (8), reset at each `Simulate`.
4. **The moves** are `ExtendedUpdate` with the climb's velocity (the walk's speed, `AvatarBody.ClimbSpeed`) along the phase's direction plus the floor's, **with the floor's velocity read live each move** (the starting floor body's linear velocity plus the spin's share at the feet when the climb began) instead of the value at the start, so that a turning deck is followed. **No stick-to-floor pass in either phase** (the climber is above what it climbs onto, and the pass pulled it down onto the edge); the stair step stays on in the move over, so a small thing on the top is stepped onto. A move asks for at most what is left of the phase, so the rise is h + 0.05 and the move over x_d exactly.
5. **The settle.** After the move over the avatar is in a third phase, the ordinary fall of 0.05 m onto the top (gravity from zero, the key's walk and the floor folded in as for stepping off a ledge, taken off again on landing): `IsClimbing` stays true through it, the climb ends and is counted `climbed` when the move lands, and the arrival flag is set. A top that has gone (a second passes, or the avatar is 0.5 m below the destination) is `aborted`. The measured duration from the key's move to the landing is T + 0.08 to 0.12 s (T = (h + 0.05 + x_d) / sqrt(0.25 g L); 1.2 s at the full reach at the middle sliders), the extra being the settle's 0.1 s and the moves' own cadence.
6. **Abandon rules as built:** blocked (two moves in a row achieving under half of what they asked along the direction, less the floor's share), 1.5 T + 0.1 s, any impulse or force that would move the avatar (checked in `AddForceSync`, which every route reaches: a prim's hit, a shove, `llPushObject`, an attachment's `llApplyImpulse`, `llSetForce`; **only during the rise and the move over**, a settle is a fall and lands as any fall does), flight and a ground sit (read at the next move: they are set from the presence's thread), a **position set that moves the avatar more than 0.5 m** (a teleport, a relocation; the same position put back by the presence does not end it: `CLIMB_POSITION_ECHO`), a size change, `Suspend` (before anything is sent: no climb state is ever in a crossing) and removal. A prim's hit on the climber from the side acts and ends the climb; **the floor it rises from and the top it passes over are not hits** (`ReceivePrimHit` ignores vertical contacts for a climber as it does for an avatar on the ground, and the climber's own velocity is the climb's), which a physical platform under a climbing avatar would otherwise have read as a push of 0.15 m/s.
7. **The report.** The climber's reported velocity is the climb's own (up, then over, plus the floor's), so the viewer follows it and `llGetVel` reads it; it is in the air (`CollidingGround` and `IsColliding` false) throughout the rise and the move over, and the controller's touches are reported as a walker's.
8. **The metric and the log lines.** `halcyon.physics.avatar.climbs` as in section 5, with the three totals in `JoltScene` and its row in `docs/metrics.md`. The DEBUG line per climb (`[CLIMB]`: the outcome and its reason, the top's height and the duration) and the WARN line (more than 20 climbs in 60 s by one avatar, at most once in ten minutes) carry the avatar's **local id**: the character knows no agent id, and a name is never logged.
9. **Costs, measured** (`TheCostOfAClimb`, an `[Explicit]` test; 400 prims in the scene, a quiet machine): a probe at a ledge 0.026 ms (the budget is 0.2 ms); a step with a climber in its moves 0.17 ms against 0.16 ms for a step without, so about 0.02 ms a move: the motion costs nothing that shows.
