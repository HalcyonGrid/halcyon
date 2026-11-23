# Region crossings

How an avatar, or an object with an avatar on it, crosses from one region to the next in Halcyon, what the region measures of it, how a crossing is checked for smoothness
from a viewer's side, and the limits found. Handoff brief 63 stage 63a wrote the measurement; stage 63a2 fixed or explained what it found and added a latency mode; stage 63b's design is [ADR 0045](adr/0045-region-crossings-move-authority-with-the-crossing.md) (Proposed: authority moves with the crossing message, the controls follow the avatar, no shadow simulation), revised 2026-11-22 to use the existing grid-key channel between regions (the owner runs every region on a grid, so a region is trusted; ADR 0046's signed requests are shelved and 63c does not wait for them); stage 63c, the build, is not done.
The sequence of avatar transit is also in [transit/avatar_transit_sequence.txt](transit/avatar_transit_sequence.txt), the developer notes of the InWorldz period; this page is read from the code as it is now.

## What a crossing is, step by step

An avatar on foot or flying (the avatar crossing; file names are under `src/Halcyon.Region/Framework/`):

1. **Before.** The viewer was told about each neighbour when it arrived (`EnableSimulator`, then `EstablishAgentCommunication` with the neighbour's seed capability), connected a circuit to it, and the neighbour keeps a **child
   agent** for it (`AvatarRemotePresences`, `Scenes/AvatarRemotePresences.cs`). The viewer sends its `AgentUpdate` to the region it is in (the root); the child agent receives what the root tells it.
2. **The edge.** Every frame of the region (about 31 ms), `ScenePresence.Update` calls `CheckForBorderCrossing` (`Scenes/ScenePresence.cs`) for each root avatar, which asks where the avatar will be 0.0312 s from now at its velocity. Past
   the 256 m edge, with a neighbour known, it calls `CrossToNewRegion`, then `Scene.CrossWalkingOrFlyingAgentToNewRegion`, which starts a transit
   (`AvatarTransit/AvatarTransitController.TryBeginTransit`, an `OutboundCrossing`, fire and forget). An avatar sitting on a prim does not cross by itself: the object drags it (below). A bot never crosses.
3. **Prepare** (`SendStates/TransitBeginState`). The bounce-back is remembered (a failed crossing puts the avatar back inside the edge, 2 s of its own velocity back). The checks: the connection is `Established`, the avatar may
   leave (`CanExitRegion`), no connection to a neighbour is still being established. For a seated avatar, the wait for the object to exist in the neighbour. Then `TransitStage.SendBegin`: **the avatar's physics is suspended
   (`Suspend()`), the capability traffic paused, and the UDP updates paused and flushed** (`Connection/AvatarConnection.TransitStateChange`). From here nobody simulates the avatar until the neighbour has made it a root agent.
4. **Child presence** (`SendStates/SendAvatarState`). If the avatar has no presence in the neighbour yet it is made (`EstablishPresenceOnRegionLocked`); normally it has one already.
5. **Child agent update** (`SendChildAgentUpdate2`). The avatar's state (`AgentData`: position in the neighbour, velocity, controls, appearance, animations, the seat), its **attachments serialized with their scripts stopped**
   (`SerializeGroupToBytes` with `FromCrossing | StopScripts`: no compiled script bytes, since handoff brief 64 stage b), and a callback address are sent to the neighbour's `/agent2/` interregion endpoint (`InterregionComms.SendChildAgentUpdate2`,
   a PUT). The neighbour (`Scene.IncomingChildAgentDataUpdate2`) authorizes the avatar (region and parcel access), applies the state to the child agent (`ChildAgentDataUpdate2`) and **answers at once**; it then, on another thread,
   **releases the avatar** with a call to the departing region (`ScenePresence.ConfirmHandoff(false)`; the address is the one the neighbour resolves for the region, not the callback address in the message), which is what the source waits for.
6. **Hand off.** The source makes its presence a child (`MakeChildAgent`), queues **`CrossedRegion`** on the viewer's event queue (`EventQueueHelper.CrossRegion`: the neighbour's address, seed capability, the position in it),
   and waits (at most 10 s, `InTransitAvatar.WaitForRelease`; a timeout is a failed crossing and a rollback) for the neighbour's release. **The release does not wait for the viewer**: it comes from the neighbour's acceptance of the
   child agent update (`Scene.IncomingChildAgentDataUpdate2`), within milliseconds; `ConfirmHandoff` is also called when the viewer's `CompleteAgentMovement` arrives, but only the first call sends the release.
7. **Finish** (the source). Attachments are told the transit ended (`EndTransit(true)`), the presence is reset (`Reset`), `TriggerAvatarLeavingRegion`, then `TransitStage.SendCompletedSuccess` (traffic resumes).
8. **The viewer** reads `CrossedRegion` from its event queue, sends `CompleteAgentMovement` to the neighbour at once (the target viewers do this in `process_crossed_region`, see below) and adds the region.
9. **The arrival** (`ScenePresence.CompleteMovement` in the neighbour). The child agent becomes a root (`MakeRootAgent`: a new local id, the physics actor added through `PostProcessMakeRootAgent`, the attachments rezzed from
   what the source sent and their scripts started), `MoveAgentIntoRegion` and the initial full updates are sent to the viewer, which answers with the avatar's first update from the new region; the neighbour then establishes its own
   child agents in its neighbours.

The time between steps 3 and 9, when the avatar's physics is suspended in the source and not yet running in the neighbour, is the time **nobody simulates the avatar**. The viewer fills it by extrapolating (below).

An **object** (`Scene.CrossPrimGroupIntoNewRegion`, from `SceneObjectGroup.TestForAndBeginCrossing` when its physics reports it past the edge): the checks (`PrecheckCrossing`: every avatar sitting on it must be `Established` and
have no connection still being made), the group is removed from the scene graph, **its seated avatars are marked in transit** (`BeginCrossSittingAvatars`), the group is sent to the neighbour with `SendCreateObject` (the
`/object2/` interregion endpoint; scripts cross only when `[Startup] AllowScriptCrossing` is true, as in Second Life), and then each seated avatar goes through the avatar transit above as a **seated** avatar
(`CrossSittingAgentToNewRegion`, with the object as `RideOnGroup`), which waits for the object to exist in the neighbour first. If the object fails to cross, it is put back (`ForcePositionInRegion`) and counted
(`SceneObjectGroup.CrossingFailure`); after **100** failures it is returned to its owner.

## What the region measures

