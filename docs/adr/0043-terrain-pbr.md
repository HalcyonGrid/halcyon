# 0043. Terrain PBR: a region's four materials stored beside its legacy textures, told to every viewer, their overrides served through ModifyRegion

- Status: Accepted (2026-11-21), with the owner's decisions on its nine questions ("The owner's decisions" below): **one set of ids told to every viewer, storage kept separate** (point 5) and **the asset rule for land relaxed to copy** (point 4). Proposed 2026-11-20; the first draft told only viewers that ask for PBR terrain
- Date: 2026-11-20 (accepted 2026-11-21)
- Decided by: the owner decides; the design is the worker's: handoff brief 61, stage 61a
- Builds on: 0042 (PBR materials: point 3 the document checker, point 5 the asset rule, Amendment 2 the store rewrites every material, the request costs and the wait gate; point 8 sketched this feature), 0022 (the viewer support target: Firestorm's OpenSim build primary, Cool VL Viewer supported; point 6 stored data changes are additive), thoosa/0001 (stored formats), assets/0002 (no asset cache in the simulator), 0027 (Aperture serves the viewers' assets)
- Related: `docs/environment.md` (the other region-level feature: its numbered upgrade, its archive entry, its "which assets a set may name" rule), `docs/estate-capabilities.md` (where an estate's and a region's settings live; the estate permission), `docs/pbr-materials.md` (the shared material code)

## Context

A region has four **terrain detail slots**. The viewers blend them by height (the start heights and ranges are the "elevation ranges") and, since 2024, a slot can name a **PBR
material** instead of a texture: the terrain is then drawn with the material's base colour, normal, metallic-roughness and emissive textures and factors, and a region can scale,
rotate and offset them. Halcyon stores four texture ids and eight elevation numbers per region (`regionsettings`) and nothing else. ADR 0042 point 8 listed this feature as "later,
its own brief"; the owner asked for it. This record is that brief's stage 61a: it reads the protocol, decides the design and stops. Nothing is built before the owner accepts it.

Every claim below carries a level. **Documented**: read in the viewer's source (Firestorm `master`, the OpenSim build, 2026-11-20), file and function named. **Recalled**: not read;
nothing here rests on one for a behaviour without saying so. **Measured**: run. The only measurement is a generated worst-case document size, below; nothing is Measured in Second
Life or in a viewer. **OpenSimulator's own implementation of this feature was not available as text on the machine, so it was not read; what is said of it is Recalled and nothing
is adapted from it.** No Second Life check can settle any of it (the estate tools are an estate-only surface and no script can read the terrain), so the Second Life server's behaviour
is **Recalled** throughout and no check request is written.

### The protocol, as the viewers speak it

**The material ids travel in the old texture slots, with nothing to tell them apart.** **Documented** (`llfloaterregioninfo.cpp`, `LLPanelRegionTerrainInfo::sendUpdate`): the
Terrain tab sends the same three `EstateOwnerMessage` methods it always did: `texturedetail` (four strings, `"<slot 0..3> <uuid>"`), `textureheights` (four strings,
`"<corner> <start> <range>"`) and `texturecommit` (no parameters). In material mode the four ids of `texturedetail` are **material ids instead of texture ids** (the viewer's own
comment: "they both occupy the same slot"); there is no flag. The viewer decides which it holds by which one loads: `LLPanelRegionTerrainInfo::refreshFromRegion` says in a comment
"Are these 4 texture IDs or 4 material IDs? Who knows!" and `LLTerrainMaterials::getMaterialType` picks the texture type when the textures are ready or the materials are not.

**The ids and the elevation ranges come to a viewer in `RegionHandshake`, and only there.** **Documented** (`message_template.msg`, `RegionHandshake`: `TerrainDetail0` to
`TerrainDetail3`, `TerrainStartHeight00` to `11`, `TerrainHeightRange00` to `11`; `llworld.cpp`, `process_region_handshake`; `llviewerregion.cpp`,
`LLViewerRegion::unpackRegionHandshake`). The `RegionInfo` message carries none of them (the brief said it did). The viewer feeds each id to `LLVLComposition::setDetailAssetID`,
which **ignores a null id**, and `LLTerrainMaterials::setDetailAssetID`, which **fetches the one id both as a texture and as a material** (`LLViewerTextureManager::getFetchedTexture`
and `gGLTFMaterialList.getMaterial`). The handshake is the only way a viewer learns the ids, on arrival and after a change: a viewer is sent one when it arrives (Halcyon: when its
client is created) and again after `texturecommit` (Halcyon: `sendRegionHandshakeToAll`).

**Overrides travel through `ModifyRegion`, and only overrides.** **Documented** (`llpbrterrainfeatures.cpp`: `LLPBRTerrainFeatures::queueQuery`, `queryRegionCoro`, `queueModify`,
`modifyRegionCoro`; `llvlcomposition.h`, `llvlcomposition.cpp`, `LLTerrainMaterials::apply`, `setMaterialOverride`):

- `GET {ModifyRegion}` has no query and no body. The viewer reads `success` (a boolean; absent or false is a failure it logs) and `overrides`: an **array of at least four maps**
  (`ASSET_COUNT` is 4; fewer is "Invalid composition format"). Each map is read by `LLGLTFMaterial::applyOverrideLLSD` and compared with the default: a map that overrides nothing
  clears that slot. The viewer then `apply`s all four to its composition and refreshes its panel.
- `POST {ModifyRegion}` is an LLSD **XML** map `{ overrides: [four maps] }` (`requestPostWithLLSD`: `LLSDSerialize::toXML`). Each map is `LLGLTFMaterial::sDefault.getOverrideLLSD(override)`:
  the **same short-key map** the `GenericStreamingMessage` of ADR 0042 carries per face (`tex` up to four ids, `bc`, `ec`, `mf`, `rf`, `am`, `ac`, `ds`, `ti` of up to four maps
  `{ o, s, r }`), and an empty map for a slot with no override. The answer is read as `{ success, message? }`; a failure is only logged. The POST carries **no material ids**.
- What the Terrain tab puts in it: **transforms only** (`LLPanelRegionTerrainInfo::sendUpdate`): the slot's scale, rotation (degrees in the panel, radians sent) and offset,
  written to **all four texture infos** alike, because the terrain shader takes one transform per material, the base colour's (`LLDrawPoolTerrain::renderFullShaderPBR`; a debug build
  asserts the four agree). The panel's own limits are scale -100 to 100, rotation -360 to 360 degrees and offset -999 to 999 (`panel_settings_terrain_transform.xml`). Choosing a new
  material in a slot resets that slot's transform in the panel to the default (`callbackMaterialCommit`).
- **When the viewer POSTs, and in what order.** After `texturedetail`, `textureheights` and `texturecommit`, and **only if the viewer is in material mode and the region announced
  `PBRTerrainTransformsEnabled`**. The viewer's comment: "queueModify leads to a few messages being sent back and forth: POST ModifyRegion, RegionHandshake, GET ModifyRegion". The
  UDP messages and the HTTP POST are independent: **their order of arrival is not guaranteed**.
- **When the viewer GETs.** Once per `RegionHandshake` it processes, **if it holds the `ModifyRegion` capability at that moment** (`unpackRegionHandshake` reads
  `getCapability("ModifyRegion")`; empty means no GET and only a panel refresh). Whether a handshake or the capabilities come first on arrival is not fixed by the viewer: it fetches the
  capabilities in a coroutine (`LLViewerRegionImpl::requestBaseCapabilitiesCoro`) while the circuit opens. A viewer that arrives and is handshaken before it holds its capabilities
  **never asks for the overrides** unless it is handshaken again. The capability is always in its list (`buildCapabilityNames`).
