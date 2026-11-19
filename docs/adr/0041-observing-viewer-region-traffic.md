# 0041. Comparing a real viewer's traffic on Second Life and on Halcyon: capture at the viewer, reduce to a secret-free signature, compare by scenario

- Status: Proposed (written 2026-11-18; **revised 2026-11-19 after the owner corrected its aim**, see below; the owner has not decided)
- Date: 2026-11-18, revised 2026-11-19
- Decided by: pending the owner
- Relates to: 0022 (the viewers the project supports, and the viewer source as the protocol reference), 0030 (the proxy tier that puts capability traffic behind TLS), 0037 and 0038 (only for option R, deferred)

## The revision

The first draft of this record (2026-11-18) took the owner's words *"maybe it'd be useful to have a way to monitor traffic between a real grid and a real viewer to check network behavior and more"* as a request to look inside Halcyon, and proposed as its first stage a per-agent trace in the region, behind the admin API. On 2026-11-19 the owner corrected it:

> *The intent was the ability to capture network traffic timing and signatures from running a real viewer through specific tests on both SL and Halcyon so that they can be compared, code can be checked, and oddities in user experience or implementation foibles can be analyzed, researched, and potentially considered for correction.*

A trace in the region cannot run on Second Life, so it cannot compare anything. This revision puts the capture at the viewer, which is the only place both grids share. It adds a repeatable scenario kit and a tool that reduces a capture to a form that can be compared and kept. The region-side trace is now option R, deferred. The viewer readings of Backgrounds B and C are kept from the first draft. They were re-verified against Firestorm 7.2.5 and master 26.4.0 on 2026-11-18.

## Context

Halcyon's rule where it and Second Life differ is to lean towards Second Life, unless Halcyon's way is better engineered and cleaner and more obvious. The Second Life check harness (function, scenario and procedure checks, run by the owner in Second Life, levels *Measured*, *Documented* and *Recalled*) covers what a **script** can see. It lists the wire protocol as out of reach: "scripts cannot see it", so a wire claim has been *Documented* from the viewer source at best. The viewer source says what a viewer **accepts**. It does not say what Second Life **sends**: which messages, in what order, how often, with which fields set, or how a login, a walk into a wall, a sit or a teleport looks on the wire.

The owner wants the wire to be *Measured* too, for three uses:

1. **Compare.** Run the same viewer through the same test on Second Life and on Halcyon, then put the two traffic signatures side by side: message sequence, counts and rates, timing, and which fields are set and how.
2. **Check code.** A difference points at the Halcyon code that produced it, which is then read against what Second Life evidently does.
3. **Analyse oddities.** Rubberbanding against walls and jerking on ramps (seen on the seed world on 2026-11-18) and the eye-position oddness that turned out to be the viewer's own (the same in Second Life). Is it the region's packets, the viewer's prediction, or the network? A comparison with Second Life answers whether Halcyon is the odd one out. A difference is researched and possibly corrected, and the decision goes in an ADR under the rule above.

What a useful comparison needs:

