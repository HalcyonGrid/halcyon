# Comparing a viewer's traffic: `halcyon-wire`

Halcyon's rule where it and Second Life differ is to lean towards Second Life unless Halcyon's way is better engineered. The viewer's source says what a viewer *accepts*; it does not say
what a grid *sends*. `halcyon-wire` ([ADR 0041](adr/0041-observing-viewer-region-traffic.md)) closes that gap: the owner captures the packets a real viewer exchanges with a grid, on the
owner's own machine, and the tool reduces the capture to a **signature** that holds no credential, name, text, id or absolute position, so the same scenario on Second Life and on a Halcyon grid can be put side by side. A signature is **not location-anonymous** (rule 2): it is for the owner's machine and for private sharing. A difference is a lead into
the Halcyon code, not a verdict: it may be a defect, a design choice, the viewer's own behaviour or the network (ADR 0041, decision 9).

The tool is `tools/Halcyon.WireCompare`, command name `halcyon-wire`, run with `mise run wire -- <command>`. It runs on the owner's machine against capture files, and changes no Halcyon process.

> **What exists today (brief 51, stages A, B and C):** the capture helper (`capture`), the reader and reducer (`reduce`), a terminal summary of one run (`show`), the **comparer** (`compare`), the **scenario kit** (`scenario`, with a manual procedure for each scenario)
> and the **LEAP driver** (`viewer`, `run`, `trigger` and `drive`: "Driving the viewer", below), with the viewer's own record of what it did with each update merged into the signature, and **`lsl-check`**, which runs the Second Life LSL checks with the patched viewer
> ("Running the Second Life LSL checks", below). **The driver has been tested against a fake viewer and nothing else:
> the patched viewer has not been built or run by anyone yet.** "What is verified, and what is not" says exactly what that leaves open.

## The rules that keep this safe

1. **A raw capture is a live credential.** Almost every message a viewer sends to a region carries the agent id and the session id in the clear, and `UseCircuitCode` carries the circuit code. With a capture,
   someone can act as the owner's avatar for as long as the session lasts, on Second Life as on Halcyon. It is handled like a password: it stays on the owner's machine, it is **deleted as soon as it
   has been reduced**, and it never goes into a repository, an issue, a brief or a session. `capture` refuses a directory inside a git work tree and makes the file readable by the owner only.
