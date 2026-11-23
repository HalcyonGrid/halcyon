# Comparing a viewer's traffic: `halcyon-wire`

Halcyon's rule where it and Second Life differ is to lean towards Second Life unless Halcyon's way is better engineered. The viewer's source says what a viewer *accepts*; it does not say
what a grid *sends*. `halcyon-wire` ([ADR 0041](adr/0041-observing-viewer-region-traffic.md)) closes that gap: the owner captures the packets a real viewer exchanges with a grid, on the
owner's own machine, and the tool reduces the capture to a **signature** that holds no secret, so the same scenario on Second Life and on a Halcyon grid can be put side by side. A difference is a lead into
the Halcyon code, not a verdict: it may be a defect, a design choice, the viewer's own behaviour or the network (ADR 0041, decision 9).

The tool is `tools/Halcyon.WireCompare`, command name `halcyon-wire`, run with `mise run wire -- <command>`. It runs on the owner's machine against capture files, and changes no Halcyon process.

> **What exists today (brief 51, stage A):** the capture helper (`capture`), the reader and reducer (`reduce`) and a terminal summary of one run (`show`). The comparer (`compare`), the scenario
> catalogue, the course scripts and the LEAP driver (`viewer`, `trigger`, `run`, `drive`) arrive in the later stages; this page grows with them, and the commands that do not exist yet say so.

## The rules that keep this safe

1. **A raw capture is a live credential.** Almost every message a viewer sends to a region carries the agent id and the session id in the clear, and `UseCircuitCode` carries the circuit code. With a capture,
   someone can act as the owner's avatar for as long as the session lasts, on Second Life as on Halcyon. It is handled like a password: it stays on the owner's machine, it is **deleted as soon as it
   has been reduced**, and it never goes into a repository, an issue, a brief or a session. `capture` refuses a directory inside a git work tree and makes the file readable by the owner only.