- **The same viewer** (the owner's Firestorm, the same release and settings) on both grids.
- **The capture at the viewer's machine.** It is the only point common to both grids, and the arrival time there is what the person in front of the screen experiences.
- **The same test**: a named scenario, a written procedure and the same course of objects (a wall, a ramp, a seat), so a difference is the grid's and not the test's.
- **Alignment within a run** by markers the owner sends in-band, because a human runs the procedure and no two runs take the same time.
- **Repetition**: several runs per grid, compared as ranges and distributions. A Second Life region's load varies and the network path to it adds latency that a local Halcyon grid does not have.
- **A reduced form that holds no secret**, so it can be kept, compared later, cited as *Measured* and handed to a session. The raw capture holds live credentials and never leaves the owner's machine.
- **HTTP as well as UDP** eventually. Capabilities and the event queue carry much of login, teleport and region crossing, and on Second Life they are TLS.

## Background A: what exists today (Documented, read 2026-11-18)

| Facility | Where | Bearing on a comparison |
| --- | --- | --- |
| Packet decoding | `LibreMetaverse.Protocol` 3.3.0, `Packet.BuildPacket(bytes, ref end, zeroBuffer)`; the region already decodes with it | Every LLUDP message class, both directions, with zero-coding. A reducer needs **no template file**. Do not vendor `message_template.msg` (its licence is unverified) |
| Headless viewer harness | `tests/Halcyon.ViewerTests` (`ViewerSession`, `EventQueueTap`, `RoundRobinProxy`) | A LibreMetaverse client that can drive movement (`Self.Movement`) and register for any packet or event-queue message. No capture and no timing record. A scripted client is option F |
| `debug packet <level>` | `src/Halcyon/HalcyonSimulator.cs`, `LLClientView.DebugPacket` | Prints every agent's packets to the process's standard output, outside log redaction, unbounded, with the circuit code and at level 2 up the fields. It logs at `OutPacket`, before throttling, so it is not what reached the wire. **A hazard on its own account**, unrelated to the comparison (question 9) |
| `[Statistics.Binary]` | `LLUDPServer` (`LogPacketHeader`) | Writes circuit codes to files, has no reader and a known setting bug. Same as above (question 9) |
| Second Life check harness | Outside the repository, with the owner's run register | The results register and the *Measured* level this work reports into |
| Proxy logs | `deploy/compose/config/proxy/Caddyfile` | Deletes request paths and headers by design; nothing about a viewer's traffic can be learned there |

## Background B: what the viewer does with the region's packets (Documented for Firestorm 7.2.5; unchanged on master 26.4.0 unless marked)

This says which fields of the wire matter to what a person sees, and therefore what the signature keeps.

**The source read.** *Documented for Firestorm 7.2.5* (the release the owner runs, tag `Firestorm_Release_7.2.5.81788`), read on 2026-11-18, and compared with Firestorm master (version 26.4.0, newest commit 2026-11-18); LGPL, read only, nothing copied. Earlier drafts of this record read 4.4.0 (January 2013) and 6.3.10 (May 2020); where the newer source differs from them it is said below. The viewers the project targets (ADR 0022) are 6 and 7. **Every rule and function name here is Documented for 7.2.5 and is unchanged on master unless it is marked.** The interpolation code has not moved: it is still `LLViewerObject::processUpdateMessage` and `interpolateLinearMotion` in `newview/llviewerobject.cpp`, and a diff of that file between 7.2.5 and master touches none of it. Paths are under `indra/`.

**How a position reaches the viewer.** `process_terse_object_update_improved` (`newview/llviewermessage.cpp`) calls `LLViewerObjectList::processObjectUpdate` (`newview/llviewerobjectlist.cpp`), which reads each block's `Data` (the compressed form Halcyon sends: `LLClientView.CreateAvatarImprovedBlock`) and calls `LLViewerObject::processUpdateMessage` (`newview/llviewerobject.cpp`, the compressed branch, case `OUT_TERSE_IMPROVED`). The compressed terse form is: local id, state, an "agent" flag, **for an avatar whose flag is set** a 4-float collision plane, the **position as three 32-bit floats**, then velocity (16-bit, range plus or minus 128 m/s), acceleration (16-bit, plus or minus 64), rotation (four 16-bit) and angular velocity (16-bit, plus or minus 64). Halcyon's block matches this layout. (The other, uncompressed terse form, of 16-bit positions, is a different branch of the same function and is not what Halcyon sends.)

**The rules (all in `LLViewerObject` unless noted):**

1. **An update is applied at once, with no smoothing.** `processUpdateMessage` sets `test_pos_parent = getPosition()` (the viewer's current, predicted position) before decoding, then calls `setPositionParent(new_pos_parent)`. `setPositionRegion` ignores its `damped` argument for a root object. There is **no snap threshold, no blend time and no rejection by distance**: the difference between the prediction and the arriving position is the visible correction.
2. **The one place the viewer measures a correction** is in the same function: for the viewer's own avatar, a jump of more than 0.5 m is recorded as `LLStatViewer::AGENT_POSITION_SNAP` ("agentpositionsnap", `newview/llviewerstats.cpp`; in 4.4.0 it was `LLViewerStats::mAgentPositionSnaps`). `LLViewerStats::addToMessage` puts its sum in the report that `send_viewer_stats` posts to the **`ViewerStats` capability every 300 s** and writes its mean, deviation and count to the viewer log, **but only when the region offers the `ViewerStats` capability** (without it the viewer logs "Could not get ViewerStats capability" and returns). Halcyon does not offer it, so **on Halcyon the viewer neither sends nor logs the statistic**, while on Second Life (which offers it: *Recalled*, to be seen in a capture) the viewer log carries it: a cheap side-by-side number. The 4.4.0 rule that the first two updates after a teleport are ignored is **not in 7.2.5**.
3. **A stale update is dropped.** `mLatestRecvPacketID` (the packet's sequence number, `getCurrentRecvPacketID`) is compared with the packet's; an update from an older packet within 65536 is skipped. An avatar's terse update is sent **unreliable** by Halcyon (`terse.Header.Reliable = false`), so a lost packet is simply never seen, and the next one is applied on top of a longer extrapolation. *Master only, not in 7.2.5:* the viewer's message system now sorts incoming packets into two queues (`LLMessageSystem::bufferInboundPacket`, `isHighPriorityMessage`, `message.cpp`; added by "Drop fewer packets on UDP packet flood", 2026-05-27). Every message that is **not** high-frequency (one-byte message number) is served first; the high-frequency ones, which include the terse updates and avatar animations, wait in the other queue, so on a loaded viewer built from master a terse update can be handled later than a message that arrived after it. The packet-id check (`checkPacketInID`) runs on arrival, before the sort.
4. **Between updates the viewer extrapolates.** `LLViewerObject::idleUpdate` calls `interpolateLinearMotion` every frame unless the object is static, selected or `VelocityInterpolate` is off (default on). The step is `pos += (vel + 0.5 * (dt - 1/45) * acc) * dt; vel += acc * dt`, with `dt = timeDilation * frame time` (`PHYSICS_TIMESTEP` is 1/45 s). An avatar is held above the land height plus half its height; a position past a region edge with no visible neighbour is clipped and the motion stopped (Firestorm adds a region-crossing extrapolation of its own, `RegionCrossExtrapolate`, `newview/fsregioncross.cpp`, and the setting `FSExperimentalRegionCrossingMovementFix`). A comment states the assumption the region must keep: **the region does not send an update while an object continues along the path the velocity and acceleration predict**, so the viewer's prediction is the truth until the region says otherwise.
5. **Phase-out of a silent circuit.** If no update has arrived for longer than the phase-out time **and** the circuit is dead, blocked or silent for that long (`LLCircuitData::isAlive`, `isBlocked`, `getLastPacketInTime`), the prediction is scaled down and then stopped. `LLViewerObjectList::update` feeds `InterpolationTime` (3.0) to `setPhaseOutUpdateInterpolationTime` and `InterpolationPhaseOut` (1.0) to `setMaxUpdateInterpolationTime`, in swapped order, **still so in 7.2.5 and on master**; the effective values are therefore: the check starts three seconds after the last update, and the stop time (1 s) is already past, so with the defaults the prediction **goes to zero in one step at three seconds** on a quiet circuit instead of tapering. A live region's circuit is never quiet.
6. **Ping interpolation** (`PingInterpolate`, default off in `app_settings/settings.xml`; the static's initial value in the code is on but `LLViewerObjectList::update` overwrites it from the setting every frame): on arrival, `new_pos += vel * 0.5 * dilation * (ping + frame time)`, using `LLCircuitData::getPingDelay`.
7. **Avatars add three local things.** `LLVOAvatar::idleUpdate` calls `LLViewerObject::idleUpdate` (the same extrapolation) for the viewer's own avatar and for others; `LLVOAvatar::updateRootPositionAndRotation` (called from `updateCharacter`) puts the avatar's root at the object's render position and, for the viewer's own avatar, copies that position into `gAgent` (`setPositionAgent(getRenderPosition())`), so **the camera follows the extrapolated position**; the walking pace is smoothed from the **horizontal** velocity (`mSpeed` from the velocity with its vertical part zeroed, `mSpeedAccum`, 0.95 and 0.05). The own avatar's **facing** is taken from the camera's at-axis (`LLVOAvatar::updateOrientation`), not from the region. The viewer does **not** simulate its own avatar's physics: `LLAgent::propagate` turns it by the yaw and pitch keys and moves nothing; its position is the region's, extrapolated.
8. **Animations are the region's.** `process_avatar_animation` (`llviewermessage.cpp`, handler of `AvatarAnimation`) and `LLVOAvatar::processAnimationStateChanges` start and stop what the region lists, with the sequence ids it gives. A stand/walk/fall flicker is a region message pattern, not a viewer guess.
9. **What the viewer sends.** `send_agent_update` (`llviewermessage.cpp`), called once a frame from the main loop (`llappviewer.cpp`): body and head rotation, state, flags, control flags, camera position and axes, and the draw distance. **Not a position.** The region never learns where the viewer thinks the avatar is. **The rate changed after 6.3.10:** there is no fixed `AGENT_UPDATES_PER_SECOND` of 10 any more (it was still in 7.1.9; it is gone in 7.1.13). A send happens at once when the control flags change, and otherwise when the camera position (0.01 m), the camera direction or the body or head rotation has moved past a threshold, at most **125 a second** and at least **one a second** (a keep-alive).

**What this means for a comparison.** Because the viewer applies each update at once and extrapolates in between, the quantities a person sees are all on the wire and readable from a capture at the viewer: the gap between the own avatar's terse updates, the velocity and acceleration each one carries, and how far each update lands from where rule 4 would have taken the avatar from the previous one (the **extrapolation error**, the visible correction, counted above 0.1 m and above the viewer's own 0.5 m snap threshold), together with the time dilation in the same packet and the `AvatarAnimation` sequence. At a wall the viewer walks into the wall along the last velocity and the region pulls it back. Whether Second Life does that less, by sending updates more often, by zeroing the velocity sooner, or by a different collision response, is exactly what the side-by-side shows.

## Background C: what the viewer offers (Documented for Firestorm 7.2.5; unchanged on master 26.4.0 unless marked)

Read in `Firestorm_Release_7.2.5.81788` and compared with master. Menu names are the English `skins/default/xui/en/menu_viewer.xml`; the menu is called "Developer" on screen (name `Develop`).

| Facility | Status | What it shows |
| --- | --- | --- |
| **Developer menu** | Documented for 7.2.5 (`menu_viewer.xml`, menu `Develop`, `visible="false"`; `show_debug_menus` in `llviewermenu.cpp`) | Hidden until switched on: **World > Show More > Advanced Menu** (setting `UseDebugMenus`) shows the Advanced menu; **Advanced > Show Developer Menu** (Ctrl+Alt+Q, setting `QAMode`) shows Developer. Both settings are in the Debug Settings floater (Ctrl+Alt+Shift+S) |
| **Developer > Network > Enable Message Log / Disable Message Log** | Documented for 7.2.5 (`menu_viewer.xml`; `llviewermenu.cpp` `LLAdvancedEnableMessageLog`, `handle_viewer_enable_message_log`; `llmessage/message.cpp` `LLMessageSystem::startLogging`, `logValidMsg`, the send path); the debug setting `LogMessages` (settings.xml, off; `llstartup.cpp` starts it at login when on) | One text line per packet **into the viewer's log file** (`LL_INFOS("Messaging")`): direction, host, size, compressed size, **packet id**, message name, `reliable`, `resent`, `acks`; outgoing lines list the acknowledgements appended. **Names, sizes, sequence and flags: no payload.** No filter, no rate limit. **Its only time is the log line's, to the second** (`LLError::utcTime`, `llcommon/llerror.cpp`, format `%Y-%m-%dT%H:%M:%SZ`; Documented for master 26.4.0), so it gives order but not timing: a cross-check of a capture's reading (option M), not a substitute for one. On master the receive line is the same (`logValidMsg` gained a flag that skips the packet-id check when the arrival path already did it) |
| `LLMessageSystem::summarizeLogs` | Documented for 7.2.5 (`message.cpp`; called by `end_messaging_system(print_summary)` at shutdown, `llappviewer.cpp`) | Totals into the **ordinary log** at shutdown: packets, reliable and compressed shares, average size, dropped and resent counts |
| **Network port** (`ConnectionPort`, default 13000; `ConnectionPortEnabled`, default off; Preferences > Network) | Documented for master 26.4.0 (`app_settings/settings.xml`) | With it on, the viewer's UDP socket has a fixed local port for every region on every grid, so **one capture filter (`udp port 13000`) selects the viewer's circuits on Second Life and on Halcyon alike** and nothing else on the machine |
| **Developer > Network > Velocity Interpolate Objects** (`VelocityInterpolate`, default on), **Ping Interpolate Object Positions** (`PingInterpolate`, default off) | Documented for 7.2.5 (`menu_viewer.xml`, `settings.xml`, `LLViewerObjectList::update`) | Switch rules 4 and 6 above. **Turning `VelocityInterpolate` off while rubberbanding is the cheapest experiment there is**: if a wall bounce looks the same without extrapolation the viewer's prediction is not its cause. Side effect: the setting's handler (`handleVelocityInterpolate`, `llviewercontrol.cpp`) also sends the region a reliable `VelocityInterpolateOn` or `VelocityInterpolateOff`, which Halcyon has no handler for (it logs an unhandled packet) |
| **Developer > Network > Drop a Packet** (Ctrl+Alt+L) | Documented for 7.2.5 (`llviewermenu.cpp` `LLAdvancedDropPacket`) | Drops one incoming packet: what a lost terse update looks like, on either grid, with no relay |
| **Developer > Show Info > Show Updates to Objects** (Ctrl+Alt+Shift+U, `ShowObjectUpdates`) | Documented for 7.2.5 (`llviewerobject.cpp`, `gShowObjectUpdates`) | A blip at an object when an update arrives: blue for a terse update, red for a full one. Visual only, but it shows the update cadence on both grids at a glance |
| **Developer > World > Record Stats to File** (`LLViewerStatsRecorder`) | Documented for 7.2.5 (settings `StatsReportFileInterval`, `StatsReportMaxDuration`) | A CSV of per-interval **counts** (full and terse updates, cache hits and misses, texture fetches, mesh loads, kills). A cheap cross-check of a capture's counts |
| **Statistics bar** (Ctrl+Shift+1) | Documented for 7.2.5 (`floater_stats.xml`) | Instantaneous numbers, the sim's own (`SimStats`) beside the viewer's (`packet_loss`, `ping`); no history |
| Viewer-side scripting | **Not found** on master 26.4.0: no scripting manager in `newview` (the tree carries the Luau licence text, `newview/luau.txt`, but no code that runs viewer scripts was found) | A scenario cannot be automated inside Firestorm; it is a written procedure the owner follows, aligned by markers |
| A Message Log floater, a Message Builder window | **Documented for 7.2.5 and master: Firestorm does not have them** | The text log above is the viewer's only per-message record |

## Background D: what a capture at the viewer can and cannot do

- **LLUDP is UDP and unencrypted, on both grids.** Firestorm speaks the same message system to Second Life and to Halcyon (`llmessage`, no encryption layer: Documented for 7.2.5). A capture on the viewer's machine (tcpdump or dumpcap with the filter above) sees every packet of every circuit in both directions, with microsecond arrival times. The header (flags, 4-byte big-endian sequence, extra-header length, then the message number in 1, 2 or 4 bytes) and the body are readable; **zero-coded** bodies are expanded by `Packet.BuildPacket`; **appended acknowledgements** sit after the body (four bytes each and a count byte) and are stripped before decoding.
- **Almost every viewer-to-region message carries the agent id and the session id in its first block, in the clear**, and `UseCircuitCode` carries the circuit code. A raw capture is therefore a **live credential** for as long as the session lasts, on Second Life as on Halcyon: with it, someone can act as the owner's avatar. It is handled like a password.
- **Capabilities and the event queue are HTTP.** On Second Life they are HTTPS (*Recalled*; stage 0 confirms it from a capture), and on a Halcyon grid behind the proxy tier (ADR 0030) they are HTTPS too. A capture sees addresses, sizes and times only. Two ways to see inside: a **TLS key log** (the `SSLKEYLOGFILE` convention: whether the viewer's libcurl honours it is **unverified**; the library is a prebuilt package, not in the viewer tree, so it is tried, not read), or a **viewer-side record** of each capability request by name (option E). On a plain-HTTP Halcyon grid the capture sees everything, including capability URLs, which are bearer secrets.
- **Latency differs by design.** Second Life is across the internet (tens to a couple of hundred milliseconds of round trip: *Recalled*); a local Halcyon grid is on the loopback or the LAN. A comparison of cadence (the gaps between a region's sends) is fair, but a comparison of how a correction **feels** is not, unless latency is matched: Linux `tc netem` on the Halcyon side adds delay and jitter with no relay (option N).
- **What a capture cannot see:** what the region meant to send but did not (a throttled or coalesced update), what the viewer did with a packet, the region's frame and time dilation except as the region reports it in its packets.
- **A Wireshark dissector for the Second Life protocol:** whether one exists and how good it is is **unverified**; this design does not rely on one.

## Security and privacy

The captures are of **the owner's own sessions, on the owner's own machine**, so the first draft's machinery for tracing a resident (an audited admin route, a notice to the traced person) is not needed for the comparison. Three things still need care: the raw capture is a credential; on Second Life **other people** are in it (nearby avatars' positions, names in name replies, chat, IMs); and anything handed to a session or kept beside the checks must be free of both.

1. **The raw capture never leaves the owner's machine.** The capture helper writes it to a directory the owner names, refuses a path inside a git work tree, creates files mode 0600, and the guide says to delete the capture once it is reduced. It never goes into the repository, an issue, a brief or a session.
2. **The signature is secret-free by construction**, from a **closed schema**:
   - per packet: the time since the capture start, the direction, the circuit (numbered in order of appearance, never an address or port), the sequence number, the flags (reliable, resent, zero-coded, appended-ack count), the size on the wire and the message name;
   - per message, a **shape**: block counts and, for each field, whether it is set.
   - **Every UUID is replaced by an alias**: a role for the ones whose role is known (`self`, `session`, `secure-session`, `region-1`) and an ordinal for the rest, in order of first appearance. The structure is kept ("the same id as in that earlier message") and the value is not. The exception is an **allowlist of public constants** that must be compared as values: the null id, the viewer's built-in animation ids and the default texture ids.
   - **Variable-length fields (text, binary) become their length**, except an allowlist: capability and feature **names**, and the owner's marker lines.
   - **Numeric fields are kept**, except a denylist: the circuit code, and every address and port field (`IP`, `Port`, `SimIP`, `SimPort` and the like).
   - **Values are kept only for the owner's own avatar.** Another avatar's or object's update block becomes its kind, its flags and a count, never a position, a name or an id beyond its alias.
3. **The reducer is the only path out**, and a **canary test** proves the rule. It builds a synthetic capture of every message class LibreMetaverse knows, filled with known session ids, secure session ids, circuit codes, addresses, a capability path, a chat line, an IM, a name and another avatar's position. It then asserts that none of them appears in the signature or the report in any encoding (text, any UUID form, raw bytes).
4. **Second Life is only observed.** A capture is passive and the viewer sends nothing a normal session would not. Nothing in this design relays, delays, drops or injects traffic to or from Second Life; fault injection (option B) and latency shaping (option N) are for Halcyon only. Whether Linden Lab's terms say anything about capturing one's own client traffic was **not checked**; it is the owner's call (question 7). A scripted client on Second Life (option F there) is a separate decision.
5. **What is kept.** A signature and a comparison report hold the owner's own movement and timing and no one else's data; they are kept with the Second Life check results, outside the repository, unless the owner decides otherwise (question 6). A fixture for a test is synthetic.

## Options

**C. Capture at the viewer, reduce and compare (the core).** Three parts.

- A **capture helper** (a `mise` task around tcpdump or dumpcap on the owner's machine). It takes the scenario, the grid and the run number, and writes `<scenario>-<grid>-<run>-<time>.pcapng` with the filter `udp port <ConnectionPort>`, applying the rules of point 1 above.
- A **reducer**: a small tool in `tools/` with no new dependency. It reads classic pcap and pcapng (Ethernet, Linux cooked v1 and v2, loopback and raw-IP link types; IPv4 and IPv6 UDP; fragments counted and skipped), decodes with `Packet.BuildPacket` and writes the signature of point 2. The capture formats are small enough to read here, so no pcap library is taken unless the reducer's stage 0 finds a maintained one that is clearly better; release dates and archive status are checked as usual.
- A **comparer**. It takes signatures of one scenario from two grids, each with one or more runs, and writes a Markdown report and the same content as JSON. Per phase (marker to marker) it gives:
  - **per message name and direction:** count, rate, bytes and mean size, as a range over the runs; the names present on one side only;
  - **sequence:** for the login and teleport phases, the order of first occurrence of each message, aligned as a diff, with the time from the phase start;
  - **the own avatar's motion:** the interval between terse updates (mean, p50, p95, longest), the velocity and acceleration carried, the extrapolation error of Background B rule 4 with the time dilation from the packet (counts above 0.1 m and 0.5 m, the largest ten with time and sequence number), stalls (a gap over 250 ms while the last velocity was not zero), and the `AvatarAnimation` sequence by built-in animation name;
  - **reliability:** the reliable share, resends, duplicates, and the acknowledgement time seen from the viewer (from a reliable send to the `PacketAck` or appended ack that covers it); the round trip, so latency is visible beside every timing;
  - **shape differences:** per message name, the fields one grid sets and the other leaves at default, and the constant values that differ.

  *Answers:* what Second Life sends and Halcyon does not, and the reverse, how often, in what order, and with what correction cost to the viewer, for any test the owner can perform in both. *Does not answer:* what the viewer did with it (E), or what Halcyon meant to send (R).

**S. A scenario kit (needed by C, in the repository).**

- **A catalogue.** Each scenario has a name, a procedure, its markers and the questions it serves. The starting list:
  - logging in with a cleared cache, and with a warm cache;
  - standing idle for 60 s;
  - walking 10 m on flat ground, and running;
  - walking into a wall and holding forward for 5 s;
  - walking up and down a ramp;
  - jumping;
  - flying up, hovering and landing;
  - turning in place;
  - sitting on a prim and standing;
  - teleporting within the region and to another region;
  - crossing a region boundary on foot;
  - rezzing, moving and deleting a prim;
  - logging out.
- **A course.** One LSL rezzer and one block script that build the same wall, ramp, step and seat, at the same positions relative to the rezzer, on either grid. Halcyon runs LSL, so the geometry is identical by construction. On Second Life it needs land where the owner may rez (question 4).
- **Markers.** The owner says `mark <name>` on a fixed private chat channel. The reducer keeps that line, and only a line on that channel matching `mark [a-z0-9-]{1,32}`. Nothing else of any chat is kept. Markers need no clock agreement between runs.
- **A run sheet.** The same viewer release and settings (network port fixed, cache state as the scenario says, draw distance, graphics preset), and the same outfit or the same kind of outfit; three runs per scenario per grid.

**H. The HTTP side** (stage 2): capabilities and the event queue (login seed, `SimulatorFeatures`, `EventQueueGet` with `EnableSimulator`, `TeleportFinish`, `CrossedRegion`, inventory and mesh fetches), by capability **name**, method, status, sizes and times, never a URL. There are two routes to the same reduced form:

- **H1: a TLS key log.** If the viewer's libcurl writes `SSLKEYLOGFILE`, the reducer decrypts with the key file through tshark on the owner's machine. Wireshark becomes an owner-side tool, not a repository dependency. The key file is as secret as the capture.
- **H2: the viewer-side record of option E**, which sees request names directly on both grids.

Which route depends on a five-minute test the owner runs (question 3).

**M. Firestorm's message log as a cross-check.** With `LogMessages` on, the viewer's log lists each packet's name, packet id and flags as the viewer read them, to the second. The reducer can read those lines and check that its own decode agrees on names and sequence numbers. It is no substitute for timing.

**E. A viewer-side record in the owner's Firestorm build.** This is the only way to see the viewer's **prediction and the correction it applied**, and it works the same on both grids. A small patch, off unless a debug setting is on, writes a local file. Places, Documented for 7.2.5 and the same on master:

- `LLViewerObject::processUpdateMessage`: the packet id (`getCurrentRecvPacketID`), the decoded position, velocity and acceleration, `test_pos_parent` (the prediction at arrival) and the difference to the new position, a stale drop, and the time dilation;
- `interpolateLinearMotion`: a rate-limited sample of the own avatar's extrapolated path;
- `LLVOAvatar::updateRootPositionAndRotation`: the render position the camera followed;
- `process_avatar_animation` and `send_agent_update`;
- `LLMessageSystem::logValidMsg`: a machine-readable form with a monotonic time;
- for H2, `LLCoreHttpUtil::HttpCoroutineAdapter` and `llcorehttp`: the capability name, status and times, **never a URL**.

The file joins the capture on the **packet sequence number**, which both carry. It lives in the owner's tree, not this repository (LGPL; a derivative for the owner's own use; copyright headers stay). It is about 300 to 500 lines, and its file is secret-bearing like the capture.

**N. Latency matching on the Halcyon side.** `tc netem` delay and jitter on the interface the Halcyon grid's region ports use (the Compose bridge, or a loopback alias), set to the round trip the Second Life runs measured. Then a "how it feels" comparison is not confounded by Halcyon's zero latency. It needs root on the grid's host and no code. It is never used against Second Life.

**F. A scripted headless client.** The same LibreMetaverse session in `tests/Halcyon.ViewerTests` walks the course, so the inputs are exactly repeatable and no human is needed. On Halcyon it is a regression check that the physics work can run, and its traffic can be captured and reduced like a viewer's. It is not Firestorm, so it does not show a person's experience. On Second Life a scripted client is an owner decision (question 7).

**B. A UDP relay with fault injection**, Halcyon only: the region advertises a loopback alias and the relay forwards, delaying, dropping or reordering chosen message names. It is worth building only if a finding needs a controlled loss to reproduce; Drop a Packet (Background C) and netem cover the simple cases.

**R. A region-side record (the first draft's stage 1, deferred).** A bounded per-agent trace inside the region, behind the admin API. It is the only way to see what Halcyon **meant** to send: a throttled queue, coalesced updates, the scene's frame. That is useful once a comparison finding points into the region code and the capture cannot say why. It cannot run on Second Life and is not part of the comparison. If built, the first draft's rules apply, because it records a person's connection, not the owner's own:

- a closed record with no secret in it;
- `diagnostics:write` to start, stop and read;
- the traced resident is told;
- an audit line for every start, stop and read;
- limits that are settings: duration, records, concurrency and retention;
- memory only;
- a canary test.

**D. More region metrics.** Unrelated to the comparison; left to ADR 0038's process.

## Comparison

| | C capture, reduce, compare | E viewer record | H HTTP side | N latency matching | F scripted client | R region record |
| --- | --- | --- | --- | --- | --- | --- |
| Runs on Second Life | **Yes** | **Yes** | Yes (H1 if the key log works; H2 with E) | No (Halcyon side only) | Owner decision | No |
| Shows | What each grid sends, when, in what order, with what correction cost | What the viewer predicted and corrected | Capabilities and the event queue | A fair feel comparison | Repeatable inputs | What the region meant to send |
| Effort | M to L, two sessions; no new dependency | S to M in the owner's tree | S (H1) or with E | None (a command) | S to M | M plus a security review |
| Secret risk | Raw capture: a live credential, local only; signature: none by construction | The file holds the owner's session; local | The key file is a credential; local | None | Test accounts | Low, by the first draft's design |

## Decision (proposed)

1. **Build C with S first, UDP only** (stage 1; brief 51): the capture helper, the reducer, the comparer, the scenario catalogue, the course scripts, the marker convention and the run sheet, with the canary test. It answers the owner's question for the traffic that carries movement, animation and most object updates, on both grids, with no change to Halcyon.
2. **The owner's first runs** come straight after: the wall, ramp and idle scenarios on the seed world and on a Second Life region, three runs each, reduced and compared. The report's differences go into the Second Life check register as *Measured* wire findings.
3. **Then H**, by H1 or H2 according to the owner's key-log test (question 3).
4. **E in the owner's tree** when a finding needs the viewer's own prediction (for example, to tell an extrapolation overshoot from a correction the region sent). Its record joins the capture on the sequence number.
5. **Each difference is classed** as:
   - **by design**: cite the ADR;
   - **viewer behaviour**: the same on both grids once latency is matched;
   - **network**: it goes away under N;
   - **a candidate Halcyon defect**: read the code that produced it; the standing rule decides, and an ADR or brief records the decision.
6. **N, F, B and R when a finding needs them**, not before.
7. **The two region hazards** (`debug packet` to standard output and `[Statistics.Binary]` with circuit codes) are a separate clean-up (question 9). The first draft tied their removal to option R; they are hazards whether or not R is built.

## Consequences

- A new tool under `tools/` (the reducer and the comparer) and a guide in `docs/`. The guide covers: capturing, reducing, comparing, the hygiene rules, the catalogue, markers, the course and the run sheet.
- No change to any Halcyon process, setting, route or schema in stage 1.
- The Second Life check harness gains a fourth kind of check, the **wire comparison**. Wire claims can be *Measured* from then on, and "the wire protocol cannot be checked" stops being true for anything a viewer exercises.
- The owner runs the captures. A session never handles a raw capture, only signatures and reports.
- Each Second Life run depends on Second Life's state on the day (region load, network path). The repetition and the round-trip figure in every report are there so a single bad run is not read as a rule.

## Open questions for the owner

1. **Which scenarios first?** Proposed: the wall, the ramp and idle (the reason this started), then login cold and warm, sit, and the teleports. Missing any, or any not worth it?
2. **Viewer and settings:** Firestorm 7.2.5 only? It must be the same build on both grids; is it the OpenSim build, or the Second Life build on Second Life and the OpenSim build on Halcyon? They differ (an earlier finding), and a comparison across the two builds mixes viewer differences into grid differences. Proposed: one build for both if it can log in to both; otherwise say which and record it in every report.
3. **The key-log test** (decides H1 against H2): start Firestorm from a shell with `SSLKEYLOGFILE=/some/private/file` set, log in to Second Life, and see whether the file fills. Five minutes; the file is a secret, delete it after.
4. **Where on Second Life?** The course needs land where the owner may rez: own land, or a public sandbox (others come and go, and the region's load varies). Same region every time, if possible.
5. **Latency matching (N):** wanted for the feel comparisons, or is the round trip in every report enough?
6. **What is kept, and where?** Proposed: signatures and reports with the Second Life check results, outside the repository; raw captures deleted after reduction. Should a reduced Second Life reference signature ever be committed as a regression baseline (it holds only the owner's own movement and timing)?
7. **Terms and clients on Second Life:** is passive capture of the owner's own session fine by the owner's reading of Linden Lab's terms (not checked here)? Is a scripted client (F) on Second Life ever wanted?
8. **Names:** the tool (proposed `tools/Halcyon.WireCompare`, command `halcyon-wire`), the guide (`docs/wire-comparison.md`) and the marker channel number.
9. **The two region hazards:** retire `debug packet` and `[Statistics.Binary]` now, with an upgrade note, independent of this work? Or keep `debug packet` with bounds and the log's redaction?
10. **R:** keep it on the list as deferred, or drop it?

## Evidence

- This repository at `modernize/dotnet11`, read 2026-11-18: `src/Halcyon.Region/ClientStack/LindenUDP/LLUDPServer.cs` (`PacketReceived`, `SendPacketData`, `LogPacketHeader`), `LLClientView.cs` (`DebugPacket`, `SendAvatarTerseUpdate`, `CreateAvatarImprovedBlock`), `src/Halcyon/HalcyonSimulator.cs` (`debug packet`), `tests/Halcyon.ViewerTests` (`ViewerSession`, `EventQueueTap`, `RoundRobinProxy`), `deploy/compose/config/proxy/Caddyfile`, `docs/security.md`, `docs/configuration.md` (`[Statistics.Binary]`, `outside_ip`).
- LibreMetaverse.Protocol 3.3.0 in the NuGet cache (`Packet.BuildPacket`); no `message_template.msg` in the repository or the package.
- The Firestorm source, **7.2.5** (tag `Firestorm_Release_7.2.5.81788`) and **master 26.4.0**, read 2026-11-18 (the files listed in Backgrounds B and C), and on 2026-11-19: `indra/llcommon/llerror.cpp` (`utcTime`, the log line's one-second time), `indra/newview/app_settings/settings.xml` (`ConnectionPort`, `ConnectionPortEnabled`), `indra/newview` (no viewer scripting manager found).
- Not verified: Second Life's capabilities being HTTPS, its offering `ViewerStats`, and its round trip (all *Recalled*, to be seen in the first capture); the viewer's libcurl honouring `SSLKEYLOGFILE`; a Wireshark dissector for the protocol; Linden Lab's terms on capturing one's own traffic.
