# PBR (glTF) materials

Second Life added physically based materials in 2023 and 2024: a face of an object can name a **material asset**, a small glTF 2.0 document (base colour, normal, metallic-roughness and emissive
textures, their factors, alpha mode, double-sidedness, texture transforms), and can carry a per-face **override** of any of those values. Firestorm's OpenSim build draws them and offers the material
editor and the PBR tab of the build tool when the region offers the material capabilities ([ADR 0042](adr/0042-pbr-materials.md), handoff brief 17, built in stages).

This page is the feature's page: each stage adds its section. **Stage a (what a face stores), stage b (the material document, the asset store's check, the blank material, archives) and stage c (material items and the two inventory capabilities) are built**: the
sections below. Applying a material to a face (`ModifyMaterialParams`), the override messages and the LSL functions are the stages that follow: **from stage c Firestorm shows its material editor and the PBR tab, and a material can be made and saved, but it cannot yet be applied to a face.** Every claim about a viewer carries a level: **Documented** (read in Firestorm `master`, the OpenSim build's source, with the
file and function), **Recalled** (not read) or **Measured** (run). Nothing here is Measured in Second Life.

## What is stored

A face has two things to keep, and each rides on a record that was already stored, so **there is no table, no column and no upgrade script**.

### A face's material: the viewer's extra parameter `0x80`

**Documented** (`llprimitive.h` and `llprimitive.cpp`, `LLRenderMaterialParams::pack` and `unpack`): the viewers carry a face's material as the extra parameter of type `0x80`
(`PARAMS_RENDER_MATERIAL`), a count byte and then, for each entry, a face index byte and the 16 bytes of the material asset's id. A face with no material has no entry, and the viewer's `pack` caps the
count at 14. The viewer never sends this parameter (`LLViewerObject::parameterChanged` asserts it); a face's material changes through the `ModifyMaterialParams` capability, so the region's object update
is the only source of it for every viewer.

`PrimitiveBaseShape` keeps a list of `GltfFaceMaterial` entries (`GltfMaterials`: a face and an asset id), sorted by face, **at most one per face, never a null id, at most 14, every face below 45**
(`SetGltfMaterial(face, asset)`: a null id removes the face's entry; `ClearGltfMaterials()`). `ExtraParamsToBytes` writes it into the extra parameters blob exactly as the viewers read it:

| Bytes | Meaning |
| --- | --- |
| `80 00` | the type, `0x0080`, little-endian |
| 4 bytes | the size, `1 + 17n`, little-endian |
| 1 byte | `n`, the number of entries |
| `n` times 17 bytes | the face index, then the id's 16 bytes in the order of `UUID.GetBytes()` (the viewer's) |

- It is written **only when there is at least one entry** and **last**, after the extended mesh parameter (`0x70`); the blob's leading count byte counts it. A shape with no material writes
  exactly the bytes it wrote before (`{ 0 }` for a plain box).
- **The 255-byte bound.** The whole extra parameters field of an object update is one `Variable 1` block (**Documented**, `message_template.msg`), so at most 255 bytes. The writer **keeps the field
  within 255 bytes by dropping entries from the highest face down** until it fits, with one Debug log line (it carries a count, no id: the shape does not know its prim). Only a hostile stored blob can
  come to this: the worst real prims are a nine-face prim with flexible, light, projection and a material on every face (**239** bytes) and an eight-face mesh with sculpt, light, projection, the animated mesh
  mark and eight materials (**233**); every parameter at once with nine faces is 272, and eight entries are what fit. The shape itself keeps all its entries; only what is written is cut.
- **Reading is strict.** `ReadInExtraParamsBytes` takes a `0x80` parameter only if its size is exactly `1 + 17n` where `n` is its count byte and `1 <= n <= 14` (any other parameter of that type is ignored,
  and skipped by its declared length like every parameter, so the ones after it are still read); inside it, an entry whose face is 45 or more, whose id is null or that repeats a face (the first is kept) is
  dropped. A blob that is truncated, or a parameter that claims more bytes than are left, ignores that parameter and everything after it and keeps what was read before it, as for every parameter.
  Nothing throws on a stored blob. A blob without the parameter leaves the shape with no entry.
- **A client cannot set it.** `ObjectExtraParams` of type `0x80` changes nothing (`ReadInUpdateExtraParam` ignores it and `SceneObjectPart.UpdateExtraParam` returns before it copies, marks the object
  changed or sends anything): the viewer never sends it, and taking it would let a client name any asset without the asset rule of the stage that adds `ModifyMaterialParams`. Every other parameter's
  update copies the shape (`PrimitiveBaseShape.Copy()`), which copies the entries into a list of its own, so the materials survive it.

