# 0042. PBR (glTF) materials: face references in the extra parameters, overrides in the render materials record, every material document checked and rewritten

- Status: Accepted (2026-11-20, the owner, with every recommended answer to the seven open questions below; proposed 2026-11-20)
- Date: 2026-11-20
- Decided by: the owner (2026-11-20); the design is the worker's: handoff brief 17, design session
- Builds on: 0022 (the viewer support target; point 2 names PBR materials, point 6 says stored data changes are additive), thoosa/0001 (stored formats), 0011 (LibreMetaverse 3), assets/0002 (no asset cache in the simulator), 0027 (Aperture serves the viewer's assets)
- Related: the extended mesh parameter of animated mesh (`docs/animated-mesh.md`), whose storage pattern this record follows; the settings assets of EEP (`docs/environment.md`), whose document checks and "which assets a set may name" rule this record follows

## Context

Second Life added physically based materials in 2023 and 2024: a face of an object can name a **material asset**, a small glTF 2.0
document (base colour, normal, metallic-roughness and emissive textures, their factors, alpha mode, double-sidedness, texture transforms),
and can carry a per-face **override** of any of those values. Firestorm's OpenSim build draws them and offers the material editor and the
PBR tab of the build tool when the region offers the material capabilities. Halcyon has none of it: it stores the legacy (Blinn-Phong)
materials of 2015 (`RenderMaterials`, the `RenderMaterials` capability) and nothing else.

Every claim below about a viewer or Second Life carries a level: **Documented** (read in the viewer source, file and function named; the read
is Firestorm `master` at `8d70b2aadf`, the OpenSim build's source, on 2026-11-20), **Recalled** (not read; nothing below rests on one for a
behaviour without saying so) or **Measured** (run). The only measurements are of Halcyon itself (the spike, below); nothing here is Measured
in Second Life. Where this record speaks of Cool VL Viewer, the level is that of its stable source, 1.32.4.57, read on 2026-11-21 (Amendment 3).

### The protocol, as the viewers speak it

**A face's material is an extra parameter.** **Documented** (`llprimitive.h`, `LLNetworkData` and `LLRenderMaterialParams`; `llprimitive.cpp`,
`LLRenderMaterialParams::pack`, `unpack`, `setMaterial`, and `LLNetworkData::isValid`): type **`0x80`** (`PARAMS_RENDER_MATERIAL`; `0x90` is the
reflection probe, `0x50` is "reserved, used on server-side"), data a count byte then, for each entry, a **face index byte and a 16-byte asset id**;
a face with no material has no entry; `pack` caps the count at **14** ("limited to 255 bytes"); `isValid` wants a size greater than 1. The
whole extra parameters field of `ObjectUpdate` is `Variable 1`, so **255 bytes for all parameters together** (`message_template.msg`).

**The viewer never sends that parameter.** **Documented** (`llviewerobject.cpp`, `LLViewerObject::parameterChanged`: an assertion that the
render material is never sent by `ObjectExtraParams` "as it will get out-of-sync"; `setRenderMaterialID` predicts locally and queues the change
for the capability; `setRenderMaterialIDs` applies what the region sends, face by face). The region's object update is the only source of a face's
material for every viewer, the one that changed it included.

**Changes go through `ModifyMaterialParams`.** **Documented** (`llgltfmateriallist.cpp`: `queueModify`, `queueApply`, `queueUpdate`,
`flushUpdatesOnce`, `modifyMaterialCoro`, and the debug-build check `is_valid_update`): a `POST` of an LLSD array of at most **255** maps
(`MAX_TASK_UPDATES`), each `{ object_id: uuid, side: integer, asset_id?: uuid, gltf_json?: string }`. With `asset_id` it applies a material
(a null id removes it) and `gltf_json` is the face's override to go with it (`""`, none); without `asset_id` it replaces the face's override
(`""` clears it). `side` is a face index; the validity check allows `-1`. The answer is read as `{ success: bool, message? }`; the viewer only
logs a failure and refreshes its panel. The override is a whole glTF document, written by `LLGLTFMaterial::asJSON` (tinygltf), in which a
texture id of `ffffffff-ffff-ffff-ffff-ffffffffffff` (`GLTF_OVERRIDE_NULL_UUID`) means "override to no texture", a null id "not overridden", and
a factor equal to the glTF default "not overridden" (`getOverrideLLSD` compares with `getDefault*`); the extras `override_alpha_mode` and
`override_double_sided` mark an alpha mode or sidedness that is overridden to its default.

**Overrides reach observers in `GenericStreamingMessage`.** **Documented** (`message_template.msg`; `llgenericstreamingmessage.cpp`,
`LLGenericStreamingMessage::unpack`; `llviewergenericmessage.cpp`, `process_generic_streaming_message`; `llgltfmateriallist.cpp`,
`applyOverrideMessage`; `llgltfmaterial.cpp`, `getOverrideLLSD` and `applyOverrideLLSD`): method **`0x4175`**, the data **LLSD notation**
`{ id: <local id>, te: [faces], od: [one override map per face] }`, each map with the short keys `tex` (array of up to four texture ids),
`bc` (base colour, 4 reals), `ec` (emissive, 3), `mf`, `rf` (metallic, roughness), `am` (alpha mode, integer 0 to 2), `ac` (alpha cutoff),
`ds` (double sided), `ti` (up to four maps `{ o: [x,y], s: [x,y], r: real }`). A face of the prim that is not listed loses its override; an empty
`te` clears them all; a message for an object the viewer does not know yet is **kept** by region and local id and applied when the object arrives
(`cacheFullUpdateGLTFOverride`, `applyQueuedOverrides`). The viewer **sends** none (the sender is compiled out). The viewer never asks for
overrides: a viewer that arrives, or that is sent an object for the first time, knows them only if the region sends them.

**The observer's own limits, which the region must never cross** (each **Documented**, and each a memory-safety bug in the viewer if crossed):

