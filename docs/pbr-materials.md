# PBR (glTF) materials

Second Life added physically based materials in 2023 and 2024: a face of an object can name a **material asset**, a small glTF 2.0 document (base colour, normal, metallic-roughness and emissive
textures, their factors, alpha mode, double-sidedness, texture transforms), and can carry a per-face **override** of any of those values. Firestorm's OpenSim build draws them and offers the material
editor and the PBR tab of the build tool when the region offers the material capabilities ([ADR 0042](adr/0042-pbr-materials.md), handoff brief 17, built in stages).

This page is the feature's page: each stage adds its section. **Stage a (what a face stores) is built**: the sections below. The capabilities, the material documents, the override messages and the LSL
functions are the stages that follow, and nothing a resident can see exists yet. Every claim about a viewer carries a level: **Documented** (read in Firestorm `master`, the OpenSim build's source, with the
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