Where it lands:

- **The region database** stores it in `primshapes.ExtraParams` and **Thoosa** in `PrimShapeSnapshot` member 3, both as before: no new column and no new protobuf field. Object updates send the same bytes.
- **Object XML** has no blob (`ExtraParams` is not serialized: each parameter has elements of its own), so the entries have one, **only when there is an entry**, after `ExtendedMeshFlags` so that every
  existing element keeps its place:

  ```xml
  <GltfMaterials>
    <Face><Index>2</Index><Asset><Guid>11111111-2222-3333-4444-555555555555</Guid></Asset></Face>
    <Face><Index>5</Index><Asset><Guid>aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee</Guid></Asset></Face>
  </GltfMaterials>
  ```

  It is read by the blob's rules: more than 14 `Face` elements are ignored as a whole; a face that is 45 or more or negative, a missing or null asset and a repeated face are dropped.

### A face's override: member 2 of the render materials record

`RenderMaterials` (the legacy Blinn-Phong materials of a prim, a protobuf-net contract with one member until now) gains **member 2**, a list of `GltfOverride`: one per face that has an override, sorted by
face, an empty override is not kept. The record is stored where it always was, so **every path that carries the legacy materials carries the overrides with no change** (the region database's
`primshapes.Materials`, Thoosa member 56, object XML's `RenderMaterialsBytes`, a copy, a take, a rez, an attachment, a crossing, an archive): an empty list writes **no bytes**, so a prim with no override
is stored exactly as before in all three.

`GltfOverride` is a Halcyon record, never the client's text. **The protobuf field numbers are a stored format and are never reused** (ADR thoosa/0001). Every field is optional (a nullable; absent means "not
overridden", and an **explicit zero or `false` is present**):

| Field | Meaning | Type |
| --- | --- | --- |
| 1 | the face | `uint32` |
| 2, 3, 4, 5 | the base colour, normal, metallic-roughness and emissive texture ids; `ffffffff-ffff-ffff-ffff-ffffffffffff` is "override to no texture" and is kept as itself | `Guid?` |
| 6 | the base colour: red, green, blue, alpha | four floats |
| 7 | the emissive colour: red, green, blue | three floats |
| 8, 9 | metallic, roughness | `float?` |
| 10 | the alpha mode: 0 opaque, 1 blend, 2 mask | `int?` |
| 11 | the alpha cutoff | `float?` |
| 12 | double sided | `bool?` |
| 13, 14, 15, 16 | the texture transforms of the base colour, normal, metallic-roughness and emissive textures: a message of an optional offset pair (1), an optional scale pair (2) and an optional rotation (3) | message |

The meanings are the viewer's (**Documented**, `llgltfmaterial.cpp`, `getOverrideLLSD` and `applyOverrideLLSD`; a viewer treats a value equal to the glTF default as "not overridden" unless the record says
otherwise, which is why the record is optional field by field).

- **Normalising.** `GltfOverride.Normalise()` runs on every read path (after deserialization of the record, wherever it is nested) and when a caller sets one: a face of **45 or more**, or any number that is
  **not finite**, drops the record; metallic, roughness, alpha cutoff and every colour component are clamped to 0..1, the alpha mode to 0..2 and every transform component to a magnitude of 1e6; a null
  texture id is absent; a list of numbers of the wrong length is absent, and a transform with nothing left is no transform. A record that is empty after it, or a second record for a face (the first is
  kept), is dropped, and the list is sorted.
- **The size limit on read.** A stored set whose override message could not fit the viewers' buffer at any face count (`GltfOverrideMessage.Fits(set, 45)`, below) **loads with no overrides**, so nothing
  stored can make a message the observers cannot take; the legacy materials of the same record are kept. The stage that changes overrides refuses a change that would break the limit at the prim's real
  face count.
- **API.** `RenderMaterials.GetOverrides()`, `GetOverride(face)` (copies), `SetOverride(record)` (a copy is normalised; an empty one removes the face; false and no change for a record that cannot be kept),
  `RemoveOverride(face)`, `ClearOverrides()`. `Copy()` already round-trips the bytes, so the copy carries the overrides and has a list of its own. `Equals` and `GetHashCode` include the overrides (no caller
  outside the tests compares two records today; a round trip compares what it stored).

### The override message (the encoder; nothing sends it yet)

