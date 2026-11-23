# Comparing a viewer's traffic: `halcyon-wire`

Halcyon's rule where it and Second Life differ is to lean towards Second Life unless Halcyon's way is better engineered. The viewer's source says what a viewer *accepts*; it does not say
what a grid *sends*. `halcyon-wire` ([ADR 0041](adr/0041-observing-viewer-region-traffic.md)) closes that gap: the owner captures the packets a real viewer exchanges with a grid, on the
owner's own machine, and the tool reduces the capture to a **signature** that holds no credential and no name, no text, no id and no place, so the same scenario on Second Life and on a Halcyon grid can be put side by side. A difference is a lead into
the Halcyon code, not a verdict: it may be a defect, a design choice, the viewer's own behaviour or the network (ADR 0041, decision 9).

The tool is `tools/Halcyon.WireCompare`, command name `halcyon-wire`, run with `mise run wire -- <command>`. It runs on the owner's machine against capture files, and changes no Halcyon process.

> **What exists today (brief 51, stage A):** the capture helper (`capture`), the reader and reducer (`reduce`) and a terminal summary of one run (`show`). The comparer (`compare`), the scenario
> catalogue, the course scripts and the LEAP driver (`viewer`, `trigger`, `run`, `drive`) arrive in the later stages; this page grows with them, and the commands that do not exist yet say so.

## The rules that keep this safe

1. **A raw capture is a live credential.** Almost every message a viewer sends to a region carries the agent id and the session id in the clear, and `UseCircuitCode` carries the circuit code. With a capture,
   someone can act as the owner's avatar for as long as the session lasts, on Second Life as on Halcyon. It is handled like a password: it stays on the owner's machine, it is **deleted as soon as it
   has been reduced**, and it never goes into a repository, an issue, a brief or a session. `capture` refuses a directory inside a git work tree and makes the file readable by the owner only.
2. **What a signature holds, and what it does not.** It is a closed schema (below), and the guarantees are exactly these:
   - **No credential and no identity:** no agent, session or circuit id, no address or port, no name, no chat or instant-message text, no capability or URL, no id of any kind (every id is an alias made in the run), no byte
     of any binary or text field (only its length). The writer checks every string against the pattern of its slot and refuses one that does not fit, so a fault stops the run.
   - **Numbers are closed by default.** A number's *value* is written only for the reviewed allowlist (below, about fifty fields, each with the reason it is safe and what it is compared for). Every other number is written
     only as *set* (non-zero in how many blocks) and *d* (how many different values), never as a value, whatever the field is called and whatever its type. The denylist (below) is a second lock on names that must never open.
     The owner's own position is written relative to the first own position of the run, so no absolute position is written.
   - **What the shape still reveals**, and what is accepted for the stated purpose (comparing the owner's own run on two grids): the *number of blocks* of a message, which says counts: the groups the owner is in
     (`AgentGroupDataUpdate`), friends that are online (`OnlineNotification`), how big the inventory is (`InventoryDescendents`), how many avatars and objects the region sent (`CoarseLocationUpdate`, the `ObjectUpdate` family), the
     number of members and roles of a group, how many names were asked for; the *names and counts of messages* and their timings, which are the owner's own actions (that the owner teleported, chatted, opened the map, bought
     something) and the grid's behaviour; the object entries' kind and flags; message sizes. It is the owner's own and aggregate data. It holds none of other people's content, but a count of avatars is a count of other people.
     A signature is for the owner and for the repository's discussion of one scenario; it is not published as a trace of a person.
   A reference signature stays with the Second Life check results, outside the repository, because it goes stale as either grid changes. The **canary test** (`CanaryTests`) is the guard: it seeds *every* numeric field of every
     message with a value of its own and fails when a value of a field that is not on the allowlist shows up in any form, and a change to the reducer, the walker, the policy or the writer is made with it green.
3. **The tool only observes.** It reads a file. Nothing in it relays, delays, drops or injects traffic, and it opens no network socket.

## Setting up (once)

- **The viewer's port.** In Firestorm's Preferences, Network, turn on the fixed connection port (the settings `ConnectionPortEnabled` and `ConnectionPort`, default 13000). The viewer then uses
  one local UDP port for every region on every grid, so one capture filter, `udp port 13000`, selects exactly the viewer's circuits and nothing else on the machine. Use the **same viewer build and the same settings on both grids**,
  and write them in the run notes.
