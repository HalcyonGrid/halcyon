# 0001. Thoosa: protobuf serialization of scene objects

- Status: Accepted
- Date: before 2015-09-11 (exact date not recorded)
- Recorded: 2026-11-11, retrospectively from git history

## Context

The OpenSimulator-derived code serializes scene objects (prims and linked groups) to XML, in two layouts named in `OpenSim/Region/Framework/Scenes/Serialization/SceneObjectSerializer.cs`: the "original" format (`ToOriginalXmlFormat`) and "Xml2" (`ToXml2Format`). `InWorldz/InWorldz.Region.Data.Thoosa/Docs/CurrentXml2Example.xml` is a sample of one prim in Xml2. In the first Halcyon commit (65b5afe4, 2015-09-11) a second, binary format also exists.

## Decision

Scene objects are serialized with Thoosa, a protobuf-based serialization engine, wherever it is enabled. XML remains as a fallback and as the reader for old data.

What exists, and since when it is visible:

- `InWorldz.Region.Data.Thoosa` is a shared region module. It registers an `ISerializationEngine` (interface in `OpenSim.Region.Framework.Scenes.Serialization`) in the `ProviderRegistry`. It is on unless the `[InWorldz.Thoosa]` section sets `enable_serialization_engine = false`. The engine has four serializers: scene objects, inventory objects, coalesced objects (several objects in one inventory item) and miscellaneous (keyframe animations). The data classes are `*Snapshot` types marked with protobuf-net `[ProtoContract]` and `[ProtoMember(n)]`, for example `SceneObjectGroupSnapshot` and `SceneObjectPartSnapshot`.
- Callers ask the registry for the engine and use it if present. Inventory save in `Scene.Inventory.cs` falls back to `SceneObjectSerializer.ToOriginalXmlFormat` when it is absent. On load, the inventory serializer's `CanDeserialize` checks a four-byte magic header, `TIG` plus version 1 for a group and `TIC` plus version 1 for a coalesced object, and anything without it is read as XML. The source comment says the major version "would only be changed if Thoosa discontinued use of protobuf in the future". This is the explicit compatibility mechanism between the two formats.
- Region-to-region transfer uses it. `RESTInterregionComms` registers new handlers `/object2/` and `/agent2/` with the comment "new handlers for the Thoosa/protobuf creation messages" alongside the old XML `/object/` and `/agent/` handlers. Objects sent through it are serialized with the `SerializePhysicsShapes` and `SerializeScriptBytecode` flags, and the avatar transit code (`AvatarTransit/SendStates/SendAvatarState.cs`; the crossing sequence is written up in `InWorldz/General_Docs/TransitManager/avatar_transit_sequence.txt`) serializes attachments with `FromCrossing`, `StopScripts` and `SerializeScriptBytecode`. Crossing objects therefore carry physics shapes and compiled script bytecode with them.
- Region persistence uses it for keyframe animation (`MySQLRegionData.cs` stores `KeyframeAnimation` through the engine).
- Render materials, added after the import (b6af36e8, 2015-10-10), were given protobuf persistence in 2c767b56 (2015-10-13) and MySQL support in b531e599 (2015-11-07).
- The `Docs/` directory contains only a class diagram and the XML2 sample. There is no written rationale.

The reason for building Thoosa is not recorded. One code comment in `Scene.cs`, marking a teleport-time appearance repair as "TODO: Remove after thoosa", suggests the authors expected Thoosa to remove a class of data loss in transfers. That is a hint, and it is inference to say more than that. It is also an inference that size and parse cost of XML for crossings and inventory were concerns.

## Consequences

- Any new persisted or transferred field on a prim, shape or inventory item must be added to the matching `*Snapshot` type with a new, never-reused `ProtoMember` number. Wiki `Grid-support` (ADR 0003) says storage and network definitions are extended only in backwards-compatible ways and are migrating to protobuf; this is how.
- Both formats stay readable. Dropping the XML reader would orphan inventory items and objects saved before Thoosa, and dropping the protobuf reader would orphan everything saved since.
- Other serializers reuse the shape of the Thoosa model. The FlatBuffers prim format for the HTML5 viewer (1c4fc039, 2017-02-06; wiki page `Flatbuffer-Prim`) is described there as "based on the thoosa protobuf version".
- Region crossings depend on every participating region running a Thoosa-aware version.

## Evidence

- 65b5afe4: `InWorldz/InWorldz.Region.Data.Thoosa/**`, `OpenSim/Region/Framework/Scenes/Serialization/*`, `OpenSim/Data/MySQL/MySQLRegionData.cs`, `OpenSim/Region/CoreModules/ServiceConnectors/Interregion/RESTInterregionComms.cs`, `OpenSim/Region/Framework/AvatarTransit/SendStates/SendAvatarState.cs`, `OpenSim/Region/Framework/Scenes/Scene.Inventory.cs`.
- 2c767b56, b531e599, b6af36e8, 1c4fc039; `OpenSim/Region/Framework/Scenes/Scene.Inventory.cs` at 3125cc15 (XML fallback still present).
- `Flatbuffer-Prim.md` and `Grid-support.md` in the project wiki.
