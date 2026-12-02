# 0005. LibreMetaverse replaces libopenmetaverse

- Status: Accepted
- Date: 2016-12-05 (first commit); 2016-12-14 (merged)
- Recorded: 2026-11-11, retrospectively from git history

## Context

Halcyon speaks the Second Life viewer protocol through libopenmetaverse (libomv), the .NET library that provides UUID, Vector3, packet definitions, LLSD, asset and folder types and more. Nearly every file in the code base uses its `OpenMetaverse` namespace.

At the import (65b5afe4, 2015-09-11) the repository carried two copies of the library's source: an old `ThirdParty/libomv-0.8.3-source` tree and `ThirdParty/libopenmetaverse`. The old 0.8.3 tree was deleted on 2015-09-22 (f87890d1, 737 files). The server built against prebuilt `bin/OpenMetaverse.dll`, `OpenMetaverse.StructuredData.dll` and `OpenMetaverseTypes.dll`; `ThirdParty/libopenmetaverse` stayed in the tree as source for them until 2026-11-10 (94ea6bc4).

## Decision

In December 2016 Halcyon moved to LibreMetaverse, a fork that continues libopenmetaverse (the name and the retained `OpenMetaverse` namespace show the lineage). The change was made by Paul Whittemore and merged by David Daeschler as pull request #306 ("Updates to support building with LibreMetaverse (updated OMV)", merge 02aacbcd, 2016-12-14).

- e3385406 (2016-12-05): "Updated OMV DLLs from Halcyon-compatible LibreMetaverse", with the warning "This breaks server builds without additional commits (coming)." The binaries were swapped first and the source adapted afterwards. The phrase "Halcyon-compatible" shows the library was built or adjusted for Halcyon's needs; what those adjustments were is not recorded.
- 33dc9cfc (same day): "Lots of updates for the OMV fixes to separate FolderTypes from AssetTypes". Folder types (including the root folder) were previously expressed as `AssetType` values. The commit changes Cassandra and MySQL inventory code, `AssetBase`, `ArchiveConstants`, the capabilities modules and the avatar factory, and reads the old type 9 as the new root type.
- bddc15fa: code adapted to the `UDPPacketBuffer.Buffer.Data` member. aacd27ae: `MapBlockReplyPacket` fixed to include Size blocks.
- 5c9f0834 (PR #308, merged 2016-12-14): "MySQL update to support AssetType.RootFolder move to FolderType.Root". ae306b31 (2016-12-14): replaced the magic number 9 with `FolderType.OldRoot` once the updated library offered it.
- 2017-03: the Phlox binary was rebuilt against LibreMetaverse from NuGet (a3380911, 2017-03-27) and the `lib/` directory gained `LibreMetaverse.dll`, `LibreMetaverse.StructuredData.dll` and `LibreMetaverse.Types.dll` (95670e8b, 2017-03-29). From then on the DLLs are named LibreMetaverse, while the namespace in source stayed `OpenMetaverse` until the 2026 modernization renamed it.

The stated reason is only the AssetType/FolderType separation. Why the project preferred LibreMetaverse over keeping its own copy of libopenmetaverse is not recorded. It is an inference that the project wanted an actively maintained upstream to take fixes from, instead of carrying its own copy.

## Consequences

- Persisted data uses the old numeric root folder type (9). The code reads it as `FolderType.OldRoot`, and inventory and archive code must keep doing so for data written before December 2016.
- The `AssetType` and `FolderType` enums are separate. New code must not store a folder type in an asset type field.
- Any wire-format or type change comes from LibreMetaverse releases, not from patches to a local copy. The Phlox library has its own dependency on it, so the two have to be rebuilt together when the library moves (this is why Phlox was recompiled in a3380911).
- Moving to a newer LibreMetaverse major version is a source-level change because of the namespace; see the 2026 modernization records.

## Evidence

- 65b5afe4: `ThirdParty/libomv-0.8.3-source`, `ThirdParty/libopenmetaverse`, `bin/OpenMetaverse*.dll`; f87890d1.
- e3385406, 33dc9cfc, bddc15fa, aacd27ae, ae306b31, 5c9f0834, ab6d1155 (PR #308), 02aacbcd (PR #306).
- a3380911, 95670e8b; `Halcyon/Halcyon.Data.Inventory.MySQL/*.csproj` at 3125cc15 (references `LibreMetaverse.dll`).
- The research notes name the merge as `02d7e73`; that object does not exist in this repository, and PR #306's merge commit is 02aacbcd.