- **Permission to capture.** The tool never runs as root. Give the capture program permission instead:
  - `dumpcap` (the `wireshark-common` package): `sudo usermod -aG wireshark "$USER"`, then log in again;
  - `tcpdump`: `sudo setcap cap_net_raw,cap_net_admin=eip "$(command -v tcpdump)"`.
- **A private directory** outside every work tree, for example `~/wire-captures`. The helper creates it, and every missing level above it, mode 0700 (a level that was there is left as it is), and refuses a directory that exists
  and is open to others. A second capture of the same run within the same UTC second is refused (the file name is made of the run and the second).
- **A viewer port that no region uses.** The viewer's side of a datagram is the one with `--port`. If a Second Life region's own UDP port happens to equal the viewer's port, both ends of that circuit are "the viewer's port", the
  datagram is counted in `othertraffic` and the circuit is silently missing from the signature. Keep the fixed port (13000 by default) off the ports the grid uses; a run whose `othertraffic` is large and whose `packets` is small is this.

## Capturing, reducing and showing

```sh
# 1. Capture (Ctrl+C stops it; it prints the next command).
mise run wire -- capture --scenario walk-wall --grid halcyon --run 1 --dir ~/wire-captures [--port 13000] [--iface any]

# 2. Reduce. --grid is a label you choose (sl, halcyon, ...). Write the signature OUTSIDE the work tree: `mise run` runs from the
#    repository root, and a relative -o would land inside it. The folder of -o is made if it is not there.
mise run wire -- reduce ~/wire-captures/walk-wall-halcyon-1-<time>.pcapng --scenario walk-wall --grid halcyon --run 1 \
    [--port 13000] [--halcyon-commit 9ca87e85] [--viewer-build "Firestorm-private 7.3.0"] [--max-packets 500000] -o ~/wire-signatures/walk-wall-halcyon-1.jsonl

# 3. Look at one run.
mise run wire -- show ~/wire-signatures/walk-wall-halcyon-1.jsonl

# 4. Delete the capture.
rm ~/wire-captures/walk-wall-halcyon-1-<time>.pcapng
```

For a `halcyon` grid, `--halcyon-commit` defaults to the commit of **the Halcyon work tree the tool itself is in** (found by `Halcyon.slnx` and `.git` above the tool), never to the `HEAD` of the directory it is run from,
which may be another repository; a tool that is not in a Halcyon work tree refuses and asks for `--halcyon-commit`. Capture files (`*.pcap`, `*.pcapng`) are ignored by git, as a second line behind the directory check.

`capture` runs `dumpcap` if it is on the `PATH` and `tcpdump` if not, with the filter `udp port <port>`, and writes `<scenario>-<grid>-<run>-<UTC time>.pcapng` (`.pcap` when it had to use `tcpdump`,
which writes classic pcap). `reduce` reads either format. Scenario and grid labels are lower-case letters, digits, `.`, `_` and `-`; a label is written into the signature, so nothing else is accepted.

`show` prints the header, the phases between markers, the messages by name and direction (count and bytes), the reliable share, resends and repeated sequence numbers, and the own avatar's update cadence.

## The marker convention