`CrossingTimer` (`Scenes/CrossingTimer.cs`) is the clock of one crossing: the transit marks the end of each phase and the end of the crossing. Each phase is recorded in a histogram and written as a debug line
`[CROSSING]: <agent id> <kind> phase <name> took <ms> ms` (the agent's id, or the object's, and nothing else about who it is), and the end as `[CROSSING]: <id> <kind> <outcome> (<reason>) after <ms> ms`. The instruments
(`halcyon.region.crossings`, `halcyon.region.crossing.duration`, `halcyon.region.crossing.phase.duration`) and their attributes are in the catalog in [metrics.md](metrics.md); read them from the metrics backend.

| Phase | Region | What it covers |
| --- | --- | --- |
| `prepare` | leaving | step 3: the checks, the stop of traffic and physics; for a seated avatar the wait for the object to exist in the neighbour |
| `child_presence` | leaving | step 4 (about nothing when the avatar already has a child presence in the neighbour) |
| `child_update` | leaving | step 5: serializing the attachments and the state, the PUT to the neighbour and its answer |
| `handoff` | leaving | step 6: from becoming a child to the neighbour's release (milliseconds: see step 6) |
| `finish` | leaving | step 7 |
| `receive` | arriving | the neighbour's handling of the child agent update (step 5, its side) |
| `viewer_arrival` | arriving | from accepting the child agent update to the viewer's `CompleteAgentMovement` reaching it (step 8): **the time the avatar is in the viewer's hands only** |
| `upgrade` | arriving | from the viewer's `CompleteAgentMovement` to the avatar being a root with physics (step 9) |
| `attachments` | arriving | rezzing the attachments (inside `upgrade`) |
| `complete_movement` | arriving | the neighbour's whole handling of `CompleteAgentMovement` (contains `upgrade` and `attachments`) |

The crossing's total (`halcyon.region.crossing.duration`, outcome `completed`) is the leaving region's, from the start of `prepare` to the end of `finish`. Kinds: `avatar`, `avatar_seated` (an avatar on an object that crosses),
`object` (the object's own crossing, which contains its avatars' waits). Outcomes: `completed`; `failed` (refused before anything changed: `precheck`); `rolled_back` (it began and went wrong: `presence`, `denied`, `unavailable`,
`update_failed`, `queue`, `timeout`, `object_failed`, `error`); `returned_home` (an object returned after 100 failures). Teleports are not measured.

## What the region checks on arrival (handoff brief 64 stage b)

The neighbour that receives a crossing no longer believes everything the departing region sends (the reasoning is in [security.md](security.md#what-the-grid-key-can-still-do-and-what-a-region-now-checks-itself-handoff-brief-64-stage-b)).
What that costs a crossing, measured on 2026-11-22 against the baseline below:

- **The session check is not on a crossing's path.** A crossing updates a child agent the neighbour already holds, so there is no arrival to verify (the check is made when the child agent is created, at a login, a teleport
  or when the avatar first comes near a region; a confirmed session is kept 10 s, so the child agents of one move cost one question). The question to the user server, measured with a real user server and a logged-in avatar on the
  test grid (30 calls, loopback): **median 2.0 ms, 90th percentile 4.9 ms, largest 6.8 ms**; a wrong session is refused and so is a wrong key (`401`). It adds those milliseconds to a login, a teleport and the creation of a child
  agent, once per avatar and 10 s, and never more than the 3 s bound.
- **The phases of a crossing are the baseline's.** A run of the whole fixture (4 crossings each way per scenario) on a machine that was not quiet (the load was 1.9 to 10 during it, and another run of the fixture overlapped its first
  minutes) gave medians of `child_update` 1.2 to 1.4 ms, `handoff` 0.5 to 0.6 ms, `finish` 0.1 ms, and in the region entered `receive` 0.0 to 1.0 ms, `viewer_arrival` 1.2 to 1.4 ms, `upgrade` 0.3 ms and `complete_movement` 0.4 ms:
  the baseline's 1.1 to 1.4, 0.5 to 0.8, 0.1, 0, 1.2, 0.2 to 0.3 (`prepare` was 7 to 22 ms against 14 to 20, which is the machine's load: it is the source's stop of the avatar's traffic and physics, which stage b does not touch).
  The guard held for the walk, run, jump, boosted fly and every vehicle scenario. **One crossing of `Flying` failed its limit once** (fly west, a speed change of 3.14 m/s against the limit 2.65; the baseline's largest was 1.54; the west
  fly speed is the unexplained 30 m/s of "Known limits", item 2, and the run overlapped another); the same fixture passed when run again alone (4 crossings each way), so it is recorded as a flake of that known limit and not as a
  change.
- **What does add time is elsewhere.** A script-holding object or attachment is compiled again on the receiving region (the compiled bytes are no longer sent): the object arrives as before and its scripts start after the
  compile, the first time the script runs in that region process. The vehicle scenarios, whose script holds the sled's motor, were clean at the baseline's limits. A crossing checks an object's owner against the user service,
  which caches a profile for five minutes: the first crossing of an owner's object in a region costs one profile read, the rest none.

### What the review of stage b added to the arrival (not measured on a grid)

These were added after the measurements above, and the machine they were written on could not run the grid (no containers), so **none of the figures below is a measurement of a crossing**; the 63a numbers above are the
baseline to compare against when the viewer tests are next run.

- **Each attachment of an arriving avatar costs one read of the inventory store** (its item must be the avatar's own object, [security.md](security.md#found-in-review-of-stage-b-and-fixed)): an indexed read by id, a few
  tenths of a millisecond to a millisecond against a database on the grid's network, so some 1 to 15 ms for an avatar with 5 to 15 attachments. It is part of the `attachments` phase (which contains the rezzing, itself
  several writes per attachment), which runs **before** the release call, so it lengthens the arrival by that much. There is no cheaper source: no inventory is kept in memory (ADR inventory/0002 point 8), and an
  inventory read that fails drops that attachment and does not wait. If `attachments` grows in the next run of the fixture, the reads are the first thing to batch (the MySQL storage has no multi-item read yet).
- **The release call no longer waits on the grid server when the departing region is a known neighbour** (it was already free then), and when it is not, the record resolved at arrival (in the background) is used; the
  retry that follows a failed resolution runs on a background thread.
- **A teleport's circuit carries no group table** (the region sets it to null on arrival, so that the sender's word about powers is never applied), so `LLClientView.Start()` reads the avatar's group memberships from the
  groups database once per teleport arrival (before stage b a teleport arrival used the table the sender put in the circuit and made no read), and a child agent update that names an active group the avatar is not in
  costs at most one more per 10 s. Neither read is measured.

## The check