`GltfOverrideMessage.Encode(localId, overrides, faceCount)` writes the data of a `GenericStreamingMessage` of method `0x4175` (**Documented**, `message_template.msg`,
`llgenericstreamingmessage.cpp`, `llgltfmateriallist.cpp` `applyOverrideMessage`) as LLSD notation, with a `StringBuilder` so that the size is known:

```
{'id':i1234,'te':[i0,i3],'od':[{'mf':r0.5,'rf':r0},{'tex':[u11111111-2222-3333-4444-555555555555,!,!,uffffffff-ffff-ffff-ffff-ffffffffffff],'bc':[r1,r0.5,r0.25,r1],'am':i2,'ds':1,'ti':[{'o':[r0.5,r-0.5],'r':r1.5}]}]}
```

The keys are the viewer's short ones (`tex`, `bc`, `ec`, `mf`, `rf`, `am`, `ac`, `ds`, `ti` with `o`, `s`, `r`); faces are ascending; a `tex` or `ti` array stops at its last present entry and has `!`
(undefined) for a gap; reals are the shortest text that reads back as the same single-precision value (`float.ToString("R")`, invariant culture), booleans are `1` and `0`, the local id is a signed 32-bit
integer. **The observer's limits are invariants** (each **Documented**, and each a memory-safety bug in the viewer if crossed):

| Limit | Why | How the encoder keeps it |
| --- | --- | --- |
| at most **7168** bytes (`GltfOverrideMessage.MaxBytes`) | the viewer copies the data into a fixed buffer of that size (`LLGenericStreamingMessage::unpack`) | `Fits` and `EncodedSize` measure the whole message (with the longest id); `Encode` itself drops the highest faces until the message fits, so it is never over |
| a face below **45** | each `te` value indexes an array of 45 (`applyOverrideMessage`) | faces at or above 45, and at or above the prim's face count, are left out |
| at most **four** `tex` entries | the array is copied into one of four (`applyOverrideLLSD`) | one slot per texture, by construction |
| an alpha mode of **0 to 2** | it is cast to the enum unclamped (`applyOverrideLLSD`) | clamped on every record before it is written |

Every record is checked on a copy first (`Normalise`; an empty one and a second record for a face are left out). **Measured** (a test, on Halcyon itself): the worst case, nine faces with every field present
and every number at the longest text a single-precision value can have, is **6855** bytes, **791** for one such face, within the limit; forty such faces do not fit.

## The material document

A material asset (asset type **57**) and the `gltf_json` of a face override are glTF 2.0 documents that **every observer's viewer parses**: the viewer reads them with tinygltf built with its image loader, so
an image `uri` that is a `data:` URI or a file path is decoded or read on the observer's machine (**Documented**, the viewer's `llgltfloader.cpp` and `LLGLTFMaterialList::onAssetLoadComplete` read with an
empty base directory; what tinygltf then does with such a `uri` is **Recalled**). So **nothing of type 57 is stored unless it passed one checker**, and what Halcyon's own paths store is Halcyon's rewrite, never the
bytes a client sent: the model is the EEP settings document ([environment.md](environment.md), "Halcyon's rules"). The checker is `GltfMaterialDocument` in the framework (`src/Halcyon.Framework/Materials/`),
because the asset store calls it; the LLSD guard it uses, `LlsdGuard`, moved to the framework with it (one guard, no copy; the EEP settings code uses the same class).

**What it takes.** `TryReadAsset` reads an asset, `TryReadJson` a bare glTF text (an asset's `data`, and what LibreMetaverse's `AssetMaterial` writes: see below), `TryReadOverride` a face's `gltf_json`.