- **A signal for the simulator.** The same list also names `VETPBR`, with the comment "special opensim Capability for signalling PBR Terrain support" (`buildCapabilityNames`,
  Firestorm's addition). Nothing in the viewer uses it but the request, so it is a flag to the region. What OpenSimulator does with it is **Recalled** (that it chooses what a handshake
  carries); it is not read here.
- **`SimulatorFeatures`**: `PBRTerrainEnabled` sets the viewer's `RenderTerrainPBREnabled`, which shows the Terrain tab's "material" check box; `PBRTerrainTransformsEnabled` sets
  `RenderTerrainPBRTransformsEnabled`, which chooses the panel with the transform controls and enables the POST (`LLViewerRegion::setSimulatorFeatures`; `LLFloaterRegionInfo::postBuild`
  builds the panel once, when the floater is built). Neither switches the drawing: the pool draws materials whenever an id loads as one (`LLDrawPoolTerrain::renderFullShader`).
  The viewer reads the capability list in key order and requests `SimulatorFeatures` **when it sets that capability**, after `ModifyRegion` (`LLViewerRegion::setCapability`; the
  request is a coroutine): a `SimulatorFeatures` request from a viewer is proof that it holds every capability the seed gave it.

**Who may change it, in the viewer.** **Documented** (`LLPanelRegionTerrainInfo::refreshFromRegion`): the tab's controls are enabled for the region owner, a god, or an estate manager
(`isEstateManager`, which the handshake carries); the raw upload, download and bake buttons only for the owner or a god. The viewer sends nothing a manager may not. The server's own
rule for the Second Life grid is **Recalled**.

**What the viewer refuses to apply.** **Documented** (`LLPanelRegionTerrainInfo::validateMaterials`): a material that is double sided or whose alpha mode is not opaque or mask is not
sent ("unsupported"), the blank material is always valid, and a material that is not loaded cannot be applied. The shader reads the alpha cutoff only for mask and ignores double
sidedness (`renderFullShaderPBR`), so a blend or double-sided material the viewer never sends would draw as an opaque one.