The `CrossingSmoothness...Tests` fixtures (`tests/Halcyon.ViewerTests/`) are the check that tells how smooth a crossing is and fails when it gets worse. There are four, on one base class `CrossingMeasurement` (the world, the recording, the analysis, the guard
and the table), so that the viewer runner can put them in different shards: `CrossingSmoothnessOnFootTests` (walk, run, jump), `CrossingSmoothnessFlightTests` (fly, fly boosted, and the `[Explicit]` latency characterisation),
`CrossingSmoothnessSlowVehicleTests` (5 and 10 m/s) and `CrossingSmoothnessFastVehicleTests` (20 m/s, 40 m/s and 20 m/s at 30 degrees). Each is a measurement fixture on its own two regions of the seed world (the same archives
as `CrossingBridgeTests`, in a world of its own, script crossing on), so it needs Docker like the other viewer tests: `mise run test:viewer`, or alone (the filter `CrossingSmoothness` takes all four):

```sh
mise exec -- dotnet test tests/Halcyon.ViewerTests --filter "FullyQualifiedName~CrossingSmoothness" --logger "console;verbosity=detailed"
HALCYON_CROSSING_REPETITIONS=10 ...  # more repetitions (default 3 each way, which keeps the fixture to minutes in the whole viewer run; 10 is for a baseline or a new threshold and takes over an hour)

# the scenarios through a network with latency (an [Explicit] characterisation that prints a table; see "Latency")
HALCYON_CROSSING_LATENCY_MS=0,50,100 HALCYON_CROSSING_LATENCY_REPETITIONS=3 \
  mise exec -- dotnet test tests/Halcyon.ViewerTests --filter "FullyQualifiedName~TheScenariosWithLatency" --logger "console;verbosity=detailed"
```

It must run on a **quiet machine**: the numbers are of timing. A headless LibreMetaverse viewer logs in to one region, is told about the neighbour and connects to it as a viewer does (`EventQueueTap`), and crosses once
(a session of its own for every crossing, because LibreMetaverse 3.3.0 does not always send the second or third crossing's `CompleteAgentMovement`: it is the client's limit, as `CrossingBridgeTests` records).

## What the viewers do at a border

Read in the source of the three target viewers (Documented, not run; nothing copied). The names are file and function names in the viewers' `indra/newview/`:

- **The viewer tells the neighbour first.** `process_crossed_region` (`llviewermessage.cpp`, in all three) reads `CrossedRegion` from the event queue, calls `send_complete_agent_movement` to the neighbour's address at once, adds the
  region (`LLWorld::addRegion`) and sets its seed capability. Only `process_agent_movement_complete`, which the neighbour sends after its `CompleteMovement`, changes the viewer's own region (`LLAgent::setRegion`) and shifts its objects
  (`LLViewerObjectList::shiftObjects`). **Until then the viewer's `AgentUpdate`s still go to the region it was in**: `LLAgent::sendMessage` (`llagent.cpp`) sends to the host of `mRegionp`, which is the old one. So during a crossing the
  controls a resident holds reach a region that has already let the avatar go.
- **The viewer extrapolates, for one second at most.** `LLViewerObject::interpolateLinearMotion` (`llviewerobject.cpp`) predicts a position from the last velocity and acceleration between updates. When the prediction leaves the region
  towards a known neighbour it starts a crossing timer (`mRegionCrossExpire`); after `sMaxRegionCrossingInterpolationTime` (1 s, the setting `RegionCrossingInterpolationTime`) it stops the object: velocity zero. All three do this.
- **Firestorm shortens it for a vehicle.** `fsregioncross.cpp` (`RegionCrossExtrapolateImpl::update`, `getextraptimelimit`) keeps a low-pass filter of a vehicle's velocity and angular velocity (an object with an avatar sitting on it that
  has moved) and, with `FSExperimentalRegionCrossingMovementFix` on (its value 1), limits the extrapolation to the time in which the position error stays under `FSRegionCrossingPositionErrorLimit` (0.25 m) and the angle error under
  `FSRegionCrossingAngleErrorLimit` (20 degrees), at most the 1 s. The smoother a vehicle's motion before the border, the longer the viewer keeps going. Cool VL Viewer and Kokua have only the plain one second.
- **What a viewer cannot be asked to change.** A region cannot make a viewer extrapolate longer than that second, send its updates to the neighbour before `AgentMovementComplete`, or keep drawing an object whose update has not come. The room
  for improvement is on the servers' side of the border: how long the avatar is in nobody's hands, and what the first update of the new region says.

## The scenarios and the baseline

(The numbers in this section are the measured baseline of handoff brief 63 stage 63a; the thresholds of the guard are in the constants block `Guard` of `CrossingMeasurement.cs`.)

Each scenario crosses the border east (A to B) and west (B to A), once per session, 10 times each way in the full fixture:

| Scenario | What it does | Starts |
| --- | --- | --- |
| walk | the viewer's walk (`AGENT_CONTROL_AT_POS`), 3.84 m/s | 20 m before the border on the bridge lane (y 122), to 14 m past it |
| run | Always Run and `AGENT_CONTROL_FAST_AT`, 7.68 m/s | 30 m before, to 16 m past |
| fly | the fly flag and forward, after climbing about 8 s | 60 m before, to 25 m past |
| fly boosted | the same with Always Run on, which is what a viewer's boost is (the `SetAlwaysRun` message; the region's flight does not use it: 15.36 m/s with or without, in both directions, see "The fly boost") and `AGENT_CONTROL_FAST_AT`, which the viewer sets with every forward key | 90 m before, to 30 m past |
| jump | running, with the jump key (`AGENT_CONTROL_UP_POS`) pressed 3 m before the line so that the avatar is in the air at it | 14 m before, to 14 m past |
| vehicle 5, 10, 20, 40 m/s | an avatar seated on `tests/Halcyon.ViewerTests/crossing-vehicle.lsl` in a box: a hovering sled (vehicle type sled, buoyancy 1, a held hover height, rotation locked) that, when an avatar sits, waits 1.5 s and holds the speed along its x axis with `VEHICLE_LINEAR_MOTOR_DIRECTION`. The speed is the motor's own: the scripted push the brief allowed for speeds a viewer's keys cannot reach | 3.5 times the speed plus 10 m before the border (at least 25 m), 5 m above the ground in the lane y 112, which is clear of the world's objects |
| vehicle at an angle | 20 m/s at 30 degrees to the border | 80 m before, 46 m to the side |

