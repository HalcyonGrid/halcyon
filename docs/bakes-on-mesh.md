# Bakes on Mesh

Halcyon serves Second Life's Bakes on Mesh (BoM) to the target viewers ([ADR 0022](adr/0022-viewer-support-target.md), handoff brief 15, session 1): a resident wearing a mesh body made for it, with a
Universal wearable, sees their skin, tattoo and alpha layers drawn on that body, and everyone else in the region sees the same. The viewers still bake on the client (ADR 0022 point 4: no server-side baking is
planned); BoM adds five baked textures to the six they always made.

This page is the protocol as read from the viewers' source, what Halcyon stores, and the rules it applies. Every claim about a viewer is labelled **Documented** (read in the viewer's source, with the file and
function) or **Recalled** (not read; nothing here rests on one for a behaviour). None is **Measured**. The viewer read is Firestorm's `master` (the OpenSim build's `#ifdef OPENSIM` paths, which are the `[Legacy Bake]`
ones), on 2026-11-20; `LibreMetaverse` 3.3.0 names the same slots (`AvatarTextureIndex`, `BakeType`).

## The slots

**Documented** (`llavatarappearancedefines.h`: `ETextureIndex`, `EBakedTextureIndex`). An avatar has 45 texture entries (`TEX_NUM_INDICES`). Eleven of them are baked, in the order of `EBakedTextureIndex`:

| Baked index | Name | Texture entry | Since |
| --- | --- | --- | --- |
| 0 | head | 8 | always |
| 1 | upper body | 9 | always |
| 2 | lower body | 10 | always |
| 3 | eyes | 11 | always |
| 4 | skirt | 19 | always |
| 5 | hair | 20 | always |
| 6 | left arm | 40 | BoM |
| 7 | left leg | 41 | BoM |
| 8 | aux 1 | 42 | BoM |
| 9 | aux 2 | 43 | BoM |
| 10 | aux 3 | 44 | BoM |

`AvatarAppearance.BAKE_INDICES` is the list of the eleven texture entries, `AvatarAppearance.IsBakeIndex` asks about one, and `AvatarAppearance.TEXTURE_COUNT` is 45 (it was 21).

## What a viewer does

**Documented** (`llviewerregion.cpp`, `LLViewerRegion::setSimulatorFeatures` and `bakesOnMeshEnabled`; `llvoavatar.cpp`, `LLVOAvatar::getNumBakes`; `llvoavatarself.cpp`, `LLVOAvatarSelf::sendAppearanceMessage` and
`checkBOMRebakeRequired`; `llagent.cpp`, `LLAgent::sendAgentSetAppearance` and `processAgentCachedTextureResponse`; `llagentwearables.cpp`, `LLAgentWearables::queryWearableCache`, `createWearable` and `setWearableOutfit`, which ignores a Universal wearable in a region without the key):

- A region that announces `BakesOnMeshEnabled: true` in `SimulatorFeatures` makes the viewer bake **eleven** slots and keep **45** texture entries. Without the key the viewer bakes six and keeps 29 (up to the
  head's universal tattoo), `LLVOAvatar::getNumBakes` and `LLViewerRegion::getRegionMaxBakes`. In the OpenSim build this is the only switch; Second Life's own regions are taken as BoM without asking.
- The viewer remembers whether the last region it was in had BoM and **rebakes everything once** when that changes (`checkBOMRebakeRequired`, the setting `CurrentlyUsingBakesOnMesh`). A grid that starts announcing
  the key will see every avatar bake once the next time its owner logs in.
- **`AgentCachedTexture`** (asked when the wearables are known): one `WearableData` block for each baked slot that has a hash (a slot with nothing worn, a skirt or Universal that is not worn, has none): the hash in
  `ID` and the **texture entry number** in `TextureIndex` (8 to 11, 19, 20, 40 to 44), as an unsigned byte. The viewer counts the answers (one request, one `AgentCachedTextureResponse`) and takes a block with a
  null `TextureID` as "bake it and upload it".
- **`UploadBakedTexture`** (a capability, the JPEG 2000 bake in the second step): no slot is named; the slot is only given by the entry the new asset id goes in.
- **`AgentSetAppearance`**: `WearableData` blocks again (a cache id and the entry number of each baked slot), and `ObjectData.TextureEntry`, the avatar's whole texture entry. `sendAppearanceMessage` blanks every entry
  that is not a baked slot to the default avatar texture (`c228d1cf-4b5d-4ba8-84f4-899a0796aa97`) before packing, so the entry carries the bake ids and nothing local. When some bake is not finished the viewer sends the
  texture entry **empty**, with a comment that says "the baked texture IDs on the server will be untouched"; a full one follows when the bakes are done.
- A mesh body's faces (and any attachment's) carry one of eleven fixed texture ids, `IMG_USE_BAKED_HEAD` and the rest (`indra_constants.cpp`), to say "draw this avatar's bake here"
  (`LLAvatarAppearanceDictionary::isBakedImageId`). They are in the object's texture entry like any texture id; the viewer never fetches them and the region stores them as it stores any id.
- A Universal wearable (wearable type 16, `WT_UNIVERSAL`) can be made and worn only in a region that announces the key. The viewer puts on what its **Current Outfit folder** names; the region's list of wearables
  (`AgentWearablesUpdate`) is used only when that folder is empty (`llagentwearablesfetch.cpp`, `LLInitialWearablesFetch::processContents`).

