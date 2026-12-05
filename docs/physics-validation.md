# Physics validation in a viewer

Halcyon's physics engine is now Jolt Physics (ADR physics/0002, physics/0003). Before this,
every region's content was built and tuned against PhysX 3.2. The port kept Halcyon's own
code: the command queue, the hover, move-to-target and look-at controllers, the avatar
logic and the vehicle model. Only the engine calls underneath were translated. Unit tests
check that a box rests, a ball bounces, an avatar climbs a step and a car drives. They cannot
tell you whether any of it feels right. This list is for someone who knows how the grid's
content should behave to go through in a viewer.

Every check below says what to try, what PhysX did, what may differ, and what tunes it. A
**setting** is in the `[Jolt]` section of `Halcyon.toml` (see `bin/Halcyon.sample.toml`). A **constant** is in the
code under `src/Halcyon.Physics/` and needs a rebuild to change. Where nothing tunes a
difference, it says so.

## How to run it

- Use Firestorm's OpenSim build (the target viewer, ADR 0022) on a region you can reset.
- Bring real content from the grid: an OAR of a busy region, residents' vehicles, scripted
  doors and elevators, a combat or ball game if the grid has one. Freebie scripts matter;
  they are what residents run.
- For each check, write down one of: **same**, **different but acceptable**, or
  **regression**, with the object and what you saw. Refer to checks by number.
- Watch the simulator log while you test. Lines starting `[Halcyon.Physics]` are the engine's.
  An error naming `max_bodies`, `max_body_pairs` or `max_contact_constraints` means a table
  is full (check 32).

## Objects at rest

1. **Small prims resting.** Rez 1 cm, 5 cm and 50 cm physical boxes on the ground, on a
   table and on each other. They should come to rest flat, not floating, rolling or sinking
   into what they sit on. Jolt rounds the edges of convex shapes; the port scales that
   rounding with the prim (a tenth of its smallest half size, at most 5 cm), so even 1 cm
   cubes should sit flat. Resting prims sink up to 2 mm into each other.
   *Tune:* `penetration_slop` (default 0.002 m); constant `MAX_CONVEX_RADIUS` in
   `PhysicsShape.cs`.
2. **Stacks.** Build a stack of ten physical boxes, and a pyramid. Jolt's solver is
   different, so stacks settle differently and jitter in different places. Look for stacks
   that never settle or slowly walk apart.
   *Tune:* `penetration_slop` (smaller sinks less, but makes big stacks jitter).
3. **Coming to rest, and `moving_end`.** Drop a scripted physical object that reports
   `moving_start`/`moving_end`. PhysX decided an object was asleep by its energy. Jolt
   decides by speed: under 3 cm/s for half a second. Objects stop, and `moving_end` fires, at
   a slightly different moment. A slow-rolling object may now stop earlier or later.
   *Tune:* nothing (Jolt has one threshold for the whole region, set in `JoltWorld.cs`).
4. **Buried objects.** Rez a physical object half inside the ground or inside a wall. Under
   PhysX an object buried too deep was refused ("critical penetration"). Jolt can always work
   out which way is out, so the object is pushed out like any other.
   *Tune:* nothing.

## Friction, bounce, spin and speed

5. **Sliding.** Put physical boxes of each material (stone, metal, glass, wood, flesh,
   plastic, rubber) on a tilted prim and on a slope of terrain. Jolt has one friction
   coefficient where PhysX had separate static and dynamic ones; the contact callback
   chooses the pair's static value while the contact holds and its dynamic value once it slips
   (brief 79a: see check 35), and two materials together are combined by the geometric mean
   (a slippery side dominates), no longer averaged.
   *Tune:* the material presets and the pair table in `Material.cs`; `llSetPhysicsMaterial` per object.
6. **Bouncing.** Drop balls of each material from 2 m and 10 m. The combined bounciness is the
   geometric mean of the two materials' (brief 79a), and bounce heights differ from before. A bounce
   is a real end and start of a collision (`collision_end`, then `collision_start`).
   *Tune:* material presets, as above.
7. **Spinning.** Use `llSetAngularVelocity`, `llApplyRotationalImpulse` and a spinning
   physical object (a top, a wheel). The spin cap is 100 rad/s (brief 79a; it was 28, as the PhysX engine set it).
   Spin slows by the air's drag on the body's faces (Jolt's damping is off for a body under the air model,
   brief 79a: see check 39), and a round body that rolls slows by its rolling resistance (check 37).
   Vehicles keep Jolt's damping (angular 0.05, linear 0.02).
   *Tune:* constants `MAX_ANGULAR_VELOCITY`, `DEFAULT_ANGULAR_DAMPING`,
   `DEFAULT_LINEAR_DAMPING` in `JoltActorFactory.cs`.
8. **Very fast objects.** Push a physical object above 500 m/s (an `llApplyImpulse`
   cannon). Jolt caps linear speed at 500 m/s. The PhysX engine set no cap.
   *Tune:* nothing in the port; it would be `MaxLinearVelocity` in `JoltActorFactory.cs`.
9. **Bullets and thrown objects.** Fire small fast physical bullets at thin walls and at the
   ground, and throw objects hard. Continuous collision stops them going through. Jolt's
   version follows straight-line motion only, so a small object that is both fast and spinning
   can still pass through a thin wall where PhysX caught it.
   *Tune:* `use_ccd` (default true; off lets small fast objects through the terrain).

## Collision events, phantoms and volumes

These should be unchanged. The port spent most of its effort on making Jolt report exactly
what PhysX did.

10. **Collision events.** A scripted object that reports `collision_start`, `collision`,
    `collision_end` and the `land_collision_*` events. Drop it on a table, slide it off onto the
    ground, pick it up. Each event should come once, at the right time, and no
    `collision_end` should arrive while it rests. A linkset reports its root as the other party.
    A child prim that has its own collision script hears its own touches. A script that links a
    prim and at once moves it, changes its material or subscribes it to collision events gets all
    three: what the script sends to the prim while the engine builds the linkset waits for the
    link and is applied to the prim as a child, in the order it was sent.
11. **Scripts that reset or change state while touching.** An object resting on something
    resets its script, or changes state, and subscribes to collisions again. Under PhysX the
    touch was then counted twice and `collision_end` never came. It now reports the existing
    touch once and ends it properly. A changed behaviour, on purpose.
12. **Re-rezzed or relinked while on the ground.** Make an object physical, link it, or
    change its shape while it rests on the ground, then lift it. Under PhysX the
    `land_collision_end` and the next `land_collision_start` never came after such a change.
    They now do. A changed behaviour, on purpose.
13. **Volume detect.** A volume-detect prim (a door trigger, a teleporter pad) reports
    physical objects and avatars that pass through it, does not block them, and ignores
    non-physical prims moved through it.
14. **Phantom.** A physical phantom object passes through prims without events and still lands
    on the ground.
15. **`llCastRay`.** Cast rays at terrain, prims, meshes and avatars, with and without the
    filtering flags. Hits on a linkset report the root prim, as before. The face index of a hit
    is not reported (it was the PhysX triangle number; nothing in Halcyon used it).

## Avatars

16. **Walking and running.** Walk and run on flat ground, up and down stairs, and up slopes.
    Speed, the 0.6 s ramp-up and running at double speed are as before. Stairs up to 45 cm
    are climbed. Slopes up to 65 degrees are walked up at full speed. Avatars are held at the
    foot of steeper ones. Look at the feel at the top and bottom of stairs, and on
    uneven terrain.
    *Tune:* constants `STEP_OFFSET` (0.45 m) and `MAX_WALKABLE_SLOPE` (65°) in
    `JoltCharacter.cs`.
    *If the avatar breaks into a run or glides while you press only walk-forward:* turn off
    tap-tap-hold to run first (Preferences > Move & View, or `AllowTapTapHoldRun` in Debug Settings): a
    second press of the same key within 0.25 s is a temporary run that the viewer sends as "always run",
    and the region chooses RUN from that alone. For a glide, switch on Developer > Avatar > Animation Info:
    `stand*` while the avatar moves means the region believed no movement key was held (so the viewer sent
    updates without the key: the remote-desktop key path is the first suspect); `walk*` means the region
    chose right and the legs are paced from a reported speed that is too low. The headless measurement
    (`tests/Halcyon.ViewerTests/WalkAnimationMeasurementTests.cs`, run with the viewer tests) holds
    forward steadily with turns and prints the reported against the implied speed and the animation
    sequence: a held forward is reported at exactly the walk speed throughout, with WALK the whole time,
    the avatar stops within one update when the flags clear (no coasting), and a held key that is
    dropped for 50 ms in every 200 ms makes the region flip between WALK and STAND at each drop (a model
    of what a key path that turns a held key into release-and-press pairs would do).
