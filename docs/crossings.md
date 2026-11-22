# Region crossings

How an avatar, or an object with an avatar on it, crosses from one region to the next in Halcyon, what the region measures of it, how a crossing is checked for smoothness
from a viewer's side, and the limits found. Handoff brief 63 stage 63a wrote the measurement; stages 63b (a design for making crossings smoother) and 63c are not done.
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

`CrossingSmoothnessTests` (`tests/Halcyon.ViewerTests/`) is the check that tells how smooth a crossing is and fails when it gets worse. It is a measurement fixture on the two regions of the seed world (the same archives
as `CrossingBridgeTests`, in a world of its own, script crossing on), so it needs Docker like the other viewer tests: `mise run test:viewer`, or alone:

```sh
mise exec -- dotnet test tests/Halcyon.ViewerTests --filter "FullyQualifiedName~CrossingSmoothnessTests" --logger "console;verbosity=detailed"
HALCYON_CROSSING_REPETITIONS=3 ...   # fewer repetitions (default 10 each way) for a look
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

(The numbers in this section are the measured baseline of handoff brief 63 stage 63a; the thresholds of the guard are in the constants block `Guard` of `CrossingSmoothnessTests.cs`.)

Each scenario crosses the border east (A to B) and west (B to A), once per session, 10 times each way in the full fixture:

| Scenario | What it does | Starts |
| --- | --- | --- |
| walk | the viewer's walk (`AGENT_CONTROL_AT_POS`), 3.84 m/s | 20 m before the border on the bridge lane (y 122), to 14 m past it |
| run | Always Run and `AGENT_CONTROL_FAST_AT`, 7.68 m/s | 30 m before, to 16 m past |
| fly | the fly flag and forward, after climbing about 8 s | 60 m before, to 25 m past |
| fly boosted | the same with `AGENT_CONTROL_FAST_AT` held, the viewer's boost: **the region gives the same speed with or without it** (15.4 m/s east; 30.7 m/s west, in both: not explained, see "Known limits") | 90 m before, to 30 m past |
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
read into the table next to it. Written to `artifacts/crossing/<time>/`: `table.md`, `runs.txt` (each crossing's numbers and the server's phases), `runs.csv`, and `series/` (every update of every crossing).

### The baseline

Three runs of the whole fixture on 2026-11-22: two of **4 crossings each way per scenario** that started with `/proc/loadavg` 2.11 and 2.19 and no other viewer test running on the machine (the baseline of the limits below), and one of
**10 each way** that started at a load of 22 because another worktree's tests were running (the load of each crossing is in `runs.csv`; it ranged from 0.2 to 37), which is a witness of the spread: **every number of it is inside the
limits derived from the quiet runs**. The pooled result, 36 crossings per scenario (min / median / max):

| scenario | crossings | outcomes | pop m | dip m | speed change m/s | border to first update s | longest gap in window s |
| --- | --- | --- | --- | --- | --- | --- | --- |
| walk | 36 | 36 clean | 0.06 / 0.14 / 0.23 | 0.00 / 0.00 / 0.00 | +0.00 / +0.00 / +0.00 | 0.010 / 0.044 / 0.077 | 4.85 / 4.89 / 4.92 |
| run | 36 | 36 clean | 0.10 / 0.25 / 0.43 | -0.20 / -0.01 / 0.00 | -3.84 / -3.84 / -3.84 | 0.016 / 0.045 / 0.085 | 3.26 / 3.59 / 3.64 |
| fly | 36 | 36 clean | 0.42 / 0.58 / 1.85 | 0.00 / 0.00 / 0.00 | -0.96 / +0.00 / +1.54 | 0.000 / 0.033 / 0.061 | 0.15 / 1.88 / 3.57 |
| fly boosted | 36 | 36 clean | 0.43 / 0.57 / 1.31 | 0.00 / 0.00 / 0.00 | -1.54 / +0.00 / +1.08 | 0.000 / 0.029 / 0.059 | 0.28 / 1.37 / 5.52 |
| jump | 36 | 36 clean | 0.49 / 0.61 / 0.80 | 0.00 / 0.00 / 0.00 | -3.84 / -3.84 / -3.84 | 0.003 / 0.022 / 0.065 | 1.11 / 1.21 / 1.59 |
| vehicle 5 m/s | 36 | 36 clean | 0.03 / 0.07 / 0.17 | 0.00 / 0.00 / 0.00 | +0.00 / +0.00 / +0.01 | 0.000 / 0.010 / 0.039 | 0.64 / 0.91 / 1.00 |
| vehicle 10 m/s | 36 | 36 clean | 0.08 / 0.16 / 0.38 | 0.00 / 0.00 / 0.00 | +0.05 / +0.09 / +0.22 | 0.000 / 0.028 / 0.120 | 0.78 / 0.96 / 1.00 |
| vehicle 20 m/s | 36 | 36 clean | 0.18 / 0.33 / 0.52 | 0.00 / 0.00 / 0.00 | +0.18 / +0.29 / +0.70 | 0.000 / 0.021 / 0.044 | 0.96 / 0.97 / 0.99 |
| vehicle 40 m/s | 36 | 36 clean | 0.37 / 0.68 / 0.97 | 0.00 / 0.00 / 0.00 | +0.46 / +0.73 / +1.45 | 0.000 / 0.029 / 0.053 | 0.96 / 0.96 / 1.02 |
| vehicle 20 m/s at 30 degrees | 36 | 36 clean | 0.13 / 0.26 / 0.44 | 0.00 / 0.00 / 0.00 | +0.09 / +0.20 / +0.37 | 0.000 / 0.019 / 0.059 | 0.84 / 0.96 / 1.00 |

All 360 crossings were **clean**: nothing fell through, stuck, bounced back, was returned home, disconnected or left the vehicle or the avatar behind. **That is on loopback, with one viewer, in two regions on one machine**: the viewer's
round trip to the regions is under a millisecond, so what the harness measures is the best case of the regions' own work. The regions' side of the same crossings (their debug lines, the median of each phase):
`prepare` 14 to 20 ms (the checks, `Suspend()` of the physics and `PauseUpdatesAndFlush` of the circuit), `child_update` 1.1 to 1.4 ms, `handoff` 0.5 to 0.8 ms, `finish` 0.1 ms, and in the region entered `receive` 0 ms,
`viewer_arrival` 1.2 ms, `upgrade` 0.2 to 0.3 ms: **a crossing takes the leaving region about 16 to 22 ms in all, and the first crossings after a region starts 100 to 180 ms** (code not yet compiled by the JIT). **Where the time
goes is `prepare`**, which is the stop of the avatar's traffic and physics, not any wait on the neighbour or the viewer.

### The guard

`CrossingSmoothnessTests` asserts, for every scenario that is clean today, that every crossing is clean and within its limits: the largest pop, the largest dip (0.35 m, the bound of `CrossingBridgeTests`), the largest
change of speed, the longest time from the border to the first update of the new region and, for a vehicle, the longest gap; no update out of order. A limit is **1.5 times the largest value any quiet-baseline crossing had, plus a floor**
(0.3 m, 0.3 m/s, 0.1 s, 0.3 s). The constants are in the block `Guard` of the fixture with the baseline beside each. The limits:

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
vehicle in flight carries the harness's own scheduling noise (60 ms of the viewer's clock is 1.8 m at 30 m/s), which is why the flying limits are wide. **Speed change is not guarded for running and jumping**, because they are
not clean (below): `RunningKeepsItsSpeedAcrossTheBorder` and `JumpingIntoTheBorderKeepsItsSpeed` are `[Explicit]` characterisations that print the numbers and assert only that the harness ran, and become guards (a speed change
under 0.3 m/s) when the cause is fixed.

## Known limits

Found by this stage, not fixed (it adds measurement, not behaviour):

1. **A running avatar drops to walking speed at the border: 7.68 to 3.84 m/s in all 36 runs and all 36 running jumps, 0.1 to 0.2 s after the border, and it stays at walking speed** until the resident presses run again. Cause, from the
   code (read, not yet proved by a fix): the avatar's run state is carried across (`AgentData.AlwaysRun`, set in `ScenePresence.ChildAgentDataUpdate2`), but `ScenePresence.AddToPhysicalScene` makes a new `JoltCharacter` for the root
   agent and never gives it `m_setAlwaysRun`, whose `SetAlwaysRun` defaults to false. The animation (`GetMovementAnimation` reads `m_setAlwaysRun`) keeps saying RUN while the avatar walks. The fix looks like one line;
   it is stage 63c's or the owner's to take.
2. **The viewer's fly boost is not honoured**: flying with `AGENT_CONTROL_FAST_AT` held gives the same speed as without it (15.4 m/s east). Flying west, both gave 30.7 m/s, which no setting of the harness explains; it is the same
   factor as running (8 times walking against 4). The table keeps each direction's speed in its series. Speeds above 30 m/s are reached by the vehicle (a motor, not a key).
3. **A vehicle that moves steadily is sent to the viewer once a second** (the gap column: 0.96 to 1.02 s). Between updates the viewer extrapolates, and at 40 m/s the vehicle's own pop is 0.5 m (largest 1.0 m at the crossing). This
   is the region's normal update rule, not the crossing's; it is why a crossing's own error cannot be told from a steady one below about 0.5 m at that speed.
4. **The harness is the best case.** On loopback the viewer's `CompleteAgentMovement` reaches the neighbour 1.2 ms after the child agent update is accepted (`viewer_arrival`): on a network that is the event queue's long poll plus one
   round trip, tens to hundreds of milliseconds during which the avatar's physics is stopped in the region it left and not yet running in the one it enters (steps 3 to 9 above), and the viewer's own controls still go to the region it left.
   The viewers extrapolate for at most one second, so a stall under that is hidden and a longer one stops the avatar. The harness cannot show this; `viewer_arrival` in the metrics, on a real grid, does.
5. **One crossing per session**, because LibreMetaverse 3.3.0 does not always complete the second or third crossing of a session: two crossings in a row (a vehicle crossing a corner, a long ride) are not measured.
6. **What the eye sees is not measured**: the animation, the camera, a physical vehicle against the other side's collision. `docs/viewer-validation.md`, "Brief 63", is the owner's check.

### Candidate causes to test in stage 63b

- The avatar's physics is suspended in the leaving region from `prepare` (`Suspend()`) until the viewer's `CompleteAgentMovement` makes it a root agent in the next (`AddToPhysicalScene`): nothing simulates it for
  `child_update + handoff + viewer_arrival + upgrade`. The first measure of that is `viewer_arrival` on a real network.
- `prepare` is the largest server-side phase (14 to 20 ms: `PauseUpdatesAndFlush`, awaited). A pre-warmed neighbour would not shorten it; ending the pause earlier might.
- The run state (item 1), and any other state the new `JoltCharacter` is not given (flying is: `AddToPhysicalScene(isFlying)`; the fly speed modifiers, the height, are to check).
- The one-second update rhythm of a steady vehicle (item 3): the first update of the new region is a full update, and a viewer's extrapolated position is replaced by it (the pop).
- Controls sent to the old region while the avatar is already in the new one (the viewer's `LLAgent::sendMessage` goes to the region it was in until `AgentMovementComplete`): the new region has the last controls from the child
  agent update, the old one has none to use.
- A vehicle with an avatar waits for the object first (the seated avatar's `prepare` covers it) and then sends the avatar: two serial crossings, the second after the first has finished.
