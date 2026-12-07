# Wire goldens

Two sets of recorded bytes. **XML-RPC** (below the line): what `Halcyon.Framework`'s `XmlRpcWire` puts on the wire (handoff brief 123, D1 part 3: XmlRpcCore 3.2 to 4.0). **LibreMetaverse and protobuf-net** (D1 part 4: LibreMetaverse 3.3.0 to 3.5.0 and protobuf-net 3.4.40 to 3.4.51), described next. Under ADR 0047 a 10.0.x process talks to a 10.1 one during a rolling upgrade, a viewer parses what the region sends it, and stored objects and script state are read by the next release, so a library that sits under any of them must change no byte. Each set was recorded on the library it was written for (the commits before the upgrade) and passes unchanged on whatever library the code uses now.

To record again, on purpose only: `HALCYON_GOLDEN_RECORD=1 dotnet test tests/Halcyon.WireGoldens.Tests`, then read `git diff` of this directory. A change in a recorded file is a change on the wire.

## LibreMetaverse and protobuf-net

| Directory | What it holds | Test |
| --- | --- | --- |
| `libremetaverse/packets/` | What the region sends a viewer, as the datagrams the viewer receives: `LLClientView`'s own `Send...` methods (chat, instant message, generic and streaming messages, teleport, crossing's `EnableSimulator` and `AgentMovementComplete`, kill, coarse locations, money balance, animations, avatar appearance, avatar full and terse updates, prim full updates with flexible, light, projection, sculpt, extended mesh and PBR extra parameters and a texture entry of five faces, prim terse updates, terrain layers) run on a view built without a socket (`PacketTap`) and sent through the real `LLUDPServer` (the library's `ToBytes`, the zero-coding, the sequence number) onto a loopback socket. The time of a move is zeroed in the one packet that carries it. Not recorded: `RegionHandshake` (it carries a random cache id). | `OutgoingPacketGoldenTests` |
| `libremetaverse/parse/` | What a viewer sends and what the library's parser makes of it: `.input.hex` is the bytes (agent update, with and without appended acknowledgements, object add, chat, instant message, appearance, texture entry, extra parameters, circuit code, throttle, acks), `.parsed.txt` the parse field by field, the header, and the packet written again. | `ViewerPacketGoldenTests` |
| `libremetaverse/llsd/` | Every LLSD value type in XML, binary, notation and JSON (the whole tree and each member alone, so one that a format refuses is one line), and read back; documents a viewer or a script sends (XML, notation, JSON, binary: empty and odd values, bad numbers, entities, a DTD); the event queue messages `EventQueueHelper` builds, as the event queue serialises them; the Linden messages the region reads and writes (parcel properties, object media). | `LlsdGoldenTests` |
| `libremetaverse/types/` | The value types the region serialises through the library: UUID, Vector3, Quaternion, Color4, the number conversions, the zero-coding, the texture entry (many faces, read back, written again), texture animation, particle system, the flexible, light, light image and sculpt blocks and the extra parameters. | `TypeGoldenTests` |
| `protobuf/` | Every protobuf contract in the code base (`_contracts.txt`: field numbers, names, types and formats of all of them): the object with null references, with every reference empty and with every member set (values made by `Filler`, the same every run), each written, read back and written again; an empty message; a full message with unknown fields of every wire type added; a truncated one. Every contract is written again after `CompileInPlace`, and the bytes must equal the first. | `ProtobufGoldenTests` |

Object text (`ObjectDump`) writes floats as round-trip text, bytes as hex and members in declaration order. A value that cannot be the same twice (a clock, a random id) is not recorded: the tests set it to a constant.

A contract added or a field added to one changes `_contracts.txt` and the contract's own file: record again, and read the diff (the change is the new field and nothing else).

---

# XML-RPC wire goldens

What `Halcyon.Framework`'s `XmlRpcWire` puts on the wire and what it makes of the bytes it reads, recorded byte for byte (handoff brief 123, D1 part 3: XmlRpcCore 3.2 to 4.0). Under ADR 0047 a 10.0.x process talks to a 10.1 one during a rolling upgrade, and a viewer parses the login answer strictly, so the library under `XmlRpcWire` must change nothing on the wire. The files were recorded on XmlRpcCore 3.2.0.2 (commits before the upgrade) and pass unchanged on whatever library `Halcyon.Framework` uses, except for the differences listed at the end.

A struct built in a `Hashtable` has the order the `Hashtable` enumerates, which changes from process to process, so the recorded bytes have the members of every struct in name order (`Golden.SortMembers`) and every other byte exactly as sent. A struct built in an ordered collection (the `library` set) is recorded in its own order.

To record again, on purpose only: `HALCYON_GOLDEN_RECORD=1 dotnet test tests/Halcyon.WireGoldens.Tests`, then read `git diff` of this directory. A change in a recorded file is a change on the wire.

| Directory | What it holds | Test |
| --- | --- | --- |
| `library/` | Every value type, edge and envelope as a request parameter and as a response value, in the four forms the code writes (indented text of a request and a response, the unindented bytes a client sends, the indented UTF-8 bytes a server sends), fault answers, and the exception where the library throws instead of writing. | `LibraryGoldenTests` |
| `parse/` | What the readers make of the `library` bytes, of untyped, empty, odd and hostile values, of documents (no `methodName`, extra elements, byte-order marks, encodings), and of DTDs and entities. | `ParseGoldenTests`, `EntityGoldenTests` |
| `login/` | The viewer's `login_to_simulator` request as read by the login service, and every answer the login service gives (success, sparse success, each refusal), as the bytes a viewer's parser sees. | `LoginGoldenTests` |
| `methods/grid-*` | The grid server's `simulator_login`, `simulator_data_request`, `simulator_after_region_moved`, `map_block`, `search_for_region_by_name` (with its fault), `register_messageserver` and `deregister_messageserver`: a request as `Send` writes it, the real handler over a fake data layer, and its answer as `SerializeToUtf8` writes it. | `GridServerGoldenTests` |
| `methods/shape-*` | One request and one answer for each of the other grid-internal methods a process serves or calls (message server, user server, regions, friends, appearance, presence, instant messages, land data, `llRemoteData`). The payloads are synthetic, made by the test, not by the handler or the caller: they prove value-type and envelope coverage through `XmlRpcWire`, not any one method's wire, and some member names and types differ from what the real code sends (for example `login_to_simulator` to the messaging server, `logout_of_simulator`, `get_presence_info_bulk`, `get_avatar_appearance`, `update_avatar_appearance`, `get_user_friend_list`, `grid_instant_message`). The per-method evidence is the differential tap over the whole unit suite, run on XmlRpcCore 3.2 and 4.0 (60 direction and method keys, no structural difference), with the `library/` goldens covering every value type those messages use. What a handler does with a request is for its own tests. | `MethodShapeGoldenTests` |

Each `methods/` exchange is four files: `.request.xml` and `.answer.xml` (bytes) and `.request.read.txt` and `.answer.read.txt` (what the reader makes of them).

## Not recorded, on purpose

- Which exception class a malformed value throws, other than "an `XmlException`" (what the HTTP servers catch to answer a 404). XmlRpcCore 3 let .NET's own exceptions through; 4 wraps them.
- Struct member order from a `Hashtable` (see above).
- The one time-of-day member of the login answer (`seconds_since_epoch`), fixed to a constant.

## Known differences on XmlRpcCore 4.0

None is on a message Halcyon or a viewer sends. `KnownDifferencesTests` pins each.

- A document more than 128 elements deep is refused (`XmlRpcOptions.MaxDepth`); 3.2 read 3000 nested arrays (its depth limit is not enforced). The four `nesting-*` inputs (100, 200, 1000, 3000 nested arrays) were removed from `parse/edge-values-*.txt` when the library changed; every other byte of those files is as recorded on 3.2. Nesting of 30 reads the same.
- The reader's limits differ. 3.2's reader has three defaults, `MaxNodeCount` 100000, `MaxCharactersInDocument` 10000000 and `MaxElementDepth` 2048, of which only the node count is enforced: 3.2 refused any document of more than 100000 XML nodes with an `XmlException` ("too many nodes"), and read 50 million characters and 600 nested arrays. 4.0 has no node limit, and refuses a document of more than 10 MiB of characters (`XmlRpcOptions.MaxCharactersInDocument`, 10,485,760) or deeper than 128 elements (the previous item). The node-limit input `wide-60000` (an array of 60000 integers, about 300000 nodes) was removed from `parse/edge-values-*.txt` by commit `08552838`: its 3.2 result was `EXCEPTION System.Xml.XmlException`, which that commit took for a mis-read and is this limit; `KnownDifferencesTests` pins that 4.0 reads it.
  - 4.0 accepts more structured messages than 3.2: a `map_block` answer fails on 3.2 at about 450 regions and on 4.0 at about 5,000. Its character limit could only refuse a message of fewer than 100000 nodes averaging over about 100 characters a node, which no grid-internal message is.
  - Losing the node cap is a small loss of hardening, bounded by the character limit.
  - The HTTP servers' own limits differ by endpoint. `BaseHttpServer` (`MaxXmlRpcRequestBytes`, 1 MiB) and the region are bounded below 10 MiB. The `XmlRpcStreamHandler` endpoints on the user, grid and messaging servers have no byte limit (unchanged by this branch), so the reader's own limits are what bounds them there.
- A script can see different error text. `XMLRPCModule.cs` (about line 714) hands the exception text to the script; for a malformed answer from an external server, a value error now reads "Failed to parse XML-RPC response" instead of 3.2's .NET exception text. This is a script-visible message change, not a change on the wire.
- A fault that is not a struct of an `int` `faultCode` and a `string` `faultString` has `FaultCode` 0 and `FaultString` null on 4.0; 3.2 threw when they were asked for.
- A struct with two members of one name keeps the last on 4.0; 3.2 refused it.
- A struct member or array item that is an empty struct or array inside an array was mis-read by 3.2 (the whole array came back as an empty struct); 4.0 reads it. `array-of-structs.*` and `struct-names-need-escaping.*` are left out of the read goldens for that reason.