- the message's data is copied into a fixed **7168-byte** buffer and then read with its unclamped size (`LLGenericStreamingMessage::unpack`);
- each `te` value indexes a fixed array of **45** (`applyOverrideMessage`, `has_te`);
- a `tex` array is copied into an array of **four** (`applyOverrideLLSD`);
- `am` is cast to the alpha mode enum without a clamp (`applyOverrideLLSD`);
- a material asset is parsed by tinygltf built with its image loader and without `TINYGLTF_NO_EXTERNAL_IMAGE` (`newview/gltf/llgltfloader.cpp`),
  with an empty base directory (`LLGLTFMaterialList::onAssetLoadComplete`). What tinygltf then does with an image `uri` that is a `data:` URI or a
  file path (decode the embedded image, read the local file) is **Recalled**; either would happen on every observer's machine.

**The material asset.** **Documented** (`llgltfmaterial.h`, `ASSET_VERSION`, `ASSET_TYPE`, `ACCEPTED_ASSET_VERSIONS`, `MAX_ASSET_LENGTH`;
`llmaterialeditor.cpp`, `getEncodedAsset` and `decodeAsset`; `llgltfmateriallist.cpp`, `onAssetLoadComplete`; `llgltfmaterial.cpp`,
`setFromModel`, `writeToModel`; `llgltfmaterial_templates.h`, `setFromTexture`, `writeToTexture`): asset type **57** (`material`, inventory type
57), an **LLSD map** `{ version: "1.1", type: "GLTF 2.0", data: <glTF JSON as a string> }`, written as **LLSD binary** and read in any LLSD format;
versions `"1.0"` and `"1.1"` are accepted. The glTF has one material (index 0); each texture is an `images[].uri` holding the texture's **UUID as text**,
reached through `textures[].source`; transforms are `KHR_texture_transform`; the viewer clamps metallic, roughness and alpha cutoff to 0..1 and alpha
mode to its three values. `MAX_ASSET_LENGTH` is **2048**, commented "max allowed size of a GLTF material asset or override, when serialized as a
minified JSON string"; nothing in the viewer enforces it (whether Second Life's region does is **Recalled**). The viewer fetches material assets by
id through `ViewerAsset` (`material_id`). `BLANK_MATERIAL_ASSET_ID` (`indra_constants.cpp`) is `968cbad0-4dad-d64e-71b5-72bf13ad051a`; the
viewer uses it for the picker's blank material and for a material item whose asset id is null (`LLSelectMgr::selectionSetGLTFMaterial`).