17. **Walking into things.** Walk into walls, corners, small prims and doorways. The avatar
    should stop at walls without jitter and fit through doors it fitted through before.
    Walking into a physical object shoves it, and the shove is bounded. A light prim (a beach
    ball, a 20 kg box) is brought up to the speed you walk or run at and no faster, so it is
    moved along in front of you and never launched. The force is at most 500 N for each metre a
    second you walk at (about 1.6 kN at the viewer's walk, twice that running), so a prim that
    friction holds to the ground (a cubic metre of wood, a tonne) hardly moves, and one of a few
    hundred kilograms moves slowly (the 300 kg is computed, 1.6 kN over friction times g, not
    measured). The force acts at the height of the prim's centre of mass, a
    quarter of the way sideways from there to where you touched it: a hit off to one side turns
    the prim a little, a hit through the middle does not, and a ball rolls as a ball does. Prims
    up to about half a metre high are stepped onto, as stairs are, rather than pushed, unless
    they get out of the way first. The avatar's weight is put on a prim it stands on as before,
    but it never changes the prim's vertical speed by more than 1 m/s in a move (a gram ball
    that you stepped onto used to be driven into the ground and come out of it at 38 m/s, a 10 g
    ball at 10 m/s), and the avatar's body does not push what it moves into: only the shove does. Nothing you push, from a gram to a tonne, walking or
    running, is given more than 1.5 times your speed at its centre or at its surface from its spin
    (a ball rolling at your speed has its surface moving at that speed relative to its centre); the
    tests run 1 g to 1 kg balls through four phases of the step (the peaks come to 1.05 times your
    speed; the bound is 1.5). Brushing past a small ball with your
    side does not press it into the ground either (the engine's controller adds its own weight to a body
    it counts as stood on unless given a token mass, `CONTROLLER_MASS`).
    *Tune:* constants `PUSH_FORCE_PER_SPEED`, `PUSH_LEVER_SCALE` and `WEIGHT_MAX_SPEED_CHANGE` in `JoltCharacter.cs`.
    *On the test grid:* the flat walk field in Test Region B (x 104 to 204, y 104 to 156) has a
    wall, a corner, small posts and a cube, doorways 1.2 m and 0.6 m wide, steps, round posts to
    weave between, a phantom box and a volume box, and a fenced pad of light and heavy balls and
    crates. Every object says what to expect in its hover text; the lines are in
    [viewer-validation.md](viewer-validation.md#brief-32-the-flat-walk-field-avatars-against-objects).
    *Rubber-banding against a wall, and jerkiness on a ramp (what to look for):* hold the
    forward key into a fixed wall for several seconds, walking and then running, and slide
    along it. The avatar should stop at the wall and stay put: no step back when you let go, no
    sliding forward and snapping back while you hold. Walk up and down the walk field's gentle
    ramp (B 173 to 183, y 150) and the ramp station in Region A: the avatar should follow the
    surface smoothly, with no hop at the foot or the top. If one of these misbehaves, it is
    the region's report or the viewer's guess, and the paragraph below says how to tell which.

    **The viewer predicts, the region corrects: what a viewer does with what the region
    reports.** *Documented for Firestorm 7.2.5* (the release the owner runs, tag
    `Firestorm_Release_7.2.5.81788`), read in the source on 2026-11-18 and compared with the
    current development branch (master, version 26.4.0, newest commit 2026-11-18): **every
    rule below is the same on master**. Earlier readings of 4.4.0 (2013) and 6.3.10 (2020)
    agree with 7.2.5 except in three places the bullets mark: the rate of AgentUpdate (the
    first bullet), the snap statistic's name and route, and a 4.4.0 teleport rule that is
    gone (the second). Nothing was run.
    - **No physics of its own, for any avatar, its own included.** *Documented for Firestorm
      7.2.5; unchanged on master:* `LLAgent::propagate` (llagent.cpp) turns the avatar from the
      yaw and pitch keys and does nothing to its position. An avatar's position comes from the
      region's terse updates: `LLViewerObjectList::processObjectUpdate` reads the compressed
      `Data` and calls `LLViewerObject::processUpdateMessage` (llviewerobject.cpp, the
      `OUT_TERSE_IMPROVED` case of the compressed branch: an "agent" flag, then for an avatar
      the collision plane, then the position as three floats, velocity, acceleration,
      rotation and angular velocity), and the viewer walks it on between them
      (`LLViewerObject::idleUpdate` calls `interpolateLinearMotion`; `LLVOAvatar::idleUpdate`
      calls `LLViewerObject::idleUpdate` for the viewer's own avatar and for others alike).
      `send_agent_update` (llviewermessage.cpp) carries the body and head rotation, the
      state and flags, the camera and the control flags, and **no avatar position**.
      **What changed since 6.3.10:** it is no longer sent at a fixed 10 a second
      (`AGENT_UPDATES_PER_SECOND` is gone; it was still there in Firestorm 7.1.9). It is called
      once a frame from the main loop (llappviewer.cpp) and sends at once when the control
      flags change, otherwise when the camera, the body rotation or the head rotation has moved
      past a threshold, at most 125 a second and at least one a second as a keep-alive
      (`MAX_AGENT_UPDATES_PER_SECOND`, `MIN_AGENT_UPDATES_PER_SECOND`, with a follow-up send
      after a control change). So a region can receive up to 125 AgentUpdates a second while
      the keys or the camera change, and as few as one a second while the avatar stands still.
    - **A new update is applied at once.** *Documented for Firestorm 7.2.5; unchanged on
      master:* `processUpdateMessage` calls `setPositionParent` with the update's position
      whenever it differs from the viewer's current (predicted) one, or the avatar's velocity
      or acceleration is not zero: no smoothing and no threshold (`setPositionRegion` ignores
      `damped` for a root object). A stale update (an older packet sequence number, within
      65536) is dropped before it is applied (`mLatestRecvPacketID`). A difference of more
      than 0.5 m for the viewer's own avatar is only counted, never treated differently:
      `LLStatViewer::AGENT_POSITION_SNAP` (`LLViewerStats::addToMessage` puts its sum in the
      `ViewerStats` capability report and a mean, deviation and count in the log; that report
      is sent every 300 s, and only to a region that offers the `ViewerStats` capability,
      which Halcyon does not, so on Halcyon the viewer neither sends nor logs it). Any
      disagreement between the walk the viewer predicted and the region's position shows as a
      snap, as big as the disagreement. (The 4.4.0 reading that the first two updates after a
      teleport are ignored is gone: 7.2.5 has no such rule.)
    - **Between updates it walks on the last velocity.** *Documented for Firestorm 7.2.5;
      unchanged on master:* `interpolateLinearMotion` adds
      `(velocity + 0.5 * (dt - 1/45 s) * acceleration) * dt` to the position each frame
      (`PHYSICS_TIMESTEP`, llviewerobject.cpp) and `acceleration * dt` to the velocity, unless
      the debug setting `VelocityInterpolate` (default on in app_settings/settings.xml) is
      off. Its own comment says the simulator sends no update while an object continues on the
      path the velocity and acceleration predict, so **an object that stops with no new update
      keeps going**. For an avatar the predicted height is kept above the terrain plus half
      the avatar's height (`LLWorld::resolveLandHeightGlobal`), not above prims. The
      ping-delay extrapolation `PingInterpolate` is off by default (settings.xml; the
      static's initial value in the code is on, but `LLViewerObjectList::update` sets it from
      the setting every frame before any update is processed). The prediction is stopped only
      when the circuit is dead, blocked or has been silent for longer than the phase-out
      time: `LLViewerObjectList::update` passes `InterpolationTime` (3 s) to
      `setPhaseOutUpdateInterpolationTime` and `InterpolationPhaseOut` (1 s) to
      `setMaxUpdateInterpolationTime`, in swapped order, which is still so in 7.2.5 and on
      master; with the defaults the effect is not a taper but a **cut: three seconds after
      the last update, on a quiet circuit, the prediction goes to zero**, and a live region's
      circuit is never quiet. Firestorm adds a region-crossing extrapolation of its own
      (`RegionCrossExtrapolate`, fsregioncross.cpp, and the setting
      `FSExperimentalRegionCrossingMovementFix`) that matters only at a region border. *Not
      verified by reading:* how that plays out in a real session.
    - **The velocity also drives the animation.** *Documented for Firestorm 7.2.5; unchanged
      on master:* `LLVOAvatar::updateCharacter` takes `mSpeed` from the **horizontal** part of
      the velocity (the vertical part is zeroed) and `mSpeedAccum` (0.95 and 0.05) from it (the
      walk and run blending, the pelvis lag), so a velocity reported into a wall keeps the legs
      going.
    - **The collision plane is used.** *Documented for Firestorm 7.2.5; unchanged on master:*
      `setFootPlane` stores it, **only from an update whose "agent" flag is set** (an avatar
      update without the flag leaves the previous plane in place); the plane `(0, 0, 0, 1)` is
      "no plane" (`LLVector4::isExactlyClear`) and the viewer clears it itself when the
      region changes (`process_agent_movement_complete`). `LLWorld::resolveStepHeightGlobal`
      (llworld.cpp), reached from `LLVOAvatar::resolveHeightGlobal`, takes the nearer of the
      terrain and that plane (with 0.05 m of allowance for the physics engine's error) as the
      ground under the avatar, and the avatar's ankles and its "in the air" test
      (`FOOT_GROUND_COLLISION_TOLERANCE`, 0.25 m, in `updateRootPositionAndRotation`) use it. A report of
      `(0, 0, 0, 1)` (the region's value when the controller is not on the ground) makes the
      viewer's ground the terrain alone, so on a prim the feet pop to the terrain for as long
      as it lasts.
    What the region sent before this was fixed, for an avatar held against a fixed wall: the
    *commanded* velocity (7.7 m/s at a run, 3.8 at a walk) while the avatar had stopped, with
    no further update, so by the rules above the viewer walked its avatar through the wall for
    as long as the key was held and snapped it back at the next update (when the key was let
    go). That is the rubber-band the owner saw, and it fits "I never tunneled but it looked like
    I would": the region's avatar never passed the wall. It now reports the velocity the avatar
    has (zero against a wall, the slide's velocity along one), within about 60 ms of stopping,
    and the position it has then (the update used the position of the last scene heartbeat,
    up to 31 ms and 0.24 m at a run old). The same walk up a ramp was reported with no vertical
    speed and no update for the whole climb, so the viewer's avatar stayed level while the
    real one rose 0.8 m, and was snapped up at the end (0.93 m of error over the walk field's
    ramp). It now reports the climb's vertical speed (0.31 m/s at a walk) and sends an update
    when a viewer walking the last report would be 0.1 m from the avatar (at most ten a
    second). The ground flag, and so the collision plane, dropped for one step at the foot of
    a ramp; it is held now. What the viewer still does that the region cannot fix: it walks the
    avatar forward until the stop update arrives, an overrun of the speed times the delay (at a
    run, 7.7 m/s times about 30 ms of the region's step and queue is 0.23 m before the network,
    0.46 m with 30 ms each way; half that at a walk); the viewer does the same on any grid (what
    a Second Life region sends was not read).
    *Not verified by reading:* the settings of a given viewer (a viewer can turn velocity
    interpolation off, and doing so in the Develop menu also sends the region a
    `VelocityInterpolateOff` message, which Halcyon has no handler for and logs as an unhandled
    packet), and how far apart the packets of a real session arrive.
    The unit tests are in `tests/Halcyon.Physics.Tests/JoltPrimTests.AvatarBlocked.cs` and
    `JoltPrimTests.AvatarSlope*.cs`: they record, for each physics step, what the terse update
    would carry and what a viewer that walks the last report would make of it. A headless viewer
    test is still to be written: it would hold the forward control into the walk field's wall for
    3 s and assert that the avatar updates it receives show a stable position and a velocity near
    zero once the avatar is blocked, and that it climbs the ramp with an upward velocity.
18. **Avatars and avatars.** Walk into another avatar, and push one along. Each should be told
    once, the walker should not pass through, and the pushed avatar moves on its own next frame
    (up to about 33 ms later than under PhysX). Watch for stuttering when two avatars stand
    touching. *On the test grid:* the avatar pair spot at the start of the walk field (B 112, 124),
    and the Bot partner box beside it (B 107, 124) for a second avatar when you have only one viewer:
    touch it, or say `/7018 make`, and a bot (Pair Partner, in your appearance) appears on the far side
    of the spot and faces you; `/7018 walk at me` and `/7018 walk through` make it walk into you,
    `/7018 stand` holds it still so that you can push it, `/7018 follow me` and `/7018 remove` do what
    they say, and it goes by itself after 10 minutes without a command. A bot walks and is pushed
    like an avatar (it is one: the same character controller), but its updates are made by the
    region and not sent by a viewer, so a viewer-side finding (a stutter you see) is for you to
    watch on your own avatar.
    Since brief 79d the pushed avatar is moved by mass, not by the walker's overrun: see check 66.
19. **Riding.** Stand on a large physical platform (more than 1.25 m across) that moves. The avatar
    rides it from the first touch (it took a second until brief 79d). Small platforms, and non-physical (scripted) moving
    prims, do not carry the avatar sideways. A rising non-physical elevator lifts it. That was
    PhysX's behaviour too. Try a spinning platform: riding now follows its rotation through
    Jolt's ground velocity, which has not been compared with PhysX.
    *On the test grid:* the walk field has a non-physical elevator (B 176, 118: rises 3 m) and a
    non-physical slider (B 176, 110: 6 m east and back), both moved by an `llSetPos` script. It has no
    moving physical platform: bring your own for the first half of this check.
    *Tune:* constant `MIN_RIDEON_HALF_EXTENTS` in `JoltCharacter.cs` and
    `CharacterRideOnBehavior.cs`.
20. **Things falling on avatars, and things hitting them.** Drop a physical object on an avatar. Both are
    told. The avatar is not knocked over (it stays upright, always). Objects slide off an avatar's head (the
    capsule is rounded), as under PhysX, and a hit from above goes into what the avatar stands on. **A
    physical object that hits an avatar from the side now moves it, by both masses** (it bounced off as off a
    wall under PhysX, and until brief 79d): checks 63 and 64.
21. **Flying, landing, sitting, changing height.** Fly, stop flying and land. Hover at 12 m and turn flight off with no key: *expect* a fall of about 1.6 s from rest (no 2.4 m jump down first; handoff brief 114, `JoltPrimTests.FallAfterIdle`). **The animation sequence after a fall follows
    Second Life's, measured on its beta grid (handoff brief 115):** no key held, the avatar plays FALLDOWN for the fall and then **LAND ("Landing") for 0.45 s** after a fall of up to 1.2 s (about 7 m: 0.5, 1, 2, 4 and
    6 m all land; the shortest fall it plays is 0.25 s), **SOFT_LAND ("Soft Landing") for 1.16 s** after one of 1.2 to 1.7 s (about 7 to 14 m: 8 and 12 m), **STANDUP ("Standing Up") for 2.47 s** after a longer one (about 14 m and more: 16, 20, 30
    and 45 m), then Standing (the viewer may follow STANDUP with its own dusting-off). With the forward key down at touchdown LAND is cut short at once (the walk begins) and SOFT_LAND and STANDUP run their holds all the same. The two
    thresholds (1.2 s and 1.7 s) are the midpoints of the gaps Second Life's ladder left (6 to 8 m and 12 to 16 m), so a drop near 7 m or 14 m may differ from Second Life's by one band (`AvatarFallAnimationLadderTests`). Sit on and stand
    up from objects. Change shape (avatar height). A height change rebuilds the avatar's
    collision shape and keeps its touches without new events.
22. **Logging in or teleporting into the ground.** An avatar placed inside the terrain or a
    prim is pushed out.

## Vehicles

The vehicle model is Halcyon's and is unchanged, but it stands on the engine's contacts,
friction and timing. Vehicles creators tuned by feel are where complaints are most likely.
Only four cases are covered by tests (a car drives straight, a balloon hovers, and
two of angular deflection).

23. **Each vehicle type.** Drive residents' cars, boats, planes, balloons and sleds: turn,
    bank, climb, hover over water and land, take off and land, collide with walls. Compare
    with how they handled before. Banking, vertical attraction, wind and mouselook steering
    have no tests at all, and deflection has three: a vehicle off its heading in yaw, and one both
    yawed and pitched, turn toward where they go (these two pass on the old `Rot2Euler` as on the
    new, and only guard against gross breakage), and one pitched down and yawed the other way has its
    angle left after three seconds pinned to the corrected value (0.435 rad against 0.406 with the old
    angles), which is the test to re-measure if the vehicle code is retuned. Angular deflection pushes the vehicle round
    with the Euler angles of the turn from where it points to where it goes, and those angles
    are now right: `PhysUtil.Rot2Euler` gave a wrong Z whenever X or Y was not zero. A turn in
    yaw alone or pitch alone (a car, a boat, a plane in level flight) is unchanged; one that is
    both (a plane diving into a turn) now pushes along an axis up to about 13 degrees different
    from before, 2 to 4 degrees nearer the true one, so such a vehicle swings a little
    differently. If a plane or a flier you know feels different diving
    into a turn, that is the place to look.
24. **Parked vehicles.** Leave a vehicle on a slope and on flat ground. It should go to sleep
    and stay put. If vehicles creep instead of settling, the rule that drops small forces on a
    sleeping vehicle (`VehicleMotor.CanApply`) is wrong.
25. **Hovering and floating objects.** `llSetHoverHeight`, `llMoveToTarget`, `llLookAt`,
    `llRotLookAt` and buoyancy on non-vehicles: they should hold height and aim as before.
    `llSetPos` on a physical object that nobody has selected **does nothing**, as in Second Life
    (measured on the beta grid, 2026-11-23): no placement, velocity untouched, no update sent,
    whether the object rests, falls or moves; the call still waits 0.2 s (the scripting layer
    decides, `LSLSystemAPI.SetPos`; the physics layer can still place a body, for the viewer's
    edit tools). **So do `llSetRot`, `llSetLocalRot`, `llSetRegionPos` (which answers 0),
    `PRIM_POSITION`, `PRIM_POS_LOCAL`, `PRIM_ROTATION`, `PRIM_ROT_LOCAL` and `PRIM_SIZE` (and `llSetScale`):
    on a physical object nobody has selected they move, turn and resize nothing and leave its velocity
    alone, hovering or resting (measured on the beta grid, 2026-11-24, 96 cases; ADR physics/0005,
    Amendment 2026-11-24)**; `llMoveToTarget`, `llApplyImpulse`, `llRotLookAt` and `llSetTorque` still
    move and turn it (the same readings: a 1 m target is 0.46, 0.80 and 1.0 m after 0.2, 0.5 and 1.5 s;
    a torque of mass x 0.1 about Z spins it to 2.9 rad/s in 1.5 s; both agree to a few percent).
    **Units (brief 74, measured on the beta grid, 2026-11-24, 91 cases; ADR physics/0005, Amendment 2026-11-24 (units)):**
    an impulse, a force or a torque of a given number moves a Halcyon object **a hundredth as far** as a Second Life one
    (`llApplyImpulse(<10,0,0>)` on a 0.5 m cube: 0.08 m/s here, 8 m/s there) because `llGetMass` is kilograms here and a
    hundredth of that there; with the number times 100 the response is Second Life's, so a script that scales by
    `llGetMass()` behaves the same on both. `llLookAt` turns the object's +Z axis to the target and levels it, and the
    cube settles in about a second (Second Life 1.4 to 1.6 s). `PRIM_SIZE` and `llSetScale` do nothing to a free physical
    object, shrinking or growing.
    `llSetPos` and `llSetRot` put a prim that is not
    physical and one that is selected where the script says, **at once, with nothing swept
    between the two points** (within llSetPos's 10 m limit for a root prim; placed by a
    kinematic target). Things lying between the points are not touched, and an object that
    overlaps the new place is pushed out by the engine, not thrown. The viewer is sent one terse
    update with the new position and no velocity and shows the move itself: informally observed in
    Second Life (the owner, 2026-11-18 and 2026-11-19) as the object sliding, with no effect on physical
    objects in between, and an edited object teleporting; the viewer's own smoothing explains the slide
    (Firestorm 7.2.5, `LLDrawable::updateMoveDamped`, a 0.06 s time constant for an unselected object with
    zero velocity, moves of up to 10 m); Halcyon sends no interpolation of its own.
    A pose that is not one is not placed: a rotation is normalised (zero length is the identity), a
    rotation or position with a NaN or an infinity is refused (the object keeps its pose, one debug
    line for the prim), and so is a position farther than 8192 m from the origin on any axis. A
    placement into a pile (a one metre cube of wood or of a million kilograms placed over a settled
    stack of boxes) shifts the stack aside: the bodies it overlaps are held to 2 m/s for the next ten
    steps (0.15 s) unless they were already faster. Jolt has no setting for this (its position
    correction does not feed velocity), so the velocities are clamped after the step. What a toppled
    stack does afterwards under gravity is its own.
    The formal Second Life check measured a non-physical root moving at once (the first read after the
    call already shows the whole step) and a free physical object not moving at all. The PhysX engine
    did the same for a free physical object (nothing, apart from the viewer seeing the object move and
    the physics putting it back), and a short-lived state of this branch (2026-11-18 to 2026-11-23)
    placed it: withdrawn (ADR physics/0005, Amendment 2026-11-23). *Check:* drop a ball between two
    points of a 10 m `llSetPos` of a non-physical box, and rest a ball on a platform that a script
    moves sideways: none of them is disturbed; `llSetPos` on a physical box that rests, falls or moves
    changes nothing about it, and neither do `llSetRot` or `llSetRegionPos` on a physical box nobody has
    selected (the viewer's edit tools still move it); `llSetTorque` spins a hovering physical box up.
26. **Asymmetric spinning linksets.** A physical linkset of uneven shape that spins (a
    propeller, a lopsided wheel). Jolt may choose its principal axes differently from PhysX,
    which changes which way some of the vehicle's angular code goes. Not checked.

## Shapes

27. **Meshes and sculpties.** Rez physical meshes and sculpties (vehicles, furniture,
    creatures) and walk on non-physical ones (floors, stairs, terrain sculpties). Convex
    decomposition is now the managed decomposer that was already in the tree. The Windows-only
    HACD library is gone. Hulls differ, so some objects sit or collide slightly differently.
    Hulls HACD left in an existing `hacd_hulls.cache.db3` are still used. Physics shapes stored
    inside objects by PhysX cannot be read, so those prims are meshed again on first load.
28. **Cut, hollow and twisted prims.** Physical prims with path cuts, hollows, twists and the
    "prim" physics shape type. These now go through the managed decomposer too. Also check
    open issue #138 (physics shape ignores slice) and #117 (shape type lost on restart).
28a. **Solid prims that are not boxes: the twisted cube and its kin.** A prim that is not
    physical is a triangle mesh of the visual shape, and a body must never get into its volume.
    In the seed world's shape gallery (region A, the row at y 156) walk an avatar into the
    sides, the corners and the top of "Box, twisted", "Cylinder, tapered", "Torus, twisted",
    "Prism, hollow 40%" and "Box, cut 25% to 75%", and jump onto their tops. *Look for:* nothing
    ever lets the avatar's body inside the solid (it used to fall through the top of a twisted
    cube, which had no top in the physics, and had to jump out), and a hole is a hole: walk through a
    hollow box lying on its side that is big enough (the hole is half the box's size across, so the
    box has to be 3.2 m across or more for the 1.56 m avatar), and try to walk through its wall.
    *Expect, and do not report as a fault:* the avatar can **climb** a twisted cube from a corner
    and walk over its top. The twist makes the corner a steep spiral ramp, under the 65 degree
    limit of what an avatar walks up, so it is a ramp to the controller. *Still not checked:* an
    avatar standing in a space where a solid prim is rezzed or moved over it (nothing pushes it out,
    see the upgrade note), and a physical (not static) twisted or hollow prim, whose collision is a
    set of hulls that does not fill the volume exactly.

28b. **Parameters beyond Second Life's range.** Halcyon stores a hollow of 0.99, a torus hole size below 0.05 and an object at any height, where Second Life clamps or refuses (ADR physics/0006). A
    physical prim made of each must fall, rest and be kept: hollow 0.95, 0.96, 0.99, 1.0 on a box, cylinder, torus, prism and sphere; a torus of hole size 0.01, 0.04, 0.05 and 1.0 in x by 0.01, 0.05, 0.5
    and 1.0 in y; a physical prim rezzed at 10,000 m and 100,000 m; no crash, no NaN, no body lost (`JoltPrimTests.ObjectLimits.cs`, `ShapeAndMeshingTests.ObjectLimits.cs`). A physical ring is decomposed as
    if its hole size were in Second Life's range (x 0.05 to 1, y 0.05 to 0.5): below it the hulls collapsed to a sheet 0.0024 m thick, so a physical torus of hole size 0.01 collides 0.1 m thick; its visible and
    static shapes follow what is stored. `llSetRegionPos` holds a height to 8192 m (what the physics layer places) and answers 0 where it clamps. *Expect, and do not report as a fault:* a physical box or cylinder
    hollowed to 0.94 or more is one convex hull (a solid) for collision.

## Terrain

29. **Region edges and crossings.** Walk, drive and roll a ball across every region edge, and
    stand within a metre of each. The terrain now runs 2 m past every edge, as PhysX's terrain
    mesh did; nothing should fall through there. On the test world the border path and the
    crossing bridge (two identical planks, one in each region, the one in B invisible) both cross
    the border over a 5 m deep trench: walk, run and fly each from both sides and watch for a dip
    or a fall at the border. *Measured automatically since handoff brief 63:* `CrossingSmoothnessOnFootTests`, `...FlightTests`, `...SlowVehicleTests` and `...FastVehicleTests`
    in the headless viewer tests cross the border walking, running, flying, jumping and seated on
    a scripted vehicle at 5 to 40 m/s, three times each way by default, and fails if the pop, dip, speed change or
    time to the first update of the new region gets worse than the baseline ([crossings.md](crossings.md)).
    The steps above stay: they are what the eye sees, which the check cannot. Fly both ways: the speed
    must be the same east and west (before handoff brief 63a2 an avatar flying towards -x went twice as fast).
30. **Terrain edits.** Raise, lower and smooth terrain under resting objects and avatars, and
    load a RAW terrain. Objects resting on changed terrain should wake and settle on the new
    surface. Check open issue #89 (bumps after loading a raw terrain).
31. **Terrain in general.** Terrain is a height field where PhysX used a triangle mesh. Objects
    should snag less on triangle edges. Otherwise the surface is the same.

## Load

32. **A busy region.** Load the largest OAR available and leave physical objects, avatars and
    vehicles running. Watch the simulator's physics frame rate and the log. If a table is full,
    Jolt drops contacts rather than slowing down: objects fall through each other, and the log
    names the setting to raise.
    *Tune:* `max_bodies` (default 131072; every prim that is not phantom counts),
    `max_body_pairs` (131072), `max_contact_constraints` (65536).

## Should not have changed

33. A quick check that these are as before: gravity (`gravity`, default -9.8), units, mass from
    density (`llGetMass` on boxes of each material: **the material's own density now** (check 34; for
    brief 74 to brief 79 it was 1000 for every material, 125 kg for a 0.5 m cube, as in Second Life),
    and `llSetPhysicsMaterial`'s density, 0.1 to 22587 (1 to 22587 before brief 79a), a value outside is refused),
    **a linkset's mass (brief 75; ADR physics/0005, Amendment 2026-11-24 (linkset mass)): the root's `llGetMass` and `llGetObjectMass(root key)` are the sum of the prims (three 0.5 m boxes: 375 kg),
    a child's `llGetMass` and `llGetObjectMass(child key)` are its own (125 kg), never infinity, and a density set from one prim's script is that prim's alone (the root's 5000: 875 kg, not 1875);**
    **an avatar's mass (brief 79b, ADR physics/0007 item 7; it was 94.43 kg a metre of height from brief 76): the one mass from the appearance sliders, body mass index times the height squared, 67.8 kg at the middle, for
    the physics character, `llGetObjectMass` and an attachment's `llGetMass` alike;**
    the script API, `llSetStatus` axis locks
    (open issue #39), and collision filtering between physical, phantom and volume-detect
    objects. An axis lock (a door that only swings, a wheel that only spins) holds from the first
    step: the object never turns about a locked axis of its own, not for one frame after it is
    set, spun by a script or struck. The scene clears the locked turn out of the object before
    each step and puts back what the step turned about the axis (a contact's torque), about the
    centre of mass, before anything reads the pose. Grabbing an object (mouse drag) still
    overrides its locks, as before.

## Realistic physics: the world (brief 79a, ADR physics/0007)

Halcyon's physics uses real SI numbers instead of Second Life's: materials have their own densities, friction has a static and a sliding value per pair of surfaces, the air and the sea act on
objects, a ball rolls to a stop. Checks 5 to 9, 33 and the older numbers above describe the engine before this; where one disagrees with this section, this section is right. The avatar's mass,
push, gait, jump and step-up are the next section (brief 79b); the wind is a separate change. The numbers and their sources (a number with no source found is marked unsourced in the record) are in
[physics/adr/0007](physics/adr/0007-realistic-physics.md); what a script sees is in [upgrading.md](upgrading.md#lsl-behaviour-changes-realistic-physics-the-world-handoff-brief-79a).

### How far Second Life is from reality

The record's table (item 10). "Second Life" is what the earlier checks measured or "not measured"; "Real world" is the sourced value; "Halcyon after" is what this change gives (the avatar rows are the avatar change's).

> [!NOTE]
> The "Halcyon last release" column of this table and of the two below was read from v0.9.45's constants. It was measured on 2026-12-04 and several rows differ (sliding starts at 44 to 45 degrees, not 31; no speed limit; the ball rolls 18.8 m without skidding): [ADR physics/0007](physics/adr/0007-realistic-physics.md), "Amendment 2026-12-04: the last release, measured", and [legacy-comparison.md](legacy-comparison.md).

| Quantity | Second Life | Real world | Halcyon last release | Halcyon before this change | Halcyon after |
| --- | --- | --- | --- | --- | --- |
| Mass unit of `llGetMass` | kg / 100 (measured) | - | kg | kg | kg |
| Preset densities, kg/m^3 | 1000 for every preset (measured) | wood 350 to 1080, stone 2000 to 3000, steel 7700 to 7850, glass 2500, rubber 1000 to 1700 | stone 2400, metal 2700, glass 2500, wood 1000, flesh 1400, plastic 900, rubber 1100 | 1000 for every preset | stone 2700, metal 7850, glass 2500, wood 600, flesh 1050, plastic 1200, rubber 1150, light 2500 |
| Friction | not measured | static above dynamic, a pair property | static then dynamic (PhysX), averaged | dynamic only, averaged | static (slip under 0.03 m/s) and dynamic per pair, geometric mean |
| A wood box on a wood ramp starts to slide at | not measured | atan(0.25 to 0.62): 14 to 32 degrees | 31.0 degrees (from constants) | 30 degrees | 26.6 degrees (atan 0.5; the test holds at 24 and slides at 29) |
| A wood ball dropped 2 m on the terrain bounces | not measured | unsourced | 0.15 m (from constants) | 0.175 m | about 0.30 m (restitution 0.387, computed from the table) |
| Spin limit | 62.8 rad/s (measured) | none | 28 | 28 | 100 |
| A 0.2 m wood ball sent rolling at 3 m/s | not measured | stops in 1.4 v^2 / (2 C_rr g) | damping only | 10.8 m in 10 s, still 0.73 m/s | 12.9 m on a floor of C_rr 0.05 (measured on a prim floor; the terrain's triangles lose more) |
| A 1 m wood cube falls 200 m | not measured | 6.62 s (Cd 1.05, unsourced) | about 6.4 s | 6.52 s | about 6.6 s (the model within 1% of the analytic fall) |
| A falling body's terminal speed | not measured | where 1/2 rho Cd A v^2 = m g | g / 0.02 = 490 m/s | 490, held at 500 | from the drag: a 20 kg/m^3 cube 16.0 m/s (handbook 17.1), a 0.5 m ball of 50 21.6 m/s (23.8), a wood sheet flat 9.1 m/s |
| Lift, the arrow's turn, Magnus, wind on objects | not measured | yes | none | none | the face model (a tilted sheet glides, an arrow turns point-first, a ball spun at 30 rad/s curves 2 m in a second); wind: the wind change |
| Buoyancy in the sea, in the air | not measured | Archimedes | none | none | Jolt's buoyancy fed by the volume that has mass; a gravity factor in the air |
| Avatar mass, push, walk, run, fly, jump, step-up, terminal speed | the next section | the next section | the next section | the next section | the next section |
| `llApplyImpulse` cap | not measured | none | 20000 | 20000 | none (500 m/s speed limit) |

### Checks

34. **Mass by material.** Rez a 0.5 m physical cube of each material (Build, Edit, Object: Material) and read `llGetMass()` in a script. *Expect:* stone 337.5 kg, metal 981, glass 312.5, wood 75, flesh 131,
    plastic 150, rubber 144, light 312.5 (the cube's 0.125 m^3 times the density). A stone object is 2.7 times a wooden one's mass. *Tune:* the densities in `Material.cs` (a rebuild).
35. **Friction on a slope.** Tilt a wooden ramp a degree at a time with a wooden box on it. *Expect:* it holds until about 26.6 degrees and then slides, and a slide slows at about 3.9 m/s^2 (0.4 g). A wooden box
    on a metal ramp holds to 31, a stone box on wood to 32, plastic on metal slides at 11. Rubber on the terrain grips to 45 degrees. *Tune:* the pair table and the combine rule in `Material.cs`; the slip
    threshold `STATIC_SLIP_THRESHOLD` in `JoltScene.Contacts.cs`.
36. **Bounce.** Drop a 0.2 m ball of each material 2 m onto the terrain and onto a slab of the same material. *Expect:* hard materials (glass, metal) bounce high on each other, wood about 0.3 m on the terrain,
    flesh hardly at all. Every restitution is unsourced: this is a look, not a measurement. *Tune:* restitution in `Material.cs`.
37. **Rolling.** Roll a 0.2 m ball along a long slab. *Expect:* it rolls to a stop, a soft floor (flesh, the terrain: C_rr 0.05) in about 13 m from 3 m/s, a metal ball on a metal slab (0.0012) far farther, a hollow
    ball farther than a solid one for the same start. *Tune:* `Material.RollingResistance`. A ball on the terrain also loses speed to the height field's triangles; that is not the rolling resistance.
38. **Spin.** Spin a ball with `llSetAngularVelocity` to 90 rad/s. *Expect:* it keeps it (it was held to 28) and a ball that rolls at 10 m/s on r = 0.1 does not skid. Above 100 it is held to 100.
    *Tune:* `MAX_ANGULAR_VELOCITY` in `JoltActorFactory.cs`.
39. **Falling in the air.** Drop a 1 m cube of density 20, a 1 m wooden sheet flat and tilted 10 degrees, and a sheet of a gram (0.25 x 0.25 x 0.002 m, density 8) from 200 m. *Expect:* the cube settles near 16 m/s,
    the flat sheet at 9 m/s, the tilted sheet glides sideways as it falls (about 20 m in 50 m), the gram sheet drifts down slowly and stays finite; nothing flickers or flies off. A 1 m stone cube falls
    200 m in about 6.5 s. *Tune:* `AIR_CP` and `AIR_CF` in `JoltPrim.air.cs`.
40. **A spun ball curves.** Throw a ball 0.22 m across (density 40) at 20 m/s with a spin of 30 rad/s about the vertical. *Expect:* it curves about 2 m sideways in a second, the other way for the opposite spin and
    straight with none.
41. **An arrow.** Build a shaft with two fins at the tail and a heavy point and shoot it at 40 m/s with its axis 30 degrees off the line of flight. *Expect:* it turns point-first and flies along its axis within
    a third of a second, with a small weathercock wobble.
42. **The thin air.** Rez a body of 1 kg per cubic metre at 500 m, at 2000 m and at 3000 m above the water. *Expect:* it rises below about 2064 m and sinks above it; a balloon of 0.1 kg/m^3 rises at about 4 m/s.
    A body of 600 kg/m^3 does not notice.
43. **The sea.** Drop blocks into the region's water: wood (600), plastic (1200), stone. *Expect:* wood floats about 59% under, the others sink. A wooden box hollowed to 0.5 or 0.95 floats as a solid one does, a stone
    one sinks, because a hollow prim is not enclosed. A raft (2 x 2 x 0.1 m of wood) with a small box on it floats level with the box on it. A linked hull with a heavy keel, rolled 30 degrees, rights itself, drifts
    with the region's current, and keeps less of a sideways push than of one along its length. A block on a region border floats as in the middle. A floating object bobs and settles: it does not stop above
    its waterline. *Known:* an object whose gravity multiplier is 0 rises out of the water and flies on (the record expected it to rest on the surface; reported to the owner).
44. **Scripted buoyancy and vehicles.** In the water, an object with `llSetBuoyancy(1.0)` hangs where it is whatever it is made of; with 0.5 a wooden one sinks. A vehicle (a boat script, a car) floats, sinks and
    slows exactly as it did before: it is out of the air model and has no physical buoyancy.
45. **The viewer's physics panel.** Select a prim, Build, Edit, Features, and set density, friction, restitution and gravity multiplier. *Expect:* all four apply to that prim only and `llGetPhysicsMaterial` in a
    script of it reads them; reopening the panel shows the real gravity multiplier; a density below 0.1 or above 22587 changes nothing of the material (the shape type does change). Changing only the shape type of a
    prim of a preset material does not turn the preset into a custom one.
46. **Stored objects.** Take a physical object with a scripted buoyancy, a vehicle, a hovering force and a material of its own into inventory, rez it, export it in an OAR, import it elsewhere, duplicate it, make it
    phantom and solid again, and restart the region. *Expect:* after ten seconds each behaves as an object that was never stored. A prim that is not physical and goes phantom keeps what it was given.

## Realistic physics: the wind (brief 79c, ADR physics/0007 item 6)

The air model of the section above has a wind now: Zephyr's field, low by default, felt by every physical object that is not a vehicle, with a sleep rule so a resting body is not woken for nothing, a load cadence for the air's forces and fine controls a script
may set. Where this section and the "Realistic physics: the world" section differ on the wind, this one is right.

### How far Second Life is from reality: the wind rows

| Quantity | Second Life | Real world | Halcyon last release | Halcyon before this change | Halcyon after |
| --- | --- | --- | --- | --- | --- |
| Wind on objects | not measured | yes | none (the viewer's wind only) | none | Zephyr's field, 1.0 to 2.0 m/s by default: a falling wood sheet (0.5 x 0.5 x 0.01 m) from 30 m lands 0.09 m further downwind at 2 m/s, a balloon drifts 8.5 m in 6 s at 2 m/s |
| A resting body in a wind | not measured | held by friction until the push exceeds it | none | none | stays asleep while 1/2 rho Cp A_max w^2 is under mu m g; at 2 m/s nothing of 1250 bodies moved, at 20 m/s the light boxes moved 5.7 m on average and the wooden ones 0.04 m |
| The sea's current | not measured | 0.1 to 1 m/s typical (unsourced) | constant 1 + 2 x an offset (0 to 3 m/s) | the same | 0.2 + 0.2 x an offset (a setting) |
| Cost of 1250 bodies at 2 m/s, a whole physics step | not measured | - | - | - | 0.83 ms with the sleep rule, 7.81 ms with the wind keeping every body awake (this machine, a debug build); 1000 falling boxes 5.93 ms with the air's forces every step and 3.63 ms every 8 steps |

### Checks

The numbers are from the unit tests in `tests/Halcyon.Physics.Tests` and `tests/Halcyon.Region.Tests`; no viewer was used. The check numbers follow the world section's.

47. **The default wind.** In a region with the default `[Wind]`, drop a light sheet (0.5 m, 1 cm thick, density 600) from 30 m and let a balloon (a 1 m prim of density 1.2 with `llSetBuoyancy(1.0)`) hang at 40 m. *Expect:* the sheet lands a few
    centimetres to a few decimetres downwind of where it would in still air, the balloon drifts several metres in a few seconds with the wind (clouds and trees in the viewer move the same way), resting boxes and sheets on the ground do not move. *Tune:* `[Wind] avg_strength`, `var_strength`.
48. **A gale.** `halcyon-admin running-region wind <region id> --avg-strength 20 --var-strength 0`. *Expect:* within about three seconds light resting boxes (density 50) slide and tip downwind, wooden boxes stay, a flat resting sheet stays (the wind meets its edge), balloons go
    downwind fast; set it back (`--avg-strength 1.5 --var-strength 0.4`) and the boxes that moved settle and sleep again. *Tune:* the sleep rule (`WakeIfTheWindPushesHarderThanWhatHolds` in `JoltPrim.air.cs`).
49. **Opting out and tuning.** In a script of a balloon, `halSetFluidModel(HAL_FLUID_AIR_BUOYANCY | HAL_FLUID_AIR_WIND, FALSE)`: *expect* it falls (nothing floats it) and the wind does not blow it; set the two bits `TRUE` and it floats and drifts again. `halSetFluidModel(HAL_FLUID_AIR_WIND, FALSE)` alone on a falling sheet in a gale: *expect* it falls straight (still air, still its drag). `halSetAirPressureCoefficient(4.0)` on a falling cube slows it to half its
    terminal speed (1 / sqrt 4); `halSetLiquidDrag(0.0)` on a block floating in a current leaves it where it floats; `halSetRollingResistance(0.005)` on a wooden ball on a soft floor rolls it ten times as far; `halSetFluidModel(HAL_FLUID_AIR_MAGNUS, FALSE)` on a spun ball makes it go straight. `halGetFluidModel(HAL_FLUID_AIR_WIND)`
    and the other getters read back what was set (a get naming several bits is TRUE only when every one is on); `HAL_DEFAULT` returns a multiple to 1. The bits act alone: drag alone is a terminal speed in still air, buoyancy alone floats a balloon or a block (which then bobs, nothing damps it), liquid drag alone sinks a stone at the water's terminal speed, Magnus alone curves a spun ball; the wind and the current push and carry only through the drag.
50. **The sea's current.** In a region with water, a floating wooden block drifts slowly with the default currents (0.2 + 0.2 m/s) and faster with `--avg-water-strength 1`. *Expect:* the same bobbing and settling as before; a block with every air bit off (`halSetFluidModel(HAL_FLUID_AIR_WIND | HAL_FLUID_AIR_DRAG | HAL_FLUID_AIR_BUOYANCY | HAL_FLUID_AIR_MAGNUS, FALSE)`) still floats.
51. **Stored controls.** Set several of the controls on an object, take it into inventory, rez it, export it in an OAR and import it, duplicate it. *Expect:* each copy behaves as the original (the controls are stored with the object).
52. **The load.** Rez a thousand light boxes in the air at once, with the region's metrics read (`halcyon.physics.air.interval`). *Expect:* the interval rises from 1 only if the physics frames take over 15 ms on average, and returns to 1 when the load goes; resting boxes cost almost nothing.
    *Tune:* `AirCadence` (`WindowFrames`, `BudgetMilliseconds`).

## Realistic physics: the avatar (brief 79b, ADR physics/0007)

An avatar is a person of real mass that walks, runs, jumps and steps up by its legs. The design is items 7 to 9 and the avatar paragraph of item 3 of [physics/adr/0007](physics/adr/0007-realistic-physics.md) (and its amendment of
2026-11-25 for the weight guard); what a script and a person see is in [upgrading.md](upgrading.md#lsl-behaviour-changes-realistic-physics-the-avatar-handoff-brief-79b). Checks 17 to 22 above describe the avatar before this
where they disagree.

### How far Second Life is from reality: the avatar's rows

The record's table (item 10), with what is measured on this branch. "Today" is the branch before this change (brief 79a merged), "after" is what is measured now.

| Quantity | Second Life | Real world | Halcyon last release | Halcyon today | Halcyon after |
| --- | --- | --- | --- | --- | --- |
| Avatar mass | `llGetObjectMass` 0.9443 x height in its unit (measured: 94.43 kg a metre); physics not measured | 55 to 80 kg (unsourced) | physics about 10 kg | physics about 10 kg, scripts 94.43 kg a metre | body mass index times the height squared: **67.8 kg at the middle sliders** (22.7 to 166.3), for both |
| Avatar's push | not measured | the grip mu m g, about 400 to 550 N (unsourced) | 100 x the mass per move, no speed bound | 500 N per m/s, at most the avatar's speed | **mu_s m g (0.7 x m x g: 465 N at the middle)**, at most the avatar's speed |
| Walk | not measured | Froude 0.25: 1.47 m/s at L 0.88 | 3.84 m/s asked | 3.86 achieved (viewer 3.2) | **1.57 m/s at the middle** (1.22 to 1.85) |
| Run | not measured | above Froude 0.5 | 7.68 m/s asked | 7.7 | **3.14 m/s** (2.44 to 3.69) |
| Fly | not measured | - | 15.36 m/s asked | 15.36 | 15.36 |
| Jump | not measured | 0.4 to 0.5 m (unsourced) | at least 8.4 m/s asked | **0.01 to 0.36 m** (a target of 8.4 or 11.5 m/s held one move or a quarter second: 0.01, 0.16, 0.02, 0.36 m; it depends on how long the viewer repeats the key) | **one impulse of 3.14 m/s at the middle: 0.31 / 0.50 / 0.70 m at the minimum / middle / maximum** (measured 0.306, 0.502, 0.699) |
| Step-up | not measured | riser at most 0.18 m, a step about 0.3 (unsourced) | 0.45 m | 0.45 asked, 0.5 climbed | **0.33 L asked** (0.20 / 0.33 / 0.46 m); the highest sharp-edged step climbed 0.30 / 0.45 / 0.60 m at hip heights 0.61 / 1.006 / 1.4 |
| Avatar's terminal speed | not measured | 53 to 56 m/s (secondary) | 55 (clamp) | 55 (clamp) | **58.5 m/s** from the drag (70 kg, 1.56 m, from 1000 m) |
| Weight guard against a light prim under a standing avatar | - | - | - | 1 m/s a move: a 2 kg board sinks through the terrain at the real mass | **0.5 m/s a move**: it holds at restitution 0.1 and 0.5, standing and walking |

### Checks

53. **A person's mass.** Wear a shape and read `llGetObjectMass(llGetOwner())` and, from a worn prim, `llGetMass()`. *Expect:* the same number, about 68 kg at the middle sliders; more with the body fat slider up (up to 166 kg
    with every slider at the maximum, 23 kg at the minimum), taller means heavier, shoes and other attachments change nothing. Change a slider and read again after the appearance is saved: it follows. *Tune:* the weights in
    `AvatarBody.cs` (an unsourced choice; the record says so).
54. **Walking and running.** Walk a measured 20 m on the walk field on a stopwatch, and run it. *Expect:* about 1.6 m/s walking and 3.1 running at the middle sliders (a longer-legged shape faster, a short one slower; the
    leg length slider counts most), flying about 15 m/s. The viewer's walk animation plays at about half its old rate: look for feet sliding on the ground (a slide is the viewer's animation and the avatar's speed
    disagreeing; the viewer limits its multiplier to 1.5). *Tune:* `AvatarBody.WalkSpeed`.
55. **Jumping.** Jump on the flat, then walking, then holding the jump key down. *Expect:* a rise of about half the hip height (0.5 m at the middle), the same however long the key is held, no second jump in the air, and
    the same height while walking. *Tune:* `AvatarBody.JumpSpeed`.
56. **Steps and stairs.** Walk at steps of 0.2, 0.3, 0.4 and 0.5 m (prims), and up a stair with 0.18 m risers. *Expect:* the stair always works; at the middle sliders a 0.3 m step is climbed, a 0.45 m one is the limit
    and a 0.5 m one holds the avatar at its foot (it climbed 0.5 before); a short avatar stops at about 0.3 m. *Tune:* `AvatarBody.StepUp`.
57. **Pushing and standing on things.** Walk into a 10 kg box, a 30 kg crate and a 130 kg crate (wood), then into balls of a gram and of a kilogram. *Expect:* light things move off at about the avatar's speed and not faster,
    the 30 kg crate is pushed slowly, the 130 kg crate does not move; no ball is thrown. Stand and walk on a 2 kg board lying on the ground, on a 50 kg and on a 1000 kg platform: none is pressed into the ground or
    moves, and a moving platform carries the avatar (check 19). Stand on a raft of 50 kg floating in the sea: it sinks by a few centimetres and keeps the avatar. Push an avatar with `llPushObject` on the ground: it slows
    steadily and stops, in about a second from 5 m/s. *Tune:* the push is `KickOrRideOnPrim` in `JoltCharacter.cs` (the shoes' row of `Material.cs` is its grip); the weight guard is `WEIGHT_MAX_SPEED_CHANGE`.
58. **Falling.** Fall from a few hundred metres (a prim platform at 500 m, step off). *Expect:* a speed that climbs and settles near 58 m/s at the ground, not 55; a jump or a fall of a few metres is not slowed
    noticeably; flying and walking feel nothing. *Tune:* `ApplyFallingDrag` in `JoltCharacter.cs`.

## Large link sets and the 256-hull cap (brief 85)

Halcyon announces no limit on the prims of a link set and refuses no link: the limit is the viewer's own (10000 prims outside Second Life), and what a large set costs. The cost of making it is
linear in its size now (the physics engine works the root's mass out once for a link, and the scene numbers, boxes and weighs the prims once); a set at rest costs the step nothing at any size
([upgrading.md](upgrading.md#linking-a-very-large-set-is-fast-and-a-link-past-the-256-hull-cap-alerts-once-with-a-count-handoff-brief-85) has the numbers).

The one limit on what the engine simulates is **256 convex hulls in the body of a physical object**. It is counted in hulls, **not in parts**: a box is one hull, a hollowed box is 22 (so 11 of them
reach it), a mesh part can be many; and only a physical object has it (a static or kinematic set has no cap, and a physical set of any size has the first 256 hulls in its body). Past it:

- a child **linked** onto a physical root stays in the link set and is left out of the body (it has no collision and no mass; which children are out is link order, nothing is evicted later);
  the owner gets **one** alert for the link, counting the parts left out, and the object stays physical;
- **making** an object physical when its whole set has more than 256 hulls is refused whole, with one alert (`(257 of 256 convex hulls)`), and the object stays as it was;
- a stored physical object over the cap **rezzes** with its first 256 hulls and the rest left out, without an alert (nobody is there to read it).

### Checks

59. **A very large link.** Rez 1000 small non-physical boxes in a cube (then 5000), select them all and Link. *Expect:* the link finishes in a second or two, not minutes; every prim is in the set
    (the Edit floater counts them); the region's time dilation stays at 1.0 while it runs and after. *Tune:* nothing; the cost is in the engine's `UpdateMassAndInertia` and the scene's `LinkOtherGroupsPrimsToThisGroup`.
60. **A physical set past the cap.** Link 300 physical boxes (0.5 m) to a physical root. *Expect:* one alert naming 44 parts left out; the object stays ticked Physical (and `llGetStatus(STATUS_PHYSICS)` is
    `TRUE`); it falls and comes to rest as a block of 256 boxes; the last 44 parts in link order have no collision and no weight (the object weighs 256 boxes) and are still linked and visible.
    Take it into inventory and rez it: it comes back physical with the same 256 hulls. *Tune:* `MAX_DYNAMIC_COMPLEXITY` in `JoltPrim.cs` (a rebuild).
61. **Making too many physical at once.** Link 257 non-physical boxes and tick Physical. *Expect:* one alert, `Object was too complex to be made physical: (257 of 256 convex hulls)`, the object stays
    unticked and static, and after unlinking one box it can be made physical.

## Riding a platform across a border (brief 63d)

The seed world's ride platform ([crossings.md](crossings.md#riding-a-platform-across-a-border-handoff-brief-63d-stage-a), [the test world](../deploy/compose/README.md#the-test-world)): a 2 m physical box that carries a rider over the A/B border and back. It tests what a ridden physical object does at a border, standing and seated.

### Checks

62. **Riding the platform across the border.** In the test world, region A, go to the sign beside the platform (A 221, 107). Camera locked on the platform (Firestorm: Alt-click it), do each: **(a) Sit.** Click it ("Ride"): it leaves 2 s later, runs 60 m east over the border, 30 m into region B, and comes home.
    **(b) Stand.** Right-click it, Touch (or say `/7062 go`), step onto its middle within 5 s and stand still: the same trip. *Expect:* **seated**, the platform keeps its speed through the border (2 m/s) with no stop and no catch-up, and you stay on the seat; **standing**, you ride across with it, with no wall, no fall and no step
    back at the border. *Known before the first run (brief 63d):* standing, an avatar crosses by its own position and the platform by its own, and the avatar loses its carried speed on its first move in the region entered, so it is left standing on the boundary; seated, a short jerk was seen once. **Record** what you see, which
    of the two, and in which direction (east or west). **Compare** with the same ride in Second Life if you can. *Tune:* nothing yet: the design is stage B of brief 63d. *Speed and travel:* the platform's description, `<speed m/s, travel m, round trips>`, in the Edit floater.

## Realistic physics: the avatar is a body in the world (brief 79d, ADR physics/0008)

An avatar is a body that physical things push, that keeps its momentum in the air and that friction holds. The design is [physics/adr/0008](physics/adr/0008-the-avatar-is-a-body-in-the-world.md) (its numbers are from the spikes
of its part 1); what a script and a person see is in [upgrading.md](upgrading.md#lsl-behaviour-changes-realistic-physics-the-avatar-is-a-body-in-the-world-handoff-brief-79d). Checks 18 to 20 above describe the avatar before this where they disagree.

### How far Second Life is from reality: the avatar in the world

| Quantity | Second Life | Real world | Halcyon today (before this change) | Halcyon after |
| --- | --- | --- | --- | --- |
| A physical thing hits a person | an object pushes an avatar (seen by the owner 2026-11-27; not measured) | the exchange of momentum with both masses | nothing moves the avatar; the object bounces as off a wall | **(1 + e) m_p v / (m_p + m_a)** along the hit: 0.8 m/s for a 10 kg box at 5 m/s, 1.5 m/s for a 100 kg box at 2 m/s (70 kg avatar), then it brakes (the row below) |
| A thing pressed into a person | not measured | holds up to the grip mu_s m g, about 400 to 550 N (unsourced) | never moves | **holds to 465 N at the middle sliders, pushed above it** |
| Flight turned off at 15.36 m/s | not measured | ballistic, with drag | falls from rest (0 m across in 2 s) | **ballistic**: 14.6 m across and 5.2 m down in the first second (level); slides about 5 m on landing (12 m before brief 111) |
| Run off a 3 m ledge at 3.14 m/s | not measured | 2.5 m beyond the edge (ballistic) | 2.65 m with the key held, straight down with it let go | **2.6 m either way** |
| A still person on a slope | not measured | holds to atan(mu_s) of the pair | slides down every slope (0.26 m in 5 s at 10 degrees) | **holds to 32.9 degrees on the terrain, 30.6 on wood**; slides above at g (sin theta - mu_k cos theta) |
| A person stops after a landing or a shove | not measured | planted steps: the ground force of a braking step peaks at two to three body weights, so a person stops several times faster than a block and skids only on a slippery surface | slid like a block at mu_k g, 5.9 m/s^2 (a 2 m/s shove 0.34 m, a run off a 3 m ledge 0.76 m, flight off at 15 m/s 12 m) | **k mu g with k = 2.5** (an estimate, brief 111), 13.4 m/s^2 on the terrain: 0.12 m, 0.31 m and 5.3 m; ice (a floor of friction 0.05) 4.2 m/s^2, 1.06 m for a 3 m/s shove |
| A person sitting on the ground | "sitting should lock me" (the owner's note) | held by friction | slides | **held** (slopes, avatars, prims, `llPushObject`) |
| One avatar pushes another | not measured | by mass and grip | the other is displaced at the walker's speed whatever the masses | **by mass**: 2.8 m in 4 s for two of the middle sliders at a walk; a heavy avatar moves a light one, a light cannot move a heavy |

### Known glitch: a moving floor carries an avatar rigidly (not fixed; a later version may correct it)

Physical items on a moving physical surface ride by friction, so a sudden stop or a fast turn moves them only when the deceleration or the sideways acceleration is more than the pair's grip allows (about 6 m/s² for wood on wood), as in life. **An avatar does not.** While it stands on a moving floor it takes the floor's velocity and spin directly (the ride), so it is carried through a sudden stop or a fast turn at any rate without sliding, stumbling or being thrown off, where a person on a braking vehicle would slip forward and one on a tight turn would slide outward. This is a known simplification: nothing breaks, but it is not real. A later version may give the standing avatar the same friction rule as everything else (its velocity relative to the floor kept while the floor's acceleration stays within the foot's static grip, a slide at the kinetic grip beyond it).

Related and also not changed: a floor moved only by `llSetPos` steps has no velocity (it is placed), so an avatar or loose items on it feel the corrections, not a smooth carry (an elevator's jitter); and a physical platform moving through still air gives loose cargo on it a headwind from the air model (turn it off for that object with the `AIR_DRAG` bit of `halSetFluidModel`; vehicles are exempt).

### Checks

63. **A thing hits you.** In the test world's region A, roll the physical ball (A 250, 144) into yourself from a few metres away, and push the 0.3 m boxes of the stack (A 140, 106) over onto yourself. In a build area, drop a
    50 kg box on your head from 2 m. *Expect:* a small ball nudges you at most; a heavy thing (a 100 kg box, a crate) moves you along and you stop in a step or two (you brake like a person, with no key down, about 13 m/s^2: a hit of 1.5 to 2 m/s moves you a few centimetres to 0.15 m, never a body
    length; a block's 6 m/s^2 would have slid you 0.2 to 0.35 m; a crate that goes on pushing you moves you a little further, and the slide can be longer on ice or a very slippery prim); `llGetVel(llGetOwner())` in a script shows the speed; the thing does not bounce off as off a wall (a crate hardly slows); the box dropped on your head slides off and does not move you or knock you over. Walking
    into a crate gives no backward kick. *Tune:* `JoltCharacter.ReceivePrimHit` and `JoltScene.NoteAvatarHit`; the slide after the hit: `JoltCharacter.BRAKING_FACTOR`.
64. **Momentum in the air.** Fly at full speed and turn flight off (Fly button), letting go of every key; again climbing at 45 degrees; again diving. Run off the edge of a 3 m platform, and let go of the key as you leave it.
    *Expect:* you carry on in the direction you were going and fall in an arc, not straight down; you stagger a short way on landing with no key down, braking like a person (about 5 m from a full-speed flight, 0.3 m from a run off a ledge, a few centimetres from a walking jump; a block slid 12 m, 0.76 m and 0.18 m), and with a key held you do not slide at all; a key held while you fall does not stop you, and landing with a key
    held does not make a burst of speed; a key pressed in mid-air gives the walking speed. After a fall of 16 m or more (the Standing Up landing), with the camera pitched (dragged up or down by an orbit, or the left button held), the pose rises **upright**, as on level ground with the camera level, and does not push off the ground at an angle (the region sends the avatar's rotation as its yaw alone outside mouselook: ADR physics/0008, amendments of 2026-12-01; `AvatarRotationUprightTests`; in mouselook it carries the look pitch, as Second Life, so run this one in third person). Fly into a heavy crate: it moves (a 300 kg one at about 3.5 m/s); a walk or a run into the same crate moves it by the foot's grip only.
    *Tune:* `JoltCharacter.CarryMomentumIntoTheAir`, `KickOrRideOnPrim`; the slide on landing: `JoltCharacter.BRAKING_FACTOR`. (The stand animation plays while you stagger: the region has no stumble or skid animation, brief 111 reports it and does not change it.)
65. **Slopes and the ground sit.** Stand still on the mesh ramp (A 205, 150: about 20 degrees) and on a box tilted 40 degrees that you build; stand still on terrain you raise to 40 degrees. Sit on the ground (the Sit on
    Ground button) on each and have a script `llPushObject` you (with a real impulse, `<200,0,0>`), have an attachment of yours call `llApplyImpulse`, and have the box of check 63 hit you. *Expect:* standing, you hold on the ramp and slide on the 40 degree surfaces (a walk up still works, and you slide back when you stop;
    the crouch while sliding is the viewer's animation and should go when the slide stops; a push down a slope you can stand on is braked as on the flat, one down a slope you cannot stand on slows as a block's would and you slide on); sitting on the ground you do not move on any of them and `llPushObject`, your attachment's `llApplyImpulse` and the box do nothing (an attachment's `llSetForce` set while you sit is kept and does not act until you stand). Standing still on a moving large prim, level or tilted a few degrees, you
    are carried at once, and so you are sitting on the ground on it; but sitting, the viewer draws you where you sat down until you stand, when you are drawn on the prim again: its own ground-sit animation pins the body to the point of the ground it sat on (`llGetPos` and `llGetVel` show that the region carries you; the same viewer does it in Second Life). *Tune:* `JoltCharacter.HoldOrSlideOnSlope`; the carry of a still avatar: `JoltCharacter.OnAMovingFloor`.
66. **Avatars and avatars, by mass.** With the bot partner (B 107, 124; `/7018 make`, `/7018 walk at me`, `/7018 stand`; it has no sit command): `/7018 stand` and walk into it: it is pushed along at a walk (it has no key down: it resists with its sliding grip while you push, and stops within a step when you stop);
    `/7018 walk at me` while you hold a key against it: it is braced (a key down) and holds, and so do you; run into it: it is pushed along faster. Sit on the ground yourself and have the bot walk into you: it does not move you. With two accounts of different builds (the lightest and the heaviest shapes): the heavy one pushes the light one easily and the light cannot move
    the heavy one. *Tune:* `JoltCharacter.ShovedBy` and the end of the push, `JoltCharacter.PUSH_STREAK` and `PUSH_MEMORY`.
67. **Flying near the ground.** Fly a metre above the ground at full speed, brushing it (move the camera down), skim a low prim and fly along a wall. *Expect:* you stay flying (the flying pose does not drop to a standing
    one); press the down key close to the ground and slow: you come down in Hovering Down and keep it on the ground (no standing pose at the touch) until the viewer lands you, then you crouch while the key is held and stand when you let go; with forward held too you skim along flying. *Tune:* nothing: flight is the viewer's fly control, and the animation follows it (`ScenePresence.GetMovementAnimation`).

## Avatar movement does not follow the camera's pitch (brief 112)

A walk, a run, a jump and a flight take their direction from the way the avatar faces on the ground (its yaw), and their vertical part from the jump, up and down keys alone: how far the camera is pitched up or down steers nothing. This is Second Life's behaviour. The one exception (owner card 38) is a flight in mouselook, which follows where the avatar looks, pitch included. What a script and a person see is in [upgrading.md](upgrading.md#avatars-camera-pitch-no-longer-steers-walking-jumping-or-flight-except-in-mouselook-while-flying-the-jump-is-the-designed-jump-handoff-brief-112).

### Checks

70. **The camera's pitch steers nothing (except a flight in mouselook), and the jump is the designed jump.** Run it in Second Life first if you want the reference, then in the test world, with the same viewer. **(a) Jump.** Drag the camera until it points straight down, press the jump key: *expect* a jump straight up, as when the camera is level (the same as Second Life); do it again with the camera straight up, at 45 degrees down, in mouselook (looking down) and in a third-person turn with the left button held. *Expect* the rise to be about half the hip height, **half the hip height (about 0.46 m with the default shape, 0.50 m at the middle sliders; it was about 3 m before this change: much smaller than you remember)**, the same standing, walking and at every pitch. **(b) Walk and run.** Walk, then run (Ctrl-R), a few metres on level ground while you drag the camera down and up and back, and again in mouselook: *expect* the avatar walks and runs exactly level in the direction you face, at the same speed as with the camera level, and **no hop when the camera goes up** (a pitch up past about 31 degrees used to count as a jump). Whether the viewer shows a start of a crouch when the camera goes down is the viewer's own animation, not something the region sends: the region's animation follows the keys alone; *say what you see* and compare with Second Life. **(c) Flight.** Fly forward with the third-person camera pitched down, then up: *expect* you fly level (the camera's pitch does not climb or dive you); the Page Up and Page Down (or `E` and `C`) keys climb and descend, and forward with Page Up climbs along the facing. **(c2) Flight in mouselook.** Enter mouselook while flying and look about 30 degrees up, then 30 degrees down, then straight down, holding forward: *expect* you fly along where you look, climbing when you look up and diving when you look down, at the same speed as a level flight (the speed does not grow with the pitch); the back key flies the opposite way, left and right slide level, Page Up and Page Down still go straight up and down. Leave mouselook (Esc) with the camera still pitched and hold forward: *expect* you fly level again at once. A script that reads the avatar's rotation (`llGetObjectDetails` `OBJECT_ROT`, an attachment's `llGetRot`) reads the look pitch in mouselook and a level rotation outside it, as Second Life. Then crouch with the Page Down key on the ground and walk: *expect* the crouch and the crouch walk, with the camera at any pitch. *Tune:* nothing for the direction: it is the avatar's yaw (`ScenePresence.HeadingOf`); the jump is `AvatarBody.JumpSpeed`.

## A jump at a ledge climbs it (brief 113, ADR physics/0009)

With the jump the designed half-hip-height jump (check 70), a 1 m wall, a table or a stage is out of a jump's reach. The jump key pressed while standing or walking, facing a ledge with room to stand on top, climbs it instead, up to 1.2 times the hip height (`AvatarBody.ClimbReach`). Everywhere else the jump key is the jump. What a script and a person see is in [upgrading.md](upgrading.md#avatars-a-jump-at-a-ledge-climbs-it-handoff-brief-113). The climb is on for everyone; there is no setting.

### How far Second Life is from reality: climbing a ledge

| Quantity | Second Life | Real world | Halcyon before this change | Halcyon after |
| --- | --- | --- | --- | --- |
| Getting onto a ledge higher than the jump | not possible by a jump (a fixed hop); an avatar walks up only what the stair step reaches | a person mantles a ledge up to about chest height with both hands (unsourced) | none | **a climb up to 1.2 L** (1.10 m with the default shape), in about a second, ending with the Landing animation of a short fall (0.45 s) |

### Checks

71. **A jump at a ledge climbs it.** On the walk field, or with boxes you rez in the build area: 2 m wide, tops at 0.6, 0.9, 1.2 and 1.5 m, and one 3 m wall. Walk up to the 0.6 m step and press the jump key: *expect* you climb onto it in about two thirds of a second, with the jump's animation, and stand on it. Do the same at 0.9 and 1.2 m, standing still and walking; *expect* the same, slower (about a second at 1.2 m), and at the middle sliders 1.2 m is at the limit. At 1.5 m and at the wall: *expect* a plain jump (0.46 m with the default shape). Run (Ctrl-R) at the 0.9 m box and jump: *expect* a jump. Face the box at 60 degrees: a jump; at 30 degrees: a climb. Jump at the 1 m fence of the fenced pad: a jump (its top is too narrow). Put a slab over a box with less room than your height: a jump. Build a moving floor (a large physical prim a script moves slowly, with a 0.8 m box linked on top), stand on it and climb the box while it moves: *expect* you are carried and end on the box, riding. Climb twice in a row: the second within a second of the first is a jump. Ban yourself from a parcel (an alt's land) and climb a box at its line from outside: a jump. Climb a box 0.3 m from a region edge: a jump. At the end of a climb *expect* the **Landing** animation (the one after a short fall) for 0.45 s, and a forward key pressed meanwhile does not cut it short; *say* how the climb looks (the jump's pose held while you rise, then Landing on the top; `llGetAnimation` reads `Landing` for that 0.45 s) and whether the ending is acceptable, whether its speed feels right, and **the heights at which a climb stops** (the highest top you climbed and the lowest you were refused). *Tune:* `AvatarBody.ClimbReach` (1.2), `AvatarBody.ClimbSpeed` (the walk), `JoltCharacter.CLIMB_COOLDOWN` (1.0 s), and the ending, `ScenePresence.CLIMB_ENDING_ANIMATION` (`LAND`) with `CLIMB_ENDING_HOLD` (`LAND_HOLD`, 0.45 s).

## Starting and turning on a slippery surface (brief 116, ADR physics/0008 amendment of brief 116)

A rough first version (the detail waits for the avatar as a dynamic body, brief 108): the walk's acceleration on the ground is limited by traction, a_max = 1.6 x mu x g with mu the pair of the shoes with what you stand on (0.548 on the terrain, 8.6 m/s^2: no change; 0.078 on a floor of friction 0.01, 1.2 m/s^2). Numbers: [upgrading.md](upgrading.md#lsl-behaviour-changes-starting-and-turning-on-a-slippery-surface-take-longer-handoff-brief-116).

### Checks

72. **Starting and turning on a slippery surface.** Needs the terrain and two large flat prims (20 m boxes, a few centimetres thick) whose physics material a script sets with `llSetPhysicsMaterial(FRICTION, 1.0, 0.0, 0.01, 1000.0)` and `llSetPhysicsMaterial(FRICTION, 1.0, 0.0, 0.05, 1000.0)` (the flag `FRICTION` is the mask, the list is gravity multiplier, restitution, friction, density), and one more prim with the Plastic material (Edit, Features, Material). **On the terrain**: walk and run a few metres from a standstill, turn sharply while running (90 degrees and a full reverse), click to walk to a point. *Expect it to feel as it did*: speed in about half a second, a turn at once (a few frames). *Say if anything on the terrain feels slower than before.* **On the Plastic prim**: the same; plastic's pair with the shoes is 0.39 (a_max 6.1, above a run's 5.2), so *expect* no difference at the middle sliders. **On the 0.01 floor**: *expect* a slow start (about 1.3 s to a walk, 2.6 s to a run: you move off gently and take seconds to walk at full pace), wide turns (a sharp turn takes over a second and a reversal about two), and click to walk still arrives, more slowly. **On the 0.05 floor**: a walk is nearly as on the terrain and a run takes about 1.2 s to reach speed. A key let go on the 0.01 floor stops you at once (the skid of a walk is not in this version); a push (a script's `llPushObject`) still skids long (brief 111). A jump from a run keeps its speed in the air; flying over it, sitting on the ground and sitting on a prim are as before. *Known rough edges, not bugs here*: the walk animation shows a full stride while you creep on ice, and the viewer's own prediction of where you are may lag a little while your speed rises. *Tune:* `JoltCharacter.TRACTION_FACTOR` (1.6), `TRACTION_TURN_BOOST` (8), `MIN_TRACTION_ACCELERATION` (0.2).