A marker is a line of chat on **channel 7041** (ADR 0041's number plus 7000) that matches `mark <name>` with `<name>` made of `a-z`, `0-9` and `-`, up to 32 characters. The owner types
`/7041 mark walk-start` on a manual run; the driver of the later stages sends them. The reducer keeps exactly such a line, from the viewer, and writes it as a marker record after its packet. **Every other chat, on any
channel, is a length.** The same text on channel 0 or 7042 is not a marker. Phases are the spans between markers; the span before the first marker is `start`.

## What a signature is

JSON lines. The first line is a header; every other line is a packet or a marker. The schema is closed: the writer checks every string against the pattern of its slot and refuses to write one that does not fit, so a
fault in the reducer stops the run instead of leaking. The records are written as they are produced and the signature is never held in memory (below, "Memory"). Schema 2 added the `positions` header field and the number summary that has no `min` and `max`.

| Line | Fields |
| --- | --- |
| header (`k` is `header`) | `schema` (2), `scenario`, `grid`, `run`, `tool`, `viewer` (the build, or `unknown`), `halcyon` (the commit for a Halcyon run, `none` otherwise), `date` (the capture's start **as a date only**), `positions` (always `relative`: see `own`), `packets`, `skipped` (corrupt, truncated or not UDP), `fragments`, `decodefail`, `othercircuits` (circuits beyond the first: neighbour regions), `othertraffic` (datagrams not to or from the viewer's port), `overlimit` |
| packet (`k` is `pkt`) | `t` (microseconds since the first packet), `dir` (`in` to the viewer, `out`), `circ` (numbered in order of appearance; the address and port are never written), `seq`, `rel`, `res`, `zc`, `acks` (the number appended), `size` (wire bytes), `name`, `num` (the message number, only when `name` is `?`), `acked` (the sequence numbers the packet acknowledges, appended or in a `PacketAck`), `shape`, and `own` |
| marker (`k` is `mark`) | `t`, `name` |

A body that does not decode is `name: "?"` with its message number, and is counted in `decodefail`.

**`shape`** is made by walking each LibreMetaverse message class **by reflection**, so every one of the 483 is covered with no table per message. For each block it gives the block count `n`; for each field that is
not at its default in some block (a field that is absent is at its default), a summary over the blocks:

- **an id** (UUID): the aliases, `a`, and how many were distinct, `d`;
- **bytes** (text and binary, fixed or variable): only the length range, `len`;
- **a number on the allowlist of numbers** (below): `d` distinct values and their `min` and `max` (equal when the field is constant, so the constant is `min`); `fl` is 1 for a double and 2 for a float;
- **any other number**: `set` (in how many blocks it is non-zero) and `d` (how many distinct values it took), **never `min` or `max`**;
- **a vector, a rotation, or a number whose name is on the denylist**: only `set`.

**`own`** is the owner's own avatar's terse update, decoded from its `Data` bytes: `pos`, `vel`, `acc`, `rot`, `av` (angular velocity) and the packet's time dilation `dil`. The layout is the one the region
writes (`LLClientView.CreateAvatarImprovedBlock`) and the viewer reads: local id 4 bytes, state 1, the agent flag 1, a collision plane of 16 when the flag is set, the position as three 32-bit floats, then
velocity (16-bit, plus or minus 128), acceleration (plus or minus 64), rotation (four, plus or minus 1) and angular velocity (plus or minus 64). It is the **only** place a position is written, and only the owner's,
and **`pos` is relative to the owner's first own position of the run** (across circuits; the first sample is `[0,0,0]`): the first sample is a home or a landing point, and a sky platform's height names a place, so no absolute
position is ever written, and the comparer needs differences only. `show` says so.
Another avatar's or object's block in `ObjectUpdate`, `ImprovedTerseObjectUpdate`, `ObjectUpdateCompressed`, `ObjectUpdateCached`, `KillObject` and `AvatarAnimation` keeps only its alias, kind, flags and size
(`o` entries); `CoarseLocationUpdate` keeps counts only. The owner's own local id is learned from the inbound `ObjectUpdate` (or `ObjectUpdateCompressed`) avatar whose full id is the agent id, per circuit, and is **forgotten** when the owner leaves the region
(`KillObject` of it, `DisableSimulator`, `TeleportFinish`, `CrossedRegion`) or arrives in one (`AgentMovementComplete`), because a region reuses its local ids: a block under the old number afterwards is somebody else's. `own` needs an
inbound avatar block (the agent flag). If a grid sends the owner's own `ObjectUpdate` *before* `AgentMovementComplete`, the own samples are lost until the next full update of the owner; Halcyon sends them in the other order.

### What a signature cannot see

It is the viewer's UDP traffic, and only that. What reaches the viewer over HTTP (capabilities, the event queue, the inventory and texture services) is not in it. Which replies Second Life sends on UDP and which on the event queue
is **inferred from LibreMetaverse's message definitions and from what the viewer reads, not observed by this tool**: a message that exists as a class may never be seen on UDP at all, and one that is missing from a Second Life run
may have arrived on the event queue. A difference between the two grids in what arrives over UDP is a lead, as every difference is, and the HTTP side is a later stage.

### Aliases

Every id becomes an alias, and the same id is always the same alias in one signature:

| Alias | Meaning |
| --- | --- |
| `self`, `session` | the owner's agent id and session id, learned from `UseCircuitCode` and from the `AgentData` block of the viewer's own messages (the first ones seen). (`secure-session` is reserved: no LLUDP message class carries the secure session id.) |
| `region-N` | a region, from its **handle** (`RegionHandle` and `Handle`), in order of first appearance. A region's id (`RegionInfo2.RegionID`, and the like) is an id like any other: `u<n>` |
| `u<n>` | any other id, in order of first appearance. Past 200000 distinct ids (a bound against a crafted capture) every new id shares `u0` |
| `o<n>` | an object's local id on a circuit, in order of first appearance; the owner's own avatar's local id is `self` |
| `null`, `anim:NAME`, `tex:name` | the allowlist of public constants, written as values: the null id, the viewer's built-in animations by name, and the default textures |

Roles are fixed when the whole capture has been read, so a role learned late still names an id seen early.

### The allowlist of public constants

- the **null id**, as `null`;
- the viewer's **built-in animations** (135), by name (`anim:WALK`, `anim:STAND`, ...). The table is the region's own, `bin/data/avataranimations.xml`, and a test holds the tool's copy equal to that file;
- the **default textures**: `tex:plywood` (89556747-24cb-43ed-920b-47caed15465f, the region's `Constants.DefaultTexture` and the script constants `TEXTURE_PLYWOOD` and `TEXTURE_DEFAULT`), `tex:blank`
  (5748decc-f629-461c-9a36-a35a221fe21f), `tex:transparent` (8dcd4a48-2d37-4909-9f78-f7a9eb4ef903) and `tex:media` (8b5fec65-8d8d-9dc5-cda8-8fdf2716e361);
- the **marker lines** (above). Capability and feature names arrive over HTTP, which is a later stage.

An id that is not in the allowlist is an alias, never a value. A byte field is never a value, whatever it holds.

### Numbers: the allowlist, and the denylist behind it

**Numbers are default-deny.** Whatever a number's name or type, its value is written only when its (message, block, field) is on the allowlist of numbers below. Every other number, of every type (a 64-bit `ID`, `Flags` or
`Size` as much as any other: generic names cannot be caught by a name rule, so the rule is not by name), is written as `set` and `d` and nothing else. The first review reproduced leaks with the old design (a name denylist over an
open set of numbers): grid coordinates in `MapBlockRequest`, the time of day, prices, estate ids, checksums, group powers, land and prim counts, window size, session totals; each of those is now closed, with a test that seeds a
distinctive value in it and fails if the value shows up.

The denylist stays as a second lock: **a field whose name is below is never written, in any message class, even if it were put on the allowlist** (it is `set` and nothing more, not even `d`). Three rules cover the rest:
**every field whose name ends in `IP`** (`SimIP`, `ViewerIP`, `TargetIP`, ...), **every field whose name ends in `Port`**, and **every field whose name contains `Address`**. Region handles (`RegionHandle`, `Handle`) are not numbers
either: they become `region-N` aliases. Every vector, rotation and plane (`Vector3`, `Vector3d`, `Vector4`, `Quaternion`) is `set` only, because each is a position, a direction or a size in the world. A field of a type the tool
does not know is treated the same way. A test fails when a new LibreMetaverse release adds a field type, and the golden file below fails when a release changes which fields exist under an allowlisted name.

| Field name | Why |
| --- | --- |
| `Code` | the circuit code (UseCircuitCode, AddCircuitCode): with the agent and session ids it admits a client to a region |
| `CircuitCode` | the circuit code, in the agent blocks that repeat it |
| `ViewerCircuitCode` | the circuit code, in the region-to-region agent hand-over messages |
| `Channel` | a chat channel: a script's private channel is a kind of password (the marker channel is recognised before this, and its text is the only chat kept) |
| `ChatChannel` | a chat channel, as above |
| `Hash` | a script or asset hash |
| `PID` | a process id of a sender |
| `GridX` | a place on the grid |
| `GridY` | a place on the grid |
| `RedirectGridX` | a place on the grid |
| `RedirectGridY` | a place on the grid |
| `RegionX` | a place on the grid or in a region |
| `RegionY` | a place on the grid or in a region |
| `GlobalX` | a place on the grid |
| `GlobalY` | a place on the grid |
| `GlobalZ` | a place on the grid |
| `LocationX` | a place in a region |
| `LocationY` | a place in a region |
| `LocationZ` | a place in a region |
| `X` | a coordinate (map, parcel and coarse-location messages) |
| `Y` | a coordinate |
| `North` | a parcel or terrain edit's extent |
| `South` | a parcel or terrain edit's extent |
| `East` | a parcel or terrain edit's extent |
| `West` | a parcel or terrain edit's extent |
| `Left` | a parcel's extent |
| `Right` | a parcel's extent |
| `Top` | a parcel's extent |
| `Bottom` | a parcel's extent |
| `You` | the index of the owner's own avatar in a coarse location list (CoarseLocationUpdate keeps counts only) |
| `Prey` | the index of a tracked avatar in a coarse location list |
| `Balance` | the owner's money |
| `MoneyBalance` | the owner's money |
| `Amount` | an amount of money |
| `Money` | an amount of money |
| `TotalCredits` | the owner's money |
| `TotalDebits` | the owner's money |
| `Savings` | the owner's money |
| `Contribution` | a person's land contribution to a group (group member lists) |
| `Reputation` | a person's reputation score |
| `SquareMetersCredit` | the owner's land holdings |
| `SquareMetersCommitted` | the owner's land holdings |
| `CreationDate` | a wall-clock time |
| `ClaimDate` | a wall-clock time |
| `DateUTC` | a wall-clock time |
| `Timestamp` | a wall-clock time |
| `CovenantTimestamp` | a wall-clock time |
| `ExpirationDate` | a wall-clock time |
| `UnixTime` | a wall-clock time |
| `TransactionTime` | a wall-clock time |
| `StartTime` | a wall-clock time |
| `UsecSinceStart` | a time since a start the capture's own clock does not share |
| `ValidUntil` | a wall-clock time |
| `Time` | a time stamp |
| `SunPhase` | the time of day of a place |
| `SunHour` | the time of day of a place |
| `SecPerDay` | the length of a place's day |
| `SecPerYear` | the length of a place's year |
| `SalePrice` | a price of land or an object |
| `Price` | a price |
| `PriceForListing` | a price |
| `ClaimPrice` | a price of land |
| `RentPrice` | a price of land |
| `PassPrice` | a price of land access |
| `OwnershipCost` | a price |
| `PricePerMeter` | a price of land |
| `DefaultPayPrice` | a price |
| `PayButton` | a price |
| `MinX` | a place on the grid |
| `MaxX` | a place on the grid |
| `MinY` | a place on the grid |
| `MaxY` | a place on the grid |
| `EstateID` | an estate, which names a place and its owner |
| `ParentEstateID` | an estate, which names a place and its owner |
| `KickedFromEstateID` | an estate, which names a place and its owner |
| `CRC` | a checksum of an item or object: it identifies the content |
| `MuteCRC` | a checksum of the owner's mute list |

### The allowlist of numbers

The list below is the **only** place a number is written as a value, and it is the code's `FieldPolicy.Allowlist` (45 entries, and the four object-entry numbers after it), held equal to this table by a test. An entry is added
only with the owner's say, with its reason written here and in the code. Two things are not on it that stage B may want, and are left to the owner: the throttles (a byte field, so a length only) and the economy values. A golden file next to the tests (`Golden/numbers-written.txt`) lists the result by message, block, field and type, so that an entry added here, or a LibreMetaverse release that renames or adds a field, shows as a change somebody has to read.

| Number written as a value | Why it is safe, and what it is compared for |
| --- | --- |
| `AgentUpdate.AgentData.ControlFlags` | the movement keys and modes the owner is pressing (walk, run, fly, turn): the viewer's own input; compared as the movement and the input a scenario produces |
| `AgentUpdate.AgentData.Flags` | the per-update flag byte (hide title, ...): the viewer's own setting; compared as avatar state |
| `AgentUpdate.AgentData.State` | the avatar's state byte (typing, editing): the viewer's own; compared as avatar state |
| `SetAlwaysRun.AgentData.AlwaysRun` | one bit, the owner's run mode: input; compared as movement state |
| `ObjectUpdate.RegionData.TimeDilation` | 0 to 65535, the simulator's time dilation: a measure of the server, not of a place; compared as simulator load |
| `ImprovedTerseObjectUpdate.RegionData.TimeDilation` | as ObjectUpdate; compared as simulator load next to the owner's own updates |
| `ObjectUpdateCompressed.RegionData.TimeDilation` | as ObjectUpdate |
| `ObjectUpdateCached.RegionData.TimeDilation` | as ObjectUpdate |
| `StartPingCheck.PingID.PingID` | a one-byte counter that the reply repeats: compared as round trip time |
| `StartPingCheck.PingID.OldestUnacked` | the sender's oldest unacknowledged sequence number, written relative to the first sequence number seen from that sender on the circuit (an absolute number is the session's age): compared as how far behind acknowledgements run |
| `CompletePingCheck.PingID.PingID` | the repeated ping counter: pairs with StartPingCheck |
| `PacketAck.Packets.ID` | sequence numbers of the circuit, written relative to the first sequence number seen from the other side (the packet record's acked list holds them in full, relative as well): compared as acknowledgement time |
| `TeleportStart.Info.TeleportFlags` | the kind of teleport as bits (via login, lure, home, ...): the scenario's own action; compared as the teleport sequence |
| `TeleportProgress.Info.TeleportFlags` | as TeleportStart |
| `TeleportFinish.Info.TeleportFlags` | as TeleportStart (the destination's address, port, handle and location in the same block are never written) |
| `TeleportLocal.Info.TeleportFlags` | as TeleportStart |
| `AvatarAnimation.AnimationList.AnimSequenceID` | the sequence number the region gives a started animation, written relative to the first one seen for that message and avatar (an absolute number is the session's age; the animation's id is an alias or a public name): compared as animation start order |
| `ObjectAnimation.AnimationList.AnimSequenceID` | as AvatarAnimation |
| `AgentAnimation.AnimationList.StartAnim` | one bit, start or stop an animation: the owner's own action |
| `AgentFOV.FOVBlock.GenCounter` | a counter of the viewer's own, incremented per message, written relative to the first value seen (an absolute counter is the session's age): compared as the viewer's settings traffic |
| `AgentHeightWidth.HeightWidthBlock.GenCounter` | as AgentFOV (the height and width of the window are never written: a screen is a fingerprint) |
| `AgentThrottle.Throttle.GenCounter` | as AgentFOV (the throttles are bytes: a length) |
| `AgentPause.AgentData.SerialNum` | the viewer's own serial number of its pause, written relative to the first one seen (AgentPause and AgentResume share the base): pairs with AgentResume; compared as region crossing and window events |
| `AgentResume.AgentData.SerialNum` | as AgentPause |
| `RegionHandshakeReply.RegionInfo.Flags` | the viewer's reply flags (the viewer's own capabilities, such as object cache use); compared as the handshake |
| `ChatFromViewer.ChatData.Type` | the kind of line (whisper, say, shout, typing start, typing stop), never the channel or the text: compared as the owner's chat actions |
| `ChatFromSimulator.ChatData.SourceType` | the kind of speaker (avatar, object, system): compared as chat kinds |
| `ChatFromSimulator.ChatData.ChatType` | the kind of line, as ChatFromViewer |
| `ChatFromSimulator.ChatData.Audible` | whether the line is audible, fully, barely or not |
| `ImprovedInstantMessage.MessageBlock.Dialog` | the kind of instant message (text, typing, offer, teleport lure, ...), never the text, the sender or the estate: compared as which message kinds a scenario causes |
| `ViewerEffect.Effect.Type` | the kind of viewer effect (look at, point at, beam, ...): a small code; compared as the owner's own and others' attention cues, never where they point |
| `LayerData.LayerID.Type` | the kind of terrain patch (land, wind, clouds, water, ...): compared as the terrain stream's cadence (the patch data is a length) |
| `ParcelOverlay.ParcelData.SequenceID` | which of the few chunks of the overlay this is (0 to 3): compared as the overlay's delivery |
| `RequestMultipleObjects.ObjectData.CacheMissType` | why the viewer asks (not in its cache, or a full update): compared as the viewer's object cache use (the object ids are aliases) |
| `RequestImage.RequestImage.DiscardLevel` | the texture detail level the viewer asks for: the viewer's own; compared as texture traffic |
| `RequestImage.RequestImage.Type` | the kind of image request (normal, avatar bake, ...): compared as texture traffic |
| `ImageData.ImageID.Codec` | the image codec byte of a texture's first packet (the size and packet count, which identify a texture, are never written) |

