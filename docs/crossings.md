# Region crossings

How an avatar, or an object with an avatar on it, crosses from one region to the next in Halcyon, what the region measures of it, how a crossing is checked for smoothness
from a viewer's side, and the limits found. Handoff brief 63 stage 63a wrote the measurement; stage 63a2 fixed or explained what it found and added a latency mode; stage 63b's design is [ADR 0045](adr/0045-region-crossings-move-authority-with-the-crossing.md) (Proposed: authority moves with the crossing message, the controls follow the avatar, no shadow simulation), revised 2026-11-22 to use the existing grid-key channel between regions (the owner runs every region on a grid, so a region is trusted; ADR 0046's signed requests are shelved and 63c does not wait for them); stage 63c, the build, has begun: stage 63c-0 (the harness measures what the ADR targets) is done and its numbers are in "What ADR 0045 targets, measured" below; 63c-1 (a short `prepare`) is done, its numbers are in "After stage 63c-1" below, 63c-2 (the controls follow the avatar) is done and so is 63c-3 (the provisional root: no gap where nobody simulates the avatar, with the cancel and the commit rule), and 63c-4 is not.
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
   (`Suspend()`), the capability traffic paused, and the UDP updates paused and flushed** (`Connection/AvatarConnection.TransitStateChange`; the flush is immediate when the circuit's task queue is empty, since stage 63c-1, and otherwise ends when the queue has emptied: "After stage 63c-1"). From here nobody simulates the avatar until the neighbour has accepted the crossing's update and started the avatar's character (step 5). The viewer keeps sending its `AgentUpdate` to this region, and from here on the region **keeps** the latest of them (the control flags, the body and head rotation and the camera's axes) on the presence instead of dropping it; it does not apply them, since the physics is suspended (`ScenePresence.Controls.cs`).
4. **Child presence** (`SendStates/SendAvatarState`). If the avatar has no presence in the neighbour yet it is made (`EstablishPresenceOnRegionLocked`); normally it has one already.
5. **Child agent update** (`SendChildAgentUpdate2`). The avatar's state (`AgentData`: position in the neighbour, velocity, controls, appearance, animations, the seat), its **attachments serialized with their scripts stopped**
   (`SerializeGroupToBytes` with `FromCrossing | StopScripts`: no compiled script bytes, since handoff brief 64 stage b), and a callback address are sent to the neighbour's `/agent2/` interregion endpoint (`InterregionComms.SendChildAgentUpdate2`,
   a PUT). The state carries the **authority epoch** (below), the controls it carries are the freshest kept in step 3, and **the time the avatar was suspended** (`SuspendedMilliseconds`, protobuf field 43: a duration from the physics suspend to the send, never a timestamp) and **the avatar's animation overrides** (`AnimationOverrides`, protobuf field 44, written only when there is one: a script's `llSetAnimationOverride`, which Second Life keeps over a region change; a region of 10.0.x ignores it, [row 177](compatibility.md)). The neighbour (`Scene.IncomingChildAgentDataUpdate2`) first checks the epoch, then authorizes the avatar (region and parcel access), applies the state to the child agent (`ChildAgentDataUpdate2`) and **answers at once**, with the epoch it took in a response header; it then, on another thread,
   **starts the avatar's character** (the provisional root, "The provisional root" below) when the update carries an epoch, and then
   **releases the avatar** with a call to the departing region (`ScenePresence.ConfirmHandoff(false)`; the address is the one the neighbour resolves for the region, not the callback address in the message), which is what the source waits for.
6. **Hand off.** The source makes its presence a child (`MakeChildAgent`), queues **`CrossedRegion`** on the viewer's event queue (`EventQueueHelper.CrossRegion`: the neighbour's address, seed capability, the position in it),
   opens the **forwarding of the controls** to the neighbour if the answer acknowledged the epoch ("The controls follow the avatar" below), and waits (at most 10 s, `InTransitAvatar.WaitForRelease`) for the neighbour's release. **After `CrossedRegion` is queued, a region that took the epoch is never made a root again by this one on its own**: a release that does not come is asked about (`GET`, "The cancel, the query and the commit rule" below) until the region entered says something this region can act on, and a failure before it sends the region entered a cancel first. **The release does not wait for the viewer**: it comes from the neighbour's acceptance of the
   child agent update (`Scene.IncomingChildAgentDataUpdate2`), within milliseconds; `ConfirmHandoff` is also called when the viewer's `CompleteAgentMovement` arrives, but only the first call sends the release.
7. **Finish** (the source). Attachments are told the transit ended (`EndTransit(true)`), the presence is reset (`Reset`), `TriggerAvatarLeavingRegion`, then `TransitStage.SendCompletedSuccess` (traffic resumes).
8. **The viewer** reads `CrossedRegion` from its event queue, sends `CompleteAgentMovement` to the neighbour at once (the target viewers do this in `process_crossed_region`, see below) and adds the region.
9. **The arrival** (`ScenePresence.CompleteMovement` in the neighbour). The child agent becomes a root (`MakeRootAgent`: a new local id, **the character the avatar has been simulated with since step 5 taken as it is, with no dead reckoning** (an arrival with no provisional character, a teleport or a crossing from a region of the previous minor, is dead reckoned as it always was and gets its physics actor through `PostProcessMakeRootAgent`), the attachments rezzed from
   what the source sent and their scripts started), `MoveAgentIntoRegion` and the initial full updates are sent to the viewer, which answers with the avatar's first update from the new region; the neighbour then establishes its own
   child agents in its neighbours. The root takes the latest controls forwarded to it (`MakeRootAgent`), and the forwarding ends when the viewer's own first `AgentUpdate` reaches the neighbour.

The time between steps 3 and 5, when the avatar's physics is suspended in the source and not yet running in the neighbour, is the time **nobody simulates the avatar**: since stage 63c-3 it ends at the neighbour's acceptance of the crossing's update (step 5), where it used to end at step 9 and last two one-way network times longer. From step 5 to step 9 the neighbour simulates the avatar and tells no viewer. The viewer fills the time by extrapolating (below). A crossing with no epoch (from a region of the previous minor), a teleport, a seated avatar and a bot have no provisional character and are as they were; a seated avatar's rider is held from the acceptance, a root on its seat with its scripts told and its viewer's circuit parked until the viewer takes it over ([A rider is held from the acceptance](#a-rider-is-held-from-the-acceptance-handoff-brief-63c-4-then-adr-0048)).

An **object** (`Scene.CrossPrimGroupIntoNewRegion`, from `SceneObjectGroup.TestForAndBeginCrossing` when its physics reports it past the edge): the checks (`PrecheckCrossing`: every avatar sitting on it must be `Established` and
have no connection still being made), the group is removed from the scene graph, **its seated avatars are marked in transit** (`BeginCrossSittingAvatars`), the group is sent to the neighbour with `SendCreateObject` (the
`/object2/` interregion endpoint; scripts cross only when `[Startup] AllowScriptCrossing` is true, as in Second Life), and then each seated avatar goes through the avatar transit above as a **seated** avatar
(`CrossSittingAgentToNewRegion`, with the object as `RideOnGroup`), which waits for the object to exist in the neighbour first. Since ADR 0048 the neighbour holds each rider of an acknowledged crossing from the acceptance of the rider's update (a root on its seat, its scripts told, its viewer's circuit parked until the viewer takes it over), so the controls the region left forwards reach the vehicle's script (the vehicle then waits at the next edge for its rider's viewer: the section below). If the object fails to cross, it is put back (`ForcePositionInRegion`) and counted
(`SceneObjectGroup.CrossingFailure`); after **100** failures it is returned to its owner.

## The controls follow the avatar (handoff brief 63c-2)

**Why.** The viewer sends its `AgentUpdate` to the region it calls its own until `AgentMovementComplete` reaches it, so for the whole of a crossing its stop, turn or key press goes to the region left. Before this stage the region left dropped it
(a child presence, or an avatar in transit), and the region entered applied the controls the crossing carried: a stop inside the window took effect only after the viewer's first update from the new region, about four times the
one-way latency later ([ADR 0045](adr/0045-region-crossings-move-authority-with-the-crossing.md) "The spike"). Now the region left keeps the controls while it prepares (step 3) and forwards them afterwards.

**The authority epoch.** The region that sends a crossing or a teleport sets `AgentData.AuthorityEpoch` (protobuf field 41 of `AgentPutMessage`) to one more than the epoch it holds for the avatar (an avatar that logged in
holds 1, so the first move sends 2; the epoch is recorded as it is sent, so a retry is higher still) together with a **chain identifier** (`AuthorityChain`, protobuf field 42, a random non-zero 64-bit number that the region that starts a chain draws, when it holds nothing, and every later epoch of the chain carries).
The region entered (`Scene.IncomingChildAgentDataUpdate2`, `AuthorityRecord.TryAccept`) compares epochs only within one chain: it accepts an epoch higher than the one it holds of that chain, or any epoch of another chain (a new chain replaces the record), records it with the chain and the **sending region's handle**, and answers a lower or equal one of the same chain with `403` (counted: `halcyon.region.crossing.epoch_refused`). A record is forgotten after 5 minutes.
The chain is what keeps a fresh chain from being refused: a crossing that touches a region of the previous minor ends the chain, but only the two regions of that crossing forget, and a third region of this minor keeps its record for up to 5 minutes; the next crossing between regions of this minor starts again at 2, which that third region would refuse as not higher, while a region of the previous minor never refuses (ADR 0047 point 7). A new chain has a new identifier, so it is taken whatever the third region holds (`AuthorityEpochTests`, the scenarios A to B to D to B to A and A to B to D to C to A). A late update of a chain that has ended is taken as yet another chain if it arrives after a new chain's first update, which takes the delay of a whole crossing through a region of the previous minor and back.
Epoch 0 means "a region of the previous minor" and is never compared with a held epoch (the rolling-upgrade rule of [ADR 0047](adr/0047-rolling-upgrades-within-a-major.md) point 7). The region entered says it took the epoch in a
response header on the `/agent2/` answer, `X-Halcyon-Authority-Epoch`, carrying the epoch it took (the status and the body of the answer are those of a crossing before this stage).

**Forwarding.** After the hand-off the region left makes a window of 5 seconds for the avatar toward the region entered (at most 64 windows at once; a crossing over that still crosses, unforwarded, and is counted; over the cap in the region entered the epoch is not acknowledged, so nothing is sent for it).
The viewer's updates that reach the region left in the window are sent to `PUT /agent2/<agent id>/<region handle>/controls` of the region entered ([security.md](security.md#the-forwarded-controls-handoff-brief-63c-2) has every check),
a small protobuf body of the control flags, the body and head rotation, the camera's center and axes and far, the epoch, a sequence number and the age of the update at the sender. **Never a position, a velocity or a force**: the region entered
applies the values as `HandleAgentUpdate` would set them and nothing more. The sender coalesces to one message every 50 ms unless the control flags changed (then at once), sends at most 40 a second (a burst of 5), and
sends off the packet thread (the latest update replaces one not yet sent). The window ends after 5 seconds, when the region entered answers with any status but `200` (taken) or `429` (over the rate: that one message is dropped and the window goes on), `409` among them (the viewer's own updates have reached it,
or the window there is closed or full), or when the viewer stops sending. The release a crossing waits for is the neighbour's acceptance, not the viewer's arrival, so it is not the signal that ends it.

**While a region of the previous minor is on one side** (ADR 0047 point 7, each with a test in `Agent2EpochAcknowledgementTests` and `ControlsFollowTheAvatarTests`):

- **The region entered is older** (it ignores the epoch field and sends no header): the answer is not acknowledged, so the region left forgets its record for the avatar and **forwards nothing**. The crossing is today's crossing.
- **The region left is older** (the update carries epoch 0): the region entered takes it as today's crossing, records nothing, forgets any record it held for the avatar, and **opens no window for incoming controls**.
- **A `400` or a `404` from the forwarding endpoint** is a neighbour that lacks it (a region of the previous minor reached by mistake): the window ends, and it is never treated as "epoch unknown". A region of the previous minor answers `400`, not `404`: its `/agent2/` handler ignores the action part of the path and reads the body as an agent update, which the controls body is not (field 1 of `ControlsForwardMessage` is a varint where the agent update has a length-delimited Guid, so the old reader fails on the wire type before it reads anything: the field must never change type). A `404` is a proxy, or a region that routes by path. Nothing is forwarded to such a region in the first place, because it never sent the acknowledgement header.
- **A crossing that touches an older region ends the epoch chain** for that avatar: both sides of that crossing forget the record, and the next crossing between two new regions starts a fresh chain (a new identifier, so a third region that still holds the old chain's record takes it).

**What it changes, measured.** See "After stage 63c-2" below.

## What the region measures

`CrossingTimer` (`Scenes/CrossingTimer.cs`) is the clock of one crossing: the transit marks the end of each phase and the end of the crossing. Each phase is recorded in a histogram and written as a debug line
`[CROSSING]: <agent id> <kind> phase <name> took <ms> ms` (the agent's id, or the object's, and nothing else about who it is), and the end as `[CROSSING]: <id> <kind> <outcome> (<reason>) after <ms> ms`. The instruments
(`halcyon.region.crossings`, `halcyon.region.crossing.duration`, `halcyon.region.crossing.phase.duration`) and their attributes are in the catalog in [metrics.md](metrics.md); read them from the metrics backend.

| Phase | Region | What it covers |
| --- | --- | --- |
| `prepare` | leaving | step 3: the checks, the stop of traffic and physics; for a seated avatar the wait for the object to exist in the neighbour. For an avatar it is the sum of the next two rows (recorded as well) |
| `suspend` | leaving | an avatar's `prepare` up to its physics being told to suspend and its capability traffic paused (the suspend is queued to the physics thread, not waited for) |
| `flush` | leaving | the rest of an avatar's `prepare`: the awaited `PauseUpdatesAndFlush` of the viewer's circuit (immediate when its task queue is empty; before stage 63c-1 always the wait for the next queue-empty callback, 0 to 30 ms) |
| `child_presence` | leaving | step 4 (about nothing when the avatar already has a child presence in the neighbour) |
| `child_update` | leaving | step 5: serializing the attachments and the state, the PUT to the neighbour and its answer |
| `handoff` | leaving | step 6: from becoming a child to the neighbour's release (milliseconds: see step 6) |
| `finish` | leaving | step 7 |
| `receive` | arriving | the neighbour's handling of the child agent update (step 5, its side) |
| `provisional` | arriving | an avatar on foot or in flight only: from accepting the crossing's update, when the avatar's character starts to be simulated, to the avatar becoming a root with that character (handoff brief 63c-3). Not recorded for a provisional avatar that was cancelled or timed out |
| `viewer_arrival` | arriving | from accepting the child agent update to the viewer's `CompleteAgentMovement` reaching it (step 8): **the time the avatar is in the viewer's hands only** |
| `upgrade` | arriving | from the viewer's `CompleteAgentMovement` to the avatar being a root with physics (step 9) |
| `attachments` | arriving | rezzing the attachments (inside `upgrade`) |
| `complete_movement` | arriving | the neighbour's whole handling of `CompleteAgentMovement` (contains `upgrade` and `attachments`) |

The crossing's total (`halcyon.region.crossing.duration`, outcome `completed`) is the leaving region's, from the start of `prepare` to the end of `finish`. Kinds: `avatar`, `avatar_seated` (an avatar on an object that crosses),
`object` (the object's own crossing, which contains its avatars' waits). Outcomes: `completed`; `failed` (refused before anything changed: `precheck`); `rolled_back` (it began and went wrong: `presence`, `denied`, `unavailable`,
`update_failed`, `queue`, `timeout`, `object_failed`, `unreachable`, `error`); `returned_home` (an object returned after 100 failures). Teleports are not measured.

## What the region checks on arrival

The neighbour that receives a crossing does not believe everything the departing region sends (the reasoning is in [security.md](security.md#what-the-grid-key-can-still-do-and-what-a-region-checks-itself)).
What that costs a crossing, measured against the baseline below:

- **The session check is not on a crossing's path.** A crossing updates a child agent the neighbour already holds, so there is no arrival to verify (the check is made when the child agent is created, at a login, a teleport
  or when the avatar first comes near a region; a confirmed session is kept 10 s, so the child agents of one move cost one question). The question to the user server, measured with a real user server and a logged-in avatar on the
  test grid (30 calls, loopback): **median 2.0 ms, 90th percentile 4.9 ms, largest 6.8 ms**; a wrong session is refused and so is a wrong key (`401`). It adds those milliseconds to a login, a teleport and the creation of a child
  agent, once per avatar and 10 s, and never more than the 3 s bound.
- **The phases of a crossing are the baseline's.** A run of the whole fixture (4 crossings each way per scenario) on a machine that was not quiet (the load was 1.9 to 10 during it, and another run of the fixture overlapped its first
  minutes) gave medians of `child_update` 1.2 to 1.4 ms, `handoff` 0.5 to 0.6 ms, `finish` 0.1 ms, and in the region entered `receive` 0.0 to 1.0 ms, `viewer_arrival` 1.2 to 1.4 ms, `upgrade` 0.3 ms and `complete_movement` 0.4 ms:
  the baseline's 1.1 to 1.4, 0.5 to 0.8, 0.1, 0, 1.2, 0.2 to 0.3 (`prepare` was 7 to 22 ms against 14 to 20, which is the machine's load: it is the source's stop of the avatar's traffic and physics, which the arrival checks do not touch).
  The guard held for the walk, run, jump, boosted fly and every vehicle scenario. **One crossing of `Flying` failed its limit once** (fly west, a speed change of 3.14 m/s against the limit 2.65; the baseline's largest was 1.54; the west
  fly speed is the unexplained 30 m/s of "Known limits", item 2, and the run overlapped another); the same fixture passed when run again alone (4 crossings each way), so it is recorded as a flake of that known limit and not as a
  change.
- **What does add time is elsewhere.** A script-holding object or attachment is compiled again on the receiving region (the compiled bytes are not sent): the object arrives as before and its scripts start after the
  compile, the first time the script runs in that region process. The vehicle scenarios, whose script holds the sled's motor, were clean at the baseline's limits. A crossing checks an object's owner against the user service,
  which caches a profile for five minutes: the first crossing of an owner's object in a region costs one profile read, the rest none.

### What else the arrival reads (not measured on a grid)

These costs have not been measured on a grid, so **none of the figures below is a measurement of a crossing**; the baseline above is
what to compare against when the viewer tests are next run.

- **Each attachment of an arriving avatar costs one read of the inventory store** (its item must be the avatar's own object, [security.md](security.md#further-bounds-on-the-arrival-checks)): an indexed read by id, a few
  tenths of a millisecond to a millisecond against a database on the grid's network, so some 1 to 15 ms for an avatar with 5 to 15 attachments. It is part of the `attachments` phase (which contains the rezzing, itself
  several writes per attachment), which runs **before** the release call, so it lengthens the arrival by that much. There is no cheaper source: no inventory is kept in memory (ADR inventory/0002 point 8), and an
  inventory read that fails drops that attachment and does not wait. If `attachments` grows in the next run of the fixture, the reads are the first thing to batch (the MySQL storage has no multi-item read yet).
- **The release call does not wait on the grid server when the departing region is a known neighbour**, and when it is not, the record resolved at arrival (in the background) is used; the
  retry that follows a failed resolution runs on a background thread.
- **A teleport's circuit carries no group table** (the region sets it to null on arrival, so that the sender's word about powers is never applied), so `LLClientView.Start()` reads the avatar's group memberships from the
  groups database once per teleport arrival, and a child agent update that names an active group the avatar is not in
  costs at most one more per 10 s. Neither read is measured.

## Chat across a border

**What a resident sees.** Two avatars a few metres apart on either side of a region border hear each other's whisper, say and shout, and a script's `llWhisper`, `llSay` and `llShout`; a script's `llListen` in one region hears chat
spoken in the next, on channel 0 and on any other channel, with the usual filters. Second Life does the same for avatars and objects (measured). Whether its listens hear across a border has **not** been measured: it is
built as the common pattern of relays on a private channel (*Recalled*), and a measurement may turn it off. It stays in its own region, as in Second Life: `llRegionSay`, `llRegionSayTo`, `llOwnerSay`, the debug channel, typing and sensors (a sensor does not
see an avatar across a border; `llRegionSay` on channel 0 is refused).

