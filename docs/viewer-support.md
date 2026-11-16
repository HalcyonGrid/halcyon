# Viewer support

What current viewers need from a simulator, what Halcyon provides, and the plan to
close the gap. The decision behind it is ADR 0022. This document is the working
reference: update a row in the same commit as the change that alters it.

## Target viewers

| Viewer | Status for Halcyon | Why |
| --- | --- | --- |
| **Firestorm, OpenSim build** (7.x) | **Primary target.** Every feature is tested against it. | The viewer most Halcyon and OpenSim users run. Its OpenSim build keeps fallbacks that Linden Lab's viewer dropped (client-side baking, UDP assets, legacy Windlight, Vivox) and adds the modern paths (AISv3, ViewerAsset, EEP, PBR, WebRTC). It keeps UDP fallbacks for every inventory operation **except folder creation**, which has had no UDP path since 6.6.16 (Linden Lab's DRTVWR-567): it creates folders only through AISv3 or a `CreateInventoryCategory` capability, so **Firestorm 7 needs AISv3 (brief 18)**; Halcyon will not offer the capability as a stopgap (owner's decision, 2026-11-15). Firestorm 6.6.3 to 6.6.15 are the last versions that create folders over UDP. |
| **Cool VL Viewer** | Supported, tested before a release. | Actively maintained (1.32.4 stable, September 2026); fully OpenSim-compatible by its own description, including viewer-side baking and Lightshare. |
| **Kokua** | Supported on a best-effort basis. | Maintained (26.2, May 2026); Second Life and OpenSim. |
| Alchemy, Singularity, others | Not targeted. | Not updated in over a year (Alchemy's last build was a January 2025 beta, by the 2026 viewer round-ups), or long abandoned. |
| **Linden Lab's Second Life viewer** | **Not a target; the protocol reference.** | It has no client-side baking (avatars would not rez without a server-side bake service), uses only Second Life's voice, and has no third-party grid selection. Its source is the most precise description of the current protocol, so plans cite it. |

## Method

On 2026-11-12, `indra/newview/llviewerregion.cpp` was read from the `develop` branch of
`secondlife/viewer` and the `master` branch of `FirestormViewer/phoenix-firestorm`: the
list of capabilities each requests at region connection (116 and 118 names). That list was
compared with the capabilities Halcyon registers (41). The Firestorm sources for
appearance, texture and asset fetching, inventory fetching, environment and voice were read
for their `#ifdef OPENSIM` branches, which show what Firestorm still supports only for grids
like this one. Viewer source is read for the protocol only; no viewer code is copied.

## The gap

Legend for "Halcyon today": **yes**, **partial**, **no**. "Plan" names the handoff brief.

| Area | What current viewers do | Halcyon today | Plan |
| --- | --- | --- | --- |
| **Automated viewer-level test** | n/a | **yes** (brief 14, `tests/Halcyon.ViewerTests`): a LibreMetaverse client logs in to a grid-mode simulator and tests login, the event queue, inventory fetch, `GetTexture` through Aperture, rez, chat, teleport and logout; the human checklist is [viewer-validation.md](viewer-validation.md) | later briefs add their tests there |
| Capability names | Both viewers request `FetchInventory2`, `FetchInventoryDescendents2`, `FetchLib2`, `FetchLibDescendents2`, `UpdateScriptAgent`, `UpdateScriptTask`, `NewFileAgentInventory` | yes; the nine old names no viewer requests (`WebFetchInventoryDescendents`, `FetchInventory`, `FetchInventoryDescendents`, `FetchLib`, `FetchLibDescendents`, `UpdateScriptAgentInventory`, `UpdateScriptTaskInventory`, `ObjectAdd`, `NewFileAgentInventoryVariablePrice`) were removed by **14**, checked in both viewers' `llviewerregion.cpp` (neither lists them; Cool VL Viewer's source could not be fetched, see STATUS.md). The names the seed offers are pinned by `tests/Halcyon.ViewerTests/capability-names.txt` | **14** (done) |
| Simulator features | `SimulatorFeatures` drives many viewer switches. Firestorm reads: `MeshRezEnabled`, `MeshUploadEnabled`, `PhysicsShapeTypes`, `AvatarHoverHeightEnabled`, `DynamicPathfindingEnabled`, `RenderMaterialsCapability`, `MaxMaterialsPerTransaction`, `god_names`, `BakesOnMeshEnabled`, `AnimatedObjects`, `MaxAgentAttachments`, `MaxProfilePicks`, `MaxTextureResolution`, `PBRTerrainEnabled`, `PBRMaterialSwatchEnabled`, `PBRTerrainTransformsEnabled`, `GLTFEnabled`, `LuaScriptsEnabled`, `VoiceServerType`, `LSLSyntaxId`, `HostName`, `stun-servers`, and in `OpenSimExtras` `GridName`, `GridNick`, `GridURL`, `map-server-url`, `search-server-url`, `destination-guide-url`, `currency-base-uri`, `ExportSupported`, `say-range`, `shout-range`, `whisper-range`, `MinPrimScale`, `MaxPrimScale`, `MaxPhysPrimScale`, `MinSimHeight`, `avatar-picker-url`, `GridStatus`, `GridStatusRSS` | announced, and true: `MeshRezEnabled` (`MeshEnabled`), `MeshUploadEnabled` (only with `[Mesh] AllowMeshUpload` too), `PhysicsShapeTypes` (convex, none, prim), `AvatarHoverHeightEnabled`, `DynamicPathfindingEnabled` (false), `RenderMaterialsCapability` and `MaxMaterialsPerTransaction` (while `[RenderMaterials]` is on), `OpenSimExtras`: `GridName`, `GridNick`, `GridURL` (`[GridInfo] login`), `currency-base-uri` (`[GridInfo] economy`), `search-server-url`, `map-server-url`, `destination-guide-url` (`[SimulatorFeatures]`), `ExportSupported`, the chat ranges, each only when configured. Not announced, on purpose, because Halcyon does not do it: `BakesOnMeshEnabled` and `AnimatedObjects` (**15**), `GLTFEnabled` and the PBR keys (**17**), `LSLSyntaxId` (**20**), `LuaScriptsEnabled`, `VoiceServerType`, `MaxTextureResolution`, `HostName`, `stun-servers`. **Not yet: `god_names`** (needs a list of users at or above an administrator god level, which the region cannot read: the grid server would have to answer it, and the administrator level is a setting brief 10 introduces) | **14** (done except `god_names`; each feature brief adds its own switch) |
| Asset download | Linden viewer: `ViewerAsset` only. Firestorm: `ViewerAsset`, else `GetTexture` / `GetMesh` / `GetMesh2`, else UDP | `GetTexture`, `GetMesh` (served by Aperture, which is part of Halcyon since **25**, limits bandwidth and pauses as the C++ server did, and is mandatory since 2026-11-16: the simulator serves neither); UDP `RequestImage` and `TransferRequest` | **25** (done) makes Aperture serve `ViewerAsset`; **14** (item 6, done) registers it, as the same Aperture URL as `GetTexture` and `GetMesh` (`AssetCapsModule`; Aperture is always used); **19** retires UDP |
| Task inventory | `RequestTaskInventory` (`GET {cap}?task_id={prim}[&inventory_serial={n}]`: an LLSD map with `inventory_serial` and `contents`, the items; `304` when the viewer has that serial) to read a prim's contents, and `CreateTaskInventoryItem` (`POST` an LLSD map: `object_id`, `inventory_type`, `asset_type`, `sub_type`, `name`, `description`, `permissions`, `params`; the answer has `success`, `item_id`, `name` or `message`) for the New Script and New Notecard buttons. Both viewers use them when the region offers them and fall back to the UDP and Xfer path | **done** (`TaskInventoryCapsModule`): both capabilities, with the UDP and Xfer path kept beside them. Contents and secrecy are the Xfer file's (only the item's owner is told the asset and the description). Creates LSL scripts (started unless `params.enabled` is false) and notecards (`params.text` as the start text); anything else, and Luau, is refused with `success: false` and a `message`. Not sent: a script's `running` and `faulted` flags | **14** (done); **19** decides the UDP path's removal |
| Inventory | AISv3 (`InventoryAPIv3`, `LibraryAPIv3`) preferred by both; `FetchInventoryDescendents2` otherwise; Firestorm keeps UDP fetch only for OpenSim. Even with AIS, both move and copy items and folders, and create items, over UDP | **AISv3** (`InventoryAPIv3`, `LibraryAPIv3`) for the requests the target viewers make (fetch to a depth, fetch an item, links and the current outfit, orphans, create folders and links, replace links, update, remove, purge, copy a library folder; `docs/inventory/api.md`), and `FetchInventoryDescendents2`, `FetchLibDescendents2`, `FetchInventory2`, `FetchLib2`, all served by the inventory service (`Halcyon.InventoryServer`, ADR inventory/0002) at URLs the region hands out; UDP | **18**: the service, the fetch capabilities and AISv3 done (stage B), and the service is in the container images and the Compose test grid (stage C); the owner's Firestorm 7 run on that grid is the check against the real viewer (`docs/viewer-validation.md`, brief 18); **19** retires UDP fetch |
| Inventory thumbnails | `InventoryThumbnailUpload`, a thumbnail field on items and folders | no | **18** |
| Inventory system folders | At start-up the viewer looks for the folders it keeps by type under the root (`LLInventoryModel::createCommonSystemCategories`): Favorites (23), Current Outfit (46), My Outfits (48), Received Items (50), Settings (56), Materials (57), and creates the ones it does not find, which Firestorm 6.6.16 and later can no longer do over UDP. Without Current Outfit, wearing records nothing | every account has the root, the 14 original folders and these six: one definition (`InventorySkeleton`) makes a new account, and the login adds any of the six an older account lacks. Every folder change (UDP and AISv3) is checked by `InventoryFolderRules` (the root and the system folders are never moved, re-typed or removed; no loops, no zero parents), and the login repairs an account whose root was lost (it has none, or two, with a zero parent) | **27** (done); **18** (AISv3) uses the same rules |
| Avatar appearance | Linden viewer: server-side baking only. Firestorm OpenSim: client-side ("legacy") baking still supported, checks the region's bake version | client-side baking, 6 bake slots (`BAKE_INDICES` 8, 9, 10, 11, 19, 20) | **15**: **Bakes on Mesh** (11 slots: adds left arm, left leg, aux 1 to 3) with client-side baking. Server-side baking is not planned (ADR 0022) |
| Animated mesh (animesh) | `ObjectAnimation` UDP message, `ObjectAnimation` capability, LSL `llStartObjectAnimation` and friends | no | **15** |
| Environment | EEP: `ExtEnvironment` capability, settings assets (sky, water, day cycle), `UpdateSettingsAgentInventory` / `UpdateSettingsTaskInventory`, per-parcel environment. Firestorm translates legacy Windlight only for OpenSim | legacy Windlight through `EnvironmentSettings` | **16**: EEP, with conversion of existing region settings; **19** retires the legacy capability |
| Materials | PBR (glTF) material assets, `ModifyMaterialParams` capability, `GenericStreamingMessage` for per-face overrides, `UpdateMaterialAgentInventory` / `UpdateMaterialTaskInventory`; terrain PBR; legacy (Blinn-Phong) materials still drawn | legacy materials (`RenderMaterials`) | **17** |
| Voice | Linden: WebRTC only (grid-wide in Second Life since 2026-05-05). Firestorm OpenSim: Vivox for OpenSim grids, WebRTC when the region says `voice_server_type = webrtc` | Vivox module (InWorldz contract era) | **Later** (ADR 0023): Halcyon will build its own WebRTC voice, not in this release. Vivox is ending for grids like this one, so voice has no supported future path until then |
| Display names | `GetDisplayNames`, `SetDisplayName` | no | **20** |
| Profiles | `AgentProfile`, `UploadAgentProfileImage` (replaces the old UDP profile messages and web profiles) | UDP profile messages | **20** |
| Social and groups | `AcceptFriendship`, `DeclineFriendship`, `AcceptGroupInvite`, `DeclineGroupInvite`, `ReadOfflineMsgs`, `GroupAPIv1` (group member list) | UDP; `GroupMemberData` | **20** |
| Estates and regions | `EstateAccess`, `EstateChangeInfo`, `DispatchRegionInfo`, `RegionObjects` (region object list), `LandResources`, `AttachmentResources` | UDP | **20** |
| Scripting UI | `LSLSyntax` (keyword file for the editor), `ScriptDefinitions` | no | **20** (generated from Phlox's function table) |
| Experiences, pathfinding, Lua (SLua), puppetry, game controller, marketplace, `ViewerBenefits` | Second Life only | no | **Not planned** (ADR 0022) |
| Variable-size regions | Firestorm supports them on OpenSim | no | **Not planned now** (ADR 0022): physics, terrain, map and crossings all assume 256 m |

## Sources

- Viewer source, read 2026-11-12: `secondlife/viewer` (`develop`) and
  `FirestormViewer/phoenix-firestorm` (`master`), files `llviewerregion.cpp`,
  `llvoavatarself.cpp`, `llappearancemgr.cpp`, `lltexturefetch.cpp`,
  `llviewerassetstorage.cpp`, `llaisapi.cpp`, `llinventorymodelbackgroundfetch.cpp`,
  `llenvironment.cpp`, `llvoiceclient.cpp`.
- Second Life release notes and the weekly viewer summaries at modemworld.me (2026),
  including "WebRTC goes grid-wide in Second Life, May 5th, 2026".
- OpenSimulator 0.9.3.0 release notes (PBR materials and terrain PBR, reflection probes) and
  the OpenSimulator Community Conference talk on WebRTC voice for OpenSimulator.
- Cool VL Viewer and Kokua entries in the Second Life Third Party Viewer Directory and
  their 2026 release notes.
- LibreMetaverse 3.3.0 (the protocol library Halcyon uses) already defines
  `GenericStreamingMessage`, `ObjectAnimation`, `LargeGenericMessage` and the Bakes on
  Mesh bake slots, checked in the package on 2026-11-12.
