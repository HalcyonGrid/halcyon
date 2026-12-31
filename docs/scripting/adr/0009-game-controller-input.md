# 0009. Game-controller input: the viewer's `GameControlData` over UDP, decoded by the region, delivered as `game_control` to the scripts the avatar granted `PERMISSION_GAME_CONTROL`

- Status: Accepted (2026-12-08, by the owner: the revision of 2026-12-08, every question answered; questions 1, 2, 3, 5 and 7 as recommended, question 8 "allow remote vehicle control as already defined")
- Date: 2026-12-08
- Decided by: the owner, on acceptance (the 10.1 release's game-control item, brief 123 item B8; the design is the worker's)
- Builds on: [ADR 0047](../../adr/0047-rolling-upgrades-within-a-major.md) (a minor only adds: points 3 and 4), [ADR 0022](../../adr/0022-viewer-support-target.md) (the target viewers), [ADR 0045](../../adr/0045-region-crossings-move-authority-with-the-crossing.md) (point 3: the controls follow the avatar), [ADR 0048](../../adr/0048-a-slow-rider-never-holds-a-vehicle.md) (points 2 and 4: the held avatar and the relay along the forward pointers)
- Read with: [lsl-coverage.md](../../lsl-coverage.md) (batch S2-4), scripting/0006 (what a viewer does with a permission bit it does not know), [crossings.md](../../crossings.md) ("The controls follow the avatar", "A viewer that is late is sent to its avatar", "What a script loses at a crossing")

## Revision of 2026-12-08

The owner's review asked for three changes, and this revision makes them:

1. **Crossings.** The first version said nothing crosses regions (point 7). The owner asked that the design follow the decisions made for movement keys at a crossing (ADR 0045 point 3) and during a hold (ADR 0048). Point 7 is rewritten: controller input takes the keys' path, windows, epochs and endings. Points 2, 5, 8, 9 and 10 change with it.
2. **The mode functions** (question 4). The owner asked whether leaving them out hurts scripts, and whether the viewers' source has the values. It does: the LSL definitions both viewers ship give every name and value. The three functions and their 47 constants join the set (points 1 and 11).
3. **The proof viewer** (question 6). The stock Linden viewer cannot log in to Halcyon. The check uses a build of Firestorm `master` (point 10).

Questions 1, 2, 3 and 5 are answered as recommended. New questions 7 and 8 come from what this revision found.

## Context

### The names

Batch S2-4 in the inventory (`tests/Fixtures/lsl-second-life-names.tsv`) has **32 constants and 1 event**, each with Second Life's value:

- the event `game_control(key id, integer button_levels, list axes)`;
- six axis indexes, `GAME_CONTROL_AXIS_LEFTX` (0), `LEFTY` (1), `RIGHTX` (2), `RIGHTY` (3), `TRIGGERLEFT` (4) and `TRIGGERRIGHT` (5);
- twenty-one button bits: `GAME_CONTROL_BUTTON_A` (0x1), `B` (0x2), `X` (0x4), `Y` (0x8), `BACK` (0x10), `GUIDE` (0x20), `START` (0x40), `LEFTSTICK` (0x80), `RIGHTSTICK` (0x100), `LEFTSHOULDER` (0x200), `RIGHTSHOULDER` (0x400), `DPAD_UP` (0x800), `DPAD_DOWN` (0x1000), `DPAD_LEFT` (0x2000), `DPAD_RIGHT` (0x4000), `MISC1` (0x8000), `PADDLE1` to `PADDLE4` (0x10000 to 0x80000) and `TOUCHPAD` (0x100000);
- four aliases that were then found only on the wiki: `GAME_CONTROL_BUTTON_SOUTH` (0x1), `EAST` (0x2), `WEST` (0x4) and `NORTH` (0x8);
- `PERMISSION_GAME_CONTROL` (0x100000). No Halcyon permission uses that bit.

### The LSL definitions the viewers ship (read 2026-12-08)

The viewers no longer keep their script editor's keyword file in their own tree. Both build it from Linden Lab's `secondlife/lsl-definitions` package: `indra/cmake/LSLDefinitions.cmake` lines 6 and 7 copy the package's `lsl_keywords.xml` to `newview/app_settings/keywords_lsl_default.xml`.

| Viewer | Commit | Package it ships | Where |
| --- | --- | --- | --- |
| Linden viewer `develop` (the default branch) | `9766d7f089` (2026-12-08) | `lsl_definitions` **0.7.0-game-control** | `autobuild.xml` line 1340 |
| Linden viewer `main` (release 26.5) | `946d2e134c` (2026-11-16) | the same | `autobuild.xml` line 1340 |
| Linden viewer `release/26.5.1` | `9d7974d757` (2026-12-04) | the same | `autobuild.xml` line 1340 |
| Firestorm `master` | `72e1967402` (2026-12-07) | the same | `autobuild.xml` line 1656 |

The package's tag `v0.7.0-game-control` is commit `0a080c7e2f` ("add support for game-control mode semantic data", 2026-09-30). Its `lsl_definitions.yaml` and its generated `generated/lsl_keywords_pretty.xml` define everything below. The repository's `main` (`680dd39424`, 2026-12-03) has the same 86 game-control entries with the same values; only the line numbers differ.

**The three functions** (`lsl_definitions.yaml` at `0a080c7e2f`, lines 11089, 11104 and 11121; keyword file lines 13716, 13739 and 13762). Each takes `key id`, costs energy 10 and has no sleep:

- `integer llGetGameControlMode(key id)` (function id 804): "a GAME_CONTROL_MODE_* integer indicating the current game-control mode for the avatar specified by id";
- `list llGetGameControlModeAxes(key id)` (806): "a list of floats representing the modal axes ... Element count and index meanings vary by mode";
- `integer llGetGameControlModeButtons(key id)` (805): "a bitmask of the modal buttons currently active ... Bit meanings vary by mode".

**The five modes** (type `GameControlMode`, line 208; constants from line 2339): `GAME_CONTROL_MODE_AVATAR` (0), `MOUSELOOK` (1), `FLYCAM` (2), `CAPTIVE` (3, sitting or controls taken) and `CURSOR` (4, the left stick moves the cursor).

**Twelve modal axis indexes**, each an index into the list `llGetGameControlModeAxes` returns:

- for AVATAR, MOUSELOOK and CAPTIVE: `GAME_CONTROL_AXIS_STRAFE` (0), `ADVANCE` (1), `TURN` (2), `LOOK` (3) and `RISE` (4);
- for FLYCAM: `GAME_CONTROL_AXIS_TRUCK` (0), `DOLLY` (1), `PAN` (2), `TILT` (3), `BOOM` (4), `ROLL` (5) and `ZOOM` (6).

**Twenty-six modal button bits**, each a bit of `llGetGameControlModeButtons`:

- for AVATAR, CAPTIVE, MOUSELOOK and CURSOR: `GAME_CONTROL_BUTTON_JUMP` (0x1), `CROUCH` (0x2), `SIT` (0x4), `TOGGLE_CURSOR` (0x10), `TOGGLE_SPEAK` (0x20), `TOGGLE_MOUSELOOK` (0x40), `TOGGLE_FLYCAM` (0x100), `ADVANCE_FORWARD` (0x800), `ADVANCE_BACK` (0x1000), `STRAFE_LEFT` (0x2000) and `STRAFE_RIGHT` (0x4000);
- MOUSELOOK and CURSOR add `CURSOR_BUTTON_LEFT` (0x200) and `CURSOR_BUTTON_RIGHT` (0x400);
- for FLYCAM: `GAME_CONTROL_BUTTON_ZOOM_OUT` (0x1), `PAN_RIGHT` (0x2), `PAN_LEFT` (0x4), `ZOOM_IN` (0x8), `TOGGLE_ALT_ZOOM` (0x10), `TOGGLE_FOLLOW` (0x40), `RESET` (0x80), `TOGGLE_FLYCAM` (0x100, shared with the other modes), `ROLL_CCW` (0x200), `ROLL_CW` (0x400), `DOLLY_FORWARD` (0x800), `DOLLY_BACK` (0x1000), `TRUCK_LEFT` (0x2000) and `TRUCK_RIGHT` (0x4000).

**Four new canonical names**, aliases of names already in the batch: `GAME_CONTROL_AXIS_LEFT_TRIGGER` (4), `GAME_CONTROL_AXIS_RIGHT_TRIGGER` (5), `GAME_CONTROL_BUTTON_SELECT` (0x10) and `GAME_CONTROL_BUTTON_HOME` (0x20). The definitions now mark eight of the batch's names as **deprecated**, each pointing to its new name: `A`, `B`, `X`, `Y`, `BACK`, `GUIDE`, `TRIGGERLEFT` and `TRIGGERRIGHT`. The aliases `SOUTH`, `EAST`, `WEST` and `NORTH` are in the keyword file now, so they are no longer wiki-only.

**The mode functions on the wiki** (pages `llGetGameControlMode`, `llGetGameControlModeAxes` and `llGetGameControlModeButtons`, last edited 2026-09-16, read 2026-12-08). The values they return are "a snapshot taken when the event was queued", so the mode, the buttons and the axes agree with the event being run. Outside a `game_control` event there is no snapshot: `llGetGameControlMode` returns **-1**, `llGetGameControlModeButtons` returns **0**, and `llGetGameControlModeAxes` returns an **empty list**. The axes list has **5** elements for AVATAR, MOUSELOOK and CAPTIVE, **7** for FLYCAM and **6** for CURSOR, and "may grow in the future". In CURSOR mode the elements are `CURSOR_DX` and `CURSOR_DY` in [-1, 1], `CURSOR_PX` and `CURSOR_PY` "are pixel values" (not limited to [-1, 1]), and `CURSOR_NX` and `CURSOR_NY` in [0, 1]. The cursor names are page labels: neither the wiki nor the definitions give them constants. Two sources disagree on one point: the definitions' tooltip for `GAME_CONTROL_AXIS_ZOOM` says index 6 "for AVATAR, MOUSELOOK, CAPTIVE, and FLYCAM", but both viewers send zoom in FLYCAM only (below). This record follows the viewers and the wiki.

**One tooltip disagrees with the wiki.** The definitions' tooltip for the event says "Only triggers for scripts in attachments or seats". The wiki's `PERMISSION_GAME_CONTROL` page lets any object ask for the permission ("think remote controlled vehicles"), and question 3 was answered that way. See question 8.

### What Second Life does

