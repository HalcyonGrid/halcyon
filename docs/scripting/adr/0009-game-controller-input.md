# 0009. Game-controller input: the viewer's `GameControlData` over UDP, decoded by the region, delivered as `game_control` to the scripts the avatar granted `PERMISSION_GAME_CONTROL`

- Status: Proposed
- Date: 2026-12-08
- Decided by: the owner, on acceptance (the 10.1 release's game-control item, brief 123 item B8; the design is the worker's)
- Builds on: [ADR 0047](../../adr/0047-rolling-upgrades-within-a-major.md) (a minor only adds: points 3 and 4), [ADR 0022](../../adr/0022-viewer-support-target.md) (the target viewers)
- Read with: [lsl-coverage.md](../../lsl-coverage.md) (batch S2-4), scripting/0006 (what a viewer does with a permission bit it does not know)

## Context

### The names

Batch S2-4 is **32 constants and 1 event**, each with Second Life's value (`tests/Fixtures/lsl-second-life-names.tsv`):

- the event `game_control(key id, integer button_levels, list axes)`;
- six axis indexes, `GAME_CONTROL_AXIS_LEFTX` (0), `LEFTY` (1), `RIGHTX` (2), `RIGHTY` (3), `TRIGGERLEFT` (4) and `TRIGGERRIGHT` (5);
- twenty-one button bits from the keyword file: `GAME_CONTROL_BUTTON_A` (0x1), `B` (0x2), `X` (0x4), `Y` (0x8), `BACK` (0x10), `GUIDE` (0x20), `START` (0x40), `LEFTSTICK` (0x80), `RIGHTSTICK` (0x100), `LEFTSHOULDER` (0x200), `RIGHTSHOULDER` (0x400), `DPAD_UP` (0x800), `DPAD_DOWN` (0x1000), `DPAD_LEFT` (0x2000), `DPAD_RIGHT` (0x4000), `MISC1` (0x8000), `PADDLE1` to `PADDLE4` (0x10000 to 0x80000) and `TOUCHPAD` (0x100000);
- four wiki-only aliases, `GAME_CONTROL_BUTTON_SOUTH` (0x1), `EAST` (0x2), `WEST` (0x4) and `NORTH` (0x8);
- `PERMISSION_GAME_CONTROL` (0x100000, wiki only). No Halcyon permission uses that bit.

### What Second Life does