**The picker.** **Documented** (`panel_region_terrain.xml`: `texture_picker` with `pick_type="material"` and the blank material's id as its default; `lltexturectrl.cpp`): the manager
picks a **material item from their own inventory** (or the library), with no permission filter in the Terrain tab. A material item with a null asset is the blank material. The viewer
does not put the item anywhere and has no object to give it to; **nothing of ADR 0042's "item moves into the object" exists for land**.

**The material asset and its limits** are ADR 0042's. A terrain override's own limits are the ones `applyOverrideLLSD` imposes on any override: `tex` is copied into an array of
four, `am` is cast unclamped, `ti` is read for four infos (all **Documented**, ADR 0042 Context).

**The paint map** (`TERRAIN_PAINT_TYPE_PBR_PAINTMAP`) is a viewer debug feature of a local material set; no message, capability or setting carries a region's paint map to it
(**Documented**: `setPaintType` and `setPaintMap` are called only from the viewer's own settings and menu). It is out of scope and stays so.

**What a viewer that cannot draw PBR terrain does with a material id.** It fetches the id as a texture (`ViewerAsset` `texture_id`). **Documented** (Halcyon's own Aperture, ADR 0027:
`AssetKinds`): `texture_id` is answered only for asset types 0, 12, 18 and 19, so a material (type 57) asked for as a texture is the same `404` as an unknown id. What such
a viewer then draws for a texture that does not load is **Recalled** (a placeholder); the terrain is not drawn as designed in either case. A PBR viewer in a region of textures asks the
same ids as materials and is answered the same `404`: harmless.

**LibreMetaverse 3.3.0** has `TerrainManager.GetTerrainMaterialOverridesAsync` and `SetTerrainMaterialOverridesAsync` (its documentation: mirrors `queryRegionCoro` and `queueModify`;
exactly four entries; "requires edit-terrain rights"), so the headless harness can drive the capability. What exact LLSD they post is not read here; the first harness test of stage
61b measures it and also posts by hand.

### What Halcyon has

- `regionsettings` (rdb base dump): one row per region with `terrain_texture_1` to `_4` (`char(36)`) and the eight elevation columns; the toolkit reads and writes the region
  database (the canaries of AGENTS.md); `RegionSettings.Save()` writes the whole row and is called from many places. **Unchanged by this record.**
- `EstateManagementModule`: `setEstateTerrainBaseTexture` (one `Save()` and a map tile taint **per entry**), `setEstateTerrainTextureHeights`, `handleCommitEstateTerrainTextureRequest`
  (`sendRegionHandshakeToAll`), `sendRegionHandshake(IClientAPI)` (**already per viewer**). `LLClientView`'s `texturedetail` parser uses `Convert.ToInt16` and `new UUID(string)`, which
  throw on garbage, and nothing limits how often a manager sends it. The permission is `Scene.Permissions.CanIssueEstateCommand(agent, false)`: the estate owner, an estate manager, a god.
- `SeedCapModule`: **answers every registered capability whatever the viewer asked for** and reads nothing of the request's body, which is not bounded.
- `SimulatorFeaturesModule` (`AddFeature`, `RemoveFeature`) announces `PBRMaterialSwatchEnabled` and not the terrain keys (tests hold them absent).
- The shared material code (`docs/pbr-materials.md`): `GltfOverride` and its `Normalise`, `GltfMaterialDocument` (`BlankAssetId`, `TryReadAsset`), the asset store's check and rewrite,
  `MaterialAssetUse` (`AgentItemMayBeUsed`, `LibraryItemMayBeUsed`, the per-request asset and inventory reads), `GltfMaterialService.TryTakeInventoryRead` (30 inventory reads an agent a
  minute), `Scene.IsStoredMaterial`, `UuidGatherer.GatherAssetUuids(id, AssetType.Material, ...)`.
- The region database: `region_environment` is the precedent for a per-region feature table (rdb upgrade 2), and the archive's own entry `environment/<region>.xml` the precedent for
  carrying it (`ArchiveWriteRequestExecution`, `ArchiveReadRequest`: first entry only, a bad one logged and left out, a merge load leaves it alone).

### Measured

A generated worst case, not captured from a viewer (the shape of the documents above, every real at its longest text, 17 significant digits): one override map in LLSD XML is
**1723 bytes**; a `POST` body of four of them **6989 bytes**; the Terrain tab's own shape (transforms only, four infos) **4125 bytes**; an archive entry of the four materials and the
four overrides **7220 bytes**. The spike (the generator) is not committed; no code was run in a viewer, in Second Life or in Halcyon for this record.

## Decision

### 1. What is stored, and where

A new table in **region database upgrade 4** (`database/upgrades/rdb/0004-terrain-pbr-materials.sql`: upgrade 3 is the script environment overrides of `llSetEnvironment`; the number is the next free one when the stage is built), `utf8mb4` with `utf8mb4_unicode_520_ci` written out from the start:

```
region_terrain_materials
  region_id   char(36)   PRIMARY KEY            (the region's id; id-mb4)
  material_1 .. material_4  char(36) NOT NULL DEFAULT '00000000-0000-0000-0000-000000000000'   (id-mb4)
  overrides   blob NULL                          (protobuf: a list of GltfOverride, Face = the slot 0 to 3, at most four, none empty)
  updated     int unsigned NOT NULL DEFAULT 0    (seconds, the database's clock)
```

- **One row per region that ever had a material set or an override; no row means "textures, as before".** A **material set** is all four ids non-null (a row with some null is read as no set,
  and logged at Debug). The set and the overrides change together, in one statement, and are held in memory by one region class (`Scene.TerrainMaterials`, a class: rule 2) that is
  loaded when the region starts and **never read per request**.
- **`overrides` is the record ADR 0042 already stores** (`GltfOverride`, thoosa/0001's field numbers, never reused), in a small container contract of its own (a list: field 1), not the
  prim's `RenderMaterials`. It is read through `GltfOverride.Normalise` and a slot of 4 or more is dropped. No new override type, no second checker, no text.
- **Columns of `regionsettings` and a new table were weighed** (Options A): the table wins. The toolkit's tables get no new column (the canaries stay as they are), `RegionSettings.Save()`
  keeps writing only what it wrote, a set and its overrides are one atomic row, and the precedent (`region_environment`) is the same shape.
- The legacy `regionsettings.terrain_texture_1` to `_4` and the elevation ranges are **never overwritten by a material id**. They are what an older region binary, an archive written for one and
  the toolkit keep reading. **No viewer is told them while the region has a material set** (point 5), and a viewer in material mode does not fill its texture pickers from them, so they are
  not a way back for a manager; a textures message that changes an id writes the manager's textures there, as today (point 3).
- The upgrade's checklist is stage T1 of 61b: the script, the base dump with its `INSERT IGNORE INTO schema_version ... ('rdb', 4, ...)` row, `docs/database.md`'s row,
  `tests/Halcyon.IntegrationTests/TextColumns.tsv` and `TextColumnTests` (five `id-mb4` columns: `region_id`, `material_1` to `material_4`), the counts in
  `tests/Halcyon.Database.Tests/SchemaUpgraderTests.cs` and `SqlScriptTests.cs`, the lists and a fresh-dump-and-upgrade test in `HalcyonDatabaseToolTests`, `IRegionDataStore`
  (`LoadTerrainMaterials`, `StoreTerrainMaterials`, `ClearTerrainMaterials`) with `MySQLDataStore`, `NullDataStore` and the test double. A region whose database has not had the
  upgrade logs **one** error that says to run `hc-database --upgrade --type rdb`, serves **no** `ModifyRegion` and announces **neither** key; everything else is as before.

### 2. Old regions and old data

A region that has never had a PBR terrain is stored **exactly as before** (no row, no change to any existing table). Its handshake, its estate tools and its map tile are as before. An
older region binary reading a database that has the table ignores it and **drops nothing it knew**; a PBR terrain set by this version is shown by the older region as the region's
legacy textures (the legacy slots were never touched), without overrides. `docs/compatibility.md` and `docs/upgrading.md` say so (run the rdb upgrade on every region database; until
then the feature is off and not announced). No toolkit canary changes.

### 3. What the estate tools' `texturedetail` does

`texturedetail` stays the one way a viewer sets the four ids. The handler (`LLClientView`, then `EstateManagementModule`) is changed in three ways:

1. **It is parsed safely and decided as one message.** An entry whose slot is not an integer 0 to 3 or whose id does not parse is dropped (no exception on the packet thread); a message of
   more than four entries is refused whole; a null id is ignored, as today. The event carries the whole message (the delegate gains the list; the per-entry event is retired:
   `IClientAPI`, `LLClientView`, `BotClient` and the test doubles are this repository's own).
2. **It is rate limited**: one unit per message, taken before anything is read, `SetsPerAgentPerMinute` **10** per agent (the legacy path included: a manager does not send ten a
   minute). Over it the message is ignored and the manager is alerted with a fixed phrase.
3. **Each id is classified, then the message is decided.** The permission is unchanged (`CanIssueEstateCommand`). An id is a **material** when it is the blank material or equals a
   slot of the region's current set (no read); a **texture** when it equals a current legacy id (no read); otherwise it is **read once through the asset store** and is a material
   when the asset is stored with type 57, and a texture otherwise (a type that is not 57, or an id the store answers is not stored: **as today**, any id is accepted into the legacy slots; a read that **fails** is neither, see the last bullet). At most four
   reads a message. Then:
   - **all textures**: the legacy path exactly as today, per entry. If any id **differs** from the stored legacy id, the region's material set **and its overrides are cleared**
     (the manager chose textures) and the manager is sent the fixed alert "The terrain materials were cleared."; if none differs (a manager editing heights sends the ids it was given), nothing else changes.
   - **all materials and all four slots present**: each distinct id must pass the asset rule of point 4; then the set is stored. The set already stored changes nothing, writes nothing
     and taints no map tile. **A changed set keeps the overrides** (the viewer POSTs the slot's reset transforms next, and the two can arrive in either order: see point 6).
   - **anything else** (a mixture, materials for fewer than four slots, any id the rule refuses, **an asset read that fails**: an outage must not turn four materials into four "textures" written over
     the legacy slots, so only an answer that the id is not stored makes it a texture): **the whole message is refused**, nothing changes, and the manager is sent the fixed alert
     "The terrain materials could not be set." (`SendAgentAlertMessage`; it carries no id and does not say whether an id exists). The viewer's panel never sends a mixture.
   The decision runs **on the manager's own packet thread** (`HandleSynchronized`: ordered with the `textureheights` and `texturecommit` that follow, which must see its result); it blocks
   only that manager's own later estate messages, for at most four asset reads and one inventory read, and the rate limit bounds how often.

`textureheights` is unchanged (the ranges are shared by both modes) and `texturecommit` is unchanged (`sendRegionHandshakeToAll`, whose handshake now carries the material set when the region has one: point 5).

### 4. Which materials a slot may name: ADR 0042 point 5, adapted

There is no object, so no linkset rules and no arriving item (**no wait, no gate**). A caller may set a slot to:

1. the **blank material** (`GltfMaterialDocument.BlankAssetId`; what the viewer sends for an unused slot);
2. a material **the region's current set already has in any slot** (re-applying, moving a material from slot to slot, a manager editing heights);
3. a material item **in the caller's own inventory** that the caller owns with **copy** in its current permissions (owner decision, question 3: not modify and not transfer; the land method
   of `MaterialAssetUse` checks copy only, where `AgentItemMayBeUsed` for a face checks copy, modify and transfer), or a **library** material (`LibraryItemMayBeUsed`);

and the asset must be **stored, of type 57 and pass `GltfMaterialDocument.TryReadAsset`**, read through the asset store, **once for each distinct id in the message, no cache**
(`Scene.IsStoredMaterial`). The agent's inventory and the library are read **once for the message** and only when an id is a stored material that rules 1 and 2 do not name; the read
spends the agent's shared budget (`GltfMaterialService.TryTakeInventoryRead`, 30 a minute: over it rule 3 does not hold for the message). The rule is `MaterialAssetUse` with one new method
for land that shares its private reads (`OwnRights`, `IsStoredMaterial`) and skips the contents rule and the wait; there is no second asset rule and no second checker.

- **The caller is whoever sends the message.** An estate manager who is not the region's or the estate's owner uses **their own inventory** (a manager who is logged in has it loaded
  for the region, as for `ModifyMaterialParams`); the owner's inventory is never read for them; the estate owner is one caller among others and a god is held to the same rule (the rule is
  not a permission). **Modify and transfer are not required** (owner decision, question 3): land has no object to carry restrictions to a next owner, a material is shown to everyone in
  view whatever its permissions, and Cool VL Viewer's own picker for terrain filters on copy alone ("Evidence added 2026-11-21"). A material the caller has no copy of is refused and the
  manager sees the fixed alert.
- The viewer's "no double-sided, no blend" check is the viewer's: Halcyon stores what the checker accepts, since the shader ignores both (**Documented** above).
- Texture ids inside a material or an override are not checked, as in ADR 0042.

### 5. What each viewer is told

- **One set of ids, told to every viewer** (owner decision, question 2). When the region has a material set, `sendRegionHandshake` puts `material_1` to `material_4` in `TerrainDetail0` to `3`
  for **every** viewer; with no set it sends the legacy ids, as it does now. There is **no per-viewer content, no reading of the seed request and no aware or unaware class**. The materials
  are stored apart from the legacy ids (point 1); only what is told is one set. This is how the viewers' own Terrain tab models the slots, and every viewer this project targets draws it: Firestorm's
  OpenSim build, Cool VL Viewer and Kokua each hold a slot's id as a texture or a material by whichever loads ("Evidence added 2026-11-21"). A viewer from before PBR terrain (2024) fetches
  each id as a texture, is answered `404` and does not draw the terrain as designed; that is accepted, for a region whose manager chose PBR only (ADR 0022: such a viewer is not a target). A
  region with no set has **no change at all**.
- **The seed request is bounded and still not read.** `SeedCapModule` answers every registered capability whatever the viewer asked for, as today, but now with `MaxRequestBytes` **32 KiB**
  (a larger body is `413`, unread; a body within the bound is ignored as today). The bound closes the old unbounded body; nothing is parsed or kept.
- **One more handshake, for the order of arrival.** The first time an agent's **`SimulatorFeatures` capability is requested** (a viewer does that only once it holds all its
  capabilities: Documented above), if the region has a material set the region sends **that agent alone** one `RegionHandshake`: a viewer handshaken before it held `ModifyRegion` gets a
  handshake it will follow with a `GET`. A region with no material set sends nothing extra. (The harness cannot reproduce the viewer's order; a real-viewer check does: validation lines.)
- **After a change** (`texturecommit` or an effective `ModifyRegion` POST): a handshake to every agent, root and child (`Scene.Broadcast`), as `texturecommit` does today. The viewer answers
  it with a `GET` of the overrides (Firestorm on every handshake; Cool VL Viewer only in the case below). Handshakes are sent **only after an effective change** (a POST or a message that
  changes nothing sends none), and `RegionHandshakeReply` has no Halcyon handler, so a handshake costs a viewer a packet and no object resend.
- **A recorded limit: Cool VL Viewer re-reads the overrides only when the handshake changed its terrain.** **Documented** (`llviewerregion.cpp`, the `RegionInfo` handler): it sets `changed`
  when any of the four ids or eight heights differs from its composition and calls `GET ModifyRegion` only `if (changed)`. Firestorm GETs on every handshake it processes (above). So, for Cool VL
  Viewer: (a) a POST that changes only transforms is followed by a handshake with the same ids and heights, and Cool VL Viewers in view keep the old transforms; (b) the extra handshake
  above does not make a viewer that held `ModifyRegion` late fetch; (c) the `texturecommit` handshake of a material change can reach a viewer before the POST is applied, and the
  handshake that follows the POST carries nothing new to it. **Stage 61b does not build around this unless the real-viewer check shows it.** The named candidate, not decided: a handshake
  whose four detail ids are **null** and whose heights are the real ones, sent after an effective POST. Cool VL Viewer counts a null id as a change (so it GETs) and
  `LLVLComposition::setDetailAssetID` ignores a null id (`llvlcomposition.cpp:659-666`), as Firestorm's is documented to; but it leans on two viewers' internals, so it is built only if the
  check (T3, T4's validation block) shows the limit: change only transforms and watch a second Cool VL Viewer; enter with a Cool VL Viewer handshaken early.
- **The map tile** is made from the legacy textures and **is not changed by a PBR set** (owner decision, question 7: for now). With one set told, the tile is made from textures that no
  viewer is told, so it will misrepresent a PBR region more as sets are used; that is the reason to come back to it.

### 6. `ModifyRegion`

One capability URL per agent, registered by a new `INonSharedRegionModule` (listed in `RegionModuleCatalog`; a nested public handler class holds the logic for tests), `POST` with
`Caps.RegisterHandler` and `GET` with `Caps.RegisterAdditionalVerb` (never `caps.HttpListener.AddStreamHandler`); removed with the agent's capabilities.

- **`GET`**: any agent that holds the capability, root or child (every viewer queries every region it has a circuit to, and a neighbour's terrain needs its overrides). No permission:
  it is what everyone in view draws. `ReadsPerAgentPerMinute` **60** (`AgentRateLimiter`, `429`). Answer `200`
  `{ success: true, overrides: [four maps] }`, **always exactly four**, each map the slot's override in the viewer's short keys (an empty map for none), written by a new strict writer
  next to `GltfOverrideMessage` that holds the observer's invariants: `tex` at most four entries, `am` 0 to 2, every number finite, written as the shortest single-precision text. The
  answer is at most about 8 KiB (Measured: 6989 bytes for the worst four). It is read from memory: no database, no asset read.
- **`POST`**: a **root agent** standing in the region (a child agent or a stale capability: `403`) who passes `CanIssueEstateCommand(agent, false)` (the estate owner, an estate
  manager, a god; **not** a parcel owner: `403`, nothing read or changed). `MaxRequestBytes` **16 KiB** (more: `413`, unread; the worst honest body is 6989 bytes). `PostsPerAgentPerMinute`
  **10**, **one unit taken before the body is parsed** (`429` and nothing parsed: the request's cost is fixed because the array must have exactly four entries, so there is no
  per-entry count to charge, which is the lesson of ADR 0042 Amendment 2 point 4 applied). The body is read through `LlsdGuard` (XML only, no DOCTYPE or entity, depth and node limits,
  text length 1 KiB); it must be a map with `overrides`, an array of **exactly four maps**; anything else is `400` `{ success: false, message }` with a fixed phrase and **nothing is changed**.
- **Each map is read strictly** into a `GltfOverride` (a new reader in the framework: `GltfOverride.FromLlsd`, the inverse of the writer, with its own hostile-input tests): `tex` an
  array of at most four, each a uuid or undefined; `bc` four numbers, `ec` three; `mf`, `rf`, `ac` numbers; `am` an integer; `ds` a boolean; `ti` an array of at most four maps with `o`
  and `s` of two numbers and `r` a number. A value of the wrong **shape** refuses the whole request (the viewer never sends one); integers where a real is expected are accepted
  (`OSD.AsReal`). Then `GltfOverride.Normalise()`: **a number that is not finite refuses the whole request**; finite numbers are clamped as for faces (metallic, roughness, cutoff and
  colours 0 to 1, transforms to a magnitude of 1e6) and a null texture id is absent; the slot is the position in the array; an empty record means "no override". **The four are
  applied together or not at all.** The viewer's own limits (scale 100, offset 999, rotation 360 degrees) are the panel's and are not imposed: a larger finite value draws a
  stretched terrain and harms nobody.
- **Applied** means stored (one statement, then the memory swapped; a store failure is `500` with the fixed phrase `{ success: false }`, **nothing changed in memory either**). The
  answer is `200` `{ success: true }`, whether or not anything changed. **Overrides are stored whether or not the region has a material set**: the viewer's POST can arrive before the
  `texturedetail` that creates the set (the two are independent), and refusing it would lose the manager's transforms for good. A POST that changes nothing writes nothing and tells no one.
- **After an effective POST** the region sends a handshake to every agent (point 5); viewers answer with a `GET` (Firestorm on every handshake, Cool VL Viewer only when its terrain changed: the limit in point 5). This is the viewer's own sequence (POST, handshake, GET) and also
  makes the handshake that `texturecommit` triggered, which may have reached a viewer before the POST, current.
- **Overrides of a slot whose material changed** are kept by `texturedetail` (point 3) and replaced by the next POST, which the viewer always sends after a material commit when it
  announces transforms (it resets the slot's transform to the default, so its four maps are the manager's whole intent).
- Logs carry the agent's id and exception types; never a body, a map or a capability URL.

### 7. Limits, in one place

| Limit | Value | Where | Refused as |
| --- | --- | --- | --- |
| `ModifyRegion` POST body | 16 KiB (honest worst 6989 bytes) | `RestStreamHandler.MaxRequestBytes` | `413`, unread |
| POSTs per agent per minute | 10, one unit before parsing | `AgentRateLimiter` | `429` |
| GETs per agent per minute | 60 | `AgentRateLimiter` | `429` |
| `texturedetail` messages per agent per minute | 10 | `AgentRateLimiter`, before reading anything | ignored, alert |
| entries of a `texturedetail` | 4 (slots 0 to 3) | handler | whole message refused |
| asset reads per `texturedetail` | at most 4, each id once, none for an id the region already holds | handler | -- |
| inventory reads per message | at most 1, from the shared 30 a minute | `GltfMaterialService.TryTakeInventoryRead` | rule 3 does not hold |
| overrides in a POST | exactly 4 maps | handler | `400`, nothing applied |
| numbers in an override | finite (else the request is refused), clamped as faces | `GltfOverride.Normalise` | `400` |
| the seed request body | 32 KiB, 512 names of at most 64 characters | `SeedCapModule` | `413`; names ignored |
| a terrain archive entry | 64 KiB | the archive reader | entry ignored |

No setting: these are constants (like `EstateCapsModule`'s). A metric is not added (rule 14).

### 8. The announcement

`PBRTerrainEnabled: true` and `PBRTerrainTransformsEnabled: true`, together, through `SimulatorFeaturesModule.AddFeature` by the new module when the region **starts with the whole path
working**: the store's table is readable (a probe at load), the material machinery is there (`Scene.GltfMaterials`, `Scene.IsStoredMaterial`) and `ModifyRegion` is registered. If the table is
missing, neither key is announced and neither capability is registered (a viewer then offers no material check box and the region's terrain is textures only). The two are one flag: the
transforms flag only chooses the viewer's panel and enables the POST, and the capability serves both.

### 9. Archives

An archive (OAR) written by this release has **its own entry**, `terrain-materials/<region name>.xml` (a new `ArchiveConstants.TERRAIN_MATERIALS_PATH`; beside `terrains/`, which holds the
heightmap), **only when the region has a material set or an override**: LLSD XML `{ materials: [four uuids], overrides: [four maps] }`, the capability's own shape. The assets of the four
materials, the texture ids inside them and each override's texture ids are gathered with the existing method (`UuidGatherer.GatherAssetUuids(id, AssetType.Material, ...)`).

- **Load** (not a merge load, which leaves it alone; the entry is held to the point of no return with the settings): the **first** entry only (a warning names how many were left out); at
  most 64 KiB; read through `LlsdGuard`; **checked whole** (four non-null ids, each **stored, of type 57 and passing the checker** because the archive's own assets are loaded first, and in
  the whitelist when the load is filtered; overrides normalised, finite): **a bad entry is logged and ignored and does not fail the load**. **No asset rule of point 4 applies**: an
  archive is the operator's (as EEP's is). A valid entry replaces the region's set and overrides and one handshake follows (the load already sends one).
- **An archive with no such entry, loaded over region settings (not a merge), clears the region's material set and overrides**: its settings replace the region's legacy textures, and a
  leftover set would hide them from every viewer. It is **logged at Info** with the region's name. (Owner decision, question 6; EEP's rule is the other way, and an environment is not hidden behind a legacy value.)
- An older simulator reading a new archive ignores the entry; the legacy settings in it are as before.

### 10. What is not done, on purpose

- **No switch** (no viewer UI for one; Options F). Terrain PBR is what the region's manager chose, announced when the path works.
- **No parcel terrain**, no paint map, no LSL (no function reads or sets them), no change to the map tile.
- **No operator route.** An operator moves a terrain with an archive today. A typed admin API operation (a `terrain-materials` route of the content family, with a scope and a confirm,
  as ADR 0037's content routes are) is a later brief if wanted; nothing here builds it.
- **No remote console, no web GUI** (ADR 0019, 0037).

### 11. Stage 61b (built after the owner accepts this record)

One brief, four steps in order, the whole about two sessions (a window buys about two hours; the step boundaries are safe places to stop):

| Step | Content | Size |
| --- | --- | --- |
| T1 | the rdb 4 upgrade and its checklist; `StoredTerrainMaterials` and the three store methods; the strict `GltfOverride` LLSD reader and writer with hostile tests | small |
| T2 | `Scene.TerrainMaterials` (the memory and the one writer); `MaterialAssetUse` for land; the `texturedetail` path (parse, classify, rule, limits, alert, the changed event); the handshake that carries the set; the seed's 32 KiB bound and the `SimulatorFeatures` trigger | large |
| T3 | the `ModifyRegion` module (GET, POST, limits, the handshake after a change); the announcement; `capability-names.txt`; the harness tests; the real-viewer check of Cool VL Viewer's override fetch (point 5), and the null-id handshake only if it shows the limit | medium |
| T4 | archives (write, gather, load); docs (`docs/pbr-materials.md` gets a "Terrain" section, `viewer-support.md`, `compatibility.md`, `upgrading.md`, `database.md`, `estate-capabilities.md`); `docs/viewer-validation.md`'s new block; the whole harness once | medium |

## Security analysis

- **A hostile `ModifyRegion` body**: bounded in bytes (16 KiB) before the HTTP layer hands it over and in depth, nodes and text by `LlsdGuard`; exactly four maps; each field strictly
  typed; numbers finite or the whole request is refused; clamped; the observer's invariants (four `tex`, `am` 0 to 2) hold by the writer's construction, not by trusting the reader. A
  non-manager and a child agent are refused before the body is parsed. One rate-limit unit is taken **before** any parsing and an empty or malformed body costs it too.
- **A hostile `texturedetail`**: parsed without exceptions; at most four entries; the rate limit is taken before reading; at most four asset reads and one inventory read a message, none
  for ids the region already holds, so a manager's own flood costs at most 40 asset reads and 10 inventory reads a minute (the inventory ones are also in the 30 a minute that
  `ModifyMaterialParams` shares). The manager is a trusted role, but a compromised manager account is bounded, not free. A stored asset of another resident is never read as a
  material unless its id is already in the region's set, in the manager's own material items or in the library; a refusal does not say whether an id exists.
- **A foreign material**: an id seen in another resident's object or terrain is not a right: rule 3 needs the caller's own item with copy, or the library; rule 2 only what the region
  already shows. Transfer is not required (owner decision, question 3), so a manager may set a no-transfer material they hold a copy of; it is shown to everyone in view whatever its
  permissions, as any face's is, and an archive of the region carries its asset under the operator's own rule. What the region shows is not secret (any viewer in view fetches it by id;
  ADR 0042 Amendment 2 point 8). A refusal says nothing about whether an id exists.
- **Floods and amplification**: an effective change costs one handshake to each agent and a `GET` from each viewer that sends one; the handshake is sent only after a change; the changes are limited
  to ten a minute per manager (two limiters, `texturedetail` and POST), so the worst a manager does is about twenty rounds a minute to a region's agents, each a packet and a
  memory read. `GET`s are 60 a minute per agent, in memory only. No loop over agents does I/O.
- **Memory**: a region's record is four ids and four overrides (about 1 KiB); the request is at most 16 KiB; the answer about 8 KiB; the seed request bounded at 32 KiB and nothing kept.
- **The seed request** gets the bound it never had (32 KiB, `413` unread) and is still not read: no new viewer text is parsed and nothing is kept.
- **The asset store's choke point is unchanged** (ADR 0042): every stored material passed the checker and was rewritten; this record stores only ids and Halcyon's own override record.
- **Viewers from before PBR terrain** are told material ids on a region with a set: four texture fetches answered `404` for each handshake, and the terrain not drawn as designed (accepted,
  point 5). **Viewers that draw materials** that are shown one that is later unreadable draw what the viewer draws for an unloadable material (its blank).
- **Logs**: ids and exception types, never a body, an override or a URL; the capability URL is never logged.

## Options considered

- **A. Columns on `regionsettings`.** One table, but the toolkit's table gets four ids and a blob, `RegionSettings.Save()` (called from many places) would write them every time, and
  a set and its overrides would not be one atomic change. The canaries protect that table. Rejected for a new table (`region_environment` is the precedent).
- **B. One set of ids told to everyone, the legacy columns kept: the material ids go in the handshake in place of the texture ids, which is how the viewer's own tab models it.** **Chosen
  (owner, 2026-11-21, question 2)**, replacing the first draft's two sets (option M). Simplest, and the likely Second Life behaviour (**Recalled**). A viewer without PBR terrain asks
  `texture_id` for a material and is answered `404` (Documented above): accepted, since none of the targets is such a viewer. The materials live in their own table (point 1), so
  the legacy columns, the toolkit's table and an older region binary are untouched.
- **C. Overrides stored as the client's LLSD or glTF text.** A second parser and a stored client string the observers would read. Rejected (as ADR 0042 option D).
- **D. Overrides cleared when a slot's material changes.** The viewer POSTs after the UDP messages with no guaranteed order; a POST that arrives first would be cleared by the
  `texturedetail` that follows it, and the viewer never retries. Rejected for "overrides are the next POST's".
- **E. Refuse a POST while the region has no material set.** Same race, same loss. Rejected.
- **F. A switch to turn terrain PBR off** (an estate flag or a setting). The viewer has no UI for it; a region with no material set is simply textures. Not offered (as ADR 0042 option F).
- **G. Trigger the extra handshake from the seed request.** The viewer has not parsed the capabilities yet when the response is written; the handshake could still beat them. The
  `SimulatorFeatures` request proves the viewer holds its capabilities. Rejected.
- **H. Decide `texturedetail` on a worker thread.** The `textureheights` and `texturecommit` that follow need its result in order. Rejected; the work is bounded and rate limited.
- **I. Classify by the manager's inventory item type rather than by reading the asset.** An inventory read is dearer than at most four asset reads, and an id may not be in the manager's
  inventory at all (a texture someone gave them an id of). Rejected.
- **J. A per-estate set shared by every region of an estate.** Halcyon keeps the terrain per region (`regionsettings`), as the viewer's tab says "region". Rejected.
- **K. Move the ids into `ModifyRegion` too.** The viewer does not send them there; the old messages must keep working. Not possible.
- **L. Wait for an arriving item (ADR 0042's gate).** There is no object; nothing arrives. Not needed.
- **M. Two sets (the first draft): material ids told only to a viewer whose seed request names `ModifyRegion` or `VETPBR`, the legacy ids to the rest.** Rejected on 2026-11-21: it was
  chosen so that Cool VL Viewer would not lose its terrain, and the reading of its source shows it is aware by default and draws by whichever kind of id loads. It cost the seed's body reading, a
  flag on `Caps`, per-viewer handshake content and a test matrix of aware and unaware viewers, to protect only viewers from before 2024, which are not targets.

## Consequences

- Firestorm's OpenSim build shows its material check box and, with transforms announced, its transform panel on a Halcyon region, applies PBR terrain, and every viewer in view or next to the
  region is told the materials and draws them by whichever kind of id loads, including the transforms. Viewers from before PBR terrain do not draw it as designed on such a region.
- Cool VL Viewer re-reads the overrides only when its terrain changed (point 5): a transform-only change may not reach a Cool VL Viewer in view. Recorded, not fixed by default; the null-id
  handshake is the named candidate if the real-viewer check shows it.
- One table, one upgrade (the fourth of the region series): an operator runs `hc-database --upgrade --type rdb` on every region database; until then the feature is off and not announced.
- The estate tools' `texturedetail` message is parsed safely and rate limited for textures too (a behaviour change for the legacy path, in a direction a real manager never meets).
- The seed request gains a bound (32 KiB) and is still not read; nothing is kept per agent.
- `SimulatorFeaturesModuleTests` and the harness's `SimulatorFeaturesTests` change (they held the terrain keys absent) and `capability-names.txt` gains `ModifyRegion`, deliberately.
- Facts found that **ADR 0042, ADR 0022 and brief 61 get slightly wrong** (none reverses a decision):
  1. ADR 0042 point 8 says terrain "accepts material ids in the terrain detail slots ... and serves `ModifyRegion` `GET` and `POST` to estate managers". The ids arrive by the old
     `texturedetail` message and leave in `RegionHandshake` (not `RegionInfo`, which the brief says carries them); `ModifyRegion` carries **only overrides**; its `GET` is read by **every**
     agent; only the `POST` is the manager's.
  2. ADR 0042 Context says the terrain keys "switch terrain PBR". They switch the viewer's **UI** (the check box, the transform panel and the POST); the viewer draws a PBR terrain whenever an id loads
     as a material, with or without them.
  3. `docs/viewer-support.md` row for `ModifyRegion` says "Later | PBR terrain (brief 17)": it is brief 61.
  4. ~~ADR 0022's support for Cool VL Viewer is what makes a single set of ids (the viewer's own model) a regression for a supported viewer; this record keeps the legacy set.~~ Withdrawn 2026-11-21: the premise is not borne out by Cool VL Viewer's source ("Evidence added 2026-11-21"). The legacy set is still kept, for viewers that do not ask for PBR terrain and for switching a region back.

## The owner's decisions on the nine questions (2026-11-21)

The first draft carried a recommendation for each. Two changed after the viewers' source was read (2 and 3); the rest were accepted as recommended.

1. **A new table for the materials, not columns on `regionsettings`** (point 1). **Accepted**: the table (rdb upgrade 4); the toolkit's table stays as it is.
2. **Which ids are told** (point 5). **Decided: one set told to every viewer, with the storage kept separate** (the materials in the new table, the legacy columns untouched). The first draft
   recommended two sets so that Cool VL Viewer would not lose its terrain; the source shows it is aware by default and draws by whichever kind of id loads, so every target is told the same.
   Dropped: the seed's body reading, the `Caps` flag, per-viewer handshake content. Kept: the seed's 32 KiB bound and the `SimulatorFeatures` handshake (a viewer handshaken before it held
   `ModifyRegion` still needs one). Cost accepted: viewers from before 2024 do not draw the terrain as designed on a region whose manager chose PBR. The owner's check of Cool VL Viewer in its
   default renderer (`docs/viewer-validation.md`) is still wanted, to see whether a told material draws well there.
3. **The asset rule for land** (point 4). **Decided: relax to copy.** A manager's own material needs copy; modify and transfer are not required. The first draft required all three, as for a face;
   land has no next owner to carry restrictions to, and Cool VL Viewer's own picker asks for copy alone.
4. **A `texturedetail` message that is not four materials or four textures is refused whole, and a textures message that changes an id clears the PBR set** (point 3). **Accepted**, with a fixed
   alert to the manager when a set is cleared, and a failed asset read refusing the message rather than counting as a texture.
5. **Overrides** are the whole record, stored whether or not a set exists, not cleared by a material change (points 3 and 6). **Accepted**, with Cool VL Viewer's re-read limit recorded in point 5.
6. **An archive with no terrain entry clears the region's material set when it replaces the region's settings** (point 9). **Accepted**, logged at Info.
7. **The map tile stays made from the legacy textures** (point 5). **Accepted for now**; with one set told, the tile misrepresents a PBR region, which is the reason to return to it.
8. **No operator route in 61b** (point 10). **Accepted**: later, as a typed admin operation, if operators ask; an archive does it today.
9. **Rate limiting the legacy `texturedetail` too (10 messages a minute per manager)** (point 3). **Accepted.**

## Evidence added 2026-11-21: Cool VL Viewer, read from its stable source

Cool VL Viewer 1.32.4.57 (stable) source was read on 2026-11-21 (items 1 to 5 for the first draft's aware rule, which the owner then dropped, so every viewer below is told the same set; the readings stand); file and line for each point are in [viewer-support.md](../viewer-support.md#cool-vl-viewer-as-read). This record's earlier lines on Cool VL Viewer were not read and were wrong in two places. **Documented**, not run:

1. **It is PBR-terrain-aware in its default configuration.** Its seed request names `ModifyRegion` and, for a grid that is not Second Life, `VETPBR` (setting `OSAdvertizePBRTerrain`, default 2), **whichever renderer is on**. Point 5's rule therefore classes it as aware, and it would be sent the materials, not the legacy ids.
2. **It does not need two sets of ids.** The viewer cannot tell a texture id from a material id in the four terrain slots, registers each id with both the texture and the material fetcher, and uses whichever kind loads (`isPBR`). Option B's regression ("a viewer without PBR terrain asks `texture_id` for a material and is answered `404`") describes a viewer without PBR terrain, which Cool VL Viewer is not.
3. **What it draws depends on its renderer.** With its PBR renderer on (`RenderUsePBR`, off by default) it uses the PBR terrain shader. With the default renderer the terrain is composited on the CPU from the materials' base colour textures, a path the source has (`use_textures = false` in `llvlcomposition.cpp`). That this draws a sensible terrain from Halcyon's materials is **not run**; it is an item in the owner's validation.
4. **Kokua** (Linden Lab's viewer plus patches; `Kokua-NORLV` at `876392bb98`, read 2026-11-21) names `ModifyRegion` and not `VETPBR`, so it is aware by point 5's rule. It draws PBR terrain **only when the region's `SimulatorFeatures` says `PBRTerrainEnabled: true`** (`llviewerregion.cpp:2515-2522`), which point 8 announces to everyone, and it too holds a slot's id as a texture or a material by whichever loads (`llvlcomposition.cpp:210-216`). Not run.
5. **`OSAdvertizePBRTerrain` = 1 sends `VTPBR` instead**, by the setting's comment for 256 m regions only; point 5's rule names `ModifyRegion` or `VETPBR`, and `ModifyRegion` is always in the seed request, so that setting does not change the class.

6. **Cool VL Viewer calls `GET ModifyRegion` only when its terrain changed.** `llviewerregion.cpp`, the `RegionInfo` handler (the `changed` flags from the four ids and eight heights, then `if (changed)`
   and `LLPBRTerrainFeatures::queueQuery`, roughly lines 3190 to 3270); `LLTerrain::setDetailAssetID` returns early on an equal id and `LLVLComposition::setDetailAssetID` ignores a null id
   (`llvlcomposition.cpp:317-328`, `659-666`). Point 5 records the consequences and the null-id candidate. Not run.
7. **Its Terrain tab sends what Firestorm's does.** `LLPanelRegionTextureInfo::sendUpdate` (`llfloaterregioninfo.cpp:2124-2198`): `texturedetail` with four ids of one kind (`"%d %s"`), then
   `textureheights` and `texturecommit`, then, in material mode with transforms announced, the `ModifyRegion` POST of four override maps (`queueModify`, 560-596): transforms only, the same on
   all four texture infos, an empty map for a default slot. Never a mixture. Not run.
8. **Its material picker for terrain filters on copy alone.** `onMatPreviewClicked` (`llfloaterregioninfo.cpp:2306-2320`: `setFilterPermMask(PERM_COPY)`, comment "Terrain materials must be at
   least copy OK"). Firestorm's picker has no filter (Documented above). The basis of the owner's decision on question 3.
9. **A viewer in material mode is shown only the told ids.** `refreshFromRegion` (`llfloaterregioninfo.cpp:2045-2122`) fills the texture pickers from the composition only in texture mode, so while a
   set is told no panel shows the legacy textures (point 1).

What this does not change: the legacy set is stored and kept (point 1), and nothing was built from this reading.

## Evidence

- Firestorm `master` at `8d70b2aadf` (read 2026-11-20): `indra/newview/llpbrterrainfeatures.cpp` and `.h`, `llfloaterregioninfo.cpp` (`LLFloaterRegionInfo::postBuild`,
  `LLPanelRegionTerrainInfo`: `validateMaterials`, `refreshFromRegion`, `updateForMaterialType`, `sendUpdate`, `callbackMaterialCommit`, `initMaterialCtrl`),
  `llvlcomposition.h` and `.cpp`, `lldrawpoolterrain.cpp` (`renderFullShader`, `renderFullShaderPBR`), `llviewerregion.cpp` (`unpackRegionHandshake`, `setSimulatorFeatures`,
  `LLViewerRegionImpl::buildCapabilityNames`, `requestBaseCapabilitiesCoro`, `setCapability`), `llworld.cpp` (`process_region_handshake`), `lltexturectrl.cpp`,
  `skins/default/xui/en/panel_region_terrain.xml`, `panel_region_terrain_texture_transform.xml`, `panel_settings_terrain_transform.xml`, `indra/llprimitive/llgltfmaterial.h` and
  `llgltfmaterial.cpp` (`getOverrideLLSD`, `applyOverrideLLSD`), `indra/llmessage/llcorehttputil.cpp` (`requestPostWithLLSD`), `scripts/messages/message_template.msg`
  (`RegionHandshake`).
- LibreMetaverse 3.3.0's XML documentation (`TerrainManager`).
- Halcyon: `database/halcyon-rdb-base.sql` (`regionsettings`), `database/upgrades/rdb/0002-extended-environment.sql` and the commit that added it (the upgrade checklist),
  `src/Halcyon.Region/CoreModules/World/Estate/EstateManagementModule.cs` (`setEstateTerrainBaseTexture`, `sendRegionHandshake`), `ClientStack/LindenUDP/LLClientView.cs` (`texturedetail`),
  `CoreModules/Capabilities/SeedCapModule.cs`, `SimulatorFeaturesModule.cs`, `ModifyMaterialParamsModule.cs`, `Framework/Scenes/MaterialAssetUse.cs`, `GltfMaterialService.cs`,
  `Scene.Materials.cs`, `UuidGatherer.cs`, `CoreModules/World/Archiver/*`, `src/Halcyon.Framework/Materials/GltfOverride.cs`, `src/Halcyon.Aperture/AssetKinds.cs`;
  `docs/environment.md`, `docs/estate-capabilities.md`, `docs/pbr-materials.md`, ADR 0042 and its two amendments.
- The generated worst-case sizes above (Measured; the generator was not committed).
- Cool VL Viewer 1.32.4.57 stable, source tarball `CoolVLViewer-src-132457` (read 2026-11-21): `indra/newview/llvlcomposition.cpp` (`isPBR`, `setDetailAssetID`, `generateTexture`), `lldrawpoolterrain.cpp`, `llpipeline.cpp`, `llfloaterregioninfo.cpp` (`sendUpdate`, `refreshFromRegion`, `onMatPreviewClicked`, `queueModify`), `llviewerregion.cpp` (`buildCapabilityNames`, `setSimulatorFeatures`, the `RegionInfo` handler), `app_settings/settings.xml` (`OSAdvertizePBRTerrain`, `RenderUsePBR`). Provenance and checksums: `../viewers/coolvlviewer.md` (outside this repository).

## Notes after the review (2026-11-21)

A fresh-context review of stage 61b found the following. None of them changes the accepted text above, which stays as it was decided; these are factual corrections and the one decision the owner made on it.

1. **The limits table (point 7) lists "512 names of at most 64 characters" for the seed request. That limit was not built.** The seed request's body is never read (point 5): it is bounded at 32 KiB and a body over it is `413`, unread, and nothing of a body within the bound is parsed, so there are no names to count. The row's "32 KiB" is true; the rest of it is not.
2. **The bound on a request body is not the `ModifyRegion` POST's alone.** The `GET` has no body in any viewer's request, but `RestStreamHandler` reads one before the handler's own rate limit is asked, so a `GET` without `MaxRequestBytes` buffered whatever a resident sent to its own capability URL. The `ModifyRegion` `GET` is now bounded at 1 KiB (`413`, unread), and every capability handler of the region has a bound; the rule is held by `CapabilityBodyBoundGuardTests` ([pbr-materials.md](../pbr-materials.md#terrain), "Limits").
3. **Point 3 and the Security analysis say a refusal "does not say whether an id exists". The accurate statement is narrower.** The alert is one fixed phrase whatever the reason (an unknown id, a stored material the caller has no right to, a texture among materials, too few slots, a failed read) and carries no id. But the decision of a message of textures plus a probe id is observable: the message is saved when the probe is a texture or is not stored, and refused when it is a stored material, so a manager can learn whether an id is a **stored asset of type 57**. That is not private: `ViewerAsset` (`material_id`) answers any viewer that asks for a stored material by id with no permission check (`AssetKinds.ViewerAsset`), as the existence of a texture is told to every viewer that fetches it. The behaviour stays as decided (a mixture is refused; an id the store does not hold is accepted into the legacy slots); the test of "a refusal says the same whether or not the id exists" now compares the alert across every refusal cause and a separate test pins what the probe tells.
4. **Point 4 says rules 1 and 2 (the blank material, an id the region already holds) name an id with no read, and the same section says every id must be stored, type 57 and pass the checker.** Both could not hold. The code now checks every id: the blank material and the held ids are read once like any other (one asset read for each distinct id of a message, shared with the classification of point 3; never an inventory read), so a store that lost an asset or a hand-edited row cannot put an unusable id back into a set. A message that re-sends the region's own four ids costs four small reads, which the limits table of point 7 ("none for an id the region already holds") no longer states.
5. **Point 3's classification reads the whole asset**, because Chattel and WHIP have no call for an asset's type or size alone. An asset is now loaded only while the message can still be all one kind (the first conflicting id refuses the message and the rest are not loaded), which holds a mixed message to at most the loads up to its first conflict; a message of four textures the region does not hold still loads four. A metadata-only lookup would need a WHIP extension and is not built.
6. **Point 9 and the owner's question 6: a bad entry in an archive whose settings replace the region's now clears the set. This is the owner's decision of 2026-11-21, made on the reviewer's suggestion; the accepted text says a bad entry "is logged and ignored".** The reason is the one point 9 gives for an archive with no entry: the archive's settings put back the legacy textures, and a set the region held would hide them from every viewer. So a corrupt, invalid, too large, unstored or unusable entry is treated as no entry when the archive's settings replace the region's: the set and the overrides are cleared, one Info line says so, and every agent is told. When the settings are not replaced (a merge load, which reads no terrain entry, or an archive with no settings entry) a bad entry is left out and the set stays. A first entry is read to at most 64 KiB and one byte and a later one not at all.
7. **A filtered archive load trusts the creator data the archive itself supplies** (the whitelist is checked against the creators the archive's assets and objects name, as for object filtering), so a filtered load is not a security boundary against a hostile archive.

## Note after brief 95 (2026-11-26)

1. **Point 3's "if none differs, nothing else changes" is withdrawn.** It said a manager editing the heights "sends the ids it was given", so a textures message whose ids equal the stored legacy ones must not clear the set. While a region has a set it tells every viewer the **materials** and never the legacy ids (point 5), so a viewer in texture mode was not given them; a message of four textures is the manager choosing textures, and the set and its overrides are cleared whatever the ids are (a message that is the told materials, which a viewer sends when it cannot tell textures from materials, is a message of materials and takes the other path). The owner's walk (card 15, 2026-11-26) found "back to textures" did not stick. A region with nothing to clear still writes nothing and says nothing.
2. **Point 4's rule 2 stands, and the walk line for it changes.** The viewer sends asset ids and never item ids, so the region can name an item only by its asset. An asset the region's current set already shows is named without a look at the manager's inventory, because a manager who owns none of the materials (a second manager, or the estate owner after the first manager chose them) must be able to press Apply after editing the heights; a material the region does not already show needs an item of the manager's own with copy, or a library item. A no-copy material is refused only when the region is not already showing it.

## Note after brief 98 (2026-11-27)

1. **Point 4's rule 3 is withdrawn for land, for now** (owner decision 2026-11-27). A terrain slot may name the blank material, a material the region already has, or **any stored, type 57 material that passes `GltfMaterialDocument.TryReadAsset`**: no item of the caller's inventory, no library item, no copy permission is asked, and the agent's inventory and the library are no longer read for a `texturedetail` message (`MaterialAssetUse.MayNameOnLand` takes only the asset id; `AgentItemMayBeUsedOnLand`, the land inventory read and the use of the shared 30-a-minute inventory budget on this path are gone). The rest of point 4 stands: the whole-message rule (four slots, all materials, else refused with the fixed alert), the rate limit, the "stored and valid" check and the one read for each distinct id. The per-face rule of ADR 0042 point 5 (`ModifyMaterialParams`, `AgentItemMayBeUsed`) is untouched.
2. **Why.** The legacy texture path that a viewer without PBR terrain uses (`HandleTerrainDetailTextures` to `SetLegacyTerrainTextures`) checks neither the inventory nor any permission on the ids it is given: any estate manager (`CanIssueEstateCommand`, the test every estate message uses) may name any texture id, and the materials are now held to the same. A material is shown to every viewer in view whatever its permissions (point 4's own argument for relaxing to copy, now taken to its end), so no restriction on the next owner is lost on land. And it is **unmeasured in Second Life**: the owner could not try it (the group role of the account lacks the ability) and expects but cannot prove that materials follow the texture rules.
3. **Rule 2 is now moot**: it existed to let a manager who owned none of the materials re-apply the set the region already showed; every stored material is named alike, so it names nothing that rule 3's withdrawal did not already. The code still classifies an id of the region's set without a read (point 3), and still checks it is stored and valid.
4. **The owner may reinstate rule 3.** It is a one-method change (`MayNameOnLand` and `Scene.NewTerrainMaterialAssetUse`) and the old tests are in the history of `MaterialAssetUseLandTests` and `TextureDetailTests`. The text above, including the owner's decision on question 3 ("relax to copy"), stays as it was decided and is superseded by this note for land.
