# 0007. Preserve persisted and wire formats during modernization

- Status: Accepted
- Date: 2026-11-12

## Context

Chattel 3.0 is a full modernization. The public API may change, and the unused
Rackspace Cloud Files backend will be removed, but existing grids hold assets
written by earlier Chattel versions. Local storage, the write cache, protobuf
serialization, and WHIP communication all have byte-level behavior that may be
consumed by data or services outside this repository.

Updating the target framework or serializer package can change behavior without
an obvious source change. Passing ordinary unit tests alone would not show that
old files remain readable or that existing WHIP peers still understand messages.

## Decision

Treat the following existing formats as compatibility contracts during the 3.0
modernization:

- `StratusAsset` protobuf serialization, including member tags, Guid and
  DateTime encoding, and null/empty values.
- Local asset paths and `.pbasset` contents.
- The write-cache header and 17-byte record layout, including recovery behavior.
- WHIP request, response, and asset framing used by the client and server.

Before changing code or dependencies that can affect these formats, add
characterization fixtures produced by the current implementation and pinned
dependencies. Verify that the proposed implementation reads existing fixtures
and writes the same bytes where the format is intended to remain stable. Include
tests for write-cache restart and recovery, not only serialization in memory.

Do not change a format as an incidental effect of modernization. If a format
change is needed, make it a separately reviewed decision with an explicit
migration and compatibility plan before implementation. This policy does not
prevent the separately approved public API breaks or Cloud Files removal in 3.0.

## Consequences

The migration carries golden fixtures and compatibility tests, and serializer
upgrades are gated on their results. Some dependency upgrades may need custom
configuration or a different implementation to preserve existing bytes. A
necessary incompatible format change will add migration work and requires its
own decision; no such change is approved by this ADR.

Passing the fixtures provides evidence for the covered cases. It does not by
itself establish crash durability, compatibility with every historical asset,
or interoperability with every WHIP server version.

## Evidence

- `Source/Chattel/CloudFilesProvider/StratusAsset.cs`: protobuf member tags 1–9
  and WHIP asset conversions.
- `Source/Chattel/AssetStorageSimpleFolderTree.cs`: Guid-derived path layout and
  protobuf-backed `.pbasset` files.
- `Source/Chattel/WriteCache.cs` and `WriteCacheNode.cs`: `WHIPLRU1` header,
  record layout, and recovery behavior.
- `Source/Chattel/AssetServerWHIP.cs` and the WHIP client source:
  `RemoteServer`, `ClientRequestMsg`, and `ServerResponseMsg`.
- `docs/modernization/baseline-and-design.md`: baseline findings and proposed
  characterization fixtures for Chattel 3.0.