**Documented** (the Second Life wiki's pages `game_control`, `PERMISSION_GAME_CONTROL`, `GAME_CONTROL_BUTTON_SOUTH` and "LSL Game Control Beta", read 2026-12-08):

- The event fires "when compatible viewer sends fresh **GameControlData** message". `id` is the avatar, `button_levels` the bits of the buttons held, and `axes` "always 6" floats in [-1, 1], which "may gain new axes over time".
- It needs `PERMISSION_GAME_CONTROL` granted by the controlling avatar, "automatically granted if the script is attached or sat upon". Any other object may ask for it, "think remote controlled vehicles". `llTakeControls` is not involved.
- Server release v2026.05 renamed the UDP message to `GameControlData` and added the permission. Test viewers older than 0.7.11 are "incompatible with the server".
- "If enabled at the client: avatar movements may be translated into GameControl input." Keyboard movement then arrives as controller data.
- A mode change alone fires the event. The same release added `llGetGameControlMode`, `llGetGameControlModeAxes` and `llGetGameControlModeButtons`, which read the viewer's mode and its mode-dependent "semantic" axes and buttons as of the queued event. They are **not in this batch**: the inventory's keyword file and the wiki's indexes did not list them, and the wiki gives no values for their semantic button names (question 4).
- No page gives a rate, a throttle or a bug.

### Which target viewers send it

Read 2026-12-08 from the viewers' source on GitHub (`secondlife/viewer` and `FirestormViewer/phoenix-firestorm`) and from LibreMetaverse's message template:

| Viewer | Sends controller data? | Where |
| --- | --- | --- |
| **Linden viewer 26.5 and 26.5.1** (release 26.5 merged to `main` on 2026-11-16, `946d2e134c`; its release builds carry it from 2026-10-20, `923f645a`) | **Yes**: `GameControlData`, High 33, UDP, `NotTrusted Zerocoded`, only to a region whose `SimulatorFeatures` has `GameControlEnabled` true | `scripts/messages/message_template.msg` line 9503 (the message); `indra/newview/llappviewer.cpp` line 1368 (`sendGameControlData`) and line 5480 (the `gameControlEnabled()` gate); `indra/newview/llviewerregion.cpp` line 3776; `indra/newview/llscriptruntimeperms.h` line 62 (bit 20, `UseGameControlInputs`, shown as "Use gamepad inputs.") |
| **Firestorm 7.2.5.81788** (the latest release; the owner's daily viewer) | **No.** The template lists the old `GameControlInput` (High 32), but nothing sends it: there is no game-control code. Its permission table has 19 entries and lacks bit 20 | the release tag's `scripts/messages/message_template.msg` line 9276 |
| **Firestorm 7.3.0 beta** (`Firestorm_Beta_7.3.0.82931`) | **No** (it predates the merge) | |
| **Firestorm `master`** (`e5a7184ae2`, 2026-11-23; merged Linden release 26.5 on 2026-10-17, `f7921ebc9f`) | **Yes**, the Linden code unchanged, with no OpenSim condition: the next Firestorm release sends it | `message_template.msg` line 9508; `llappviewer.cpp` lines 1631 and 6424; `llviewerregion.cpp` line 4061; `llscriptruntimeperms.h` line 67 |
| **LibreMetaverse 3.5.0** (and `master`), the test client | **No.** Its template knows only `GameControlInput` (High 32) and nothing sends that | `data/message_template.msg` line 9276 |

So **a target viewer sends it today**: the Linden viewer. Stock Firestorm will from its next release. The details that matter (Linden `llgamecontrol.cpp` lines 541 to 600):

- Every message carries the **whole** state: up to six canonical axes (S16), one 32-bit button mask, the viewer's `ActionMode` (U8: 0 avatar, 1 mouselook, 2 flycam, 3 captive, 4 cursor), the mode's semantic axes and buttons, and `Packet`, a U8 sequence number "used to ignore late arrivals". Trailing zero axes and zero masks are left out, and "the server will zero unpacked Values".
- It is sent at once on a change, at most once per 1/45 s, then **resent for ever** with a period that starts at 100 ms and grows four times each time. Each resend has a new `Packet` number.
- It is sent **whether or not a controller is plugged in** (`SendDataToServer` defaults to true), with keyboard movement folded in.
- The deprecated `GameControlInput` (High 32) is no longer sent by any viewer.

### What Halcyon has

- The client stack decodes UDP with LibreMetaverse 3.5.0 (`Packet.BuildPacket` in `LLUDPServer`). High 33 is unknown to it, so today such a packet would be logged as "Malformed data" with a hex dump. No region advertises `GameControlEnabled`, so no viewer sends one.
- `ISimulatorFeaturesModule.AddFeature` lets a module add a feature.
- Implicit permissions (`GetImplicitPermissions` in `LSLSystemAPI.cs`): a list for the wearer of an attachment and a list for an avatar seated on the object. A request for only implicit bits is granted without a dialog.
- A new event is a row appended to Phlox's event table, with no `ScriptEvents` bit, as `linkset_data` was. The scheduler drops an event for which the state has no handler. `RuntimeState.IsEventQueued` exists. The queue holds 64 events.

## Decision

1. **The set**: the 32 constants and the event above, each with Second Life's value. No `hal` name is needed: every name is Second Life's.
2. **Transport: UDP, because the viewer offers nothing else.** The target viewers send controller data only as the UDP message `GameControlData` (High 33). There is no capability form to prefer. HTTP is not an option here.
   - The region **advertises `GameControlEnabled: true`** in `SimulatorFeatures` through `AddFeature`, from the new module of point 8 (question 1).
   - The client stack **decodes High 33 itself**, ahead of `Packet.BuildPacket`, because LibreMetaverse does not know it: zero-decoding, the `AgentData` block and the four variable blocks. Any read past the end, or a block count the length cannot hold, drops the packet without logging its bytes. When LibreMetaverse gains the message, its class replaces the decoder (question 5).
   - The packet is accepted only on a root agent's circuit, with `AgentID` and `SessionID` matching the circuit (as `AgentUpdate` is checked). Anything else is dropped.
   - **`GameControlInput` (High 32) is ignored**. No target viewer sends it and Second Life's server no longer accepts it (the wiki: older test viewers are "incompatible").
3. **Input: forgiving, read as the viewer means it, never corrected.**
   - **Axes**: the first six values are kept and the rest ignored. Missing ones are 0. Each is `value / 32767`, clamped to [-1, 1], so -32768 is -1. The sign is the viewer's: Halcyon flips nothing.
   - **Buttons**: the first `Buttons` block's 32 bits, all of them, including bits 21 to 31 that have no LSL name. No block is 0. Further blocks are ignored. There is **no cap on how many buttons are held**: the wiki's "at most 16" is a limit of Second Life, not of the data.
   - **Mode and semantic data**: `ActionMode`, `ModeAxes` (as many as sent, up to 16) and the first `ModeButtons` mask are kept as sent, unknown modes included. They are not shown to scripts in this batch (question 4), but they count for point 5 and are kept with each queued event.
   - **Late arrivals**: a message whose `Packet` is not 1 to 127 ahead of the last accepted one (mod 256) is dropped, unless no message was accepted from that agent for one second. That keeps a burst of loss from locking the agent out.
4. **Who gets the event: every script in the region that holds `PERMISSION_GAME_CONTROL` granted by that avatar**, in a state with a `game_control` handler. The region is the avatar's own region, because the viewer sends only there. Order between scripts is not defined.
   - **The permission** is asked with `llRequestPermissions`. It is **implicit**, granted without a dialog, for the **wearer** of an attachment (a HUD too) and for an avatar **seated** on the object: it joins both implicit lists. Otherwise the viewer asks with its own line, "Use gamepad inputs." (bit 20), and **any avatar** may grant it. That is the remote-control case, the same as `PERMISSION_TRIGGER_ANIMATION` (question 3).
   - It is held, kept and lost as every runtime permission is. It needs no change to how permissions are stored (`PermsMask` is an `int`).
   - Firestorm 7.2.5 does not know bit 20: a request for it alone shows no dialog there (scripting/0006, Context). That viewer sends no controller data anyway.
   - A bot has no viewer, so it sends nothing and no script gets an event from it.
5. **When the event fires, and how often: on change, latest wins.**
   - An event is posted when a message differs from the last state accepted for that avatar in anything: buttons, axes, mode or semantic data. A resend that changes nothing posts nothing (question 2). The first message after the avatar arrives always counts as a change.
   - **One pending event per script and avatar**: if a script already has an unrun `game_control` from that avatar in its queue, the newer state replaces that event's arguments rather than queueing another. A script that is slow, or a viewer that sends at 45 Hz, can never fill the 64-event queue, and the script always gets the newest state.
   - There is no message rate limit beyond the UDP server's own. Decoding is a few dozen bytes, and the event coalescing bounds the scripts' cost.
6. **Output: strict.** `id` is the avatar's key. `button_levels` is the 32-bit mask as an LSL integer, so bit 31 is negative. `axes` is **always exactly six floats** in [-1, 1], in the order of the `GAME_CONTROL_AXIS_*` indexes.
7. **Nothing crosses regions.** The controller state is the region's, kept per root agent in the module of point 8 and dropped when the agent leaves or becomes a child agent.
   - A script that crosses with its object keeps its own variables, and its permission travels as today.
   - The region entered starts with no state, and its first message from the viewer fires an event. The viewer does not resend on a crossing: with unchanged input that first message can come only at the next resend, while the script goes on with the values it last received.
   - A teleport is the same. There is no new wire field, no `AgentPutMessage` member and nothing stored.
8. **The build touches the client stack, the region framework, a new module and the script engine. It does not touch `ScenePresence` or `SceneView`.**
   - **The client stack**: the decoder of point 2, and a new `IClientAPI` event that carries the decoded message, raised by `LLClientView`. `SilentClient` and the test clients get the empty event.
   - **A new region module**: it adds the feature, subscribes to the event through `OnNewClient`, and keeps each root agent's state and sequence number (cleared on `OnClientClosed` and `OnMakeChildAgent`). It also keeps a registry from avatar to script items holding the permission, filled when a grant includes the bit and when a script starts with the bit already held, and checked when an event is sent (the item still in the region, still granted by that avatar). It posts through `IScriptModule`.
   - **The script engine**: the event row, the constants, the two implicit lists, and a "replace the queued event's arguments" entry for point 5.
9. **Mixed versions (ADR 0047)**: this fits a minor. It adds no column, no stored format and no wire member between processes. The only new wire is a viewer message that only a 10.1 region asks for.
   - **On a 10.0.x region**: it does not advertise `GameControlEnabled`, so no viewer sends controller data there and no event fires. A script that uses `game_control` or any of the 32 names does not compile there.
   - **The permission**: a script holding `PERMISSION_GAME_CONTROL` keeps the bit in its item's `PermsMask` through a 10.0.x region, which does nothing with it.
   - **Crossing**: an avatar that crosses from a 10.1 region to a 10.0.x one stops sending, because the viewer reads each region's features. Back on 10.1 it starts again.
   - The release notes list this under "While regions of the previous minor still run".
10. **Testing.** Unit tests feed the decoder raw High 33 bytes: zero-coded and not, missing and extra values and blocks, truncated packets, sequence wrap and the one-second reset. An engine test checks the event's recipients, the implicit grants and the coalescing. LibreMetaverse cannot send the message, so the integration test writes the bytes itself on a logged-in client's circuit. The viewer check uses the **Linden viewer 26.5.1**. Keyboard movement produces controller data, so no gamepad is needed. The owner's Firestorm 7.2.5 cannot be used for this check (question 6).

## Consequences

- Second Life's game-controller event works with the Linden viewer now, and with stock Firestorm from its next release, with no change to either.
- Every Linden 26.5 viewer on a 10.1 region sends a small UDP message on each input change, and keyboard users do too. The cost is a few dozen bytes per change with a geometric backoff, and no script work unless a script holds the permission.
- Scripts receive keyboard movement as controller data when the viewer folds it in. That is the viewer's behaviour, passed through unchanged.
- The decoder is Halcyon's own until LibreMetaverse has the message. It is about a hundred lines, with tests.
- The three mode functions can be added later without changing the decoder or the state, because the module already keeps the mode and semantic data with each queued event.

## Alternatives considered and not taken

- **Delay the names because the owner's daily viewer cannot send it**: the Linden viewer is a target and sends it today, and Firestorm's `master` already does.
- **Wait for LibreMetaverse to add the message**: its `master` does not have it, and the owner does not maintain it. A short decoder of Halcyon's own, with tests, costs less than the wait.
- **Fire on every message, resends included**: the viewer's resend for ever would then wake a script every few seconds, and then every few minutes, with nothing new. Second Life's "fresh" is read as "changed".
- **Queue every event**: at 45 Hz a busy script loses later events of every kind once its queue fills. Latest-wins loses only stale controller states.
- **Carry the last state in the crossing (`AgentPutMessage`)**: it would let the region entered fire at once. But the script already has the values, the viewer resends, and an optional member is wire surface for little gain.
- **An operator switch for the feature**: ADR 0047 point 4 does not need one, and its cost is small (question 1).

## Questions for the owner

1. **Advertise `GameControlEnabled` on every 10.1 region, with no operator setting?** Recommended: yes. The data costs little, it is used only by scripts the avatar allowed, and a setting would be one more thing to keep true.
2. **Fire only when something changed (mode included), never on an identical resend?** Recommended: yes. Second Life documents "fresh" data and the mode change, not a timer, and the viewer's resends would otherwise be noise.
3. **Implicit for the wearer and the seated avatar, and any other avatar by the viewer's dialog?** Recommended: yes, as Second Life documents it. The remote-control case needs the dialog, and the viewer's own line says what is granted.
4. **The three mode functions (`llGetGameControlMode`, `llGetGameControlModeAxes`, `llGetGameControlModeButtons`) and their constants: outside this batch, and added to the inventory as Planned names later?** Recommended: yes. They are not in the inventory, and the wiki gives no values for the semantic button names. This design keeps the data they read, so adding them later changes no format.
5. **Decode High 33 in Halcyon now, and switch to LibreMetaverse's class if it gains one?** Recommended: yes. Offering the message to LibreMetaverse upstream is the owner's call, and the build does not depend on it.
6. **Prove the build with the Linden viewer 26.5.1 (keyboard movement is enough), since the owner's Firestorm 7.2.5 sends nothing?** Recommended: yes. Firestorm is rechecked when its next release ships.