The per-object entries of the object messages (`o`: kind and flags) are the one other place a number of a message is written:

| Object entry number | Why |
| --- | --- |
| `ObjectUpdate.ObjectData.PCode` | the kind of object (avatar, primitive, grass, tree, ...): a small code; compared as how many of each kind arrive |
| `ObjectUpdate.ObjectData.UpdateFlags` | the update's flag bits (the viewer's rights over the object, physics, scripts, ...): compared as update kinds |
| `ObjectUpdateCompressed.ObjectData.UpdateFlags` | as ObjectUpdate |
| `ObjectUpdateCached.ObjectData.UpdateFlags` | as ObjectUpdate |
| `ImprovedTerseObjectUpdate.ObjectData.Data[4]` | the state byte of a terse block (the flags of an object entry; of an avatar, its sit and typing state): one byte read out of Data, for every block; compared as update kinds |
| `ImprovedTerseObjectUpdate.ObjectData.Data[5]` | the agent flag of a terse block, written only as kind 47 (avatar) or nothing: one byte read out of Data, never its value; compared as how many avatars and objects arrive |
| `ObjectUpdateCompressed.ObjectData.Data[20]` | the PCode of a compressed block (the kind of object, as ObjectUpdate's): one byte read out of Data; compared as how many of each kind arrive |

## Limits (a capture is untrusted input)

The reader checks every length the file supplies before it allocates anything of that size, and ends the read at a record it cannot frame. A truncated or corrupt record is counted in `skipped`, never thrown.

| Bound | Value |
| --- | --- |
| largest captured frame | 65792 bytes |
| largest pcapng block | 1 MiB |
| most pcapng interfaces in a section | 256 |
| largest UDP payload handed on | 16384 bytes |
| room for a zero-coded packet to expand (the region allows 4096) | 16384 bytes |
| most packets in one signature | 500000 by default, `--max-packets` to change it (the rest are counted in `overlimit`). At the measured 415 bytes of signature per packet of a walking scenario (more for an `ObjectUpdate` with many objects) that is about 200 MB of file |
| most distinct ids aliased | 200000 |

The reader supports classic pcap (both byte orders, microsecond and nanosecond stamps) and pcapng (section header, interface description, enhanced and simple packet blocks, several interfaces and sections, the
per-interface time resolution), on link types Ethernet (with VLAN tags), Linux cooked v1 and v2, BSD loopback and raw IP, for IPv4 and IPv6 UDP. IP fragments are counted and skipped. The viewer's endpoint is the side
using `--port`; each distinct remote endpoint is a circuit.

### Memory

`reduce` writes the signature **as the records are produced**: a record is about 4 KB of objects (an `AgentUpdate`) to 9 KB (an `ObjectUpdate`), and holding them all would have needed gigabytes at the default limit. Because an alias's
name is final only when the whole capture has been read (a role learned late names an id seen early), the capture is **read twice**: the first read learns the header and the names and writes nothing, the second writes each record
with them. The two reads make the same alias slots (the second checks, and stops if the file changed under it), the output goes to `<output>.part` and replaces the output when it is complete, and the bytes are the same as a
signature held in memory. What stays in memory is the alias table (at most 200000 slots, a few tens of MB), the circuits and one record at a time. A test runs the tool as a process with its managed heap capped at 64 MiB on a
60000-packet capture. A stream that cannot be read twice is reduced in memory instead.

## Why the reader is written here

The formats are small (a few hundred lines), and the reader is the one place a crafted file meets the tool, so it is better owned than imported. The packages looked at, on the release-date and
archive-status rule (ADR 0010), checked on the NuGet index on 2026-11-22: `SharpPcap` (last release 6.3.1, June 2025: it wraps native libpcap, a dependency a tool that only reads files does not need);
`PacketDotNet` (its latest release is a prerelease, December 2025: a packet parser, not a file reader); `Haukcode.PcapngUtils` (maintained, last release October 2026: a pcapng reader, but how it treats a corrupt
or hostile record would be the library's choice and not the tool's, and it was not evaluated further); `PcapngUtils` (last release 2015: dead). Taking none keeps the tool's only dependency the packet classes the
region already decodes with (LibreMetaverse), and the bounds above are the tool's own and tested.

## Not built yet

The comparer (`compare`: per-scenario, per-phase ranges over several runs, the sequence diff, the own avatar's extrapolation error, stalls and velocity consistency, run state and input, reliability and
acknowledgement time, shape differences), the scenario catalogue and the course, and the LEAP driver (`viewer`, `trigger`, `run`, `drive`). See ADR 0041.