**Documented** (the Second Life wiki's pages `game_control`, `PERMISSION_GAME_CONTROL`, `GAME_CONTROL_BUTTON_SOUTH`, "LSL Game Control Beta" and the three mode functions, read 2026-12-08):

- The event fires "when compatible viewer sends fresh **GameControlData** message". `id` is the avatar, `button_levels` the bits of the buttons held, and `axes` "always 6" floats in [-1, 1], which "may gain new axes over time".
- It needs `PERMISSION_GAME_CONTROL` granted by the controlling avatar, "automatically granted if the script is attached or sat upon". `llTakeControls` is not involved.
- Server release v2026.05 renamed the UDP message to `GameControlData` and added the permission. Test viewers older than 0.7.11 are "incompatible with the server".
- "If enabled at the client: avatar movements may be translated into GameControl input." Keyboard movement then arrives as controller data.
- A mode change alone fires the event. The mode functions read a snapshot queued with the event (above).
- No page gives a rate, a throttle or a bug, and **no page says what happens at a region crossing or a teleport: not known.**

### Which viewers send it

Read 2026-12-08 from the viewers' source on GitHub (`secondlife/viewer` and `FirestormViewer/phoenix-firestorm`) and from LibreMetaverse's message template:

| Viewer | Sends controller data? | Where |
| --- | --- | --- |
| **Linden viewer 26.5 and 26.5.1**: a protocol reference, not a target (ADR 0022): it cannot pick a third-party grid, so it cannot log in to Halcyon | **Yes**: `GameControlData`, High 33, UDP, `NotTrusted Zerocoded`, only to a region whose `SimulatorFeatures` has `GameControlEnabled` true | `develop` at `9766d7f089`: `scripts/messages/message_template.msg` line 9503 (the message), lines 9349 to 9502 (the modes and their axes and buttons) |
| **Firestorm 7.2.5.81788** (the latest release; the owner's daily viewer) | **No.** Its template lists the old `GameControlInput` (High 32), but nothing sends it: there is no game-control code. Its permission table has 19 entries and lacks bit 20 | the release tag's `scripts/messages/message_template.msg` line 9276 |
| **Firestorm 7.3.0 beta** (`Firestorm_Beta_7.3.0.82931`), and the owner's patched test tree built on it | **No** (it predates the merge) | |
| **Firestorm `master`** (`72e1967402`, 2026-12-07; it merged Linden release 26.5 on 2026-10-17, `f7921ebc9f`) | **Yes**, the Linden code with **no OpenSim condition** (below). The next Firestorm release sends it | `scripts/messages/message_template.msg` line 9508; `indra/newview/llappviewer.cpp` lines 1622 to 1680 (`sendGameControlData`) and 6409 to 6420 (the gate); `indra/newview/llviewerregion.cpp` lines 4061 to 4065; `indra/newview/llagent.cpp` lines 1376 to 1389; `indra/newview/llscriptruntimeperms.h` line 67 (bit 20, `UseGameControlInputs`) |
| **LibreMetaverse 3.5.0** (and `master`), the test client | **No.** Its template knows only `GameControlInput` (High 32), and nothing sends that | `data/message_template.msg` line 9276 |

**Firestorm `master` sends it to an OpenSim-family grid** (read at `72e1967402`):

- `llappviewer.cpp` lines 6409 to 6420, in the main loop: when `LLGameControl::computeFinalStateAndCheckForChanges()` says a message is due, `LLViewerRegion* regionp = gAgent.getRegion(); if (regionp && regionp->gameControlEnabled()) { sendGameControlData(); }`.
- `llviewerregion.cpp` lines 4061 to 4065: `gameControlEnabled()` is `mSimulatorFeatures.has("GameControlEnabled") && mSimulatorFeatures["GameControlEnabled"].asBoolean()`.
- Neither is inside `#ifdef OPENSIM`, and neither asks which grid the viewer is on. The nearest `#ifdef OPENSIM` in `llviewerregion.cpp` (line 4035) closes at line 4040 around `meshRezEnabled()`. So a Firestorm OpenSim build of `master` sends `GameControlData` to any region that advertises the feature.
- `sendGameControlData()` ends with `gAgent.sendMessage()`, which sends to `mRegionp->getHost()` (`llagent.cpp` line 1388): **the viewer's own region**, the same host its `AgentUpdate` goes to.
- The read-only reference clone of Firestorm beside the Halcyon tree is at `master` `e5a7184ae2` (2026-11-23), which already has this code (`llappviewer.cpp` lines 1631 and 6424). The owner's writable test tree is built on 7.3.0 beta `8d70b2aadf` plus Halcyon test patches, and has no game-control code.

**What the viewer sends** (Firestorm `master` `indra/llwindow/llgamecontrol.cpp` lines 536 to 598 and 4060 to 4098; `llgamecontrol.h` lines 92 to 100 and 145 to 249; `llappviewer.cpp` lines 1622 to 1680):

- Every message carries the **whole** state: up to six canonical axes (S16), one 32-bit button mask, the viewer's `ActionMode` (U8: 0 avatar, 1 mouselook, 2 flycam, 3 captive, 4 cursor, 5 none), the mode's semantic axes (5 for modes 0, 1 and 3; 7 for flycam; 6 for cursor; none for 5) and semantic buttons, and `Packet`, a U8 sequence number "used to ignore late arrivals". Trailing zero axes and zero masks are left out, and "the server will zero unpacked Values". Cursor slots 2 and 3 are pixels, and slots 4 and 5 map [0, 1] onto [0, 32767].
- It is sent at once on a change, at most once per 1/45 s, then **resent for ever** with a period that starts at 100 ms and grows four times each time, with no cap. A change restarts the backoff. Each resend has a new `Packet` number.
- It is sent **whether or not a controller is plugged in** (`g_sendToServer` defaults to true). Keyboard movement is folded into the canonical axes and into the mode's semantic state (`setExternalInput`, lines 3055 to 3125). **A crossing does not force a send**: the viewer sends to its new region at the next change or resend. Only a region change from one without the feature makes the first message go at once ("While unsupported the resend deadline is left untouched").
- The deprecated `GameControlInput` (High 32) is no longer sent by any viewer.

### How movement keys cross today (10.1)

- **The viewer sends to the region it calls its own**, which changes only at `AgentMovementComplete` (ADR 0045 Context, point 1). So during a crossing, and for the whole of a hold, its keys reach the region it is leaving.
- **The region left keeps them while the avatar is in transit** (`ScenePresence.KeepControlsInTransit`: kept, not applied). After the hand-off it **forwards** them in a window to the region entered (`ControlsForwardingWindow`, `PUT /agent2/<agent>/<handle>/controls`, `ControlsForwardMessage`). The window is opened only for a crossing whose epoch the region entered acknowledged (`SendAvatarState`, `TransitType.OutboundCrossing`), never for a teleport. The window lasts 5 s, or the length of the hold for a ride (`ControlsForwardingRules.WindowFor`). The sender coalesces to one message every 50 ms unless the control flags changed, sends at most 40 a second (burst 5), and stops at any answer but `200` or `429`.
- **The region entered** checks the epoch and its sender, the window, the sequence and the rate (`ScenePresence.AcceptForwardedControls`), and applies the keys (`ApplyForwardedControls`). It stops taking them at the viewer's first direct `AgentUpdate` (`IncomingControlsWindow.CloseForDirectUpdate`).
- **A held avatar** (ADR 0048 point 2) takes no input of its own: `HandleAgentUpdate` returns at once for `IsHeld`, and its stand-in client raises none. The forwarded keys reach the vehicle's scripts that took them (`SendControlToScripts`).
- **A region that passed a held avatar on relays** along its forward pointer (`Scene.RelayForwardedControls`, ADR 0048 point 4), at most 8 hops deep (`ControlsForwardMessage.Hops`, field 13). The holder answers `409` after the takeover, which ends the chain back to the region left. A hop that cannot relay, a region of 10.0.x among them, ends the relay there. A walker that crosses on alone (ADR 0048 point 12) takes no relay window.
- **What reaches a crossed script after its state was taken** is sent on to the region entered (brief 109), except a `timer` and a `control` event (`ExecutionScheduler.IsCarriedElsewhere`): the region entered raises the control event itself from the forwarded keys.

### What Halcyon has

- The client stack decodes UDP with LibreMetaverse 3.5.0 (`Packet.BuildPacket` in `LLUDPServer`). High 33 is unknown to it, so today such a packet would be logged as "Malformed data" with a hex dump. No region advertises `GameControlEnabled`, so no viewer sends one.
- `ISimulatorFeaturesModule.AddFeature` lets a module add a feature.
- Implicit permissions (`GetImplicitPermissions` in `LSLSystemAPI.cs`): a list for the wearer of an attachment and a list for an avatar seated on the object. A request for only implicit bits is granted without a dialog.
- A new event is a row appended to Phlox's event table, with no `ScriptEvents` bit, as `linkset_data` was. The scheduler drops an event for which the state has no handler. `RuntimeState.IsEventQueued` exists. The queue holds 64 events.
- A queued event is a `PostedEvent` (its type, its arguments and the detected-object data, `DetectVars`), saved in a script's run state as a `SerializedPostedEvent` (protobuf fields 1 to 4). `RuntimeStateValidator` refuses a queued event whose argument count differs from its handler's, so nothing can ride along as an extra argument.

## Decision

1. **The set** (revised 2026-12-08): **79 constants, 1 event and 3 functions**, each with Second Life's name and value, from the definitions both viewers ship (Context). No `hal` name is needed: every name is Second Life's.
   - The batch's 32 constants and the event, as listed in Context.
   - 47 constants more: the 5 modes, the 12 modal axis indexes, the 26 modal button bits, and the 4 canonical aliases `GAME_CONTROL_AXIS_LEFT_TRIGGER`, `GAME_CONTROL_AXIS_RIGHT_TRIGGER`, `GAME_CONTROL_BUTTON_SELECT` and `GAME_CONTROL_BUTTON_HOME`.
   - The functions `llGetGameControlMode`, `llGetGameControlModeAxes` and `llGetGameControlModeButtons` (point 11).
   - The eight names Second Life now marks deprecated stay, with their values. They are marked `D` in the inventory, as the definitions mark them. Halcyon removes nothing that scripts already use.
   - The cursor-mode axis labels (`CURSOR_DX` to `CURSOR_NY`) get no constants, because Second Life defines none. A script indexes them as 0 to 5.
   - The build adds the 47 constants and the 3 functions to the inventory (source `kw`) and to batch S2-4 in [lsl-coverage.md](../../lsl-coverage.md).
2. **Transport: UDP, because the viewer offers nothing else.** The target viewers send controller data only as the UDP message `GameControlData` (High 33). There is no capability form to prefer, so HTTP is not an option here.
   - The region **advertises `GameControlEnabled: true`** in `SimulatorFeatures` through `AddFeature`, from the new module of point 8 (question 1).
   - The client stack **decodes High 33 itself**, ahead of `Packet.BuildPacket`, because LibreMetaverse does not know it: zero-decoding, the `AgentData` block and the four variable blocks. Any read past the end, or a block count the length cannot hold, drops the packet without logging its bytes. When LibreMetaverse gains the message, its class replaces the decoder (question 5).
   - (Revised 2026-12-08.) The packet is accepted only on the circuit of the agent's own presence in the region, with `AgentID` and `SessionID` matching the circuit (as `AgentUpdate` is checked). What happens next depends on the presence:
     - a **root** that is not in transit: the state is taken here (points 3 and 5);
     - a root **in transit**: kept, not posted (point 7.1);
     - a **child with an open forwarding window**: forwarded (point 7.1);
     - anything else, a **held** avatar included: dropped, as its `AgentUpdate` is.
   - **`GameControlInput` (High 32) is ignored**. No target viewer sends it, and Second Life's server no longer accepts it (the wiki: older test viewers are "incompatible").
3. **Input: forgiving, read as the viewer means it, never corrected.**
   - **Axes**: the first six values are kept and the rest ignored. Missing ones are 0. Each is `value / 32767`, clamped to [-1, 1], so -32768 is -1. The sign is the viewer's: Halcyon flips nothing.
   - **Buttons**: all 32 bits of the first `Buttons` block, including bits 21 to 31, which have no LSL name. A missing block is 0. Further blocks are ignored. There is **no cap on how many buttons are held**: the wiki's "at most 16" is a limit of Second Life, not of the data.
   - **Mode and semantic data** (revised 2026-12-08): `ActionMode`, `ModeAxes` (as many as sent, up to 16) and the first `ModeButtons` mask are kept as sent, unknown modes included, as the raw values (S16, U32, U8). Scripts read them through point 11. They count for point 5 and are kept with each queued event.
   - **Late arrivals**: a message whose `Packet` is not 1 to 127 ahead of the last accepted one (mod 256) is dropped, unless no message was accepted from that agent for one second. That keeps a burst of loss from locking the agent out. The last accepted `Packet` crosses with the state (point 7.2), so the region entered goes on checking from it.
4. **Who gets the event: every script in the region that holds `PERMISSION_GAME_CONTROL` granted by that avatar**, in a state with a `game_control` handler. The region is the one that holds the avatar's authority (point 7.5). Order between scripts is not defined.
   - **The permission** is asked with `llRequestPermissions`. It is **implicit** (granted without a dialog) for the **wearer** of an attachment, a HUD included, and for an avatar **seated** on the object: it joins both implicit lists. Otherwise the viewer asks with its own line, "Use gamepad inputs." (bit 20), and **any avatar** may grant it. That is the remote-control case, the same as `PERMISSION_TRIGGER_ANIMATION` (question 3).
   - It is held, kept and lost as every runtime permission is. It needs no change to how permissions are stored (`PermsMask` is an `int`).
   - Firestorm 7.2.5 does not know bit 20: a request for it alone shows no dialog there (scripting/0006, Context). That viewer sends no controller data anyway.
   - A bot has no viewer, so it sends nothing and no script gets an event from it.
5. **When the event fires, and how often: on change, latest wins** (revised 2026-12-08: forwarded state counts, and the coalescing keeps the snapshot).
   - An event is posted when a state differs from the last state this region accepted for that avatar in anything: buttons, axes, mode or semantic data. The state may come from the viewer directly or be forwarded (point 7). A resend that changes nothing posts nothing (question 2). The first state a region takes for an avatar always counts as a change, whether it came directly or was forwarded.
   - **One pending event per script and avatar**: if a script already has an unrun `game_control` from that avatar in its queue, the newer state replaces that event's arguments and its snapshot (point 11) instead of queueing another. A slow script, or a viewer that sends at 45 Hz, can never fill the 64-event queue, and the script always gets the newest state.
   - There is no message rate limit beyond the UDP server's own and, for forwarded state, the window's 40 a second. Decoding is a few dozen bytes, and the coalescing bounds the scripts' cost.
6. **Output: strict.** `id` is the avatar's key. `button_levels` is the 32-bit mask as an LSL integer, so bit 31 is negative. `axes` is **always exactly six floats** in [-1, 1], in the order of the `GAME_CONTROL_AXIS_*` indexes. The mode functions' output is in point 11.
7. **At a crossing and during a hold, controller input takes the movement keys' path** (rewritten 2026-12-08; it replaces "Nothing crosses regions"). The keys' design is ADR 0045 point 3 and ADR 0048 points 2 and 4. This point changes none of its windows, epochs, caps or answers. Controller state rides in the same messages, as one optional field.
   1. **Same path.** The viewer sends `GameControlData` to the same host as `AgentUpdate` (Context: `gAgent.sendMessage()`). So during a crossing and a hold it reaches the region left, and that region treats it as it treats `AgentUpdate`:
      - **In transit** (root, `IsInTransit`): decoded and checked (points 2 and 3), then kept as the presence's latest controller state, **not posted** to the region left's scripts, as kept keys are not applied. If the crossing is taken back, the presence is a root again, and a kept state that differs from the last one posted is posted then.
      - **After the hand-off** (a child with an open forwarding window): decoded, checked and **offered to the same `ControlsForwardingWindow`**. A change of controller state is urgent, as a change of control flags is: it goes at once, and otherwise every 50 ms at most. The window opens and ends exactly as today: only for an acknowledged crossing, never for a teleport. It lasts 5 s, or the length of the hold for a ride. It ends at `409` (the viewer's own updates are at the region entered, or the window there is closed), at `400` or `404` (a neighbour without the route), or when the viewer stops sending.
      - **A kept state is offered when the window opens**, as late keys are (`OpenControlsForwarding`).
   2. **The wire: one optional field on the existing message.** `ControlsForwardMessage` gains **field 14, `GameControl`**, a nested message. It holds the canonical axes (up to 6 S16), the button mask (U32), `ActionMode`, the semantic axes (up to 16 S16), the semantic button mask and the viewer's last accepted `Packet`, all as received and unconverted. Every message the window sends carries the **latest whole state** the region left holds, as it carries all the keys. A message whose region holds no controller state for the avatar leaves the field out, and an absent field changes nothing at the receiver. The field is input, never a position, a velocity or a force: `ControlsFollowTheAvatarTests`' member list takes it in. It adds about 72 bytes typically and about 108 at the worst, inside the 1 KiB bound of ADR 0045 point 7. Field 1 keeps its varint rule.
   3. **One snapshot for both sources.** `ControlsSnapshot` gains the controller state. An offer from `AgentUpdate` carries the latest controller state, and an offer from `GameControlData` carries the latest keys, so the latest offer always holds both and neither goes back in time.
   4. **The region entered and every holder take it as the viewer's own.** A forwarded message admitted by the window (epoch, sender, sequence, rate) hands field 14 to the module of point 8. The module applies it as a state from the viewer (points 3 and 5) and posts on change to that region's scripts. This is true for a provisional root, a root whose viewer has not sent directly yet, and a **held avatar**. The held avatar takes no input of its own (ADR 0048 point 2). The forwarded state reaches the scripts that hold the permission from it: the vehicle's (its seat's implicit grant travelled with the script) and those of the attachments rezzed when it became held.
   5. **Which region's scripts get `game_control`: the one that holds the avatar's authority, one region at a time.**
      - **Before the hand-off**: the region left. While the avatar is in transit nothing is posted (7.1).
      - **From the acceptance**: the region entered.
      - **While held**: the current holder.
      - **After the takeover**: the holder, from the viewer's own messages.
      - **Never** a region left after its hand-off, a region that holds only a forward pointer, or a child presence.
      - A script whose object is itself crossing gets nothing in its stopped copy. It receives the state in the region entered (7.8).
   6. **The relay along the pointers.** `Scene.RelayForwardedControls` copies field 14 into its own snapshot with the keys, and its relay window sends it on, at most 8 hops as today. Its endings are the keys' endings:
      - **At the takeover** the holder answers `409` to a forwarded message after the viewer's first direct `AgentUpdate` **or `GameControlData`** (7.7), and the chain back to the region left ends.
      - **A hop that cannot relay** ends the relay there: a region of 10.0.x, a refusal, or no answer. Keys and controller state stop together.
      - **A walker that crosses on alone** (ADR 0048 point 12) takes no relay window, so neither keys nor controller state follow it beyond the region it was provisional in.
   7. **The first direct message closes the incoming window.** The region entered, or a holder after the takeover, stops taking forwarded state at the viewer's first direct `AgentUpdate` or `GameControlData`, whichever comes first (`CloseForDirectUpdate`). Anything forwarded after it is older.
   8. **The coalesced pending event at a crossing.**
      - A `game_control` still queued when the script's state is captured travels in the state with its snapshot (point 11) and runs in the region entered. It is still the pending one there: a newer state for the same avatar replaces its arguments and snapshot (point 5).
      - A `game_control` posted to the stopped script after its state was captured is **not sent on** by the script-event forwarding (brief 109). `game_control` joins `timer` and `control` in `IsCarriedElsewhere`: the region entered raises it from the forwarded state, and sending it as well would run it twice.
      - A script that is loaded with the bit held, in a region that holds a state for the avatar who granted it, gets **one `game_control` with that state at its load**, coalesced into any pending one. That covers a change the region took while the script was still on its way. At worst it repeats the values the script already has.
      - The region left drops its per-avatar state when its forwarding window ends, or at once when none was opened. It no longer drops it when the presence becomes a child.
   9. **A teleport forwards nothing**, as for keys. The destination starts with no state, and the viewer's next message there counts as a change. A change made during the teleport reaches it at the next resend: the backoff restarted at the change, so that resend comes within about three times the teleport's length.
   10. **A region of 10.0.x on either side**: a crossing into it is not acknowledged, so no window is opened and nothing is forwarded. That region does not advertise the feature, so the viewer stops sending once it is attached there. A crossing out of it carries epoch 0 and opens no incoming window. When the viewer reaches a 10.1 region from one without the feature, it sends at once (Context).
8. **The build touches the client stack, the region framework, a new module, the script engine and the crossing path's forwarded controls. It touches `ScenePresence` (its controls part only), not `SceneView`** (revised 2026-12-08: the first version touched neither).
   - **The client stack**: the decoder of point 2, and a new `IClientAPI` event that carries the decoded message, raised by `LLClientView`. `SilentClient`, the held avatar's stand-in and the test clients get the empty event.
   - **A new region module**: it adds the feature and subscribes to the event through `OnNewClient`. It keeps each avatar's state and sequence number: dropped at `OnClientClosed`, and at the end of the forwarding window for a presence that became a child (7.8). It routes a message by the presence's state (point 2). It also keeps a registry from avatar to script items that hold the permission. The registry is filled when a grant includes the bit and when a script starts with the bit already held. It is checked when an event is sent: the item must still be in the region and still be granted by that avatar. It posts through `IScriptModule`, and makes the load-time post of 7.8.
   - **The crossing path, at the forwarded controls only**:
     - `ControlsForwardMessage` (field 14);
     - `ControlsSnapshot` and `ControlsForwardingWindow.Offer` (the controller state, urgent on change);
     - `ScenePresence.Controls`: offering controller state for a child or a presence in transit; handing an admitted message's field 14 to the module; closing the incoming window on a direct `GameControlData`;
     - `Scene.RelayForwardedControls` (it copies field 14).

     The transit states (`SendAvatarState`), the held avatar and its takeover (`ScenePresence.Held`, the stand-in client, the parked client), the pointers and the rider query do not change. Windows open, last and end where they do today.
   - **The script engine**: the event row, the 79 constants, the three functions (point 11), the two implicit lists, the "replace the queued event's arguments and snapshot" entry of point 5, the snapshot on `PostedEvent` and in its saved form, and `game_control` in `IsCarriedElsewhere`.
9. **Mixed versions (ADR 0047)** (revised 2026-12-08): this fits a minor. It adds no column and no table. The new wire between processes is **one optional field on an existing message** (`ControlsForwardMessage` field 14). The new stored data is **one optional field on a queued event in a script's run state** (`SerializedPostedEvent` field 5, point 11), as the stopped time's field 23 was added to the state in 10.1. The only other new wire is a viewer message that only a 10.1 region asks for.
   - **On a 10.0.x region**: it does not advertise `GameControlEnabled`, so no viewer sends controller data there and no event fires. A script that uses `game_control` or any of the new names does not compile there.
   - **Forwarded state**: a 10.0.x region never receives `ControlsForwardMessage` (it sends no epoch acknowledgement), so field 14 never reaches an older reader. Every 10.1 region that relays knows the field.
   - **The snapshot field**: a 10.0.x region that rewrites a run state drops it (protobuf-net drops unknown fields). Only a queued `game_control` that passed through such a region loses its snapshot. Back on 10.1, the mode functions then answer that event as if there were no snapshot (-1, 0, empty list).
   - **The permission**: a script holding `PERMISSION_GAME_CONTROL` keeps the bit in its item's `PermsMask` through a 10.0.x region, which does nothing with it.
   - **Crossing**: an avatar that crosses from a 10.1 region to a 10.0.x one stops sending, because the viewer reads each region's features. Back on 10.1 it starts again (7.10).
   - The release notes list this under "While regions of the previous minor still run".
10. **Testing** (revised 2026-12-08).
    - **Unit tests** feed the decoder raw High 33 bytes: zero-coded and not, missing and extra values and blocks, truncated packets, sequence wrap and the one-second reset.
    - **Engine tests** check:
      - the event's recipients, the implicit grants and the coalescing;
      - each mode function in each mode (the list lengths, the cursor pixels, an unknown mode);
      - the answers outside the event or for another `id`;
      - that the snapshot is the queued one: a newer state that replaces a pending event carries its own snapshot, and a state that arrives while the event runs does not change what the functions return.
    - **Crossing tests** (`tests/Halcyon.Region.Tests`, with the fake region clients of `RiderControlsAtACrossingTests` and `ControlsFollowTheAvatarTests`):
      - field 14 round-trips, and its absence changes nothing;
      - a controller-only change is forwarded at once;
      - state kept in transit is sent when the window opens;
      - the region entered posts on change and seeds the `Packet` check;
      - a direct `GameControlData` closes the incoming window;
      - the relay carries field 14 through one and two pointers to a held avatar's vehicle script, ends with `409` at the takeover, and ends at a 10.0.x hop;
      - a queued `game_control` crosses in the state with its snapshot;
      - `game_control` is not sent on by the brief 109 forwarder;
      - the load-time post happens, and a teleport forwards nothing.
    - **Integration**: LibreMetaverse cannot send the message, so the integration test writes the bytes itself on a logged-in client's circuit. That includes a crossing in which the client writes High 33 to the region left while its event queue is held back, and the vehicle script in the next region receives the event.
    - **The viewer check** uses a **Firestorm `master` build** (question 6). Keyboard movement produces controller data, so no gamepad is needed.
11. **The mode functions read the snapshot queued with the event** (new 2026-12-08).
    - **The snapshot** is the mode, the semantic button mask and the semantic axes of the state that made the event, kept on the `PostedEvent` beside its arguments, as `DetectVars` is. It is saved with a queued event in the run state as **optional field 5 of `SerializedPostedEvent`** (absent for every other event). It is replaced with the arguments when the event is coalesced (point 5). The functions read the **running** event's snapshot, as the `llDetected*` functions read its detected data.
    - **`llGetGameControlMode(key id)`**: inside a `game_control` event whose `id` is this `id`, the snapshot's `ActionMode` as an integer, an unknown mode included (0 to 255). Anywhere else, **-1**.
    - **`llGetGameControlModeButtons(key id)`**: in the same case, the snapshot's semantic button mask as an LSL integer (bit 31 negative). Anywhere else, **0**.
    - **`llGetGameControlModeAxes(key id)`**: in the same case, a list of floats whose length is the mode's own:
      - **5** for modes 0, 1 and 3;
      - **7** for mode 2;
      - **6** for mode 4.

      The list is padded with 0.0 where the viewer left trailing zeros out, and values sent beyond the mode's count are ignored. A mode Halcyon does not know gives as many values as were sent (at most 16). Each value is `value / 32767`, clamped to [-1, 1], with one exception: in mode 4, slots 2 and 3 are **pixels**, the S16 value as a float, unscaled, as the wiki says. Anywhere else, an **empty list**.
    - No sleep and no delay. The permission needs no separate check: only a script that holds it from `id` receives the event that carries the snapshot.
    - **What Halcyon already keeps is enough**: point 3 keeps the mode, the semantic axes and the semantic buttons, as sent, with each state. Nothing new is decoded.

## Consequences

- Second Life's game-controller event and its mode functions work with stock Firestorm from its next release, and with a Firestorm `master` build now, with no change to the viewer. The Linden viewer sends the same message but cannot log in to Halcyon (ADR 0022).
- Every Firestorm `master` viewer on a 10.1 region sends a small UDP message on each input change, and keyboard users do too. The cost is a few dozen bytes per change with a geometric backoff, and no script work unless a script holds the permission.
- Scripts receive keyboard movement as controller data when the viewer folds it in. That is the viewer's behaviour, passed through unchanged.
- **A driver with a gamepad keeps driving through a border and through a hold**, as a driver with keys does. The forwarded message grows by about 72 bytes typically (about 108 at the worst) while a controller state is known, and the window's rate and caps are unchanged.
- A vehicle's script gets one repeat of the current state after each crossing (point 5's first-state rule, question 7).
- The decoder is Halcyon's own until LibreMetaverse has the message. It is about a hundred lines, with tests.
- **Build estimate** (revised 2026-12-08):
  - **One Sonnet session** for the decoder, the module, the engine's event, constants, implicit grants and coalescing, and the mode functions with the snapshot field.
  - **One more Sonnet session** for point 7: field 14, the snapshot, the routing of a child or in-transit presence, the relay copy, the incoming window's close, the brief 109 exclusion, the load-time post, and the crossing tests.
  - **A fresh-context review** after the second session, because it touches the crossing path.
  - The owner's walk in a Firestorm `master` build.

## Alternatives considered and not taken

- **Delay the names because the owner's daily viewer cannot send it**: Firestorm's `master` already sends it, and its next release will.
- **Wait for LibreMetaverse to add the message**: its `master` does not have it, and the owner does not maintain it. A short decoder of Halcyon's own, with tests, costs less than the wait.
- **Fire on every message, resends included**: the viewer's never-ending resend would then wake a script every few seconds, and later every few minutes, with nothing new. Second Life's "fresh" is read as "changed".
- **Queue every event**: at 45 Hz a busy script loses later events of every kind once its queue fills. Latest-wins loses only stale controller states.
- **Nothing crosses regions** (this record's first version): the region entered would start empty, and the viewer does not resend on a crossing (Context). A driver's input change during a crossing or a hold would reach no script until the next resend, which can be tens of seconds after a long hold. It also differs from how the keys behave, which the owner asked this record to follow.
- **Carry the last state in the crossing's agent update (`AgentPutMessage`)**: it would not reach a holder beyond the first hop, and it would not carry a change made after the update was written. The forwarded controls already reach every holder with every change, so one field there does both.
- **A message of its own for forwarded controller state**: a second route, sequence, rate limit and relay beside the keys', with its own endings to keep in step. One field on the keys' message keeps a single order and a single set of endings.
- **Send only a changed controller state in the forwarded message**: a message the window drops for rate (`429`) could then lose a change. The whole state in every message costs under 100 bytes.
- **Leave the mode functions out** (this record's first version): the values exist in the definitions both viewers ship, and without them scripts lose what question 4's answer lists.
- **The mode functions read the region's latest state instead of a snapshot**: a handler would see a mode that does not match its `button_levels` and `axes` when a state arrives during the event, and a crossed event would find no state in the region entered. Second Life documents a snapshot.
- **An operator switch for the feature**: ADR 0047 point 4 does not need one, and its cost is small (question 1).

## Questions for the owner

1. **Advertise `GameControlEnabled` on every 10.1 region, with no operator setting?** Recommended: yes. The data costs little, it is used only by scripts the avatar allowed, and a setting would be one more thing to keep true. **Answered 2026-12-08 (the owner): as recommended.**
2. **Fire only when something changed (mode included), never on an identical resend?** Recommended: yes. Second Life documents "fresh" data and the mode change, not a timer, and the viewer's resends would otherwise be noise. **Answered 2026-12-08 (the owner): as recommended.**
3. **Implicit for the wearer and the seated avatar, and any other avatar by the viewer's dialog?** Recommended: yes, as Second Life documents it. The remote-control case needs the dialog, and the viewer's own line says what is granted. **Answered 2026-12-08 (the owner): as recommended.**
4. **The three mode functions and their constants.** The owner asked (2026-12-08): "would not including these compromise the effectiveness of writing scripts for this new feature? Can we get the values from viewer source code even if not on the wiki today?" **Answered by this revision: the values exist, and the functions are in the set** (points 1 and 11). The values come from Linden Lab's `secondlife/lsl-definitions`, tag `v0.7.0-game-control` (`0a080c7e2f`), which the Linden viewer and Firestorm `master` both ship as their keyword file (Context). The wiki now documents the functions too. **What scripts would lose without them:**
   - **The mode.** The canonical sticks keep moving when the resident switches to flycam, to the gamepad cursor or to mouselook. Without the mode, a vehicle cannot tell "the resident is steering" from "the resident is flying the camera or moving the cursor", and it drives while the resident looks around.
   - **The resident's own mapping.** The semantic axes and buttons are the canonical ones after the resident's bindings in the viewer's preferences: "advance" is advance on whatever stick, pad or key the resident bound to it, keyboard movement included. With only the canonical data, a script must assume the default layout, which breaks for anyone who remapped it.
   - **Consistency with Second Life content.** Scripts written for Second Life that read the mode would not compile on Halcyon.
5. **Decode High 33 in Halcyon now, and switch to LibreMetaverse's class if it gains one?** Recommended: yes. Offering the message to LibreMetaverse upstream is the owner's call, and the build does not depend on it. **Answered 2026-12-08 (the owner): as recommended.**
6. **The proof viewer.** The owner (2026-12-08): "We can't log into Halcyon with a stock LL viewer, but we can use latest Firestorm master as we already have a clone of the repo." **Answered: the check uses a Firestorm `master` build** (point 10).
   - From source, Firestorm `master` (`72e1967402`) sends `GameControlData` to any region that advertises `GameControlEnabled`, on an OpenSim-family grid as anywhere else (Context: `llappviewer.cpp` lines 6409 to 6420, `llviewerregion.cpp` lines 4061 to 4065, no `#ifdef OPENSIM`).
   - **What the owner builds**: Firestorm `master` at `72e1967402` or later, or the reference clone's `e5a7184ae2`, which already has the code. Use the same configuration as the reference build: an OpenSim build (`OPENSIM` ON), channel `Firestorm-private`.
   - The writable test tree is built on 7.3.0 beta and has no game-control code, so it is not the proof viewer as it stands.
   - The walk: a scripted vehicle and a HUD holding the permission, driven by keyboard (no gamepad needed), across a border and through a held ride.
7. **A repeat after a crossing** (new 2026-12-08): the first state a region takes for an avatar always counts as a change (point 5), so a vehicle's script usually gets one `game_control` with the values it already has after each crossing. The load-time post of 7.8 adds at most one more. Is a harmless repeat acceptable? Recommended: yes. A repeat costs one event per script per crossing, while a missed change would leave a vehicle steering on stale input. Telling the two apart would need the region entered to know what each script last saw. **Answered 2026-12-08 (the owner): accepted.**
8. **The definitions' tooltip says the event "Only triggers for scripts in attachments or seats"** (new 2026-12-08), but the wiki's permission page lets any object ask ("think remote controlled vehicles"), and question 3 was answered that way. Keep question 3's answer? Recommended: yes. The wiki page documents the remote-control case, the viewer has its own dialog line for it, and a narrower rule would restrict the server for no need of its own. Neither source says what Second Life's server does today; if the owner prefers Second Life's tooltip, the dialog case is dropped and nothing else changes. **Answered 2026-12-08 (the owner): "allow remote vehicle control as already defined"; question 3's answer stands.**

## Notes after the review (2026-12-08)

The first review of the finished item found these, and the owner decided the first. Each is a dated note on the point it touches; the decisions above stand.

1. **Point 4, `llMinEventDelay` (2026-12-08).** The scheduler's floor drops an event that comes sooner than the script's delay after the last one it handled, and `game_control` fires on change only, so a release that fell inside the delay was lost and, the viewer's resends being unchanged, never sent again: a vehicle drove on a stale "pressed". The scheduler now **holds the newest `game_control` state that the floor would drop, for each script and avatar, and delivers it when the delay ends** (still the one pending event for the avatar, by the same rule as for a busy script; a newer state replaces the held one; a delay taken away or a script reset or unloaded ends the wait; the scheduler wakes at the time the delay ends). The floor still lets one event through each delay, so with two avatars held the second waits for the next delay. Every other kind of event is dropped by the floor as before.
2. **Point 4, order (2026-12-08).** The module read a state under its lock and posted it after leaving it, so on two threads (the viewer's, a crossing's, a script's load) an older state could reach the engine after a newer one and replace it in the pending event. The module now **queues each avatar's posts in the order their states were read and one caller delivers them**: the last event a script is given is always the newest state the region took.
3. **Point 3, the registry (2026-12-08).** A part that is not in the scene for a moment (an object that arrives from a crossing, or a take that is undone) is **skipped, not forgotten**; its registration is dropped when the item holds nothing of the permission from the avatar, and when it stays away ten minutes.
4. **Point 3, standing up (2026-12-08, the owner's decision).** *"No just like most if not all automatic seated perms. camera tracking should follow SL and likewise revoke."* **When an avatar stands up from an object, the permissions the seat granted its scripts without a dialog end: `PERMISSION_GAME_CONTROL`, `PERMISSION_TRACK_CAMERA`, `PERMISSION_TAKE_CONTROLS` and `PERMISSION_CONTROL_CAMERA`.** Second Life's wiki states revocation on stand only for `PERMISSION_CONTROL_CAMERA`; the owner chose the same for the others. What the avatar granted in the viewer's dialog stays (the item marks the bits a dialog granted; the mark is not stored, so an item that was loaded or crossed with its object counts as the seat's). **`PERMISSION_TRIGGER_ANIMATION` is not revoked**: seat scripts stop their animation in `changed(CHANGED_LINK)` after the unsit and rely on it, and `llReleaseControls` and `llStopAnimation` there stay silent. A stand for a crossing does not revoke (the ride goes on). The same holds for a worn object that is dropped to the ground, whose scripts go on running: what the wearing granted ends with it; an object taken into the inventory stops its scripts and is granted again when it is worn. A script is not told (as for a viewer's revoke), `llGetPermissions` answers the new bits at once, and the module stops sending it events. Sitting again and asking again grants again.
5. **Point 7, a rollback (2026-12-08).** A crossing that is rolled back after the avatar became a child, with **no forwarding window open** (a teleport, a region of 10.0.x, a crossing with no epoch), has dropped the controller state this region kept for it; the avatar is a root again with no state until the viewer's next resend, which its backoff can put tens of seconds away (it has no cap). Until then the scripts keep the last state they were given. The cost of keeping the state across such a rollback is that a region would hold a state of an avatar it does not hold, and the cases that need it dropped (a teleport that succeeds) cannot be told from the ones that do not at that point, so it is not kept; the limit is documented in [crossings.md](../../crossings.md#the-game-controller-travels-with-the-keys-adr-scripting0009-point-7).
6. **Point 7, remote control (2026-12-08).** An object driven by an avatar that neither sits on it nor wears it (question 8, remote control) gets `game_control` **only while the object is in the region the avatar is in**: the region posts to the scripts of its own scene, and an object that crossed away gets no state from a region that does not hold the avatar, nor from the forwarded state, which is for the avatar's own seat and attachments. A remote control that must follow its object across a border is not supported.
7. **Point 7, a region that passed the avatar on (2026-12-08).** A holder that passes a held avatar on to the next region drops the controller state it kept for it, so an avatar that comes back (a ride through B, C and B again) is not given a stale state by a script that loads in B.
8. **The size of field 14 (2026-12-08).** About 72 bytes in the typical case (six axes, a few modal axes, two masks, the mode and the `Packet`) and about 108 at the worst; the earlier "under 100 bytes" was too low for the worst case. The bound of the message (1 KiB) is unchanged.

## Evidence (revision of 2026-12-08)

- **Viewer keyword definitions**: `secondlife/lsl-definitions` tag `v0.7.0-game-control` (`0a080c7e2f`):
  - `lsl_definitions.yaml`: the enums (line 208), the constants (from line 1995; modes from line 2339), `PERMISSION_GAME_CONTROL` (line 4267), `game_control` (line 8867), the functions (lines 11089, 11104 and 11121);
  - `generated/lsl_keywords_pretty.xml`: the modes (lines 2837 to 2873), `game_control` (line 10115), the functions (lines 13716, 13739 and 13762).

  `main` (`680dd39424`) has the same entries and values. The viewers ship that package: `indra/cmake/LSLDefinitions.cmake` lines 6 and 7; `autobuild.xml` line 1340 in `secondlife/viewer` `develop` `9766d7f089`, `main` `946d2e134c` and `release/26.5.1` `9d7974d757`; `autobuild.xml` line 1656 in Firestorm `master` `72e1967402`.
- **Viewer protocol**:
  - `secondlife/viewer` `develop` `9766d7f089`: `scripts/messages/message_template.msg` lines 9349 to 9503.
  - Firestorm `master` `72e1967402`:
    - `scripts/messages/message_template.msg` lines 9307 to 9538, the same text;
    - `indra/newview/llappviewer.cpp` lines 1622 to 1680 and 6380 to 6420;
    - `indra/newview/llviewerregion.cpp` lines 4061 to 4065;
    - `indra/newview/llagent.cpp` lines 1376 to 1389;
    - `indra/llwindow/llgamecontrol.h` lines 92 to 100 and 145 to 249;
    - `indra/llwindow/llgamecontrol.cpp` lines 536 to 598, 3055 to 3125 and 4060 to 4098;
    - `indra/newview/llscriptruntimeperms.h` line 67.
- **The Second Life wiki**, read 2026-12-08: `llGetGameControlMode` (edited 2026-09-16), `llGetGameControlModeAxes`, `llGetGameControlModeButtons` (edited 2026-09-16) and `game_control` (edited 2026-09-15).
- **Halcyon code read for point 7** (`src/Halcyon.Region/` unless named):
  - `Framework/Scenes/ControlsForwarding.cs` (`ControlsForwardingRules`, `ControlsSnapshot`, `ControlsForwardingWindow`, `IncomingControlsWindow`);
  - `Framework/Scenes/ScenePresence.Controls.cs` (`KeepControlsInTransit`, `OpenControlsForwarding`, `AcceptForwardedControls`, `ApplyForwardedControls`);
  - `Framework/Scenes/ScenePresence.cs` (`HandleAgentUpdate`);
  - `Framework/Scenes/Scene.cs` (`IncomingForwardedControls`, `RelayForwardedControls`);
  - `Framework/AvatarTransit/SendStates/SendAvatarState.cs` (the window opened for an acknowledged `OutboundCrossing` only);
  - `src/Halcyon.Framework/Communications/Messages/ControlsForwardMessage.cs` (fields 1 to 13);
  - `src/Halcyon.Scripting/ExecutionScheduler.cs` (`ForwardToRegionEntered`, `IsCarriedElsewhere`);
  - `src/Halcyon.Phlox/VM/PostedEvent.cs`, `src/Halcyon.Phlox/Serialization/SerializedPostedEvent.cs` (fields 1 to 4) and `src/Halcyon.Phlox/VM/RuntimeStateValidator.cs` (`CheckEvent`).
