# Region crossings

How an avatar, or an object with an avatar on it, crosses from one region to the next in Halcyon, what the region measures of it, how a crossing is checked for smoothness
from a viewer's side, and the limits found. Handoff brief 63 stage 63a wrote the measurement; stages 63b (a design for making crossings smoother) and 63c are not done.
The sequence of avatar transit is also in [transit/avatar_transit_sequence.txt](transit/avatar_transit_sequence.txt), the developer notes of the InWorldz period; this page is read from the code as it is now.

## What a crossing is, step by step

An avatar on foot or flying (the avatar crossing; file names are under `src/Halcyon.Region/Framework/`):

1. **Before.** The viewer was told about each neighbour when it arrived (`EnableSimulator`, then `EstablishAgentCommunication` with the neighbour's seed capability), connected a circuit to it, and the neighbour keeps a **child
   agent** for it (`AvatarRemotePresences`, `Scenes/AvatarRemotePresences.cs`). The viewer sends its `AgentUpdate` to the region it is in (the root); the child agent receives what the root tells it.
2. **The edge.** Every physics update of a root avatar, `ScenePresence.CheckForBorderCrossing` (`Scenes/ScenePresence.cs`) asks where the avatar will be two physics steps (0.0312 s) from now at its velocity. Past
   the 256 m edge, with a neighbour known, it calls `CrossToNewRegion`, then `Scene.CrossWalkingOrFlyingAgentToNewRegion`, which starts a transit
   (`AvatarTransit/AvatarTransitController.TryBeginTransit`, an `OutboundCrossing`, fire and forget). An avatar sitting on a prim does not cross by itself: the object drags it (below). A bot never crosses.
3. **Prepare** (`SendStates/TransitBeginState`). The bounce-back is remembered (a failed crossing puts the avatar back inside the edge, 2 s of its own velocity back). The checks: the connection is `Established`, the avatar may
   leave (`CanExitRegion`), no connection to a neighbour is still being established. For a seated avatar, the wait for the object to exist in the neighbour. Then `TransitStage.SendBegin`: **the avatar's physics is suspended
   (`Suspend()`), the capability traffic paused, and the UDP updates paused and flushed** (`Connection/AvatarConnection.TransitStateChange`). From here nobody simulates the avatar until the neighbour has made it a root agent.
4. **Child presence** (`SendStates/SendAvatarState`). If the avatar has no presence in the neighbour yet it is made (`EstablishPresenceOnRegionLocked`); normally it has one already.
5. **Child agent update** (`SendChildAgentUpdate2`). The avatar's state (`AgentData`: position in the neighbour, velocity, controls, appearance, animations, the seat), its **attachments serialized with their scripts stopped**
   (`SerializeGroupToBytes` with `FromCrossing | StopScripts | SerializeScriptBytecode`), and a callback address are sent to the neighbour's `/agent2/` interregion endpoint (`InterregionComms.SendChildAgentUpdate2`,
   a PUT). The neighbour (`Scene.IncomingChildAgentDataUpdate2`) authorizes the avatar (region and parcel access), applies the state to the child agent (`ChildAgentDataUpdate2`) and **answers at once**; it then, on another thread,
   **releases the avatar** with a call to the callback address (`ScenePresence.ConfirmHandoff(false)`), which is what the source waits for.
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

## The check

`CrossingSmoothnessTests` (`tests/Halcyon.ViewerTests/`) is the check that tells how smooth a crossing is and fails when it gets worse. It is a measurement fixture on the two regions of the seed world (the same archives
as `CrossingBridgeTests`, in a world of its own, script crossing on), so it needs Docker like the other viewer tests: `mise run test:viewer`, or alone:

```sh
mise exec -- dotnet test tests/Halcyon.ViewerTests --filter "FullyQualifiedName~CrossingSmoothnessTests" --logger "console;verbosity=detailed"
HALCYON_CROSSING_REPETITIONS=3 ...   # fewer repetitions (default 10 each way) for a look
```

It must run on a **quiet machine**: the numbers are of timing. A headless LibreMetaverse viewer logs in to one region, is told about the neighbour and connects to it as a viewer does (`EventQueueTap`), and crosses once
(a session of its own for every crossing, because LibreMetaverse 3.3.0 does not always send the second or third crossing's `CompleteAgentMovement`: it is the client's limit, as `CrossingBridgeTests` records).

Scenarios (each ten times A to B and ten B to A; the number in brackets is the speed the region gives):