| Step | Rule |
| --- | --- |
| Size, first, on the bytes | an asset at most **16 KiB**; its glTF JSON, or a `gltf_json`, at most **8 KiB** of UTF-8; nothing is parsed before |
| The wrapper | an LLSD map of at most eight keys with `version` `"1.0"` or `"1.1"`, `type` `"GLTF 2.0"` and `data`, **all strings**. **Binary** (the form the viewer writes, with or without its `<? LLSD/Binary ?>` header line) is read by a strict reader of exactly that shape: `{`, a count, `k` keys each followed by an `s` string, `}` and the end; a nested value, another type, a repeated key, a bad length or UTF-8, a byte after the end are all refused. **Notation and XML** go through `LlsdGuard` first (its size, depth and node limits, no DOCTYPE, entity or binary value) and must have the same shape |
| The JSON | parsed with `System.Text.Json` at a depth of **16**; a repeated key in an object that is read is refused; the document must be an object |
| **Refused** (the whole document) | scene data (`buffers`, `bufferViews`, `accessors`, `meshes`, `nodes`, `scenes`, `scene`, `skins`, `animations`, `cameras`); any `images[]` entry that is not **exactly** `{ "uri": "<a UUID>" }` (so no `data:` URI, path, URL, `bufferView` or `mimeType`: the UUID is 36 characters in either case, nothing around it); an `extensionsRequired` other than `KHR_texture_transform`; more than one material; more than eight images or eight textures; a texture `source` or a texture info `index` that is not an integer in range; a number that is not a finite single-precision value (`1e999`, `1e39`); a value of the wrong type or length for a field that is kept (`baseColorFactor` has four numbers, `emissiveFactor` three) |
| **Kept** | what the viewer reads (**Documented**, `LLGLTFMaterial::setFromModel` in `llgltfmaterial.cpp`, `setFromTexture` in `llgltfmaterial_templates.h`): the base colour factor and texture, the metallic and roughness factors and the metallic-roughness texture, the normal and emissive textures, the emissive factor, alpha mode and cutoff, double sided, each texture's `KHR_texture_transform` (offset, scale, rotation) and the two `extras` flags `override_alpha_mode` and `override_double_sided` |
| **Clamped** | metallic, roughness and alpha cutoff to 0..1 (the viewer's own clamp), colour factors to 0..1 (the glTF specification's range), every transform component to a magnitude of 1e6; an alpha mode is `MASK` (2), `BLEND` (1) or anything else, opaque (0), as the viewer reads it |
| **Dropped** | everything else: samplers, names, the `asset` block's generator, `extras` keys it does not know, unknown extensions, and the **occlusion texture** (the viewer takes the metallic-roughness texture for it, and the rewrite writes it that way) |
| Texture ids | **not checked** against any inventory, in an asset or an override: as no legacy texture on a face ever was, a texture is fetched by id by every observer already |

A transform whose value is not two numbers is the viewer's default, not an error (the viewer's `vec2FromJson` does the same). **A whole number in a transform is accepted** (`"scale":[2,1]`), although the viewer's
reader takes only a *real* there (**Documented**: `vec2FromJson` and `floatFromJson` test `IsReal`, and tinygltf reads a JSON number with no fraction as an integer, `ParseJsonAsValue` in `tiny_gltf.h`, so a
document written that way is read by a viewer as "no transform"). LibreMetaverse writes whole numbers that way (**Measured**, 3.3.0), so refusing them would refuse its documents; Halcyon rewrites them
with a fraction (below), so an observer reads what the document meant.