2. **The signature holds no secret by construction.** It is a closed schema (below): names LibreMetaverse gave the messages, counts, sizes, timings, numbers that are not on the denylist, and aliases in
   place of every id. On Second Life other people are in the capture (nearby avatars' positions, names in name replies, chat, instant messages); the signature keeps none of their data. A signature may be kept and cited;
   a reference signature stays with the Second Life check results, outside the repository, because it goes stale as either grid changes.
3. **The tool only observes.** It reads a file. Nothing in it relays, delays, drops or injects traffic, and it opens no network socket.

## Setting up (once)

- **The viewer's port.** In Firestorm's Preferences, Network, turn on the fixed connection port (the settings `ConnectionPortEnabled` and `ConnectionPort`, default 13000). The viewer then uses
  one local UDP port for every region on every grid, so one capture filter, `udp port 13000`, selects exactly the viewer's circuits and nothing else on the machine. Use the **same viewer build and the same settings on both grids**,
  and write them in the run notes.
- **Permission to capture.** The tool never runs as root. Give the capture program permission instead:
  - `dumpcap` (the `wireshark-common` package): `sudo usermod -aG wireshark "$USER"`, then log in again;
  - `tcpdump`: `sudo setcap cap_net_raw,cap_net_admin=eip "$(command -v tcpdump)"`.
- **A private directory** outside every work tree, for example `~/wire-captures`. The helper creates it mode 0700, and refuses one that exists and is open to others.

## Capturing, reducing and showing

```sh
# 1. Capture (Ctrl+C stops it; it prints the next command).
mise run wire -- capture --scenario walk-wall --grid halcyon --run 1 --dir ~/wire-captures [--port 13000] [--iface any]

# 2. Reduce. --grid is a label you choose (sl, halcyon, ...); --halcyon-commit defaults to `git rev-parse --short HEAD` for a halcyon grid.
mise run wire -- reduce ~/wire-captures/walk-wall-halcyon-1-<time>.pcapng --scenario walk-wall --grid halcyon --run 1 \
    [--port 13000] [--halcyon-commit 9ca87e85] [--viewer-build "Firestorm-private 7.3.0"] [--max-packets 500000] -o walk-wall-halcyon-1.jsonl

# 3. Look at one run.
mise run wire -- show walk-wall-halcyon-1.jsonl

# 4. Delete the capture.
rm ~/wire-captures/walk-wall-halcyon-1-<time>.pcapng
```

`capture` runs `dumpcap` if it is on the `PATH` and `tcpdump` if not, with the filter `udp port <port>`, and writes `<scenario>-<grid>-<run>-<UTC time>.pcapng` (`.pcap` when it had to use `tcpdump`,
which writes classic pcap). `reduce` reads either format. Scenario and grid labels are lower-case letters, digits, `.`, `_` and `-`; a label is written into the signature, so nothing else is accepted.

`show` prints the header, the phases between markers, the messages by name and direction (count and bytes), the reliable share, resends and repeated sequence numbers, and the own avatar's update cadence.

## The marker convention

A marker is a line of chat on **channel 7041** (ADR 0041's number plus 7000) that matches `mark <name>` with `<name>` made of `a-z`, `0-9` and `-`, up to 32 characters. The owner types
`/7041 mark walk-start` on a manual run; the driver of the later stages sends them. The reducer keeps exactly such a line, from the viewer, and writes it as a marker record after its packet. **Every other chat, on any
channel, is a length.** The same text on channel 0 or 7042 is not a marker. Phases are the spans between markers; the span before the first marker is `start`.

## What a signature is

JSON lines. The first line is a header; every other line is a packet or a marker. The schema is closed: the writer checks every string against the pattern of its slot and refuses to write one that does not fit, so a
fault in the reducer stops the run instead of leaking.

| Line | Fields |
| --- | --- |
| header (`k` is `header`) | `schema`, `scenario`, `grid`, `run`, `tool`, `viewer` (the build, or `unknown`), `halcyon` (the commit for a Halcyon run, `none` otherwise), `date` (the capture's start **as a date only**), `packets`, `skipped` (corrupt, truncated or not UDP), `fragments`, `decodefail`, `othercircuits` (circuits beyond the first: neighbour regions), `othertraffic` (datagrams not to or from the viewer's port), `overlimit` |
| packet (`k` is `pkt`) | `t` (microseconds since the first packet), `dir` (`in` to the viewer, `out`), `circ` (numbered in order of appearance; the address and port are never written), `seq`, `rel`, `res`, `zc`, `acks` (the number appended), `size` (wire bytes), `name`, `num` (the message number, only when `name` is `?`), `acked` (the sequence numbers the packet acknowledges, appended or in a `PacketAck`), `shape`, and `own` |
| marker (`k` is `mark`) | `t`, `name` |

A body that does not decode is `name: "?"` with its message number, and is counted in `decodefail`.

**`shape`** is made by walking each LibreMetaverse message class **by reflection**, so every one of the 483 is covered with no table per message. For each block it gives the block count `n`; for each field that is
not at its default in some block (a field that is absent is at its default), a summary over the blocks:

- **an id** (UUID): the aliases, `a`, and how many were distinct, `d`;
- **bytes** (text and binary, fixed or variable): only the length range, `len`;
- **a number**: `d` distinct values and their `min` and `max` (equal when the field is constant, so the constant is `min`); `fl` is 1 for a double and 2 for a float;
- **a vector, a rotation or a number on the denylist**: only that it is set.

**`own`** is the owner's own avatar's terse update, decoded from its `Data` bytes: `pos`, `vel`, `acc`, `rot`, `av` (angular velocity) and the packet's time dilation `dil`. The layout is the one the region
writes (`LLClientView.CreateAvatarImprovedBlock`) and the viewer reads: local id 4 bytes, state 1, the agent flag 1, a collision plane of 16 when the flag is set, the position as three 32-bit floats, then
velocity (16-bit, plus or minus 128), acceleration (plus or minus 64), rotation (four, plus or minus 1) and angular velocity (plus or minus 64). It is the **only** place a position is written, and only the owner's.
Another avatar's or object's block in `ObjectUpdate`, `ImprovedTerseObjectUpdate`, `ObjectUpdateCompressed`, `ObjectUpdateCached`, `KillObject` and `AvatarAnimation` keeps only its alias, kind, flags and size
(`o` entries); `CoarseLocationUpdate` keeps counts only. The owner's own local id is learned from the `ObjectUpdate` whose full id is the agent id, per circuit.

### Aliases

Every id becomes an alias, and the same id is always the same alias in one signature:

| Alias | Meaning |
| --- | --- |
| `self`, `session` | the owner's agent id and session id, learned from `UseCircuitCode` and from the `AgentData` block of the viewer's own messages (the first ones seen). (`secure-session` is reserved: no LLUDP message class carries the secure session id.) |
| `region-N` | a region, from its handle or id, in order of first appearance |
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

### The denylist

A number field whose **name** is below is never written, in any message class (it is "set" or "default" and nothing more). Three rules cover the rest: **every field whose name ends in `IP`** (`SimIP`, `ViewerIP`,
`TargetIP`, ...), **every field whose name ends in `Port`**, and **every field whose name contains `Address`**. Region handles (`RegionHandle`, `Handle`) are not numbers either: they become `region-N` aliases.
Every vector, rotation and plane (`Vector3`, `Vector3d`, `Vector4`, `Quaternion`) is "set or default" only, because each is a position, a direction or a size in the world. A field of a type the tool does not know
is treated the same way. A test fails when a new LibreMetaverse release adds a field type, and when any field whose name looks sensitive would be written as a number.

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

## Limits (a capture is untrusted input)

The reader checks every length the file supplies before it allocates anything of that size, and ends the read at a record it cannot frame. A truncated or corrupt record is counted in `skipped`, never thrown.

| Bound | Value |
| --- | --- |
| largest captured frame | 65792 bytes |
| largest pcapng block | 1 MiB |
| most pcapng interfaces in a section | 256 |
| largest UDP payload handed on | 16384 bytes |
| room for a zero-coded packet to expand (the region allows 4096) | 16384 bytes |
| most packets in one signature | 500000 by default, `--max-packets` to change it (the rest are counted in `overlimit`) |
| most distinct ids aliased | 200000 |

The reader supports classic pcap (both byte orders, microsecond and nanosecond stamps) and pcapng (section header, interface description, enhanced and simple packet blocks, several interfaces and sections, the
per-interface time resolution), on link types Ethernet (with VLAN tags), Linux cooked v1 and v2, BSD loopback and raw IP, for IPv4 and IPv6 UDP. IP fragments are counted and skipped. The viewer's endpoint is the side
using `--port`; each distinct remote endpoint is a circuit.

## Why the reader is written here

The formats are small (a few hundred lines), and the reader is the one place a crafted file meets the tool, so it is better owned than imported. The packages looked at, on the release-date and
archive-status rule (ADR 0010), checked on the NuGet index on 2026-11-22: `SharpPcap` (last release 6.3.1, June 2025: it wraps native libpcap, a dependency a tool that only reads files does not need);
`PacketDotNet` (its latest release is a prerelease, December 2025: a packet parser, not a file reader); `Haukcode.PcapngUtils` (maintained, last release October 2026: a pcapng reader, but how it treats a corrupt
or hostile record would be the library's choice and not the tool's, and it was not evaluated further); `PcapngUtils` (last release 2015: dead). Taking none keeps the tool's only dependency the packet classes the
region already decodes with (LibreMetaverse), and the bounds above are the tool's own and tested.

## Not built yet

The comparer (`compare`: per-scenario, per-phase ranges over several runs, the sequence diff, the own avatar's extrapolation error, stalls and velocity consistency, run state and input, reliability and
acknowledgement time, shape differences), the scenario catalogue and the course, and the LEAP driver (`viewer`, `trigger`, `run`, `drive`). See ADR 0041.
