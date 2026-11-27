# PBR (glTF) materials

Second Life added physically based materials in 2023 and 2024: a face of an object can name a **material asset**, a small glTF 2.0 document (base colour, normal, metallic-roughness and emissive
textures, their factors, alpha mode, double-sidedness, texture transforms), and can carry a per-face **override** of any of those values. Firestorm's OpenSim build draws them and offers the material
editor and the PBR tab of the build tool when the region offers the material capabilities ([ADR 0042](adr/0042-pbr-materials.md), handoff brief 17, built in stages).

This page is the feature's page: each stage adds its section. **Stage a (what a face stores), stage b (the material document, the asset store's check, the blank material, archives), stage c (material items and the two inventory capabilities), stage d (applying a material to a face: `ModifyMaterialParams`) stage e (the override messages to the other viewers) and stage f (LSL: the render material functions and the `PRIM_GLTF_*` rules) are built**: the
sections below. **From stage c Firestorm shows its material editor and the PBR tab, from stage d a material can be applied to a face, removed, and given an override, and from stage e every viewer that has the prim is told the override, so the editor and the PBR tab work end to end for everyone in view, and from stage f a script does all of it too ([What a script sees](#what-a-script-sees)).** Every claim about a viewer carries a level: **Documented** (read in Firestorm `master`, the OpenSim build's source, with the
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

### The override message (the encoder; "Telling the viewers" below sends it)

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
| The wrapper | an LLSD map of at most eight keys with `version` `"1.0"` or `"1.1"`, `type` `"GLTF 2.0"` and `data`, **all strings**. **Binary** (the form the viewer writes, with or without its `<? LLSD/Binary ?>` header line) is read by a strict reader of exactly that shape: `{`, a count, `k` keys each followed by an `s` string, `}` and the end, which may be **one NUL byte**; a nested value, another type, a repeated key, a bad length or UTF-8, any other byte after the end (or a second NUL) are all refused. The NUL is the stock 7.2.5 viewer's: its buffered upload writes the `std::string`'s terminator after the map (`LLBufferedAssetUploadInfo::prepareUpload` wrote `length() + 1`; the 7.3.0 base dropped it) and Second Life accepts it, so the reader must; what is stored is the rewrite, which never carries it (brief 91). **Notation and XML** go through `LlsdGuard` first (its size, depth and node limits, no DOCTYPE, entity or binary value) and must have the same shape |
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
is stored), from every origin, and **it never stores an asset of type 58 or 59** (the viewer's glTF scene and binary, the `GLTFEnabled` features, which no Halcyon path takes). A passing asset is stored **as the rewrite**:
the store replaces its data with `GltfMaterialDocument.ToAssetBytes` of the checked values (the same id) before it stores, so what Halcyon keeps is its own serialisation and **never the bytes a client sent** (no name, sampler, unknown extension or extras, nothing over
2048 bytes of JSON), whichever path stored it; the capabilities' own rewrite is then a no-op. The default asset sets are stored by `LoadDefaultAssets`, which applies the same check and rewrite before it stores (the one deliberate addition to the choke point: the
operator's own files, but one rule; the blank material's shipped file is already canonical). Audit (`git grep -n "AddAsset" src`, 2026-11-20); a path that takes a viewer-named type refuses, a path that stores a fixed type of its own cannot reach 57:

| Path | Where | What it stores | Material |
| --- | --- | --- | --- |
| UDP upload, completion | `AssetXferUploader.StoreUploadedAsset` (also for an item made from the upload, `DoCreateItem`, and a task item updated from it) | the type the viewer named | checked and rewritten at the store; a refusal is `AssetUploadComplete` with `success` false and an alert, nothing stored (**tested**, `PbrMaterialDocumentTests`) |
| UDP new item | `Scene.CreateNewInventoryItem` | for 57 no asset of its own: the item names the **blank material** (below, whatever the transaction id says); for any other type the viewer's asset type with a one-byte body | a material item stores nothing; the glTF scene and binary types (58, 59) are refused by the store, an alert "Unable to create the item." (**tested**) |
| Update of an item through a capability | `Scene.CapsUpdateInventoryItemAsset` (`UpdateNotecardAgentInventory`, `UpdateScriptAgent`) | the item's own asset type | checked and rewritten at the store (a material item posted here: **tested**, `MaterialCapsTests`); an alert "Unable to update the item.", the item is unchanged (**tested**) |
| `UpdateMaterialAgentInventory`, `UpdateMaterialTaskInventory` | `MaterialCapsModule`, `Scene.CapsUpdateMaterialAsset` | the **rewrite** of a checked document, a new asset | checked by `TryReadAsset`, rewritten, and checked again by the store ("Material items and saving", below) |
| `NewFileAgentInventory` | `InventoryCapsModule` (`NewAgentInventoryRequest`, `UploadCompleteHandler`) | texture, sound, animation, snapshot, wearable, mesh, object | **refused before an uploader is made** for the type names `material`, `gltf` and `glbin`, in either of the two type fields; any other unknown type is still stored as a texture (not changed: reported) |
| Task inventory capabilities | `TaskInventoryCapsModule`, `UpdateScriptTask`, `UpdateNotecardTaskInventory`, task script and notecard creation | scripts and notecards only (the capability fixes the type) | cannot reach 57 |
| Archive load | `ArchiveReadRequest.LoadAsset` | any type an entry's extension names (57 now has one: `material.llsd`) | checked and rewritten at the store (a passing material in an archive is stored canonical, **tested**); a failing material is **not stored, one warning by id, and the load goes on** (**tested**, `ArchiveMaterialTests`) |
| Default asset sets | `AssetStore.LoadDefaultAssets` (every set listed in `AssetSets.xml`) | the sets' own assets | the same check and rewrite before the store (**tested**, `BlankMaterialAssetSetTests`); a set holding a failing material is not named in the marker file and is tried again at the next start. The blank material is one of them (below) |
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
(`LLMaterialEditor::capabilitiesAvailable`). **Applying a material to a face is `ModifyMaterialParams`, the next section** (stage d): a region that has stage c and not d offers an editor that saves and a build tool that cannot apply
(the viewer logs the failure and refreshes its panel), so the two are taken together.

**What a stage that reads a material to use it must do.** A stored asset of type 57 from before stage b, or one written outside a region, was never checked: any path that reads a material **to use it** reads it
through the asset store and the checker (`TryReadAsset`), as the archive gatherer does. Saving never reads one. Applying a material is that stage: the next section.

## Applying a material: who may, and which assets

**The protocol, as the viewer speaks it.** **Documented** (`llgltfmateriallist.cpp`: `queueApply`, `queueModify`, `queueUpdate`, `flushUpdatesOnce`, `modifyMaterialCoro`, `is_valid_update`; `llcorehttputil.cpp`,
`requestPostWithLLSD`): the viewer posts an **LLSD XML array** (`LLSDSerialize::toXML`) of at most **255** maps to the capability `ModifyMaterialParams`, each `{ object_id: uuid, side: integer, asset_id?: uuid, gltf_json?: string }`;
`object_id` is the prim's own id (a child prim of a linkset is asked by its own id). With `asset_id` it applies a material (the null id removes it) and `gltf_json` is the face's override to go with it (`""` is none: an apply
always sends the key); without `asset_id` it sets the face's whole override (`""` clears it). The answer is read as `{ success: boolean, message?: string }`; any other HTTP status is a failure the viewer only logs
(and it refreshes its panel). **The viewer never sends the `0x80` parameter**, so this request is the only way a client changes a face's material. The viewer's own `side` is a face index; `-1` is allowed by its validity check.
LibreMetaverse 3.3.0's `ObjectManager.ApplyMaterialAsync` and `SetMaterialOverrideAsync` post the same body (**Measured**: `PbrMaterialTests` drive the capability through them).

**The capability.** `ModifyMaterialParams` (`ModifyMaterialParamsModule`, listed in `RegionModuleCatalog`; `capability-names.txt` gains it on purpose): **`POST` only, a body of at most 3 MiB** (more is `413`, unread: 255 entries
of the largest override, 8 KiB of JSON with every character escaped in LLSD XML, fit with room). The body is read through `LlsdGuard` (the one guard for LLSD from a viewer: XML only, no document type or entity, a nesting and
node limit, no text over 16 KiB) and must be an array: anything else is `400 { success: false, message }`. More entries than `MaxUpdatesPerRequest` (255) is `400` and nothing is applied. The agent must be standing in the region
(a root agent: a capability that outlives its avatar, or a neighbour's child agent, is `403`). Entries are counted against the agent's minute (`UpdatesPerAgentPerMinute`, `AgentRateLimiter`, **per entry, and every request at least one**): **one entry is taken before the body is read** (an agent over its limit is `429` before anything is parsed, so no one
makes the region parse 3 MiB bodies without limit), the rest (`entries - 1`) after the body has been read and measured, all or none; over it is `429` for the whole request and nothing is applied, and the request keeps its one. A request the guard refuses, an empty array,
and one of more than 255 entries have each cost one.

**Each entry is checked and applied on its own, in order**, and a refusal of one does not stop the rest:

| Step | Refused with |
| --- | --- |
| an entry that is not a map, with no `object_id` of type uuid or no `side` of type integer, an `asset_id` that is not a uuid, a `gltf_json` that is not a string, or neither `asset_id` nor `gltf_json` | "That change is not valid." |
| the prim is found by id (`Scene.GetSceneObjectPart`) in a live object | "The object cannot be found." |
| the agent may edit the object: `Permissions.CanEditObject(group, agent, Modify)`, **the texture edit's own rule** (`SceneGraph.UpdatePrimTexture`) | "You may not modify that object." |
| `side` is `-1` or a face of the prim (`SceneObjectPart.GetNumberOfSides`, at most 45) | "That face does not exist." |
| `asset_id` may be named (below) | "That material cannot be used." |
| `gltf_json` passes `GltfMaterialDocument.TryReadOverride` (the checker of stage b: at most 8 KiB, the glTF subset, normalised) | "That override cannot be applied: " and the checker's fixed reason |
| the invariants of the apply path (below) | "That face has no material.", "The object cannot hold that." |

The answer is `{ success: true }` when every entry was applied, else `{ success: false, message }` with **the first refusal's fixed phrase**; **no phrase carries any of the request** (an id, a document), and a refusal does not say whether
an asset exists. **The viewer that asked is sent each prim of a refused entry as it is** (`SendAsItIs`: a full update with its extra data to that viewer alone), which puts the face it predicted back; no one else is sent anything for
a refused entry, and nothing is sent for a prim the viewer was never sent (a refusal is not a way to ask for objects out of view). An applied entry sends nothing of its own: the scene's update loop tells every viewer that has the
prim. Debug log lines carry ids only.

**Who may.** `CanEditObject` with the modify right, so exactly the people who may change a prim's texture: the owner of an object that gives modify, a friend who was given the edit right, a god where the grid has them, and the wearer
of an attachment (not a friend of the wearer). Tested against the real permissions module, `GltfMaterialPermissionTests`.

**Which assets: the rule** (`MaterialAssetUse`, Halcyon's own, ADR 0042 point 5; Second Life's server rule is **Recalled**). An asset id alone is not a right: an entry may apply

1. the **null id** (remove the material) or the **blank material**;
2. an asset a **face of the same linkset** already has (re-applying, copying a face to a face);
3. an asset a **material item in the contents of any prim of the linkset** names (asset type 57 and inventory type 26: the path the viewer takes for a material that is not free, `LLSelectMgr::selectionSetGLTFMaterial` and
   `LLToolDragAndDrop::handleDropMaterialProtections` put the item into the object first, so the object's permissions carry the item's restrictions to its next owner);
4. an asset a **material item of the agent's own inventory** names that the agent owns with **copy, modify and transfer in its current permissions** (the case the viewer applies without putting the item in the object), or a material item of the
   **library** (owned by the library owner, ADR inventory/0005: the viewer's own `from_library` rule, whatever its permissions). An agent item with copy and transfer but not modify, or with no transfer, is refused: it has to go into the object first.

**and** the asset must then be **stored, of type 57, and pass `GltfMaterialDocument.TryReadAsset`**: it is read through the asset store, **once for each distinct id in a request** and never kept past it (AGENTS.md rule 7), so a material stored before
stage b's check, or written outside a region, is never applied (its holder's own viewer can still open it). A stored asset that is not a material, a missing asset, a document that fails the checker and an id no rule names are **the same refusal**.
The rules that cost nothing (the null id, the blank material, the linkset's faces and contents) are asked first. Then the asset is read from the store (an id that is not a stored material is refused there: **one asset read and no inventory read**), and only then rule 4: the
agent's inventory is read **once for the request** into the set of the asset ids of the agent's usable material items (`CachedUserInfo.AssetIdsOfItems`: the folders of the material folder type first, then the rest) and the library is walked **once** into the set of its material items' asset ids, however many
ids the request names. Each such read is a database read of the agent's folders and items, so **an agent may make 30 of them a minute** (`GltfMaterialService.InventoryReadsPerAgentPerMinute`, a constant, a fixed window as the other limiters); over it rule 4 does not hold for the request, the entries
rule 4 would have allowed are refused as any unnamed id is (the library included, being part of the same rule), and nothing else changes: the cheap rules and the wait still apply.
The blank material is stored only once the default asset sets have been loaded (a running grid has done it): a grid that has not has no blank material to apply, and the request is refused as for any asset that is not stored.

**The race.** The viewer sends the item it moves into an object (a UDP `UpdateTaskInventory`) and the capability request independently, and does not wait for the item (its own comment: "TODO: check to see if adding the item was successful"). When no rule
holds and the asset **is** a stored, checked material (so there is something the item may be naming), the request **waits for the contents rule, polling the linkset's contents every 50 ms, once for the request and for at most two seconds in all** (a clock
started by the first entry that waits, so two entries that wait cost one wait), and then refuses. An id that is not a stored material is refused at once and costs no wait. The request thread blocks for the wait, and it is a thread of the region's HTTP server, which also serves every other capability and the health endpoints, so **the wait is gated: at most one request of an
agent waits at a time and at most four requests of the region wait at once** (constants, `MaxWaitingRequestsPerAgent` and `MaxWaitingRequestsPerRegion` in `GltfMaterialService`, not settings). A request that would wait and cannot enter is refused at once, as if
the item had never come ("That material cannot be used."), and the gate is left however the wait ends (the item arrived, the time ran out, an exception). Without the gate one agent's 2000 one-entry requests a minute could hold more threads than the server has. No cleaner
way was found without holding the answer open across threads for a capability that answers once.

## The apply path (`GltfMaterialService`)

`Scene.GltfMaterials` is the one place a face's material and override change, and the one the LSL functions call (`llSetRenderMaterial` and the others of "What a script sees"); **it holds the invariants and nothing about who may ask** (permission and the asset rule are the caller's: a viewer and a script are held
to different ones). `SetMaterial(part, side, asset, override)` applies a material (the null id removes it) and **replaces** the face's override with the one given (none for null or empty); `SetOverride(part, side, override)` replaces the face's whole override
(none clears it). `side` is one face or `-1` for every face. The invariants, each checked **on copies before anything is written, so a change is all its faces or none**:

| Invariant | Refused as | Why |
| --- | --- | --- |
| `side` is `-1` or below the prim's face count (at most 45) | `BadFace` | the viewers index their arrays by face |
| an override is only on a face that has a material | `NoMaterialOnFace` (`SetOverride`; under `-1` it sets the faces that have one and is refused when none does; clearing an override is allowed on any face) | the viewer sends an override only for such a face |
| the override passes `GltfOverride.Normalise` (finite numbers, a face below 45) | `BadOverride` | the observer's limits |
| the prim's overrides fit one message: `GltfOverrideMessage.Fits(set, faceCount)` | `OverrideTooLarge` | the viewer's 7168 byte buffer |
| at most 14 materials, and the extra parameters within 255 bytes with the prim's other parameters (`PrimitiveBaseShape.GltfMaterialEntriesFit`) | `TooManyMaterials` | the viewer's `pack` and the one `Variable 1` block |

A real prim has at most nine faces (a mesh eight), so the last two limits are not reachable with real prims (nine of the longest override are under 7168 bytes, nine materials with every other parameter on fit 255 bytes); they are held all the same and
tested with a test seam that raises the face count. **A change that changes nothing** (the same material and override again, removing what is not there) is applied and marks nothing and tells no one. A change **marks the group changed** (it is stored with
the next backup) and a changed material **schedules a full update with the extra data** (`ExtraData`) to every viewer that has the prim; an override-only change schedules none (the override is not in the object update: it is the message of "Telling the viewers" below).
**`GltfMaterialService.MarkChanged` is the single call site that marks the prim for that message** (it is told whether the material and whether an override changed), and
`SendAsItIs` is where the object update and the override message go to the asker of a refused entry. The legacy texture, colour and Blinn-Phong material of a face are never touched (a viewer that does not draw PBR keeps showing them).
`ObjectExtraParams` of type `0x80` from a client still changes nothing.

**One lock for the shape.** The service changes a prim's shape in place under one lock (`GltfMaterialService.ShapeLock`), and `SceneObjectPart.UpdateExtraParam` (a viewer's `ObjectExtraParams` for the light, flexi, sculpt or projection parameter), which copies the shape,
changes the copy and assigns it, holds **the same lock from the copy to the assignment** (nothing is called out of the region under it): without it a change that landed between the copy and the assignment was reported applied and then lost, because the copy carried the old materials
and overrides (`AnOverrideSetWhileAViewersExtraParametersAreEditedIsNeverLost`, `GltfMaterialServiceTests`; it failed in five runs of five before the fix, about 80 to 1900 lost applies in 2000, and passes five of five after). Nothing else takes it.