**What it writes.** `ToAssetBytes` is Halcyon's canonical asset: **LLSD binary**, `version` `"1.1"`, `type` `"GLTF 2.0"` and `data` the minified glTF JSON of `ToJson`, the same values always the same bytes. The
JSON is in the shape the viewer's `LLGLTFMaterial::writeToModel` and `writeToTexture` give (read, not copied): a texture is written only when it has an id or a transform, each as an `images`/`textures` pair of
its own; the occlusion texture is written as the metallic-roughness one; the emissive factor only when it is not the default; the two `extras` flags only when a flag is set and its field is at the default; a
transform as `KHR_texture_transform`. Numbers are the shortest text that reads back as the same single-precision value, **except that every number of a transform is written with a fraction** (`2.0`), for the
reason above. **At most 2048 bytes of JSON** for every material the checker can produce (the viewer's own declared maximum, `LLGLTFMaterial::MAX_ASSET_LENGTH`, which nothing in the viewer enforces): a test holds the
worst case, every texture and transform and every number at its longest text, which is **1548** bytes.

**The input limit is four times that**, because tinygltf writes every number as a double. **Measured** (tests of this stage, on documents they generate; Firestorm itself was not run): the largest JSON LibreMetaverse
3.3.0 writes (four textures, four transforms, every number a single widened to a double at its longest text) is **1915** bytes, and a document in the shape tinygltf writes (every field, a transform on all five
texture infos, the same numbers) **1939** bytes, 1834 with ordinary numbers. Both are far under 8 KiB, so ADR 0042's open question 5 does not arise.

**Overrides.** `TryReadOverride` reads the same document and then applies the viewer's rule for what an override is (**Documented**, `LLGLTFMaterial::getOverrideLLSD`): a field that differs from the glTF default
(base colour 1,1,1,1; emissive 0,0,0; metallic and roughness 1; alpha mode opaque; alpha cutoff 0.5; not double sided; offset 0,0; scale 1,1; rotation 0), a texture id that is not null (`ffffffff-ffff-ffff-ffff-ffffffffffff`,
"override to no texture", is kept as itself), and an alpha mode or sidedness whose `extras` flag says so. The result is a `GltfOverride` with the face left 0 (the caller names it), already passed through
`GltfOverride.Normalise()`. An empty string is not a document: it means "clear the override" and is the caller's to handle.

**Reasons.** Every refusal gives a fixed phrase ("an image is not a texture id", "the document is larger than 8 KiB"), never any of the input, so a reason can be logged. The checker never logs.

**LibreMetaverse 3.3.0 (Measured).** `AssetMaterial.Encode()` makes the **bare glTF JSON**, with no LLSD wrapper, and its `Decode()` reads only that and fails on the viewer's wrapper. A viewer's asset is the
wrapper, so the bare form is **not** an asset (`TryReadAsset` refuses it and the asset store would too): the headless harness reads Halcyon's asset by taking the wrapper's `data` string out and giving *that*
to `AssetMaterial`. The upload capabilities (stage c) read the viewer's wrapper only and **refuse the bare form**, which no viewer could read back; `TryReadJson` is the reader of the document inside the wrapper.

## Every path that stores a material

**`AssetStore.AddAsset` is the one choke point**: it refuses an asset of type 57 that fails `TryReadAsset` (a `NotSupportedException` with a fixed reason, the existing refusal path of `IsAssetStorageAllowed`; nothing
is stored), from every origin, and **it never stores an asset of type 58 or 59** (the viewer's glTF scene and binary, the `GLTFEnabled` features, which no Halcyon path takes). A passing asset is stored **as it was
given**: the capabilities of the next stage store the rewrite. The default asset sets are stored by `LoadDefaultAssets`, which applies the same check before it stores (the one deliberate addition to the choke point: the
operator's own files, but one rule). Audit (`git grep -n "AddAsset" src`, 2026-11-20); a path that takes a viewer-named type refuses, a path that stores a fixed type of its own cannot reach 57:

| Path | Where | What it stores | Material |
| --- | --- | --- | --- |
| UDP upload, completion | `AssetXferUploader.StoreUploadedAsset` (also for an item made from the upload, `DoCreateItem`, and a task item updated from it) | the type the viewer named | checked at the store; a refusal is `AssetUploadComplete` with `success` false and an alert, nothing stored (**tested**, `PbrMaterialDocumentTests`) |
| UDP new item | `Scene.CreateNewInventoryItem` | for 57 no asset of its own: the item names the **blank material** (below, whatever the transaction id says); for any other type the viewer's asset type with a one-byte body | a material item stores nothing; the glTF scene and binary types (58, 59) are refused by the store, an alert "Unable to create the item." (**tested**) |
| Update of an item through a capability | `Scene.CapsUpdateInventoryItemAsset` (`UpdateNotecardAgentInventory`, `UpdateScriptAgent`) | the item's own asset type | checked at the store (a material item posted here); an alert "Unable to update the item.", the item is unchanged (**tested**) |
| `UpdateMaterialAgentInventory`, `UpdateMaterialTaskInventory` | `MaterialCapsModule`, `Scene.CapsUpdateMaterialAsset` | the **rewrite** of a checked document, a new asset | checked by `TryReadAsset`, rewritten, and checked again by the store ("Material items and saving", below) |
| `NewFileAgentInventory` | `InventoryCapsModule` (`NewAgentInventoryRequest`, `UploadCompleteHandler`) | texture, sound, animation, snapshot, wearable, mesh, object | **refused before an uploader is made** for the type names `material`, `gltf` and `glbin`, in either of the two type fields; any other unknown type is still stored as a texture (not changed: reported) |
| Task inventory capabilities | `TaskInventoryCapsModule`, `UpdateScriptTask`, `UpdateNotecardTaskInventory`, task script and notecard creation | scripts and notecards only (the capability fixes the type) | cannot reach 57 |
| Archive load | `ArchiveReadRequest.LoadAsset`, `AssetsDearchiver` | any type an entry's extension names (57 now has one: `material.llsd`) | checked at the store; a failing material is **not stored, one warning by id, and the load goes on** (**tested**, `ArchiveMaterialTests`) |
| Default asset sets | `AssetStore.LoadDefaultAssets` (every set listed in `AssetSets.xml`) | the sets' own assets | the same check before the store; a set holding a failing material is not named in the marker file and is tried again at the next start. The blank material is one of them (below) |
| Objects, animations, dynamic and baked textures, profile pictures, LSL (`osSetDynamicTextureData`, notecards made by a script) | `Scene.Inventory`, `ScenePresence`, `DynamicTextureModule`, `AssetCapsModule`, `AgentProfileModule`, `LSLSystemAPI` | a fixed type each (object, animation, texture, notecard) | cannot reach 57 |
| The grid's asset server, Aperture, Chattel | WHIP, `Halcyon.Aperture`, `Chattel` | Aperture only reads; Chattel is the asset library under the store and knows no types | **outside the check**: an asset written to the asset server by something that is not a region (an operator's own client, Chattel's speed test tool) is not looked at. The stage that applies a material to a face reads the asset through the store and checks it, so such an asset is never applied; a viewer can still fetch it by id |

An asset stored before this change (the UDP upload accepted any type 57 bytes) is not rewritten or removed: the apply of a later stage refuses to name it (it reads and checks), and its holder's own viewer can still open
the item (the limit EEP has too, [environment.md](environment.md), "Known limits").

**`NewFileAgentInventory` and other unknown types.** The capability picks the stored type from `inventory_type`; a name it does not know (`notecard`, anything invented) is stored as a **texture**, with the bytes
as sent. That is unchanged and is not material-specific; this stage refuses only the three material names. (The notecard rule, [inventory/notecards.md](inventory/notecards.md), already holds that such a path stores no
notecard.)

## The blank material

The viewers name a default material by a constant of their own, `BLANK_MATERIAL_ASSET_ID`, **`968cbad0-4dad-d64e-71b5-72bf13ad051a`** (**Documented**, `indra_constants.cpp`): the material picker's "blank", and the asset
of a material item whose asset id is null (`LLSelectMgr::selectionSetGLTFMaterial`). Halcyon ships it as a **default asset**: `bin/assets/MaterialsAssetSet/` (listed in `bin/assets/AssetSets.xml`, stored at the
next start like every set, named in the marker file once stored), one asset of type 57, **the default material written by `ToAssetBytes`** (every glTF default, no texture). The file is **generated, not written
by hand**: `BlankMaterialAssetSetTests` fails when it differs from what the code writes (`HALCYON_UPDATE_MATERIAL_ASSETS=1` rewrites it, as the EEP defaults are), checks that it passes the checker and reads
as the default, that the set file carries the viewers' id and type, that `AssetSets.xml` lists the set, and that loading the set stores the asset. The id is the viewers' and never changes; a changed default would need an
asset of another id (an asset store never replaces an asset).

## Material items and saving

**A material item is asset type 57 and inventory type 26.** (**Documented**, `llinventorytype.h`: `IT_MATERIAL` is 26 and `IT_SETTINGS` 25, and the type table maps inventory type 26 to asset type 57. ADR 0042 and
the brief say "inventory type 57" in several places; 57 is the asset type's number, and **an item of asset type 57 with inventory type 57 is not a material item and is refused**.) The capability names and the two-step
upload follow the settings capabilities ([environment.md](environment.md), "Settings assets").

**A new material item** (**Documented**, `llviewerinventory.cpp`, `create_new_item`, and `llmaterialeditor.cpp`, `createInventoryItem`): the inventory's "New Material" is a UDP `CreateInventoryItem` of asset type
57 and inventory type 26 with a null transaction id; the editor's save and "save as" send a generated one and then upload through the capability. **Halcyon makes the item at once, naming the blank material, whatever the
transaction id says** (a generated id used to wait for a UDP upload that never comes, a null one stored a one-byte asset that the store now refuses), in the folder the viewer asked for, with the next owner
permissions asked, and tells the viewer of it as for any item. **An inventory type other than 26 with asset type 57 is refused** (a warning in the log, no item). The blank material need not be in the asset store for
the item to be made; it is there once the default asset sets have been loaded, which a running grid has done. (An AISv3 create of a material item is the inventory service's and this stage does not change it.)

**Saving** (**Documented**, `llmaterialeditor.cpp`, `updateInventoryItem`; `llviewerassetupload.cpp`, `LLBufferedAssetUploadInfo`): the viewer posts `{ item_id }` for an item in its inventory to
**`UpdateMaterialAgentInventory`** and `{ task_id, item_id }` for an item in an object to **`UpdateMaterialTaskInventory`**; **it never sends a `task_id` to the agent capability** (it picks the URL by the task id)
and it offers the editor only when the region offers both. Halcyon's capabilities answer as the settings ones do:

| Step | What happens |
| --- | --- |
| The ask | `POST` only, at most 16 KiB (more is `413`, unread). The agent item must be **the agent's own**, asset type 57 and inventory type 26, with **modify** in its current permissions (the viewer is sent "That item is not a material." or "You may not modify that material."). The task item: the object exists, its contents hold the item, the item is a material, the agent may edit the object's contents (`CanEditObjectInventory`) **and** the item gives modify (the rule the settings task capability uses). The agent capability accepts a `task_id` too, as the settings ones do (no viewer sends one there); the task capability requires it. Any other outcome is `{ uploader: "", state: "error" }`. |
| The uploader | a one-shot URL (one post, ten minutes, 32 an agent, its own random path), **at most 16 KiB** (`GltfMaterialDocument.MaxAssetBytes`; more is `413`, unread). The tests of the ask run **again** when the bytes arrive: the item may have moved or lost its right in between. |
| The bytes | read by `GltfMaterialDocument.TryReadAsset`, **the viewer's wrapper only** (`LLMaterialEditor::getEncodedAsset` writes it; LibreMetaverse's `RequestUpdateMaterialAgentInventoryAsync` and `RequestUpdateMaterialTaskInventoryAsync` send it too, **Measured** by the harness tests). LibreMetaverse's bare glTF JSON (`AssetMaterial.Encode()`) is **refused**: no viewer could read it back. A refusal sends the viewer "That material cannot be saved: " and a fixed reason. |
| What is stored | **`ToAssetBytes` of the checked values**, Halcyon's own canonical form, as a **new asset** with a new id (never the uploaded bytes; an asset never changes, so a face that named the old one keeps it), through the asset store, whose check passes it again. |
| The item | the agent's item is updated through the region's inventory write (a write the store did not complete is an error and the viewer is alerted, as for any item); the object's item through the prim's inventory (the object's inventory serial rises and the viewer is sent the object's properties). |
| The answer | `{ state: "complete", new_asset, new_inventory_item }` **only when the asset is stored and the item names it**; anything else `{ uploader: "", state: "error" }`. |

Texture ids inside the document are **not** checked against any inventory (as no legacy texture on a face ever was). Nothing is logged but ids and exception types, never a document, a name or a URL.

**Limits and costs.** The ask at most 16 KiB; the upload at most 16 KiB; a document of at most 8 KiB of JSON (the checker's limit) and at most 2048 bytes written. No setting, no metric, no cache, and nothing new in
any grid service (the inventory service is not touched: the region writes the item as it does for settings; scaling: no change).

**What a viewer sees now.** `UpdateMaterialAgentInventory` and `UpdateMaterialTaskInventory` are offered, so Firestorm's material editor opens and its PBR tab shows
(`LLMaterialEditor::capabilitiesAvailable`). **Applying a material to a face needs `ModifyMaterialParams`, which is stage 17d: until then a face cannot be given a material** (the viewer logs the failure and refreshes
its panel).

**What a stage that reads a material to use it must do.** A stored asset of type 57 from before stage b, or one written outside a region, was never checked: any path that reads a material **to use it** reads it
through the asset store and the checker (`TryReadAsset`), as the archive gatherer does. Saving never reads one.

## Archives

A material asset has the archive extension **`material.llsd`** in both directions (`ArchiveConstants`). A region archive saved with assets carries, for every object it saves: each **face's material**
(`PrimitiveBaseShape.GltfMaterials`), the **textures each face's override names** (the override-to-no-texture id names no asset), and the **textures inside each material asset it gathers**, whether the
asset is a face's or an item in an object's contents (`UuidGatherer.GetMaterialAssetUuids`: the asset is read through the asset store and the checker, with no cache; a material the store does not hold or that does not pass
the check adds nothing more and is logged at Debug by id). Loading an archive stores each material asset through the choke point: **one that fails is not stored, one warning by id, and the rest of the load
goes on** (before, the refusal would have aborted the load). The faces and overrides themselves ride in the object as stored (object XML: `GltfMaterials` and `RenderMaterialsBytes`) and are checked as they are read
(stage a).

## Old data and older regions

- **An object stored before this change** has no `0x80` parameter and no override member, and reads as "no PBR". **An object with no PBR is stored byte for byte as before** in the region database, in Thoosa and in object
  XML: the tests hold the bytes of a shape with every other parameter, of the render materials record with no override and with one legacy material, of a Thoosa snapshot of a plain box and of one with a legacy
  material, and the XML's element names and order, each captured from the code before this change (the Thoosa serializer tests, `StoredFormsAreNamespaceFreeTests` and `SchemaContractTests` pass unchanged).
- **A region of an earlier version, or a grid rolled back, reads a PBR object without harm and drops its materials and overrides when it saves it**, as an earlier region drops the animated mesh mark. **Measured**
  (the design spike for ADR 0042): a blob with the `0x80` parameter last is read by the reader as it was, with every other parameter intact, and saved again it is byte for byte the blob without it; a render
  materials contract with only member 1 reads bytes with overrides, keeps the legacy materials and writes them again without the overrides (`TheContractAsItWasReadsTheNewBytes...` holds this on every run); object
  XML with the new element is read by the earlier serializer with the element ignored. An older region in a grid in which some objects carry PBR therefore shows no PBR and **removes it from what it saves**.
- **No database upgrade, no setting, nothing to run.** `docs/compatibility.md` row 31 and `docs/upgrading.md` say so for operators.
- **The legacy fields are the fallback.** Applying a material never touches a face's legacy texture, colour or Blinn-Phong material (**Documented**, `LLSelectMgr::selectionSetGLTFMaterial` sends only the
  capability request), so a viewer that does not draw PBR keeps showing them.

## Tests

`GltfMaterialStorageTests` (region: the blob's exact bytes for one and three faces and written last after the animated mesh mark; a plain box and a box with every other parameter byte for byte as before; the
reader's refusals (size, count 0 and 15, face 45, null id, repeated face, truncated, claiming more than is left, an unknown parameter before it), the 255-byte bound (272 cut to 255, the 239 and 233 byte
prims whole), a client's `0x80` through `SceneObjectPart.UpdateExtraParam`, the shape copy, object XML (no element without an entry, the element, a round trip, hostile contents, the order of the existing
elements), Thoosa round trips and unchanged bytes), `GltfOverrideTests` (framework: `Normalise` and equality and copy), `RenderMaterialsOverrideTests` (framework: the bytes with no override, a round trip, an
older contract reading the new bytes, hostile stored records), `GltfOverrideMessageTests` (framework: the exact text for a known set, order, gaps, clamps, the limits, the size measurement), and
`RegionStoreTests` (integration, MySQL: a prim with materials and overrides on two faces stored and loaded, and a prim with none storing the same `ExtraParams` and `Materials` bytes as before).

Stage b: `GltfMaterialDocumentTests` (framework: a viewer-shaped asset written by hand in each wrapper format, LibreMetaverse's documents, Halcyon's output read back by LibreMetaverse's `AssetMaterial`, every refusal
above one by one, the clamps, what is dropped, the override rule, the exact canonical text of the blank material, the transform numbers with a fraction, the 2048 byte worst case, the measurements of the
input size and that no reason carries the input), `AssetStoreMaterialTests` (framework: a failing material refused from either origin and nothing stored, a passing one stored as given, types 58 and 59 refused, null
data refused), `BlankMaterialAssetSetTests` (framework: the shipped file, its id, the list, the set stored at start, a hostile material in a default set), `ArchiveMaterialTests` (region: the extension, a save's entries, a
load back, a hostile asset in an archive, a material in an object's contents, a face whose material is not stored), `NewFileAgentInventoryMaterialTests` (region: which type names) and `PbrMaterialDocumentTests` (viewer
harness: `NewFileAgentInventory` refuses the three names in either field, the control that a texture still uploads, a hostile material uploaded over UDP stores nothing, a good one is stored as sent, a new
material made over UDP: that last test is replaced in stage c by the tests below).

Stage c: `MaterialCapsTests` (region, on a scene with a stubbed inventory storage: the ask refused for an item that is not the agent's, not a material (inventory type 57 included), without modify, unknown, in an
object the agent may not edit, an object or item that does not exist, and the task capability with no object; the 16 KiB bounds with `413` for the ask and for the uploader; a single-use uploader; a hostile
document is an `error` and nothing changes; a good one is stored as `ToAssetBytes` and not as sent, under a new id, and the item names it; bare glTF JSON refused; a right lost between the ask and the bytes; a
write the store did not complete; the two catches that turn the store's refusal into an alert and had no test, `CapsUpdateInventoryItemAsset` for a material item and `CreateNewInventoryItem` for the glTF types;
the new material item with and without a transaction) and `PbrMaterialInventoryTests` (viewer harness: a UDP `CreateInventoryItem` with a null and with a generated transaction names the blank material and the viewer
is told, a wrong inventory type is refused; LibreMetaverse's `CreateMaterialAsync` makes an item whose asset, fetched through `ViewerAsset` with `material_id`, is the canonical form with the values sent;
`RequestUpdateMaterialAgentInventoryAsync` replaces an existing item's asset; a material in a cube is saved by its owner through `RequestUpdateMaterialTaskInventoryAsync` and not by a visitor; a hostile upload is an
`error` and the item is unchanged; the uploader takes one post and refuses more than 16 KiB with `413`; an item that is not a material or has no modify gets no uploader), and `CapabilityCanaryTests` with the two
new names in `capability-names.txt`.