## What Halcyon does

- **`SimulatorFeatures` announces `BakesOnMeshEnabled: true`** (`SimulatorFeaturesModule`). There is no setting to turn it off: Halcyon does everything below always (see "Owner decisions"). **Lean towards Second Life**: its regions
  announce it too (**Documented**, the viewer takes `isInSecondLife()` as BoM), and Halcyon's way here is the same.
- **`AgentSetAppearance`** stores the texture entry as sent, all 45 entries of it, the cache ids of the slots named, the visual parameters and the serial (the COF version the others are told). An **empty texture entry
  keeps the bakes the avatar has** (before this change it replaced them with nothing: a viewer that is still baking blanked its own avatar for everyone until the next full message). A cache id is remembered only for
  a **baked** slot: a block that names another entry is ignored, as is an entry number past the last. (A block whose number is below 5 is read as the older viewers' baked index, as it always was.)
- **`AgentCachedTexture`** is answered with **one block for each slot asked about**, in the order asked: the texture the grid's cache holds for that hash, or the null id when it holds none or the slot is not a baked
  one. The cache is the core database's `cachedbakedtextures` (hash to texture id), shared by the grid; it is keyed by the hash and does not care which slot a hash was for.
- **`AvatarAppearance`** to every other avatar carries the stored texture entry whole, so the eleven bakes reach every observer, at a login (from the stored row) and at every change.
- **`UploadBakedTexture`** is unchanged and does not look at the slot: the JPEG 2000 is decoded, stored as an asset of the uploader and the id returned. An upload is used by being put in an entry of the next `AgentSetAppearance`.
- A **Universal wearable** in `AgentIsNowWearing` is accepted and not kept (see "Known limits").

## What is stored

**Nothing new.** The appearance's textures are one column, `avatarappearance.Texture` (and the same in `botappearance`), a binary texture entry as the viewers write it, which holds up to 45 faces and always did.
A row written before this change has the six bakes and the viewer's other faces; read now, the entries 40 to 44 are empty, which is how a viewer that has not baked them looks, and the next bake fills them. The
packed form (`AvatarAppearance.Pack`, used for the hand-over between regions) writes 45 textures instead of 21, and reads 21 as before. No table, no column, no upgrade script; the schema contract and the
byte-compatibility tests did not change. (`docs/compatibility.md` row 22 and `docs/upgrading.md` say so for operators.)

## Known limits

- **The Universal wearable is not stored with the appearance.** `avatarappearance` has a column pair for each wearable type up to Physics (15), none for Universal (16), and `AvatarWearable.MAX_WEARABLES` is 16. A
  viewer that wears a BoM body wears its Universal wearable from the Current Outfit folder, which the inventory service keeps, so a relog restores the look; what is lost is the fallback of a **new** viewer
  session with an **empty** Current Outfit folder, which is the only time the region's list is read. If the owner wants it kept, it is a core upgrade (two columns in two tables), the wearable list of `AgentWearablesUpdate`
  and the OGS1 hash table; nothing else depends on it.
- **No bake is checked.** A bake is any asset id; the region does not read what a baked texture looks like (it never did). A client can put any texture id in a baked slot of its own avatar.
- **The cache is per grid and trusts the hash.** A client can map a hash to a texture of its own choosing (it could before BoM). Only baked slots are accepted now; the hash is not proof of an outfit.
- **A cache miss is logged as a warning** by the region (`[GRID]: Unable to set_cached_baked_textures, User Server Reported an issue`), with the wrong verb: the user server answers "FALSE" for a lookup that found nothing.
  Cosmetic; left as it was.
- **No Linden Lab viewer** can use the grid (ADR 0022), so Bakes on Mesh is for Firestorm's OpenSim build and Cool VL Viewer (Kokua is Linden Lab's viewer underneath and does not bake an avatar on this grid, [viewer-support.md](viewer-support.md#kokua-as-read)); each also draws it only for a mesh body made for it.

## Tests

`BakesOnMeshTests` in the headless viewer harness (`tests/Halcyon.ViewerTests`): a client sets all eleven bakes in `AgentSetAppearance`, a second client receives them in `AvatarAppearance`, the row stores them, and a
relog of the first restores them for the second; a row stored with six bakes loads and the new slots are empty; the cached texture exchange answers every slot asked, remembers the eleven of a worn outfit and does not
remember a slot that is not baked; an empty texture entry leaves the bakes as they were; a bake uploaded through `UploadBakedTexture` is used in slot 40. `SimulatorFeaturesTests` and `SimulatorFeaturesModuleTests` pin
the key. `AvatarBakeSlotTests` in the framework tests hold the slot list, change detection over all 45 entries, the packed and hash-table forms, the hand-over to the next region (`AgentData`) and the old six-bake and 21-texture shapes. What a viewer draws is
the owner's check ([viewer-validation.md](viewer-validation.md), "Brief 15 session 1").

## Owner decisions

1. **No switch.** Halcyon announces `BakesOnMeshEnabled` always; there is no `[SimulatorFeatures]` setting to withhold it. A grid that wants it off has no way to say so. (Recommended: keep it so, as the feature has no cost
   for a viewer that does not use it. Adding a setting is a few lines and would make the region ignore entries 29 and up.)
2. **The Universal wearable is not stored** ("Known limits"). Recommended: leave it unless a grid reports an empty Current Outfit folder after a relog.