## Telling the viewers

The viewer never asks for overrides and never sends one by this message (**Documented**, `llgltfmateriallist.cpp`, `applyOverrideMessage`: the sender is compiled out); the object update carries a face's material (`0x80`) and not its
override. So the region sends **each prim's whole override set** after a change and to every viewer the prim is sent to for the first time. The rules are animated mesh's ([animated-mesh.md](animated-mesh.md#what-halcyon-does),
"Telling the viewers"), and the code is **one class both use**.

- **The message.** `IClientAPI.SendGenericStreamingMessage(method, data)`; `LLClientView` sends a `GenericStreamingMessagePacket` (the template's `GenericStreamingMessage High 31 Trusted Unencoded`: a `MethodData` block with the
  16-bit method and a `DataBlock` with a variable block of data) **reliably**, on the task throttle, as `ObjectAnimation` is: an override set is a state, and a lost message would leave the viewer drawing the old one until the next
  change. The method is `0x4175` (**Documented**, `llgenericstreamingmessage.h`, `METHOD_GLTF_MATERIAL_OVERRIDE`) and the data is `GltfOverrideMessage.Encode(localId, overrides, faceCount)` (above). The local id is written as an LLSD
  integer, which is **signed** (a region's local ids may pass 2^31: the viewer reads the integer back into an unsigned id). The set is **the prim's whole set**: a face that is not listed loses its override and an empty `te` clears them all, so a
  prim whose last override was removed is sent once with `{'id':i..,'te':[],'od':[]}`.
- **What marks a prim.** `GltfMaterialService.MarkChanged`, called once for each real change by `SetMaterial` and `SetOverride`: **a change of an override marks the prim**, and so does a material that is **replaced or removed and takes its
  face's override with it** (`SetMaterial` replaces the face's override). The second case matters: the viewer **keeps a face's override when the region sends it a new material id** (**Documented**, `llviewerobject.cpp`, `setRenderMaterialID` with
  `local_origin` false clears nothing; only the viewer's own request does, through `LLTextureEntry::setBaseMaterial`; `LLTextureEntry::setGLTFMaterial` leaves the override alone), so a region that dropped the override with the old material has to say so. A
  material change that changes no override sends no override message (the object update carries it). A change that changes nothing marks nothing.
- **Coalescing and the budget** (`PerViewerSendQueue`, shared with animated mesh; `ObjectAnimationService` and its tests are unchanged). A marked prim is put in the queue of every viewer that has been sent it (`SceneView.HasSentPart`) **at most once every
  `UpdateIntervalMs`** (250; from the frame loop, next to animated mesh's), and each viewer is sent the prims at the head of its queue, **no more than `MaxMessagesPerViewerPerInterval` (32) in one interval**, each prim's set
  **as it is when its turn comes**: 2000 changes to one prim inside an interval are one message with the last state, and a prim that changes while it waits keeps its place and is sent once, with its newest set. The queue is first in, first out (a
  prim that changes every interval cannot keep the others waiting), holds each prim once per viewer (so it is never longer than the prims that viewer has been sent), and goes with the viewer; a prim that was deleted or that the viewer no longer has when
  its turn comes is skipped and costs no message, and a prim that is unlinked while it waits is told as the prim it is. A 255-prim linkset whose overrides all change is told to a viewer over eight intervals (two seconds). **The bound is per prim *and* per
  viewer**, which is what a per-object limit would not give: the one object of 255 prims cannot cost a viewer 255 messages in an interval. Why the shared class: the two messages want the same thing (a state per prim, told to the viewers that have it,
  bounded in rate and in queue length) and differ only in the message built when a prim's turn comes, which is the one action each passes in; neither needed to bend, and animated mesh's own tests pass as they were.
- **A first send** is outside the budget. In the place animated mesh sends a prim's animations to a viewer that is sent the prim (`SceneView.SendPartUpdate`: it arrives, the prim comes into its draw distance, a worn attachment is shown) the
  region sends the prim's override set **right after it queues the object update**, **only if it has any**, so a viewer that arrives, or logs back in, draws the override as the owner saw it. **The message may reach the viewer before the object update**: the
  update leaves in the client's update queue (`LLClientView`'s full update queue, flushed on its own timer) and the message goes at once, and **this was Measured** (`PbrOverrideTests`, a viewer that logs in afterwards received the message first). That is safe by the viewer's own design:
  it keeps a message for an object it does not know, by region and local id, and applies it when the object arrives (**Documented**, `llgltfmateriallist.cpp`, `cacheFullUpdateGLTFOverride`, `applyQueuedOverrides`; LibreMetaverse's `Simulator.GLTFMaterialOverrides` does the same,
  and the harness reads the override on the cube's own face after the cube arrives). Animated mesh's list has the same order and the same cure. That message is one for each prim the viewer is sent anyway and is not part of the budget. A prim with no override sends nothing.
- **The refusal echo** of a refused `ModifyMaterialParams` entry (`GltfMaterialService.SendAsItIs`) sends the asker the prim's object update **and its override message** (an empty set for a prim with none, which clears the viewer's predicted
  override), to the asker alone and only for a prim it was sent.
- **The set is read when it is sent**, from `part.Shape.RenderMaterials` as it is then and never kept (the shape object is replaced by a copy when the extra parameters are set, and the service changes the record in place under its own lock; the record has a lock
  of its own, so a message sees a consistent set), with the face count of the prim.
- **The invariants hold for every message sent**: at most **7168** bytes, faces below 45 **and** below the prim's face count, at most four `tex` entries, an alpha mode of 0 to 2. `GltfOverrideMessage.Encode` enforces them whatever it is given (it is the
  single writer; a set that cannot fit is cut, though the service refuses a change that would not fit, so only a stored set could be cut, and a hostile archive's set is dropped when it is read), and `GltfOverrideMessageServiceTests` reads every message a viewer
  is sent and asserts all four, for the sets the service accepts and for a hostile stored set planted past the reader (faces 60, an alpha mode of 9 and of -4, a number that is not a number, two records for a face, forty-five faces of every field at its
  longest), so a later change to the encoder cannot slip past.

## What a script sees

Stage f ([ADR 0042](adr/0042-pbr-materials.md) point 7, in scope by the owner's general approval of 2026-11-20 of Second Life functions Halcyon can cleanly support): scripts set and read a face's material and override through the **same apply path** a
viewer's request takes (`Scene.GltfMaterials`), so the invariants, the storage, the marking, the coalescing and the messages to the viewers are the ones above. The code is `LSLSystemAPI.PbrMaterials.cs` (the five functions and the five rules), the rules'
two cases in `LSLSystemAPI.cs` (`SetPrimParams`, `GetPrimParams`), and the rule for which material a script may name in `MaterialAssetUse.MayNameHeld`. **The behaviour below is Measured**, on the Second Life beta grid (channel Luau, 2026-11-23, not the main grid: the main-grid claim stays Recalled until a run on it), by the check `17-gltf` (suite `gltf`, 201 cases): Halcyon answers every one of the 201 as Second Life
did (the replay of the check against `LSLSystemAPI` through the real compiler and VM, with the same case text, differs in none). The sources of what the check did not ask are the keyword file (`keywords_lsl_default.xml` in the viewer's tree) and the LSL wiki page of each name
(`PRIM_RENDER_MATERIAL`, `PRIM_GLTF_NORMAL`, `PRIM_GLTF_EMISSIVE`, `PRIM_GLTF_METALLIC_ROUGHNESS`, `PRIM_GLTF_BASE_COLOR`, `llSetRenderMaterial`, `llSetLinkRenderMaterial`, `llGetRenderMaterial`, `llSetLinkGLTFOverrides`, `llIsLinkGLTFMaterial`; read 2026-11-20), **Documented**:
the permission case (a get by an owner who lacks full permissions on the object) was not asked. The debug-channel errors Second Life shouts for a refusal are not captured by the check; Halcyon's fixed phrases are its own.

**The functions and rules** (table numbers 543 to 547, the next free after 542; the constants are the keyword file's: `PRIM_GLTF_NORMAL` 45, `PRIM_GLTF_EMISSIVE` 46, `PRIM_GLTF_METALLIC_ROUGHNESS` 47, `PRIM_GLTF_BASE_COLOR` 48,
`PRIM_RENDER_MATERIAL` 49, `PRIM_GLTF_ALPHA_MODE_OPAQUE`/`BLEND`/`MASK` 0 to 2, `OVERRIDE_GLTF_BASE_COLOR_FACTOR` 1, `_BASE_ALPHA` 2, `_BASE_ALPHA_MODE` 3, `_BASE_ALPHA_MASK` 4, `_BASE_DOUBLE_SIDED` 5, `_METALLIC_FACTOR` 6, `_ROUGHNESS_FACTOR` 7,
`_EMISSIVE_FACTOR` 8, and `INVENTORY_MATERIAL` 57):

| Name | What | Level |
| --- | --- | --- |
| `llSetRenderMaterial(string material, integer face)`, `llSetLinkRenderMaterial(integer link, string material, integer face)` | apply a material to a face (`ALL_SIDES` is -1) of this prim or the linked prim(s); a new material keeps each face's texture transforms and clears the rest of its override; `NULL_KEY` removes the material and keeps the transforms too; a face below -1 is `ALL_SIDES` and a face past the last one does nothing; `llSetLinkRenderMaterial` with link 1 on an object of one prim does nothing | **Measured** (beta grid: `clears-*`, `lsrm-face-minus-2`, `lslrm-root`); the delay is 0.2 s (Documented) |
| `llGetRenderMaterial(integer face)` | the face's material: the **name** of the material item of this prim that holds it, else its key, **`NULL_KEY` when the owner lacks full permissions on the object** (the permission read is the object's owner mask, as `llGetTexture`'s), `NULL_KEY` for a face with no material and for a face that does not exist; `ALL_SIDES` is face 0. A **string** in a list (a UUID-looking answer is a string, `TYPE_STRING`); the name is that of any item of the prim that holds the asset (a texture's key reads as the texture item's name) | **Measured** (`prm-key-of-a-texture`, the `prm-*` and `lsrm-*` cases); no delay |
| `llSetLinkGLTFOverrides(integer link, integer face, list params)` | sets or clears individual overrides: the eight `OVERRIDE_GLTF_*` codes, each followed by its value (a vector for the two colours, a float for alpha, cutoff, metallic and roughness, an integer for the alpha mode and double-sided), `""` clearing one | **Documented**; no delay |
| `llIsLinkGLTFMaterial(integer link, integer face)` | TRUE when the face has a PBR material; `ALL_SIDES` TRUE only when every face has; FALSE for a link that does not exist, for `LINK_SET`, `LINK_ALL_OTHERS` and `LINK_ALL_CHILDREN`, and for a face that does not exist | **Documented**; no delay |
| `PRIM_RENDER_MATERIAL, integer face, string material` | the material, in `llSetPrimitiveParams`, `llSetLinkPrimitiveParams(Fast)`, `llGetPrimitiveParams` (returns `[string material]` for each face; none for a face past the last one; every face's for a face below -1) and `llGetLinkPrimitiveParams` | **Measured** |
| `PRIM_GLTF_NORMAL`, `PRIM_GLTF_EMISSIVE`, `PRIM_GLTF_METALLIC_ROUGHNESS`, `PRIM_GLTF_BASE_COLOR` | the override of one texture slot: `face, texture, repeats, offsets, rotation`, then NORMAL nothing, EMISSIVE `tint`, METALLIC_ROUGHNESS `metallic_factor, roughness_factor`, BASE_COLOR `tint, alpha, alpha_mode, alpha_cutoff, double_sided`; the get returns the same values after the face (see "What a get returns") | **Measured** |

`llIsLinkGLTFMaterial` and `INVENTORY_MATERIAL` are not on the brief's list: they are the family's own (the keyword file lists both, they need nothing the apply path does not have, and a script that lists its material items needs the constant), added under the owner's general approval.
Every other function that mentions a material (`llGetInventoryType` and the others of the inventory) works on a material item without a change: an item's asset type is 57, which is what `INVENTORY_MATERIAL` names.

**Which material a script may name** (`MaterialAssetUse.MayNameHeld` for a name; a key needs no gate): the **name of a material item** (asset type 57, inventory type 26) **in the prim the script is in**, which is then **read through the asset store and checked**
(`GltfMaterialDocument.TryReadAsset`, as the viewer's path does: a material stored before stage b's check is never applied), **once for each distinct item in a call and never kept** (rule 7); or **any key**, which is taken as it is. **Second Life accepts a key that names no material the
object holds and no material at all** (beta grid: `prm-key-foreign`, `lsrm-key-foreign`, `lslrm-key-foreign` accepted the key of a material that is not in the contents, and `prm-key-of-a-texture` the key of a texture, each read back as that key or, for a texture the prim holds, as its item's
name), so Halcyon does the same (the owner's decision of 2026-11-23, rule of "align"): the earlier rule that a script may only name a key its linkset already holds is gone, **ADR 0042 point 7's key rule no longer applies to scripts**, and a script can no longer be refused a key. The null key
removes. The region reads **nothing** for a key (no asset read, no check): a face holds a key no material answers to the way a face holds a material the viewers cannot fetch, and a viewer shows what it shows for any material it cannot fetch. Still refused, with an error and no change: the name
of an item that is not a material (skipped, as `llStartObjectAnimation` skips one that is not an animation, so a later material of that name is used), a name that is in no item, the empty string, and a name whose item holds an asset that is not stored or not a valid material.

**What a `PRIM_GLTF_*` rule does.** Each slot is a value of its type, or `""`, which **clears that one override** (the wiki says an empty string clears an override). A rule **replaces its own slots** (the texture, its three transform values, and its own factors)
and leaves every other value of the face's override as it was, which is why the apply path gained `GltfMaterialService.ChangeOverride`: the capability's replace-the-whole-override is not a rule of a script, and under `ALL_SIDES` each face's own other values are kept and all
the faces change or none does. A texture is **the name of a texture item of this prim** or **any key** (an override's texture is the viewer's own path: a texture id carries no right, and the apply path stores no more than the id, as it does for the capability); **`NULL_KEY`
is an override to no image** (the viewer's `GLTF_OVERRIDE_NULL_UUID`, kept by `GltfOverride`) and `""` is no override (**Measured**: it reads back as `""`). **A name that is neither an item nor a key is not a refusal: the rule is applied and its texture is an override to no image**
(beta grid, `n-tex-no-such` and `n-tex-material`: it reads back as the null key), and the debug channel is told. **Repeats and offsets are not clamped** (beta grid: 10001, 20000 and an offset of 1.5 read back as given; the apply path's own bound, a magnitude of a million, is the only one);
the factors, the alpha, the cutoff and the colours are clamped to 0..1 and the alpha mode to 0..2 by `GltfOverride.Normalise`, as for a viewer, and so is Second Life (the same cases). A number that is not finite is refused. A
**base colour override is one value** (`BaseColor`: red, green, blue, alpha): the wiki says the colour factor and the alpha are **coupled** (an override of one gives the other an override too, with the defaults `<1,1,1>` and 1.0), and the check agrees (a tint of `""` with an alpha of 0.5
reads back `<1,1,1>` and 0.5, both `""` read back `""` and `""`); it is stored as one value, so `llSetLinkGLTFOverrides` with only one of them **given as `""`** clears **both** (Halcyon's reading: not asked). **A rule on a face that has no material keeps only the texture transforms**
(repeats, offsets, rotation; beta grid: `n-no-material` read back its repeats and nothing else, and no other rule's factors or textures): a face with no material can hold an override that is nothing but those, which a material later put on the face finds there; the call is no error,
under `ALL_SIDES` every face changes (the whole rule where there is a material, its transforms where there is not), and a call that gives no transform to a face with no material (`llSetLinkGLTFOverrides` of a factor) keeps nothing. **A face below -1 is `ALL_SIDES`**, for every set and get here
(beta grid: -2 set and read all six faces); a face past the last one changes nothing.

**What a get returns.** **The override, not the effective value** (Measured, 128 of the 201 cases): a value the face does not override is the empty string `""`, for the texture, the emissive tint, the metallic and roughness factors, the base colour tint and the alpha (both `""` when neither is overridden),
the alpha mode, the cutoff and the double-sided flag; the texture transforms read their defaults (repeats `<1,1,0>`, offsets zero, rotation 0). An override's **texture is a key** (type key, `TYPE_KEY`, never the item's name; the null key for an override to no image), which a script is given
when the owner has full permissions on the object or the item that holds the texture is itself full permission, else the null key (the check did not ask the permission case: this is the earlier rule, the key being what `llGetInventoryKey` shows only a full-permission item); the
alpha mode and double-sided flag are integers, the rest vectors and floats (the type digits are `4 5 5 2` for the normal rule and `4 5 5 2 5 2 1 2 1` for the base colour, as in Second Life). `ALL_SIDES` and any face below it add each face's values in turn; **a face past the last one adds
what a face with nothing set adds** for a `PRIM_GLTF_*` rule (4, 5, 6 or 9 values) and nothing for `PRIM_RENDER_MATERIAL` (beta grid).

**Errors.** Every refusal is a debug-channel error from the function or rule (`ScriptShoutError`) with a **fixed phrase that never echoes a name, a key or a number**: the material cannot be used (it must be a material in this prim's inventory, or a key);
the texture is not a texture in this prim's inventory or a key (the rule is still applied, its texture an override to no image); the parameters are too few or of the wrong type (a rule that is too short or has a value of the wrong type **ends the call**, as the other rules' shortage does; an `llSetLinkGLTFOverrides` list with an unknown code, a missing
value or a value of the wrong type is **refused whole**, nothing applied); the face has no material to override; a value cannot be kept; the object cannot hold that (the apply path's message-size and material-count invariants). A call that targets several prims says each distinct
refusal once. A face that does not exist and a prim that is gone fail silently.

**Cost and flooding.** A script's rate is bounded as a viewer's is: a change marks its prim, and each observer is told **at most one message per prim per interval and 32 messages per interval** whatever the script does (`ALoopOfTwoHundredChangesFromAScriptIsOneMessageToAnObserverWithTheLastState`); a change that changes nothing marks
nothing. The two setters sleep 0.2 s. A material set by name reads its asset from the store **once for each distinct item in a call** (one `MaterialAssetUse` for each of `llSetPrimitiveParams`, `llSetLinkPrimitiveParams(Fast)`, `llSetRenderMaterial` and `llSetLinkRenderMaterial`, as a viewer's request reads each id once;
ten `PRIM_RENDER_MATERIAL` rules naming one item are one read, two calls are two, and nothing is kept across calls: AGENTS.md rule 7); **a key is not read at all**. A script that makes the call in a loop through `llSetLinkPrimitiveParamsFast` (no delay) still reads the store once per call, as fast as the script engine
runs it; the store is local disk or WHIP and the script's own time budget bounds it, as for any other asset read a script triggers (`GltfMaterialFunctionTests`: `OneCallWithTenRenderMaterialRulesNamingOneHeldItemReadsTheStoreOnceAndTwoCallsReadItTwice`). The null key and every other key read nothing. **Energy is not charged** (Halcyon has none).

## Limits, and where they are set

`[PbrMaterials]` in `Halcyon.toml` ([configuration.md](configuration.md#pbrmaterials); `PbrMaterialSettings`, read by the region): there is **no `Enabled` key** (ADR 0042 option F: PBR is not switched off).

| Key | Default | What it bounds | Read by |
| --- | --- | --- | --- |
| `MaxUpdatesPerRequest` | `255` | entries in one `ModifyMaterialParams` request (1 to 255); more is `400`, nothing applied | stage d |
| `UpdatesPerAgentPerMinute` | `2000` | entries one agent may send in a minute, counted per entry and every request at least one (1 to 1000000); over it `429`, nothing applied | stage d |
| `UpdateIntervalMs` | `250` | the shortest time between two override messages for one prim (10 to 10000) | stage e |
| `MaxMessagesPerViewerPerInterval` | `32` | override messages one viewer is sent in one interval (1 to 1000); the rest wait their turn | stage e |

The other limits are not settings: 30 reads of the agent's inventory for a request an agent a minute, a body of 3 MiB, 14 materials and 255 bytes of extra parameters, 7168 bytes of override message, a document of 8 KiB read and 2048 written, two seconds of wait for an item that is arriving (one waiting request for each agent and four for the region).
`SimulatorFeatures` announces **`PBRMaterialSwatchEnabled: true`** (the viewer's own preview swatch of a material; **Documented**, `llviewerregion.cpp`, `setSimulatorFeatures`); `GLTFEnabled` is the viewer's glTF scene switch and not PBR materials
(`enable_gltf`), so it stays unannounced, as do the terrain keys; the material editor and the PBR tab are offered by the two `UpdateMaterial*` capabilities (`LLMaterialEditor::capabilitiesAvailable`), not by a feature key.

## Security

- **Who may change a face** is a texture edit's rule, tested against the real permissions module (the owner, a stranger, a friend with and without the edit right, an attachment's wearer and someone else, a god, an object that is no-modify to its owner).
- **A material is not a right by its id.** The rule above closes the cheap path (naming an id seen in someone else's object) and keeps the item-in-contents chain honest, so a no-transfer or no-modify material only reaches an object through the item, whose permissions the object then
  carries. It does not make a material's contents secret: every observer fetches the asset by id and a viewer can always "save as" a copy of what it can see, as with textures. That residual is accepted and stated (ADR 0042).
- **An item that names a material can only come from the region's own paths.** The UDP `LinkInventoryItem` once made an item of any type naming any asset id (found in review of brief 17, fixed at the time so that it made only links, asset types 24 and 25; the message is retired altogether since, brief 19: a UDP link makes nothing at all), which would have let a viewer name another
  resident's material by forging an item of its own; the other messages that make or copy an item were checked: `CreateInventoryItem` (the region makes the asset, or it is the sender's own upload, whose id is derived from the sender's secure session), `CopyInventoryItem` (source,
  type, asset id and masks come from the stored item), `UpdateInventoryItem` (retired since: the AIS item update keeps type, asset and base masks as stored), `MoveInventoryItem`, `UpdateTaskInventory` (a new item is copied from the sender's own inventory), `RezObject`, `RezScript`, `MoveTaskInventory`, the inventory
  folder messages (no asset id), and the inventory service's AIS requests (settings items and links 24 and 25 only). A viewer cannot send a `BulkUpdateInventory`: it is only sent to a viewer. See [security.md](security.md#a-viewers-link-request-makes-links-and-nothing-else).
- **A hostile document cannot reach an observer**: a stored asset is read and checked again when a face would name it, and an override is parsed into `GltfOverride` and re-encoded by the region.
- **Floods**: a request is bounded in bytes, entries, and (per agent) entries a minute, and a refused request or entry costs the log a line at Debug; a request reads the agent's inventory and the library at most once and an agent at most 30 times a minute (an id that is not a stored material costs no inventory read); the wait for an arriving item is two seconds for a request at most, one waiting request for an agent and four for the region (a request that cannot wait is refused at once). **What observers receive is coalesced**:
  at most one message per prim per interval and 32 per viewer per interval whatever the rate of change, a script's rate included (17f), a queue is never longer than the prims its viewer has been sent, and a deleted prim or a gone viewer leaves nothing behind.
- **Observers**: an override is sent only to viewers that have been sent the prim, so a viewer is not told about, and cannot probe, objects out of its view; every message is at most 7168 bytes with faces below 45, so no stored or sent set can overflow a viewer.
- **A refusal leaks nothing**: the answer is one fixed phrase that echoes nothing, the same for every reason an asset is refused, and the re-send of the prim is to the asker alone and only for a prim it was sent.
- **Logs** carry ids and exception types, never a document, an override or an asset's bytes.

## Known limits

- **An override reaches a viewer within an interval and, for a busy region, later**: a viewer is told at most 32 prims an interval, so a prim that changes while 255 others do is told up to two seconds after. That is the cost of the bound, and both numbers are settings.
- **A message lost in the network is resent by the reliable channel, not by the region**; a viewer that misses one (it was out of view when the prim changed) is told the whole set the next time the prim is sent to it, which is when it sees the prim again.
- **A prim that goes out of a viewer's view and comes back is told again on the first send** even if nothing changed (a message for each prim it is sent anyway).
- **Only the prim is addressed, never a link set**: each prim of a linkset is its own message; a 255-prim linkset is up to 255 messages over several intervals.
- **Terrain PBR is its own section** ([Terrain](#terrain), handoff brief 61). **No other LSL function of the family** than the ones in "What a script sees": the keyword file lists no more.
- **Real-viewer checks are the owner's** ([viewer-validation.md](viewer-validation.md), "Brief 17: PBR materials"): the harness reads the message and LibreMetaverse parses it as a viewer does, but nothing in the harness draws.

## Owner decisions

The open questions of [ADR 0042](adr/0042-pbr-materials.md) and where they stand (the owner accepted the ADR as written on 2026-11-20; nothing below was changed by building):

1. **The asset rule (point 5)**: built as written (stage d).
2. **A script naming a material by key only when the object already holds it (point 7)**: built as written (stage f), then **withdrawn** on 2026-11-23: the check `17-gltf` showed Second Life accepts any key (the cases `prm-key-foreign`, `lsrm-key-foreign`, `lslrm-key-foreign`, `prm-key-of-a-texture`), and the owner's rule is to align; a key is taken as it is (see "What a script sees").
3. **A new material item gets the blank material (point 6)**: built as written (stage c).
4. **No switch to turn PBR off**: none; there is no `Enabled` key, and the cost for a viewer that does not use PBR is nil (it is sent no override messages for objects that have none).
5. **The document limits (8 KiB read, 2048 written)**: built as written (stage b). Raise only if a real viewer's document is measured above 8 KiB.
6. **Terrain PBR**: built by brief 61 ([ADR 0043](adr/0043-terrain-pbr.md), the section [Terrain](#terrain)).
7. **`PBRMaterialSwatchEnabled` announced**: announced (stage d).

Built in stage e and worth the owner's eye (neither changes an ADR decision): **an override that a replaced or removed material takes with it is sent** (the viewer would otherwise keep it, above), and **the first send is sent as the object update is queued, so it may arrive before the object** (the viewer keeps it: see "Telling the viewers").

Built in stage f and worth the owner's eye (none changes an ADR decision; each is a reading of what the wiki leaves open, and the check `17-gltf` asks Second Life about it): **a script's get returns the glTF default for a value that is not overridden** (a texture as `NULL_KEY`); **`NULL_KEY`
is an override to no image and `""` no override**; **a value beyond a range is clamped, not refused**; **an override on a face with no material is an error**; **clearing the colour factor or the alpha alone clears both** (they are stored as one value); **a script's key is accepted only
when the object holds it** (above). Two functions and a constant beyond the brief's list were added under the 2026-11-20 general approval: `llIsLinkGLTFMaterial` and `INVENTORY_MATERIAL`.

## Terrain

A region has four **terrain detail slots**. Since 2024 a viewer can draw a PBR material in each, scaled, rotated and offset by the region. This section is the feature as built by handoff brief 61 ([ADR 0043](adr/0043-terrain-pbr.md), accepted
2026-11-21, with the owner's answers to its nine questions); the design and its evidence are in the record, this is the page of what is there. **Documented** below is Firestorm's OpenSim build (`master`): the file and function are named, the source's path never. The Second Life server's behaviour is
**Recalled** throughout (no script reads the terrain, so no Second Life check can settle it). The three other viewers' terrain code is in [viewer-support.md](viewer-support.md#cool-vl-viewer-as-read).

### The protocol as the viewers speak it

- **The ids travel in the old `texturedetail` message, with nothing to tell materials from textures.** (**Documented**, `llfloaterregioninfo.cpp`, `LLPanelRegionTerrainInfo::sendUpdate`.) The Terrain tab sends the same three `EstateOwnerMessage`s it always did: `texturedetail` (four
  strings `"<slot 0..3> <uuid>"`), `textureheights` and `texturecommit`; in material mode the four ids are material ids. A viewer holds a slot's id as a texture or a material by whichever loads.
- **A viewer learns the ids only in `RegionHandshake`** (`TerrainDetail0` to `3`: `llviewerregion.cpp`, `unpackRegionHandshake`) and the overrides only with `GET ModifyRegion`, once per handshake **if it holds the capability then**.
- **`ModifyRegion` carries only overrides** (`llpbrterrainfeatures.cpp`, `queryRegionCoro`, `modifyRegionCoro`): `GET` answers `{ success, overrides: [at least four maps] }`; `POST` is an LLSD XML map `{ overrides: [four maps] }`, each the viewer's short-key override map (`tex`, `bc`, `ec`, `mf`, `rf`, `am`, `ac`, `ds`, `ti`), the Terrain tab's own being **transforms only**, the same on all four texture infos.
  After `texturedetail`, `textureheights` and `texturecommit` the viewer POSTs only when it is in material mode **and** the region announced `PBRTerrainTransformsEnabled`; the UDP messages and the POST are independent and **their order is not guaranteed**.
- **`SimulatorFeatures`**: `PBRTerrainEnabled` shows the tab's material check box, `PBRTerrainTransformsEnabled` the transform panel and the POST. The viewer requests `SimulatorFeatures` after `ModifyRegion` (`LLViewerRegion::setCapability`), so that request proves it holds every capability the seed gave it.
- **Who may, in the viewer** (**Documented**, `refreshFromRegion`): the region owner, a god or an estate manager (the handshake carries `isEstateManager`).

### What is stored, and what old data sees

**One table, `region_terrain_materials`** (region upgrade 4, [database.md](database.md)): one row per region that ever had a material set or an override, `region_id`, `material_1` to `material_4` (the null id means none; a row with a null id is read as **no set**), `overrides` (a protobuf
list, field 1, of the override record of a face with the slot as its face: at most four, none empty, each read through `Normalise`; a corrupt blob reads as none) and `updated`. **No row means textures, as before.** The legacy `regionsettings.terrain_texture_1` to `_4` and the elevation ranges are
**never overwritten by a material id** and `RegionSettings.Save()` writes only what it wrote: an older region binary, the website toolkit and an older archive read what they always read. The set and the overrides are held in memory by `Scene.TerrainMaterials` (`TerrainMaterialService`), loaded when the region
starts and never read per request, the one writer of the row (the store first, then the memory; a failed write leaves the memory as it was and is reported; a change that changes nothing writes nothing). **Two locks**, as `EnvironmentState` has: readers (the handshake of every login and every broadcast, the `GET`) take a short lock for a copy and never wait for a database write; writers (and a reload) are serialised by a second lock, write the store with no reader waiting and publish only after it is stored, so a slow database delays only the manager who is changing the terrain. A table that cannot be read is **one error line** that says to run `hc-database --upgrade --type rdb`,
the feature is off and neither key is announced. The map tile is made from the legacy textures and **is not changed** by a PBR set (the owner's decision: for now).

### Who may, and which materials a slot may name

`texturedetail` and the `POST` both use the estate rule, `CanIssueEstateCommand`: the estate owner, an estate manager, a god; **not** a parcel owner. For a slot the asset rule is ADR 0042 point 5 adapted for land (`MaterialAssetUse.MayNameOnLand`): the **blank material**; **a material the region's
set already has** in any slot; **a material item of the caller's own with copy** (modify and transfer are **not** required: the owner's decision, because land has no next owner and Cool VL Viewer's own picker asks for copy alone), or a library item; and the asset must be stored, type 57 and pass the checker. **Every id is checked, the blank material and the ids of the region's set included** (a held id was checked when it was set, but a store that lost the asset or a hand-edited row can break that; the blank material ships as a default asset): the asset is read through the asset
store **once for each distinct id of a message** (no cache; the classification below shares the read) and the caller's inventory and the library once for the whole message, from the shared 30 a minute, and only for an id the first two rules do not name. A message that re-sends the region's own four ids therefore costs four small reads and no inventory read. There is no contents rule, no wait and no gate.
A refusal is **one fixed alert** whatever the reason (an id that is not stored, a stored material the caller has no right to, a texture among materials, too few slots, a failed read): the alert carries no id and no reason.
**What a refusal does not hide**: in a message of three textures and a probe id, the probe decides between saving (it is a texture or not stored) and the refusal (it is a stored material). That tells the manager whether the id is a **stored asset of type 57**, which `ViewerAsset` (`material_id`) already tells any viewer that asks, with no permission check ([Aperture](aperture/api.md)): nothing private. An unstored id and a texture are not told apart.

### What `texturedetail` does

Parsed without exceptions (`TerrainDetailMessage`): a slot is an integer 0 to 3, a null id is ignored, more than four entries refuse the message before any is parsed; one event carries the whole message. The estate module then, **on the manager's own packet thread** (`textureheights` and `texturecommit` follow and must see the result):
the permission; **one rate-limit unit before anything is read** (10 a minute per agent, the legacy path included; over it the message is ignored and the manager is told "Too many terrain changes."); each id **classified** (a material: the blank material or an id of the current set, no read; a texture: an id equal to a current legacy id, no read; otherwise read once, a material when stored with type 57). **Classifying an id loads the whole asset**: Chattel and WHIP have no call for an asset's type or size alone (`IAssetServer` is a whole-asset get and a store; WHIP's `TEST` says only that an id is there), so a size cap before the load cannot be had. What is done instead: an asset is loaded only while the message can still be all one kind, so the first id that conflicts with what is already known (a known material beside a texture) refuses the message and the rest are not loaded, and a message that already mixes known kinds loads nothing. Four textures the region does not hold still cost four loads, once each; that is the price of telling a texture from a material, and it is paid on the manager's own packet thread at most ten messages a minute; then
**all textures** are saved exactly as before (one save and one tile taint each) and, **the material set and its overrides are cleared whatever the ids are** (brief 95: a viewer in texture mode was never told the legacy ids while a set exists, so choosing them is choosing textures; a region with nothing to clear writes and says nothing) and the manager told "The terrain materials were cleared."; **all four materials** passing the rule are stored (a set the region already has writes nothing; **the overrides are kept**); **anything else** (a mixture, fewer than four slots, a refused id, **a read that failed**) is
**refused whole**, nothing changes and the manager is told "The terrain materials could not be set." A failed read refuses the message so that an outage can never write four material ids over the legacy slots (`AssetStore.TryGetAsset` tells a failed read from an asset that is not there).

### What each viewer is told

**One set of ids for every viewer** (the owner's decision): `sendRegionHandshake` puts the set's ids in `TerrainDetail0` to `3` for **every** viewer when the region has a set, and the legacy ids when it has none; there is no per-viewer content. The seed request is bounded at **32 KiB** (`413`, unread) and is still not read: every registered capability is answered whatever was asked.
**The first time an agent's `SimulatorFeatures` capability is requested** (once for each `Caps`), a region with a set sends **that agent alone** one more handshake: a viewer handshaken before it held `ModifyRegion` then follows it with a `GET`. A region with no set sends nothing extra. After an effective change (`texturecommit`, an effective POST) every agent, root and child, is sent a handshake.
A viewer from before 2024 fetches each id as a texture, is answered `404` and does not draw the terrain as designed on a region whose manager chose PBR: accepted (ADR 0022: not a target).

### `ModifyRegion`

One capability URL for each agent, a `POST` with `Caps.RegisterHandler` and a `GET` with `Caps.RegisterAdditionalVerb`, both removed with the agent's capabilities, registered only when the table is readable.

- **`GET`**: any agent that holds the capability, root or child; `200 { success: true, overrides: [exactly four maps] }`, an empty map for a slot with none, written by `GltfOverride.ToLlsd`, which holds the observer's invariants by construction (at most four `tex` and `ti`, `am` 0 to 2, every number finite, the shortest text that reads back as the same single). From memory: no database, no asset read. 60 a minute (`429`); **a request body of more than 1 KiB is `413`, unread** (`RestStreamHandler.BodylessRequestBytes`: no viewer's request has a body, and the limit is asked after the body was read, so the bound is what stops a resident filling the simulator's memory through its own capability URL).
- **`POST`**: a root agent standing in the region (`403` otherwise); **one rate-limit unit (10 a minute) taken before the body is parsed** (`429`); the estate rule (`403`, nothing read); at most **16 KiB** (`413`, unread); `LlsdGuard` (XML only, text length 1 KiB); a map with `overrides`, an array of **exactly four maps** (`400 { success: false, message }`
  with a fixed phrase otherwise); each map through `GltfOverride.FromLlsd` (a value of the wrong shape or a number that is not finite refuses the whole request; integers where reals are wanted are accepted; unknown keys are ignored) and `Normalise`; **all four or none**. Stored whether or not the region has a set (the POST can arrive before the `texturedetail` that makes the set). `200 { success: true }` also when nothing changed (nothing written, nobody told);
  an effective change sends a handshake to every agent; a store failure is `500` with memory unchanged. Logs carry the agent's id and exception types, never a body, a map or a capability URL.
- **Announced**: `PBRTerrainEnabled` and `PBRTerrainTransformsEnabled` (both `true`, together) are added to `SimulatorFeatures` only when the table is readable and `ModifyRegion` is registered.

### Archives

An archive written by this release has its own entry, `terrain-materials/<region name>.xml`, **only when the region has a set or an override**: LLSD XML `{ materials: [four uuids], overrides: [four maps] }` (`materials` empty for a region with overrides and no set), and carries the assets of the four materials, the textures inside them and the textures each override names. On load (not a merge) the **first** entry only (a warning names how many were
left out), at most 64 KiB, through `LlsdGuard`, is **checked whole** (four non-null ids, each stored, type 57 and passing the checker and, on a filtered load, named by the whitelist; overrides read strictly and finite). **The reader keeps at most 64 KiB and one byte of the first entry and none of a later one** (`TarArchiveReader.RetainLimit`: the rest is read and thrown away a chunk at a time, so a large entry is never held; a first entry that is longer than 64 KiB is a bad entry). **A bad entry does not fail the load**; the agent asset rule does not apply (the operator's archive). A valid entry replaces the set and the overrides together and the agents are told.
**A bad entry (corrupt, invalid, too large, or naming an unstored, unusable or not allowed material) is treated as no entry when the archive's settings replace the region's** (the owner's decision of 2026-11-21): the set and the overrides are cleared, one Info line says that the entry was bad and the set was cleared (by reason class, never the entry), and the agents are told the archive's legacy textures. When the settings are **not** replaced (a merge load, or an archive with no settings entry) a bad entry is logged and left out and the region keeps its set.
**An archive with no entry whose settings replace the region's clears the set and the overrides** (Info), because a leftover set would hide the legacy textures the settings put back; a merge load touches nothing. An older simulator ignores the entry.

### Limits

| Limit | Value | Where | Refused as |
| --- | --- | --- | --- |
| `ModifyRegion` POST body | 16 KiB (honest worst about 7 KiB) | `RestStreamHandler.MaxRequestBytes` | `413`, unread |
| POSTs per agent per minute | 10, one unit before parsing | `AgentRateLimiter` | `429` |
| GETs per agent per minute | 60 | `AgentRateLimiter` | `429` |
| `ModifyRegion` GET body | 1 KiB | `RestStreamHandler.MaxRequestBytes` | `413`, unread |
| `texturedetail` per agent per minute | 10, before anything is read | `AgentRateLimiter` | ignored, alert |
| entries of a `texturedetail` | 4 | `TerrainDetailMessage` | whole message refused |
| asset reads per message | at most 4, each distinct id once (the check of a held id and the classification share the read; a conflict stops the reads) | the probe | n/a |
| inventory reads per message | at most 1, from the shared 30 a minute | `GltfMaterialService.TryTakeInventoryRead` | rule 3 does not hold |
| overrides in a POST | exactly 4 maps | handler | `400` |
| numbers in an override | finite, clamped as for faces | `GltfOverride.Normalise` | `400` |
| the seed request | 32 KiB | `SeedCapModule` | `413` |
| a terrain archive entry | 64 KiB, and only 64 KiB and one byte of the first is read into memory | `TarArchiveReader.RetainLimit`, `TerrainMaterialArchive` | a bad entry: the set is cleared when the settings replace the region's, else left out |

No setting: these are constants. A metric is not added.

### Security

A hostile `POST` is bounded in bytes before the HTTP layer hands it over and in depth, nodes and text by `LlsdGuard`, strictly typed, finite, with the observer's invariants held by the writer, not by trusting the reader; a stranger and a child agent are refused before the body is parsed and one rate-limit unit is taken before any parsing. A hostile `texturedetail` is parsed without exceptions, at most four entries,
rate limited before any read, at most four asset reads and one inventory read (the inventory read none for ids the region already holds). A material id seen in another resident's object is not a right (rule 3 needs the caller's own item with copy). What the region shows is not secret: any viewer in view fetches it by id.

### Known limits of terrain PBR

- **Cool VL Viewer re-reads the overrides only when a handshake changed its terrain ids or heights** (**Documented**, `llviewerregion.cpp`, the `RegionInfo` handler: it calls `GET ModifyRegion` only `if (changed)`). Firestorm GETs on every handshake. So a **transform-only** POST is followed by a handshake with the same ids and heights, and a Cool VL Viewer in view may keep the old transforms; the extra handshake does not make a Cool VL Viewer that held `ModifyRegion` late fetch; and the `texturecommit`
  handshake of a material change can reach it before the POST. **This was left as recorded**: the candidate fix (a handshake with four null ids and the real heights after an effective POST, which Cool VL Viewer counts as a change and Firestorm ignores) leans on two viewers' internals and is built only if the owner's real-viewer check shows the limit ([viewer-validation.md](viewer-validation.md), "Brief 61").
- **A filtered archive load trusts the creator data the archive itself supplies.** The whitelist of a filtered load is checked against the creators the archive's own assets and objects name (the same trust model as the filtering of objects), so a filtered load is not a security boundary against a hostile archive: an operator who loads an archive they do not trust has already given it the region.
- **Classifying an id loads the whole asset** (see "What `texturedetail` does"): no metadata-only lookup exists in Chattel or WHIP. A real fix is a WHIP extension that answers an asset's type and size without its body; nothing here depends on it.
- **The map tile is made from the legacy textures** and misrepresents a region whose manager chose PBR (the owner's decision: for now).
- **Viewers from before PBR terrain** do not draw the terrain as designed on such a region.
- **No operator route, no per-parcel terrain, no paint map, no LSL** for the terrain; an operator moves a terrain with an archive.
- **What a viewer draws is the owner's check**; a region restart is covered by the store and service tests (the harness starts a region under a new id each time).

### Tests

`GltfOverrideLlsdTests` (framework: every hostile shape, the writer's invariants, the size bounds), `StoredTerrainMaterialsTests`, `TerrainMaterialsStoreTests` (MySQL), `HalcyonDatabaseToolTests.TerrainMaterials`, `TerrainMaterialServiceTests`, `MaterialAssetUseLandTests`, `TerrainDetailMessageTests`, `TextureDetailTests` (the real permissions module: the permission, the limit, the classification, the three outcomes, a failed read),
`TerrainHandshakeTests` (one set for every viewer, the extra handshake, the seed), `TerrainModifyRegionTests`, `ArchiveTerrainMaterialsTests`, `TarRetainLimitTests`, and the harness's `PbrTerrainTests`.
The bound on every capability's request body is `CapabilityBodyBoundGuardTests` (it reads the sources: a handler built from `RestStreamHandler`, `BinaryStreamHandler` or `RestHTTPHandler` with no `MaxRequestBytes`, an uploader with no bound and an unlisted handler class fail it) and `CapabilityBodyBoundHttpTests` (an endless body through the real listener).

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
input size and that no reason carries the input), `AssetStoreMaterialTests` (framework: a failing material refused from either origin and nothing stored, a passing one stored as Halcyon's rewrite under the same id from either origin and nothing but the checked values kept, types 58 and 59 refused, null
data refused), `BlankMaterialAssetSetTests` (framework: the shipped file, its id, the list, the set stored at start, a hostile material in a default set), `ArchiveMaterialTests` (region: the extension, a save's entries, a
load back, a hostile asset in an archive, a material in an object's contents, a face whose material is not stored), `NewFileAgentInventoryMaterialTests` (region: which type names) and `PbrMaterialDocumentTests` (viewer
harness: `NewFileAgentInventory` refuses the three names in either field, the control that a texture still uploads, a hostile material uploaded over UDP stores nothing, a good one is stored as Halcyon's rewrite, a new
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

Stage d: `PbrMaterialSettingsTests` (region: the defaults, the operator's values, the bounds), `MaterialAssetUseTests` (region, with lambdas for what the rule asks: each rule allows what it should and nothing else, the permissions of an agent item and the library's owner, the asset must be a
stored material and is read once for each distinct id in a request and again in the next, the inventory is not asked when an earlier rule holds, an item that arrives 500 ms after the request is accepted, one that never arrives is refused within about
two seconds, two entries that wait cost one wait, an id that is not stored costs no wait, the wait gate: refused at once when the gate says no, left when the item arrives, when the time runs out and when the wait is cut short by an exception), `MaterialAssetWiringTests` (region: the same rule on the real asset store, the agent's inventory over a stubbed storage and the library: an asset that is not stored,
is another type, or was stored before the check and fails it is refused, the inventory is read once for any number of ids and an agent's 31st request in a minute does not read it, `CachedUserInfo.AssetIdsOfItems` returns the usable material items' asset ids and not a no-transfer one or a texture, one stored without the check that passes it is applied, the blank material needs the store to have it, a no-modify and a no-transfer agent item and another resident's item are refused, a
library material item is allowed and a library texture is not, a storage failure is no), `GltfMaterialServiceTests` (region: one face and every face, the invariants and that each leaves the prim as it was, all faces or none, an override replaced whole, a material
removed with its override, nothing marked for a change that changes nothing, a changed material marked and sent and an override only marked, `PrimitiveBaseShape.GltfMaterialEntriesFit` against what the writer writes for every combination of parameters, a
client's `0x80` still changes nothing, the re-send to the asker only and only for a prim it was sent), `ModifyMaterialParamsTests` (region, with a permission lambda: the request's shapes, each entry on its own and one phrase for the answer that echoes nothing,
255 entries applied and 256 refused whole with `400`, the entry limit as a setting, the rate limit counted per entry (every request at least one, taken before the body is read, an empty array and a refused request included) with `429` and nothing applied, per agent, a body that is not an array or has a document type or is notation is `400`, a root agent only, the
same message for every reason an asset is refused, the wait for an arriving item through the capability, a hostile override refuses its entry whole, the capability is `POST` only with 3 MiB), `GltfMaterialPermissionTests` (region, the **real** permissions module: owner,
no-modify owner, stranger, friend with and without the edit right and from another owner, an attachment's wearer and someone else, a god and a lower level), `SimulatorFeaturesModuleTests` and `SimulatorFeaturesTests` (`PBRMaterialSwatchEnabled` announced, `GLTFEnabled`
and the terrain keys not), `RegionModuleCatalogTests` (the module is listed), `CapabilityCanaryTests` (`ModifyMaterialParams` in `capability-names.txt`), and `PbrMaterialTests` (viewer harness: LibreMetaverse's `ApplyMaterialAsync` and
`SetMaterialOverrideAsync`; a second viewer reads face 0's material in the object update's extra parameters; the override is stored with the object, read back from the object the region serialises when it is taken into inventory; a stranger's request on the owner's cube is refused and the stranger's viewer is sent the cube
as it is while a bystander is sent nothing; a copy-only material is refused from the inventory and accepted once it is in the cube's contents; a stranger naming the owner's material on the stranger's own cube is refused; the material is still on face 0 after the owner logs out and in).

Stage e: `GltfOverrideMessageServiceTests` (region, the animated mesh tests as the model: a change reaches a viewer that has the prim as one message of method 0x4175 naming the prim and the face; a viewer that has not been sent the prim is sent nothing; 2000
changes to one prim are one message with the last state; twenty prims changed fifty times are twenty messages; a 255-prim linkset reaches a viewer within 32 an interval, every prim once, in eight intervals; each viewer has its own budget and the operator's
number is the budget; first in first out and a prim that changes every interval does not starve the others; a prim that changes while it waits is sent once with its newest set; after thirty random intervals the viewer's last message for each prim is the
prim's state and the queue never passes the prims it was sent; a material change that changes no override sends no override message, a replaced or removed material that takes an override with it sends an empty `te`, removing the last override sends one empty
`te` and no more; the frame loop sends once the interval has passed and the scene's own loop runs it; a first send is outside a budget of two, is the whole set, and is nothing for a prim with none or whose override was removed; a deleted prim, one deleted in the
interval of its change and a child unlinked while it waits cost nothing and leave nothing; a leaving viewer's queue is dropped; the refusal's echo goes to the asker alone, empty for a prim with none, and to no one who was never sent the prim; every message obeys the
four limits, for sets the service accepts, for a stored hostile set past the reader and for a prim with fewer faces than the set names), the existing `AnimatedObjectServiceTests` unchanged against the shared queue, and `PbrOverrideTests` (viewer harness: the owner's override
on face 0 reaches a viewer in view as a packet of method 0x4175 with the cube's local id, face 0 and the colour, LibreMetaverse's `GLTFMaterialOverrideReceived` parses it, a viewer that logs in afterwards is sent it (and has it on the cube's face once the cube arrives, whichever came first on the wire), the owner who logs out
and in is sent it and has it on the cube's face, clearing it sends an empty `te` and a later arrival nothing, and 1000 changes by the owner's viewer, sent as four requests of 250 entries, cost a viewer no more messages than there are intervals in the time they took, ending with the last state).

Stage f: `GltfMaterialFunctionTests` (scripting: the functions and rules through the compiler, the VM, the shim and `LSLSystemAPI` against a region: the signatures and the constants in both tables, each rule and function at a normal value, at its range ends and beyond them, with `""` and
`NULL_KEY`, on one face and on `ALL_SIDES`, on a link, a face that does not exist, the material by the name of an item, by a key in the prim's contents, by a key the linkset holds through another prim's contents or a face, by the blank material, by `NULL_KEY`, by a key
nothing holds, by the name of a texture, by an item whose asset is not stored or not a valid material, with a notecard of the same name before it; what a new material clears and keeps; the gets, their defaults, `ALL_SIDES` and the key hidden when the owner lacks full permissions;
the delays; a rule that is too short or of the wrong type; the whole-or-nothing list; the message-size and material-count invariants for a script; and, with an observer, one message for 200 changes and none for a change that changes nothing), `GltfMaterialServiceTests`
(region: `ChangeOverride` and `SetMaterialKeepingTransforms`), `MaterialAssetUseTests` (region: `MayNameHeld` names the null id, the blank material and what the linkset holds, never the agent's inventory or the library, and never reads an asset nothing names), the Phlox
`FunctionTables` (the shim map, the signatures) and golden corpus (unchanged), and `LslSyntaxDocumentTests` and the harness's `LslSyntaxTests` (the new names are in the script editor's syntax file).

The review's fixes (brief 17): `LinkInventoryItemTypeTests` (region; deleted with the handler when brief 19 retired the UDP link: it tested a rule with no path left) and `PbrMaterialInventoryTests` in the harness (a raw `LinkInventoryItem` of type 57, 56, 7, 10 or 0
makes no item, and now neither does an item link: the message is dropped; links are made through the inventory service); `MaterialAssetUseTests` and `GltfMaterialServiceTests` (the wait gate, the inventory read once a request and 30 reads a minute, an id that is not stored costs no inventory read); `MaterialAssetWiringTests` (the forged link gives no right, `CachedUserInfo.AssetIdsOfItems`, the 31st request);
`AssetStoreMaterialTests`, `BlankMaterialAssetSetTests`, `ArchiveMaterialTests`, `MaterialCapsTests` and the harness's `PbrMaterialDocumentTests` (the store's rewrite on every path); `ModifyMaterialParamsTests` (every request costs at least one entry, before the body is read; the gate through the capability);
`GltfMaterialServiceTests` (the shape lock: a race test of 2000 iterations); `GltfMaterialFunctionTests` (one store read for each distinct key of a call); `GltfOverrideMessageServiceTests` (a worn attachment's first send, prims linked and unlinked).