What is recorded for each is the viewer's list of updates (`Recorder`): the time each arrived on the viewer's clock, the region that sent it, the position and the velocity, for the avatar (or, when it is seated, for the vehicle,
because a seated avatar's own position is relative to the seat; its update times and regions are kept as well). `CrossingAnalysis` (`tests/Halcyon.ViewerTests/CrossingAnalysis.cs`, with unit tests in `CrossingAnalysisTests`) computes:

- **border time**: when the body passed the border line, by the last update from the region it left and its velocity;
- **pop**: the largest difference between an update's position and the one predicted from the update before it (position plus velocity times the time between their arrivals), over the updates from 1 s before to 3 s after the border;
  this is what a viewer that walks its avatar on the last velocity shows when the next update lands. The *steady pop* (the same measure far from the border) is in the artifact, to read the crossing's against: at 40 m/s the
  vehicle's own steady pop is about 0.5 m, because it sends an update a second;
- **dip**: the height held away from the border minus the lowest height in the window;
- **speed change**: the horizontal speed the viewer has 0.5 s after the border minus 0.5 s before it;
- **border to first update**: from the border to the first update sent by the region entered (about zero when that region spoke first);
- **longest gap**: the longest time between two updates in the window. A body moving steadily is sent no updates (the viewer extrapolates), so for an avatar on foot this is the steady rhythm and says nothing; for a vehicle the steady rhythm is one a second;
- **out of order and repeated updates**, **border passes** (more than one is a bounce back) and the outcome.

The outcome of a crossing is one word: `clean`, `fell through` (below the floor), `stuck at the border`, `bounced back`, `crossed but the new region never sent an update`, `left behind` (the viewer's own region is not the one entered),
`vehicle crossed, avatar left behind`, `returned home or teleported`, `disconnected`, `no updates` or `harness failed`. The regions' own timing of the same crossing (the `[CROSSING]` lines in their logs, by the agent's or object's id) is
read into the table next to it. Written, by each fixture on its own (there is no table of the whole run), to `artifacts/crossing/<time>/<fixture>/`: `table.md`, `runs.txt` (each crossing's numbers and the server's phases), `runs.csv`, and `series/` (every update of every crossing).

### The baseline

Stage 63a measured 360 crossings (three runs on 2026-11-22: two of 4 each way on a quiet machine, loads 2.11 and 2.19, which set the limits of the guard, and one of 10 each way that started at a load of 22, inside every limit): **all clean**, with the limits below.
Stage 63a2 fixed the run state and the flight towards -x (see "What the first measurement found") and measured again, so **this is the corrected baseline**: one run of the whole fixture, **4 crossings each way per scenario**, 8 per scenario, with a
harness that sends what a viewer sends (every forward key with `FAST_AT`, the boost as Always Run). It started at `/proc/loadavg` 3.06 after a wait of 120 s for a quiet machine; **another worktree's viewer tests ran during it**, and the load at the vehicle
10, 20 and 40 m/s crossings was 3 to 37 (the last column; every crossing's load is in `runs.csv`), so the vehicle rows are a witness of the spread and not a quiet baseline: they are inside the 63a limits all the same. (min / median / max)

| scenario | crossings | outcomes | pop m | dip m | speed at the border m/s | speed change m/s | border to first update s | longest gap in window s | viewer_arrival ms | load at the crossing |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| walk | 8 | 8 clean | 0.06 / 0.14 / 0.17 | 0.00 / 0.00 / 0.00 | 3.84 / 3.84 / 3.84 | +0.00 / +0.00 / +0.00 | 0.033 / 0.039 / 0.049 | 4.88 / 4.89 / 4.89 | 1.1 / 1.2 / 1.4 | 2.4 to 5.3 |
| run | 8 | 8 clean | 0.17 / 0.27 / 0.30 | -0.20 / -0.20 / 0.00 | 7.68 / 7.68 / 7.68 | +0.00 / +0.00 / +0.00 | 0.020 / 0.036 / 0.065 | 3.26 / 3.56 / 3.62 | 1.1 / 1.2 / 1.4 | 1.4 to 3.0 |
| fly | 8 | 8 clean | 0.42 / 0.48 / 0.62 | -0.46 / 0.00 / 0.00 | 15.36 / 15.36 / 15.36 | +0.00 / +0.00 / +0.00 | 0.007 / 0.041 / 0.065 | 3.41 / 3.54 / 3.56 | 1.1 / 1.4 / 5.7 | 1.3 to 2.9 |
| fly boosted | 8 | 8 clean | 0.50 / 0.52 / 0.91 | -1.38 / 0.00 / 0.00 | 15.36 / 15.36 / 15.36 | +0.00 / +0.00 / +0.00 | 0.013 / 0.026 / 0.064 | 1.93 / 2.64 / 5.52 | 1.1 / 1.2 / 1.6 | 0.8 to 3.4 |
| jump | 8 | 8 clean | 0.49 / 0.72 / 0.97 | 0.00 / 0.00 / 0.00 | 7.68 / 7.68 / 7.68 | +0.00 / +0.00 / +0.00 | 0.008 / 0.028 / 0.053 | 1.08 / 1.18 / 1.20 | 1.1 / 1.4 / 5.2 | 2.1 to 3.8 |
| vehicle 5 m/s | 8 | 8 clean | 0.04 / 0.08 / 0.11 | 0.00 / 0.00 / 0.00 | 4.97 / 4.97 / 4.98 | +0.00 / +0.00 / +0.01 | 0.000 / 0.009 / 0.018 | 0.57 / 0.94 / 0.97 | 1.1 / 1.2 / 1.7 | 2.5 to 4.7 |
| vehicle 10 m/s | 8 | 8 clean | 0.13 / 0.16 / 0.21 | 0.00 / 0.00 / 0.00 | 9.78 / 9.85 / 9.87 | +0.07 / +0.10 / +0.17 | 0.003 / 0.027 / 0.103 | 0.84 / 0.96 / 1.00 | 1.3 / 1.6 / 6.7 | 3.2 to 19.7 |
| vehicle 20 m/s | 8 | 8 clean | 0.23 / 0.27 / 0.49 | 0.00 / 0.00 / 0.00 | 19.30 / 19.41 / 19.55 | +0.30 / +0.43 / +0.53 | 0.009 / 0.022 / 0.051 | 0.96 / 0.97 / 0.97 | 1.1 / 1.2 / 3.6 | 11.6 to 35.0 |
| vehicle 40 m/s | 8 | 8 clean | 0.56 / 0.71 / 0.98 | 0.00 / 0.00 / 0.00 | 38.23 / 38.63 / 39.00 | +0.59 / +0.93 / +1.36 | 0.005 / 0.015 / 0.047 | 0.96 / 0.96 / 0.97 | 1.1 / 1.2 / 1.5 | 5.8 to 36.6 |
| vehicle 20 m/s at 30 degrees | 8 | 8 clean | 0.11 / 0.20 / 0.29 | 0.00 / 0.00 / 0.00 | 19.58 / 19.74 / 19.79 | +0.10 / +0.16 / +0.32 | 0.007 / 0.027 / 0.043 | 0.94 / 0.96 / 0.99 | 1.1 / 1.4 / 5.5 | 1.6 to 4.0 |

What changed from 63a: **running and jumping keep their speed** (7.68 m/s before and after, in all 16; it was 7.68 to 3.84), **a flier goes at 15.36 m/s in both directions, boosted or not** (it was 15.36 east and 30.72 west), so the flying pops are smaller than 63a's. The
regions' side of these 80 crossings (the debug lines, the median of each phase, in milliseconds; an avatar and a seated avatar alike): `prepare` 16 to 18 (the checks, `Suspend()` of the physics, `PauseUpdatesAndFlush` of the circuit; 0.4 to 124 over the runs), `child_update` 1.3,
`handoff` 0.5, `finish` 0.1, and in the region entered `receive` 0, `viewer_arrival` 1.2, `upgrade` 0.2 to 0.3: **a crossing takes the leaving region about 18 ms in all (2 to 32; a seated one, 5 to 142)**. **That is on loopback, with one
viewer, in two regions on one machine: the best case of the regions' own work.** Where the time goes is `prepare`, the stop of the avatar's traffic and physics, not any wait on the neighbour or the viewer. What a network does is in "Latency".

### The guard

The `CrossingSmoothness...Tests` fixtures assert, for every scenario that is clean today, that every crossing is clean and within its limits: the largest pop, the largest dip (0.35 m, the bound of `CrossingBridgeTests`), the largest
change of speed, the longest time from the border to the first update of the new region and, for a vehicle, the longest gap; no update out of order. A limit is **1.5 times the largest value any quiet-baseline crossing had, plus a floor**
(0.3 m, 0.3 m/s, 0.1 s, 0.3 s). The constants are in the block `Guard` of `CrossingMeasurement.cs` with the baseline beside each. The limits:

```
// fly: 16 crossings; largest pop 1.85 m, dip 0.00 m, speed change 1.54 m/s, border to first update 0.061 s, gap 3.568 s
public static readonly Limits Fly = new Limits(3.10, 0.35, 2.65, 0.20, double.NaN);
// fly boosted: 16 crossings; largest pop 1.31 m, dip 0.00 m, speed change 1.08 m/s, border to first update 0.057 s, gap 5.274 s
public static readonly Limits FlyBoosted = new Limits(2.30, 0.35, 1.95, 0.19, double.NaN);
// jump: 16 crossings; largest pop 0.80 m, dip 0.00 m, speed change 3.84 m/s, border to first update 0.065 s, gap 1.583 s
public static readonly Limits Jump = new Limits(1.50, 0.35, double.NaN, 0.20, double.NaN);
// run: 16 crossings; largest pop 0.43 m, dip 0.00 m, speed change 3.84 m/s, border to first update 0.084 s, gap 3.636 s
public static readonly Limits Run = new Limits(0.95, 0.35, double.NaN, 0.23, double.NaN);
// vehicle 10 m/s: 16 crossings; largest pop 0.28 m, dip 0.00 m, speed change 0.18 m/s, border to first update 0.120 s, gap 0.997 s
public static readonly Limits Vehicle10 = new Limits(0.75, 0.35, 0.60, 0.29, 1.80);
// vehicle 20 m/s: 16 crossings; largest pop 0.52 m, dip 0.00 m, speed change 0.70 m/s, border to first update 0.039 s, gap 0.994 s
public static readonly Limits Vehicle20 = new Limits(1.10, 0.35, 1.35, 0.16, 1.80);
// vehicle 40 m/s: 16 crossings; largest pop 0.97 m, dip 0.00 m, speed change 1.45 m/s, border to first update 0.052 s, gap 0.994 s
public static readonly Limits Vehicle40 = new Limits(1.80, 0.35, 2.50, 0.18, 1.80);
// vehicle 5 m/s: 16 crossings; largest pop 0.10 m, dip 0.00 m, speed change 0.01 m/s, border to first update 0.039 s, gap 0.996 s
public static readonly Limits Vehicle5 = new Limits(0.45, 0.35, 0.35, 0.16, 1.80);
// vehicle 20 m/s at 30 degrees: 16 crossings; largest pop 0.42 m, dip 0.00 m, speed change 0.35 m/s, border to first update 0.051 s, gap 0.999 s
public static readonly Limits VehicleAngled = new Limits(0.95, 0.35, 0.85, 0.18, 1.80);
// walk: 16 crossings; largest pop 0.23 m, dip 0.00 m, speed change 0.00 m/s, border to first update 0.077 s, gap 4.923 s
public static readonly Limits Walk = new Limits(0.65, 0.35, 0.30, 0.22, double.NaN);
```

A 400 ms delay put into the source's handoff, as a test of the guard, made a walk fail with a pop of 1.6 m (limit 0.65) and 0.48 s from the border to the first update (limit 0.22); it was taken out again. The pop of an avatar or a
vehicle in flight carries the harness's own scheduling noise (60 ms of the viewer's clock is 1.8 m at 30 m/s), which is why the flying limits are wide. **Speed change** was not guarded for running and jumping in 63a, because a runner dropped to walking
speed at the border; since the fix of 63a2 both are guarded at the floor, 0.3 m/s, over a baseline of 0.00 (their two `[Explicit]` characterisations are gone). A guard also holds **the speed at the border to a range of about 5 per cent
either side of the speed the region gives**: 3.4 to 4.3 m/s for walking, 7.1 to 8.3 for running and jumping, 14.4 to 16.4 for flying with or without the boost. It is what would have caught a flier going at twice its speed in one direction.
The 63a limits of the flying scenarios (pop, speed change) come from runs in which a flier going west went at 30.7 m/s and had larger pops; they were not tightened when the speed came back to 15.36 m/s.

## What the first measurement found, and what became of it (stage 63a2)

Stage 63a listed two oddities; the owner asked for both to be fixed or explained. Both are now understood.

### A running avatar dropped to walking speed at the border (fixed)

`ScenePresence.AddToPhysicalScene` made a new `JoltCharacter` for the root agent and never gave it the run state, which lives on the presence (`m_setAlwaysRun`: the child agent update sets it from `AgentData.AlwaysRun`, and a `SetAlwaysRun`
message can arrive before there is a character). A new character walks. The fix is one line in that function, so every path that makes a character has it (a crossing, a teleport in, standing up from a seat, the restore after a failed crossing).
A test of the presence checks it (`AvatarPhysicsStateTests`). The state a new character could lack was checked one by one; what else the function leaves to the next `AgentUpdate` or does not carry is listed here:

| State | Carried to the new character |
| --- | --- |
| flying | yes: `AddToPhysicalScene(isFlying)` |
| velocity | yes: the character starts at the presence's velocity |
| rotation, height, constant forces | yes |
| always run | **was not; now it is** |
| the air brakes (the stop control), the flying flag from the controls, force fly and no fly | no, and need not be: `HandleAgentUpdate` sets them from the controls on the avatar's first update after the crossing (`m_newPhysActorNeedsUpdate` forces that update) |
| the sit state | not a character's state: a seated avatar has no character |
| a speed modifier (`SpeedModifier`) | set only for a bot, which never crosses |

**What a real viewer does is gentler than the harness showed.** The viewer sends `SetAlwaysRun` again when it receives `AgentMovementComplete` (`process_agent_movement_complete`, `LLAgent::sendWalkRun`, in all three target viewers), so with the bug a
resident who ran across a border walked for about one round trip and then ran again; the headless client does not send it, which is why the harness saw the walking speed stay until the end. The fix removes the slow stretch altogether.

### An avatar flying west went at twice its speed (fixed; a server bug)

The 63a baseline had a flier at 15.4 m/s going east and 30.7 m/s going west, boosted or not. The cause was in the physics, not in the harness and not in the viewer's controls: a trace of the region showed the control code asking for 15.36 m/s in
both directions (`AddNewMovement`: the 3.84 m/s of walking times 4 for a flier), and `JoltCharacter` moving the avatar by twice what it asked for towards -x. `AddAvatarsTouched` takes the contacts the Jolt controller has at the end of a
move and, for each that is another avatar, records a hit so that the touch lasts; `ProcessHits` pushes an avatar that was walked into by the mover's move. It never asked whether the contact was **the avatar's own inner body**: that body sits where the
controller is, so the contact is a deep overlap whose direction Jolt picks arbitrarily, and this one points towards -x. The avatar was therefore "walking into itself" whenever it moved towards -x: it was pushed by its own move
once more on the next step (`_pushedBy`), twice the distance and the speed (`vColl` was exactly one more step in the trace). Why the contact is kept only towards -x was not taken further than that the direction of such a deep overlap is arbitrary (the contact normal was (-0.999, 0.048, 0) in the region and (-0.79, -0.61, 0) in the physics test);
a walker and a runner on the ground were not seen to be affected, in the harness or in a physics test. The avatar now skips its own body. A physics test flies an avatar east and west from the same place and compares the first second (it was 12.68 m west against 12.05 m east before the fix, and the extra is one step). The guards of the flying scenarios now include the speed at the border (15.36 m/s, in both directions).

### The fly boost (the region does not apply one; the harness asked the wrong way; the question for the owner is below)

How a viewer asks (read in `llagent.cpp` of Firestorm, Cool VL Viewer and Kokua, the same in all three): **every forward key sets `AGENT_CONTROL_AT_POS | AGENT_CONTROL_FAST_AT`** (`LLAgent::moveAt`; `moveUp` sets `FAST_UP` the same way), whatever
the speed; **running, and a boost, is not a control flag at all but the `SetAlwaysRun` message** (`LLAgent::sendWalkRun`: the Always Run setting, or the temporary run of the Shift key and of a double tap), sent when it changes and again at each
region change. The viewer scales nothing itself. So a boost in flight is "Always Run on while flying".

What the region does with it: `ScenePresence.AddNewMovement` multiplies the 3.84 m/s of walking by 4 for a flier, with or without a run state; `JoltCharacter.VTargetWithRunAndRamp` doubles the target only for an avatar that is running **and not flying**.
The `FAST_*` flags are not read anywhere. So **the region gives a flier 15.36 m/s however it is asked: a boost is not applied**, as designed in the code Halcyon took over (a walker 3.84, a runner 7.68, a flier 15.36).

The harness (63a) sent only `FAST_AT` and left Always Run off, so its "boost" asked for nothing a viewer ever sends. It now sends what the viewer sends (Always Run on while flying, and `FAST_AT`/`FAST_UP` with every key); the result is the
same 15.36 m/s, in both directions, which is what the code says. Whether **Second Life** gives a flier more with run on is not something the viewers' source tells (the viewer only sends the state); what Second Life gives a flier with run on is not known here (Recalled at best, not verified), and the owner's own check settles it (the question in [viewer-validation.md](viewer-validation.md)). If SL does boost, the change is one line in `VTargetWithRunAndRamp` and
`AddNewMovement` plus a guard; the target speed is the thing to learn from SL, so nothing was changed without it.

## Latency

The 63a harness is on loopback, so the window in which nobody simulates the avatar (steps 3 to 9 above) is as short as it can be. Stage 63a2 gave the harness a network. **How it is done: a delay hook in the test client**
(`CrossingLatency`, in `tests/Halcyon.ViewerTests/`), not a proxy: LibreMetaverse 3.3.0 connects to the addresses the regions announce (login response, event queue), so a relay would have to rewrite them and the regions' own HTTP traffic would pass it too.
With a one-way delay of *L* (and optional jitter, uniform, plus or minus):

- the client's **AgentUpdates leave *L* late**, in order, with the controls as they were when they were made, and **go to the region the viewer thinks it is in**: the old one until the new region's `AgentMovementComplete` has reached it (as `LLAgent::sendMessage` does);
- `CrossedRegion` reaches the client *L* late, and the client's answer, a `CompleteAgentMovement` that LibreMetaverse sends from inside its handler, reaches the new region *L* after that: LibreMetaverse's handler is a private method that the harness takes off the event and calls after the delay
  (the library runs each event's callbacks on a pool thread of their own, so a callback of ours cannot hold the library's back);
- what the regions send over UDP is not held but **stamped** *L* later, the time a viewer would have had it.

Not modelled: the acknowledgements and resends of the UDP circuits, the capability requests, a delay that differs between the regions, and loss. Run it with `HALCYON_CROSSING_LATENCY_MS` (default `0,50,100`), `HALCYON_CROSSING_JITTER_MS`, `HALCYON_CROSSING_LATENCY_REPETITIONS` (3 each way)
and `HALCYON_CROSSING_LATENCY_SCENARIOS` (for example `walk,fly`); it is `[Explicit]` and asserts only that the harness ran. The guards stay at 0 ms.

**The result** (2026-11-22; 3 crossings each way per cell; min / median / max; the load at each crossing is in the last column; **the 50 ms rows of walking, running and flying were measured again on a quiet machine because the first run of them was at a load of 12 to 32**, the table has the second):

| scenario | one-way ms | crossings | outcomes | pop m | dip m | speed change m/s | border to first update s | longest gap in window s | viewer_arrival ms | not simulated (est.) ms | load |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| walk | 0 | 6 | 6 clean | 0.13 / 0.16 / 0.21 | 0.00 / 0.00 / 0.00 | +0.00 / +0.00 / +0.00 | 0.019 / 0.061 / 0.088 | 4.86 / 4.92 / 4.93 | 1 / 2 / 7 | 3 / 4 / 48 | 2.3 to 4.3 |
| walk | 50 | 6 | 6 clean | 0.12 / 0.15 / 0.17 | 0.00 / 0.00 / 0.00 | +0.00 / +0.00 / +0.00 | 0.151 / 0.157 / 0.187 | 4.98 / 5.00 / 5.03 | 102 / 104 / 109 | 104 / 110 / 147 | 3.4 to 6.5 |
| walk | 100 | 6 | 6 clean | 0.10 / 0.18 / 0.27 | 0.00 / 0.00 / 0.00 | +0.00 / +0.00 / +0.00 | 0.224 / 0.267 / 0.311 | 5.09 / 5.12 / 5.15 | 202 / 202 / 214 | 203 / 204 / 258 | 1.3 to 1.8 |
| run | 0 | 6 | 6 clean | 0.25 / 0.31 / 0.46 | -0.20 / -0.03 / 0.00 | +0.00 / +0.00 / +0.00 | 0.014 / 0.052 / 0.070 | 2.85 / 3.32 / 3.62 | 1 / 1 / 2 | 3 / 3 / 5 | 1.5 to 7.6 |
| run | 50 | 6 | 6 clean | 0.23 / 0.31 / 0.46 | -0.20 / -0.20 / -0.01 | +0.00 / +0.00 / +0.00 | 0.125 / 0.143 / 0.155 | 3.36 / 3.69 / 3.71 | 101 / 102 / 103 | 103 / 103 / 109 | 3.3 to 5.4 |
| run | 100 | 6 | 6 clean | 0.25 / 0.36 / 0.60 | -0.20 / 0.00 / 0.00 | +0.00 / +0.00 / +7.68 | 0.215 / 0.249 / 0.266 | 3.49 / 3.67 / 3.82 | 201 / 201 / 204 | 203 / 203 / 205 | 1.1 to 2.8 |
| fly | 0 | 6 | 6 clean | 0.53 / 0.56 / 0.90 | -55.91 / -0.46 / 0.00 | +0.00 / +0.00 / +0.00 | 0.012 / 0.030 / 0.046 | 1.72 / 2.88 / 3.53 | 1 / 1 / 4 | 3 / 3 / 8 | 6.4 to 9.5 |
| fly | 50 | 6 | 6 clean | 0.26 / 0.57 / 0.68 | -2.78 / 0.00 / 0.00 | +0.00 / +0.00 / +0.00 | 0.113 / 0.145 / 0.169 | 1.70 / 3.64 / 3.69 | 101 / 101 / 102 | 103 / 103 / 104 | 1.7 to 3.1 |
| fly | 100 | 6 | 6 clean | 0.40 / 0.53 / 0.96 | -2.80 / 0.00 / 0.00 | +0.00 / +0.00 / +0.00 | 0.229 / 0.237 / 0.266 | 3.73 / 3.76 / 3.76 | 201 / 201 / 204 | 203 / 203 / 205 | 0.7 to 2.4 |
| vehicle 10 m/s | 0 | 6 | 6 clean | 0.11 / 0.22 / 0.24 | 0.00 / 0.00 / 0.00 | +0.06 / +0.11 / +0.18 | 0.000 / 0.036 / 0.115 | 0.96 / 0.96 / 0.97 | 1 / 1 / 5 | 2 / 3 / 9 | 4.6 to 10.5 |
| vehicle 10 m/s | 50 | 6 | 6 clean | 0.09 / 0.16 / 0.23 | 0.00 / 0.00 / 0.00 | +0.06 / +0.11 / +0.20 | 0.000 / 0.027 / 0.093 | 0.96 / 0.96 / 0.97 | 101 / 101 / 102 | 102 / 103 / 105 | 2.3 to 7.6 |
| vehicle 10 m/s | 100 | 6 | 6 clean | 0.14 / 0.19 / 0.24 | 0.00 / 0.00 / 0.00 | +0.07 / +0.10 / +0.18 | 0.009 / 0.041 / 0.096 | 0.96 / 0.96 / 0.99 | 201 / 201 / 205 | 203 / 203 / 206 | 1.1 to 2.2 |
| vehicle 20 m/s | 0 | 6 | 6 clean | 0.23 / 0.31 / 0.43 | 0.00 / 0.00 / 0.00 | +0.18 / +0.28 / +0.39 | 0.002 / 0.028 / 0.034 | 0.96 / 0.97 / 0.99 | 1 / 1 / 1 | 2 / 2 / 5 | 1.5 to 3.3 |
| vehicle 20 m/s | 50 | 6 | 6 clean | 0.19 / 0.29 / 0.38 | 0.00 / 0.00 / 0.00 | +0.24 / +0.54 / +0.59 | 0.009 / 0.031 / 0.060 | 0.96 / 0.97 / 0.99 | 101 / 101 / 101 | 102 / 103 / 103 | 0.8 to 1.8 |
| vehicle 20 m/s | 100 | 6 | 6 clean | 0.20 / 0.33 / 0.45 | 0.00 / 0.00 / 0.00 | +0.36 / +0.46 / +0.55 | 0.008 / 0.041 / 0.074 | 0.96 / 0.96 / 1.02 | 201 / 201 / 203 | 202 / 203 / 204 | 2.0 to 4.7 |
| vehicle 40 m/s | 0 | 6 | 6 clean | 0.47 / 0.62 / 0.88 | 0.00 / 0.00 / 0.00 | +0.46 / +0.70 / +1.12 | 0.000 / 0.017 / 0.034 | 0.96 / 0.96 / 1.00 | 1 / 1 / 4 | 2 / 2 / 5 | 0.8 to 2.5 |
| vehicle 40 m/s | 50 | 6 | 6 clean | 0.52 / 0.78 / 0.91 | 0.00 / 0.00 / 0.00 | +0.63 / +0.89 / +1.78 | 0.000 / 0.030 / 0.043 | 0.94 / 0.96 / 0.99 | 101 / 101 / 107 | 102 / 103 / 108 | 0.4 to 1.8 |
| vehicle 40 m/s | 100 | 6 | 6 clean | 0.33 / 0.53 / 0.65 | 0.00 / 0.00 / 0.00 | +0.43 / +0.77 / +1.25 | 0.000 / 0.010 / 0.042 | 0.91 / 0.97 / 1.00 | 201 / 201 / 202 | 202 / 203 / 203 | 2.0 to 4.0 |

**What changes, and what does not** (all 108 crossings of the table, and the 18 they replace, were clean):

- **`viewer_arrival` is two one-way delays plus a millisecond or two**: 1 to 2 ms at 0, 101 to 104 at 50, 201 to 202 at 100 (the event queue carries `CrossedRegion` to the viewer, the viewer's `CompleteAgentMovement` carries it back; on a real network add the long poll's own wait).
  `upgrade` is unchanged (0.2 to 0.3 ms): **the time nobody simulates the avatar is `viewer_arrival` and nothing else grows**. The estimate in the last-but-one column (`child_update + viewer_arrival + upgrade`) is 103 ms at 50 and 203 ms at 100.
  The regions' other phases do not move with latency; and `prepare`, the largest at 16 to 18 ms, is not about the viewer.
- **The viewer's view of the avatar stalls for the window and then continues**: from the border to the first update of the new region is 0.01 to 0.09 s at 0, 0.11 to 0.19 at 50 and 0.21 to 0.31 at 100 for an avatar (about two delays, plus the region's work), and the **avatar sitting on a vehicle** gets its first update from the
  new region 0.04 / 0.15 / 0.25 s (medians) after its vehicle passed the border at 0 / 50 / 100 ms, while the vehicle's own track does not change (it crosses by itself, before the avatar).
- **No glitch appears: the pop, the dip and the speed across the border do not grow with the delay.** Walking: pop 0.16, 0.15, 0.18 m (medians at 0, 50, 100); flying: 0.56, 0.57, 0.53 m; vehicles at 10, 20 and 40 m/s 0.2, 0.3 and 0.6 m at all three delays. **Why the window leaves no lag: the neighbour makes up for it.**
  `ScenePresence.MakeRootAgent` moves the avatar on by its velocity times the time since the child agent update (`_childAgentUpdateTime`, at most 3 s, `MAX_CROSSING_INTERP_SECS`; the result is kept inside the region so that it starts no second crossing). A trace of a flier at 100 ms: the child agent update put it at x = 0.44 m,
  and it was made a root 209 ms later at 3.95 m, 15.36 m/s times 0.229 s. So the unsimulated time is hidden **as long as the velocity was constant**; the cost is paid by anything that changes in the window (a turn, a stop, a jump, a wall, a keypress: **the viewer's controls in the window go to the region the avatar has left**, which ignores
  them, until the new region's `AgentMovementComplete` reaches the viewer), and the extrapolation is capped at 3 s. The harness's runs are steady motion; a crossing in which the resident stops or turns at the border is the case latency would show, and this harness does not do it.
- Running and walking at 100 ms: **one crossing of 18 on foot, a run west at 100 ms, had a stretch of 0.2 s right after arrival at twice its speed** (15.36 m/s, the same doubling as the flight bug), then 7.68 again; it was not seen in the 8 + 6 + 6 other running crossings, or in the physics test of a runner on the ground. Not explained:
  the cause of the flight doubling is fixed and the physics test of a runner passes, so this is another contact (another avatar's body or the avatar's own through a path other than `AddAvatarsTouched`); it is the first thing to look for if a runner's speed is seen to jump after a crossing.
- The pop of a flier at 0 ms has a **dip of -55.9 m** in one crossing and -2.8 m at 50 and 100: negative means the avatar rose in the window (the harness's climb, which ends when the avatar's height is reported, ended later), not a fall.

For stage 63b: what a better crossing would shorten is **`viewer_arrival`**, which is the network and cannot be shortened from the servers, and what it would improve is **the window's blindness**: the old region could keep simulating the avatar (and use the controls it receives) until the new region has it, or the viewer's controls could
be sent to the new region as soon as it is told of it. The viewers' behaviour (`process_crossed_region` sends `CompleteAgentMovement` at once; the controls keep going to the old region until `AgentMovementComplete`) is in "What the viewers do at a border".

## Known limits

Found by stage 63a and still open (the run state and the fly boost, the other two findings, are in "What the first measurement found"):

1. **A vehicle that moves steadily is sent to the viewer once a second** (the gap column: 0.96 to 1.02 s). Between updates the viewer extrapolates, and at 40 m/s the vehicle's own pop is 0.5 m (largest 1.0 m at the crossing). This
   is the region's normal update rule, not the crossing's; it is why a crossing's own error cannot be told from a steady one below about 0.5 m at that speed.
2. **The harness at 0 ms is the best case** ("Latency" has the others). On loopback the viewer's `CompleteAgentMovement` reaches the neighbour 1.2 ms after the child agent update is accepted (`viewer_arrival`): on a network that is the event queue's long poll plus one
   round trip, tens to hundreds of milliseconds during which the avatar's physics is stopped in the region it left and not yet running in the one it enters (steps 3 to 9 above), and the viewer's own controls still go to the region it left.
   The viewers extrapolate for at most one second, so a stall under that is hidden and a longer one stops the avatar. The latency mode shows the shape of it; `viewer_arrival` in the metrics, on a real grid, gives the number.
3. **One crossing per session**, because LibreMetaverse 3.3.0 does not always complete the second or third crossing of a session: two crossings in a row (a vehicle crossing a corner, a long ride) are not measured.
4. **What the eye sees is not measured**: the animation, the camera, a physical vehicle against the other side's collision. `docs/viewer-validation.md`, "Brief 63" and "Brief 63a2", is the owner's check.

### Candidate causes to test in stage 63b

- The avatar's physics is suspended in the leaving region from `prepare` (`Suspend()`) until the viewer's `CompleteAgentMovement` makes it a root agent in the next (`AddToPhysicalScene`): nothing simulates it for
  `child_update + handoff + viewer_arrival + upgrade`. The measure is `viewer_arrival`; "Latency" has it at 0, 50 and 100 ms one way (about two delays), and the neighbour's dead reckoning in `MakeRootAgent` that hides it for steady motion.
- `prepare` is the largest server-side phase (14 to 20 ms: `PauseUpdatesAndFlush`, awaited). A pre-warmed neighbour would not shorten it; ending the pause earlier might.
- (Done in 63a2: the run state, and the check of what else a new `JoltCharacter` is not given; the table is in "What the first measurement found".)
- The one-second update rhythm of a steady vehicle (item 1): the first update of the new region is a full update, and a viewer's extrapolated position is replaced by it (the pop).
- Controls sent to the old region while the avatar is already in the new one (the viewer's `LLAgent::sendMessage` goes to the region it was in until `AgentMovementComplete`): the new region has the last controls from the child
  agent update, the old one has none to use.
- A vehicle with an avatar waits for the object first (the seated avatar's `prepare` covers it) and then sends the avatar: two serial crossings, the second after the first has finished.