**How far.** A line goes to each neighbouring region whose square is within the distance of its kind of the speaker, measured in the plane: a speaker near a corner reaches up to three neighbours. **A distance larger than a
region's width still reaches only the eight regions around the speaker's**, never a region two away (with `[Chat] say_distance = 600` a say reaches the regions around the speaker's, and not a region two away). The receiving region applies its own
distances to its own avatars and listens. The obsolete chat type 3 is a say. Distances: [configuration.md](configuration.md#chat).

**How.** In the same process the regions already heard each other's avatars (nothing is sent; a neighbouring region's listens hear it as well, directly). To a neighbour in another process the sending region puts the line on an
ordered queue for that neighbour (256 lines; when it is full the oldest is dropped and counted) and sends one `POST /chat/` per line, in order ([security.md](security.md#chat-relayed-between-regions) has the
endpoint and every check). A neighbour of the previous minor has no endpoint: its `404` is "not there", the line is dropped as it always was, and it is not asked again for 60 s (ADR 0047). `[Chat] relay_across_borders = false` switches the whole thing off.

**The rate.** A queue sends one request at a time, so a queue's rate is one over the time of a round trip. **Measured (one queue to one neighbour over the loopback, an endpoint with no limit, 2,000 lines three times):
2,982, 3,270 and 3,059 messages a second, about 0.3 ms a line** (`ChatRelayRateMeasurement`, an explicit test); across a network it is one over the round trip, 1,000 a second at 1 ms, 100 a second at 10 ms. **The receiving region takes
200 a second from one neighbour** (400 from all together). Before a line is queued it must pass **its speaker's own bucket**: an object (by its key) may say 20 lines at once and then 10 a second, an avatar 40 at once and then 20 a second,
counted once however many neighbours the line reaches; a script that shouts in a loop beside a border is held to that and costs the sender one small request per line it lets through, never more, and cannot fill the lane that
an avatar's lines share with it (all channels use one queue to a neighbour). **When the queue of 256 is full, the oldest line of an object is dropped first, and an avatar's only when no object's line is left.** Every line dropped,
by a bucket, a full queue, a refusal or a neighbour that is not there, is counted (`halcyon.region.chat.dropped`, [metrics.md](metrics.md)). Ordinary chat is a handful of lines a minute. The rate was measured on a busy machine at
2,300 to 3,300 a second.

**What it does not do.** `llRegionSay`, `llRegionSayTo`, `llOwnerSay`, the debug channel, typing and sensors stay in their own region (above). Group chat, instant messages and voice are not chat of this kind. What a land holder can decide about avatar chat is in the next section.

### What the land holder decides (handoff brief 123 item P1)

A parcel's "Avatars on other parcels can see and chat with avatars on this parcel" (About Land, Options) is stored, sent to the viewer and obeyed. **With it off, an avatar on the parcel and an avatar on any other parcel do not hear each other's whisper, say or shout, in either direction**, in one region and across a region border (a region border is always the edge of a parcel). Avatars on the same parcel hear each other as before, and an avatar is on the parcel its position is in (an avatar on a parcel's edge cell is on that parcel). The setting is read per speaker and per listener: a closed parcel is closed to everyone outside it, and an open parcel is closed to what a closed parcel's avatars say, because the pair is kept apart when either side's parcel is closed.

- **Local chat.** `DeliverChatToAvatars` skips an avatar whose parcel and the speaker's are different parcels when either is closed. This covers a whisper, a say and a shout, and an avatar on a parcel's boundary.
- **Across a border.** The sending region does not relay an avatar's line at all when the speaker is on a closed parcel (so a neighbour's avatars and listens do not hear it, and a 10.0.x neighbour, which does not know the setting, cannot deliver it). The receiving region does not deliver a relayed avatar line to an avatar on one of its own closed parcels (a speaker on an open parcel of the other region is still a different parcel). **No field is added to the relayed message**: the sender suppresses and the receiver filters, each on its own parcels' settings.
- **Gestures and typing.** A gesture that chats arrives as the viewer's chat message and is filtered like typed chat, and so are the typing indicators (`StartTyping`, `StopTyping`); only a gesture's sound is outside this item.
- **Joins.** When parcels are joined, the master parcel's own options win and the slave's row is deleted.
- **Objects.** What an object says (`llSay`, `llWhisper`, `llShout`) is not affected, whatever the parcel's setting, as in Second Life; it still reaches avatars and listens on any parcel. An avatar's chat still reaches a script's `llListen` in its own region.
- **The sound options.** "Avatars on other parcels can hear sounds from this parcel's avatars" and the group variant are stored and sent to the viewer and accepted from it, and **nothing filters a sound by them in this release**.
- **Who changes it.** The people who may change a parcel's land options (the owner, a group member with the land options power, an estate manager, a god), through `ParcelPropertiesUpdate`. A request that names none of the three leaves them as they were.
- **A neighbour on 10.0.x** does not know the setting and does not filter on its own side: a 10.1.0 region sends it nothing from a closed parcel and does not deliver what it relays to a closed parcel, so a closed parcel stays closed to it. A parcel closed on a 10.1.0 region is open while it is on a 10.0.x region ([upgrading.md](upgrading.md#parcels-the-privacy-settings-are-stored-sent-and-accepted-and-avatar-chat-obeys-see-and-chat-run-region-upgrade-6-handoff-brief-123-item-p1)).

*Documented* (from Second Life's Knowledge Base): the option blocks nearby text chat between avatars on and off the parcel in both directions, and does not affect group chat, voice, gesture sounds, or what objects say. It has not been measured in Second Life yet, and a measurement may change the object case. The tests are `ChatParcelPrivacyTests` (`tests/Halcyon.Scripting.Tests`).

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

(The numbers in this section are the measured baseline; the thresholds of the guard are in the constants block `Guard` of `CrossingMeasurement.cs`.)

Each scenario crosses the border east (A to B) and west (B to A), once per session, 10 times each way in the full fixture:

**The walk, the run and a jump's speed come from the avatar's legs (1.57 m/s walking and 3.14 running at the middle sliders: [physics-validation.md](physics-validation.md#realistic-physics-the-avatar-adr-physics0007)); the speeds in the scenarios and measurements below, 3.84 and 7.68 m/s, were measured before that and the viewer run has to re-baseline them. Flying is 15.36 m/s.**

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
- **longest gap**: the longest time between two updates in the window. A body moving steadily is sent no updates (the viewer extrapolates), so for an avatar on foot this is the steady rhythm and says nothing; for a vehicle the steady rhythm is one a second (and a vehicle that turns or changes speed is sent when a viewer's extrapolation of it would be 0.1 m or 0.02 rad off, at most 16 times a second: item 1 of "Known limits");
- **out of order and repeated updates**, **border passes** (more than one is a bounce back) and the outcome.

The outcome of a crossing is one word: `clean`, `fell through` (below the floor), `stuck at the border`, `bounced back`, `crossed but the new region never sent an update`, `left behind` (the viewer's own region is not the one entered),
`vehicle crossed, avatar left behind`, `returned home or teleported`, `disconnected`, `no updates` or `harness failed`. The regions' own timing of the same crossing (the `[CROSSING]` lines in their logs, by the agent's or object's id) is
read into the table next to it. Written, by each fixture on its own (there is no table of the whole run), to `artifacts/crossing/<time>/<fixture>/`: `table.md`, `runs.txt` (each crossing's numbers and the server's phases), `runs.csv`, and `series/` (every update of every crossing).

### The baseline

The limits of the guard come from 360 crossings (three runs: two of 4 each way on a quiet machine, loads 2.11 and 2.19, which set the limits, and one of 10 each way that started at a load of 22, inside every limit): **all clean**.
**The baseline below** is one run of the whole fixture with the run state and the flight towards -x as described in "What the first measurement found": **4 crossings each way per scenario**, 8 per scenario, with a
harness that sends what a viewer sends (every forward key with `FAST_AT`, the boost as Always Run). It started at `/proc/loadavg` 3.06 after a wait of 120 s for a quiet machine; **another worktree's viewer tests ran during it**, and the load at the vehicle
10, 20 and 40 m/s crossings was 3 to 37 (the last column; every crossing's load is in `runs.csv`), so the vehicle rows are a witness of the spread and not a quiet baseline: they are inside the limits all the same. (min / median / max)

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

**Running and jumping keep their speed** (7.68 m/s before and after, in all 16), **a flier goes at 15.36 m/s in both directions, boosted or not**. The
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

A 400 ms delay put into the source's handoff, as a test of the guard, made a walk fail with a pop of 1.6 m (limit 0.65) and 0.48 s from the border to the first update (limit 0.22). The pop of an avatar or a
vehicle in flight carries the harness's own scheduling noise (60 ms of the viewer's clock is 1.8 m at 30 m/s), which is why the flying limits are wide. **Speed change** is guarded for running and jumping at the floor, 0.3 m/s, over a baseline of 0.00. A guard also holds **the speed at the border to a range of about 5 per cent
either side of the speed the region gives**: 3.4 to 4.3 m/s for walking, 7.1 to 8.3 for running and jumping, 14.4 to 16.4 for flying with or without the boost. It is what would have caught a flier going at twice its speed in one direction.
The limits of the flying scenarios (pop, speed change) come from runs in which a flier going west went at 30.7 m/s and had larger pops, so they are wider than a flier at 15.36 m/s needs.

## What the first measurement found, and what became of it

The first measurement found two oddities, both understood.

### A running avatar dropped to walking speed at the border (fixed)

`ScenePresence.AddToPhysicalScene` made a new `JoltCharacter` for the root agent and never gave it the run state, which lives on the presence (`m_setAlwaysRun`: the child agent update sets it from `AgentData.AlwaysRun`, and a `SetAlwaysRun`
message can arrive before there is a character). A new character walks. The fix is one line in that function, so every path that makes a character has it (a crossing, a teleport in, standing up from a seat, the restore after a failed crossing).
A test of the presence checks it (`AvatarPhysicsStateTests`). The state a new character could lack was checked one by one; what else the function leaves to the next `AgentUpdate` or does not carry is listed here:

| State | Carried to the new character |
| --- | --- |
| flying | yes: `AddToPhysicalScene(isFlying)` |
| velocity | yes: the character starts at the presence's velocity |
| rotation, height, constant forces | yes |
| always run | **yes: the presence's run state** |
| the air brakes (the stop control), the flying flag from the controls, force fly and no fly | no, and need not be: `HandleAgentUpdate` sets them from the controls on the avatar's first update after the crossing (`m_newPhysActorNeedsUpdate` forces that update) |
| the sit state | not a character's state: a seated avatar has no character |
| a speed modifier (`SpeedModifier`) | set only for a bot, which never crosses |

**What a real viewer does is gentler than the harness showed.** The viewer sends `SetAlwaysRun` again when it receives `AgentMovementComplete` (`process_agent_movement_complete`, `LLAgent::sendWalkRun`, in all three target viewers), so with the bug a
resident who ran across a border walked for about one round trip and then ran again; the headless client does not send it, which is why the harness saw the walking speed stay until the end. The fix removes the slow stretch altogether.

### An avatar flying west went at twice its speed (fixed; a server bug)

The first baseline had a flier at 15.4 m/s going east and 30.7 m/s going west, boosted or not. The cause was in the physics, not in the harness and not in the viewer's controls: a trace of the region showed the control code asking for 15.36 m/s in
both directions (`AddNewMovement`: the 3.84 m/s of walking times 4 for a flier), and `JoltCharacter` moving the avatar by twice what it asked for towards -x. `AddAvatarsTouched` takes the contacts the Jolt controller has at the end of a
move and, for each that is another avatar, records a hit so that the touch lasts; `ProcessHits` pushes an avatar that was walked into by the mover's move. It never asked whether the contact was **the avatar's own inner body**: that body sits where the
controller is, so the contact is a deep overlap whose direction Jolt picks arbitrarily, and this one points towards -x. The avatar was therefore "walking into itself" whenever it moved towards -x: it was pushed by its own move
once more on the next step twice the distance and the speed (`vColl` was exactly one more step in the trace). Why the contact is kept only towards -x was not taken further than that the direction of such a deep overlap is arbitrary (the contact normal was (-0.999, 0.048, 0) in the region and (-0.79, -0.61, 0) in the physics test);
a walker and a runner on the ground were not seen to be affected, in the harness or in a physics test. The avatar skips its own body. A physics test flies an avatar east and west from the same place and compares the first second (without the skip it was 12.68 m west against 12.05 m east, and the extra is one step). The guards of the flying scenarios include the speed at the border (15.36 m/s, in both directions).

### The fly boost (the region does not apply one)

How a viewer asks (read in `llagent.cpp` of Firestorm, Cool VL Viewer and Kokua, the same in all three): **every forward key sets `AGENT_CONTROL_AT_POS | AGENT_CONTROL_FAST_AT`** (`LLAgent::moveAt`; `moveUp` sets `FAST_UP` the same way), whatever
the speed; **running, and a boost, is not a control flag at all but the `SetAlwaysRun` message** (`LLAgent::sendWalkRun`: the Always Run setting, or the temporary run of the Shift key and of a double tap), sent when it changes and again at each
region change. The viewer scales nothing itself. So a boost in flight is "Always Run on while flying".

What the region does with it: `ScenePresence.AddNewMovement` multiplies the 3.84 m/s of walking by 4 for a flier, with or without a run state; `JoltCharacter.VTargetWithRunAndRamp` doubles the target only for an avatar that is running **and not flying**.
The `FAST_*` flags are not read anywhere. So **the region gives a flier 15.36 m/s however it is asked: a boost is not applied**, as designed in the code Halcyon took over (a walker 3.84, a runner 7.68, a flier 15.36).

The harness sends what the viewer sends (Always Run on while flying, and `FAST_AT`/`FAST_UP` with every key); the result is 15.36 m/s, in both directions, which is what the code says. Whether **Second Life** gives a flier more with run on is not something the viewers' source tells (the viewer only sends the state); what Second Life gives a flier with run on is not known here (Recalled at best, not verified), and the owner's own check settles it (the question in [viewer-validation.md](viewer-validation.md)). If SL does boost, the change is one line in `VTargetWithRunAndRamp` and
`AddNewMovement` plus a guard; the target speed is the thing to learn from SL, so nothing is changed without it.

## Latency

The harness is on loopback, so the window in which nobody simulates the avatar (steps 3 to 9 above) is as short as it can be. It has a network model. **How it is done: a delay hook in the test client**
(`CrossingLatency`, in `tests/Halcyon.ViewerTests/`), not a proxy: LibreMetaverse 3.3.0 connects to the addresses the regions announce (login response, event queue), so a relay would have to rewrite them and the regions' own HTTP traffic would pass it too.
With a one-way delay of *L* (and optional jitter, uniform, plus or minus):

- the client's **AgentUpdates leave *L* late**, in order, with the controls as they were when they were made, and **go to the region the viewer thinks it is in**: the old one until the new region's `AgentMovementComplete` has reached it (as `LLAgent::sendMessage` does);
- `CrossedRegion` reaches the client *L* late, and the client's answer, a `CompleteAgentMovement` that LibreMetaverse sends from inside its handler, reaches the new region *L* after that: LibreMetaverse's handler is a private method that the harness takes off the event and calls after the delay
  (the library runs each event's callbacks on a pool thread of their own, so a callback of ours cannot hold the library's back);
- what the regions send over UDP is not held but **stamped** *L* later, the time a viewer would have had it.

Not modelled: the acknowledgements and resends of the UDP circuits, the capability requests, a delay that differs between the regions, and loss. Run it with `HALCYON_CROSSING_LATENCY_MS` (default `0,50,100`), `HALCYON_CROSSING_JITTER_MS`, `HALCYON_CROSSING_LATENCY_REPETITIONS` (3 each way)
and `HALCYON_CROSSING_LATENCY_SCENARIOS` (for example `walk,fly`); it is `[Explicit]` and asserts only that the harness ran. The guards stay at 0 ms.

**The result** (3 crossings each way per cell; min / median / max; the load at each crossing is in the last column; **the 50 ms rows of walking, running and flying were measured again on a quiet machine because the first run of them was at a load of 12 to 32**, the table has the second):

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

**What changes, and what does not** (all 108 crossings of the table were clean):

- **`viewer_arrival` is two one-way delays plus a millisecond or two**: 1 to 2 ms at 0, 101 to 104 at 50, 201 to 202 at 100 (the event queue carries `CrossedRegion` to the viewer, the viewer's `CompleteAgentMovement` carries it back; on a real network add the long poll's own wait).
  `upgrade` is unchanged (0.2 to 0.3 ms): **the time nobody simulates the avatar is `viewer_arrival` and nothing else grows**. The estimate in the last-but-one column (`child_update + viewer_arrival + upgrade`) is 103 ms at 50 and 203 ms at 100.
  The regions' other phases do not move with latency; and `prepare`, the largest at 16 to 18 ms, is not about the viewer.
- **The viewer's view of the avatar stalls for the window and then continues**: from the border to the first update of the new region is 0.01 to 0.09 s at 0, 0.11 to 0.19 at 50 and 0.21 to 0.31 at 100 for an avatar (about two delays, plus the region's work), and the **avatar sitting on a vehicle** gets its first update from the
  new region 0.04 / 0.15 / 0.25 s (medians) after its vehicle passed the border at 0 / 50 / 100 ms, while the vehicle's own track does not change (it crosses by itself, before the avatar).
- **No glitch appears: the pop, the dip and the speed across the border do not grow with the delay.** Walking: pop 0.16, 0.15, 0.18 m (medians at 0, 50, 100); flying: 0.56, 0.57, 0.53 m; vehicles at 10, 20 and 40 m/s 0.2, 0.3 and 0.6 m at all three delays. **Why the window leaves no lag: the neighbour makes up for it.**
  `ScenePresence.MakeRootAgent` moves the avatar on by its velocity times the time since the child agent update (`_childAgentUpdateTime`, at most 3 s, `MAX_CROSSING_INTERP_SECS`; the result is kept inside the region so that it starts no second crossing). A trace of a flier at 100 ms: the child agent update put it at x = 0.44 m,
  and it was made a root 209 ms later at 3.95 m, 15.36 m/s times 0.229 s. So the unsimulated time is hidden **as long as the velocity was constant**; the cost is paid by anything that changes in the window (a turn, a stop, a jump, a wall, a keypress: **the viewer's controls in the window go to the region the avatar has left**, which ignores
  them, until the new region's `AgentMovementComplete` reaches the viewer), and the extrapolation is capped at 3 s. The harness's runs are steady motion; a crossing in which the resident stops or turns at the border is the case latency would show; the guards do not drive it, and "What ADR 0045 targets, measured" below does.
- Running and walking at 100 ms: **one crossing of 18 on foot, a run west at 100 ms, had a stretch of 0.2 s right after arrival at twice its speed** (15.36 m/s, the same doubling as the flight bug), then 7.68 again; it was not seen in the 8 + 6 + 6 other running crossings, or in the physics test of a runner on the ground. Not explained:
  the cause of the flight doubling is fixed and the physics test of a runner passes, so this is another contact (another avatar's body or the avatar's own through a path other than `AddAvatarsTouched`); it is the first thing to look for if a runner's speed is seen to jump after a crossing.
- The pop of a flier at 0 ms has a **dip of -55.9 m** in one crossing and -2.8 m at 50 and 100: negative means the avatar rose in the window (the harness's climb, which ends when the avatar's height is reported, ended later), not a fall.

What a better crossing would shorten is **`viewer_arrival`**, which is the network and cannot be shortened from the servers, and what it would improve is **the window's blindness**: the old region could keep simulating the avatar (and use the controls it receives) until the new region has it, or the viewer's controls could
be sent to the new region as soon as it is told of it. The viewers' behaviour (`process_crossed_region` sends `CompleteAgentMovement` at once; the controls keep going to the old region until `AgentMovementComplete`) is in "What the viewers do at a border".

## What ADR 0045 targets, measured

[ADR 0045](adr/0045-region-crossings-move-authority-with-the-crossing.md) targets what the guards above do not drive: a control change inside the crossing window, where `prepare`'s time goes, a vehicle's transit time and how the viewer's one-second cap is approached.
The harness's scenarios and the regions' debug lines measure them, and change nothing a crossing does. Everything below was run on the harness's two regions of one machine, a headless viewer, one session per
crossing, **3 crossings each way per cell** (min / median / max where there are several), through the latency hook of "Latency" for the delays. The load is the one-minute average read at the start of each crossing (the owner's desktop session and
idle processes were running; no other test run, but a compile server of another worktree ran for part of the first run, which is where the highest loads below come from). **Measured** means a number read from a crossing's regions or the viewer; **inferred** means worked out from measured ones.

How to run them (all `[Explicit]`: they are characterisations, they assert only that the harness ran, and each waits before every cell for the one-minute load to be under 4, at most `HALCYON_CROSSING_QUIET_WAIT_MINUTES`, 20 by default):

```sh
# the stop at the border (a flier and a walker, in open air, at the border, and timed to the crossing; 0, 50 and 100 ms one way); about 26 minutes for the first two placements, 13 for the third
mise exec -- dotnet test tests/Halcyon.ViewerTests --filter "FullyQualifiedName~AStopAtTheBorder" --logger "console;verbosity=detailed"
#   HALCYON_CROSSING_LATENCY_MS, HALCYON_CROSSING_LATENCY_REPETITIONS, HALCYON_CROSSING_STOP_PLACEMENTS=open,border,timed, HALCYON_CROSSING_STOP_BODIES=fly,walk
# a vehicle turned by its driver's rotate-left key in open air and at the border (20 and 40 m/s; 0 and 100 ms); about 24 minutes
mise exec -- dotnet test tests/Halcyon.ViewerTests --filter "FullyQualifiedName~ATurnAtTheBorderWithAVehicle" ...     # HALCYON_CROSSING_TURN_SPEEDS=20,40
# an avatar wearing 10 attachments, 5 scripted, across the border; about 8 minutes
mise exec -- dotnet test tests/Halcyon.ViewerTests --filter "FullyQualifiedName~AnAvatarWithScriptedAttachmentsCrosses" ...    # HALCYON_CROSSING_ATTACHMENTS, HALCYON_CROSSING_SCRIPTED_ATTACHMENTS
# the 250 ms row is the latency characterisation of "Latency"
HALCYON_CROSSING_LATENCY_MS=250 HALCYON_CROSSING_LATENCY_SCENARIOS="walk,fly,vehicle 40 m/s" mise exec -- dotnet test tests/Halcyon.ViewerTests --filter "FullyQualifiedName~TheScenariosWithLatency" ...
```

The regions' debug lines (the agent's or object's id and numbers only, [AGENTS.md](../AGENTS.md) rule 14 and the never-log rules): `[CROSSING]: <agent> controls <flags in hex> applied at <Unix ms>` when `ScenePresence.HandleAgentUpdate` applies a change of control
flags (the time is the machine's clock, which the harness shares); `[CROSSING]: <object> object transit: <ms> from the suspend to the send, <ms> from the receipt to the add` in the region an object enters, and `[CROSSING]: object interpolated for <ms> from its receipt` from
the physics (no id: the physics actor has none yet when it runs); `[CROSSING]: <item> script running <ms> after its start was requested (at <Unix ms>)` when a script started from a crossing is running. The object's message has one optional protobuf field (5, the milliseconds the sender had
the object suspended before it wrote the message: a duration, so that no clock has to agree; it is not read for the interpolation), and the avatar's `prepare` is recorded in two halves, `suspend` and `flush` (the catalog row in [metrics.md](metrics.md)).

### Where `prepare` goes: the flush is the callback's wait (hypothesis confirmed)

ADR 0045 point 4 read `LLUDPClient.FireQueueEmpty` (`MIN_CALLBACK_MS` 30) and inferred that `PauseUpdatesAndFlush` waits 0 to 30 ms for the circuit's next queue-empty callback whatever the queue holds. **Measured**: of the 30 avatar crossings on foot and in flight of the guards' run (loads 1.0 to 28.8,
median 2.7; the run's other 30 are seated avatars and a vehicle's), `suspend` (the checks and the physics suspend, queued to the physics thread and not waited for, and the pause of the capability traffic) took 0.0 to 0.7 ms (median 0.0) and `flush` 0.4 to 29.7 ms (median 19.4, mean 16.9),
spread over the whole 0 to 30 ms (4, 2, 5, 4, 9 and 6 crossings in the 5 ms steps from 0), with nothing above 30; `prepare` is the sum, 0.4 to 29.8 ms (median 19.4). The stop of the leaving region is **the wait for a timer, not work**: the 14 to 20 ms median of 63a is the middle of a uniform wait of up to 30 ms. A seated avatar's `suspend` is
2 to 3 ms (the wait for the object to exist in the neighbour is in it) and its `flush` the same 0 to 30 ms. The target of ADR 0045 is `prepare` at most 3 ms, by signalling the flush as soon as the queue is empty.

### After stage 63c-1: the pause does not wait for the timer

`LLClientView.PauseUpdatesAndFlush` now signals the flush itself when the circuit's task queue holds nothing: no packet in the Task outbox, none held back for the throttle (`LLUDPClient.IsTaskQueueIdle`) and no queue-empty callback running (one that is may be about to queue prim updates; `FireQueueEmpty` publishes the end of its interval only after everything it queued). It first makes the pass over the avatar terse updates that the callback makes before it signals. When packets are still queued it calls `LLUDPClient.RequestQueueEmpty`, so that the next time the outgoing loop finds the Task queue empty the callback fires at once, instead of when its interval is over; a request is spent only on a pass that covers the Task queue. `MIN_CALLBACK_MS` (30) is unchanged, since it paces prim updates for every viewer, and so are the 3 s timeout with its warning and `ResumeUpdates(excludeObjectIds)` with the kill of the ridden prims. The pause still only stops the conversion of queued prim updates into packets, so nothing queued before it is lost or sent after the resume. The change is local to the leaving region: no message, route or field changes, and a neighbour on 10.0.x is crossed into as before. `PauseUpdatesAndFlushTests` (`tests/Halcyon.Region.Tests/ClientStack/`) holds it: an empty queue is flushed at once, a queued packet, a packet held for the throttle and a running callback are waited for, the request makes the callback fire inside its interval, and without a request the interval is unchanged.

Measured with the guard fixtures of an avatar on foot and in flight (walk, run, jump, fly, fly boosted; 5 crossings each way per scenario, 50 crossings; `HALCYON_CROSSING_REPETITIONS=5`), at 0 ms of latency, on 2026-12-06 and 07, before and after the change, from the regions' `[CROSSING]` lines (min / median / max, milliseconds):

| Phase | Before (the 63c-1 base) | After |
| --- | --- | --- |
| `prepare` | 0.8 / 16.2 / 29.9 | 0.1 / 0.2 / 1.4 |
| `suspend` | 0.0 / 0.0 / 1.1 | 0.0 / 0.0 / 0.6 |
| `flush` | 0.8 / 15.9 / 29.8 | 0.1 / 0.1 / 1.1 |

> [!WARNING]
> These are **provisional**: the machine was not quiet ([the quiet-machine figures](#the-quiet-machine-figures-2026-12-07) replace them). The one-minute load average at the crossings was 4.1 / 6.9 / 22.2 before and 3.1 / 4.8 / 15.0 after (min / median / max; every crossing's load is in `runs.csv`), with the owner's developer grid (about 23 containers), another worktree's tests and unrelated work running beside them. They show that the timer wait is gone (`flush` no longer spreads over 0 to 30 ms and `suspend` is unchanged); they are not the quiet-machine baseline, which is to be taken again. The target of ADR 0045 is a `prepare` median of at most 3 ms.

A seated avatar's `prepare` (the 50 crossings of the vehicle guards, after the change) is 2.3 / 2.7 / 118.9 ms: its `flush` is 0.0 / 0.1 / 1.0, and the rest is the wait for the object to exist in the neighbour, which this stage does not touch.

**The phase is not guarded.** A guard on `prepare` would hold a crossing to a few milliseconds, and the numbers above were taken under a load the harness cannot control (its guards do not wait for a quiet machine), so a limit set from them would be a guess in either direction. It is to be added from a run on a quiet machine, as the other limits of "The guard" are (1.5 times the largest value plus a floor); until then `prepare` and `flush` are read from `runs.txt` and the metrics.

### The object's transit time is not the 40 m/s pop's excess (hypothesis refuted for a warm process)

The 40 m/s vehicle's crossing pop is 0.61 to 0.69 m (medians, 0 ms) against its own steady pop of about 0.5 m: an excess of 0.1 to 0.2 m, which at 40 m/s is 2.5 to 5 ms of motion. The transit time of the object, the milliseconds from the suspend of its physics in the region left to its arrival in the region entered, **measured** on the guards' run
and the turn run's vehicle crossings (0 ms; the sender's and the receiver's parts add up without a clock between the regions):

| | sender: from the suspend to the send ms | region entered: from the receipt to the add ms | the interpolation `DoResumeInterpolation` applies ms | transit not counted today (the sender's part) as motion at 40 m/s |
| --- | --- | --- | --- | --- |
| vehicle 40 m/s (guards, 6 crossings) | 0.5 / 0.6 / 0.6 | 0.0 / 1.0 / 2.0 | 0.0 / 1.0 / 1.0 | 0.02 to 0.03 m |
| vehicle 40 m/s turn run (24 crossings, 0 and 100 ms) | 0.4 / 0.5 / 1.1 | 0.0 / 1.0 / 1.0 | 0.0 / 1.0 / 1.0 | 0.02 m |
| vehicle 20 m/s, 10, 5 (guards) | 0.5 / 0.8 / 25.0 (20); 0.6 / 1.1 / 25.2 (10) | 1.0 / 2.0 / 62.0 (20); 1.0 / 2.0 / 64.0 (10) | 1.0 / 1.5 / 61.0 (20) | |
| the first crossing of a fresh region process (the cold ones above) | 10 to 25 | 22 to 68 | 20 to 67 | 0.4 to 1.0 m at 40 m/s |

**The sender's part, the one the dead reckoning does not count today, is 0.5 ms warm**: 0.02 m at 40 m/s. The pop's excess of 0.1 to 0.2 m is not the object's transit time: carrying it would move the object by 0.02 m. The region entered's own part is already counted
(the interpolation runs from the receipt, 1 ms). **What is large is the first object crossing in a region process**: 25 ms to the send and 62 to 68 ms from the receipt (the serializer and the physics are warming up), and an avatar's first `child_update` of the same kind of process is up to 100 ms (the guards'
`max` of `child_update` 95 to 105 ms for the vehicle 20 and 10 m/s runs is that first crossing). That is a cost of the first crossing of a region process, not of the design; if ADR 0045's row for the vehicle's pop (target: at most its steady pop plus 0.2 m) is not met once the design is built, **this row is re-opened, not relaxed** (the ADR's own rule), and
the cold start is the next suspect.

*After stage 63c-4:* the decision was not to carry it (above, "A rider is held from the acceptance"); the 40 m/s pop excess measured after it is +0.11, +0.21 and +0.21 m at 0, 50 and 100 ms, so the row stayed open; on the quiet machine it is met ([the quiet-machine figures](#the-quiet-machine-figures-2026-12-07)).


### A stop at the border: the controls blackout is about three one-way delays at worst, not four (inferred figures confirmed in size, refined in shape)

The forward key is let go by a flier (15.36 m/s) or a walker (3.84 m/s) (a) in open air, 15 m before the border, (b) at the border, when the viewer's own extrapolation has the body 1 m past it, and (c) **timed to the crossing**, which the first measurement lacked: the one-way delay makes the
viewer see the body late (by L) and its control take L to arrive, so (c) lets go when the viewer's view is 2 x speed x L before the border (plus the 30 ms the leaving region takes to hand the avatar over), which makes the control reach the old region just after the crossing began, the longest time the controls
can be lost for. The harness sends every 25 ms while the body moves and every 50 ms after the release (so a "blackout" below includes up to 50 ms of that pace). **Overshoot** is from the viewer's release position to where the body came to rest, along its travel; it contains 2 x speed x L in open air too (the viewer sees L late and the control takes L), so **the extra overshoot (b or c minus open air)
is what the border adds**. **The controls blackout** is from the viewer's change to the region applying it, minus L (the regions log the time they applied a change of flags: `controls ... applied at`). Medians, 3 crossings each way in each of the 18 cells, 108 crossings; every crossing refused, bounced or
retried is counted in the outcomes of the artifact (**none was**: all 108 completed the way they were meant to, the crossings "crossed" and the open-air stops "stopped before the border"; the load at the crossings was 0.7 to 8.9, of the first run 12.1 at the highest, of the second 2.8).

| body | one-way ms | open air: overshoot m | (b) at the border: overshoot m | (b) extra m | (c) timed: overshoot m | (c) extra m | blackout (b) ms min / median / max | blackout (c) ms min / median / max |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| fly | 0 | 0.19 | 0.23 | +0.04 | 0.24 | +0.05 | -0 / 0 / 1 | 0 / 25 / 103 |
| fly | 50 | 1.56 | 1.93 | +0.36 | 4.02 | **+2.46** | -0 / 50 / 52 | 0 / 152 / 201 |
| fly | 100 | 3.09 | 4.17 | +1.08 | 7.78 | **+4.69** | 49 / 76 / 103 | 300 / 300 / 354 |
| walk | 0 | -0.01 | 0.04 | +0.05 | 0.11 | +0.12 | 0 / 0 / 0 | 0 / 50 / 57 |
| walk | 50 | 0.46 | 0.47 | +0.02 | 0.99 | **+0.53** | -0 / 0 / 3 | 0 / 152 / 199 |
| walk | 100 | 0.76 | 0.90 | +0.14 | 1.96 | **+1.20** | -1 / -0 / 2 | 0 / 150 / 354 |

(Medians of 6 per cell, both directions; the artifact has each direction. The walker at 0 ms in (c) came to rest before the border in all 6: the release at 0.1 m past it was in time for it. The loads: (a) and (b) of the walker and the flier 1.2 to 8.9 (the walk at 100 ms had one crossing at 12.1), (c) 1.0 to 2.8. One flier in open air at 50 ms, walking, rested 5.15 m after its release at a load of 6.3: a lone outlier; the others of its cell 0.31 to 0.47.)

- **At 0 ms nothing is lost.** The leaving region hands the avatar over in 20 to 50 ms, and the viewer sees the body pass the border after that, so a stop the viewer decides at the border reaches the region that has the avatar: the blackout is 0 ms, the extra overshoot 0.04 to 0.12 m (ADR 0045's "today" at 0 ms: about 0.3 m for the flier, 0.1 for the walker, inferred; **measured 0.05 and 0.12**; the blackout, inferred about 18 ms, **measured median 25 to 50 ms at the worst timing** and zero otherwise).
- **At the worst timing the blackout is three one-way delays: 152 ms at 50 ms, 300 ms at 100 ms (flier; the walker's 150 at 100 ms has a spread of 0 to 354 because its release is placed within 0.1 m and a walker covers 0.1 m in 26 ms: some arrive before the crossing began and are applied).** The ADR inferred **4L + 18 ms** (218 and 418 ms); the cause of the difference is the viewer's own
  one-way delay of the news: the region left queues `CrossedRegion` (L to the viewer), the viewer's `CompleteAgentMovement` takes L to the new region and its `AgentMovementComplete` L back, so the viewer's own region changes **3L** after the crossing began, and a control that arrives at the old region just after the crossing began has waited 2L for the switch and L more for its own trip,
  of which only the 2L (plus the work) is beyond the control's own delay: 3L in the harness's accounting (a control that arrives at the old region at the border was sent L before it; "from the viewer's change to the region applying it, minus L" is then 3L + the work). It is a refinement of the inferred figure, not a refutation of its size.
- **The extra overshoot at the worst timing is the ADR's number**: flier **+2.46 m at 50 ms and +4.69 m at 100 ms** (inferred 2.6 and 4.9), walker **+0.53 and +1.20 m** (inferred 0.6 and 1.2). **A stop decided when the viewer sees the body 1 m past the border (b) loses less: +0.36 and +1.08 m (flier), +0.02 and +0.14 m (walker)**, because by then the viewer's own region is about to change.
  The extra overshoot is, to a good approximation, the speed times the blackout (15.36 m/s x 0.30 s = 4.6 m).
- **The target** (ADR 0045: extra overshoot at most 0.3 m + speed x 0.05 s: 1.1 m for the flier, 0.3 m for the walker; controls blackout at most 50 ms) **is not met today at the worst timing at 50 ms and 100 ms** (fliers +2.46 and +4.69 m, walkers +0.53 and +1.20 m, blackouts 152 and 300 ms) **and is met at 0 ms**.

### A vehicle turned at the border: the script takes the driver's controls through a crossing, and at a delay the turn is late by about 1.5 delays

`crossing-vehicle.lsl` has a `STEERABLE` variant (the guards' script does not use it): the sled asks its driver for `PERMISSION_TAKE_CONTROLS` (granted at once for a seated avatar), takes `CONTROL_ROT_LEFT` with `pass_on` true, and when the key goes down it turns left with the angular motor for 0.6 s, once.
The harness holds the key down for a second (an update every 50 ms) (a) in open air, early enough for the one-second window to end before the border (1.6 x the speed plus the round trip plus 8 m before it) and (b) when the vehicle passes the border by the viewer's own view. **The finding: the vehicle script does
receive the driver's controls through a crossing today**: the rider's controls are registered again at its root in the region entered (`ContinueSitAsRootAgent`, `OnCrossedAvatarReady`) and a turn command at the border is taken and turned on in all 12 crossings at 0 ms and all 12 at 100 ms (**the question is not whether, but when**). The heading change and the sideways offset are read **1 s plus two one-way delays after the command**
(the same time in open air and at the border; the viewer's own clock), 3 crossings each way per cell, 48 crossings, all clean (load 0.6 to 3.9):

| vehicle | one-way ms | open air: heading change deg | at the border: heading change deg | heading error deg | open air: offset m | at the border: offset m | offset error m | blackout of the turn key at the border ms min / median / max |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 20 m/s | 0 | +25.1 | +25.7 | +0.6 | 3.70 | 3.74 | +0.04 | -1 / 0 / 26 |
| 40 m/s | 0 | +25.6 | +26.5 | +0.8 | 7.58 | 7.72 | +0.15 | 0 / 0 / 51 |
| 20 m/s | 100 | +25.2 | +15.1 | **-10.1** | 3.73 | 1.38 | **-2.35** | 150 / 151 / 202 |
| 40 m/s | 100 | +25.6 | +13.7 | **-11.9** | 7.61 | 2.58 | **-5.03** | 151 / 160 / 202 |

- **At 0 ms a turn at the border is as good as in open air** (heading within 1 degree, offset within 0.15 m): ADR 0045's row "within 2 degrees and 1 m" is already met on loopback. **At 100 ms it is not met**: the key reaches the vehicle's script 150 to 200 ms after it could have (the blackout column, region B applying it, in all 12), so at the time the open-air turn is done the vehicle's turn is still going:
  12 degrees and 5 m behind at 40 m/s. (The harness reads a fixed time after the command, so a late turn shows as a smaller change; the turn's settled heading, 1 s after the window, is 40 to 43 degrees in the 0 ms cells and 34 to 43 at 100 ms.) The row's "Today" cells: **0 ms: +0.8 degrees and +0.15 m; 100 ms: -11.9 degrees and -5.03 m** (40 m/s; 50 ms was not run).
- **Not asked for, seen**: the 40 m/s vehicle that turned left in open air and then crossed (at about 25 degrees to the border) had pops of 0.9 to 1.2 m eastwards and 1.8 to 2.9 m westwards (the guards' limit for a straight 40 m/s crossing is 1.8 m; 20 m/s: 0.4 to 0.6 m both ways). The guards drive no turned vehicle at 40 m/s; the westward excess is not explained.


### The 250 ms row: every crossing clean, the margin to the viewer's one-second cap is about 0.46 s

The latency characterisation at 250 ms one way for walking, flying and the 40 m/s vehicle (3 crossings each way, 18, all clean, load 0.65 to 3.5):

| scenario | crossings | outcomes | pop m | dip m | speed change m/s | border to first update s | longest gap in window s | viewer_arrival ms | not simulated (est.) ms |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| walk @250 ms | 6 | 6 clean | 0.04 to 0.18 (medians 0.08 A to B, 0.16 B to A) | 0.00 | +0.00 | 0.531 / 0.541 / 0.582 | 5.38 / 5.39 / 5.43 | 502 / 502 / 508 | 503 / 504 / 552 |
| fly @250 ms | 6 | 6 clean | 0.45 / 0.48 / 0.52 | 0.00 | +0.00 | 0.518 / 0.539 / 0.561 | 2.65 / 4.04 / 4.06 | 501 / 502 / 505 | 503 / 503 / 509 |
| vehicle 40 m/s @250 ms | 6 | 6 clean | 0.48 / 0.60 / 0.88 | 0.00 | +0.45 / +0.68 / +1.04 | 0.000 / 0.033 / 0.121 | 0.96 / 0.97 / 0.99 | 501 / 501 / 502 | 502 / 503 / 503 |

- **The window is two one-way delays plus a millisecond or two, as at 50 and 100 ms** (`viewer_arrival` 501 to 508 ms; `upgrade` 0.3 to 1.0 ms) and **the neighbour's dead reckoning still hides it for steady motion**: the walk's pop 0.08 m, the flier's 0.48 m, the vehicle's 0.60 m are the 0 ms values.
- **The avatar's first update from the region entered comes 0.52 to 0.58 s after the border, which is 2L plus 25 to 80 ms; the viewer stops extrapolating a body at one second past the border, so the cap is reached at about 470 ms one way (the ADR said about 450) for an avatar**, a margin of 0.42 to 0.48 s at 250 ms. **For the avatar on a vehicle** the first update from the region entered was 0.654 s after the vehicle passed the border
  in the run's first crossing (the harness note), 2L + 0.15 s: its cap is at about 425 ms. ADR 0045's row ("every crossing clean at 250 ms one way") **holds today**: nothing to fix at 250 ms.
- A **cold first crossing** shows in the vehicle's transit (23.9 ms to the send, 55 ms to the add, 54 ms of interpolation: the first object crossing of the run) and in `prepare` of that crossing (84 ms before the suspend: the wait for the object).

### An avatar wearing 10 attachments, 5 with scripts, arrives

(Walking across, 3 each way, 6 crossings; each in a session of its own that first wears the attachments (the harness attaches objects from the world with `ObjectAttach`, and the region saves the worn list for such an attachment, so a login restores all of them: `WornAttachmentsLoginTests`). Every script is a new asset, so each is compiled for the first time in the
region it arrives in; the first crossing east is also the first object crossing into that region process. Load 0.8 to 1.6.)

| crossing | direction | attachments that came | `attachments` phase ms | scripts started | each script's start after its request ms (min / median / max) | the phase plus the longest start ms |
| --- | --- | --- | --- | --- | --- | --- |
| 1 (the first into B: a fresh process) | A to B | 10 | 43.4 | 5 | 22 / 31 / 32 | 76 |
| 2 (the first into A for these scripts) | B to A | 10 | 29.1 | 5 | 11 / 13 / 30 | 59 |
| 3 | A to B | 10 | 7.6 | 5 | 2 / 5 / 55 | 63 |
| 4 | B to A | 10 | 8.9 | 5 | 3 / 6 / 44 | 53 |
| 5 | A to B | 10 | 12.2 | 5 | 2 / 8 / 43 | 55 |
| 6 | B to A | 10 | 8.4 | 5 | 2 / 4 / 43 | 52 |

- **The `attachments` phase of the arrival is 8 to 43 ms for ten attachments** (median 10.6 ms), against the 0.4 ms of an avatar with none and the estimate of 1 to 15 ms (inventory reads are inside it): the first crossing into a fresh region process is 43 ms, the others 7.6 to 29. It runs inside `upgrade`, which runs before the release: it lengthens the time nobody simulates the avatar by that much (up to 43 ms here).
- **A script is running 2 to 55 ms after its start was asked for** (a crossed script is loaded from its asset and compiled in the region entered; no bytecode crosses): the first into a region 22 to 32 ms, then 2 to 55 ms, **the whole set 52 to 76 ms after the root began to rez the attachments**. **This does not justify a script pre-warm** (ADR 0045's Alternatives) **or a question about bytecode on the wire** (ADR 0046): a resident whose scripts
  start 50 to 80 ms after the avatar arrives would not notice it, and a region that has not run a script before does it in 22 to 32 ms each. What it does say is that the last two of the five scripts started 43 to 55 ms after their request in five of the six crossings, which looks like the loader working through them in turn (not checked); with 20 scripted attachments that could be some hundred ms, the number to look at with many scripted attachments.


### The spike's bounce, and a harness that stays honest on a loaded machine

ADR 0045's spike ended with the first stop at the border bouncing 8.5 m back inside the region it was leaving and the harness then failing to connect the viewer to the neighbour. **What was found:**

- **The key release does not make a body drift back.** 114 stops (the 108 above and 6 more under an artificial load, below) with the key let go in open air, at the border and timed to the crossing: none bounced, none was refused (the regions' `rolled_back` and `failed` ends: none), and the open-air stops rested 0.0 to 0.4 m (a flier) and -0.1 to 0.2 m (a walker) from the release at 0 ms.
- **The 8.5 m was a refused crossing's bounce-back.** A crossing that fails after it began puts the avatar back inside the edge by **twice its velocity** (`TransitBeginState`: `pos + (-velocity x 2)`), 7.7 m for a walker at 3.84 m/s, plus the 0.8 m it had gone past the line: 8.5 m. That the spike's walk at the border was refused or rolled back and bounced is the reading that fits the number (the spike's own logs are gone): the bounce of a crossing that did not happen, not a stop.
- **What stops a crossing, and then the harness, is the machine.** The first attempt at the 250 ms row met loads of 13 to 17 at its third crossing (another process of the owner's machine: the run's own load is about 2 to 4): that crossing "stuck at the border" (the leaving region logged `suspend` and nothing after), a login took **21 s** (`[BASE HTTP SERVER]: Slow handling of 100 POST /xmlrpc/expect_user ... took 21453ms`), and from then on **every login failed with "The requested region is not available and
  no alternative login region could be found. (Grid down?)" for the remaining 15 crossings and 13 minutes, although the load had fallen back to 1.5 to 4**: the same signature as the spike. **Not explained**: CPU load alone does not do it (40 busy loops, a load of 27 to 44 for 2.7 minutes: all 6 stops at the border crossed, in 6 to 62 ms each, nothing refused), so something else that ran on the machine then stalled the regions' HTTP server and left the world broken; the
  user server's answer says the region was not available; why it stayed so was not found.
- **What the committed scenarios do about it**: every characterisation starts each crossing only when the one-minute load is under 4 (`WaitForQuietMachine`, at most 20 minutes, `HALCYON_CROSSING_QUIET_WAIT_MINUTES`; the load at each crossing is a column of every table), retries a crossing the harness could not make or a region refused once (and says so in the run's note), counts a refused crossing as refused and not as a stop (the outcome `refused: rolled_back (reason)`), and **stops with a clear failure after three crossings in a row that could not be made** instead of running the
  rest of the cell against a broken world. The guards are unchanged (they assert; a crossing that fails fails them).

### The cost of the harness additions

The guards' ten tests run in 19.8 minutes (one fixture of four tests each at most 6 minutes; the world starts in about a minute per fixture; the characterisations' additions do not touch the guards' path but for a recorder field and the quiet wait, which a guard does not call). The characterisations, on a quiet machine, 3 crossings each way per cell: the stop 25.7 minutes for the open-air and
border placements (72 crossings at three delays) and 11.1 for the timed one (36), the turn 24.8 minutes (48 crossings), the attachments 4.1 (6 crossings, each wearing 10 attachments first), the 250 ms row 9.0 (18). About 20 to 25 seconds a crossing on foot, 35 to 50 for a vehicle, 25 more to wear the attachments. None of them is in the viewer run (`[Explicit]`: `CrossingSmoothnessTargetsTests` is listed in the runner's `EXPLICIT_TESTS` with its three tests).

**The guards were run twice.** First, all ten, **10 of 10 passed** (19.8 minutes; the load at the 60 crossings 0.98 to 28.8, median 2.7; the one at 28.8 was a stray burst of the owner's machine). Then again on the final harness, with the owner's viewer and another worktree's build running on the machine (the load was 5 to 52 for the whole run, which a "quiet machine" excludes; it was waited for for 20 minutes and did not come): **7 passed and 3 failed**, the
vehicle guards that came after the load rose, **each with the harness's world-broken signature** ("the viewer did not connect", "The requested region is not available ... (Grid down?)"), not with a crossing outside its limits; the three were run again at a load of 3.9 to 19 and **passed**. That is the failure described in "The spike's bounce": a guard does not wait for a quiet machine or retry (it asserts), so on a loaded machine it can fail for the world and not for the crossing; read its failure message before its numbers.

### What this fills in ADR 0045's acceptance table (the "Today" cells)

| Measure | Today 0 ms | Today 50 ms | Today 100 ms | |
| --- | --- | --- | --- | --- |
| `prepare` of an avatar on foot | 0.4 / 19.4 / 29.8 ms (the sum of `suspend` 0.0 / 0.0 / 0.7 and `flush` 0.4 / 19.4 / 29.7; 30 crossings) | the same | the same | **measured** |
| Extra overshoot, flier, at the border (b) / timed to the crossing (c) | +0.04 / +0.05 m | +0.36 / **+2.46 m** | +1.08 / **+4.69 m** | **measured** (inferred: 0.3, 2.6, 4.9) |
| The same for a walker | +0.05 / +0.12 m | +0.02 / **+0.53 m** | +0.14 / **+1.20 m** | **measured** (inferred: 0.1, 0.6, 1.2) |
| Controls blackout (flier; (b) median / (c) median, range) | 0 / 25 (0 to 103) ms | 50 / 152 (0 to 201) | 76 / 300 (300 to 354) | **measured** (inferred: 18, 218, 418: 3L at worst, not 4L) |
| A vehicle at 40 m/s turned at the border: heading error and offset 1 s (+ 2L) after | +0.8 degrees, +0.15 m | (not run) | **-11.9 degrees, -5.03 m** | **measured** (20 m/s: +0.6 degrees, +0.04 m; -10.1 degrees, -2.35 m) |
| Crossing pop of the vehicle at 40 m/s | 0.61 / 0.69 m (this run, 6 crossings) | | | the object's transit time (0.5 ms warm, 0.02 m) is **not** the cause; see above |
| *After 63c-4:* a vehicle at 40 m/s turned at the border, heading error and offset | +0.9 degrees, +0.17 m | (not run) | **-0.3 degrees, -0.14 m** | **met** (20 m/s: +0.2 degrees, +0.04 m; -0.3 degrees, -0.03 m); see [A rider is held from the acceptance](#a-rider-is-held-from-the-acceptance-handoff-brief-63c-4-then-adr-0048) |
| *After 63c-4:* the pop of the vehicle at 40 m/s above its steady pop | +0.11 m | +0.21 m | +0.21 m | **not met by 0.01 m at 50 and 100 ms, not relaxed**; the object's transit time was not carried (0.02 m) |
| 250 ms one way | every crossing clean (18 of 18); border to the first update 0.52 to 0.58 s | | | **measured**; the viewer's cap is reached at about 470 ms one way (avatar) and 425 (a rider) |
| Attachments (10, 5 scripted) | `attachments` 7.6 to 43.4 ms; scripts running 52 to 76 ms after the root began to rez | | | **measured**; no pre-warm needed |


### After stage 63c-2: the controls reach the region entered; the stop's overshoot does not fall yet

> [!WARNING]
> **Provisional** ([the quiet-machine figures](#the-quiet-machine-figures-2026-12-07) replace these). Measured on 2026-12-07 on a shared machine (a 32-thread host with the owner's developer grid, 23 containers, beside it; other worktrees' tests came and went): the one-minute load average was 4.3 at the start of the stop run and 2.8 at its end (1.3 to 4.2 at the crossings themselves, 12 at the start of one cell, one burst to 23 between cells), 3.6 to 2.5 for the guards and 2.0 to 2.2 for the viewer fixture; `docker ps` listed 37 containers at the start of the stop run (a rolling-upgrade test grid of another worktree among them) and 23 from its end on. **3 crossings each way per cell**, as in 63c-0; `HALCYON_CROSSING_QUIET_WAIT_MINUTES=3` (the default wait of 20 minutes for a quiet machine was shortened, so a cell can have started at a load above 4). The run took 1 h 5 min.

`AStopAtTheBorder` as in the 63c-0 section above, on the 63c-2 branch (medians of 6 per cell, both directions; the 63c-0 values are in the table above):

| body | one-way ms | open air: overshoot m | (b) at the border: extra m (63c-0 in brackets) | (c) timed: extra m (63c-0) | blackout (c) median ms (63c-0), range | blackout (b) median ms (63c-0) |
| --- | --- | --- | --- | --- | --- | --- |
| fly | 0 | 0.27 | -0.06 (+0.04) | -0.24 (+0.05) | 0 (25), -1 to 1 | 0 (0) |
| fly | 50 | 1.72 | +0.01 (+0.36) | **+2.21** (+2.46) | 1 (152), 0 to 4 | 0 (50) |
| fly | 100 | 3.30 | **+0.87** (+1.08) | **+4.29** (+4.69) | 0 (300), 0 to 1 | **50** (76), -0 to 53 |
| walk | 0 | -0.03 | +0.05 (+0.05) | +0.05 (+0.12), **0 of 6 crossed** | 0 (50) | 0 (0) |
| walk | 50 | 0.14 | +0.06 (+0.02) | +0.00 (+0.53), **0 of 6 crossed** | -1 (152) | -1 (0) |
| walk | 100 | 0.32 | +0.03 (+0.14) | -0.04 (+1.20), **0 of 6 crossed** | -0 (150) | -0 (-0) |

All 36 stops were made (the stops "crossed", or "stopped before the border" for the open air, as meant) except the walker's timed placement, which **did not cross in any of its 18 runs** (the viewer's release was 0.12 m past the border at 0 ms, 0.27 m before it at 50 ms and 0.63 m before it at 100 ms, and the stop finished before the border): **its (c) cells say nothing about a crossing** and are not compared with 63c-0 (where the same placement came to rest before the border at 0 ms too, and crossed at 50 and 100 ms). Every crossing was applied by the region the viewer's stop was meant for (`applied by` in the artifact) and none was refused or retried.

What the phases show:

- **The controls blackout target (at most 50 ms) is met at the worst timing**: the flier's median is 0 to 1 ms at 0, 50 and 100 ms one way, against 25, 152 and 300 ms. The region entered applies the forwarded stop within a millisecond of the one-way delay at which it would have reached the region left. At the border (b) at 100 ms the blackout is 50 ms (2 to 52 and -0 to 53): that is the harness's own pace (it sends every 50 ms after the release, so a "blackout" includes up to 50 ms of it; the 63c-0 table says so), and it is at the limit by one measurement of 53.
- **The overshoot target (the extra overshoot of a stop at 100 ms at least halved) is not met by this stage alone**: the flier's timed stop at 100 ms has +4.29 m extra against +4.69 m (a fall of 9 percent; halved would be 2.35 m), at 50 ms +2.21 against +2.46 m. At the border (b) it falls from +1.08 to +0.87 m at 100 ms. The walker's cells that crossed are inside the ADR's limit (0.3 m + speed x 0.05 s) in every case, as they were before.
- **Reading**: the blackout no longer explains the overshoot. The control is applied at the region entered with no delay beyond the one the viewer's own message takes, and the body still goes on for about the same distance (4.29 m at 15.36 m/s is 0.28 s, about 2.8 one-way delays at 100 ms). What is left is the time the avatar is in nobody's hands: the region entered keeps it as a child until the viewer's `CompleteAgentMovement` arrives, and the root that is then made starts from the crossing's velocity. That is the unsimulated window that stage 63c-3 (a provisional root at acceptance) closes, and the brief's "at least half" assumed this stage would already take some of it; **it did not, so the ADR's second row is open until 63c-3 and is to be read again then**. This reading is an inference from the numbers and the phases; no single crossing was traced through the region entered's root.

The `CrossingSmoothness` guards (all ten) passed at 0 ms with `HALCYON_CROSSING_REPETITIONS=5` (5 crossings each way), twice (once alone and once inside the viewer fixture below), and the viewer fixture filtered to `Crossing` and `Teleport` (`mise exec -- dotnet test tests/Halcyon.ViewerTests --filter "FullyQualifiedName~Crossing|FullyQualifiedName~Teleport"`) passed **15 of 15** in 40.3 minutes. The phases of an avatar on foot or in flight, from the guards' run (min / median / max ms, 10 crossings each; `prepare` is 63c-1's): `prepare` 0.1 / 0.1 to 0.2 / 0.2 to 1.4, `child_update` 1.3 / 1.5 to 1.7 / 1.7 to 31.5, `handoff` 0.3 to 0.4 / 0.4 to 0.6 / 0.5 to 1.6, `receive` 0.0 / 0.0 to 0.5 / 1.0 to 2.0, `viewer_arrival` 1.2 to 1.3 / 1.4 to 1.5 / 1.5 to 4.1, `upgrade` 0.3 / 0.3 to 0.4 / 0.4 to 10.6; the 63a baseline's `child_update` is 1.1 to 1.4 and `handoff` 0.5 to 0.8, so the phases show no cost of opening the forwarding window. No guard was added or widened.

## The provisional root (handoff brief 63c-3)

**Why.** From the region left's suspend to the region entered's root the avatar was simulated by nobody: about two one-way network times (103 ms at 50 ms one way, 203 at 100), which the region entered hid by dead reckoning, and which made a stop or a turn at the border late by about as much ([ADR 0045](adr/0045-region-crossings-move-authority-with-the-crossing.md) points 2 and 6). The region entered has everything it needs at the acceptance of the crossing's update. It now simulates the avatar from there, and the viewer's `CompleteAgentMovement` finishes the viewer-facing half.

**What happens** (the steps above, 5 and 9, changed):

1. **The time suspended travels with the crossing.** The update carries `SuspendedMilliseconds` (protobuf field 43): the milliseconds from the region left's physics suspend to the send, read from its own clock (a duration, so that no clock has to agree). The region entered moves the avatar's position on by its velocity times that duration plus its own time from the receipt (`CrossingMotion.MovedOn`: at most 3 seconds in all, as the dead reckoning always was, kept inside the region so that it starts no second crossing). A region of the previous minor neither writes nor reads the field: a crossing from one is moved on by the receipt alone.
2. **The provisional root starts at the acceptance** (`ScenePresence.BeginProvisionalRoot`, from `Scene.IncomingChildAgentDataUpdate2`), for a crossing that carries an epoch (the epoch is what lets the region left cancel it and ask about it), that is not a seated avatar and not a bot. The avatar's character is added to the region's physics through `AddToPhysicalScene` (so the run state and flying come with it) at the moved-on position, and run with the update's keys and the controls the region left forwards in the first 5 seconds (`ApplyForwardedControls`, the movement path of `HandleAgentUpdate`). It **sends no viewer anything**: no terse update, no object update, no animation (the presence is a child, and the two terse-update paths return for a provisional avatar). `CheckForBorderCrossing` does not run for it: the heartbeat keeps the character inside the region until the viewer arrives, and a root crosses by the rule of any root.
3. **The viewer arrives.** `MakeRootAgent` takes the character's pose and skips the dead reckoning (kept for a teleport and for a crossing with no provisional character), and `PostProcessMakeRootAgent` adds no second character. The time from the acceptance to here is the `provisional` phase ([metrics.md](metrics.md)).
4. **It ends otherwise** when the region left cancels (below), when no `CompleteAgentMovement` has come 30 seconds after the acceptance (`ProvisionalRules.Timeout`, the region's own timer, in the heartbeat; longer than the region left's whole decision window, below), or when the presence closes: the character is removed, the child agent stays, and the crossing is remembered as cancelled or timed out for 60 seconds, as a **tombstone** keyed by (sender, chain, epoch) (at most 8 per avatar, the oldest dropped). **An acknowledged crossing that runs no character here** (a seated avatar, a bot) has the same 30 second time-out and the same tombstone (`ScenePresence.WatchArrival`, counted `timed_out`, with nothing to remove), so that the region left is told `unknown` in the end and rolls back as 10.0.x did, instead of being answered `provisional` for ever. A tombstone has three effects: a late update of that crossing is refused; a query of it is answered `unknown`; and **the viewer's late `CompleteAgentMovement` of that crossing is refused** (see "What the viewer sees" below), so that this region never makes a second root for an avatar the region left is told it may take back.
5. **At most 64 provisional avatars** in one region (`ProvisionalRules.PerRegion`). A crossing over the cap is refused before anything changes (`403`, counted `over_cap`), so the region left bounces it; a retry of one of the 64 is not over the cap, and with 64 forwarding windows open as well the crossing is taken without a provisional avatar and unforwarded, as in stage 63c-2.

**What a provisional avatar is, in `IsChildAgent` terms.** It stays a **child** (`IsChildAgent` is true: the property says whether a viewer is attached to the presence and the region has told it about the world) until the viewer arrives. Every use of the property in `ScenePresence`, `Scene`, `SceneGraph`, `SceneView`, the script API's sensors and the land module was read and decided once; the table groups them. `IsProvisionalRoot` is the one new question (a child with a provisional character).

| Where | Side of a provisional avatar | Why |
| --- | --- | --- |
| `SensorRepeat` (`llSensor`, `llSensorRepeat` of `AGENT`) | **root**: it is detected | scripts see an avatar the moment the region simulates it; the only script-visible change |
| the physics: its character in the scene, a physical object against its body | **root** | the character is a real one |
| `ScenePresence.ApplyForwardedControls`, `AddNewMovement` | **root**: the movement runs | the avatar moves with the keys it was crossing with |
| `ScenePresence.ApplyAgentUpdate` (what a forwarded control or an update applies) | **root for the movement**, **child for the rest**: no culling, no draw-distance change | those answer a viewer that is not attached yet |
| `SendTerseUpdateToAllClients`, `SendTerseUpdateToClient`, animation and appearance sends | **child**: nothing is sent | "viewer updates do not" (ADR 0045 Consequences) |
| `ScenePresence.Update` | child's branch, plus `UpdateProvisional` (keeps the character inside the region, ends it at the time-out, copies its position to the presence) | no `CheckForBorderCrossing` |
| `ScenePresence.MakeRootAgent`, `PostProcessMakeRootAgent` | the root takes the character | see step 3 |
| `ScenePresence.Close` | the character is removed with the presence | |
| `HandleAgentUpdate` (a viewer's own update), sit, animations, autopilot, climb, vehicle controls, groups, attachments, `ChildAgentDataUpdate` | **child** | requests from a viewer that is not there do nothing |
| parcel access, estate bans, entry checks | decided at the acceptance (`Scene.IncomingChildAgentDataUpdate2`) | an avatar a parcel does not admit is refused before a character exists |
| chat, instant messages, dialogs, sound, sun, wind, estate and land modules, groups, friends, currency | **child** | no viewer is attached, so there is no one to tell |
| `llGetAgentList`, `llGetAgentSize`, `llGetAgentInfo` and the other LSL reads of "an avatar in the region", the region's agent lists and counts, the admin API's `root`/`child` | **child** | an avatar is counted when its viewer is there; a provisional avatar is a child to every reader |

**The cancel, the query and the commit rule** (steps 5 and 6 and the rollback of a crossing). Both calls are `/agent2/<agent id>/<region handle>/crossing/<sender handle>/<chain>/<epoch>` on the grid-key channel ([security.md](security.md#the-cancel-and-the-query-of-a-crossing-handoff-brief-63c-3) has every check): `DELETE` removes the provisional character of that crossing and keeps the child (a cancel that comes before its update records the chain and the epoch, so the late update is refused; a cancel never takes a root back to a child), `GET` answers `provisional`, `root`, `superseded` or `unknown`. The path carries the sender and the chain because there is no body, and because an epoch is only meaningful within its chain. Both are sent **only to a region that acknowledged the epoch** (`X-Halcyon-Authority-Epoch`); a crossing that was not acknowledged has none of this and keeps today's rollback and its timeout.

- **A failure before `CrossedRegion` is queued** (the update refused or lost, the event not queued): the rollback sends the cancel first and then makes the avatar a root again, as before.
- **After it is queued** the region left never makes the avatar a root on its own. When the release does not come in 10 s (`InTransitAvatar.WaitForRelease`, `CommitRules.ReleaseWait`) it asks the region entered, and goes on asking until it is told something it can act on:
  - `root`: the release was lost and the crossing is done.
  - `superseded`: the region entered took the crossing, the avatar became a root there and has gone on since (to a third region, back here, by a teleport, or its presence there has closed): the crossing is done, and the region left treats it as `root` and **never** rolls back. When the avatar has come back **here** by a later crossing, the region left releases only the old copies of its attachments (the ones still in transit) and touches nothing of the returned avatar.
  - `unknown`: the region entered holds no such crossing (cancelled, timed out, never taken) and, from its tombstone, **refuses the viewer's late arrival**, so the region left cancels and takes the avatar back as a root: exactly one root.
  - `provisional`: the viewer is still on its way. Asked again every 2 s (`CommitRules.QueryInterval`); the region entered's own time-out ends it with `unknown`, and the asking is bounded a little past that (`CommitRules.MaxProvisionalPolls`).
  - **no answer** (a time-out, a `400` or `404` of a region of the previous minor, a word that is not an answer): asked again, 3 tries in all (`CommitRules.QueryAttempts`).
  - **Given up on** (no answer on 3 tries in a row, or `provisional` past the bound): see "Giving up" below.
- **The two durations, side by side.** The region left's *decision window* is `CommitRules.DecisionWindow`: the release wait (10 s) plus the queries and their pauses **when the region entered gives no answer at all** (3 times the 2 s call bound and 2 pauses of 2 s), **20 s**. It is the bound for no answer only: while the region entered answers `provisional` the region left keeps asking every 2 s until the region entered's own time-out turns the answer into `unknown` (the asking is bounded a little past that, `CommitRules.MaxProvisionalPolls`). The region entered's provisional time-out, `ProvisionalRules.Timeout`, is **30 s** from the acceptance and starts a little before the window does (the region left queues `CrossedRegion` after the acceptance). They are ordered so that while the region left is still deciding, the region entered answers `provisional` or `root` and never an `unknown` because its own timer ran out first; the test `TheRegionEnteredsTimeOutIsLongerThanTheRegionLeftsWholeDecisionWindow` pins the order and asks 5 s of room. The time-out was 10 s in ADR 0045's text; the region left's own 10 s wait made that too short to keep the order.
- **Never two roots, and its one residual.** The region left takes the avatar back only on `unknown`, so `unknown` is answered only for a crossing the region entered **holds no record of taking**: one it never took, cancelled or timed out (and then refuses the viewer's late arrival). A crossing it took is remembered in the region for 60 s once the viewer's arrival has made the avatar a root (`TakenCrossings`: avatar, sender, chain and epoch, at most 256), so a region that took it and whose avatar has gone on or whose presence has closed says `superseded`, never `unknown`. **The residual:** a region entered that took the crossing and then **restarted** has lost its records and answers `unknown`: the region left takes the avatar back while the viewer is still attached to the restarted region entered, which no longer holds the avatar: one root (here), and a viewer stranded on the region entered until its circuit there times out and the resident logs in again. It needs the release lost, the region entered restarted and the viewer attached to it within a window of seconds. And the rollback itself is guarded: it never makes a presence that is already a root (or that has come back here by a later crossing) a root again, never starts the old attachment copies' scripts beside the returned avatar's, and never drops a presence at the region entered (all counted `rollback_skipped`).
- **What the viewer sees when the late arrival is refused.** The region entered drops the viewer's `CompleteAgentMovement` as it already drops a duplicate one (`ScenePresence.CompleteMovement` returns without a reply): **no `AgentMovementComplete` is sent**, no kick, no message. The viewer's own region changes only when that message arrives (ADR 0045 context, point 2), so its controls were going to the region left all along, and the region left has taken the avatar back as a root: the resident sees a crossing that did not happen, and the avatar is put back inside the edge by the rollback's bounce. The region entered keeps a child agent of the viewer (the neighbour's circuit it already had), counts `arrival_refused` and writes one line with the agent's id, the sending region and the epoch.
- **Giving up** (`SendAvatarState.CompleteHandoff`; this deliberately supersedes ADR 0045 point 6's "an avatar is never lost: the viewer's circuit to one of them is live"). When the region entered cannot be made to say what became of the avatar, the region left does not keep a ghost (an avatar that has meanwhile come back to this region by a later crossing is never given up on): the crossing is counted `rolled_back` with reason `unreachable`, the tail of a successful crossing runs (the attachments are gone from this scene, the seat is released, the viewers here are sent the kill, the avatar-left event fires), and **the viewer's circuit to this region is closed with a message** (`IClientAPI.KickEvenIfChild`: a `KickUser`, which `Kick` does not send to a child presence) and the avatar's presence here is removed. **What the resident sees:** a viewer that was still attached here (it never reached the region entered) is logged out with "The region you were crossing into did not answer, so the crossing could not be finished. Please log in again." instead of standing frozen in a region that no longer simulates it. **The known price:** a viewer that did reach the region entered, in the rare case that the release was lost *and* the region entered cannot be asked, is logged out as well by the same message, and its avatar at the region entered is removed when that circuit times out. An operator finds it by the log line `[CROSSING]: gave up on the crossing of <agent id> to region <handle> (chain <chain>, epoch <epoch>)` at error level (ids only) and the crossing counted `rolled_back` / `unreachable`.
- **Each branch is tested with a fake region client** (`CrossingCancelAndQueryTests`), including a region of the previous minor modelled as `400` and `404`, and what a give-up leaves behind (no attachment in this scene, a kill sent, no seat held, the circuit closed).
- **An update whose answer was lost** (the call failed, not refused) sends the region entered the cancel (the `DELETE` only, never the query), so that a region that took it does not simulate a body for its whole time-out; a region of 10.0.x answers `400` or `404`, which is harmless.

**Measured** (the harness of [Latency](#latency) and [What the region measures](#what-the-region-measures); the figures are the minimum, median and maximum of 6 crossings, 3 each way, of a flier and a walker). **These tables are provisional** ([the quiet-machine figures](#the-quiet-machine-figures-2026-12-07) replace them). They were taken on a shared development machine with the other containers of the developer's grid running (24 lines of `docker ps`, a load average of 1.4 to 4.7 recorded per run in the artifact and per row below), through the delayed in-process relay of `CrossingLatency` (a one-way delay applied to the two regions' UDP and HTTP traffic, none of the viewer's own), and with 3 crossings in each direction per cell, which is little for a maximum; the first crossing of a session also pays the cold start of the process (the 18 to 25 ms maxima below). The run was made on a build before the last two merges of the base branch, which touch neither the crossing nor the harness. Repeat them on a quiet machine before quoting one.

How the column is defined now: **not simulated** is the time from the region left's physics suspend to the first heartbeat of the provisional character in the region entered, read from the two regions' clocks as the sum of the suspended time the update carries and the region entered's own time from the receipt (`BeginProvisionalRoot`'s debug line, `[CROSSING] ... provisional root started ... ms after the suspend in the region left`). The column of earlier stages was an estimate, `child_update + viewer_arrival + upgrade`, which is what the brief called "the time nobody simulates" before the avatar was simulated at the acceptance; it was about 3.8 ms at 0 ms one way and 104 ms at 50 ms (two one-way times), and is no longer a figure of the harness. The harness's own relay adds the one-way delay to the `viewer_arrival` phase only, because that is what it models of the viewer's two crossings of the network.

Latency (a flier and a walker crossing in both directions):

| scenario | one-way ms | crossings | outcomes | pop m | dip m | speed change m/s | border to first update s | viewer_arrival ms | **not simulated ms** | load |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| fly | 0 | 6 | 6 clean | 0.46 / 0.54 / 0.79 | 0.00 / 0.00 / 0.00 | 0.00 / 0.00 / 0.00 | 0.000 / 0.000 / 0.019 | 1.3 / 1.4 / 1.6 | 0.3 / 0.3 / 1.4 | 3.1 to 3.9 |
| fly | 50 | 6 | 6 clean | 0.31 / 0.48 / 0.62 | -1.38 / 0.00 / 0.00 | 0.00 / 0.00 / 0.00 | 0.077 / 0.090 / 0.105 | 101.5 / 101.6 / 103.5 | 0.3 / 0.3 / 1.3 | 3.0 to 4.0 |
| fly | 100 | 6 | 6 clean | 0.23 / 0.42 / 0.54 | 0.00 / 0.00 / 0.00 | 0.00 / 0.00 / 0.00 | 0.178 / 0.193 / 0.202 | 201.4 / 201.6 / 201.7 | 0.3 / 0.3 / 0.4 | 2.0 to 2.9 |
| fly | 250 | 6 | 6 clean | 0.32 / 0.43 / 0.48 | -5.54 / 0.00 / 0.00 | 0.00 / 0.00 / 0.00 | 0.478 / 0.502 / 0.523 | 501.4 / 501.5 / 502.3 | 0.3 / 0.3 / 1.3 | 2.2 to 2.8 |
| walk | 0 | 6 | 6 clean | 0.01 / 0.05 / 0.09 | 0.00 / 0.00 / 0.00 | 0.00 / 0.00 / 0.00 | 0.000 / 0.024 / 0.069 | 1.4 / 1.6 / 9.0 | 0.3 / 0.9 / 23.6 | 3.0 to 3.8 |
| walk | 50 | 6 | 6 clean | 0.02 / 0.04 / 0.06 | 0.00 / 0.00 / 0.00 | 0.00 / 0.00 / 0.00 | 0.103 / 0.124 / 0.140 | 101.4 / 101.5 / 101.6 | 0.3 / 0.8 / 1.3 | 3.4 to 4.0 |
| walk | 100 | 6 | 6 clean | 0.02 / 0.02 / 0.04 | 0.00 / 0.00 / 0.00 | 0.00 / 0.00 / 0.00 | 0.185 / 0.224 / 0.242 | 201.4 / 201.5 / 201.7 | 0.3 / 0.4 / 1.5 | 2.9 to 4.0 |
| walk | 250 | 6 | 6 clean | 0.01 / 0.03 / 0.04 | 0.00 / 0.00 / 0.00 | 0.00 / 0.00 / 0.00 | 0.488 / 0.525 / 0.567 | 501.5 / 501.7 / 516.1 | 0.3 / 0.9 / 23.6 | 2.5 to 3.8 |

The stop (the `CrossingSmoothnessTargetsTests` guards): the avatar crosses at speed and the viewer releases the keys at the border. The overshoot is the distance past the point where the stop would have come to rest with no delay; the extra overshoot is the crossing's own, the same stop in open air subtracted:

| scenario | one-way ms | overshoot in open air m (median) | overshoot at the border m | overshoot timed to the crossing m | extra at the border m | extra timed to the crossing m | allowed m |
| --- | --- | --- | --- | --- | --- | --- | --- |
| flier, 15.4 m/s | 0 | 0.19 | 0.17 | 0.22 | -0.02 | +0.03 | 1.07 |
| flier, 15.4 m/s | 50 | 1.71 | 2.06 | 1.98 | +0.35 | +0.27 | 1.07 |
| flier, 15.4 m/s | 100 | 3.37 | 4.01 | 3.38 | +0.64 | +0.01 | 1.07 |
| walker, 1.6 m/s | 0 | 0.00 | 0.02 | 0.01 (did not cross) | +0.02 | not a crossing | 0.38 |
| walker, 1.6 m/s | 50 | 0.17 | 0.20 | 0.13 (did not cross) | +0.03 | not a crossing | 0.38 |
| walker, 1.6 m/s | 100 | 0.30 | 0.34 | 0.28 (did not cross) | +0.04 | not a crossing | 0.38 |

What the figures say, against the targets of the stage:

- **Not simulated at most 10 ms: met, apart from the cold start.** The median is 0.3 to 0.9 ms in every cell, and 0.3 to 1.5 ms in all but 4 of the 48 crossings of the latency runs; the 4 are the first crossing of a session (18 to 24 ms). The time does not grow with the delay: it is the region entered's own, because the suspended time travels with the update. At 100 ms one way the earlier stages left 203 ms.
- **Extra overshoot within 0.3 m plus the speed times 0.05 s: met.** The flier's largest extra is +0.64 m at 100 ms against 1.07 allowed, and the walker's +0.04 m against 0.38. The overshoot of a stop is mostly the delay itself (the open-air column): the viewer's release reaches the region after one way, which no crossing can change. The walker's "timed to the crossing" cell never crossed (the stop came first), so it does not measure the crossing; the allowance is met trivially there and the cell proves nothing.
- **All 48 crossings of the latency runs finished `clean`** at 0, 50, 100 and 250 ms one way (6 each of flier and walker per delay): no duplicate, no out-of-order update, no speed change, no dip. The stop runs counted one duplicate update in 4 of the 12 `timed to the crossing` crossings of the flier at 50 and 100 ms (the same update seen twice; the cause was not investigated), none out of order.
- **The pop** (the step of the avatar at the border) is unchanged by this stage at 0.2 to 0.8 m for a flier and under 0.1 m for a walker, and is the stage 63c-1 and 63c-2 figure: the provisional root takes the avatar from the update's position and moves it on by the suspended time, so the pop is the difference between a flier's real speed and its last sent one.

The guards of the harness (`CrossingTargetsTests`, `CrossingSmoothnessTests`, `CrossingSmoothnessTargetsTests`) and the `Teleport` fixtures run with `mise run test:viewer` and the filter `Crossing|Teleport`; `HALCYON_CROSSING_LATENCY_MS` selects the one-way delay (the 250 ms run is one with that variable set) and `HALCYON_CROSSING_QUIET_WAIT_MINUTES` the wait for a quiet machine.

**Can the harness run a 10.0.1 neighbour?** Not today, and the unit tests are what cover a mixed pair. The harness starts each region as a child process of the one build under `artifacts/bin/Halcyon/debug` (`TestGrid.StartSimulator`), so both regions are of the branch. A region of 10.0.1 as the neighbour needs: a build of the `v10.0.1` tag in a worktree of its own; a way to point one `ChildProcess` at that build (a setting such as `HALCYON_TEST_REGION_BIN`, read by `TestGrid.StartSimulator`, which does not exist); and the run directory the harness writes for the region (`SimulatorRunDirectory`) to hold only keys 10.0.1 reads (unknown keys are ignored, so this should hold, but it is not tested). With that, a crossing between the two would show the old gap in the `not simulated` column of the region left only, because a 10.0.1 region entered writes no `provisional root started` line, and would show that the crossing keeps 10.0.x behaviour: no epoch acknowledged, no cancel, no query, the 10-second time-out. What the unit tests of `CrossingCancelAndQueryTests` model today is the neighbour's answer: `400` and `404` for the two new calls, and a response with no `X-Halcyon-Authority-Epoch` header.

**Known limits and what is not tested.**

- A **seated** avatar and a **bot** get no provisional root: they cross as before, simulated by nobody for the gap (the vehicle is what moves a rider), and an acknowledged crossing of one has the 30 s time-out and the tombstone all the same. A seated rider is on its seat, with the scripts' controls registered, from the acceptance (stage 63c-4). The platform crossing ([Riding a platform across a border](#riding-a-platform-across-a-border-handoff-brief-63d-stage-a)) is unchanged.
- The **collision events** of a script for a provisional avatar are not tested: the physics treats the character as a real one, and the event path to a script for an avatar that is a child is not exercised. `llSensor` is.
- A **teleport** has no provisional root (it has no region left that keeps the avatar until the release).
- The **30-second time-out**, the tombstones' 60 seconds and the **cap of 64** are the region's own (`ProvisionalRules`), not settings; so are the region left's durations (`CommitRules`).
- A cancel runs **once** (two seconds): a lost cancel is cleaned up by the time-out at the region entered. A query is tried 3 times, and a **region entered that is down** for all of them ends in the give-up above: the avatar is removed here and the viewer's circuit is closed, counted `rolled_back` with reason `unreachable`. This is the cost of never making a second root, and the log line above is what an operator reads when it happens.
- A crossing for which the region entered **runs no provisional avatar** (a seated avatar, a bot) has the 30 s arrival watch and the tombstone of the provisional root (stage 63c-3), and ends with `unknown` when it runs out; for a rider, the time-out also takes it off its seat and releases its controls (stage 63c-4).

<a id="a-rider-is-on-its-seat-at-the-acceptance-handoff-brief-63c-4"></a>

## A rider is held from the acceptance (handoff brief 63c-4, then ADR 0048)

**Why.** A vehicle crosses first and its scripts run at once; its riders cross after it. Until 10.1 the region entered put a rider on its seat, and told the vehicle's scripts that the avatar had crossed (`LSLSystemAPI.OnGroupCrossedAvatarReady`, which makes the script take the rider's controls again: `llTakeControls` is not saved with a crossing), only when the rider's viewer arrived (`ScenePresence.ContinueSitAsRootAgent`), about four one-way delays after the crossing began. The controls that the region left forwards from the acceptance (63c-2, `AcceptForwardedControls`) found no script that had taken them, so a driver's turn at the border was taken only when the viewer's own first update came: **late by about 1.5 delays** at a delay of 100 ms ("A vehicle turned at the border"). The provisional root of 63c-3 could not help, because a seated avatar has no character of its own (the vehicle is what moves). 63c-4 put the rider on its seat at the acceptance as a child; [ADR 0048](adr/0048-a-slow-rider-never-holds-a-vehicle.md) replaces that child with a **held avatar** (below), so that the rider is there for everyone from the acceptance.

**What happens now** (ADR 0048 points 1 to 4 and 10, the first hop). For a crossing the region entered acknowledged (it took the epoch, `X-Halcyon-Authority-Epoch`) of a rider whose vehicle is already here:

1. **At the acceptance** (`Scene.IncomingChildAgentDataUpdate2`, after the forwarding window and the arrival watch are decided) the rider is **held** (`ScenePresence.BeginHeld`): the viewer's client (its neighbour circuit here) is **parked**, kept by the presence with its circuit and event queue open and detached from the presence's events except its `CompleteAgentMovement`; a **stand-in client** of the region's own (`HeldClient`, a `SilentClient` as the bot's client is, made from the rider's circuit data: agent, session, secure session, circuit code) becomes the presence's client; and the presence becomes a **root** as an arriving rider does (`MakeRootAgent`'s seated branch): the location is reported (`SetRootAgentScene`), a new local id, seated without a `changed` event, `AvatarsToExpect` counted down and `changed(CHANGED_REGION)` when it is the last rider, and the scripts' crossed-avatar handling runs once (`OnCrossedAvatarReady`), so the scripts that took the controls take them again. Its attachments are rezzed from the update and their scripts run, and the other viewers are sent its full update (seated), appearance and animations. **Its own viewer is sent nothing.** At most 64 avatars are held in one region (`HeldRules.PerRegion`): a slot is taken in one step with the count (`Scene.TryReserveHeldSlot`) before the epoch is taken, and given back by the takeover, the undo or the presence's close; a ride over the cap is refused before anything changes, and counted as `over_cap`.
2. **The forwarded keys reach the script.** `ApplyForwardedControls` of a held avatar passes the flags to the scripts that registered (`SendControlToScripts`) and keeps the rest, the rotations and the camera, as a child's; it applies no movement. The viewer's own updates (`HandleAgentUpdate`) are not taken while it is held.
3. **The viewer takes it over.** Its `CompleteAgentMovement`, on the parked circuit, reaches `ScenePresence.CompleteMovement`, which takes the avatar over before anything else (`TakeOverHeld`), once the hold is complete (`HeldRide.Ready`). A resident banned from the estate or blacklisted while it was held is not taken over: the session ends and the parked circuit is told why (`Scene.HeldMayArrive`). Otherwise the parked client becomes the presence's client again (the stand-in's events let go, the viewer's registered, `IsHeld` cleared, and the stand-in retired in the same step, so that a message, a kick, a close or a freeze that still reaches it goes on to the viewer), the crossing is recorded as taken, and the viewer-facing half of an arrival runs: the scene view cleared, `OnMakeRootAgent` (the child agents of the root's neighbours, reconciled as at any arrival, and the modules that keep a root's viewer), `AgentMovementComplete` **once**, the vehicle controls a script asked to resend (`ResendVehicleControls`), the kept instant messages, a freeze the parcel tools gave while it was held, the release, and then its own full update (seated: the seat is its parent), the other avatars, its animations, the parcel and, if the estate tools sent it home while it was held, the teleport home. **The local id, the seat, the attachments, the scripts' controls and what the other viewers see do not change.** A retry of the ride with a higher epoch (the region left's first answer lost) is taken and acknowledged, with the hold kept and its first deadline (`Scene.TakeRetryOfHeldRide`).
4. **It ends otherwise.** A **cancel** from the region left (a failure before the commit) undoes it (`UndoHeld`), after the hold is complete if it came while the hold was being made: the crossing is tombstoned, the rider leaves the seat silently and the scripts let go of its controls **without giving up their permission or the controls in their state** (`OnMustWithdrawControls`, as 63c-4 did), the viewers here are sent its kill and its attachments go unsaved (the region left still has the avatar's), all while the stand-in is still the presence's client; then, in one step, the presence is a child and the parked client is its client again, so that nothing of its own avatar reaches the viewer. `AvatarsToExpect` counts the rider as on its way again, the kept instant messages go to the viewer, and what recorded the location the hold reported forgets it (`Scene.ForgetRootAgentScene`); no `OnMakeChildAgent` is fired (no module was told of a root at the hold), so nothing announces a leave. A cancel that finds no parked client (its circuit closed) removes the presence: there is no viewer to give the child back to. **The 30 s from the acceptance** (`HeldRules.Timeout`), a **log-off from the grid** with the avatar's secure session, an **estate or god kick**, an **estate ban**, a **parcel eject** (with or without a ban) and a local close end the session (`EndHeldSession`, after the hold is complete; a kick ends it at the kick, so a takeover cannot come between the kick and a close sent after it): the avatar is removed as a logout looks to everyone else (it stands up: `changed(CHANGED_LINK)`; its attachments are saved and taken off; the viewers here are sent its kill), **without `logout_of_simulator`** (which has no session check), the crossing is recorded as taken, and the parked circuit is closed. **At the 30 s it is closed without a message** (no `KickUser`): the region entered cannot tell whether the ride committed, and a viewer does not check which region a kick comes from, so a kick then could log out a resident who is in fact live in the region left (its cancel, or its answer and the cancel after it, lost); a viewer that really is stuck loses its circuit to the region entered and shows its own disconnect ([ADR 0048](adr/0048-a-slow-rider-never-holds-a-vehicle.md), the amendment of 2026-12-07). The ends that are certain, a log-off from the grid, an estate or god kick, an estate ban, a parcel eject and a ban found at the takeover, tell the parked circuit why (a kick with the reason) before the close. The parked circuit closing by itself (its ack time-out, the viewer gone) leaves the held avatar until one of those; a removal is claimed once per presence (`ScenePresence.ClaimRemoval`), so a close of the parked circuit while the session's end removes the avatar counts nothing twice. A **teleport home** by the estate tools is done when the viewer has taken the avatar over, and a **freeze** holds for the avatar across the takeover. What the parked circuit is told at the 30 s is one rule, `HeldRules.ParkedViewerAtTheTimeOut` (`CloseSilently`); the reason text stays in the code (`HeldRules.TimedOutMessage`) for when the region entered can ask the region left whether the rider is there. A held avatar whose seat goes (an unsit, a ban line, the vehicle deleted, returned or taken) **stands where the seat was**, with a character of its own, standing still, kept inside the region, still held.
5. **Mixed versions** ([ADR 0047](adr/0047-rolling-upgrades-within-a-major.md) point 7). A crossing the region entered does not acknowledge (it carries no epoch, or the window is over the cap) does none of this: the rider is a child until its viewer arrives, and the root does it all then, as in 10.0.x. A region of 10.0.x either side never sees a difference.

**Consequences, stated.**

- **A held rider still holds its vehicle at the next edge (A4's hold, kept until a vehicle no longer waits for a held rider).** `SceneObjectGroup.TestForAndBeginCrossing` asks every sitter whether it can leave (`CanExitRegion`), and a held avatar cannot (`CanExitRegion` is false while `IsHeld`), so a vehicle with a held rider is put back inside the edge (`ForcePositionInRegion`) until the viewer takes the rider over or the session ends at the 30 s. **Said plainly: any one held rider holds the whole vehicle, its driver included, at the edge for up to 30 seconds if that rider's viewer never arrives**, against 3 seconds in 10.0.x. ADR 0048 point 1 removes this when a held avatar can cross inside the vehicle's own message; until then it stays, by the owner's decision 8. The ordinary takeover takes about 0.5 s.
- **The recross guard and `changed(CHANGED_REGION)` count the rider at the acceptance** (ADR 0048 point 1): `AvatarsToExpect` falls when the rider becomes held, milliseconds after the object arrived, so the 3-second guard no longer waits for a viewer, and the vehicle's scripts get `changed(CHANGED_REGION)` then. A ride that is not acknowledged counts down at its root, as in 10.0.x.
- **The region left is answered `root` from the acceptance**, so it commits at once: an acknowledged ride is not rolled back after it (ADR 0048 point 7). A session that ends at the 30 s is answered `superseded`.
- **The region that keeps the avatar says so again.** The region entered reports the held avatar's location (`agent_location`) at the hold, and its undo reports nothing. So when the region left cancels a crossing and keeps the avatar (`SendAvatarState.CancelAtDestination`, the path of an answer that was lost included, where the region left was never made a child), it states the avatar's location again after the cancel (`Scene.RestateRootAgentScene`), and the presence module sends it even when it had recorded the avatar there already: instant messages and a new login's log-off reach the region the avatar is in.
- **`OnGroupCrossedAvatarReady` runs only for an avatar that is seated** on the object (`IsSeatedAnywhere`), and looks again after it registers, as 63c-4 made it.

**Every place that sends to a presence's client or ends its session, read for `IsHeld`** (ADR 0048 point 2: the one new question the region asks; this replaces 63c-4's table of `IsChildAgent` for a rider on its seat, which no longer exists). A held avatar is a root, so every read of "an avatar in the region" sees one, seated; the rows are the places that decide differently or had to be read:

| Where | A held avatar | Why |
| --- | --- | --- |
| `Scene.IncomingChildAgentDataUpdate2` | held at the acceptance of an acknowledged ride whose seat is here; a slot of the 64 taken, in one step with the count, before the epoch is taken (given back if the ride is not held); a retry of the held ride (a higher epoch of the same chain, sender and seat) taken and acknowledged, the hold kept with its first deadline; any other update of it ignored, as any root's is | ADR 0048 points 2, 3 and 6 |
| `ScenePresence.ControllingClient` (every send to "the avatar's client": chat, alerts, dialogs, the script permission question, its own and other avatars' updates, the region's updates for its draw distance) | the stand-in: goes nowhere | nothing reaches its viewer (ADR 0048 context, viewers point 6) |
| `HeldClient.SendInstantMessage` (instant messages and inventory offers, `MessageTransferModule` delivering to a root's client) | kept, at most 50, delivered at the takeover in order or to the viewer at an undo; a teleport offer, a lure and a typing notice dropped; past 50 the oldest goes to `HeldClient.MessageNotKept`, as do the kept ones at the end of the session: logged and dropped | ADR 0048 point 2 |
| `HeldClient` group table, active group, throttles, neighbour range, crossing debug flag | copied from the viewer's client at the hold, so `llSameGroup`, a group permission and a script's `ActiveGroupId` read the avatar as before | the scene reads them of the avatar's client |
| `HeldClient.RefreshGroupMembership` (a role change pushed by `FlexiGroupsModule` to a root in the process) | does nothing: the copied table stays as it was for at most 30 s; the takeover sends the viewer its groups afresh | a held avatar does nothing that needs a new role |
| `ScenePresence.RegisterToEvents`, `UnregisterFromEvents` | the stand-in's registered at the hold and let go at the takeover; the parked client keeps one subscription, its `CompleteAgentMovement`; the autopilot's generic handler stays on the viewer's client, and `HandleAutopilotMessage` takes a request only from the presence's own client | the swap is the presence's own step |
| `ScenePresence.CompleteMovement` | the takeover, before the duplicate check (a held avatar's flags would stop it) | ADR 0048 point 4 |
| `ScenePresence.HandleAgentUpdate` | ignored | nothing comes from its own viewer |
| `ScenePresence.ApplyForwardedControls` | the keys to the scripts, the rest kept as a child's; no movement | the vehicle is what moves |
| `ScenePresence.ResendVehicleControls` | remembered, done at the takeover | no viewer to send them to |
| `SceneView.SendPrimUpdates`, `CheckForDistantEntitiesToShow` | nothing; the takeover clears the scene view and the viewer is sent everything | the stand-in would take and drop the updates |
| `SceneView.SendInitialFullUpdateToAllClients` at the hold | the other viewers are sent its full update, appearance and animations | shown to everyone (point 10) |
| `OnMakeRootAgent` (`AvatarRemotePresences`, which sends the viewer its neighbours; wind; the world map; the concierge; `OfflineMessageModule`) | fired at the takeover, not at the hold | they keep a root's viewer |
| `OnMakeChildAgent` (the concierge's "leaves", the friends module, the world map, `PresenceModule`) | not fired at an undo: `OnForgetRootAgentScene` instead, which only the presence and inventory transfer modules hear (they forget the location the hold reported) | no module was told of a root, so nothing announces a leave |
| `SetRootAgentScene` (`PresenceModule`'s `agent_location`, the inventory transfer module) | at the hold | its location is reported like any root's (point 2) |
| `OnCompletedMovementToNewRegion` (`FlexiGroupsModule` sends the viewer its groups) | at the takeover | |
| `IClientAPI.MoveAgentIntoRegion` (`AgentMovementComplete`) | at the takeover only, once | the only region that sends it (point 4) |
| `ScenePresence.CanExitRegion` | false: A4's hold of the vehicle at the next edge | kept until a vehicle no longer waits for a held rider (point 1) |
| `ScenePresence.CanBeDamaged` | false | no viewer to tell of a death |
| `ScenePresence.Update` | the 30 s watched; standing, kept inside the region; no border crossing and no parcel or module updates | it does not cross by itself |
| `Scene.RemoveClient` | claimed once per presence (`ScenePresence.ClaimRemoval`, under the lock the takeover swaps under; a child whose removal has begun is not held, so a ride that arrives during it leaves nothing that no one removes): from the parked circuit closing (`LLClientView.CloseWorker`, an ack time-out) while the session is not ending, the parked client is dropped and the avatar stays held; from the end of the session, or the parked circuit's close during it, removed once, without `logout_of_simulator` (`Scene.RemovalLogsOff`); a second removal does nothing | ADR 0048 points 2 and 6; one end, one count |
| `Scene.HandleLogOffUserFromGrid` (`logoff_user`) | with the stand-in's secure session (the circuit's): the kick ends the session at once and the parked circuit is told; the close a second later does nothing; the client is read once; any other session: nothing | the session check of a login's drop; no takeover in the second between the two |
| `HeldClient.Kick`, `KickEvenIfChild`, `Close`, `FreezeMe` (every kick and close of "the avatar's client", the gods module's `KickUser`, `Scene.KickAgent`, the blacklist) | a kick ends the session at once, a close ends it with no message, a freeze is kept for the takeover; once the viewer has taken the avatar over (or a cancel gave the viewer back), each goes on to the viewer | a kick reaches the client that is the avatar's when it is sent |
| `Scene.IncomingCloseAgent` (a god's kick, a local close) | the stand-in's close ends the session | every end of a session reaches `HeldClient.Close` |
| `LocalInterregionComms.SendCloseAgent` (another region of the same process closing its child agent here) | refused, as over the wire (`Scene.IncomingCloseAgentFromRemote`): a child agent only | the same close agrees in and out of the process |
| the estate kick (`LLClientView`, `kickestate`, `Scene.EstateKick`) | found by its presence, not its circuit: the session ends and the parked circuit, if it is still open, is told | the estate manager kicked the avatar, whose circuit may have closed |
| the estate ban (`EstateManagementModule`), the parcel eject with or without a ban (`LandManagementModule.OnParcelEjectUser`) | the session ends (`ScenePresence.EndHeldSessionWith`) and the parked circuit is told why (an end that is certain; only the 30 s closes it silently) | there is no viewer to send away |
| `Scene.TeleportClientHome` (the estate tools' teleport home, one or all) | done when the viewer has taken the avatar over (`DeferTeleportHome`) | no viewer to teleport yet |
| the parcel freeze (`LandManagementModule.OnParcelFreezeUser`, `FreezeMe` on the avatar's client) | kept by the stand-in; the takeover freezes the viewer (an unfreeze during the hold leaves nothing) | the freeze holds for the avatar |
| `ScenePresence.TakeOverHeld`, the access at the arrival (`Scene.HeldMayArrive`) | an estate ban or a blacklisting during the hold ends the session instead of the takeover; the region's limits were checked at the acceptance | a resident banned during the hold does not arrive inside the estate |
| `Scene.IncomingCloseAgentFromRemote` (another region closing its child agent) | refused, as for any root | a held avatar is not a child |
| `Scene.RequestTeleportToLocation` (a script's or a god's teleport) | refused | no viewer to send the teleport to |
| `ScenePresence.CancelCrossing`, `QueryCrossing`, `TakenCrossings` | a cancel of the held ride undoes it (`removed`), after the hold is complete, with the stand-in the client until the presence is a child, and the presence removed when there is no parked client; a query is answered `root`; the crossing is recorded as taken at the takeover and at the end of the session | ADR 0048 points 3 and 7 |
| `ScenePresence.StandUp`, `Scene.DeleteSceneObject`, `SceneObjectGroup.DeleteGroup` | a root's stand: `changed(CHANGED_LINK)`, the controls released for good, a body; still held | ADR 0048 point 3 |
| the ban-line ejection of a physical vehicle, `LandObject.DenyParcelAccess(group, checkSitters)` | checked as any rider (the child guards 63c-4 added stay for a child) | a held avatar is a root |
| the UDP server's outgoing loop (`LLUDPServer`) | goes over `Scene.ForEachClientCircuit`, the parked client included: its acknowledgements, resends and pings go on | the parked circuit stays open |
| `Scene.TryGetClient` (the UDP server's routing and ack time-out, the `ParcelPropertiesUpdate` capability) | the connection's circuit, which is the parked client: what the viewer sends is answered on its own circuit | the viewer's own requests |
| event queue messages sent by agent id (`DisplayNamesModule`'s announcement, `XmlRpcGroupsMessaging`'s chatterbox invitations and participant lists, `FlexiGroupsModule`'s `AgentGroupDataUpdate`) | reach the viewer's event queue here, which it polls as a neighbour's | none changes the viewer's region or carries its own avatar's update; a group chat reaches the viewer directly rather than through the stand-in's queue |
| `CrossRegion`, `TeleportFinish` (`SendAvatarState`), `EnableSimulator`, `EstablishAgentCommunication` (`SceneCommunicationService`) | never sent for a held avatar | it starts no crossing or teleport, and its neighbours are not managed until the takeover |
| `OfflineMessageModule` (`FindScene`, `FindClient`, the retrieval map `m_retrieving`) | not a root for a retrieval: stored messages wait for the viewer | they would be leased into the stand-in's queue |
| `FlexiGroupsModule.RootClientInThisProcess` | the stand-in | see `RefreshGroupMembership` above |
| `llRequestPermissions` (`OnScriptAnswer` on the avatar's client) | no answer | as from a resident who ignores it; a sitter's implicit permissions still apply |
| `llGetAgentInfo`, `llGetAgentList`, sensors, `llAvatarOnSitTarget`, link numbers, agent counts, the admin API | a root, seated | nothing marks it held (the owner's second answer 3) |
| `ScenePresence.Close` | the hold and the parked client dropped with the presence | nothing left behind |

**Item 2 of the brief, the object's transit time in `DoResumeInterpolation`, is not done.** The condition was that 63c-0 showed it to be a measurable part of the 40 m/s pop. It did not ("The object's transit time is not the 40 m/s pop's excess"): the sender's part, the one the interpolation does not count, is 0.5 ms warm, 0.02 m at 40 m/s, and the region entered's part is already counted (1 ms, from the receipt). The pop's excess is 0.1 to 0.2 m. Carrying the time would move the object by 0.02 m, so it is not carried, and the optional field 5 of the object's message stays as written and unread. ADR 0045's row for the vehicle's pop stays open, not relaxed, and the first object crossing of a region process (25 ms to the send, 62 to 68 from the receipt) is the next suspect.

**Measured for 63c-4** (before the hold: the rider was a child on its seat; 2026-12-07, the harness of [Latency](#latency) through its delayed relay; **these tables are provisional** ([the quiet-machine figures](#the-quiet-machine-figures-2026-12-07) replace them): the machine was shared with other test runs and the developer's own grid, 38 lines of `docker ps` and a one-minute load average of 19.9 at the start of the first run, 23 to 27 lines and 1.7 to 4.0 at the cells; `uptime` and `docker ps | wc -l` were 4.1 and 24 at the end of the last run. The harness waited at most 10 minutes for a load under 4 before each cell and went on when it did not come; each row says its load).

*A turn at the border* (`ATurnAtTheBorderWithAVehicle`, 3 crossings each way per cell, 48 crossings, **all clean**, the load of the cells 1.8 to 4.0). The errors are the border's turn minus the open-air turn of the same vehicle, medians of both directions together:

| vehicle | one-way ms | open air: heading change deg | at the border: heading change deg | heading error deg (target within 2) | open air: offset m | at the border: offset m | offset error m (target within 1) | before 63c-4 (63c-0): heading error, offset error |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 20 m/s | 0 | 25.2 | 25.4 | **+0.2** | 3.70 | 3.74 | **+0.04** | +0.6 deg, +0.04 m |
| 40 m/s | 0 | 24.9 | 25.8 | **+0.9** | 7.42 | 7.60 | **+0.17** | +0.8 deg, +0.15 m |
| 20 m/s | 100 | 25.6 | 25.3 | **-0.3** | 3.77 | 3.74 | **-0.03** | -10.1 deg, -2.35 m |
| 40 m/s | 100 | 25.6 | 25.3 | **-0.3** | 7.50 | 7.36 | **-0.14** | -11.9 deg, -5.03 m |

The turn key now reaches the vehicle's script at the border as it does in open air: the blackout (the time from the key's arrival at the border to its application by the script) is -1 to +1 ms in the medians at 100 ms, where it was 150 to 160 ms. **Met, at 0 and at 100 ms.** One crossing of the 6 at the border at 40 m/s and 100 ms (A to B) turned late: its heading change at 1 s was 16.1 degrees against 25 in the others and its blackout 101 ms (the median of its direction is 25.2 degrees and 1 ms); it is the one run that looks like the key not yet being registered, and **was not investigated**, so a crossing in which the acceptance came after the key is not excluded. 50 ms was not run for the turn.

*The pop of a vehicle* (`TheScenariosWithLatency`, vehicle 20 and 40 m/s, 0, 50 and 100 ms, 6 crossings per cell, all clean). The pop is the step at the border; the steady pop is the same vehicle's step between two updates away from the border, in the same run (medians of the 6; the excess is the median pop minus the median steady pop):

| vehicle | one-way ms | pop m (median; min to max) | steady pop m (median) | excess m | target (excess at most) |
| --- | --- | --- | --- | --- | --- |
| 20 m/s | 0 | 0.33 (0.28 to 0.90) | 0.19 | +0.14 | 0.2 |
| 20 m/s | 50 | 0.23 (0.19 to 0.25) | 0.24 | -0.02 | 0.2 |
| 20 m/s | 100 | 0.29 (0.18 to 0.44) | 0.23 | +0.06 | 0.2 |
| **40 m/s** | 0 | 0.62 (0.39 to 0.88) | 0.51 | **+0.11** | 0.2 |
| **40 m/s** | 50 | 0.62 (0.35 to 0.92) | 0.42 | **+0.21** | 0.2 |
| **40 m/s** | 100 | 0.65 (0.43 to 0.90) | 0.44 | **+0.21** | 0.2 |

The 40 m/s pop is within 0.2 m of its steady pop at 0 ms and **misses by 0.01 m at 50 and 100 ms**. The row is **not relaxed**: the steady pop of 6 crossings runs from 0.26 to 0.79 m, so the difference of two medians has a spread of its own that is larger than the miss, and the six-crossing cells cannot say that 0.21 is different from 0.20; the object's own part (the transit time, above) is 0.02 m, which this stage does not carry. The pop does not grow with the delay (0.62, 0.62, 0.65 m). What would settle it is the cold start of the first object crossing in a region process (25 ms to the send, 62 to 68 from the receipt) or more crossings per cell, neither done here. The object transit figures of this run agree with those of 63c-0 (sender 0.5 to 0.7 ms, region entered 1 ms).

*The guards.* `mise exec -- dotnet test tests/Halcyon.ViewerTests --filter "Crossing|Teleport|Vehicle"` (the 15 tests that are not `[Explicit]`: the two walking and running guards, the vehicle guards at 5, 10, 20 and 40 m/s and at an angle, the flier, the flier with the boost, a jump into the border, the walker, the runner, and the three teleport fixtures) **passed, 15 of 15**, in 26 minutes at a load of 1.9 to 4.1. No crossing printed "vehicle crossed, avatar left behind". The vehicle guards' pops (median of 6, m): 5 m/s 0.06, 10 m/s 0.12 to 0.13, 20 m/s 0.36 to 0.46, 20 m/s at 30 degrees 0.21 to 0.28, 40 m/s 0.44 to 0.56.

**Measured with the hold** (2026-12-07, after the review's fixes: every ride below was held at the acceptance and taken over by its viewer; the harness of [Latency](#latency), 3 crossings each way per cell, the scenarios one at a time; a shared machine, other worktrees' tests coming and going, the one-minute load 0.6 to 10.4 at the crossings, so the figures are provisional as the tables above are). **Every crossing was clean**, none printed "vehicle crossed, avatar left behind", and each test passed.

| scenario | pop m, median (A to B; B to A) | earlier (vehicles: before the hold, the guards above and a run of the same day's base branch with 5 each way; platform: the hold's first build, before the review) |
| --- | --- | --- |
| vehicle 5 m/s | 0.08; 0.13 | 0.06; 0.06 and 0.08 |
| vehicle 10 m/s | 0.19; 0.12 | 0.12 to 0.13; 0.15 and 0.13 |
| vehicle 20 m/s | 0.36; 0.36 | 0.36 to 0.46; 0.44 and 0.30 |
| vehicle 40 m/s | 0.60; 0.63 | 0.44 to 0.56; 0.79 and 0.73 |
| vehicle 20 m/s at 30 degrees | 0.29; 0.27 | 0.21 to 0.28; 0.28 and 0.21 |
| platform, seated, 0 ms | 0.04; 0.02 | 0.04; 0.04 (the first build) |
| platform, seated, 100 ms | **0.10** (0.02 to 0.15); 0.04 | 0.04 (0.03 to 0.05); 0.03 (the first build) |

*The turn at the border with the hold* (`ATurnAtTheBorderWithAVehicle`, 48 crossings, all clean, every turn happened):

| vehicle | one-way ms | open air: heading change deg | at the border: heading change deg | heading error deg (target within 2) | offset error m (target within 1) | load |
| --- | --- | --- | --- | --- | --- | --- |
| 20 m/s | 0 | 23.5 | 24.4 | **+0.9** | **-0.15** | 1.9 to 3.9 |
| 40 m/s | 0 | 24.7 | 24.5 | **-0.2** | **-0.06** | 1.7 to 3.8 |
| 20 m/s | 100 | 24.1 | 24.4 | **+0.4** | **+0.01** | 1.3 to 3.8 |
| 40 m/s | 100 | 24.4 | 25.0 | **+0.6** | **-0.03** | 0.6 to 1.3 |

The targets are met at 0 and 100 ms with the hold. Against the tables above, nothing is outside the spread of three crossings each way except two cells, which were **not tuned**: the 20 m/s heading error at 0 ms is +0.9 degrees where it was +0.2 (the 40 m/s one was +0.9 before, -0.2 now), and the seated platform's pop at 100 ms from A to B is 0.10 m where it was 0.04 (one crossing of 0.15 m). From the acceptance to the takeover the region entered sends the held avatar's viewer no object updates (`SceneView.SendPrimUpdates` returns at once for a held avatar), the vehicle's included, so the viewer extrapolates the vehicle from the region left's last update for those milliseconds (a few one-way delays); that is a possible source of a larger pop at 100 ms, but the first build of the hold had the same early return and measured 0.04 m, so the difference is as likely the spread of three crossings; it is not measured apart here. The turned 40 m/s vehicle in open air, which crosses at about 25 degrees after its turn, again popped 1.7 to 3.0 m westwards ("Not asked for, seen" above: not explained, and not the hold's, since it is the open-air run).

**Tests.** `HeldRideTests` (the region's unit tests: an acknowledged ride is held at the acceptance, a root, seated, the stand-in its client and the viewer's circuit parked, the scripts told once, the other viewers sent its seated update and its own viewer nothing; the recross guard and `changed(CHANGED_REGION)` count it then; a forwarded key reaches the script; no hold without the seat, without an epoch or with the window over the cap, and the cap of 64; the parked viewer's `CompleteAgentMovement` takes it over with the same local id, seat and controls, its own seated update and `AgentMovementComplete` once; instant messages kept in order and delivered at the takeover, the oldest of 51 handed on, chat and dialogs dropped; no damage until the takeover; `RemovalLogsOff` false while held; the parked circuit in the UDP loop; a cancel undoes the hold and a late arrival is refused; a cancel before the update; a retry keeps the hold and its first deadline; the 30 s and `logoff_user` with the session end it as a logout looks, the 30 s closing the parked circuit without a kick and `logoff_user` telling it why, a wrong session does nothing; the parked circuit closing leaves the hold until the 30 s; a deleted vehicle and an unsit leave it standing and held; a held rider still holds the vehicle at the next edge until the session ends; and, from the review: a cancel after the parked circuit closed removes the presence, a cancel gives the viewer its client back only when the avatar is a child, a cancel and an end that come while the hold is being made (made slow on purpose) wait for it, two removals at once count once, a kick ends the session at once and one sent to a retired stand-in reaches the viewer, a cancel fires no `OnMakeChildAgent` and forgets the reported location, an in-process close is refused, an estate kick ends the session and tells the parked circuit why, and one with no parked circuit ends it too, a ban during the hold is checked at the takeover, a ban or an eject ends the session, a teleport home waits for the takeover, a freeze holds across it, the held slots are given back, and a child whose removal has begun is not held) and `RiderControlsAtACrossingTests` (two regions, a real script: the controls reach the script at the acceptance, a script still loading takes them when it is ready, an epoch of 0 leaves the registration to the root, a cancel withdraws them and keeps the permission, a cancel before the script is ready and one after it end the same way, an update of a held ride with no epoch leaves the hold and the takeover keeps the controls, and a ride through `CompleteMovement` has one registration and one handler of each kind with its controls working after the takeover). `CrossingCancelAndQueryTests` drive the region left's restatement of its location after a cancel (and its absence when nothing is taken back) and `PresenceModuleTests` the module's restate and forget. Not tested: the race between a cancel and the script's registration (decided by the order of the two steps and the second look, not driven), a takeover that comes while the hold is still being made (it waits as the cancel and the end do, not driven), two rides taking the last held slot at once (one atomic step, not driven), and the parcel and estate modules' own calls (they call `EndHeldSessionWith` and `TeleportClientHome`, which are tested; the modules are not loaded in a test scene).

## The quiet-machine figures (2026-12-07)

The tables of stages 63c-1 to 63c-4 above were taken on a shared machine and are marked provisional. They were taken again on a quiet one: the 32-thread host with the developer's grid stopped and no other test run, nothing in `docker ps` but the harness's own containers, a one-minute load average of 0.3 to 2.9 at the crossings (2.5 at the start of the first run). The build was the integration branch after stage 63c-4. The scenarios and their settings: the ten `CrossingSmoothness` guards with `HALCYON_CROSSING_REPETITIONS=5`, `TheScenariosWithLatency` at 0, 50 and 100 ms with 3 crossings each way per cell, `AStopAtTheBorder` and `ATurnAtTheBorderWithAVehicle` (20 and 40 m/s) at 0, 50 and 100 ms. **Every target of ADR 0045 that these scenarios measure is met.** The guards passed 10 of 10 and every one of the 72 latency crossings was `clean`.

| Target (stage) | Quiet figure (medians of 6 unless said) | Provisional figure |
| --- | --- | --- |
| `prepare` of an avatar on foot or flying, median at most 3 ms (63c-1) | 0.1 to 0.2 ms in every scenario and delay; the largest of all crossings 1.0 ms. `flush` 0.1 ms | 0.2 ms (0.1 to 1.4) |
| A seated avatar's `prepare` (not a target: the wait for the vehicle to exist in the neighbour) | 2.1 to 3.7 ms; 90 to 113 ms only at the first crossing of a region process | 2.7 ms (2.3 to 118.9) |
| The controls blackout of a stop, at most 50 ms at the worst timing (63c-2) | the timed stop: 0, 1 and 1 ms at 0, 50 and 100 ms; at the border at 100 ms 50 ms, the harness's own pace of one message in 50 ms | 0, 1 and 0 ms; 50 ms |
| The time nobody simulates the avatar, at most 10 ms (63c-3) | 0.3 ms in every cell but one (1.3 ms); 18.8 and 24.3 ms only at the first crossing of a session | 0.3 to 0.9 ms; 18 to 24 ms at the first |
| A stop's extra overshoot, at most 0.3 m plus the speed times 0.05 s: 1.07 m for the flier, 0.38 m for the walker (63c-3) | flier at the border +0.32, -0.12 and **+1.03** m at 0, 50 and 100 ms; timed to the crossing +0.14, +0.06 and +0.62 m; walker at most +0.06 m | flier +0.64 m at 100 ms at the border |
| The extra overshoot of a timed stop at 100 ms at least halved against +4.69 m (63c-2, met only with 63c-3) | +0.62 m | +4.29 m after 63c-2 |
| A vehicle turned at the border: heading within 2 degrees, offset within 1 m of the same turn in open air (63c-4) | heading -0.3 to +0.4 degrees, offset -0.65 to +0.23 m, at 20 and 40 m/s and 0, 50 and 100 ms; every turn happened | -0.3 to +0.9 degrees, -0.14 to +0.17 m |
| A vehicle's pop at most its steady pop plus 0.2 m (63c-4) | 40 m/s: +0.09, -0.12 and +0.17 m at 0, 50 and 100 ms; 20 m/s +0.02, +0.03 and +0.10; 10 m/s +0.08, +0.05 and +0.04 | 40 m/s +0.11, +0.21 and +0.21 m |

What this settles and what it leaves:

- **The 40 m/s pop row is met.** The provisional miss of 0.01 m at 50 and 100 ms was the spread of the steady pop on a loaded machine, as that section supposed: the steady pop of the six crossings still runs from 0.33 to 0.87 m, and the medians of the pop do not grow with the delay (0.55, 0.42 and 0.63 m). The cold start of the first object crossing in a region process stays the largest single cost (25 ms to the send, 72 ms from the receipt to the add).
- **The flier's stop at the border at 100 ms is close to its limit**: +1.03 m against 1.07 m, where the loaded run gave +0.64 m. Its six crossings run from 0.25 to 0.74 m of overshoot in open air at 0 ms and the cells hold 3 crossings each way, so a later run may fall either side of the limit. It is the cell to watch.
- **One late turn reproduces**: one crossing of the six at 40 m/s and 100 ms had a blackout of 99 ms (B to A here, A to B in the loaded run, 101 ms), where the other five had -1 to 0 ms. One in six at that cell, in both runs. Not investigated.
- **The `prepare` guard** that "The guard" left to a quiet run would be 1.5 times the largest value plus a floor: the largest on foot is 1.0 ms. It is not added here.

`JoltWorldLifetimeTests` on the same quiet host ([ADR physics/0010](physics/adr/0010-the-world-owns-its-job-system-and-temp-allocator.md)): one world of 4000 active boxes steps in 9.5, 6.6, 4.2, 2.9 and 1.4 ms with 1, 2, 4, 8 and 31 job threads (the ADR's figures were 9.9, 6.9, 4.6, 3.0 and 1.6). Thirteen worlds of 200 bodies that never sleep, stepping in the same frame, have a median step of 0.28 to 0.32 ms whatever the count; the worst step is 0.87 ms with 8 threads a world, 1.43 ms with 2 and 2.61 ms with 1. A load this light does not decide the thread count of a process with many regions.

## Riding a platform across a border (handoff brief 63d, stage A)

The owner's test (a 2 m physical box moved by `llMoveToTarget` over the A/B border) showed three things in Firestorm 7.2.5: alone the platform crossed smoothly; with the owner **standing** on it the avatar "hit a wall at the region boundary and was left behind standing directly on the boundary"; **seated** on it
there was "a short jerk of the platform motion, like it stopped moving then caught up". The project has that platform as test content, a harness that records a ride, and the reading of the code below. What of a ride survives a crossing, and how a standing rider
crosses, is not designed or built.

### The platform

The seed world has it in region A (`tools/Halcyon.SeedBuilder/RidePlatform.cs`, the script `deploy/compose/seed/scripts/ride-platform.lsl`, [the test world](../deploy/compose/README.md#the-test-world)): a 2 m by 2 m by 0.4 m box on the lane y = 104, whose centre is at A x 226 (30 m west of the border), with a sign beside it at A 221, 107. It waits at home **non-physical**, and when it is started
turns physical (rotation locked, buoyancy 1), runs 60 m east (30 m into region B) and back at 2 m/s by a move target held in global coordinates and set every 0.1 s with tau 0.3, which is the owner's script, then turns non-physical again at its home and stops. Its speed, travel and round trips are its description, `<2.0, 60.0, 1.0>`, read each time it starts. It is
started by a **sit** (click it, "Ride": it leaves 2 s later), by the pie menu's **Touch** or by **`/7062 go`** (it leaves 5 s later: step onto it, a 0.4 m step, and stand still in the middle); `/7062 home` sends it home early. Its home is global, so a restart or a run that ends in the other region cannot creep it. The lane is
clear of the harness's lanes (y 110 to 130), the trench (rim y 115 to 141) and the build area, and the land under all of it is level 25 m. The owner's checks are the block "Riding a platform across a border" in [viewer-validation.md](viewer-validation.md) and check 62 in [physics-validation.md](physics-validation.md#riding-a-platform-across-a-border).

### What the harness records

`CrossingPlatformTests` (`[Explicit]`, `[NonParallelizable]`, on `CrossingMeasurement`'s world start; characterisations, not guards) logs a viewer in to region A, **rezzes its own platform** (the seed platform's script and description, on the lane y = 80 at A 226; see below for why it is not the seed world's) and records a session: the platform started, 60 m out and back, so each session is an **east and then a west crossing** (the west one is the second crossing of
the session, which the harness's client does not always complete: [Known limits](#known-limits)). Three fixtures, `HALCYON_CROSSING_LATENCY_REPETITIONS` (3) sessions each, `HALCYON_CROSSING_LATENCY_MS` for the one-way delay:

```sh
# seated on it, at 0 and at 100 ms one way (about 10 minutes)
mise exec -- dotnet test tests/Halcyon.ViewerTests --filter "FullyQualifiedName~SeatedOnThePlatform" --logger "console;verbosity=detailed"
# standing still at its middle (about 5 minutes); alone, the reference (about 5 minutes)
mise exec -- dotnet test tests/Halcyon.ViewerTests --filter "FullyQualifiedName~StandingOnThePlatform" --logger "console;verbosity=detailed"
mise exec -- dotnet test tests/Halcyon.ViewerTests --filter "FullyQualifiedName~AloneOnThePlatformTheReference" --logger "console;verbosity=detailed"
```

Each crossing is a row of the table with the platform's series (pop, dip, speed, gap), the avatar's series when it stands, an outcome and, for a standing rider, which of **rode across**, **rider left behind** (and where), **rider fell** and **rider stopped at the line** it was. A second table gives the platform's lowest reported speed around the border against its
cruise, how long it was under three quarters of it, and the script's times. Beside the tables, `artifacts/crossing/<time>/CrossingPlatformTests/messages/<scenario>-<east|west>-<n>.txt` has **every message the rider's viewer got about the platform and about itself** from a second before the platform passed the border to three after it, in order, with the region
that sent each: the full, compressed and terse object updates (local id, parent id, position, velocity), the kills, the avatar's animations, the sit response, `CrossedRegion` and `AgentMovementComplete`.

The regions' debug lines (the object's or item's id and a time only) give the script's side of a crossing: `[CROSSING]: <object> object scripts stopped for the crossing at <Unix ms>` in the region left, `[CROSSING]: <item> script running <ms> after its start was requested (at <Unix ms>)`  and `[CROSSING]: <item> first timer event after the crossing at <Unix ms>` and
`[CROSSING]: <object> first llMoveToTarget after the crossing at <Unix ms>` in the region entered. The harness reads them for the platform's table.

### What the code said, and what the messages showed

The table says what the code predicts and what the messages show (the measurements are below):

| | the code | what the messages and the table would show |
| --- | --- | --- |
| **h1, the move target freezes** | `JoltPrim.SuspendPhysicsSync` wraps the PID's target into the neighbour's coordinates and **nothing else moves it**; the target is then fixed until the script runs `llMoveToTarget` again. The script is stopped when the transit begins and started after the object is added to the region entered, and it advances its target one step (v x 0.1 s) for each timer event, not for the time that passed, so the dead time (the time since its last tick, the restart, and the first timer event after it) is never made up: the platform decelerates towards a target v x tau (0.6 m) ahead of where it was, then recovers over about tau. The interpolation on arrival moves the object on by the time since the receipt, not by the dead time | the platform's terse updates after the border carry a speed under cruise for a few tenths of a second (the "lowest speed" and "seconds below 3/4" columns), and the script's lines say how long the move target was not updated (stopped to first `llMoveToTarget`). The alone run is the reference: the same dip there makes h1 the platform's own and not the rider's |
| **h2, B's first update carries a wrong velocity** | the immediate full update to the rider is sent in `Scene.IncomingCreateObject` after the object is added and its scripts are asked for, before the interpolation resumes the physics | the first `ObjectUpdate` from B has a velocity of zero (or far from the last of A) |
| **h3, a kill or a late update from A after B's** | `Scene.SendKillObject` sends nothing to an avatar in transit (`client.IsInTransit`) and nothing to one for whom the destination is still within its draw distance, so by the code a rider is not sent a kill by this path | a `KillObject` for the platform's local id in A's region after B's first update, or an A terse update after B's |
| **h4, the rider's own updates change the seat** | not read | an `ObjectUpdate` of the avatar with parent id 0 or a different parent, or an `AvatarAnimation` that stands the rider, between A's last update and B's first |

### What the platform fixtures measured

**Why the fixtures read the platform from the viewer's table and rez their own.** (1) The platform is read from the viewer's own table of the region's objects, not from the visitor's table of objects, which starts listening after the login returns, after the region's first burst of full updates has come: a platform looked up there is never in view. (2) The seed world's platform **cannot cross in the harness's grid**: its owner is the seed's test account, which the harness's grid does not have, and a region refuses an object whose owner it does not know
(`[SCENE]: Object denied entry at ...: the object's owner is not an account the grid knows`): every crossing failed in 2 ms, rolled back, and was tried again each tick. (In the Compose grid the test account exists, so the seed platform crosses there.) The fixture therefore rezzes its own platform as the visitor, with the script of the seed platform and its description, on the lane y = 80 (24 m south of the seed platform, which stays inert). A standing rider is
logged in 5 m west of it and walks onto its middle before the start. Runs: one machine, other workers' tests active, the load average in each row's `load` column (0.7 to 4.0; the platform's own numbers did not move with it). Region logs at DEBUG (the harness's default), so the `[CROSSING]` lines show.

**The tables** (3 sessions each, an east and a west crossing per session; the west one is the second crossing of its session). *Platform columns:* cruise m/s, the lowest speed it reported from 0.5 s before to 2 s after the border (the 0.1 s move-target tick makes its speed a sawtooth of 1.4 to 2.4 m/s at cruise 1.97, so about 1.5 is the baseline low), seconds under 3/4 of cruise, and the script's times from its stop in the region left.

| scenario | dir. | outcomes | cruise | lowest speed | s under 3/4 | script: stopped to running ms | to first timer ms | to first `llMoveToTarget` ms |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| alone (1 session) | A to B | 1 clean | 1.97 | 1.48 | 0.00 | 111 | 120 | 121 |
| alone | B to A | 1 clean | 1.98 | 1.60 | 0.00 | 102 | 116 | 116 |
| seated, 0 ms | A to B | 3 clean | 1.97 / 1.98 / 1.99 | 0.81 / 1.56 / 1.63 | 0.00 / 0.00 / 0.29 | 9 / 31 / 162 | 59 / 75 / 185 | 59 / 75 / 186 |
| seated, 0 ms | B to A | 3 clean | 1.97 / 1.97 / 1.98 | 1.53 / 1.62 / 1.65 | 0.00 / 0.00 / 0.00 | 2 / 4 / 74 | 29 / 82 / 97 | 29 / 82 / 97 |
| seated, 100 ms | A to B | 3 clean | 1.97 / 1.98 / 1.98 | 1.41 / 1.62 / 1.65 | 0.00 / 0.00 / 0.01 | 8 / 11 / 15 | 28 / 48 / 54 | 28 / 48 / 54 |
| seated, 100 ms | B to A | 3 clean | 1.98 / 1.99 / 1.99 | 1.62 / 1.62 / 1.65 | 0.00 / 0.00 / 0.00 | 2 / 2 / 3 | 16 / 16 / 95 | 16 / 16 / 96 |
| **standing**, 0 ms | A to B | 1 clean, **2 rider stopped at the line** (x 255.9 and 254.0 m; platform at 285.5 and 300.9 m) | 1.96 / 1.97 / 2.21 | 1.40 / 1.58 / 2.18 | 0.00 / 0.01 / 0.03 | 8 | 106 | 106 |
| **standing**, 0 ms | B to A | 1 clean, 1 rider: no updates, **1 rider left behind** (x 260.6 m; platform at 248.6 m) | 1.98 / 1.98 / 2.00 | 0.00 / 0.01 / 1.63 | 0.00 / 0.09 / 0.35 | 5 / 47 / 88 | 53 / 88 / 122 | 53 / 88 / 123 |

Other numbers of the seated runs (the guards' columns, platform series): pop 0.02 to 0.11 m, dip 0.00, border to the first update of the region entered 0.003 to 0.113 s, longest gap in the window 0.06 to 0.11 s, no update out of order; the viewer's `viewer_arrival` for the seated avatar 1 to 14 ms at 0 ms and 202 ms at 100 ms one way. The server's phases of a seated crossing: the object's `child_update` 2 to 99 ms, the rider's `avatar_seated` prepare 5 to 108 ms (**the first crossing of the process is the slow one**: `child_update` 98.6 ms, the rider's prepare 107.5 ms, the script's stop to running 162 ms; the later ones are 2 to 60 ms).

**The message sequence of a seated crossing** (east, the first of a process; time 0 is the platform passing the border; `ObjectUpdate`s are full updates). The whole window is in `artifacts/crossing/<time>/CrossingPlatformTests/messages/platform_seated-east-1.txt`:

```
 -0.030 s  A  TerseUpdate        platform pos (255.969, 80.0, 25.2)   vel (2.299, 0.0, 0.0)
 +0.000 s  A  TerseUpdate        platform pos (256.013, 79.994, 25.210) vel (0.709, -0.389, 0.674)     the last of A: a velocity from the suspend, not the platform's
 +0.113 s  B  ObjectUpdate       platform local 3002684692 parent 0  pos (0.162, 79.996, 25.208) vel (2.041, 0.019, -0.034)   113 ms of silence
 +0.129 s  B  ObjectUpdate       platform ... vel (2.041, ...)                                           the same again
 +0.160 s  B  TerseUpdate        platform pos (0.234, ...)  vel (1.369, ...)                              the move target is stale: the speed falls
 +0.165 s  A  CrossedRegion      (the rider's own crossing)
 +0.177 s  B  AgentMovementComplete  position (0.254, 79.996, 26.206)
 +0.186 s  B  ObjectUpdate       avatar parent 3002684692 pos (0, 0, 1.0) vel 0                            the rider arrives on the seat, one full update
 +0.189 s  B  AvatarAnimation    avatar: SIT#2
 +0.221 s  B  ObjectUpdate       platform pos (0.310, ...) vel (1.116, ...)                                 1.1 m/s, 55 per cent of cruise, before it recovers
```

**The sequence of a standing crossing that fails** (east, session 2; the avatar stands on the middle of the platform, still): the platform and the avatar move together at 2 m/s in A, both updated every 30 ms. At +0.000 the platform's last update from A. At +0.029 the avatar's last update with a velocity; at **+0.058 the avatar's update has velocity (0, 0, 0)**, 0.1 m short of the border (x 255.91), z falling 0.4 m: it stands where it was, and **no message of a crossing ever follows for it** (no `CrossedRegion`, no `AgentMovementComplete`); the platform's updates come on from B from +0.042. That is the owner's "wall at the boundary": the platform has crossed on its own, the avatar's carried speed (the platform's) is gone the moment the platform leaves, and it stands on the line.

**The verdict on h1 to h4.**
- **h1, the move target freezes: the mechanism is confirmed; it is large only when the dead time is.** The script is off 2 to 162 ms (stopped to running) plus 8 to 50 ms more to its first timer event; the platform's speed in B after the crossing falls with the stale target (to 1.1 m/s in the sequence above, 0.81 m/s in the one run at 162 ms, 0.29 s under 3/4 of cruise) and recovers within about tau. A crossing with a script off 30 ms or less shows nothing beyond the sawtooth (1.5 to 1.65 m/s). Alone, at 100 to 120 ms, the dip was small (1.48 and 1.60 m/s): so the platform's own dip is real, the cold crossing's is the one a rider would see, and the rider's own crossing (the avatar's `avatar_seated` prepare of 72 to 108 ms in the same crossing) adds to the object's dead time.
- **h2, a wrong velocity in the first update from B: no.** B's first full update carries the right velocity (2.04). **But the last update from A can carry a wrong one**, from the suspend: (0.709, -0.389, 0.674) in the sequence above, 0.81 m/s, in one of three seated east crossings, and a vertical 0.16 m/s in a standing one; a viewer extrapolates on it for the 113 ms of silence.
- **h3, a kill or a late update from A after B's: no.** No `KillObject` for the platform in any crossing; no update from A after B's first.
- **h4, the rider's own updates change the seat: no.** The rider's one full update has the platform as its parent and the sit animation is sent once after it; no stand, no other parent.

Not changed: the dip's size is the dead time's, which the owner's grid shows at 90 to 120 ms and a warm harness at 2 to 30 ms, and only one run in twelve of the seated ones shows it; a change to the PID (carry the target on at its last rate of change until the script's first move) is small but its effect was not measured, so it is not made. The standing case is not built (below).

**Two anomalies for the next reading.** Standing, east, session 3: the platform's first updates from B carry velocities of 497 and 128 m/s (clamped) and positions 15 to 45 m into B within 0.1 s: the platform was thrown, with the avatar still standing in A at 253.8 m, walking at 3 to 4 m/s on it (it was still moving on the platform). Standing, west, session 3: the avatar crossed on its own ahead of the platform at 7.8 m/s (its `CrossedRegion` 59 ms before the platform's arrival) and 23 updates came out of order.

### A sitter who cannot leave refuses the crossing once

`SceneObjectGroup.TestForAndBeginCrossing` checks each sitter outside the `ForEachSittingAvatar` lambda, so that a `return` leaves the method: one sitter who cannot leave yet (`!CanExitRegion`, or its connections still being established) refuses the crossing once, no transit starts and the object is put back once (`JoltPrim.CrossingFailure`: to 255 minus its half-size; `SeatedCrossingRefusalTests`).

### What is not built: a standing rider

The standing case (the carried speed lost on the first move in the region entered, the carry that starts from nothing, the avatar and its platform crossing separately) is not designed or built.

## What a script loses at a crossing, and what it keeps

A crossing costs a script little in bytes or compile time (a crossed script ran 2 to 31 ms after its start was requested in a warm region process, 162 ms in the first crossing of a script into one: [What the platform fixtures measured](#what-the-platform-fixtures-measured)). The harm is in the time the script is stopped, between the snapshot of its state in the region left and its first slice in the region entered: what is addressed to the script in that time, and the time itself. `ScriptsAtACrossingTests` (`tests/Halcyon.Scripting.Tests`) lists them with **two real regions of one process, each with its own script engine, loader, scheduler and master thread**: an object with one script is started in the first, stopped as its transit begins (`StartTransit`), its state taken as the object's message takes it, the script unloaded there, and loaded in the second from the state the object carries, with the compiled program taken out of the shared disk cache so that the second region compiles it. A script reports by `llRegionSay` on channel 7; the tests read what it said and when. Nothing here needs Docker or a viewer.

### What reaches a script after its state was taken is sent on (handoff brief 109 Part 2, 10.1)

A script's state is captured as the object's message is written, and from then on the script in the region left is stopped. What is addressed to it after that (an event posted to it, the reply to an `llHTTPRequest` it made, a `dataserver` answer to a request it left outstanding) used to be lost: the events queued in the interpreter of the region left were discarded with the object, the unload cancelled the requests, and a reply that came reached nobody. By the owner's rule of 2026-11-23 a lost reply is a bug whatever Second Life does. The tests that showed the loss (Part 1) were `[Explicit]` and failed; they are ordinary tests now and pass:

| What is addressed to the script after its state was taken | Test | Before 10.1 | Now |
| --- | --- | --- | --- |
| An event posted to it (a `touch_start`) | `AnEventPostedToTheScriptAfterTheSnapshotReachesItInTheRegionEntered` | **Lost**: queued in the interpreter of the region left, which is discarded with the object | Sent to the region entered, which runs it |
| The reply to an `llHTTPRequest` it made | `AnHttpResponseThatComesAfterTheSnapshotReachesTheScriptInTheRegionEntered` | **Cancelled and lost**: the unload told the region left's HTTP module to stop the request, and a reply that came reached nobody | The request is not cancelled; the reply is sent to the region entered as an `http_response` |
| A `dataserver` answer to a request outstanding at the snapshot | `ADataserverReplyOutstandingAtTheSnapshotReachesTheScriptInTheRegionEntered` | **Lost**: the unload removed the request from the dataserver table, and the region entered never knew of it | The request stays for the forwarding time; the answer is sent on |

**The snapshot does not move.** The script still stops when its state is captured, because the object's message is the hand-over of authority ([ADR 0045](adr/0045-region-crossings-move-authority-with-the-crossing.md)); running on in the region left and copying what it did would lose that work. What changed is only where what reaches the stopped script goes.

**How.** The region entered answers the object's crossing post (`POST /object2/`) with a response header, `X-Halcyon-Script-Forwarding`, whose value is the crossing's identifier (the post's `x-nonce-id`), and opens a **window** for each of the object's scripts (180 s, at most 1024 windows in a region: over that the crossing is taken and not acknowledged). The region left reads the header: a crossing that was **acknowledged** is unloaded with the region entered recorded on the object; any other (no header, another number, a region of 10.0.x) is unloaded as it was. For an acknowledged crossing:

1. **The unload does not cancel.** The script's `llHTTPRequest`s are not stopped, and its `dataserver` requests are kept, for the forwarding time. The crossing wait itself (the stop for the crossing) no longer drops them either, so a crossing that fails leaves the script its requests. Everything that is bound to the region is released as before: the sensor repeats, the listens, the XML-RPC channels and the `llRequestURL` URLs (a channel or a URL is bound to the region, so nothing is forwarded for it).
2. **The region left forwards for 60 s from the unload**: one entry for each crossed script, naming the region entered (at most 256 entries, 512 events for each script, 64 queued for sending). Everything that reaches the script in that time goes to the region entered, **in the order it reached the script**: first what was queued for the script after its state was captured (the events in the state are not sent again: the state carries them), then every event and reply that arrives. A **timer event is never sent**: the state holds the script's timer, which runs in the region entered. **A control event is never sent either**: the avatar's keys are forwarded to the region entered as controls ([ADR 0045](adr/0045-region-crossings-move-authority-with-the-crossing.md)), and the region entered raises the event from them, so one sent as well would run twice (`AControlThatReachesTheScriptAfterTheSnapshotIsNotForwarded`). A reply to a request is for **every script of the prim**, as it is while the prim is in the region: when the prim has left the scene (the group leaves the scene graph when the crossing starts) it is posted to each script of the prim that is loaded or that the region forwards for, and the requesting script (`AReplyAfterThePrimLeftTheSceneReachesEveryScriptOfThePrimWhileTheyAreLoaded`, `...AfterTheyAreUnloaded`); it is dropped, not kept for a script that may load later, when nothing forwards for it. A script's own `llHTTPRequest` replies come from one module that the regions of a process share, with one queue of completed requests: each request records the region it was made in, and the reply goes to that region's engine (`AnHttpReplyForASecondRegionOfTheProcessReachesItsScript`); a request that names no region is offered to each engine in turn until one has the prim.
3. **The sending is one message at a time for a script**, so the order of the sequence is the order of arrival: `PUT /object2/<object id>/<region handle>/scriptevents` (the grid key, [security.md](security.md#the-forwarded-script-events-handoff-brief-109-part-2)), a protobuf body (`ScriptEventsForwardMessage`: the crossing, the script's item id, and up to 64 events, each a **sequence number counted from 1 within the crossing** and the script engine's own serialization of the posted event). The sender goes on after `200` (taken) and `409` (every event already taken); any other answer, a closed connection or a time-out of 5 s ends the entry (the region entered is not there, or does not take it), and the events still queued are dropped. A `400` or a `404` is "not there".
4. **A neighbour that did not acknowledge is sent nothing**: its script's events and replies are dropped, as they were, and the region says once for the crossing, at debug level, that the region entered does not take forwarded script events (the object's id only).

**On arrival** (`Scene.IncomingForwardedScriptEvents`): the message is taken only for a script that has a window, with the crossing and the object the window names (the script's own item id: a message cannot address another script); an event whose sequence is not higher than the last taken is skipped (a duplicate, or one that came behind a later one is never posted behind it); a gap is not waited for; a script takes at most 512 events in a window. Each event is read and **checked against the signature of its event type** before it is posted (the arguments of its types, no function value anywhere, no change of state, at most 32 detected objects). **The order the script sees, chosen and tested** (`EventsForwardedBeforeTheScriptIsLoadedAreDeferredAndRunBeforeEventsTheRegionEnteredRaisesAfterTheLoad`, `EventsThatReachedTheScriptAfterTheSnapshotArriveInTheOrderTheyReachedItAndBeforeWhatTheRegionEnteredRaises`): what the state carried in its queue, then `on_rez` and `changed(CHANGED_REGION_START)` as the load raises them, then the forwarded events in their sequence, then what the region entered raises after the load. A forwarded event that arrives before the script is loaded is **deferred until it is** (`DeferredEventManager`: at most 32 events for a script, each kept for 60 s; more, or a script that is not loaded in that time, are dropped, and the region says so at debug level with the script's id and the number); one that arrives after is posted at once. One that arrives while the script is being loaded (a compile holds the region's script thread, and what reaches the script waits) runs **after** the deferred ones and after `on_rez` and `changed`, never ahead of them: the load puts its own events and the deferred ones in front of what is pending for the script (`AForwardedEventThatArrivesWhileTheScriptCompilesRunsAfterTheDeferredOnes`). A script that is loaded again in the region left (the object came back) ends the region left's entry for it.

**An object that comes back.** An object that crosses from A to B and back to A within the minute has A forwarding for its script to B while B forwards to A. A region that takes an object in drops its own entries for the object's scripts (they are here), and, for a script it holds a window for, keeps what reaches the script until the script is loaded, and does not forward it (so that neither region sends the event back); the script is **arriving** only until it has left again, after which what reaches it goes on to the region it went to (`AnObjectThatCrossesBackWithinTheMinuteIsNotSentWhatItsOwnRegionHolds`).

**An object that crosses twice in the minute** (a vehicle crosses a region in seconds, and a reply takes seconds): A to B to C leaves A forwarding to B for its minute, so **B's window for the script stays open after the script has left B, for the window's own 180 s, while B holds a forwarding entry for it**. What A sends on is taken by the window, posted in B's engine for a script that is not there, and relayed along B's entry to C in sequence, so it reaches the script in C in the order it reached A (`AScriptThatLeavesAgainWithinTheMinuteGetsWhatTheFirstRegionSendsOnThroughTheSecond`, `AReplyThatReachesTheFirstRegionAfterTheSecondCrossingArrivesAtTheScriptInTheThird`). The window closes when the region has neither the script nor a forwarding entry for it: the next message is answered `404`, which ends the sender's entry. A region that the script comes back to (A to B to C to B) keeps the windows of its earlier crossings, up to four for a script, each with its own sequence, beside the new one, so what A still sends on reaches the script in B once, and B sends nothing to C: it drops its entry for the script as it takes the object in (`AScriptThatComesBackToARegionHoldingItsWindowAndAForwardingEntryIsDeliveredEachEventOnce`). The loop of A to B to A stays closed because A drops its own entry as it takes the object in, and holds what reaches the script, for its window, instead of forwarding it. **Key arguments:** an argument the host posts as a `UUID` (`object_rez`) or an `LSLKeyValue` is written as its text, as the script reads it, in the forwarding layer only: no stored format changes (`AnEventWithAKeyArgumentTheHostPostedAsAUuidSurvivesTheWireAndTheCheck`).

**Bounds, in one place.** Window: 180 s, 1024 windows, 512 events for a script. Forwarder: 60 s, 256 entries, 512 events for a script, 64 queued, one message in flight for a script, 64 events and 256 KiB for a message, 64 KiB for an event. Deferral: 32 events and 60 s for a script not yet loaded. Nothing is stored and no setting is added.

**What is not forwarded, and what is as it was.** XML-RPC channels and `llRequestURL` URLs (above); a timer; the events that are in the state. **An attachment**, which crosses with its avatar and not by `POST /object2/`, is as it was: its scripts' requests are cancelled at the unload. A failed crossing (the region entered refused, or did not answer) is as it was, except that the script's requests were never cancelled: the script is re-enabled in the region left, its requests were never cancelled, no entry was made, and what was queued while it waited runs. A crossing inside one process (`LocalInterregionComms`) opens the window and sets the crossing directly, with no message. **A region of 10.0.x** has no `PUT /object2/` (it answers `404`, and the route is never called on it because it sent no header) and reads the crossing post as it always did; field 1 of the new message is a varint (the crossing's identifier) for the reason `ControlsForwardMessage`'s is.

**What a crossing keeps** (guards, which run in `mise run test`): the script's listens (`ListensAndTheSensorRepeatAreBackAfterACrossing`: the region entered listens on the channel again and the sensor repeat is set again), and the controls it took (`TheControlsAScriptTookAreInTheStateTheObjectCarries`: the state carries them through the protobuf of the object's message, as `OnScriptInjected` reads them).

### Timers keep their time

A script's timer is the third thing a crossing costs, and the only one that every timer script pays. Without the stopped time, the region entered counts the timer's remaining wait from the load (the interval less what the state said had passed at its capture), so the time from the capture to the load is added to every timer, and a timer that had fallen due while the script was away waits a whole interval more. With it the timer keeps its time. Measured in the test (`ATimerKeepsItsTimeWhileTheScriptIsStopped`: interval 1.5 s, the script stopped 0.4 s after the timer was set, the region entered takes 0.6 s from the receipt to the load):

| | the first `timer()` after the crossing | |
| --- | --- | --- |
| a message that carries no stopped time (how a neighbour of the previous minor sends one) | 2.12 s after the timer was set | late by 0.62 s: the stopped time after the capture |
| a message that carries it | **1.50 s** after the timer was set | on time |
| a timer that fell due while the script was away (interval 1.0 s, stopped from 0.3 s, 2.5 s from the receipt to the load) | without the stopped time: 0.70 s after the load; with it: **at the load**, then every 1.0 s | fires once, never once for each interval that passed |
| stopped 0.8 s before the state was taken (interval 2.0 s) | 2.00 s | the part of the stopped time that the state's own wait already counts is not counted twice |

**What is carried.** The time the script was stopped is a **duration**, never a clock (no clock agrees between regions). The region left records it at the send: for an object, the object's message field 5 (`SuspendedMilliseconds`, from the suspend of its physics, which is the stop of its scripts within the scheduler's pickup of the stop); for an attachment, an optional field 40 of the agent message, one entry for each attachment, taken as the message is written. The region entered adds its own time from the receipt of the message to the load of the script (`CrossingStop`), and takes off what the state's own wait had already counted: the script's state has an optional field 23, the milliseconds the script had been stopped when its state was captured (0, and not written, for any other state). The timer's remaining wait is the interval less the state's wait, less that sum; a result at or below zero is "due now", and the event is queued once, as an overdue timer's is. Only the time the message is on the wire is not counted (a LAN's sub-millisecond; a timer is late by that much). The fields are optional and added in place (AGENTS.md rules 5 and 16): a message without them leaves the timer as it was. A script that sets its timer again in `on_rez` or `changed(CHANGED_REGION)` replaces its timer and still has one (`ATimerTheScriptSetsAgainAfterTheCrossingIsOneTimerNotTwo`, both events). The regions say, at debug level, `[CROSSING]: <item> timer of <ms> ms kept <ms> ms of the stop: <ms> ms to its first event`. A crossing inside one process (`LocalInterregionComms`) sends no message and leaves the timers as they were (a copy of a group carries no stop, and the stop is cleared once an arrived object's scripts are queued: `ACopyOfACrossedObjectForACrossingInsideTheProcessCarriesNoStoppedTime`); so does a failed crossing (the script is re-enabled where it was, and its timer is scheduled from there).

**Two biases, accepted.** (1) The sender's time starts at `StartTransit`, and the scheduler stops the script, and captures its state, a moment later (the scheduler's pickup of the stop: usually well under a millisecond, as long as a compile when the script thread is busy). That gap is counted twice, once in the state's own wait and once in the sender's time, so a timer can fire **early** by it. (2) The region entered decodes the message before it stamps the receipt (`RESTInterregionComms`), and that time is counted nowhere, so a timer is **late** by it. **Late by the stopped time**: the wake-up of an `llSleep` and the period of a sensor repeat. **What the tests prove and what they do not**: the harness sets the stop on the object by hand and raises the prepare event through the region's own arrival code only in some tests, so the wiring (field 5 into the object, `SendAvatarState` into field 40 and `ScenePresence.CopyFrom` into the attachment of that index, and the real order of the stop and the state request in the scheduler) is proven by the run of the seated platform fixture on a grid, not by a unit test; the field's round trip and the per-index reading are unit tests (`AgentPutMessageAttachmentTimeTests`, `CrossingStopTests`).

### The program is got ready as the object arrives

A script's first load in a region process fetches its asset and compiles it on the region's script thread after the object has been built into the region, in series. The region raises `OnPrepareScriptPrograms` when a crossed object has been received and **accepted** (`Scene.IncomingCreateObject`: its owner is known, not banned, the region lets it in, it was not too long coming), before the object is added; an object the region turns away at these checks prepares nothing (one refusal still comes after it: the parcel's object-entry setting can only be asked once the object is in the scene, so an object it refuses has had its programs prepared: at most 32 assets, once each), and the loader reads the programs of its scripts from its disk cache, or fetches and compiles them, at once, with no script waiting for them: the program ends in the cache of unloaded programs, which a load looks in before it looks anywhere else. A load that comes while the asset is being read, or after it was read and before its compile starts, joins that work (one read and one compile, not two). Nothing is done for a program already loaded or recently unloaded, none for a region whose scripts are off, and at most 32 programs for one object. The object's own message is read first: the program is not guessed before the object arrives (ADR 0045 rejected a pre-warm on measurement, and this is not one).

Measured with `TheFirstLoadOfACrossedScriptInARegionWithAndWithoutItsProgramGotReady` (`[Explicit]`; two regions of one process, a script of 300 functions that takes about 300 ms to compile in a warm process, the asset in the local store; five runs each, the time the region itself reports as "script running ... ms after its start was requested"):

| | median | runs |
| --- | --- | --- |
| compile in the region, program not prepared (the object takes 50 ms to be built in) | **314 ms** | 298, 304, 314, 331, 678 |
| prepared on receipt, the load 50 ms later | **272 ms** | 267, 267, 272, 273, 287 |
| prepared on receipt, the load at once | 323 ms | 321, 322, 323, 324, 331 (it waits for the compile in flight: no loss) |
| prepared on receipt, the load 400 ms later | **0.4 ms** | 0.4 in all five |
| program on the region's disk, not prepared | 0.6 ms | 0.6, 0.6, 0.6, 0.8, 2.0 |
| program on the region's disk, prepared | 0.4 ms | 0.4 in all five |

The gain is the time between the receipt and the load, as far as the program's work goes: the 22 to 68 ms from the receipt to the add measured for the first object crossing into a region process ([above](#the-objects-transit-time-is-not-the-40-ms-pops-excess-hypothesis-refuted-for-a-warm-process)), when the program is cold; it is nothing when the program is already on the disk (a read of a few hundred microseconds). In the dev grid's log the first crossing of the ride platform's script compiled in 23 ms: preparing it overlaps that compile (and the read of the asset) with the building of the object, and how much of the 162 ms goes is for a run of the fixture to say. An **attachment** gets no such head start (it is built into the region when the avatar's viewer completes the arrival, not when the update is received). Not measured on a grid: the first seated crossing of the seated platform fixture, which shows it as `[CROSSING]: <item> script running <ms> after its start was requested`.

### The cost of a script is the region's it is in

`halcyon.script.execution.time` (seconds; an observable counter over one `Interlocked` total per region's engine, published by the Scripting meter; the only attribute is the region, [metrics.md](metrics.md)) counts the time slices the region's scripts ran. `TheTimeAScriptRunsCountsInTheRegionItsObjectIsInFromItsFirstSliceThereAndNoLongerInTheRegionLeft` crosses a busy script and checks that the region entered's total starts to grow with the script's first slice there and the region left's stays where it was when the script left. An operator reads from its rate how much of its scripts' time a region carries.

### A process configured with two region files does not run both

It does not start. `RegionLoaderFileSystem` reads every `*.toml` (and the older `*.xml` with no `.toml` of the same name) in the regions folder, and `LoadRegionsStartup.PostInitialize` runs `CheckRegionsForSanity` on them: for more than one region it logs `Loading more than one region per simulator is not supported`, then `Halting startup due to conflicts in region configurations`, and the process exits with code 1 (the duplicate-ID, location and port checks after it are unreachable and untested). The loop that creates the regions, and the online route's `409 too_many_regions`, are written for one region and would run several once the check goes. What a process with several regions would need that the script engine does not have today (found by reading, for lifting the limit): `AsyncCommandManager` is static, and polls the HTTP and XML-RPC replies of **the first engine only** (`m_ScriptEngines[0]`), so a second region's `http_response` events would never be posted; and it offers an `http_response` to each engine in turn by local ID, which two regions can share. The code's own comment gives the physics library's thread safety as the reason for the limit, which the physics engine of 10.0 (Jolt) may not share. Handing a running script over inside one process is therefore not built; and it would do nothing for the dev grid or the Compose grid, which run one region to a process.

## Against v0.9.45

Every crossing fixture above was run on the last release of the old line, v0.9.45, and on `master` on the same machine, interleaved fixture by fixture, through the same harness: ten crossings each way per smoothness scenario, three for the platform and the targets, with the guards reporting instead of asserting (`HALCYON_CROSSING_GUARDS=report`). The crossing scripts timed themselves in chat, because v0.9.45 writes no `[CROSSING]` lines of today's form. The method, the full table and the limits are in [legacy-comparison.md](legacy-comparison.md); the harness and the raw tables are on the branch `legacy-comparison`.

| What | v0.9.45 | Halcyon 10 |
| --- | --- | --- |
| walk, run, jump, fly, vehicles 5 to 40 m/s, a vehicle at 30 degrees, 10 attachments, the bridge, neighbours | all clean, except one 40 m/s vehicle that bounced back | all clean |
| a running avatar at the border | **drops from 7.68 to 3.84 m/s** (the run-state bug) | keeps its run |
| pop of a jump at the border (median) | 1.71 to 1.84 m | 0.15 to 0.17 m |
| pop of a vehicle at 20 and 40 m/s (median) | 0.92 to 2.08 m | 0.58 to 1.69 m |
| a vehicle turned by its driver in open air at 20 m/s (0 and 100 ms one way) | of 12: 3 clean, 1 bounced back, 8 stuck at the border; run again, 7 clean, 1 bounced back, 4 stuck | 12 clean, both runs |
| a vehicle turned in open air at 40 m/s | 12 clean | 12 clean |
| a vehicle turned at the border, 20 and 40 m/s | 24 clean; run again, 21 clean, 3 bounced back (40 m/s) | 24 clean, both runs |
| the ride platform, alone and seated | 18 clean | 18 clean |
| the ride platform, standing rider | 6 left behind | 4 left behind, 1 no updates, 1 clean (a standing rider is not handled) |
| a script crossing alone or seated: globals, timer, listen, state | kept in 10 of 10 each | kept in 10 of 10 each |
| the script's silence across the border | 0.49 to 0.57 s | 0.50 to 0.61 s |
| a moving vehicle's longest gap between updates | 0.09 to 0.12 s (about ten updates a second) | 1.01 to 1.24 s (a known difference against the "one a second" of "The check"; inside the guard. 10.1 keeps the steady rhythm and sends a vehicle that turns or changes speed more often: item 1 of "Known limits") |

The time from the border to the first update of the region entered (from the viewer's updates on both, as "The check" defines it) is longer on Halcyon 10 at no added latency: an avatar walking, running, jumping or flying 1 to 35 ms on v0.9.45 against 48 to 86 ms, a vehicle 0 to 4 ms against 0 to 18 ms (medians; the platform 0 to 92 ms on both), inside the guard. Diagnosed ([legacy-comparison.md](legacy-comparison.md), "Diagnosed"), it is mostly how it is measured:
- **The reference differs.** An update the physics asks for carries the physics position, so the viewer sees the line where it is. v0.9.45's updates carried the position the heartbeat had copied, so the viewer saw the line late, by about as much as the border check is late.
- **The border check is a heartbeat late on both versions.** `CheckForBorderCrossing` reads the position the previous heartbeat copied from physics. It reads the physics position from 10.0.1.
- **On Windows the heartbeat is slow on both versions.** It runs on the default 15.6 ms timer tick, a median 45 ms instead of 31. With a 1 ms timer the figure falls to 41 ms. The simulator asks for that timer from 10.0.1.
- **The handover after detection takes about as long as v0.9.45's.**

## Known limits

The run state and the fly boost are in "What the first measurement found"; the limits are:

1. **A vehicle that moves steadily is sent to the viewer once a second** (the gap column: 0.96 to 1.02 s). Between updates the viewer extrapolates, and at 40 m/s the vehicle's own pop is 0.5 m (largest 1.0 m at the crossing). This
   is the region's normal update rule, not the crossing's; it is why a crossing's own error cannot be told from a steady one below about 0.5 m at that speed. **10.1 (handoff brief 123 item A7) keeps that rhythm for a steady straight vehicle and changes the rule for the rest.** The persistence tick (every 64 steps) is what a steady vehicle is sent on; a viewer's straight-line extrapolation of a steady straight vehicle is 0.002 m off over it, so it is not sent more. A vehicle that turns or changes speed is sent when a viewer holding the last update, and moving the vehicle on from it by its velocity and angular velocity, would be 0.1 m or 0.02 rad from it, at most every fourth step (16 a second): a fast gentle turn (40 m/s at 0.1 rad/s) was sent about twice a second and 1.78 m off, and is now sent 5.3 times a second and at most 0.094 m off; a car circling steadily was sent 38 times a second and is sent 5.4; one pulling away 68 and 4.3. Per vehicle and viewer, about 50 bytes an update: 60 bytes a second steady, 800 at most. The crossing guards at 10, 40 and 20 m/s at 30 degrees ran green on 2026-12-07 (3 crossings each way, load 2 to 12): the longest gap at the border 0.51 to 0.99 s, pops 0.09 to 1.41 m (the 40 m/s cells 0.17 to 1.41, median 0.6), as before. `ATurnAtTheBorderWithAVehicle` at 20 m/s and 0 ms (3 each way per cell, load 1.8 to 2.6) ran clean in all 12 crossings: the vehicle turned 23 to 26 degrees in the second after the key, and was sent 6 to 10 times in that window.
2. **The harness at 0 ms is the best case** ("Latency" has the others). On loopback the viewer's `CompleteAgentMovement` reaches the neighbour 1.2 ms after the child agent update is accepted (`viewer_arrival`): on a network that is the event queue's long poll plus one
   round trip, tens to hundreds of milliseconds during which the avatar's physics is stopped in the region it left and not yet running in the one it enters (steps 3 to 9 above), and the viewer's own controls still go to the region it left.
   The viewers extrapolate for at most one second, so a stall under that is hidden and a longer one stops the avatar. The latency mode shows the shape of it; `viewer_arrival` in the metrics, on a real grid, gives the number.
3. **One crossing per session**, because LibreMetaverse 3.3.0 does not always complete the second or third crossing of a session: two crossings in a row (a vehicle crossing a corner, a long ride) are not measured by the guards. The ride platform's characterisations ("Riding a platform across a border") make a west crossing as the second of a session on purpose, and say so on its row.
4. **What the eye sees is not measured**: the animation, the camera, a physical vehicle against the other side's collision. `docs/viewer-validation.md`, "Region crossings" and "Crossing: run state, flight speed, the fly boost", is the owner's check.

### Candidate causes to test

- The avatar's physics is suspended in the leaving region from `prepare` (`Suspend()`) until the viewer's `CompleteAgentMovement` makes it a root agent in the next (`AddToPhysicalScene`): nothing simulates it for
  `child_update + handoff + viewer_arrival + upgrade`. The measure is `viewer_arrival`; "Latency" has it at 0, 50 and 100 ms one way (about two delays), and the neighbour's dead reckoning in `MakeRootAgent` that hides it for steady motion.
- `prepare` is the largest server-side phase (14 to 20 ms: `PauseUpdatesAndFlush`, awaited). A pre-warmed neighbour would not shorten it; ending the pause earlier might.
- (Done in 63a2: the run state, and the check of what else a new `JoltCharacter` is not given; the table is in "What the first measurement found".)
- The one-second update rhythm of a steady vehicle (item 1; kept in 10.1, where a vehicle that turns or changes speed is sent more often): the first update of the new region is a full update, and a viewer's extrapolated position is replaced by it (the pop).
- Controls sent to the old region while the avatar is already in the new one (the viewer's `LLAgent::sendMessage` goes to the region it was in until `AgentMovementComplete`): the new region has the last controls from the child
  agent update, the old one has none to use.
- A vehicle with an avatar waits for the object first (the seated avatar's `prepare` covers it) and then sends the avatar: two serial crossings, the second after the first has finished.
