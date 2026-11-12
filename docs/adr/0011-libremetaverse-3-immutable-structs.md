# 0011. Stay on LibreMetaverse 3 and adapt to its immutable structs

- Status: Accepted
- Date: 2026-11-11

## Context

LibreMetaverse 3.0 (June 2026) renamed its root namespace from `OpenMetaverse` to `LibreMetaverse` and made `Vector3`, `Quaternion` and `Color4` read-only structs. The last release with mutable structs and the old namespace is 2.6.10.

Halcyon assigned vector components in about 550 places. Worse, two serializers rely on writable members: `XmlSerializer` writes a read-only struct as an empty element and reads it back as zeroes, with no error. That XML is how object assets, OAR files, parcel data and offline messages are stored. A build on LibreMetaverse 3 compiled cleanly and would have zeroed positions, rotations and scales on the first save. The existing serialization tests caught it.

## Decision

Use LibreMetaverse 3.3.0, the maintained line, and pay the cost once:

- `OpenSim.Framework.VectorExtensions` provides `WithX/Y/Z/W` and `WithR/G/B/A`; `v.X = n` becomes `v = v.WithX(n)`.
- Every XML-serialized `Vector3` or `Quaternion` member is `[XmlIgnore]` and paired with an `XmlVector3` or `XmlQuaternion` surrogate property that carries the original element name (`XmlSurrogates.cs`). The XML is unchanged from what LibreMetaverse 1.x produced.
- `XmlSerializationGuardTests` walks the types handed to `XmlSerializer` and fails if such a member is added without a surrogate. It also loads XML in the stored format.
- Protobuf contracts for the two structs are supplied by surrogates (`ProtobufSurrogates.cs`).
- Types LibreMetaverse 1.x carried for Halcyon and 3.x does not (`OutgoingPacket`, `J2KLayerInfo`, the LitJson to OSD conversion) now live in this repository.

The alternative, pinning 2.6.10, avoids all of this today and leaves the migration for later against a library line that will stop receiving fixes.

## Consequences

- protobuf-net had the same class of problem, differently: the LibreMetaverse 1.x build Halcyon used declared protobuf contracts on `Vector3` and `Quaternion`, and 3.x does not. `ProtobufSurrogates` registers surrogates with the old member numbers from a module initializer; `ProtobufSurrogateTests` pins the wire format. The Thoosa fixtures themselves are still parked in `tests/legacy/Thoosa` and should be revived.
- Any future reflection-based serializer needs the same scrutiny.
- New XML-serialized root types must be added to the guard test's list by hand.

## Evidence

- Commits 2ceeabb2 (rename), 9b198559, e09bd4cb, b5eae67f. `OpenSim/Framework/XmlSurrogates.cs`, `OpenSim/Framework/ProtobufSurrogates.cs`, `OpenSim/Region/FrameworkTests/XmlSerializationGuardTests.cs`.
- LibreMetaverse.Types 2.6.10 declares `public struct Vector3` with `public float X`; 3.0.4 and later declare `public readonly struct Vector3` with `public readonly float X` (checked by decompiling the packages).