**Making and saving a material.** **Documented** (`llmaterialeditor.cpp`: `saveIfNeeded`, `createInventoryItem`, `updateInventoryItem`,
`capabilitiesAvailable`; `llviewerassetupload.cpp`, `LLBufferedAssetUploadInfo::generatePostBody` and `finishUpload`; `llviewerinventory.cpp`,
`create_new_item`, `create_inventory_item`): a new material is a UDP `CreateInventoryItem` (asset and inventory type 57; a null transaction id from
the inventory's "New Material", a generated one from the editor), then, for the editor, an upload through **`UpdateMaterialAgentInventory`**
(`POST { item_id }`, answer `{ uploader, state: "upload" }`, the bytes to the uploader, answer `{ state: "complete", new_asset }`). A material in an
object's contents is saved through **`UpdateMaterialTaskInventory`** with `{ task_id, item_id }`. **The viewer does not upload a material through
`NewFileAgentInventory`** (no material path in `llviewerassetupload.cpp`; the textures of an imported material go through it as textures). The
material editor and the PBR tab are offered **only when the region offers both `UpdateMaterialAgentInventory` and `UpdateMaterialTaskInventory`**
(`capabilitiesAvailable`, called by `llpanelface.cpp` and `fspanelface.cpp`).

**Applying a material that is not free.** **Documented** (`llselectmgr.cpp`, `selectionSetGLTFMaterial`; `lltooldraganddrop.cpp`,
`handleDropMaterialProtections`): before it asks the region to apply a material item, the viewer puts the item **in the object's contents**
(`updateMaterialInventory`, a UDP `UpdateTaskInventory`) unless the agent may copy, modify and transfer it, or it is the library's, or the object already
contains an item of that asset; a no-copy item moves out of the agent's inventory; a no-copy item is refused for more than one object; on an attachment
only an unrestricted or library material is allowed. The item and the capability request are sent independently; their order of arrival is not
guaranteed (the viewer's own comment: "TODO: check to see if adding the item was successful").

**The legacy fields are the fallback.** **Documented**: `selectionSetGLTFMaterial` sends only the capability request; the face's legacy texture,
colour and Blinn-Phong material in the texture entry are left as they were, so a viewer that does not draw PBR shows them. That Second Life's region
leaves them as they are too is **Recalled**. That Cool VL Viewer does not draw glTF materials was **Recalled** here and is **wrong**: it draws them in its opt-in PBR renderer, and in its default renderer it shows a PBR face's base colour texture and colour when the face's own texture is blank (Amendment 3).

**Switches.** **Documented** (`llviewerregion.cpp`, `LLViewerRegion::setSimulatorFeatures`; `llviewermenu.cpp`, `enable_gltf`): `GLTFEnabled`
switches the viewer's glTF **scene** features (glTF scene upload and "save as"), not PBR materials; `PBRMaterialSwatchEnabled` sets the viewer's
material swatch preview; `PBRTerrainEnabled` and `PBRTerrainTransformsEnabled` switch terrain PBR, which reads and writes four terrain material
overrides through the **`ModifyRegion`** capability (`llpbrterrainfeatures.cpp`).

**LSL.** **Documented** (the viewer's `keywords_lsl_default.xml`): `PRIM_GLTF_NORMAL` 45, `PRIM_GLTF_EMISSIVE` 46, `PRIM_GLTF_METALLIC_ROUGHNESS`
47, `PRIM_GLTF_BASE_COLOR` 48, `PRIM_RENDER_MATERIAL` 49 ("setting this clears most `PRIM_GLTF_*` properties on the face, except for repeats,
offsets and rotation"), `PRIM_GLTF_ALPHA_MODE_OPAQUE`/`BLEND`/`MASK` 0 to 2, `OVERRIDE_GLTF_*`, and the functions `llSetRenderMaterial`,
`llSetLinkRenderMaterial` (material: "name of a material in the prim's inventory, or a UUID"), `llGetRenderMaterial` and
`llSetLinkGLTFOverrides`.

**LibreMetaverse 3.3.0** has the client side (from its documentation: `ObjectManager.ApplyMaterialAsync`, `SetMaterialOverrideAsync`,
`ClearMaterialOverrideAsync`, the event `GLTFMaterialOverrideReceived`, `InventoryManager.CreateMaterialAsync`,
`RequestUpdateMaterialAgentInventoryAsync`, `RequestUpdateMaterialTaskInventoryAsync`, `Assets.AssetMaterial`, `ExtraParamType.RenderMaterial`,
`GenericStreamingMessagePacket`), so the headless harness can drive all of it.

### What Halcyon already has

- `PrimitiveBaseShape` writes the extra parameters blob from its fields (`ExtraParamsToBytes`) and reads it back (`ReadInExtraParamsBytes`, bounds
  checked and skipping any parameter it does not keep by its declared length since brief 15). The region database (`primshapes.ExtraParams`) and the
  Thoosa snapshot (`PrimShapeSnapshot` member 3) store the blob; **object XML does not** (the property is `[XmlIgnore]`; each parameter has elements of
  its own, `ExtendedMeshFlags` among them). The blob is what object updates send.
- `RenderMaterials` (the legacy materials of a prim) is a protobuf-net contract with one member; it is stored in `primshapes.Materials`, in the Thoosa
  snapshot (member 56) and in object XML as `RenderMaterialsBytes` (base64 of the same protobuf bytes), and copied with the shape.
- Aperture already serves `material_id` (asset type 57) through `ViewerAsset` (`AssetKinds`, `docs/aperture/api.md`).
- The EEP settings capabilities (`SettingsCapsModule`, `Scene.Settings`, `SettingsAsset`, `LlsdGuard`, `SettingsAssetUse`), the one-shot uploaders
  (`OneShotUploaders`), the per-agent limiter (`AgentRateLimiter`), `RestStreamHandler.MaxRequestBytes`, `Caps.RegisterAdditionalVerb`, the animated mesh
  per-viewer coalescing queue (`docs/animated-mesh.md`, "Telling the viewers").
- `AssetStore.AddAsset` is the one place every stored asset passes (it already normalises script and notecard line endings, ADR 0022 amendment).

### The spike (Measured, 2026-11-20, a throwaway test on this branch, not committed)

1. A blob with a `0x80` parameter appended last (after `0x70`, the count raised by one) is read by **today's** reader without an exception, with the flexible,
   light, projection and extended mesh parameters intact; saved again, the blob is **byte for byte the one before** (the material is dropped). The same with the
   **reader as it was before brief 15** (which does not skip unknown parameters by length): no exception, the earlier parameters intact, with one face, three
   faces after `0x70`, and fourteen.
2. The worst real blob: a nine-face prim with flexible, light, projection and a material on every face is **239 bytes**; an eight-face mesh with sculpt, light,
   projection, the animated mesh mark and eight materials **233**; both within 255. Every parameter at once with nine faces would be 272 (a sculpt or mesh has at
   most eight faces, so this only comes from a hostile stored blob).
3. A `RenderMaterials` contract with a second member, a list of per-face overrides, writes **the same bytes as today** when the list is empty (0 bytes for no
   legacy material, 103 for one). Bytes with overrides are read by **today's** `RenderMaterials.FromBytes` without an exception and with the legacy materials
   intact; the real `PrimShapeSnapshot` reads them nested in member 56; saved again by today's code, the overrides are gone. A nullable float member written
   as zero reads back as present.
4. Object XML from today's serializer has **no** `ExtraParams` element. An XML with a new `<GltfMaterials>` element in `<Shape>` and override bytes in
   `<RenderMaterialsBytes>` is read by today's `FromXml2Format` without an exception, everything else intact; saved again it has no `GltfMaterials` and no
   overrides (the one other difference, `InventorySerial`, is raised by any load).

## Decision

### 1. What is stored per face, and where

**A face's material** is the viewer's own parameter: the shape keeps a list of `(face, material asset id)` entries, at most one per face, no null id, sorted by
face, and writes it into the extra parameters blob as type **`0x80`**: `u16 0x0080`, `u32 size = 1 + 17n`, then `u8 n` and `n` times `u8 face` and the 16
bytes of the id (LibreMetaverse's `UUID.GetBytes()` order, the viewer's), written **only when n is at least 1** and **last**, after `0x70`. So:

- **the region database** stores it in `primshapes.ExtraParams` and **Thoosa** in `PrimShapeSnapshot` member 3, both as today, with no new column and no new
  protobuf field; object updates send the same bytes;
- **object XML** gets an optional `<GltfMaterials>` element in `<Shape>`, one `<Face>` per entry (`<Index>`, `<Asset>`), written only when there is an entry
  (`ShouldSerialize`), as `ExtendedMeshFlags` is;
- reading is strict: a `0x80` parameter whose size is not `1 + 17n` is ignored (and skipped by its length, as every parameter is); an entry whose face is 45 or
  more, whose id is null, or that repeats a face is dropped; more than 14 entries is ignored as a whole;
- the **writer guarantees 255 bytes**: if the blob would be longer, entries are dropped from the highest face down until it fits (a log line at Debug). Only a
  hostile stored blob can reach this (spike point 2);
- `ObjectExtraParams` of type `0x80` from a client **changes nothing** (the viewer never sends it; taking it would let a client name any asset without the rule of
  point 5).

**A face's override** is a Halcyon record, never the client's text: `RenderMaterials` gains **member 2**, a list of `GltfOverride` (one per face that has an
override, sorted by face; a face whose override is empty has none). `GltfOverride` is a protobuf-net contract whose fields are the viewer's override fields,
each **optional** (absent means "not overridden"): 1 face (`uint32`), 2 to 5 the four texture ids (base colour, normal, metallic-roughness, emissive; the
override-to-none id `ffffffff-...` is kept as itself), 6 base colour (four floats), 7 emissive (three floats), 8 metallic, 9 roughness, 10 alpha mode
(0 to 2), 11 alpha cutoff, 12 double sided, 13 to 16 the four texture transforms (each a message of an optional offset pair, scale pair and rotation). The
numbers are a contract (thoosa/0001: never reused). So:

- **the region database** stores it in `primshapes.Materials`, **Thoosa** in member 56, **object XML** in `RenderMaterialsBytes`, all as today, and every path
  that already carries the legacy materials (copy, take, rez, attach, crossing, archive, coalesced object) carries the overrides with no change;
- an object with no override writes **exactly the bytes it writes today** in all three (spike point 3);
- on load every override passes the checks of point 3 (finite numbers, clamps, alpha mode 0 to 2, a face below 45); one that fails is dropped.

**No table, no column, no upgrade script, in either database.** Region upgrades 1 and 2 exist; this takes none.

**Persistence.** Materials and overrides are the object's data: stored with it, copied with it, taken into inventory with it. There is no session-only override
(the viewer's live preview is the viewer's own; scripts' changes persist too).

### 2. Old data and old regions

An object stored before this change has no `0x80` parameter and no override member, and reads as "no PBR". An object with no PBR is stored byte for byte as
before in every format; the byte-compatibility fixtures (`StoredFormsAreNamespaceFreeTests`, the Thoosa serializer tests, `SchemaContractTests`) pass
**unchanged**. A region of an earlier version, or a grid rolled back, reads a PBR object without harm (spike points 1, 3, 4) and **drops its materials and
overrides when it saves it**, as an earlier region drops the animated mesh mark. `docs/compatibility.md` and `docs/upgrading.md` say so.

### 3. The material document: what Halcyon accepts, and what it stores

One checker in the framework (`GltfMaterialDocument`) reads both the asset and the override JSON:

- **Size first**, on the bytes, before any parser: an asset at most **16 KiB**, its glTF JSON (or a `gltf_json` override) at most **8 KiB**. What Halcyon
  **writes** is at most **2048 bytes** of JSON, the viewer's own declared maximum, which the canonical form below meets for every document the checker accepts
  (a test holds the largest one). The input limit is four times the viewer's because tinygltf writes every number with full double precision, and a viewer's
  real document must never be refused for its formatting; stage 17b measures LibreMetaverse's and a Firestorm-shaped document and reports.
- **The wrapper**: an LLSD map with `version` `"1.0"` or `"1.1"`, `type` `"GLTF 2.0"` and `data` a string. Binary is read by a strict reader of exactly that
  shape (a map of at most eight keys, string values); notation and XML go through `LlsdGuard` first and must have the same shape.
- **The JSON**: parsed with a depth limit of 16; then held to the subset the viewer reads. **Refused** (the whole document): `buffers`, `bufferViews`, `accessors`,
  `meshes`, `nodes`, `scenes`, `scene`, `skins`, `animations`, `cameras`, any `images[]` entry that is not exactly `{ uri: <a canonical UUID string> }` (so no
  `data:` URI, no path, no URL, no `bufferView`, no `mimeType`), an `extensionsRequired` other than `KHR_texture_transform`, more than one material, more than
  eight images or textures, a texture `source` or `index` out of range, a number that is not finite. **Kept**: the fields `setFromModel` reads (base colour
  factor and texture, metallic and roughness factors and their texture, normal and emissive textures, emissive factor, alpha mode, alpha cutoff, double sided,
  each texture's `KHR_texture_transform`, the two `extras` flags). **Dropped**: anything else (samplers, a name, a generator string, an occlusion texture, which
  the viewer ignores in favour of the metallic-roughness one, unknown keys), because what is stored is rewritten; the rewrite writes the occlusion texture as
  `writeToModel` does, the metallic-roughness texture again.
- **Values** are clamped as the viewer clamps them (metallic, roughness, alpha cutoff to 0..1, alpha mode to its three), colour factors to 0..1 (the glTF
  specification's range), transform components to a magnitude of 1e6.
- **What is stored is Halcyon's own serialisation** of the checked values: the LLSD binary map the viewer writes, version `"1.1"`, with minified glTF JSON in the
  form `writeToModel` gives (the same keys; numbers as the shortest text that reads back as the same single-precision value), never the bytes a client sent.
- The same reader turns a `gltf_json` override into a `GltfOverride` by the viewer's own rule (`getOverrideLLSD`): a field is an override when it differs from the
  glTF default (base colour 1,1,1,1; emissive 0,0,0; metallic and roughness 1; alpha mode opaque; alpha cutoff 0.5; not double sided; offset 0,0; scale 1,1;
  rotation 0), or when its `extras` flag says so; a texture id is an override when it is not null.
- **Texture ids are not checked** against any inventory, in an asset or an override, as no legacy texture on a face ever was: a texture is fetched by id by
  every observer already.

**Every path that stores an asset of type 57 goes through the check**: `AssetStore.AddAsset` refuses a type 57 asset that does not pass it (the one choke point:
the capabilities, the UDP upload `AssetUploadRequest`, a region archive, an operator's asset set); the capability uploaders additionally store the rewritten
form. Asset types 58 and 59 (glTF scene and binary, the `GLTFEnabled` features) are **not accepted** by any Halcyon path in this record.

**The blank material** is shipped as a default asset with the viewer's id `968cbad0-4dad-d64e-71b5-72bf13ad051a` (the default material, Halcyon's own
serialisation, generated by code with a test that the file matches, as the EEP defaults are).

### 4. The wire

- **Object updates** carry the `0x80` parameter as part of the blob. Applying or removing a face's material schedules a full update with the extra data, to every
  viewer that has the prim.
- **`GenericStreamingMessage`** (method `0x4175`) carries one prim's whole override set: `{ id: <local id as an LLSD integer>, te: [...], od: [...] }` with the
  viewer's short keys, faces in ascending order, `tex` at most four entries (a gap is LLSD undefined), `am` 0 to 2, reals as the shortest single-precision text.
  The region writes it with its own small encoder, not a general LLSD writer, so the size is known.
  **Invariant: every prim's override message is at most 7168 bytes** and lists only faces below 45 and below the prim's face count. A change that would break
  it is refused (point 5); a stored set that breaks it (only a hostile archive could) loads with no overrides.
- **When it is sent**: after a change, and to a viewer that is sent the prim for the first time (it arrives, the prim comes into its view, a worn attachment is
  shown), after that object update; a prim whose last override is removed is sent once with an empty `te`. It is sent only to viewers that have been sent the prim.
- **Coalescing and budget** are the animated mesh's (`docs/animated-mesh.md`): a change marks the prim; at most every `UpdateIntervalMs` (250) each marked prim is
  queued once for each viewer that has it; each viewer is sent at most `MaxMessagesPerViewerPerInterval` (32) per interval, first in first out, each as the prim is
  **when its turn comes**; the queue holds a prim once per viewer and goes with the viewer. A first-send message is outside the budget (it goes with an object update
  the viewer is sent anyway). If the two queues can share one concrete class cleanly, they do (two users; no interface).
- **SimulatorFeatures** announces `PBRMaterialSwatchEnabled: true` (it only sets the viewer's own swatch preview). `GLTFEnabled` stays unannounced (glTF scenes are
  not in this record); the terrain keys stay unannounced (point 8).

### 5. `ModifyMaterialParams`: who may change what

The capability takes `POST` only, `MaxRequestBytes` 3 MiB (255 entries of the largest override, its quotes escaped in LLSD XML), at most 255 entries (more: the request is refused whole, `400`). Each entry is checked and applied on
its own, in order; the answer is `{ success: true }` when every entry was applied, else `{ success: false, message }`, and the viewer that asked is sent every prim
of a refused entry as it is (object update and override message), which puts its prediction right; nobody else is sent anything for a refused entry. An entry:

- names a prim of an object the agent **may edit**, by the same test as a texture edit: `CanEditObject(group, agent, Modify)` (`SceneGraph.UpdatePrimTexture`).
  That covers attachments (their wearer), gods where the grid has them, and a friend's edit right;
- names `side` 0 to the prim's face count minus one, or `-1` for every face (the viewer's own validity check allows it);
- with `asset_id`, **may name the asset** (below); with `gltf_json` only, the face must have a material (the viewer sends an override only for such a face);
- keeps the invariants: the face's override passes point 3 and the prim's override message stays within 7168 bytes; the blob within 255 bytes.

**Which material assets an entry may name** (Halcyon's rule, the EEP lesson; Second Life's server rule is **Recalled**, the viewer's side of it **Documented**
above). An id alone is not a right: an entry may apply

1. the null id (remove the material) or the blank material;
2. an asset some face of the **same linkset** already has (re-applying, copying a face to a face);
3. an asset a **material item in the contents of any prim of the linkset** names (the path the viewer takes for a material that is not free: the object holds the
   item, so the object's permissions carry the item's restrictions to its next owner);
4. an asset a **material item in the agent's own inventory** names that the agent owns with **copy, modify and transfer** (the case the viewer applies without putting
   it in the object), or a material item of the **library**;

and the asset must be **stored, of type 57, and pass the check** (one read through the asset store per distinct id in a request; no cache, rule 7). Anything else
is refused with the message a missing asset gets, so a refusal does not say whether an id exists. **The race**: when the only failing condition is rule 3 (the item
the viewer moved into the object may not have arrived), the request waits for it **once, up to 2 seconds in all**, re-checking the contents, before it refuses
(at most one such wait per request).

**Abuse limits** (`[PbrMaterials]` in `Halcyon.toml`, read by the region; defaults Halcyon's own): `MaxUpdatesPerRequest` 255; `UpdatesPerAgentPerMinute` 2000,
counted per entry with `AgentRateLimiter` (a request over it is `429`, nothing applied); `UpdateIntervalMs` 250; `MaxMessagesPerViewerPerInterval` 32. A refused
or limited request is logged at Debug with ids only, never a document.

### 6. Assets, inventory and uploads

- **Delivery**: Aperture serves `material_id` (type 57) already; the stage adds a harness test and nothing in `AssetKinds`.
- **New item**: a UDP `CreateInventoryItem` of type 57 gets the **blank material** asset, whatever its transaction id says (the editor uploads the real one next
  through the capability; the inventory's "New Material" sends none), as a new settings item gets its default. Halcyon's rule; that Second Life gives such an item a
  null asset is **Recalled** (the viewer copes with either, **Documented** above).
- **`UpdateMaterialAgentInventory`** and **`UpdateMaterialTaskInventory`**: the shape of the settings capabilities, `SettingsCapsModule` being the model: `POST
  { item_id [, task_id] }` (`MaxRequestBytes` 16 KiB) answers a one-shot uploader (`OneShotUploaders`, at most 16 KiB, ten minutes, 32 per agent) or `state: error`;
  the agent item must be the agent's, of type 57, with modify; the task item must be in an object whose contents the agent may edit, of type 57, with modify for
  the agent. The uploaded document is checked (point 3), stored rewritten as a **new asset**, and the item made to name it; the uploader answers `complete` with
  `new_asset` only when that is done. Faces that named the old asset keep it (an asset never changes).
- **`NewFileAgentInventory`** refuses the inventory types `material`, `gltf` and `glbin` with an error (today an unknown type is stored as a texture).
- **Region archives**: an extension for type 57 (`material.llsd`), the UUID gatherer collects each face's material asset, each override's texture ids and the
  texture ids inside every material asset it gathers; loading checks each material asset (point 3).
- **Capability names**: `ModifyMaterialParams`, `UpdateMaterialAgentInventory`, `UpdateMaterialTaskInventory` join `capability-names.txt` deliberately.

### 7. LSL is in scope (the owner's general approval of 2026-11-20 of Second Life functions Halcyon can cleanly support)

`PRIM_RENDER_MATERIAL` and `PRIM_GLTF_NORMAL`, `PRIM_GLTF_EMISSIVE`, `PRIM_GLTF_METALLIC_ROUGHNESS`, `PRIM_GLTF_BASE_COLOR` in `llSetPrimitiveParams`,
`llSetLinkPrimitiveParams(Fast)`, `llGetPrimitiveParams` and `llGetLinkPrimitiveParams`; `llSetRenderMaterial`, `llSetLinkRenderMaterial`, `llGetRenderMaterial`
and `llSetLinkGLTFOverrides`, with their constants, through the same apply path as the capability (so the same invariants, coalescing and storage). A material is
named by the **name of a material item in the prim's contents**; a **key** is accepted only when the linkset already holds it (a face or a contents item) or it is
the blank material (Halcyon's rule; the keyword file says "or a UUID", so this may differ from Second Life: the check asks). The delays are the keyword file's.
The Second Life check request (scenario cases, suite `gltf`) is part of that stage, and its claims stay Documented until it is run.

**Amendment, 2026-11-23 (the owner, "align", after the check `17-gltf` ran on the Second Life beta grid):** the narrow key rule above is withdrawn for scripts. Second Life accepts the key of a material that is
not in the contents and the key of a texture, and reads it back as that key, so a script's **key is taken as it is** and nothing is read from the asset store for it (a name is still an item of the prim, read and checked).
The same check measured what a get returns (the override, `""` for what is not overridden, an override's texture as a key), faces below -1 and past the last one, no clamp on repeats and offsets, the texture
transforms kept when a material is removed and on a face with no material, and `llSetLinkRenderMaterial(1, ...)` on a one-prim object doing nothing; Halcyon now answers all 201 cases as Second Life did
([pbr-materials.md](../pbr-materials.md) "What a script sees").

### 8. Terrain PBR is later

It is a region-level feature (four terrain material ids that the estate tools already carry as texture ids, four overrides through `ModifyRegion`, the estate
manager's permission, its own storage) with nothing in common with faces except the override record. It is listed for a brief of its own, written when the owner
asks: announce `PBRTerrainEnabled` (and `PBRTerrainTransformsEnabled`), accept material ids in the terrain detail slots under the asset rule of point 5, store four
`GltfOverride` records per region (a region upgrade), and serve `ModifyRegion` `GET` and `POST` to estate managers.

## Security analysis

- **A hostile material document** cannot reach an observer: every stored type 57 asset passed the checker at `AssetStore.AddAsset`, and what the capabilities store is
  Halcyon's rewrite; no image URI that is not a UUID, no buffer, no embedded data, no unbounded number, nothing over 2048 bytes of JSON. A document stored before this
  record by the UDP upload (possible today, unchecked) is not rewritten; it is refused when a face would name it (the read in point 5 checks it), so it is not applied
  by anyone after this change. Its existing item can still be opened by its holder's own viewer (the EEP limit, `docs/environment.md`, "Known limits").
- **A hostile override** is parsed into `GltfOverride` and re-encoded by the region; the observer never sees a client's LLSD. The four observer limits (7168 bytes, a face
  below 45, at most four `tex`, `am` 0 to 2) are invariants of the encoder, each with a test.
- **Another agent's no-transfer material**: an asset id is not a right (point 5). The rule closes the cheap path (naming an id seen in someone's object) and keeps the
  item-in-contents chain honest; it does not make a material's contents secret, since every observer fetches the asset by id and a viewer can always "save as" a copy
  of what it can see (as with textures today). That residual is accepted and stated.
- **Override floods**: a client is bounded by `UpdatesPerAgentPerMinute` and 255 entries a request; a script by nothing but its own speed, as `llSetColor` is, but what
  observers receive is coalesced: at most one message per prim per interval and 32 per viewer per interval, whatever the rate of change, and a change persists only
  through the region's normal backup of changed objects.
- **Per-object limits**: at most one material and one override per face, a face count of at most nine (a prim) or eight (a mesh), each override bounded by the
  invariant; a 255-prim linkset at most 255 messages of at most 7 KiB, sent within the per-viewer budget.
- **Memory**: a stored override is about 40 to 250 bytes; a prim at most about 2.5 KiB; a region of 15000 prims with every face overridden about 37 MiB, typical regions far
  less. Each viewer's queue holds each prim at most once. Nothing is cached in front of the asset store.
- **Permissions** are the texture edit's; the real permissions module is tested, as for animated mesh (owner, stranger, friend with edit, attachment, god, no-modify object).
- **Logs** carry ids and exception types, never a document or an override.

## Options considered

- **A. Overrides in a new field of the snapshot, a new XML element and a new `primshapes` column (region upgrade 3).** Clean separation, but four places to add and keep
  in step (every copy path checked one by one), an upgrade for every grid, and no gain: the render materials record is already "the materials of this prim's faces" and
  already rides every path. Rejected.
- **B. Material ids inside the render materials record too, the `0x80` parameter made only for the wire.** One record for everything, but the blob is what the database
  and Thoosa store and what updates send; two sources for one fact (the blob and the record) would have to agree after every load. Rejected; the animated mesh pattern
  (the parameter in the blob, an XML element of its own) is proven.
- **C. Overrides in the extra parameters blob (a server-side type such as `0x50`).** The blob is sent to viewers and is limited to 255 bytes; an override set is up to 7 KiB.
  Rejected.
- **D. Store the client's glTF and LLSD as sent.** Simplest, and the observer would parse what a hostile client wrote, with the viewer's memory-safety limits above. Rejected
  (as EEP rejected it).
- **E. No asset rule (any id, as textures).** Matches the legacy texture model, but lets an id seen anywhere put a restricted material on a free object, and skips the
  permission chain the viewer itself builds. Rejected.
- **F. A switch to turn PBR off per grid.** It would hide the editor (no capabilities) but stored materials would still reach viewers. Not offered (as for Bakes on Mesh);
  the limits are settings. An owner question below.
- **G. Terrain PBR and the glTF scene features now.** Separate surfaces with their own permission and storage questions; later (point 8; glTF scenes not planned).

## Consequences

- Firestorm's OpenSim build shows its material editor and PBR tab on Halcyon and draws PBR objects; viewers that do not draw PBR, and Cool VL Viewer in its default renderer (Amendment 3), see the legacy
  texture, colour and Blinn-Phong material of each face, which applying a PBR material never touches.
- No schema change and no operator action; an object without PBR is stored as before; a rolled-back region loses PBR on save.
- Three capabilities, one message, one parameter, a checker, an asset choke point, a shipped asset and a settings section are new; the protocol follows the viewers', so
  `docs/viewer-support.md` (the materials row, and the `SimulatorFeatures` row's grouping of `GLTFEnabled` with PBR, which this record corrects) is kept current.
- The work is five build stages and a review (handoff brief 17): storage; documents, assets and the two inventory capabilities; `ModifyMaterialParams`; the override
  messages; LSL.

## Open questions for the owner, with a recommendation

1. **The asset rule (point 5)**, including requiring copy, modify and transfer for an item applied from the agent's own inventory, and the 2-second wait. *Recommended:
   accept as written; it follows the viewer's own protection and the EEP rule.*
2. **A script naming a material by key** only when the object already holds it (point 7). *Recommended: accept, and let the Second Life check say how far Second Life
   differs; revisit then.*
3. **A new material item gets the blank material, not a null asset** (point 6). *Recommended: the blank material (every item names an asset that exists).*
4. **No switch to turn PBR off** (option F). *Recommended: no switch, as for Bakes on Mesh; the cost is nil for a viewer that does not use it.*
5. **The document limits**: 8 KiB read, 2048 bytes written (point 3). *Recommended: accept; raise only if stage 17b measures a real viewer's document above 8 KiB.*
6. **Terrain PBR later** (point 8). *Recommended: later, its own brief, when you want it.*
7. **`PBRMaterialSwatchEnabled` announced** (point 4). *Recommended: announce it; it is the viewer's own preview.*

## Amendment 1 (2026-11-20): a material item's inventory type is 26, not 57

The text above says in several places that a material item is "asset and inventory type 57" (the Context section on `create_new_item`, and Decision points 5 and 6). **The asset type is 57; the inventory type is 26.** The viewer's own type table (`indra/llinventory/llinventorytype.h` and `llinventorytype.cpp`: `IT_MATERIAL = 26`, mapped to `AT_MATERIAL`; settings are `IT_SETTINGS = 25` over `AT_SETTINGS` 56, as EEP stores them) says so, and the build of stage c (handoff brief 17c) follows it: a material item has asset type 57 and inventory type 26, and a request that names asset type 57 with any other inventory type (57, texture, unknown) is refused. Every other point of this record stands as written; the references to an "inventory type 57" above are to be read as inventory type 26. Found by the worker of stage c (Documented, read in the viewer source); recorded here by the coordinator as a factual correction, not a change of decision.

## Amendment 2 (2026-11-20): what the build and its review changed

Recorded by the coordinator after the six build stages and the Opus review (handoff brief 17, stages a to f and the review fix round). None of it reverses a decision; each item makes a sentence of the record above more exact. Where this amendment and the text above differ, this amendment is right.

1. **Point 3 (the document checks).** The asset store **rewrites every material it stores**: `AssetStore.AddAsset` and `LoadDefaultAssets` replace a passing material's bytes with Halcyon's canonical form of the checked values, under the same id, from every origin (a UDP upload, a capability, an archive, a default set). The text above said the capabilities store the rewrite; the review found the store kept the client's bytes (up to 8 KiB) for a material that passed, which broke "never the bytes a client sent". The capabilities' own rewrite is now a no-op.
2. **Point 4 (the wire).** The first-send override message is queued **with** the object update and **may arrive before it**: the object update waits in the client's full-update queue while the message goes at once. The viewer keeps the message by region and local id and applies it when the object arrives (Documented: `cacheFullUpdateGLTFOverride`, then `applyCacheMiscExtras`; Measured by the harness). The ordering sentence above is to be read that way.
3. **Point 5 (the asset rule).** (a) The wait for an arriving item is gated: at most one waiting request per agent and four per region; a request that cannot enter is refused at once, as if the item never came, and the gate is released however the wait ends (the wait sleeps on a thread of the HTTP server's pool, which also serves every capability and the health checks). (b) Rule 4 (the agent's own item and the library) reads the agent's inventory and the library **once per request** into sets of asset ids, asks "is it a stored material" first (so an id that is not stored costs no inventory read), and an agent has at most 30 such reads a minute; over that, rule 4 does not hold for that request, the library included. (c) `side` -1 with an override alone sets the override on the faces that have a material and is refused only when none does; clearing is allowed on any face.
4. **`ModifyMaterialParams`.** The capability answers `403` to an agent that is not a root agent in the region. Every request costs **at least one entry, taken before the body is read** (`429` and nothing parsed if refused); the other `entries - 1` are taken after the guard and the entry limit, all or none. An empty array, a guard-refused request and one over 255 entries each cost one.
5. **Point 7 (scripts).** One checked-material lookup per LSL call: each distinct key a call names is read once, and nothing is kept across calls. A script's override textures accept any key, as `PRIM_TEXTURE` and `llSetTexture` do (the viewer's own path); only a script's **material** key is gated.
6. **The apply path.** One lock covers `part.Shape` for the service's in-place change and for `SceneObjectPart.UpdateExtraParam`'s copy and assign, so an extra-parameter edit cannot lose an apply.
7. **A security fix outside the record's subject, found by its review.** A UDP `LinkInventoryItem` made an item of any type, naming any asset id, with full permissions; that defeated point 5 and the settings-asset rule of ADR 0022's EEP work (and let a client forge a full-permission item of any asset type from an id it knew). It is older than PBR: every earlier release has it. The handler now makes only links (asset types 24 and 25); `docs/security.md` and `docs/upgrading.md` say so. Items already forged are not removed.
8. **Known and accepted.** Aperture serves type 57 without checking it, so a material stored before stage b, or written to the asset server by something that is not a region, reaches an observer when a stored face names it; every apply path re-reads and checks, so none can be newly applied. A material's content is not secret: anyone can save a copy of what they see.

## Amendment 3 (2026-11-21): Cool VL Viewer does draw PBR materials

Recorded after the stable Cool VL Viewer source (1.32.4.57) was read on 2026-11-21; the findings, with files and lines, are in [viewer-support.md](../viewer-support.md#cool-vl-viewer-as-read). This corrects one **Recalled** claim and changes nothing decided.

1. **Point 3's fallback paragraph and the Consequences.** "Cool VL Viewer does not draw glTF materials" is wrong. Cool VL Viewer has a PBR renderer (setting `RenderUsePBR`, **off by default**, a check box in its graphics preferences, OpenGL 3.1 or better) that draws materials, overrides (`GenericStreamingMessage` `GLTF_MATERIAL_OVERRIDE`) and its own material editor (`ModifyMaterialParams`, `UpdateMaterialAgentInventory`, `UpdateMaterialTaskInventory` are in its seed request). It does not limit this to Second Life. **Documented.** Not run against Halcyon.
2. **What the default renderer shows is not "the unchanged legacy face".** With `RenderUsePBR` off, the setting `RenderUseBasecolorAsDiffuse` (default 1) makes a face whose own texture is blank or plywood show the material's base colour texture and colour (and its texture transform); a face with a real texture shows that texture. Nothing else of the material is drawn. So the fallback this record relies on still holds (the legacy fields are untouched and drawn), but for such a face a Cool VL Viewer user sees a stand-in for the material, not a blank face. **Documented.** The same legacy fields stay stored whatever Halcyon does; this is a viewer-side choice.
3. **Nothing in the decision changes.** Points 1 to 7 stand. Point 8 (terrain PBR) is affected: ADR 0043 is corrected for the same reading.


## Amendment 4 (2026-12-21): a first send is paced by the circuit's pull, after the object update (handoff brief 123, neighbour content)

Point 4's "A first-send message is outside the budget (it goes with an object update the viewer is sent anyway)" stays true of the per-viewer budget and no longer of the queue: the message is not put in the circuit's outgoing queue when the viewer is first sent the prim. **Measured** on the log of a large local grid: about 4,400 messages of 1.4 to 1.65 KB went in within 1.3 seconds at each child agent's creation, to a queue that holds reliable packets to 1.5 times 4 MiB and drops every packet after that, a reliable one for good (it has no sequence number to resend), and whose region prim updates are made only when the Task queue has run empty: at a child agent's Task throttle (15,000 bytes a second at 392 kbps) that is 7 to 10 minutes of nothing, and the last messages were lost. **Decision:** the message waits in a list of the circuit (`LLClientView.QueuePrimOverrides`), is made when its turn comes, and leaves after the prim updates of each pull, a quarter of the pull's update budget (at least 4) while updates wait and the whole budget when none does, oldest first, never before the prim's own update has left; a kill of the prim takes it away; the pause for a crossing leaves the list as it leaves the prim updates. The change's other messages (`GltfMaterialService.Flush`, a full update with extra data) go through the same list, one message for a prim however often it is asked. The order on the wire is the object, then the message; the viewer's cache by local id (point 4's Documented sentence) makes either order draw. See [compatibility.md](../compatibility.md) row 372.

## Evidence

- Firestorm `master` at `8d70b2aadf` (read 2026-11-20): `indra/llprimitive/llprimitive.h` and `llprimitive.cpp` (`LLRenderMaterialParams`, `LLNetworkData::isValid`),
  `llgltfmaterial.h`, `llgltfmaterial.cpp` and `llgltfmaterial_templates.h`, `indra/llmessage/llgenericstreamingmessage.cpp`, `scripts/messages/message_template.msg`,
  `indra/newview/llgltfmateriallist.cpp`, `llviewerobject.cpp`, `llviewergenericmessage.cpp`, `llmaterialeditor.cpp`, `llselectmgr.cpp`, `lltooldraganddrop.cpp`,
  `llviewerassetupload.cpp`, `llviewerinventory.cpp`, `llviewerregion.cpp`, `llviewermenu.cpp`, `llpbrterrainfeatures.cpp`, `llvlcomposition.cpp`,
  `gltf/llgltfloader.cpp`, `indra/llcommon/indra_constants.cpp`, `app_settings/keywords_lsl_default.xml`.
- LibreMetaverse 3.3.0's XML documentation (the members named above).
- Halcyon: `src/Halcyon.Framework/PrimitiveBaseShape.cs` (`ExtraParamsToBytes`, `ReadInExtraParamsBytes`, `ReadInUpdateExtraParam`, `ExtraParams` `[XmlIgnore]`),
  `RenderMaterials.cs`, `AssetStore.cs` (`AddAsset`), `src/Halcyon.Region/Thoosa/Serialization/PrimShapeSnapshot.cs`, `Data/MySQL/MySQLRegionData.cs`
  (`primshapes.ExtraParams`, `Materials`), `database/halcyon-rdb-base.sql`, `Framework/Scenes/SceneGraph.cs` (`UpdatePrimTexture`), `Scene.Inventory.cs`
  (`CreateNewInventoryItem`), `CoreModules/Capabilities/SettingsCapsModule.cs`, `InventoryCapsModule.cs` (`UploadCompleteHandler`), `src/Halcyon.Aperture/AssetKinds.cs`;
  `docs/animated-mesh.md`, `docs/environment.md`, `docs/aperture/api.md`; commit `d2540bed` (the reader before and after brief 15).
- The spike above (Measured on this branch, 2026-11-20; the test was not committed).
- Cool VL Viewer 1.32.4.57 stable, source tarball `CoolVLViewer-src-132457` from the maintainer's site (read 2026-11-21): `indra/newview/app_settings/settings.xml` (`RenderUsePBR`, `RenderUseBasecolorAsDiffuse`, `OSAdvertizePBRTerrain`), `llvovolume.cpp`, `llface.cpp`, `llgltfmateriallist.cpp`, `llviewermessage.cpp`, `llviewerregion.cpp`, `llpipeline.cpp`, `llviewerdisplay.cpp`, `llvlcomposition.cpp`, `lldrawpoolterrain.cpp`. Provenance and checksums: `../viewers/coolvlviewer.md` (outside this repository).