2. **What a signature holds, and what it does not.** It is a closed schema (below), and the guarantees are exactly these:
   - **No credential and no identity:** no agent, session or circuit id, no address or port, no name, no chat or instant-message text, no capability or URL, no id of any kind (every id is an alias made in the run), no byte
     of any binary or text field (only its length). The writer checks every string against the pattern of its slot and refuses one that does not fit, so a fault stops the run.
   - **Numbers are closed by default.** A number's *value* is written only for the reviewed allowlist (below, 37 fields, each with the reason it is safe and what it is compared for). Every other number is written
     only as *set* (non-zero in how many blocks) and *d* (how many different values), never as a value, whatever the field is called and whatever its type. The denylist (below) is a second lock on names that must never open.
     A circuit's own counters (its sequence numbers, the numbers it acknowledges, the animation sequence ids, the viewer's generation counters) are written **relative to their first value**: an absolute counter is the session's age.
   - **No absolute position, and positions across circuits are not comparable.** The owner's own position is written relative to the first own position of a *stay on one circuit* (a circuit is one region's connection). Each circuit starts at `[0,0,0]`, an `ownorigin`
     record in the stream marks every new origin, and nothing in the file says where one origin stands in relation to another: a border crossing shows no jump of the region's width, and a teleport shows no landing point. `show` measures distances inside one origin only.
   - **What the shape still reveals**, and what is accepted for the stated purpose (comparing the owner's own run on two grids): the *number of blocks* of a message, which says counts: the groups the owner is in
     (`AgentGroupDataUpdate`), friends that are online (`OnlineNotification`), how big the inventory is (`InventoryDescendents`), how many avatars and objects the region sent (`CoarseLocationUpdate`, the `ObjectUpdate` family), the
     number of members and roles of a group, how many names were asked for; the *names and counts of messages* and their timings, which are the owner's own actions (that the owner teleported, chatted, opened the map, bought
     something) and the grid's behaviour; the object entries' kind and flags; message sizes. It holds none of other people's content, but a count of avatars is a count of other people.
     **The lengths and timings of the owner's own chat lines and instant messages, and the lengths of other people's chat lines (`ChatFromSimulator`: the packet `size` and the `len` of `Message`), are in the signature**; a line's length and when it was sent are a
     fingerprint of the line.
   - **A signature is not location-anonymous.** The per-object list in arrival order (`o`: kind, flags, size, where the size of a compressed block is the object's data length), the packet `size` of the object, terrain, parcel overlay and handshake messages, the `len` of the
     terrain patches (`LayerData`), the parcel overlay and `RegionHandshake` (the region name's length among them) and the block counts of the avatar and object messages are a fingerprint of a region. They are what the comparer uses, so they are kept by default, and
     **anyone who can visit a candidate region can match a signature to it**: the signature says where the owner was. It is for the owner's machine, and when it leaves it, it is shared privately and reduced with `--share-safe` (below).
   A reference signature stays with the Second Life check results, outside the repository, because it goes stale as either grid changes. The **canary test** (`CanaryTests`) is the guard: it seeds *every* numeric field of every
     message with a value of its own, and the byte fields that carry another avatar's motion with real floats, and fails when a value of a field that is not on the allowlist shows up in any form, and a change to the reducer, the walker, the policy or the writer is made with it green.
3. **The tool only observes.** It reads a file. Nothing in it relays, delays, drops or injects traffic, and it opens no network socket.

## Before you share a signature

A signature is for the owner's machine. Before one leaves it (a person, a chat, an issue, a brief):

1. **Reduce it with `--share-safe`.** It drops the packet `size` and the byte lengths of the terrain, parcel overlay and handshake messages, the block counts, fields and object-list entries (other than the owner's own) of `CoarseLocationUpdate`,
   `OnlineNotification`, `OfflineNotification`, `AgentGroupDataUpdate`, `ObjectUpdate`, `ImprovedTerseObjectUpdate`, `ObjectUpdateCompressed`, `ObjectUpdateCached` and `KillObject`, and writes `"share_safe":true` in the header. What a share-safe
   signature still holds is stated above: the lengths and timings of chat lines and instant messages, the names and timings of messages, and the owner's movement relative to the first position of each stay. **The comparer (stage B) compares only what both signatures hold**
   (so a share-safe signature is compared against another only on those parts; keep the full signature on your own machine for the rest).
2. **Consider `--no-date`.** The header's `date` says which day the owner was online. It is written as the capture's start date, UTC, unless `--no-date` is given (it then reads `unknown`).
3. **Use generic labels.** `--scenario`, `--grid`, `--viewer-build` and the marker names are what the owner types, and they are copied into the file. A personal build name, an avatar's or an object's name, or anything else that says who or where has no place in them: write `viewer-a`, not
   the name of a private build. The tool accepts only a restricted alphabet, which does not make a label harmless.
4. **Consider `--time-resolution MS`.** Every `t` is in microseconds by default. The spacing of the owner's `AgentUpdate` packets is the viewer's frame rate, and the ping and acknowledgement round trips are the owner's network path (their timing shows geography), so microsecond times fingerprint
   the owner's machine and connection. `--time-resolution 10` writes every `t` as a multiple of 10 ms. It is off by default because **the comparer needs timing**: a coarse resolution blurs the cadence and the round trips it measures.
5. **Signatures from one session are linkable within it.** The ordinals (`u1`, `o1`, `region-1`) are assigned in order of first appearance, so two signatures of the same session share them, and two runs of the same scenario in one session can be matched to each other. Do not share signatures of one
   session as if they were unrelated.
6. **Delete the capture** (it is a live credential until the session ends), and keep the signature out of every work tree (`reduce` refuses an output inside one).

## Setting up (once)

- **The viewer's port.** In Firestorm's Preferences, Network, turn on the fixed connection port (the settings `ConnectionPortEnabled` and `ConnectionPort`, default 13000). The viewer then uses
  one local UDP port for every region on every grid, so one capture filter, `udp port 13000`, selects exactly the viewer's circuits and nothing else on the machine. Use the **same viewer build and the same settings on both grids**,
  and write them in the run notes.
- **Permission to capture.** The tool never runs as root. Give the capture program permission instead:
  - `dumpcap` (the `wireshark-common` package): `sudo usermod -aG wireshark "$USER"`, then log in again;
  - `tcpdump`: `sudo setcap cap_net_raw,cap_net_admin=eip "$(command -v tcpdump)"`.
- **A private directory** outside every work tree, for example `~/wire-captures`. The helper creates it, and every missing level above it, mode 0700 (a level that was there is left as it is), and refuses a directory that exists
  and is open to others. A second capture of the same run within the same UTC second is refused (the file name is made of the run and the second).
  The helper creates the file, mode 0600, **before** it starts the capture program, and sets the mode again when the program has finished. Whether `dumpcap` and `tcpdump` keep that mode when they open an existing file, or replace it with a file of their own
  mode (the process's umask), is **unverified**: neither is installed on the machine this was written on. The directory is mode 0700, which keeps the file from others in either case; look at the file with `ls -l` after your first capture.
- **A viewer port that no region uses.** The viewer's side of a datagram is the one with `--port`. If a Second Life region's own UDP port happens to equal the viewer's port, both ends of that circuit are "the viewer's port", the
  datagram is counted in `othertraffic` and the circuit is silently missing from the signature. Keep the fixed port (13000 by default) off the ports the grid uses; a run whose `othertraffic` is large and whose `packets` is small is this.

## Capturing, reducing and showing

```sh
# 1. Capture (Ctrl+C stops it; it prints the next command).
mise run wire -- capture --scenario walk-wall --grid halcyon --run 1 --dir ~/wire-captures [--port 13000] [--iface any]

# 2. Reduce. --grid is a label you choose (sl, halcyon, ...). Write the signature OUTSIDE the work tree: `mise run` runs from the
#    repository root, and a relative -o would land inside it. The folder of -o is made if it is not there.
mise run wire -- reduce ~/wire-captures/walk-wall-halcyon-1-<time>.pcapng --scenario walk-wall --grid halcyon --run 1 \
    [--port 13000] [--halcyon-commit 9ca87e85] [--viewer-build viewer-a] [--max-packets 500000] [--share-safe] [--no-date] [--time-resolution 10] -o ~/wire-signatures/walk-wall-halcyon-1.jsonl

# 3. Look at one run.
mise run wire -- show ~/wire-signatures/walk-wall-halcyon-1.jsonl

# 4. Delete the capture.
rm ~/wire-captures/walk-wall-halcyon-1-<time>.pcapng
```

`-o` must be outside every git work tree: `reduce` refuses a folder inside one (it judges a link by where it leads, as `capture --dir` does), so a relative `-o` under `mise run` (which runs from the repository root) is refused. The signature is written to
`<output>.part` first, created mode 0600 from its first byte, and renamed to the output when it is complete, so the signature is mode 0600 too. An existing `<output>.part`, or a link of that name, is refused and never followed or deleted (a leftover of an
interrupted run is deleted by hand). **Ctrl+C leaves a valid `.part`**: the header and the records written so far, all relative and holding nothing the finished signature would not; delete it before running again. The capture is read twice, and if it changed between the reads
(something is still writing to it) `reduce` says so, writes nothing, deletes its `.part` and exits 2. Exit codes: 0 done, 1 failed or refused (a bad capture, an output in a work tree, an existing `.part`), 2 a bad command line or a capture that changed while it was reduced.

For a `halcyon` grid, `--halcyon-commit` defaults to the commit of **the Halcyon work tree the tool itself is in** (found by `Halcyon.slnx` and `.git` above the tool), never to the `HEAD` of the directory it is run from,
which may be another repository; a tool that is not in a Halcyon work tree refuses and asks for `--halcyon-commit`. Capture files (`*.pcap`, `*.pcapng`) are ignored by git, as a second line behind the directory check.

`capture` runs `dumpcap` if it is on the `PATH` and `tcpdump` if not, with the filter `udp port <port>`, and writes `<scenario>-<grid>-<run>-<UTC time>.pcapng` (`.pcap` when it had to use `tcpdump`,
which writes classic pcap). `reduce` reads either format. Scenario and grid labels are lower-case letters, digits, `.`, `_` and `-`; a label is written into the signature, so nothing else is accepted.

`show` prints the header, the phases between markers, the messages by name and direction (count and bytes), the reliable share, resends and repeated sequence numbers, and the own avatar's update cadence.

## The marker convention

A marker is a line of chat on **channel 7041** (ADR 0041's number plus 7000) that matches `mark <name>` with `<name>` made of `a-z`, `0-9` and `-`, up to 32 characters. The owner types
`/7041 mark walk-start` on a manual run; the driver of the later stages sends them. The reducer keeps exactly such a line, from the viewer, and writes it as a marker record after its packet. **Every other chat, on any
channel, is a length.** The same text on channel 0 or 7042 is not a marker. Phases are the spans between markers; the span before the first marker is `(start)` (in brackets, so that no marker, which is lower-case letters, digits and hyphens, can be called that: a marker named `start` is a phase of its own). **The marker line is public chat**: `/7041 mark NAME` is said on channel 7041 in the owner's own region like any line typed there, so a script within chat range that listens on 7041 hears it. Use a generic marker name (no name of a person, an object or a place), and run a scenario where nobody else's scripts are listening on that channel, or accept that they may hear the names.

## What a signature is

JSON lines. The first line is a header; every other line is a packet or a marker. The schema is closed: the writer checks every string against the pattern of its slot and refuses to write one that does not fit, so a
fault in the reducer stops the run instead of leaking. The records are written as they are produced and the signature is never held in memory (below, "Memory"). Schema 4 (this one) added the viewer's own update record (`vrec`) and the header's `incomplete`; schema 3 had changed what positions and sequence numbers mean (below). A signature of another schema is refused by the reader and by `show`, never half read.

| Line | Fields |
| --- | --- |
| header (`k` is `header`) | `schema` (4), `scenario`, `grid`, `run`, `tool`, `viewer` (the build, or `unknown`), `halcyon` (the commit for a Halcyon run, `none` otherwise), `date` (the capture's start **as a date only**, `unknown` with `--no-date`), `share_safe` (true for `--share-safe`), `tres` (the resolution of `t` in milliseconds, 0 for microseconds), `positions` (always `relative-per-circuit`: see `own`), `packets`, `skipped` (corrupt, truncated or not UDP), `fragments`, `decodefail`, `othercircuits` (circuits beyond the first: neighbour regions), `othertraffic` (datagrams not to or from the viewer's port), `overlimit`, and `incomplete` (only when the driver could not finish the run: a code of the closed set `stopped`, `step-failed`, `timeout`, `refused`, `viewer-gone`, `unsupported`, `flooded` or `interrupted`) |
| packet (`k` is `pkt`) | `t` (microseconds since the first packet), `dir` (`in` to the viewer, `out`), `circ` (numbered in order of appearance; the address and port are never written), `seq` (**relative**: the sequence number minus the first one seen on that circuit in that direction; it can be negative when an acknowledgement or a resend names a number before the capture began), `rel`, `res`, `zc`, `acks` (the number appended), `size` (wire bytes; absent in a share-safe signature for some messages), `name`, `num` (the message number, only when `name` is `?`), `acked` (the sequence numbers the packet acknowledges, appended or in a `PacketAck`, relative to the first number of the other direction), `shape`, and `own` |
| marker (`k` is `mark`) | `t`, `name` |
| own origin (`k` is `ownorigin`) | `t`, `circ`: the next packet's `own` position starts a new origin (see `own`) |
| viewer update (`k` is `vrec`) | what the viewer did with one update of the owner's own avatar (below, "The viewer's own record"): `t`, `rseq`, `pid`, `kind`, `stale`, `dil`, and `vel`, `acc`, `rot`, `pos`, `pred`, `corr` where it holds them, `org` and `snap` when true. Numbers and booleans only: there is no string in it |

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
and **`pos` is relative to the owner's first own position of the stay on that circuit**: the first sample of a stay is `[0,0,0]`. A stay begins when the owner's local id is learned on a circuit (or is a new one), and a local teleport (`TeleportLocal`) begins a new one on the
same circuit. An `ownorigin` record goes in the stream, just before the packet, at every new origin, so the circuit that carries `own` changes visibly. The first sample is a home or a landing point, a sky platform's height names a place, and across a border the difference
between two origins would be the region's width, so no origin is shared between circuits and **positions are comparable only within one circuit index and one origin**: the comparer needs differences within a stay, and `show` measures distances inside one origin only.
Another avatar's or object's block in `ObjectUpdate`, `ImprovedTerseObjectUpdate`, `ObjectUpdateCompressed`, `ObjectUpdateCached`, `KillObject` and `AvatarAnimation` keeps only its alias, kind, flags and size
(`o` entries); `CoarseLocationUpdate` keeps counts only; the `VisualParam` block of another avatar's `AvatarAppearance` keeps its block count and nothing of the values (how many are set and how many differ would be a fingerprint of the avatar's shape).
The owner's own local id is learned from the inbound `ObjectUpdate` (or `ObjectUpdateCompressed`) avatar whose full id is the agent id, per circuit, and the owner is in one region only, so **at most one circuit holds it at a time**: learning it on one circuit forgets it on every other, and an
`AgentMovementComplete` on any circuit forgets it on all of them. It is also forgotten when the owner leaves a region (`KillObject` of it, `DisableSimulator`, and `TeleportFinish` and `CrossedRegion` if they were ever seen: they travel on the event queue and never appear in a UDP capture, which is why the two rules above exist).
A region reuses its local ids, so a block under the old number afterwards is somebody else's. `own` needs an inbound avatar block (the agent flag).
**The order of `AgentMovementComplete` and the owner's full `ObjectUpdate`.** On the login path Halcyon sends `AgentMovementComplete` first and the owner's full update after it, so `own` is there from the start. Second Life may send them the other way round; the arrival then forgets the id that the update had just taught, and there are no `own` samples until the owner's
next full update. That loss is harmless and never a leak. The order was **not verified** for a crossing into a neighbour that already holds a child-agent update for the owner; and a grid that sends the owner's full update on a neighbour's circuit while the owner is still in the first region makes `own` follow the update, so samples on the first circuit are lost until its next full update.

### The viewer's own record (the second record kind)

A capture cannot see what the viewer *did* with a packet. The patched viewer can (its `record` events, "The contract" below), and the driver merges them into the signature: one `vrec` line for each update of the **owner's own avatar** that the viewer applied or dropped. Never another avatar or object.

- **Relative, like `own`.** The event carries the position in the region's frame and the wall clock. The driver turns it into a record **before anything is written** (`ViewerUpdateTracker`), so no absolute position and no absolute time is ever in the driver log or the signature. A **stay** begins with the
  first update the viewer applied, with every change of `region_seq` (the viewer's count of circuit changes: a teleport or a crossing, when the positions are in another region's frame and the prediction is the old frame's) and after a snap. The first record of a stay carries **no position** (`org`); the following ones carry `pos` and `pred` minus that
  first position, and `corr`, the length of `pos - pred`, which the viewer measured. A correction of more than 5 m, or a move of more than 5 m from the update before, is not a correction but a teleport, a seat or a change of frame (a seated avatar's position is in the seat's frame, so a seat within 50 m of a region corner would otherwise write the stay's own origin and the distance from the corner): it is written as a `snap` with no number at all (the length of a jump is where the owner went), and the next record begins a stay. A walk's correction is metres at most, so a correction is a number only below that bound. A **stale** update (the viewer dropped it) carries no number but
  its flags. `pid` is the packet number relative to the first of its `rseq`; the numbers are per circuit and grow with the session's age, as `seq` does.
- **Placed by the capture's clock.** The event is stamped with the wall clock (`t_us`, `CLOCK_REALTIME`, microseconds); the capture's timestamps are the same machine's clock. The reducer subtracts the **wall time of the capture's first packet**, which it never writes, and writes `t` as microseconds from it (and quantised to `--time-resolution`
  like every `t`). The markers check the two clocks: `reduce --driver-log` sets each marker the driver sent against the same marker's packet in the capture and prints how far apart they are (a few milliseconds is the driver's pipe and the viewer's frame; more than two seconds, or a negative lag, means the two were not one machine's clock, and it says so). A record more than five seconds outside the
  capture's span is of another run and is dropped and counted.
- **`--share-safe` keeps them**: they are the owner's own avatar's and relative, and `--time-resolution` quantises their times like every other. They are not a fingerprint of a region (no object, no size, no count of others), but the corrections and snaps say how the owner moved, which a signature that leaves the machine already says through `own`.
- **Bounds.** A record is a few hundred bytes. The tracker drops (and counts) an event whose numbers no avatar has: a time dilation outside 0 to 2, a position beyond 20 km, a velocity beyond 2 km/s, a negative packet number; and the line writer, which refuses a number beyond a million, can then never be reached by the viewer's input, and if it is, the record is one more bad event and never the end of the run. The reader refuses a line that is not the closed shape (a string, a vector of the wrong length, a number beyond a million, **a key that is not one of the record's**) whole, as it does every line.
- **The join is on the clock.** The record is placed by the capture's clock (the bullet above), not by the packet sequence number (ADR 0041's decision text first said so; its correction note says the clock). A run writes at most 200,000 records; past that the collector stops and the run is marked incomplete (`log-limit`).
- **The comparer's section "Viewer updates"** compares the updates applied (a rate, or a count in a short phase), the share found stale, the viewer's corrections (the shares above 0.1 m and 0.5 m, the 95th percentile and the largest), the snaps, the circuit changes and the mean time dilation. A run without the record (Second Life without the patch, or a run with `record` off) is **not comparable** in this section and never a
  difference.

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
does not know is treated the same way. A test fails when a new LibreMetaverse release adds a field *type*. A field a release merely **adds** is closed by default and appears nowhere, so it changes nothing and fails nothing; what the golden file below catches is an allowlisted field that was removed or renamed, a changed type, and a new library version.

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

The list below is the only place the **value of a message field** is written (with the object-entry table after it, and the owner's own decoded update, `own`). It is the code's `FieldPolicy.Allowlist` (37 entries, and the seven object-entry numbers after it), held equal to this table by a test. An entry is added
only with the owner's say, with its reason written here and in the code. Two things are not on it that the comparer (stage B) did not need, and are left to the owner: the throttles (a byte field, so a length only) and the economy values. Entries whose value is a counter of the session are written **relative** (the reason says so).
A golden file next to the tests (`Golden/numbers-written.txt`) lists the result by message, block, field and type, with the LibreMetaverse assembly version on its third line, so that **a text diff of it, line by line,** shows an allowlisted field that a release removed or renamed, a field whose type changed, an entry added here, and a new library version.
It does not show a field a release adds (see above), and it is not a count: it is compared as text.

**Other numbers that are written, and what they are.** The table below is not the only number in a signature: `n` (block counts), `set` and `d` (how many blocks have a field set, how many values it took, for a number that is not on the allowlist or an id), `len`
(byte lengths), `size`, `t` (times), `seq` and `acked` (relative), the circuit index, the header counters, and for the *owner's own* `AvatarAppearance` the `set` and `d` of its byte-valued `VisualParam` block (another avatar's keeps its count only).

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

**The viewer's own update record is a class of written number of its own.** A `vrec` line (the second record kind, "The viewer's own record" below) writes `rseq` (the circuit-change count), `pid` (the packet number, relative to the first of its `rseq`), `dil` (the time dilation the viewer received, 0 to 2), `vel`, `acc` and `rot` (the own avatar's velocity, acceleration and orientation as the update gave them: `rot` is an **absolute orientation**, as `own` already writes one, and not a position), and, only inside a stay and only below the 5 m bound, `pos` and `pred` (the applied and the predicted position minus the stay's first position) and `corr` (the length of their difference).
None of them is an absolute position, a time of day or an id; `pos`, `pred` and `corr` are never written after a frame change (a snap carries none). **This class exists by the owner's approval of the viewer's own update record (ADR 0041, option E; their words on 2026-11-22: "reduce the human labor as much as possible"), and is marked for the owner's explicit confirmation of the list above.**

The per-object entries of the object messages (`o`: kind and flags) are the one other place a number of a message is written. The three `Data[n]` rows are one byte read out of a byte field (the field itself is only a length everywhere else): the state byte and the agent flag of a terse block (the
agent flag is written only as kind 47, the avatar, or nothing) and the PCode of a compressed block:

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

## Comparing two runs

`halcyon-wire compare` puts two **closed signatures** side by side: a Halcyon run with a Second Life run, or any two runs, by scenario. It works on signatures only (never a capture), and **reads the content of no file but the two it is given** and writes
no file but the report (through `<output>.part`), when asked. It is a function of the two files: no network, no process, no other file's content. What else it does, so that nothing here is a surprise: it asks the file system what kind of file each input is (a regular file; a named pipe, a device or a directory is refused before it is opened, because a pipe would block it), it
resolves the symbolic links of the input and output paths (so that a link cannot hide the same file, or a work tree), it looks at every directory above the output's folder for a `.git` (to refuse a report inside a work tree), and it creates the output's folder.

### End to end

```sh
# 1. On each grid, attended (below): capture, with the scenario's markers typed or sent as the scenario says.
mise run wire -- scenario show walk-wall          # what to do, step by step, and what to look at
mise run wire -- capture --scenario walk-wall --grid halcyon --run 1 --dir ~/wire-captures

# 2. Reduce, with the viewer build named (a generic label: see "Before you share a signature"). Delete the capture afterwards.
mise run wire -- reduce ~/wire-captures/walk-wall-halcyon-1-<time>.pcapng --scenario walk-wall --grid halcyon --run 1 --viewer-build patched-7.3.0 -o ~/wire-signatures/walk-wall-halcyon-1.jsonl
mise run wire -- reduce ~/wire-captures/walk-wall-sl-1-<time>.pcapng      --scenario walk-wall --grid sl      --run 1 --viewer-build patched-7.3.0 -o ~/wire-signatures/walk-wall-sl-1.jsonl
rm ~/wire-captures/walk-wall-*-<time>.pcapng

# 3. Compare. -o goes outside every work tree; without it the report goes to the terminal.
mise run wire -- compare ~/wire-signatures/walk-wall-halcyon-1.jsonl ~/wire-signatures/walk-wall-sl-1.jsonl --scenario walk-wall -o ~/wire-reports/walk-wall.md
```

`--scenario NAME` says which scenario you mean: both signatures must say it, or the comparison is refused (exit code 2). Without it the two headers need not agree: the report then warns that they are different scenarios and pairs the phases by marker name.
The report file is created mode 0600 from its first byte, written to `<output>.part` (created with `CreateNew`: a name that exists, or a link, is never followed or overwritten, whatever happens between the check and the create) and renamed when complete, is **refused inside a git work tree**, and never replaces a signature it was given. **A `.git` anywhere above the folder makes it a work tree, your home directory included**: with a dotfiles repository in `~`, `~/wire-reports` is refused with the work-tree message, and the answer is a folder outside any git work tree. An `-o` that is a hard link to an input is not detected (it is a second name of the same file), and is harmless: the rename replaces the name `-o` with the new report and leaves the input's content as it was (a test holds it). A signature with another schema, a truncated or damaged one, one with a line outside the closed schema, or one beyond the
reader's limits (below) is refused with a fixed sentence that does not repeat anything from the file.

The comparer has one signature per side. To compare several runs, compare them in pairs; the report states the run number of each side.

### What it compares

The markers give the **phases**: the span before the first marker is `(start)`, and each marker begins the next one (a marker name used twice is numbered, `walk`, `walk#2`). Phases are paired by name. When both signatures have markers, every phase they share is compared; a phase on one side
only is listed as not comparable. When one of them has no markers, or neither has, only the whole run, `(run)`, is compared, because a `(start)` that is the whole run set beside the first span of a marked one would compare two different things. The whole run is compared as well as the phases. **When both signatures have markers and not one marker is in both** (the two were made from different scenario files, or the markers were typed differently), only the whole run could be compared, and that is not the comparison of a scenario: the verdict is `not comparable`, the exit code 2 and the report (still written) says why; a difference of the whole run is still reported as a difference (exit 1).

Each phase is compared in these sections (`Sequence` only in the phases whose name starts with `login` or `tp`, and, for a scenario named so, in the whole run and in `(start)`):

| Section | What it compares |
| --- | --- |
| Messages | per message name and direction: which appear on one side only (listed first), the count or rate, and the mean size. A message that occurs at most five times on both sides is an event and is compared as a count; one that streams is compared as a rate per second; a phase under a second is compared as counts |
| Sequence | the order in which the messages first occur, with the time from the start of the phase, as a diff of the two orders. Two messages that swap places within 50 ms of each other on both sides are one burst |
| Timing | the acknowledgement time of the reliable packets, **keyed by circuit and direction** (sequence numbers are relative per circuit and direction since schema 3, and a resend reuses the sequence number, so the time runs from the first send), the reliable packets that were never acknowledged, and the time from a request to its response for the request and response pairs of the UDP side (the table is in the tool: `ResponsePairs`) |
| Own avatar | the cadence of the own avatar's updates (mean, median, 95th percentile and longest gap), the viewer's corrections, stalls, the reported speed, the path covered, the glides, and the animations the region started for the owner, by name |
| Viewer updates | what the viewer did with each update of the owner's own avatar (the second record kind, only in runs with the patched viewer and the driver): the updates applied and the share found stale, the viewer's own corrections (shares above 0.1 m and 0.5 m, 95th percentile, largest), snaps, circuit changes and the time dilation it was told. A run without the record is not comparable here |
| Input | every movement key's presses and the drops between them (an input stutter), and every `SetAlwaysRun` with its value and time |
| Reliability | the reliable share, resends and repeated sequence numbers of each direction |
| Shape | per message, the fields set on one side and at their default on the other, and the constants that differ. A field that is absent means its default (0), so a field written in only some packets is not a constant |

**The own avatar's positions are relative per origin** (see "What a signature is": an `ownorigin` record marks every new origin, and each stay on a circuit has its own). The comparer therefore **never pairs two updates of different origins or circuits**: the extrapolation error, the stalls
(which use time only), the speed ratio and the path are measured inside one origin, and the report says how many origins each side has.

**The extrapolation error** is the viewer's own measure of a correction: where the viewer's extrapolation of an update puts the avatar when the next one arrives, against where that update lands. With `p`, `v` and `a` the position, velocity and acceleration of an update and the
time dilation of its packet, `dt = (t1 - t0) * timeDilation0`, the viewer's step is `pos += (vel + 0.5 * (dt - 1/45) * acc) * dt`, so the prediction for the next update is `p0 + (v0 + 0.5 * (dt - 1/45) * a0) * dt`, and the error is the distance from the next update's position to it. A viewer applies each
update at once with no smoothing, so this distance is the correction a person sees. The report counts the pairs above 0.1 m and above 0.5 m (the viewer's own snap threshold) and lists the largest ten with their time from the start of the phase and the relative sequence number of the update that landed.
**Velocity consistency** compares the speed the update reports with the one the positions imply: the viewer paces the walk animation from the reported speed, so a low ratio while moving is a glide.

### How to read the report

- **The first line**, `Verdict: ...`, is the worst of everything compared (below), then the counts of tolerable differences, differences and what was not comparable.
- **Runs** is the two headers side by side: grid, scenario, run, **viewer build**, Halcyon commit, tool, schema, share-safe, time resolution and every counter of the reducer (skipped, fragments, decode failures, other circuits, other traffic, packets over the limit). A run with many decode failures or a packet limit that was hit is a worse comparison.
- **Warnings** state what the comparison could not take for granted: the viewer builds differ (or are unknown), a signature is share-safe, the time resolution differs, the two Halcyon runs were taken against different commits, a signature holds records of a kind this comparer does not read, a record is earlier than the one before it, packets carry a name that is not a library message
  name (they are counted together as `(unrecognised)` and the name is never printed), the reduction stopped at its packet limit, a round trip beyond 1000 ms or a difference of the round trips capped at it, records that came before the header, and that no marker is in both signatures. **The header of the report also carries a line `this report is not safe to share: <why>` for each reason** (a signature that is not share-safe, times finer than 10 ms; see "Privacy of a report").
- **Round trip** is the viewer's own measure of the network: for each reliable packet it sent, the time to the first packet that acknowledges it. It is printed before every other timing because every timing is to be read beside it. **A response time** (a request the viewer sends and the region answers) holds the network once, so **each side's own median round trip is taken off its response
  times and the two server times are compared** (never below zero, with the usual tolerance); the measured times and the round trips are in the finding's note. A time that never left the viewer (the region asks, the viewer answers) has nothing taken off. **The first occurrence of a message that
  arrives** is compared with **the difference of the two medians added to its tolerance**, since the network's delay is in the time the viewer sees it; the time of a message the viewer sends is not widened. The difference is never more than 1000 ms (`NetworkAllowanceCapMs`), and a round trip of more than that is not taken off a response time:
  the report warns and compares as measured, because a round trip of a second is a broken network and excuses no difference. (Widening every tolerance by the difference, in both directions, once hid a server five times slower behind the slower network.) The acknowledgement times themselves are compared as they are.
- **Phases** is the table of phases with their packet counts, length in seconds and verdict. Then, for each phase that has anything to say, the sections: a table of what was not the same (what, A, B, verdict, note), and how many comparisons were the same and are not listed. A list is cut at 25 rows (a shape list at 100), and a last row says how many were not listed and the worst verdict among them.
- **Classification** is the ADR's line for you to fill in for each difference: *by design* (cite the ADR), *viewer behaviour* (the same on both grids, or explained by the viewer's own record), *network* (explained by the round trip) or *candidate defect* (read the code that produced it; the standing rule decides).

A difference is a lead, never a verdict on the code. The report is deterministic: the same two signatures give the same bytes (no date, no path, no tool version of the machine).

## The verdicts

| Verdict | Meaning | Exit code |
| --- | --- | --- |
| same | nothing differs, or only by less than the measurement can resolve (equal numbers) | 0 |
| tolerable difference | a difference within the tolerance of the threshold table below: noted, not a lead | 0 |
| difference | a difference beyond the tolerance: a lead into the code, the viewer or the network | 1 |
| not comparable | the two signatures do not both hold what this comparison needs (a share-safe signature, no markers on one side, no own updates, a time resolution too coarse): listed, and never counted as a difference | 2 only when nothing at all could be compared, or when both have markers and no phase is in both (the whole run alone is not a comparison of a scenario) |

Exit code 0 is same or tolerable differences (every comparison made was within its tolerance). Exit code 1 is one difference or more. Exit code 2 is a refusal: a signature that cannot be read, a schema this tool does not read, a scenario that is not the one asked for, a report that
would be written inside a work tree or over a signature, or two signatures with nothing in common to compare (including two that both have markers and share none: an unpairable comparison does not read as "same" and exit 0, which a script takes for success; the report is written all the same). The verdict of a section, of a phase and of the run is the worst of its comparisons; "not comparable" never makes a verdict worse, it only says what was not compared.

## The thresholds

Every threshold is in one block of the tool (`Compare/Thresholds.cs`), and this table is held equal to it by a test. A number is the same when equal, a tolerable difference when it differs by no more than the larger of an absolute amount and a fraction of the larger of the two (and, for timings, the coarser time
resolution of the two signatures, and for the first occurrence of a message that arrives the difference of the round trips, at most the cap below; a response time is compared as the server time, each side's round trip taken off), and a difference beyond. The values are judgements about what two runs of one viewer on one grid differ by anyway; they are to be tuned from the first real comparisons, and changing one changes
the verdict of a report and never the numbers in it.

| Threshold | Value | Reason |
| --- | --- | --- |
| `EventMaxCount` | 5 | a message seen this often or less on both sides of a phase is an event (a login step, a chat line), not a stream: it is compared as a count, because a rate over a phase whose length the owner chose by hand would be an artefact |
| `EventCount` | 1 messages | a single message more or less is a race at the edge of a phase; two is not |
| `ShortPhaseSeconds` | 1 s | a rate over less than a second is a count of two or three packets divided by almost nothing |
| `ShortPhaseCount` | 25 % or 2 messages | in a short phase a count may move with where the owner's keystroke fell |
| `Rate` | 20 % or 0.5 messages/s | the same viewer on the same grid varies by about a fifth in a streaming message's rate from the load of the region and the frame rate of the viewer |
| `MeanSize` | 10 % or 8 bytes | a message's size follows its content (object counts, name lengths) and the content of two regions is never equal; a tenth keeps the layout, a different encoding is far beyond it |
| `BackgroundOneSidedMax` | 3 | PacketAck, StartPingCheck and CompletePingCheck exist or not by the timing of a run; one to three of them on one side only is noise, more is a difference |
| `OrderWindowMs` | 50 ms | two messages that arrive within 50 ms of each other on both sides are one burst, and a region may send a burst in any order |
| `FirstSeen` | 50 % or 100 ms | the time of a first occurrence follows the network, the region's load and the owner's hand; half again, or a tenth of a second, is the spread of repeated runs; for a message that arrives, the difference of the two round trips is added (at most NetworkAllowanceCapMs) |
| `AckMedian` | 50 % or 20 ms | the median acknowledgement time is the viewer's own round trip, which measures the network: it is compared as it is, and each side's round trip is what is taken off its response times |
| `AckTail` | 100 % or 50 ms | the 95th percentile of the acknowledgement time swings with the network far more than the median does |
| `Response` | 50 % or 50 ms | the server time (the response time less that side's own round trip, never below zero): a region needs time to answer a request (a database read, a lookup), and that time varies by about half from one run to the next |
| `NetworkAllowanceCapMs` | 1000 ms | the most the difference of the round trips may widen a first occurrence by, and the largest round trip taken off a response time; a round trip of a second or more is a broken network and says nothing about the grid, so the report warns and compares as measured |
| `StallGapMs` | 250 ms | a gap of a quarter of a second between two own updates while the avatar moves is visible as a stop; the viewer's extrapolation covers shorter ones |
| `CorrectionSmall` | 0.1 m | a correction of a tenth of a metre or more is visible at the avatar's size |
| `CorrectionSnap` | 0.5 m | the viewer's own snap threshold: it counts a jump above this as a position snap |
| `PhysicsStep` | 1/45 s | the region's physics step, which the viewer's extrapolation formula subtracts from the elapsed time |
| `MovingSpeed` | 0.5 m/s | below half a metre a second the avatar is standing, and a ratio of two speeds near zero says nothing |
| `GlideRatio` | 0.5 | the viewer paces the walk animation from the reported velocity; when the avatar moves at under half of that speed the feet slide |
| `IntervalMean` | 20 % or 5 ms | the mean and the median gap between own updates differ by about a fifth between two runs of one grid, from the region's frame rate and the avatar's state |
| `IntervalTail` | 50 % or 20 ms | the 95th percentile and the longest gap are single events and spread more |
| `Speed` | 10 % or 0.2 m/s | walking speed is set by the grid and the avatar, and ten per cent is more than the rounding of the encoded velocity |
| `Distance` | 10 % or 0.5 m | the path the avatar covers in a phase depends on when the owner pressed and released a key; half a metre is a step of the timing |
| `CorrectionShareSmall` | 50 % or 0.05 of the pairs | a count of corrections is a share of the pairs, because two runs have different numbers of updates |
| `CorrectionShareSnap` | 50 % or 0.02 of the pairs | snaps are rare on a healthy grid, so the absolute allowance is small |
| `StallCount` | 1 stalls | one stall in a run is a hitch of the network; a second is a pattern |
| `GlideShare` | 50 % or 0.05 of the moving pairs | a few glides at a start or a stop are in the encoded values, a share beyond that is the region |
| `CoarseTimeMs` | 50 ms | when either signature was reduced with a time resolution of more than 50 ms, a quantum is most of a frame and the cadence cannot be compared |
| `ShareTimeResolutionMs` | 10 ms | a report is shareable only when both signatures were reduced with a time resolution of at least 10 ms: finer times show the viewer's frame rate (the spacing of the own updates) and the owner's network path (the round trips), and the report prints both at 0.1 ms |
| `ShortDropMs` | 300 ms | a movement key up for under 300 ms between two presses is an input stutter (for example a key path that sends release-and-press pairs), not region behaviour |
| `DropCount` | 1 drops | one dropped key press can be the owner's own |
| `SpanCount` | 1 spans | a movement key's number of presses is the scenario's; one more or less is the owner's hand |
| `ReliableShare` | 0.05 of the packets | the share of reliable packets in a direction is set by which messages are sent and is steady to a few per cent |
| `Resends` | 25 % or 2 packets | resends follow packet loss, which a network gives and a grid does not |
| `ViewerStaleShare` | 50 % or 0.02 of the updates | the viewer drops an update whose packet is older than one it applied; on a healthy circuit it is rare, so the absolute allowance is small and a share beyond it is reordering or resending |
| `ViewerCorrectionTail` | 50 % or 0.05 m | the viewer's own correction at the 95th percentile and its largest are single events of the run, and spread by half between two runs of one grid |
| `ViewerSnapCount` | 1 snaps or circuit changes | one snap or one crossing more or less is the owner's hand; two is the grid |
| `ViewerDilation` | 10 % or 0.05 of the dilation | the region's time dilation as the viewer is told is steady to a few per cent on a healthy region |
| `ListCap` | 25 | rows of one list in the report (a shape list holds 100): a list is as long as the capture is, so the rest is one row that says how many and carries their worst verdict |
| `ShapeListCap` | 100 | rows of the shape list of a phase: a message has dozens of fields and two runs differ in many of them, so the list is longer than the others, and the rest is one row that says how many |
| `LargestCorrections` | 10 | the largest corrections a phase lists, with their time and sequence number: enough to find the event in the capture |
| `MaxSequenceNames` | 300 | the order of first occurrences lists at most this many messages of a phase (the library has a few hundred; a real phase has dozens); a phase with more says how many were left out |
| `ZeroSpeed` | 0.01 m/s | a reported horizontal speed at or under a centimetre a second is a standing avatar (the encoded velocity's step is 0.004 m/s): a gap in its updates is not a stall |
| `EqualWithin` | 0.000000001 | two numbers closer than this are the same (floating-point noise of a quotient), whatever the tolerance |
| `MaxRecords` | 2000000 | the most records (and lines of a kind the reader does not know) a signature may hold: four times the reducer's default limit of 500000 packets, so a signature the reducer wrote is always read and a file that is only long is not |
| `MaxLineChars` | 1048576 | the longest line, in characters: a line the reducer writes is a few kilobytes, so this is two orders above it, and a line that never ends cannot fill the memory |
| `MaxBytes` | 384 MiB | the most characters of a signature the reader takes: about twice the 200 MB a reduce at its default limit writes for a walking scenario. It bounds the time (about a minute for a file this size); the memory is bounded by the record and key limits |
| `MaxPhases` | 200 | the most phases (markers): a scenario has a dozen, and every phase holds a set of fields of its own |
| `MaxShapeKeys` | 500000 | the most distinct (phase, message, block and field) keys the comparer keeps of one signature: a few tens of megabytes at the limit, where a file that pairs every block with every field of the library in every phase would need gigabytes (only the pairs a message really has are accepted at all) |

The limits of the reader are in the same block, with their reasons (the last rows of the table): a signature of more than 2,000,000 records (a line of a kind the reader does not know counts as a record), a line longer than 1,048,576 characters, a file of more than 384 MiB, more than 200 phases or more than 500,000 distinct (phase, message, field) keys is refused, with a fixed sentence and without reading further. A damaged line stops the read where it is. The limits are an argument of the reader, and a test reaches each one with a small input and the one just inside it.

### Memory of a comparison

The comparer reads a signature a record at a time and keeps a few words of each packet and, per phase, one small record per field a message really has (a block and a field are accepted only as a pair the message's own class holds, and each key is one shared string), so what a signature costs follows its packets and not its file. Measured (`ReaderLimitTests`, run by name): a signature at the reducer's default limit of 500,000 packets, a fifth of them own updates, is
kept in **66 MB** (the process peaked near 240 MB while reading it, about nine seconds); the most a file within the limits can cost is about **390 MB** kept (1.2 million records, every one an own update: a 384 MiB file holds no more), and two signatures are held together. A hostile file that pairs every block with every field of the library in twenty phases, 130 MB of it, is kept in one megabyte; before the pair check and the key limit a file of that kind, 300 MB of it, took 1.5 GB for one signature (about five times the file).

## What is and is not comparable

- **A share-safe signature** (`reduce --share-safe`) does not hold the packet sizes and the fields, block counts and object lists of the avatar and object messages (and the lengths of the terrain, overlay and handshake). The comparer compares **only what both signatures hold**: the sizes of such a message are listed as not comparable, a missing field of such a message is **not** taken for a
  default (it says "not held by A"), and everything else (the names, counts and timings of messages, the own avatar's movement, the control flags, the animations, reliability) is compared as usual. The report warns which side is share-safe. **A `share_safe` header is the reducer's word, and the comparer checks it against the records:** a signature that says it is share-safe and holds a packet size, a block count, a field or another's object entry of a message that `--share-safe` strips is refused as mislabelled (a comparison would otherwise take a dropped field for a default and hide a real difference). It cannot check the other way: a full signature labelled share-safe, with nothing of the kind in it, only compares less.
- **Time resolution.** A signature reduced with `--time-resolution MS` has every time in multiples of MS milliseconds. Every timing tolerance is widened by the coarser of the two; above 50 ms the cadence of the own updates is not compared at all. The reader takes a header's time resolution only from 0 to 10000, the range `reduce` writes (a header that says more would widen every tolerance and switch the cadence off), and no number of the file is cast down to a smaller one: a number out of range refuses the line (a header's: the whole signature) instead of wrapping into another value.
- **Origins and circuits.** Positions are compared inside one origin of one circuit only (above). A teleport or a crossing shows no jump in a signature; the comparer never invents one.
- **Markers.** A phase exists only where a marker begins it, so a run whose markers were typed at other moments has other phases. Compare runs made from the same scenario file; a phase on one side only is not comparable.
- **Viewers.** The report's header carries the viewer-build label of both runs and warns when they differ. See "Calibration" below.
- **The Halcyon commit** of a Halcyon run is in the header; the report warns when the two Halcyon runs were taken against different commits. It does not look at the repository, so whether a run is of the *current* commit is for you to check against the commit in the header.
- **HTTP.** A signature holds UDP only (see "What a signature cannot see"): a difference in what arrives over the event queue or a capability is not here.
- **A file that was cut** is detected when the header counts more packets than the file holds, and not otherwise: a cut at a line boundary that removes only marker or origin lines (which the header does not count) reads as complete, and a signature carries no trailer that would say so. A record that comes before the header is counted and left out, with a warning.
- **Records of a kind this comparer does not read** (a later schema's) are counted and left out; everything else is compared. A schema other than 4 is refused, because positions and sequence numbers changed meaning between schemas.

## Privacy of a report

**A report holds no more than the two signatures hold**: the labels of their headers (scenario, grid, viewer build, Halcyon commit, marker names, each restricted to its alphabet by the reader), names of LibreMetaverse's messages, blocks and fields and of the viewer's built-in animations (a name that is not one of those is
counted as `(unrecognised)` and never printed, because a signature file is untrusted input and its slot patterns alone would still let an identifier through), numbers derived from the two signatures (counts, rates, sizes, times, distances), and fixed sentences. It prints no position of the own avatar (only distances,
speeds and corrections), no date and no path. The canary test (`ComparerCanaryTests`) holds this: a hostile signature, and a hostile pair of signatures, made from the canary capture, with every seeded value put into every slot the closed schema allows and into the keys and record kinds it does not read, makes a report with none of them; a comparer that printed the
names the file says (a mutant) is shown to leak; and a signature that a slot's pattern refuses is refused whole.

**A report is not shared more freely than its signatures, and is as sensitive as its most detailed one.** It names both grids' labels, the viewer builds, the commit and the markers, and its counts, sizes and timings carry what a signature's do: it prints the mean size of a message from whichever side holds it, the constants of a field, and the round trips, update intervals and phase lengths at 0.1 ms. So a report made from full signatures is not location-anonymous either, and **a report of one full and one share-safe signature carries the full one's sizes and constants and must not be shared**. **Both signatures must be reduced with `--share-safe` and with `--time-resolution 10` (or coarser) before the report that compares them is shared**, and with generic labels (above). The report says so itself: whenever either signature is not share-safe, or has times finer than 10 ms (`ShareTimeResolutionMs`), the header of the report carries a plain line `this report is not safe to share: <why>` for each reason (and `compare -o` prints the same lines on the terminal). The absence of such a line is not a promise of anonymity: a share-safe signature is still reduced from a capture of a real session, and a report is read before it leaves the machine. Share a report privately. The report file is created 0600 and refused inside a work tree, like a signature.

## Calibration: two viewer builds

A signature from a stock Firestorm 7.2.5 release (a passive capture, markers typed by hand) and one from the owner's patched 7.3.0 build with the driver are **different viewers**: their update cadence, their input pattern and their message mix can differ for the viewer's own reasons. The report's header carries the viewer build
of both runs (give `--viewer-build` to `reduce`: `stock-7.2.5`, `patched-7.3.0`, generic labels) and warns "the viewer builds differ" when they do, or that a build is unknown when `--viewer-build` was left out. To know how much of a difference is the viewer's, take `idle-60` and `walk-flat` on one Halcyon grid with both builds,
reduce them and compare: whatever differs between those two is the viewer's own, and is the floor under any grid comparison made with the two builds. The calibration is optional (the automated runs use the patched build alone), but a comparison that mixes the builds must say so, and the report does.

## The scenario kit

A scenario is a file in `tools/Halcyon.WireCompare/scenarios/`, embedded in the tool: its name, purpose, grids, expected duration, cache state, viewer settings, prerequisites, course pieces, whether it needs a second avatar, whether it leaves the test space, the **steps** in a closed vocabulary, the **manual procedure**, and
what to look at in the report. `halcyon-wire scenario list` and `halcyon-wire scenario show NAME` print them. A scenario is looked up in the catalogue by name and never opened as a path. A test holds every file to its rules: a step outside the vocabulary, a number outside its range, a key it does not know, a manual that does not type
every marker of the steps in order, a key twice in any object of the file (the driver must read the same file the validator checked), a `notify` or `hand` text that begins with `/` (typed into chat it would be a command), a test space beyond the fixed one, a move that takes the avatar further than the extent the file declares, or a look-at that is no section of the report fails the build.

### The catalogue

| Scenario | Seconds | Cache | Second avatar | Leaves the test space | Course |
| --- | --- | --- | --- | --- | --- |
| `chat-im` | 60 | warm | yes | no | none |
| `cross-region` | 40 | warm | no | yes | none |
| `fall-high` | 430 | warm | no | yes | none |
| `fall-low` | 260 | warm | no | yes | none |
| `fall-mid` | 280 | warm | no | yes | none |
| `flight-drops` | 195 | warm | no | yes | none |
| `flight-movement` | 140 | warm | no | yes | none |
| `idle-60` | 70 | warm | no | no | none |
| `inventory-rez` | 60 | warm | no | no | none |
| `login-cold` | 150 | cold | no | no | none |
| `login-warm` | 150 | warm | no | no | none |
| `sit-stand` | 40 | warm | no | no | seat |
| `tp-short` | 40 | warm | no | yes | none |
| `walk-flat` | 15 | warm | no | no | none |
| `walk-wall` | 20 | warm | no | no | wall |

What each is for: `login-cold` and `login-warm` are the first 30 seconds in the world after a login with an empty and with a warm viewer cache (the capture is started before the viewer, since nothing can be said in chat before arrival: the login is the `start` phase); `idle-60` is a minute of standing still, the baseline; `walk-flat` is
a straight walk out and back; `walk-wall` walks into the course wall, holds forward, and walks back; `tp-short` is a teleport inside one region; `sit-stand` sits on the course seat and stands; `chat-im` is one fixed chat line and one fixed instant message to a second avatar of your own; `inventory-rez` opens the inventory, rezzes a cube and
takes it down; `cross-region` walks over a region border along a fixed line. `walk-wall`, `walk-flat` and `idle-60` switch the viewer's per-update record on first and off last (so they need the patch, and fill the report's Viewer updates section); a hand-run of them has no record. Each file's `look_at` says which sections of the report to read first for it. A phase of a login or a teleport is named `login-...` or `tp-...` so that the comparer compares the order of its messages.

`flight-movement` supplies timed movement for the owner runbook's Card 36 LSL attachment. On the patched viewer launched through `halcyon-wire viewer`, type `/wire flight-movement`. The driver waits for `/wire next` after you clear each runway or drop area. It then sends a marker to start the attachment's measurements and carries out the timed inputs. Keep each run inside one region. The driver saves complete attachment records to `flight-<grid>-<suffix>.txt` in `--dir`, mode 0600, and announces the file and each saved trial in the viewer. Capture continues for the guided trials in the same viewer session. `/wire flight-capture` starts the same capture for a guided-only session. The attachment supplies the measurements directly, so the scenario can run without `halcyon-wire run` or a packet capture.

`fall-low`, `fall-mid` and `fall-high` are the fall ladder (the owner runbook's Card 39). Each rung from 0.5 to 45 m has three drops with no key held. Every other rung also has a drop with forward held before touchdown, for 46 drops in total. The attachment records height above the surface and the list of animations playing. A packet capture of the run (`halcyon-wire run`) adds the simulator's `AvatarAnimation` messages and their times.

For those drops and Card 36's 3 m and 45 m drops, wear the updated flight probe, stand still on the landing surface with flight off, and type `/wire next` when prompted. The probe measures the rise from your standing position. The driver turns flight off only after the probe confirms a stationary hover within 0.15 m of the target and has begun sampling. Keep the landing spot and the air above it clear and leave the movement keys released. `/wire stop` cancels the setup. The probe's floor and hover confirmations stay out of the capture file, and a packet signature includes the positioning after the drop marker.

Type `/wire flight-drops` for just the Card 36 landings. It runs 3 m and 45 m drops over terrain and a solid prim, plus a 45 m recovery trial over each surface. For recovery, hold forward when the probe says it detected touchdown.

### The step vocabulary

A scenario's steps are a closed set: the ones the viewer patch's contract (below) can carry out, and the ones that need no patch (the marker, a wait, a notice, a prompt for the owner, waiting for the world, and the viewer's own stock sit and stand). A step outside it is refused by the kit's tests, and by the driver before its first step.

| Step | Arguments | Needs the viewer patch | What it does |
| --- | --- | --- | --- |
| `mark` | name | no | send the marker line on channel 7041 (the driver dispatches the chat command; by hand the owner types it) |
| `wait` | seconds (0.1 to 120) | no | do nothing for that long |
| `move` | at, left, up, yaw (each -1, 0 or 1), seconds (0.05 to 60) | yes | hold those movement controls for that long, as a held key would, then release them and wait for the reply |
| `stop` | none | yes | end a move at once and stop the autopilot |
| `fly` | on | yes | turn flying on or off |
| `drop` | name | yes | after a hand confirmation, send a Card 36 or fall ladder marker, wait for the worn probe to confirm the floor and the settled hover, and turn flight off |
| `run` | on | yes | turn always-run on or off |
| `jump` | none | yes | one jump, the way the jump key does it |
| `record` | on | yes | start or stop the viewer's per-update record of the own avatar (merged into the signature by stage C) |
| `notify` | text (at most 200 characters) | no | one local line to the owner in nearby chat, prefixed wire:, never sent to the region |
| `hand` | text (at most 200 characters), timeout_seconds (1 to 600) | no | the owner does the step by hand (a teleport, a chat line, a sit, an inventory action) at a prompt, and types /wire next when done; no operation of the viewer patch's contract does it |
| `world` | timeout_seconds (1 to 600) | no | wait until the avatar is in the world (the viewer's start-up reached its last state), at once when it already is; the login of a run that starts before the viewer does |
| `sit` | forward, left, up (metres in the avatar's frame at the start, inside the test space) | no | sit on the object nearest that place with the viewer's stock sit request (the nearest in the whole region, with no distance or owner check, so it must be preceded by a hand step that asks the owner whether the seat is in place); when the viewer finds none the owner sits by hand at a prompt |
| `stand` | none | no | stand up with the viewer's stock stand request |

**What the driver does for what the contract cannot.** The contract has no teleport, no chat line, no instant message and no inventory action. For `tp-short`, `chat-im` and `inventory-rez` the step is a `hand` step: the driver `notify`s the owner with the text, waits for the owner to type `/wire next` (it hears every `/wire` line the owner types through `listen`)
and goes on, with a timeout that ends the run as incomplete. **A teleport is a `hand` step on purpose:** the viewer's stock teleport request names a region (the owner's private data, which a scenario file in a repository cannot hold) and the viewer has no stock event that says the teleport has arrived. **A sit is not:** the viewer's stock agent API has `requestSit`, which takes a
region position and sits on the object nearest it, and `requestStand`; the `sit` step turns an offset in the avatar's frame at the start (read with `getPosition`, used for the request and forgotten) into that position. When the viewer finds no seat the run does not fail: the driver asks the owner to sit by hand and goes on when they type `/wire next`. The viewer does not say that the avatar is
seated (that is the region's answer), so the scenario waits a few seconds after the step, as a person would. `world` waits for the avatar to be in the world: `FSTest` `status` says so, and without the patch the viewer's own start-up state events (`StartupState`, state `STATE_STARTED`) do; the login scenarios start with it, so that a run started before the viewer waits for the owner's login and
then runs. A `mark` is sent as chat on channel 7041 by the driver through the viewer's own command dispatcher (below); by hand the owner types it.

### The manual procedure, before the driver exists

Every scenario has a manual procedure in its file and in `scenario show`: the owner starts the capture, types `/7041 mark NAME` in the chat bar at each step (the viewer's chat line on channel 7041, with the exact marker names of the steps), does the steps by hand, types the last marker, and stops the capture. A marker is chat on the viewer's own channel, never an
instant message. With `FSCmdLine` on (the default) a `/wire` line is consumed by the patched viewer and never sent; without the patch a `/7041 mark` line is the only line a run types.

### The test space and the course

Every scenario stays inside one **test space**, fixed relative to the avatar's start: **10 m** horizontally of it, from 1 m below to 10 m above it, so that the owner can clear it (clear 20 x 20 m, 10 m high; on a sky platform make sure the platform covers it). Each scenario file declares the extent it uses (`space`, in metres from the start), and a test holds it
inside that box; a scenario that leaves it on purpose (a teleport, a crossing) declares none and is started deliberately. **The steps are held to the extent they declare**, roughly: the validator follows the moves in the avatar's frame at 3.2 m/s walking and 5.1 m/s running (always-run in the viewer settings, a `run` step) or flying, stops the forward travel at 6 m when the course has the wall, and refuses a scenario whose moves
take the avatar further from the start than `radius_m` (a walk out and back is judged by how far it went, not how far it walked; after a move that turns, only the length of the path is known and that is the bound), or whose flight up passes `up_m`. A jump is not modelled, and an extent the file declares larger than it needs is not an error: the check is that the file never declares less than its steps can reach.

The **course** is a few plain pieces **rezzed for the run and deleted after it**, so that nothing is left in the world: the wall (10 m wide, 0.5 m thick, 3 m high, 6 m in front of the start), the seat (a 0.5 m cube with a sit target, 2 m in front), a ramp (20 degrees, 8 m long) and a step (0.4 m), each at a fixed offset in the avatar's frame at the start. This
chapter **describes** the course and does not build it. **Stage C did not build the rezzer either**: the driver's scenarios need no step that places a piece (the kit has no course step), the rezzer is two LSL scripts that must be tested on a grid with a viewer, and a first run does not need it. Until it is built the owner places the pieces by hand, 6 m (the wall) and 2 m (the seat) in
front of the avatar's start, and takes them down after. A later stage may add the rezzer (a worn box that rezzes the pieces and deletes them again, heard only from its owner) and `course` steps for the driver.

### The contract with the viewer patch, as the driver speaks it

The patch is the owner's own build of Firestorm with a small test patch on top. It registers an event API named `FSTest`; **contract version 1**, with the additive `region_seq` of the record. The driver finds it with `LLLeap` `getAPIs` and refuses a viewer whose `version` is not 1 (it says so in the viewer's log and
exits). Without `FSTest` the driver runs the steps that need none and refuses the others before its first step.

**Framing (stock LEAP).** The viewer starts the driver with `--leap` and speaks to it on its standard input and output. Every message is `<length>:<LLSD>`. The viewer writes **binary** LLSD with its header, the length counting the header; the driver writes **notation** LLSD with no header, the only form the viewer's parser accepts from a child. Its
first message is a map `{pump: <the child's reply pump>, data: {command: <the LLLeap listener's pump>, features: {...}}}`; for example (hex, 112 bytes after `112:`):

```
<? LLSD/Binary ?>\n{ k "pump" s "4f7c0d1e-reply"  k "data" { k "command" s "9a8b-leap"  k "features" {} } }
3c3f204c4c53442f42696e617279203f3e0a 7b00000002 6b00000004 70756d70 73 0000000e 34663763306431652d7265706c79 6b00000004 64617461 7b00000002 6b00000007 636f6d6d616e64 73 00000009 396138622d6c656170 6b00000008 6665617475726573 7b00000000 7d 7d 7d
```

and a request the driver writes: `<length>:{'pump':'FSTest','data':{'op':'version','reply':'4f7c0d1e-reply','reqid':i1}}`. A request is `{pump, data: {op, ..., reply, reqid}}`; the reply comes on the reply pump with the same `reqid`. Events from a pump the driver made with `LLLeap` `newpump` (the `/wire` commands and the record) arrive as `{pump: <name>, data: <event>}`. The codec is written in the tool
(`Leap/Llsd.cs`) rather than taken from a library, for two reasons that are tested: it is **bounded** (the viewer is untrusted input; see "What a hostile viewer can do") and its notation is exactly the grammar of the viewer's notation parser. The binary side is checked against bytes built by hand (the form above) and the notation side against an independent reader written from the parser's grammar.
**Neither has met the viewer's own parser.**

| `op` | Arguments | Reply and effect |
| --- | --- | --- |
| `version` | | `{ok, version: 1, viewer: "<channel> <version>"}`; the driver keeps the build string only when it fits the viewer-build alphabet, and writes `unknown` otherwise |
| `status` | | `{ok, grid, in_world, moving, recording}`; `grid` is the viewer's grid manager's id (`agni` on Second Life, the grid's nick otherwise): the driver maps it to a label through the grid-label file and keeps only the label; no region, name or id |
| `listen` | `pump` | each `/wire` line the owner types is posted to `pump` as `{command, args[]}`; at most 32 words; one listener. The pump must exist (`newpump`) |
| `notify` | `text` | one local line in nearby chat, `wire: <text>`; the driver cuts to 200 printable ASCII characters first; never sent to the region |
| `move` | `at`, `left`, `up`, `yaw` (each -1, 0 or 1; absent is 0), `seconds` (0.05 to 60) | **the reply is deferred until the move ends**: `{ok: true}`, or `{ok: false, error}`. The driver waits for `seconds` and ten more |
| `stop` | | ends a move (whose reply is then `stopped`), clears the controls and the autopilot |
| `fly`, `run` | `on` | flying on or off; always-run on or off |
| `jump` | | one jump (up held 0.2 s) |
| `record` | `on`, `pump` | while on, one event per update of the own avatar to `pump` |

The errors of `move` and the others are mapped to a closed set of codes before they reach the log, and **the viewer's own words never do**: `replaced`, `stopped`, `teleport in progress` (`teleport-in-progress`), `logging out` (`logging-out`), `disconnected`, `not in world` (`not-in-world`), `no avatar or region` (`no-avatar`), `the viewer is exiting` (`viewer-exiting`), `the LEAP child exited` (`child-exited`),
and any other text is `refused`. The **record event** has `t_us` (a real: LLSD has no 64-bit integer), `packet_id`, `region_seq`, `kind` (`terse` or `full`), `stale`, `pos`, `vel`, `acc`, `rot` (x, y, z, w), `predicted`, `correction` and `time_dilation`; the driver reads it into a closed shape and drops one that is not that shape (and counts it).

**The stock operations the driver also uses**, all of them the viewer's own event APIs: `LLLeap` (`getAPIs`, `newpump`, `listen` on `StartupState` and, during attended Card 36 capture, `LLChat`), `LLStartUp` (`postStartupState`), `LLAgent` (`getPosition`, `requestSit`, `requestStand`), `LLAppViewer` (`requestQuit`, **only** when the driver was started by an unattended run) and `LLCommandDispatcher` (`dispatch`, **only** for the marker). **The marker** is the
chat command `chat` with the parameters `[7041, "mark%20<name>"]` and `trusted: true`: the viewer's chat handler unescapes the text and sends it as ordinary chat on that channel (it accepts channels above 0 and below its debug channel). It is not typed, so it sends no typing messages. The name is checked against the marker alphabet inside the one method that sends it, and no other text can be sent through it.

Card 36's `LLChat` subscription is read-only. The driver accepts owner messages from the `Flight probe` attachment, validates the measurement fields and matching begin, chunk, and end records, and saves the complete trial. It discards sender metadata and ordinary chat. Keep Firestorm's owner messages in Nearby Chat for delivery to the subscription.
**`sit` has no distance or owner check, and `move` is blind.** The stock `requestSit` with a position (`LLAgentListener::requestSit` in the viewer's source) sits on the **nearest object in the whole region**: its search starts at 10,000 m, takes no distance cap and no owner check, and a missing course seat means a request to sit on a stranger's object. So a `sit` step is refused (by the validator, and again by the runner) unless a `hand` step immediately before it asks you whether the seat is in place, and `sit-stand` asks. `move` holds the keys for its seconds and cannot see a region edge, water or an obstacle that is not the course's wall: the test space is the safety, and `/wire stop` ends a move at once.

**Not used, on purpose:** the stock `sendChat` listener (compiled out of this Firestorm), `LLWindow` key presses (the patch's `move` does not depend on the keyboard focus, which is why there is no stock `hold` step), `requestTeleport`, the stock `requestTouch` (it touches the object nearest a position with no owner check), the autopilot, animations, nearby-avatar lists, groups and your own inventory (the checks read only the kit folder, through the patch's own operations).
**The one exception, and its limits:** inside **a check you started** (`/wire check`, typed by you; "Running the Second Life LSL checks"), the driver rezzes a box or a copy of a kit-folder object, puts notecards and a script into it, touches it, hears **its own** `llOwnerSay` lines and deletes it, **only through the patch's six `harness_` operations, only on the objects those operations rezzed (a small handle, never an id), and never from the trigger pipe.** A teleport, a chat line, an instant message, a gift and every object of yours that the patch did not rez stay `hand` steps or untouched.

## Driving the viewer

### Setting up (once, in addition to the above)

1. **Build the patched viewer** from your patch tree as you build Firestorm (the patch's own README has the commands and the smoke test), and **run its smoke test first** (`--leap` with the smoke tool, `/wire smoke`): the driver adds nothing to what that proves.
2. **Say where it is:** `export HALCYON_WIRE_VIEWER=/path/to/firestorm` (or `--viewer PATH` each time).
3. **Name your grids** in `~/.config/halcyon-wire/grids` (or `$XDG_CONFIG_HOME/halcyon-wire/grids`): one line a grid, `viewer-grid-id = label`, for example `halcyontest = halcyon`. The id is what the viewer's grid manager calls the grid (`FSTest` `status` says it; the viewer's grid selector shows the name; the first
   run's `halcyon-wire run` says what it found if they differ). Second Life's id, `agni`, is the label `sl` without a line, and its beta grid's id, `aditi`, is the label `sl-beta` without a line; **a line that names either as anything else is ignored** (a Second Life id may only have its own label: `agni = sl`, `aditi = sl-beta`). `sl-beta` is Second Life for every rule of this tool: attended only, never logged in by the tool, never an unattended label. A grid that is not in the file is the label `other`.
4. **The results directory** (`--dir`, default `~/wire-captures` for `viewer`): the one place the capture, the driver log and the driver's status file go. It is created 0700 and refused if it is inside a work tree, is a link, is open to others or is not yours. **`viewer` and `run` must be given the same one.**

### An attended run, end to end

`halcyon-wire viewer` starts the owner's patched viewer with the fixed connection port and the driver as its LEAP child (it only prints the exact command unless you give `--run`; it has no password or login option, and you log in by hand), and `halcyon-wire run` takes the capture around a scenario.

```sh
# Terminal 1: the viewer, with the fixed connection port and the driver as its LEAP child. Log in by hand on the grid you mean to test.
mise run wire -- viewer --dir ~/wire-captures --run
#   (without --run it prints the exact command and does not run it)

# Terminal 2: once the avatar stands in the cleared test space.
mise run wire -- run walk-wall --grid halcyon --dir ~/wire-captures --runs 3 [--sig-dir ~/wire-signatures] [--share-safe --no-date --time-resolution 10]
#   it says what to type: /wire walk-wall   in the viewer's chat bar (once for each run; it waits for the driver's end of each)
```

`run` does, in this order: it checks the scenario, the grid label, the **Halcyon commit** (for a `halcyon` grid it stamps the work tree's commit, or `--halcyon-commit`, and prints it, and warns at the end if the work tree's commit changed during the run), the private directory, and the driver's status file (a driver is attached, the avatar is in the world, the patch is there when the scenario needs it, and the
viewer's grid maps to the label you gave); it refuses a signature name that exists; it starts the capture (`dumpcap` or `tcpdump`, as `capture`) and, if the capture program stops at once, says how to give it permission; it **tells you what to type**; it waits for the driver's own end (the outcome line of the driver's log; a timeout of the scenario's length, its prompts and three minutes); it stops the capture (SIGINT)
and gives it a moment; it **reduces it with the driver's log merged** (`reduce --driver-log`), deletes the driver log (it holds a time of day) unless `--keep-driver-log`, and prints the signature, the compare command and **where the capture is: it stays where the helper put it (directory 0700, file 0600), and you delete it** (`rm`). Ctrl+C stops the capture and reduces nothing. A run the driver could not finish is reduced
all the same, its header says why (`incomplete`), the comparer warns, and the exit code is 1.

On Second Life the same: log in by hand, `run walk-wall --grid sl`, `/wire walk-wall`. Nothing is typed but the one `/wire` line, which the patched viewer consumes locally. (Typing it still sends the typing start and stop messages and the typing animation to the region, which a signature then holds around that line: that is why `run` can also start the scenario by itself through the trigger pipe when the viewer has no patch.)

### The commands

Typed in the viewer's chat bar as `/wire <command>` (so `/wire stop`, `/wire next`, `/wire list` and `/wire status` besides a scenario's name), or written to the trigger pipe, below. Anything else gets a fixed local notice that repeats none of it.

| Command | Effect |
| --- | --- |
| `<scenario> [runs]` | run a scenario of the catalogue 1 to 10 times, 5 seconds between runs, each run with its own driver log. A name that is not in the catalogue (a path, a name with a dot or a slash) finds nothing. A second command while one runs is told it is busy |
| `stop` | ends the step at once (the movement is released with `FSTest` `stop`) and marks the run **incomplete** (`stopped`); the remaining runs of the command are not taken |
| `next` | answers the prompt of a `hand` step; with none waiting, a local notice says so |
| `list` | the scenarios, as local lines |
| `status` | idle or running, which run, and whether it waits for `next` |
| `check [id]` | run the newest fresh bundle that `halcyon-wire lsl-check` made for this grid label (or only the check `id` of it): "Running the Second Life LSL checks". Typed by you in the viewer, never accepted from the trigger pipe; `stop` ends it |

**Login scenarios.** Nothing can be said in chat before the avatar arrives, so the capture must start before the viewer: `run login-cold --grid halcyon --dir ~/wire-captures --start-viewer` starts the capture, then the viewer with `--purge` for a cold cache and `--scenario login-cold`; the viewer starts at its **login screen** and you log in by hand (the tool never logs in: see "Unattended runs"); the driver waits for the world (`world`), sends the markers and ends 30 seconds after arrival, and `run` stops
the capture. The driver also logs the viewer's start-up states (`STATE_...` names only) in its own log; they are not merged into the signature, where the phases are the markers and the login itself is `start`.

**A viewer without the patch** has no `/wire`. The driver then makes the **trigger pipe**, `$XDG_RUNTIME_DIR/halcyon-wire/control` (directory 0700, pipe 0600, **refusing to start** when the directory is wider, a link or not yours, or when the path is not a pipe), and `halcyon-wire trigger <scenario> [runs]`, or any of the commands above, writes one line to it. `run` uses it by itself in that case. Without the patch the scenarios that
move the avatar are refused before their first step, the notices go to the viewer's log, and a `hand` prompt can only be answered with `trigger next`.

### What the driver writes

Apart from the two files of a check you started (the chat file and the check log: "Running the Second Life LSL checks"), only its **driver log** (`<scenario>-<UTC time>-<n>-<8 random hex digits>.driver.jsonl`, 0600, in the results directory, created new and never replacing or following anything: a name that is taken, or a directory that cannot be written, is a fixed refusal of that run and the driver goes on; at most 200,000 viewer records, then `log-limit`) and the small **status file** `driver.status.json` that `run` reads (the viewer build, the contract version, the grid label, whether the avatar is in the world, a random name for this driver and the time it was written). The driver rewrites the status every ten seconds and **removes it when it ends**; `run` trusts a status only when it is less than 45 seconds old, so a file left behind by a viewer that has gone is not taken for a viewer that is there. The log is a closed schema of JSON lines: a header (scenario, grid label, viewer build, `attended` or `unattended`), `step` lines
(the step's number and kind, start or end, and a code of a closed set), `mark` lines (the marker name and the wall clock it was sent at), `state` lines (a `STATE_` name), `vrec` lines (the viewer's records, **already relative**: "The viewer's own record") and an `outcome` line (`complete`, or the reason). **Never a whole LLSD message, a reply it did not ask for, a name, an id, a chat line, a region or a position.** The wall clock is in
it, so it is deleted with the capture (`run` does it) and the signature has none.

### What a hostile viewer can do

The viewer is trusted to be the owner's, and read as input all the same, because the driver sits beside a directory of captures. The limits, each tested against a fake viewer that misbehaves: a length prefix of at most ten digits and a **frame of at most 4 MiB**, checked before a byte of it is read (a larger one ends the driver with a fault); LLSD nested at most 32 deep, of at most 200,000 values, with every declared size checked against the
bytes there are before anything is allocated; at most 64 `/wire` commands and 4096 record events waiting (the rest are dropped and counted); more than **2000 unrequested messages in any sliding second** (every message that is not the reply to a request, kept or dropped) ends the session; every request has a timeout, and the viewer closing the pipe ends the driver with exit 0. The driver reads the viewer's pipe on a **thread of its own** (the console's input stream cannot be interrupted), so the first-message timeout and the end after a refusal work against a viewer that is silent and keeps the pipe open (tested on a real pipe). A last-resort catch ends the driver with exit 1 and one fixed sentence for a fault it did not foresee, and an unattended run still asks its viewer to quit. A second command while a run is accepted or going is told it is busy and never queued. The one thing it cannot interrupt is a write to a viewer that has stopped reading its pipe. The driver **acts only on `/wire` commands and trigger lines**: a request the viewer sends it, an event on a pump it did not make, chat the viewer reports
and a name or an id it mentions are ignored and cannot make it do anything. A scenario file with a step outside the vocabulary is refused before the first step, and the source guard test (`DriverSourceGuardTests`) holds the driver to: no socket, no process, no setting but the two directory variables, one chat (the marker), no instant message, purchase, give, delete, group or inventory operation, and the event APIs listed above.

### Unattended runs: Halcyon test accounts only

**This tool never starts a login of any kind** (the owner's decision of 2026-11-22, absolute): no `--autologin`, no `--login`, no password, no URL, no login setting is on any viewer command line, in any mode, and a scenario may set no viewer setting but `AlwaysRun` (an allow-list; the viewer's `AutoLogin`, `UserLoginInfo`, `RememberPassword`, `LastRunVersion` and the rest are refused by the validator and again by the launcher). The viewer is either started to its **login screen**, where you log in (by hand, or by pressing Log In with the account the viewer keeps: that click is yours), or is **already logged in** when the tool attaches to its LEAP child. Tests pin every way the tool starts a viewer (`viewer`, `viewer --run`, `run --start-viewer`, `run --start-viewer --unattended`) to a closed set of arguments and the source to an allow-list of options.
`--unattended` means only that you are not asked to type `/wire`; it is for Halcyon test accounts and goes on only on a grid the grid-label file maps to the label asked for:

- **`run X --grid halcyon --unattended`** attaches to a viewer you have **already logged in** (its driver's status is fresh, the avatar is in the world, the grid label matches), checks the label against the grid-label file, starts no viewer, and starts the scenario through the driver's private trigger pipe. The viewer stays yours.
- **`run X --grid halcyon --unattended --start-viewer`** starts the viewer to its login screen with `--grid <an id of the grid-label file>` (`--viewer-grid`, when given, must be exactly such an id for that label, never free text: the viewer would look an unknown name up as a nick, a label and then a DNS name) and `--leap` pointing at a driver that runs the scenario named on its command line. The driver takes **no step until the avatar is in the world** (up to 20 minutes; then it asks the viewer to quit), looks at the grid only after your login, runs the scenario and asks the viewer to quit.

**The label is an allow-list.** An unattended label is one of the `halcyon` family (`halcyon`, `halcyon-...`) that a line of the grid-label file names; the label `other` (what every grid the file does not name maps to), a missing or empty grid id, and an id the file does not map to exactly that label are refused, and so is anything that reads as Second Life by a second, lexical lock (`agni`, `aditi`, `secondlife`, `lindenlab`, `linden`, and `sl` as a word or at the start of a name, in any case, after Unicode compatibility normalisation).
**The checks, in order:** `run` before it creates a directory, starts a capture or starts a viewer (exit 3); `drive --unattended` before it reads a byte; and the driver itself, **after the avatar is in the world** (which, since the tool never logs in, is after your login and never after one the tool started): the viewer's own report of its grid must map, through the file, to exactly the label asked for, otherwise it asks the viewer to quit before a step is taken. The driver looks again every ten seconds and ends the run and asks the viewer to quit if the viewer is no longer on that grid. `viewer` has no unattended mode at all.
**The grid-label file** decides which grids an unattended run may use, so it is read only when it is yours alone to change: a symbolic link, a file the group or others can write, or one in a directory they can write or that is a link is not read at all (the grids are then the built-in ones and no unattended run goes on). `chmod go-w` on it, and on its directory.
**What `--start-viewer` changes on your machine.** It starts the viewer with `--set ConnectionPortEnabled 1 --set ConnectionPort <port>`, and the viewer **keeps both settings in your own profile** (the fixed port stays on after the run: turn it off in Preferences, Network, or start the viewer once with `--set ConnectionPortEnabled 0`), and a cold-cache scenario (`login-cold`) adds `--purge`, which **empties your real viewer cache** (it fills again as you play; there is nothing to restore). `AlwaysRun` is a setting the viewer keeps too: set it back in Preferences if you want it on.

### The first comparison: a run sheet

On the seed world (the current Halcyon build; the commit is stamped) and on your sky platform, **attended**, three runs each, the same viewer build and settings on both, with the course pieces placed by hand as the scenario's prerequisites say: `walk-wall`, `walk-flat` and `idle-60` (the catalogue has no `ramp`; the ramp piece exists in the course but no scenario uses it yet). For each: `viewer`, log in, stand in the cleared space,
`run <scenario> --grid <halcyon|sl> --dir ~/wire-captures --runs 3 --sig-dir ~/wire-signatures/<scenario>`, then `compare` one signature of each grid. Take a Halcyon-against-Halcyon comparison first (two runs of `walk-wall` with the same viewer): the thresholds are provisional until you have seen what two runs of one grid differ by. If a `move` does not move the avatar, say so first: it is the one step
that depends on the patch's per-frame movement, and the smoke test shows whether it works at all.

## Running the Second Life LSL checks

Halcyon's LSL behaviour is checked against Second Life's by small in-world scripts (a harness script that reads case notecards and says one answer per case, and a few probes of their own). Run by hand that costs about ten steps a check: rez a cube, make a script and
paste, make a notecard per case file, touch, wait, copy the chat to a file, parse it, mark the register. With the patched viewer, **`halcyon-wire lsl-check`** does all of it but the two things only you can do: **type `/wire check` in the viewer**, and look at the world.
The scripts, the case files and the register live in **the checks folder**, kept outside the repository (`--checks-dir DIR`, or `HALCYON_SL_CHECKS`), with the results beside it (`--results-dir`, default `../sl-results` of the checks folder; its `README.md` is the register, one Markdown table row a check).
Each automatic check has a `requests/<NN>-<topic>/check.json` in the checks folder, a closed description (below). A request folder with none is a check that stays by hand.

### What is verified, and what is not (this chapter)

**Verified:** the orchestrator, the bundle, the driver's runner and the patch's operations **as the contract in this guide states them, against a fake viewer and stand-ins** for the checks helper and the driver, in a temporary folder. **Not verified, because nobody has built or run it:** the patched viewer with the harness operations
(it must be **rebuilt from the patch's current tip** before any of this works, and its smoke test run first); that Second Life offers the region capabilities the puts need (`harness_status` says so on the first run); that anything below works against a real viewer, a real region or the real checks folder's helper. **The first run on Second Life is yours, and it goes on the beta grid first** (`--grid sl-beta`), then on the main grid.

### What you do

**Once.**

1. **Rebuild the patched viewer** from the patch's tip (the patch's own README has the commands) and run its smoke test (`/wire smoke`, then `/wire harness` on a Halcyon grid, then on the beta grid), as for the rest of "Driving the viewer".
2. **Name the grids.** In `~/.config/halcyon-wire/grids` (`chmod go-w` on it and its folder): `agni = sl` and `aditi = sl-beta` (both are the built-in labels; the lines say it aloud), plus your Halcyon grid's line. Run on the beta grid with the label `sl-beta`: **results made on it are labelled in their file names and in the register's Status text ("Run on sl-beta"), a beta run never counts as a main-grid result, and no fixture is ever changed by either.**
3. **The kit folder** in Second Life: a folder named exactly `Halcyon LSL checks` directly in My Inventory, holding the objects the checks that need one rez a copy of (each copyable and yours; the checks' `needs` lines in `lsl-check list` say which). Nothing else in the folder is read and nothing outside it. A `plain-kit` is needed only if the smoke test shows Second Life lacks the capability that makes an item in an object's contents (then every check puts into an object that already holds empty items: Plan B, built into the runner).
4. **Say where things are:** `export HALCYON_SL_CHECKS=<the checks folder>` and `export HALCYON_WIRE_VIEWER=<the patched build's firestorm executable>`.

**Each visit.**

```sh
# Terminal 1: the patched viewer with the fixed port and the driver as its LEAP child. Log in by hand on your own account, stand on your own parcel.
mise run wire -- viewer --dir ~/wire-captures --viewer PATH-TO-THE-PATCHED-FIRESTORM --run      # --viewer PATH, or HALCYON_WIRE_VIEWER, is required; without --run it prints the command

# Terminal 2:
mise run wire -- lsl-check list                                   # every automatic check, its register status, what it needs and what stays by hand
mise run wire -- lsl-check new --grid sl-beta --dir ~/wire-captures   # prepares the bundle, prints the plan and "In the viewer, type: /wire check"
#   in the viewer:  /wire check          (/wire stop ends it after the current step)
```

`new` is every check whose register row is Requested, `all` every check with a description, or name checks (`lsl-check 08-lsl-json 23-scale --grid sl`). **`--dir` must be the directory the viewer was started with** (default `~/wire-captures` for both). The command then waits (ten minutes at most) for the check log of its run to appear; **it never types into the viewer, never starts a viewer and never logs in**, and
there is no `--unattended` (it is refused, exit 3). The bundle is good for 15 minutes. When each run ends the tool parses its chat file, compares the answers with the recorded fixture, marks the register and prints a summary. `--resume --grid LABEL` (no check names) builds a new bundle of the checks of the last run that did not finish, and says which.

### The command

```
halcyon-wire lsl-check list [--checks-dir DIR]
halcyon-wire lsl-check <id ...|all|new> --grid sl|sl-beta|halcyon[-...] [--checks-dir DIR] [--results-dir DIR] [--dir DIR]
                       [--resume] [--no-register] [--no-compare] [--bundle-only] [--python PATH]
```

| Option | Meaning |
| --- | --- |
| `--grid` | the grid label the viewer will be on (`sl`, `sl-beta`, or a Halcyon label); the driver runs the bundle only when the viewer's own grid maps to exactly this label. A label that reads as Second Life but is neither `sl` nor `sl-beta` is refused (exit 3); any other label is a bad command line (exit 2) |
| `--checks-dir` | the checks folder (or `HALCYON_SL_CHECKS`); it must hold `sl_checks.py` and `requests/` |
| `--results-dir` | where results and the register are; default `../sl-results` beside the checks folder; it must exist, and **outside every git work tree** (refused with exit 1, like `--dir`: the results hold what the chat files hold) |
| `--dir` | the driver's private results directory (0700, outside every work tree), default `~/wire-captures` |
| `--bundle-only` | prepare and write the bundle, print its path and size, and stop: nothing is started and no state is kept |
| `--no-register` / `--no-compare` | leave the register alone / skip the comparison with the fixture |
| `--resume` | run again what the last run did not finish (`lsl-check.state.json` in `--dir`); it needs the same `--grid` |
| `--python` | the interpreter for the checks helper (default `python3`). A bare name is looked up only in the **absolute** directories of `PATH` (never the current directory or the tool's own, which .NET would try first), and an executable file there is started by its absolute path; a name with a `/` is used as you typed it |

**Exit codes:** 0 every run complete and its self-test passed; 1 otherwise (a failed or incomplete run, a failed self-test, a helper that failed); 2 a bad command line or a catalogue that is not in the closed form; 3 refused (the attended rules: `--unattended`, or a label that reads as Second Life and is not one of its two); 4 nothing started (no check log in ten minutes, or Ctrl+C before it began).

**The one process the tool starts** is the checks helper: `python3 -I <checks folder>/sl_checks.py ...` as an argument list (no shell), isolated mode (nothing in the folder it runs in is imported), a 60 second limit, its output read and bounded. Nothing else of `lsl-check` starts a process (a source guard test holds it to that file).

### The descriptions: `check.json`

A closed schema, read once; **an unknown or repeated key, a wrong type, a value outside its pattern, or a path that is not a regular file inside the checks folder (a link, a `..`, a folder) refuses the whole catalogue**, naming the file and the key and never repeating the value. Keys: `schema` (1), `id` (the folder's name, `NN[a]-topic`), `title` (printable ASCII, at most 80), `kind` (`harness`: the core and a `suite`, parsed by the helper; or `probe`: its own `probe` script), `cases` (a harness's case files in notecard order, a probe's id files for the parse's coverage),
`notecards` (extra notecards: name, description, text of at most 1000 bytes), `object` (`box` with three sizes of 0.01 to 3 m, or `kit` with an `item` of the kit folder), `ready` and `end` (the line that says the script started and the line that ends the run, `H|`, `P|`, `E|`, `U|done`, `G|done`), `seconds` (the whole run, 30 to 3600), `stall_seconds` (10 to 600), `order` (lower runs first),
`runs` (one to four: a `suffix`, and optionally an own `item`, `put_script` false for a kit object that already holds a running script, an own `ready` line (empty: touch a few seconds after the object is ready), and for a probe its own `cases`), `plan_b_kit`, `fixture` (a recorded replay fixture of the Halcyon work tree), `register` (the register row's Request cell, exactly), `manual` (what stays by hand, printed in the summary) and `needs` (printed before the run).

### The bundle

`<run>.bundle.json` in `--dir`, **made new, mode 0600**, the closed shape the driver's reader takes (the writer reads its own bundle back through that reader before it keeps it): `schema`, `run` (`yyyymmddThhmmssZ-` and eight hex digits, the time it was made), `grid`, `created_utc`, and the checks: id, title, the object (kind, size or item, a label of at most 32 of `a-z0-9-` made from the id), the notecards in the order they are put
(`cases-00` is the self-test, then `cases-01`..., then the description's own), the script (the harness the helper built from the suite, or the probe's file, named `harness` or the probe's file stem), the ready and end lines, the two limits, the runs, and the Plan B kit when there is one. At most 32 checks, 16 notecards of 63,000 bytes, a script of 64,000 bytes, 4 runs, **4 MiB in all**; a bundle outside that is refused before anything is written. The driver refuses a bundle older than 15 minutes, made for another grid label, a link, open to others or not
the owner's, and one that has been run.

### The harness operations, as the driver speaks them

Six operations on the patch's `FSTest` pump, additive to contract version 1 (`version` says `harness: 1`; a viewer without it is refused before the first step). Every one is refused by the patch unless a LEAP child runs; they act only on **harness objects**, the ones these operations rezzed, known by a small integer handle for the viewer's run, never an id.

| `op` | Arguments | Reply and effect |
| --- | --- | --- |
| `harness_status` | | `{ok, in_world, caps: {create_item, script_task, notecard_task}, kit, objects, rezzing, rezzes_left, chat, dropped, ...}`: whether the region offers the capabilities the puts need, the kit folder's state, the harness objects and the counters; no id, name, position or region |
| `harness_rez` | `label`, `kind` (`box` or `kit`), `size` or `item`, `forward`, `up` | deferred: `{ok, object}` once the object is seen and its contents list has arrived. A box is a plain cube a little in front of the avatar, a kit is a copy of a copyable kit-folder object (the item stays). At most 4 at once, 100 a viewer run, 2 seconds apart |
| `harness_put` | `object`, `type` (`notecard` or `script`), `name`, `text`, `description`, `running` | deferred: `{ok, created, compiled?, errors?}`: an item of that name and type is replaced, else made and filled; a script is compiled (Mono) and the compiler's verdict is the answer. The driver counts the error lines and writes no word of them. At most one put a second, any object: a faster one is answered `too soon` |
| `harness_touch` | `object` | a click on the object (grab and release on face 0), one a second |
| `harness_chat` | `on`, `pump`, `debug` | while on, each `llOwnerSay` line **of a harness object** that starts with a capital letter and `\|`, and its debug-channel lines, are posted to the pump; at most 500 a second an object, the rest dropped and counted. Nothing from any other object or avatar |
| `harness_remove` | `object` | the object is deleted to the Trash as the Delete key does; `deleted: false` means nothing could be sent and the object is still in the world |

The viewer's error sentences are mapped to a **closed set of codes**, and the viewer's own words never reach a file, a notice or a log: `no-leap-child`, `not-in-world`, `rlva`, `busy`, `too-many-objects`, `rez-limit`, `too-soon`, `bad-argument`, `kit-folder-missing`, `kit-loading`, `kit-item-missing`, `kit-item-not-copyable`, `outside-region`, `timed-out`, `region-changed`, `object-gone`, `not-in-view`, `removed`, `not-ready`, `put-limit`, `name-taken`,
`no-capability`, `refused`, `unknown-object`, `touch-limit`, `objects-loading` and `other`. **A sentence the driver does not know (a newer patch, or words around one of its own) is `refused`**, whatever it says, so an unknown error from a put counts toward the stop after two refused puts in a row; `other` is only the code of an error with no words at all.

**What a run does,** for each run of each check, in order: `harness_status` (the capabilities; a missing one ends the run as `no-capability`, and a box check is skipped when the region cannot make items and there is no Plan B kit); `notify` (`lsl-check <i>/<n>: <id>: rezzing`); `harness_rez`; `harness_chat on`; the notecards, then the script (a script that does not compile ends the run as `uncompiled`); the ready line (20 seconds, else `no-start`); `harness_touch` (a touch goes out over unreliable UDP, so a **harness** that says nothing for 10 seconds after it is touched once more, and never a third time; **a probe is touched once and never again**, so the unicode probe's public-chat second touch stays yours, and a slow probe is never run twice); the lines of that object until the end line, the run's `seconds` (`timeout`),
`stall_seconds` with no line (`stalled`) or your `/wire stop` (`stopped`; the checks after it are not run); `harness_chat off`; `harness_remove`. A refused upload is never retried (each one raises an alert in your viewer): the second in a row stops the bundle. **A put answered `too soon` is not a refusal** (the patch allows one put a second; nothing is shown in your viewer): the driver waits about 1.2 seconds and sends the same put again, at most ten sends or 20 seconds, then the run ends as `fault` with the reason `too-soon`; such an answer never counts toward the stop after two refused puts, and the driver spaces consecutive puts by at least 1.1 seconds so that it is rare. A put answered `busy` is retried every half second for 30 seconds, a rez that is too soon, loading or busy every second for 20.

### What the driver and the tool write

All in `--dir` (0700), each created new and mode 0600, never replacing or following anything. **The driver** writes two files per bundle: the **chat file** `<run>-<id><suffix>.chat.txt` (one line per forwarded line: an owner line as the script said it, a debug line as `D|` and its text percent-encoded; at most 20,000 lines and 25 MB, then the outcome `log-limit`) and the **check log** `<run>.check.jsonl`, a closed schema of JSON lines that holds **no text of any line, no name, no id and no position**:
a header (`run`, `grid`, the viewer build, `attended`), per run a `check` line (`id`, `suffix`, `outcome`, counts of `lines`, `debug`, `dropped`, `puts`, `created`, whether it `compiled` and `compile_errors`, `seconds`, whether it was `deleted`, and a `reason`: null, or one code of the closed set above that names what ended a `fault`, `rez-failed` or `no-capability` run, such as `kit-folder-missing`, `too-soon`, `refused` or `no-capability`, and never the viewer's words; a log of an older driver has no `reason` and is read all the same) and a last `outcome` line. An outcome is one of `complete`, `uncompiled`, `no-start`, `timeout`, `stalled`, `stopped`, `refused`, `no-capability`, `rez-failed`, `fault`, `log-limit`, `incomplete`
(the patch dropped lines, or the driver did). A run that never got going has no chat file, or an empty one, and the summary says there was nothing to parse. **The tool** adds its bundle and `lsl-check.state.json` (the run, the grid and each check's outcome, which `--resume` reads), and in the results folder, for each run whose chat can be parsed:

- `<id><suffix>-<yyyy-mm-dd>.json`, the helper's `parse` of the chat file with the self-test and the case files (`-<label>` after the date for every grid but `sl`, so `...-sl-beta.json` and `...-halcyon.json`; a name that exists gets `-2`, `-3`, and **nothing is ever replaced**: the file is made new and empty first and the helper writes into it);
- for a probe whose answers are lines of its own (`U|`, `G|`): `<id>-<date>.lines.txt` (the lines as said, the `D|` lines kept) and a stub `<id>-<date>.md` (the environment, the outcome, and the steps still to do by hand);
- for a Halcyon run: the helper's `diff` against the newest Second Life results of the same check, `<id>-<date>-halcyon.diff.json`.

**Every file the tool makes in the results folder is created new and mode 0600 from its first byte** (the results, the lines file, the stub, the diff), as the chat files are: they hold the region's name and the rest of the chat file. The register itself keeps the mode it has.

**The fixture comparison** reads the check's recorded fixture from the Halcyon work tree and says, with the helper's own rules (floats to six decimals, vectors and rotations to five): **same as recorded**, **changed since recorded** (each listed with what was recorded and what it is now), **not in the fixture**, **missing now**. A change is a finding for the reconcile step (Second Life changed, or the run is wrong); the tool changes no fixture. On the beta grid it says so: `(beta)`.
**The register** (`--no-register` leaves it alone): for a Second Life run that is complete, whose self-test passed and whose known answers held, the row whose Request cell is exactly the check's `register` value gets two cells changed and nothing else: the Status cell gets `**Run** (<date>, halcyon-wire lsl-check): <answered>/<asked> cases, complete, self-test passed, known answers <p>/<t>` in front (`**Run on sl-beta**` for the beta grid) with the old text kept after `; before: `, and the Results cell gets the file names appended. A row that is not found, two rows that match
or a table that does not parse change nothing, and the summary says so. A Halcyon run is not marked.

**The summary** has a line for each run, `<id><suffix>: <outcome>, <answered>/<asked>, self-test <ok|FAILED|none>, known answers <p>/<t>, fixture: <same n, changed m ...|none>, <results file>`, then what is left in the world (an object named `halcyon-check <label>` in which something was created (`created` above 0) and that a removal could not delete: delete it by hand; a run that rezzed nothing leaves nothing, whatever the removal said), what is by hand (each description's `manual`, and the register's Requested rows that have no description), and what to do next. A failed self-test is said first (`SETUP FAILED`): the run says nothing about Second Life, and the register is not marked.
A `fault`, `rez-failed` or `no-capability` line carries its code next to the outcome (`fault (too-soon)`), never free text. A `rez-failed` run whose reason is `kit-folder-missing` is said once after the list, in fixed words: the kit folder `Halcyon LSL checks` was not found in My Inventory, nothing was rezzed for those checks, and the way out is to make the folder (this chapter) or run the checks that need no kit. A `stalled`, `incomplete` or `log-limit` run in which the patch dropped lines adds `the viewer dropped N lines (its chat cap)` to its line (the patch forwards at most 500 lines a second an object; the count also holds lines the driver itself did not keep); a `stalled` run that dropped none adds `no line for <stall_seconds> s after the last one`.
A **probe with no case file** has nothing to count answers against: its line says `<n> lines` (the lines kept) in place of the answers, the self-test and the known answers, and the register says `<n> lines, complete`; it is marked only when its end line came and it kept at least one line.

### What the tool does in the world, and the attended rules

It creates and deletes **its own objects on your parcel** and nothing else: a box or a copy of a kit-folder object, notecards and a script made in it, a touch, and a delete to the Trash. It types nothing into chat (the checks add no chat at all: the harness object talks to you with `llOwnerSay`, as it does by hand). The attended-only rule is unchanged: **you log in by hand, and you start every check by typing `/wire check`**; the driver refuses a check from the trigger pipe, refuses one unattended on `sl` or `sl-beta`, and looks at the grid every ten seconds and ends the run if it changed.
Volume for a full run: about fourteen objects (at most four at a time) and thirty or so notecard and script saves, each a new asset, and one Trash item a check. No L$ is spent. Read Linden Lab's current text on third-party viewers and scripted agents before the first run: the plan is a person logged in, watching, building on their own parcel at a person's pace.

## The attended-only rule

**Runs on Second Life are attended**: the owner logs in by hand on the owner's own account, stands in the cleared test space, and starts each run; the driver acts only on the commands the owner types, and the owner's `/wire stop` ends it at once. **There are no unattended Second Life logins**, by any tool in this repository, no stored credential and no bot: the driver never types text into chat but the marker line, and for a teleport, a chat line, an instant
message or an inventory action it **asks you** (`hand`). **A rez, a put into an object's contents and a touch are done by the driver only inside a check you started** (you type `/wire check` in the viewer; on Second Life, and on its beta grid `sl-beta`, no other start exists: the trigger pipe never starts one, and there is no unattended check), only on the patch's own harness objects, on your own parcel, at the pace of the patch's limits, and `/wire stop` ends it. `halcyon-wire lsl-check` never logs in, never starts a viewer and never types into one. Unattended runs never log in either (the tool starts no login of any kind; the owner logs in, and an unattended run only means no `/wire` is typed): they are for Halcyon test accounts only, and refuse Second Life as above. The comparer and the kit work on signatures and files and contact nothing.

## What is verified, and what is not

**Verified (by tests, against a fake viewer built from the contract and from the stock sources as read, and against bytes built by hand):** the codec and the framing; every operation of the contract with its arguments, the deferred reply of `move` and every error string; every step kind; the owner's stop, a timeout, the viewer going away, the fall-back to the owner's hand; the driver log in its closed schema; the second record kind through the tracker, the
reducer, the writer, the reader, the loader and the comparer, with a canary that seeds absolute positions and wall-clock times; the attended-only guard; a hostile viewer (an oversized frame, a frame that is not LLSD, a truncated frame, a flood of replies and of events, deep nesting); the command lines of `viewer` and `run`; the orchestration of `run` against stand-ins for the capture program and the viewer.

**Not verified, because nobody has built or run the patched viewer:** that `FSTest` appears in `getAPIs`; that the viewer's parser accepts the driver's notation (the smoke tool's writer is the reference and is also untested against a viewer); that `/wire` is consumed in the real chat bar and the real LEAP delivers it; that `move` moves the avatar, that its reply comes when it should and with the error strings the contract names; that the record's
values, rate and `region_seq` are what the contract says; that the marker dispatch (`LLCommandDispatcher` `dispatch`, command `chat`) sends chat on 7041 with that text (read from the viewer's source, not run); that `LLAgent` `requestSit` finds the course seat and that the avatar then sits (the sit target's offset is the world's, the position the driver names is the seat's centre); that `StartupState` carries `STATE_STARTED`
at arrival and that `status` says `in_world` at the same moment; that `--leap` accepts the quoted line as built (the tokeniser is read from the source, and the tests use an independent copy of its rules); that `--grid` with a grid-label file id preselects the grid at the login screen and nothing more; `dumpcap` and `tcpdump` keeping the mode of the file the helper made; and the thresholds. The first attended run is the test, and the smoke test comes before it.

**Not built:** the course rezzer and course steps; a stock `hold` for a viewer without the patch (the patch's `move` does not depend on the keyboard focus, so a stock one would be a second path to maintain); a teleport step (see above); the `sample` step of the brief (the patch's `record` supersedes it, and a stock one would hold absolute positions); scenarios for a ramp, a jump, a turn, a sit by hand with a second avatar, a bot partner and a logout; several runs per side in one comparison; HTTP. See ADR 0041.
