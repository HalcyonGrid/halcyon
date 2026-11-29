# Environments (EEP)

Halcyon serves Second Life's extended environment protocol (EEP) to the target viewers ([ADR 0022](adr/0022-viewer-support-target.md), handoff brief 16): a region
and each of its parcels can have a sky, a water and a day cycle of their own, a viewer saves them as settings assets in its inventory, and everyone in the region
sees the change. The legacy Windlight capability (`EnvironmentSettings`) is retired (brief 19, [legacy-viewer-paths.md](legacy-viewer-paths.md)): every target viewer asks it only when a region offers no `ExtEnvironment`. A region's old Windlight row is still converted once.

This page is the protocol as read from the viewers' source, what Halcyon stores, and the rules it applies. Every claim about Second Life or a viewer is labelled
**Documented** (read in the viewer's source, with the file and function) or **Recalled** (not read; nothing here rests on one for a behaviour). None is Measured.
The viewers read are Firestorm 7.3.0 and 7.2.5; where a name is a function of the viewer's, it is given without code.

## The capabilities

| Capability | Method | What it does |
| --- | --- | --- |
| `ExtEnvironment` | `GET`, `PUT`, `DELETE` | Read, set and reset the environment of the region (no query) or of a parcel (`?parcelid={local id}`); `?trackno={0..4}` addresses one track |
| `UpdateSettingsAgentInventory` | `POST`, then the bytes to the uploader | Replace the settings asset of an item in the agent's inventory |
| `UpdateSettingsTaskInventory` | `POST`, then the bytes to the uploader | The same for an item in an object's contents |

**Documented** (`indra/newview/llviewerregion.cpp`, the capability list; `llenvironment.cpp`, `LLEnvironment::isExtendedEnvironmentEnabled` and `isInventoryEnabled`): the viewer
takes a region as EEP-capable when it offers `ExtEnvironment`, and as able to hold settings in inventory only when it offers **both** `UpdateSettingsAgentInventory` and
`UpdateSettingsTaskInventory`. Without `ExtEnvironment` it falls back to `EnvironmentSettings` (which Halcyon no longer offers), and, in Firestorm's OpenSim build, to the Windlight presets in the viewer.

### ExtEnvironment

**Documented** (`llenvironment.cpp`: `coroRequestEnvironment`, `coroUpdateEnvironment`, `coroResetEnvironment`, `EnvironmentInfo::extract`).

*Read:* `GET {cap}` for the region, `GET {cap}?parcelid=N` for the parcel with local id `N`. The answer is an LLSD map; the viewer reads only `environment`:

```
{ success: true,
  environment: {
    region_id: uuid,            parcel_id: int (-1 for the region),
    is_default: bool,           env_version: int,
    day_length: int (seconds),  day_offset: int (seconds),
    track_altitudes: [a, b, c], (the region's only)
    day_hash: int,              day_asset: uuid,   day_names: string or [string],
    day_cycle: { ...a day cycle settings map... } } }
```

The viewer ignores an answer whose `region_id` is not the region it is in (an absent or null one is taken), and it learns its region's id only from the `RegionHandshake`, which Halcyon sends when the agent's circuit opens. A viewer asks for the environment as soon as it has its capabilities, which on a fast link is **before** the circuit exists (**Documented**: `LLEnvironment::recordEnvironment`, and the first walk with a real Firestorm 7.2.5 showed it: its log said `Requested environmend region id: ... agent is on: 00000000-...` and it kept its built-in sky for a quarter of an hour), and it does not ask again until a `RegionInfo` arrives. So Halcyon sends a null `region_id` to an agent that has no presence in the region yet, and the region's id to every later request. With no `day_cycle` it treats a parcel as having no
environment of its own (the region's applies) and a region as **having none at all**: for a region it then keeps the viewer's built-in default only in Second Life, and
does nothing in the OpenSim build (`LLEnvironment::recordEnvironment`, Firestorm's `#ifdef`'d branch). So Halcyon **always** sends a region's day cycle inline.

*Set:* `PUT {cap}[?parcelid=N][&trackno=T]` with `{ environment: { day_length?, day_offset?, track_altitudes?, day_cycle | day_asset (+ day_name), flags } }`. `day_length` and `day_offset`
are sent only when above 0; `track_altitudes` only for the region and only when exactly three are given; `day_cycle` is a whole day cycle map the viewer built, `day_asset` the id of
an inventory item's settings asset (a sky, a water or a day cycle) with the item's name as `day_name`; `flags` carries the asset's no-modify and no-transfer bits. The answer is
`{ success: bool, environment: {...as in a read...} }`, or `{ success: false, message: string }`: the viewer shows `message` to the user, or the HTTP status text when there is none.
When `trackno` is given the viewer is replacing one track with the asset: 0 is the water track, 1 the ground-level sky track, 2 to 4 the three sky tracks that start at the
altitudes. **Recalled:** what Second Life's simulator does with a sky asset and no `trackno`; Halcyon makes it the whole sky (see the rules below).

*Reset:* `DELETE {cap}[?parcelid=N][&trackno=T]`; the answer is as for a set. A parcel's reset returns it to the region's environment; a region's reset returns it to the default day.

### How a viewer learns an environment changed

**Documented.** `llenvironment.cpp` (`LLEnvironment::initSingleton`): the viewer asks for the region's environment when it enters a region and again **whenever it receives a
`RegionInfo` message** (the comment there says "on updates"), and asks for a parcel's whenever its agent parcel changes. `llviewerparcelmgr.cpp` (`processParcelProperties`):
a `ParcelProperties` message carries a block `ParcelEnvironmentBlock` with `ParcelEnvironmentVersion` (an `S32`) and `RegionAllowEnvironmentOverride` (a `BOOL`); when the version
of the **agent's own parcel** differs from the one the viewer holds, it asks for that parcel's environment again. `INVALID_PARCEL_ENVIRONMENT_VERSION` is -2 and
`UNSET_PARCEL_ENVIRONMENT_VERSION` is -1 (`llparcel.h`). There is no event-queue message that carries an environment.

So Halcyon: after a **region** change it re-sends `RegionInfo` to every agent (the estate tools already do this for estate changes), and after a **parcel** change it sends
`ParcelProperties` with a new version to the agents on that parcel. Without the block a viewer reads the version as 0 and the override as allowed.

### Settings assets

**Documented** (`llsettingsvo.cpp`: `createInventoryItem`, `updateInventoryItem`, `onAssetDownloadComplete`; `llviewerinventory.cpp`: `create_inventory_settings`;
`llinventorysettings.h`; `llinventorytype.h`; `llinventorydefines.h`):

- Asset type `settings`, number **56**; inventory type `settings`, number **25**; the item's **flags** low byte (`II_FLAGS_SUBTYPE_MASK`, 0xff) holds the sub type: **0 sky, 1 water, 2 day cycle**.
- The asset is LLSD in **notation** (the viewer writes `LLSD_NOTATION` and reads any LLSD format). It is fetched through `ViewerAsset` with the query parameter `settings_id`
  (Aperture serves it: [aperture/api.md](aperture/api.md)).
- A new item is made with the UDP `CreateInventoryItem` message (asset type 56, inventory type 25, the sub type in `WearableType`) and a **null transaction id** when it is
  to hold the default (the editors' Save As and save-new send a **generated** one, then upload through the capability: Halcyon ignores the transaction id for a settings item and gives it the default either way); the viewer then expects the simulator to have given the item the default asset of that sub type ("Simulator should have given it the default for the type").
  A settings made in the viewer is uploaded through `UpdateSettingsAgentInventory`: `POST { item_id }` answers `{ uploader, state: "upload" }`, the bytes go to the uploader, which answers
  `{ state: "complete", new_asset, new_inventory_item }`. For an item in an object the same body also has `task_id`; **the viewer posts that one to the `UpdateSettingsAgentInventory` URL**
  (`updateInventoryItem`, the object overload), so Halcyon's agent capability accepts a `task_id` too.
- A sky has keys such as `sun_rotation`, `moon_rotation`, `sunlight_color`, `ambient`/`blue_horizon` (inside `legacy_haze`), `cloud_color`, `glow`, `gamma`, `star_brightness`, the
  texture ids `sun_id`, `moon_id`, `cloud_id`, `bloom_id`, `halo_id`, `rainbow_id`, and the atmosphere layers `rayleigh_config`, `mie_config` and `absorption_config`; a water has
  `water_fog_color`, `water_fog_density`, `underwater_fog_mod`, `blur_multiplier`, `fresnel_scale`, `fresnel_offset`, `normal_map`, `normal_scale`, `scale_above`, `scale_below`,
  `wave1_direction`, `wave2_direction` and `transparent_texture`; each has `type` (`"sky"`, `"water"`, `"daycycle"`) and a `name`. The viewer's own validator clamps numbers to a range and
  requires the keys marked required in `LLSettingsSky::validationList` and `LLSettingsWater::validationList` (`llsettingssky.cpp`, `llsettingswater.cpp`).
- A day cycle (`llsettingsdaycycle.cpp`: `validateDayCycleTrack`, `validateDayCycleFrames`) has `tracks`, an array of at most **5** tracks (0 water, 1 to 4 sky), each an array of at most
  **56** keyframes `{ key_keyframe: real 0..1, key_name: string }`, and `frames`, a map from a frame's name to a complete sky or water settings map. A keyframe may carry a `key_id` the validator lets through, but the viewer's day cycle reader (`llsettingsdaycycle.cpp`, `LLSettingsDay::initialize`) gives a keyframe a frame only through its `key_name`, so a key with only a `key_id` plays nothing (**Documented**); Halcyon refuses such a day cycle. It needs a water keyframe, a
  sky keyframe and a frame of each type. The day length is 14400 s (4 h) to 604800 s (7 d), the offset 0 to 86400 s (`MINIMUM_DAYLENGTH`, `MAXIMUM_DAYLENGTH`, `MAXIMUM_DAYOFFSET`).

### Permissions

**Documented** (`llenvironment.cpp`: `canAgentUpdateRegionEnvironment`, `canAgentUpdateParcelEnvironment`; `llviewerparcelmgr.cpp`: `isParcelOwnedByAgent`, `isParcelModifiableByAgent`;
`roles_constants.h`: `GP_LAND_ALLOW_ENVIRONMENT` is group power bit 46; `llregionflags.h`: `REGION_FLAGS_ALLOW_ENVIRONMENT_OVERRIDE`, bit 9):

- The **region**'s environment is changed by a god or an estate manager (the estate owner included).
- A **parcel**'s is changed by a god (always: `canAgentUpdateParcelEnvironment` returns true for a god before it looks at the flag), or, **while the region's override flag is on**, by anyone who is allowed to
  change the parcel: its owner, or a member of the owning group with the land-environment power. With the flag **off** the viewer offers it to nobody but a god.
- **An estate manager has no right on a parcel as such** (**Measured** in Second Life, 2026-11-27, on group-owned land, by an estate manager who was a plain member of the owning group with a role that lacks "Modify
  environment settings and day cycle"): with the estate's parcel switch off, About Land > Environment showed only the viewer's line "The estate manager does not allow changing parcel environments in this region"; with it
  on, the values were shown and **every control was disabled**, and an estate manager's script was refused (`-9`). So Halcyon has **no estate-manager clause for a parcel's environment** (below). A parcel owned by a
  resident rather than a group has **not been measured**; it follows the same rule.
- Everybody may **read** a region's or a parcel's environment: it is what they see.

### Which assets a set may name

A `PUT` that names `day_asset` (a sky, a water or a day cycle) makes the region read that settings asset by id. **Halcyon's rule** (Second Life's rule is **not verified**; nothing here claims it): the agent
who sends the request must have a right to the asset, which is one of

- an asset an **item in the agent's own inventory** names: a settings item (asset type 56, inventory type 25) the agent owns, that is **not** a no-transfer item the agent did not make (a no-transfer item
  given to the agent may be worn by them but is not shown to everyone in a region; the creator of it already holds its contents);
- one of the three **shipped defaults** (the library's Settings folder, fixed ids) or the first release's sky or day cycle (version 1, still shipped);
- the asset the **region's** environment already holds (`day_asset` of its row), or the target parcel's: anyone can read those from the capability already.

Anything else answers `400` with the message a missing asset gets, so the answer does not tell an agent whether an id exists. The inventory is looked up by asset id from the agent's own folders (the folders of
folder type 56 first, then the others); there is no storage query by asset, so a very large inventory costs a read of its folders for each such request (a request is a person's click, not a stream). A
storage failure is a refusal. An inline `day_cycle` is a document the viewer sent, not an asset id, and needs no item. The `flags` field of the request (the item's no-modify and
no-transfer bits) is **stored and echoed for the viewer's display only**: no decision reads it, so a client cannot claim an item is free by sending it. A region archive's environment is the operator's
and may name any settings asset in the asset store, as the archive's own assets are loaded.

## What Halcyon stores

Region database upgrade 2 ([database.md](database.md)) adds `region_environment` and `parcel_environment`; settings assets are ordinary assets of type 56 in the asset store, served by
Aperture. The legacy `regionenvironment` table is read once, to make a region's first EEP environment, and left as it was. Region database upgrade 3 adds `script_overrides` to both tables: what scripts set with
`llSetEnvironment`, layered on the day cycle ([llSetEnvironment](#llsetenvironment)).

## The estate's "Allow parcel environment"

The viewer's estate tools hold it as region flag bit 9, `REGION_FLAGS_ALLOW_ENVIRONMENT_OVERRIDE` (**Documented**: `llregionflags.h`; `llpanelenvironment.cpp`, `LLPanelEnvironmentInfo::refreshFromEstate`, which takes it from the flags
the viewer got in `RegionHandshake`, `RegionInfo` and the simulator stats, and from the estate info it was sent; `llestateinfomodel.cpp`, `LLEstateInfoModel::commitEstateInfoCaps` and `commitEstateInfoDataserver`, which send
the whole flags word back; LibreMetaverse names the bit `NullLayer`). Halcyon receives the checkbox both ways, on one logic: the flags of an `EstateOwnerMessage` `estatechangeinfo`, and the `override_environment` field of the `EstateChangeInfo` capability, which the viewer tries first ([estate-capabilities.md](estate-capabilities.md); Firestorm's `commitEstateInfoCapsCoro` sends it).

- Halcyon announces bit 9 in the region flags (`RegionHandshake`, `RegionInfo`, the simulator stats, `llGetRegionFlags`) and in the estate flags the estate tools read and echo back, **while the region allows parcel
  environments**, and the checkbox is the bit in the flags an estate manager's tools send. A change sends `RegionInfo` to every agent and re-sends every parcel's properties (they carry
  `RegionAllowEnvironmentOverride` too).
- **It is stored per region**, in the region's `region_environment` row (`allow_parcel_override`, true until someone clears it; a region with no row yet gets one with no day cycle of its own, so the version does not
  rise, and that row does **not** stop the one-time conversion of the region's legacy Windlight row at the next start: only a row that holds a day cycle or has been changed does). Viewers show the checkbox as an estate setting; in Halcyon each region of an estate has its own, set from whichever region the manager is standing in. No schema change.
- **While it is off** (the reviewer's recommendation, adopted as the owner's decision): a parcel's environment is **refused for everybody but a god** (an estate manager included, as the viewer's own rule has it, and an owner too) and **hidden**: a
  read of a parcel answers as if it had none of its own (no day cycle, the unset version) and its `ParcelProperties` carries the unset version, so a viewer shows the region's. The parcel's row is kept; switching the
  switch back on shows it again. The region's own environment is the estate manager's whatever the switch says.
- An older viewer that rebuilds the flags word from the bits it knows would clear the bit with any other estate change; the viewers read here send back what they were given.

## Halcyon's rules

- **Everything a viewer sends is checked before it is stored.** A settings asset or an inline day cycle is parsed from LLSD notation or XML (binary is refused) after its size
  (at most 512 KiB) and its nesting depth (at most 16) are measured on the bytes, before any parser runs; it must be a sky, a water or a day cycle with the required keys of the right
  types; numbers outside the viewer's ranges are clamped as the viewer clamps them, and a number that is not finite refuses the whole document; a day cycle is limited to the 5 and 56
  above and 300 frames; what is stored is Halcyon's own serialisation of the checked document, never the bytes the viewer sent.
- **A sky asset applied with no track becomes the whole sky and a water becomes the water track** (Halcyon's rule, the owner's decision: the viewers' panels always send a track for a sky or a water, so a request with none
  is only a day cycle's; **Recalled** for Second Life, not measured): the ground-level sky track takes the sky, the three above it are emptied, and the frames nothing uses any more go. A day cycle needs keys on its
  **water track (0) and its ground-level sky track (1)**, as the viewer's `LLEnvironment::recordEnvironment` requires; a day with an empty one is refused.
- **A parcel with no day cycle of its own starts from the region's day**, not the default one: a parcel owner who sets only one sky track keeps the region's water and its other tracks.
- **Size.** A settings document is at most **512 KiB** (a default sky frame is about 1 KB; a hand-made day cycle of a few hundred frames fits). The limit is measured on the bytes sent and again on the document as it
  would be stored, so an asset applied to a day that is already big, which makes a combined day over the limit, is refused (`400`) **before** anything is written. A request body bigger than 1 MiB (an LLSD XML
  request carries up to twice the notation size) is refused with `413` before it is read to the end, and so is an upload of more than 512 KiB to a settings uploader (opt-in `MaxRequestBytes` on the HTTP handlers; the
  rest of the framework's handlers are not bounded by it).
  **Values.** A parsed document is also held to **152000 values** (`LlsdGuard.MaxNodes`: every map, array and scalar), sized from measurement: the shipped sky frame is 107 values and the water 26; the largest sky a viewer can make
  is the shipped one with each of its three atmosphere configurations at the 8 layers allowed (a layer is a map of five numbers, six with anisotropy): 107 - 28 + 49 + 49 + 57 = **234**, rounded up to 250 for a few extra keys.
  300 frames x 250 = 75000, plus 1000 for a day's tracks (5 x 56 keys x 3 values = 840, and the maps round them), is 76000; twice that is the limit, so the largest realistic day fits with 100% to spare. The byte limit (512 KiB)
  still bounds what is read first (300 default-sized frames are about 470 KB; 300 of the largest are over it, so bytes are the binding limit for real documents); the value limit bounds the tree a terse document
  (two bytes a value in notation) could build from those bytes.
- **Text.** A name is cut on a text-element boundary (never inside a surrogate pair or between a letter and its accents) and loses control characters, the bidirectional embedding, override and isolate characters
  (U+202A to U+202E, U+2066 to U+2069), the direction marks (U+200E, U+200F, U+061C) and the zero-width characters (U+200B to U+200D, U+2060, U+FEFF; a zero-width joiner inside an emoji sequence goes too, so the name shows its parts);
  a frame name with any of them is refused. A keyframe with only a `key_id` is refused (see the day cycle above).
- **Uploaders.** An agent has at most **32** outstanding one-shot uploader URLs (a new one past that takes down the oldest), each lives **ten minutes**, and all of an agent's go when its capabilities do (see `OneShotUploaders`). The settings uploader refuses a body larger than the settings size limit with 413.
- A refusal is `403` (not allowed; the body says nothing about any other parcel) or `400` (not valid), with `{ success: false, message }`. Capability URLs are secrets and are never logged.
- The defaults are Halcyon's own: a clear daytime sky, a calm water and a 24-hour day cycle, written from the structure above and shipped as library assets with fixed ids
  (`bin/assets/EnvironmentPresetsAssetSet` for the sky and the day cycle, version 2, and `bin/assets/EnvironmentAssetSet` for the water); they are generated by code and a test fails when the files differ from it.
  The first release's sky and day cycle (version 1, in `EnvironmentAssetSet`) keep their asset ids, because items and stored environments name them and an asset store never replaces an asset; their cloud texture was
  a picture of one cloud, not a noise. Version 1 was never in a release, so its files were brought in line with version 2: they name the same five texture ids (below). A grid that stored the old copy keeps it.
- **The cloud texture is a seamless noise.** **Documented** (`cloudsF.glsl`; `LLVOSky::setCloudNoiseTextures`): the viewer's cloud shader reads the **red channel** of `cloud_id` as a height field around one half,
  wraps it (the address mode is repeat) and scrolls it along the sky. It takes **two samples of the one texture**: one over the cloud dome at about one tile across it at the default `cloud_scale`, and a second at **sixteen
  times that frequency**, so about fifteen tiles across the dome; it adds the two (each minus a half), multiplies the sum by ten (by `cloud_pos_density1` z, and by `cloud_pos_density2` z for the second sample's weight), and
  smooths the result, so a cloud is where the sum is above the middle and goes from clear to solid over a tenth of the sum. The consequences for the texture: it has to tile; whatever it holds at its largest scales is
  **repeated fifteen times over the sky** by the second sample, so a strong large feature or one dominant size of feature shows as the same blobs again and again; and its contrast sets how gradual the edges are
  (a wide spread is a hard edge between solid and clear). Halcyon's own is drawn by code (`SkyTextures.CloudNoise`: 512 by 512, no random generator, no input file): **seven octaves of periodic gradient noise** with 2, 4, 8,
  16, 32, 64 and 128 cells across the tile (the lowest has a wavelength of half the tile), weighted 0.4, 0.6, 0.85, 1, 0.65, 0.3 and 0.12 (the largest features faint, the weight at the middle scales), each octave's lookup moved by two
  periodic fields of the octave below (domain warping, 0.5 cell) so that no lattice row lines up, a well mixed integer hash (the first generator's weak one left a cross of bright spots recurring across the tile),
  the tails eased in, and a **standard deviation of 0.10** around one half (the first generator's was 0.17), so about a quarter of the sky is in the gradual part of the shader's ramp instead of a seventh.
  The first generator's images were 256 by 256, five octaves of value noise of 8 to 128 cells. The repeat, measured as the root mean square of the autocorrelation at shifts of a half, a quarter and an eighth of the tile, is 0.060, 0.062 and 0.055 now
  against 0.194, 0.123 and 0.094 (`SkyTexturesTests` holds a copy of the first generator as the yardstick and fails if the repeat comes back). The red, green and blue channels are the same (grey; the shader reads
  only the first) and the alpha is opaque. It is stored under its own id, `ac0087d7-7494-56c7-87c9-fa57a060731d`, which every sky names. It is **not** stored under the id a viewer's built-in sky, a converted legacy
  sky and a sky saved from Second Life name (below). The previous noise, `b49c653b-99f8-530a-8980-788734103cea`, is no longer shipped (see [upgrading.md](upgrading.md)).
- **The moon, the halo, the rainbow and the star bloom.** **Documented** (`moonF.glsl`; `skyF.glsl`, `halo22` and `rainbow`; `LLDrawPoolWLSky::renderStarsDeferred`): a sky names a moon, a halo and a rainbow by `moon_id`, `halo_id` and `rainbow_id`, and the star program draws the `bloom_id` texture for every star. The moon shader discards a pixel of alpha 2/255 or less and blends the rest by its alpha, so the moon is a picture on a clear background. The halo is read down one column at the sine of the angle to the sun (a ring at 22 degrees is at 0.375 of the height, the top being 1), the rainbow down its height with the bow between 0.175 (red, the outer edge) and 0.25 (violet) and black below, and the bloom is added to the sky by its alpha. The halo, the rainbow and the bloom are drawn by `SkyTextures` from nothing but the pixel's position (the tests `SkyTexturesTests` check the geometry the shaders read, the shipped files and a hash of each), and the moon is one 512 by 512 image of two discs, the Moon's near side large and its far side small, projected by `SkyTextures.TwoMoons` from the NASA Scientific Visualization Studio's public-domain CGI Moon Kit colour map. The map, its terms, its credit and how the image is made again are in [asset-provenance.md](asset-provenance.md); the halo, rainbow and bloom are in `EnvironmentPresetsAssetSet`, the moon in `TexturesAssetSet`, each under Halcyon's own id ([the ids](#the-texture-ids-a-sky-names)).
- **The viewers' five sky presets.** **Documented** (`llviewermenu.cpp`, the World, Environment menu; `llenvironment.cpp`, `LLEnvironment::KNOWN_SKY_*`; `llenvironment.cpp`, `onSetEnvAssetLoaded`): Sunrise, Midday,
  Midday (Legacy), Sunset and Midnight each load a **settings asset by an id the viewer has built in**, through the `ViewerAsset` capability (`settings_id`), and say "Could not load the settings for ... from the
  database" when the grid has nothing under it. They are not read from the region and not from the library. Halcyon stores five skies of its own under those ids (`DefaultEnvironments.Presets`, in
  `EnvironmentPresetsAssetSet`): the hours of the default day, and a brighter legacy noon. A set is stored once, by its name in `AssetSets.xml`, so these are a set of their own.

### Why the clouds are as they are

The cloud values of every sky Halcyon makes were measured in Second Life (the numbers read in its sky editor, on the keyframes of one of its day cycles; the values are facts, nothing was copied) and are the ones in `DefaultEnvironments`:
`cloud_scale` 0.4199, `cloud_shadow` (the coverage) 0.2699, `cloud_variance` 0, `cloud_pos_density1` (1, 0.526, 1) and `cloud_pos_density2` (1, 0.526, **0.12**). Apart from the last they are the viewer's own code defaults
(`llsettingssky.cpp`). The last is the one that matters: `cloud_pos_density2` z, the sky editor's **Detail D**, is the weight of the shader's second read, the cloud texture at **sixteen times the frequency** (about fifteen tiles
across the dome), so it is where any repeat of the texture shows. The viewer's code default is 1 (the fine layer as strong as the coarse one) and the measured value is **0.12**: the fine layer is a tenth of the sum, and the repeat is
not seen. Halcyon's skies carried 1 until brief 103. The night keyframe's `cloud_pos_density1` z (Density D) is 0.88 as measured and every other hour's is 1.

**The scroll is (0.2, 0.01)**, the viewer's own default, in every sky. The cycle that was measured reads (0, 0), but the owner sees Second Life's lower clouds constantly reform, and the viewer explains it: it scrolls only
the `cloud_pos_density1` layer (`llsettingsvo.cpp`: the scroll delta is added to that layer's x and y) and keeps the detail layer (`cloud_pos_density2`) fixed, so a non-zero scroll slides the large layer through the fixed
detail layer, and with the detail at 0.12 that is the whole motion of the clouds. `DefaultEnvironments.CloudScrollRate` is the one constant to change to choose another. A
script or an edited sky may set any scroll (`SKY_CLOUDS`, -50 to 50), and the version 1 and 2 default sky and day cycles, the five presets and every frame of a day cycle carry the same values (`DefaultEnvironmentsTests`
holds them in one table). At night the moon's brightness is 0.5 and the star brightness 500, as measured; the other hours' moon and star values are unchanged (a moon below the horizon in daylight is invisible).

### The texture ids a sky names

Every sky Halcyon ships (the default sky and day cycle, version 1 and 2, the five presets) names **Halcyon's own ids for all five textures**, and Halcyon serves **nothing** under an id a viewer has built in. The same holds for the water's one texture of its own, the normal map (below the table).

| Key | Id | What it is | Where it is stored |
| --- | --- | --- | --- |
| `bloom_id` | `22b8a443-20a6-52e1-9c6e-3b6ee897e5eb` | the star bloom, a soft white glow drawn by `SkyTextures.Bloom` | `EnvironmentPresetsAssetSet/bloom.j2c` |
| `halo_id` | `6b75aad1-9104-5419-9b0e-5dfb90faa342` | a faint ring at 22 degrees around the sun, `SkyTextures.Halo` | `EnvironmentPresetsAssetSet/halo.j2c` |
| `rainbow_id` | `fe784f4a-c6c3-57bf-933c-d5668547eb84` | a thin spectrum arc opposite the sun, `SkyTextures.Rainbow` | `EnvironmentPresetsAssetSet/rainbow.j2c` |
| `cloud_id` | `ac0087d7-7494-56c7-87c9-fa57a060731d` | the seamless cloud noise, `SkyTextures.CloudNoise`, 512 by 512 | `EnvironmentPresetsAssetSet/cloud-noise.j2c` |
| `moon_id` | `ec4b9f0b-d008-45c6-96a4-01dd947ac621` | the two-disc moon image, `SkyTextures.TwoMoons` | `TexturesAssetSet/moon.jp2` |
| `sun_id` | the null id | no sun texture exists; the sky leaves the id null | none |

**The water.** The default water (version 1 and 2 alike, and the water frame of both day cycles) names Halcyon's own normal map in `normal_map`: `60c1bc21-3363-5e73-a52b-06e527c48a78`, stored in `EnvironmentPresetsAssetSet/water-normal.j2c` and drawn by `WaterTextures.NormalMap`. It is a tangent-space normal map of 256 by 256 pixels (three components, red green blue, the normal's x, y and z each from 0..255 to -1..1; no alpha), of soft overlapping waves: four octaves of periodic value noise with 4, 8, 16 and 32 cells across the picture (wavelengths of about 64, 32, 16 and 8 pixels) and weights that halve, so the long swell dominates and the ripples ride on it, interpolated with the quintic curve so the slope is smooth, differenced across the wrap and scaled so that the typical lean is 0.15 rise over run (about 8.5 degrees): calm, and since every octave wraps the picture **tiles without a seam** as the viewer repeats and scrolls it. `transparent_texture` stays `5748decc-f629-461c-9a36-a35a221fe21f`, the blank texture, which is LSL's documented `TEXTURE_BLANK` constant and is served on purpose. The id a viewer has built in for its default water normal map is no longer stored or named: a viewer that shows its own default water, or a water converted from a Second Life file, asks for its own id and gets a `404`; **that is expected, not an error**, and its normal-map slot is missing (what the viewer shows then is the viewer's choice), and a legacy Windlight row that names the viewer's id converts to Halcyon's own (any other id the row names is kept). `WATER_TEXTURE_DEFAULTS` of `llGetEnvironment` answers 1 for Halcyon's own normal map.

The new three are version 5 UUIDs of a name inside Halcyon's namespace (`DefaultEnvironments`), the same scheme as the cloud noise. `halo_id` and `rainbow_id` used to be left out of a sky, and a viewer then fell back to the ids it has built in; they are named now, and `SKY_TEXTURE_DEFAULTS` of `llGetEnvironment` answers 1 for Halcyon's own halo and rainbow.

**Why none is a viewer's id.** A viewer has the ids of its default sky textures built in, and its texture cache is one directory keyed by the id alone, shared by every grid it visits. A picture served under such an id sits in a resident's cache and is drawn in another grid's default sky, and the ids are not Halcyon's to use. The consequence is a `404`: **a viewer that shows its own built-in default sky, a sky it converts from a legacy file or a sky saved from Second Life asks for its own ids and gets nothing**, so those slots show its missing-texture placeholder or nothing. That is expected and not an error; the fix, when a grid wants one of those skies to show Halcyon's textures, is to give the sky Halcyon's ids. `ViewerBuiltInTextureIdsTests` lists the viewer's seven ids (the six of the sky and the water's) once and fails if an asset set entry, a settings asset, a library file or an asset file name holds one. (The viewer's five *settings* ids for its World, Environment presets are different: they name a sky asset, which Halcyon stores under them, and the textures inside name Halcyon's ids.) What an operator who stored the old entries must delete is in [the upgrade item](upgrading.md#the-sky-names-halcyons-own-five-textures-and-nothing-is-stored-under-an-id-a-viewer-has-built-in-handoff-brief-100) and [the one for the water](upgrading.md#the-water-normal-map-is-halcyons-own-and-nothing-is-stored-under-the-id-a-viewer-has-built-in-for-its-water-handoff-brief-100-item-6).

## The legacy capability is retired

`EnvironmentSettings` is no longer offered (handoff brief 19, [legacy-viewer-paths.md](legacy-viewer-paths.md) item 4): Firestorm's OpenSim build, Cool VL Viewer and Kokua ask for it only when the region has no `ExtEnvironment`, which Halcyon always has. The GET (a lossy reverse of the conversion below, from the region's extended day) and the POST (a Windlight save converted into the extended day) are gone, with the reverse conversion. **Kept on purpose:** the one-time conversion of a region's legacy Windlight row to an extended environment at its first start (`WindlightConverter.Convert`, region database upgrade 2) and the old `regionenvironment` row it reads, untouched, so that a restored old backup still converts. The setting `[Environment] Enabled` has nothing left to switch and is ignored (whatever its value: the extended environment is always on; a configuration that still sets it starts with one warning).

## Region archives

A region archive (OAR) written by this release has the region's environment in its own entry, `environment/<region>.xml`: LLSD XML `{ environment: ... }`, the shape the capability answers with (day cycle inline, day
length, offset, altitudes, flags). A load applies it as a viewer's request is applied (checked whole; **a bad entry is logged and left out, and does not fail the load**; a leading UTF-8 byte order mark is not part of the document;
**only the first** of several `environment/` entries is applied and a warning names how many were left out, so the agents are told once); an entry that says `is_default` (the region had no day cycle of its own) is **not stored as an explicit
row**: a region that has a day of its own is reset to the default, only the numbers the entry carries that differ from the region's are applied, and a region that is already as the entry says stores nothing and tells nobody; an archive made by an earlier build has no such entry and loads
as it always did, leaving the region's environment as it was; a merge load does not touch it. The estate's parcel-environment switch is not in an archive (it is an estate setting). **Parcels are not in an archive at all**
(it holds no land data), so their environments are not either. A settings asset in an object's contents has an archive file extension now (`_settings.llsd`), so an archive of an object that holds one saves whole.
An older simulator reading a new archive ignores the entry.

## A region's land from a file

An archive carries no parcels (the loader neither reads nor writes land data), so a test grid that needs parcels, parcel environments or the switch "parcels may override" seeds them from a JSON file named by
`[Startup] seed_land` ([configuration.md](configuration.md)), applied once after `seed_oar` by `RegionLandSeeder` in the simulator executable. It uses the region's own land module and two **trusted** imports on
`IExtEnvironment`, beside `ImportRegionEnvironment`: `ImportParcelEnvironment` (a parcel's environment, applied through the store's trusted path and stored as a viewer's is: source 1) and `ImportScriptOverrides`
(the layer scripts put on an environment, on every track, without the owner, permission and throttle checks of a script). **Nothing a viewer, a script or an admin route can reach calls them**; a test holds that. A parcel
with no environment of its own has no day to layer an override on (an override-only parcel cannot exist), so the file refuses one.

```
{ "version": 1,
  "allowParcelEnvironment": true,                       optional: the switch
  "regionScriptOverrides": [ { "rule": "WATER_FOG", "args": [[0.9, 0.1, 0.1], 3.0, 1.0] } ],   optional
  "parcels": [ { "id": "UUID", "name": "...", "description": "...", "ownerId": "UUID", "groupOwned": false,
                 "cells": [[x0, y0, x1, y1], ...],       rectangles of the 64 by 64 cells (4 m), ends included, row 0 at the south
                 "environment": "<llsd>...</llsd>",      optional: an archive's environment entry as text
                 "scriptOverrides": [ ... ] } ] }        optional, only with an environment
```

`rule` is the name of a constant of `EnvironmentRule`; `args` are the arguments `llSetEnvironment` takes, in order (a vector is three numbers, a rotation four). Every cell must be in exactly one parcel.

## Parcels that go

A parcel's environment is keyed by the parcel's global id and goes with the parcel: removing a parcel (a join) and resetting the region's land announce it, and the row and the in-memory entry are deleted. **A parcel made by
subdividing has a new global id and starts with no environment of its own** (the region's applies); the parcel it was cut from keeps its own.

## The library and a new item through AIS

The three defaults are the library's **Settings** folder (`bin/inventory/SettingsLibrary`; folder type 56, three items of asset type 56 and inventory type 25 with the sub type in the flags), with the fixed ids of the
assets. A viewer fetches the library again once (the root's version changed with its new folder). A settings item is also created through **AISv3** (`POST /category/{id}` with an `items` array whose entry has
type 56, inventory type 25 and the sub type in its flags): it is given the default asset of its kind, whatever asset the request names, as the UDP `CreateInventoryItem` gives it; any other kind of item is still refused
(the target viewers create those over UDP; Firestorm's own comment says its AIS creation of notecards is not enabled).

## LSL

**`llGetEnvironment(vector position, list rules)`** is done (**Documented**: the Second Life LSL wiki's `llGetEnvironment`, read 2026-11-20; the check request `environment` asks Second Life for the shape of every rule's
answer). `<-1,-1,z>` is the region's environment, any other x and y the parcel there (its own where the region allows parcel environments, else the region's), `z` picks the sky track (1 on the ground, 2 to 4 from the
altitudes up; an empty track gives way to the one below). It lists, for each rule in order, the values the wiki gives: `SKY_AMBIENT`, `SKY_TEXTURE_DEFAULTS`, `SKY_CLOUDS`, `SKY_DOME`, `SKY_GAMMA`, `SKY_GLOW`, `SKY_LIGHT`,
`SKY_MOON`, `SKY_PLANET`, `SKY_REFRACTION`, `SKY_STAR_BRIGHTNESS`, `SKY_SUN`, `SKY_TRACKS`, `SKY_REFLECTION_PROBE_AMBIANCE`, `WATER_BLUR_MULTIPLIER`, `WATER_FOG`, `WATER_FRESNEL`, `WATER_TEXTURE_DEFAULTS`,
`WATER_NORMAL_SCALE`, `WATER_REFRACTION`, `WATER_WAVE_DIRECTION` and `ENVIRONMENT_DAYINFO`, with the wiki's numbers. The frame is the interpolation of the track's two keys either side of the moment (numbers and
vectors linearly, rotations by normalised linear interpolation); the moment is the clock plus the day offset, in a day of the day length (**Recalled**, as is which track an altitude picks). **Approximated**
(the viewers compute them from the atmosphere model or fixed constants, not from the settings): `SKY_LIGHT`'s fade colour and total ambient (the sun's colour and the ambient), the sun's and the moon's own ambient and
diffuse colours (the ambient; the sun's colour, the moon's brightness), `SKY_DOME`'s offset and radius (**what the sky stores when it has them, which is what `llSetEnvironment` set** (`dome_offset` 0 to 1 and `dome_radius` 1000 to 2000, so a set reads back); **otherwise the fixed 0.96 and 15000**, which is
outside the range a script can set), and a glow's size and focus (its first and third numbers). An unknown rule (a rule only
`llSetEnvironment` takes) is an error on the debug channel and an empty list; a position with no parcel is an empty list. A failure on the region side (the region going away, a land lookup that throws) is an empty list and a debug line with the exception's type only, never a script fault. No script permission and no delay.

### llSetEnvironment

**`integer llSetEnvironment(vector position, list params)`** (function table 548; the owner's general approval of 2026-11-20 to add Second Life's LSL functions that Halcyon can cleanly support). Levels: **Documented**
is the Second Life LSL wiki's `llSetEnvironment` and `llGetEnvironment` pages (read 2026-11-21) and the viewer's keyword file (names, numbers, sleep and energy only); **Recalled** is not read; **Halcyon's choice**
is a rule the wiki leaves open and Halcyon took the plain reading of. **None is Measured**: the check request `16-llsetenvironment` (suite `environment-set`, about 190 cases) asks Second Life for every row that is not
Documented, and is written and waiting for the owner's visit. No text of the wiki is copied here.

**What it does to the environment: a layer, not an edit.** A script's changes are kept as a small document of **overrides**, the sky and water keys scripts set, **layered on the day cycle when it is shown**; they never
rewrite the day cycle the row holds (a person's work, checked and up to 512 KiB). Why a layer: the empty list must be able to take every earlier change off again ("passing an empty list removes any modifications
from previous calls": **Documented**), which an edit of the keyframes could not without keeping the old day beside the new; a layer holds a few kilobytes of keys and numbers whatever the day is; and everything that
reads the environment (a viewer's `ExtEnvironment` read, `llGetEnvironment`) takes the one layered day, so a script and a viewer always see the same environment. A frame of a track that has an
override plays it **at every keyframe** (the overridden keys are held at the script's value all day; the rest of the frame follows the day cycle); a frame that several tracks share is copied for the track that has
the override and the others keep it.

- **Slots.** `<-1,-1,z>` is the region and any other x and y is the parcel there (**Documented**). `z` below zero is the **all tracks** slot; from zero up it is the sky track at that altitude (1 on the ground, 2 to 4 from
  the region's three altitudes up: **Recalled**, as for `llGetEnvironment`). A track's own override beats the all-tracks one (**Documented**). **Water rules are the water's** whatever the altitude
  (**Halcyon's choice**: the wiki gives the water no track). Calls **accumulate**, key by key (**Halcyon's choice**, the plain reading of "previous calls"); the same key is replaced. An empty list removes the
  overrides of the slot the position names: **`z` below zero removes every override of the scope, the water's too; an altitude removes that track's only** (**Halcyon's choice**, asked).
- **Where they are stored.** The column `script_overrides` of `region_environment` and of `parcel_environment` (region database upgrade 3: LLSD notation, NULL for none), written by `EnvironmentState` through the path
  every change takes: checked, stored, only then visible, the **version raised**, so a viewer that is told asks again. They survive a region restart. They are read back through the same checks (a row edited by hand
  that is not what a change writes is read as having none). A change that leaves the overrides as they were stores nothing, raises no version and tells nobody. Stored overrides are bounded by what a change can
  write: five slots of the 36 sky keys and the water's 12, a few kilobytes (a test builds the largest and holds it under 20 KiB; the day cycle's own limit is 512 KiB).
- **The database write is not under the readers' lock.** `EnvironmentState` has two locks: one for what is published (readers: the frame loop's `ParcelVersion`, `llGetEnvironment`, the capability's read, held for a few lookups and
  never across a database write, a parse or a hash) and one that serialises the changes (a script's, a viewer's, a reset, a load). A change reads the state it starts from, **prepares the new row and its
  entry (the parse and check of the day, the layering, the serialising and the hash) and writes the store, all with no reader waiting**, and only then publishes under the readers' lock, **with a check that what it was
  made from is still what is published** (loading the state again from the database, which a running region does not do, is the one thing that replaces it): if not, the change is refused with a 409 and nothing is
  shown. A slow database therefore slows the scripts and people that change the environment, one at a time, and no reader. The day a scope shows, its layered day and its hash are made when it changes and handed out as they are by
  every read. A change is still visible only after it is stored, and changes still take a version each (a script's set racing a person's edit loses neither, and the person's edit, if it is the later, clears the layer).
- **A person's change removes them** (**Halcyon's choice**): a viewer's set or reset of that scope through the capability, and a legacy viewer's save, replace what a script layered (the layered day is what the person
  saw and edited, so saving it must not leave a second copy of those values underneath). The estate's parcel switch keeps them. An environment a viewer sets **locally** overrides any a script set (**Documented**:
  the wiki's caveat), which is the viewer's own business.
- **Archives hold the day, not the layer.** `ExportRegionEnvironment` writes the day cycle the region keeps; a load applies it as a viewer's change (which removes the region's overrides). **A load removes the region's script overrides in every case**: an entry with a day cycle of its own, one that says "default" with numbers,
  and one that says "default" with none, on a region that kept the default day with only a script's layer on it as on any other. Parcels are not in an archive at all, so **a load leaves every parcel's environment and every parcel's overrides as they were**.
- **A parcel needs an environment of its own first** (**Documented**: "a parcel's environment must have been set at least once before it can be changed with this function"; `ENV_NO_ENVIRONMENT`). A parcel with none, a
  position with no parcel and a region that has gone away answer `ENV_NO_ENVIRONMENT`. A region always has one (the default day). What exactly Second Life answers -3 for is asked.

**The rules a script may set** (**Documented**, the wiki's table; the keys are the settings keys a viewer reads, and the rule's values are laid out as the wiki gives them). Everything else is `ENV_INVALID_RULE`:

| Rule | Values | Range the wiki gives (refused outside) | Stored as |
| --- | --- | --- | --- |
| `SKY_AMBIENT` | vector | none (clamped to 0 to 3 as a settings sky is) | `legacy_haze.ambient` |
| `SKY_BLUE` | vector density, vector horizon | none (clamped) | `legacy_haze.blue_density`, `blue_horizon` |
| `SKY_HAZE` | float density, horizon, density multiplier, distance multiplier | none (clamped) | `legacy_haze.haze_density`, `haze_horizon`, `density_multiplier`, `distance_multiplier` |
| `SKY_CLOUDS` | colour, coverage, scale, variance, scroll, density, detail | colour 0 to 1, coverage 0 to 1, scale above 0 to 3, variance 0 to 1, scroll -50 to 50, density 0 to 1 (z to 3), detail 0 to 1 | `cloud_color`, `cloud_shadow`, `cloud_scale`, `cloud_variance`, `cloud_scroll_rate`, `cloud_pos_density1`, `cloud_pos_density2` |
| `SKY_CLOUD_TEXTURE`, `SKY_MOON_TEXTURE`, `SKY_SUN_TEXTURE`, `WATER_NORMAL_TEXTURE` | string | a texture (below) | `cloud_id`, `moon_id`, `sun_id`, `normal_map` |
| `SKY_DOME` | offset, radius, max altitude | 0 to 1, 1000 to 2000, 0 to 10000 | `dome_offset`, `dome_radius`, `max_y` |
| `SKY_GAMMA` | float | 0 to 20 | `gamma` |
| `SKY_GLOW` | size, focus | 0.2 to 40, -10 to 10 | `glow` (the frame's own middle number stays) |
| `SKY_MOON` | rotation, scale, brightness | scale 0.25 to 20, brightness 0 to 1 | `moon_rotation`, `moon_scale`, `moon_brightness` |
| `SKY_SUN` | rotation, scale, colour | scale 0.25 to 20, colour 0 to 1 | `sun_rotation`, `sun_scale`, `sunlight_color` |
| `SKY_STAR_BRIGHTNESS` | float | 0 to 500 | `star_brightness` |
| `SKY_PLANET` | planet, bottom, top radius | each 1000 to 32768 | `planet_radius`, `sky_bottom_radius`, `sky_top_radius` |
| `SKY_REFRACTION` | moisture, droplet radius, ice | 0 to 1, 5 to 1000, 0 to 1 | `moisture_level`, `droplet_radius`, `ice_level` |
| `SKY_REFLECTION_PROBE_AMBIANCE` | float | 0 to 10 (the wiki says it works only in test areas with a test viewer: Halcyon stores it) | `reflection_probe_ambiance` |
| `WATER_BLUR_MULTIPLIER` | float | -0.5 to 0.5 | `blur_multiplier` |
| `WATER_FOG` | colour, density, modulation | 0 to 1, -10 to 10, 0 to 20 | `water_fog_color`, `water_fog_density`, `underwater_fog_mod` |
| `WATER_FRESNEL` | offset, scale | 0 to 1 each | `fresnel_offset`, `fresnel_scale` |
| `WATER_NORMAL_SCALE` | vector | 0 to 10 each | `normal_scale` |
| `WATER_REFRACTION` | scale above, scale below | 0 to 3 each | `scale_above`, `scale_below` |
| `WATER_WAVE_DIRECTION` | vector, vector (x and y) | -20 to 20 each | `wave1_direction`, `wave2_direction` |

**Read-only** (**Documented**: the wiki lists them for `llGetEnvironment` and not for the setter): `SKY_LIGHT`, `SKY_TRACKS`, `SKY_TEXTURE_DEFAULTS`, `WATER_TEXTURE_DEFAULTS`, `ENVIRONMENT_DAYINFO`: `ENV_INVALID_RULE`. (The
keyword file and the wiki have no `DAYINFO_*` constants: `ENVIRONMENT_DAYINFO` is the one.) The new constants are `SKY_CLOUD_TEXTURE` 19, `SKY_MOON_TEXTURE` 20, `SKY_SUN_TEXTURE` 21, `SKY_BLUE` 22, `SKY_HAZE` 23,
`WATER_NORMAL_TEXTURE` 107, `ENV_OK` 1, `ENV_NO_ENVIRONMENT` -3, `ENV_INVALID_RULE` -5, `ENV_VALIDATION_FAIL` -6, `ENV_THROTTLE` -8 and `ENV_NO_PERMISSIONS` -9; `llGetEnvironment` still answers none of the first five.

**Known differences from Second Life** (**Measured** in Second Life on 2026-11-26 with a script owned by an estate manager, replayed against Halcyon; the owner chose to keep Halcyon's behaviour in both):
- `SKY_DOME`: Halcyon stores all three values. Second Life took only the third (max altitude): set to `[0.5, 1500, 5000]` it read back `[0.96, 15000, 5000]`, the first two as the sky already had them. A script that reads `SKY_DOME` back after setting it sees its own offset and radius on Halcyon, and not on Second Life.
- `SKY_GLOW`: Halcyon takes the wiki's range (size 0.2 to 40) and refuses a value outside it with `ENV_VALIDATION_FAIL`. Second Life answered `ENV_OK` and clamped the size to 1.99 (set `[10, -2]`, read back `[1.99, -2]`), at least for the glow; other rules were not measured for refuse against clamp. A size between 1.99 and 40 is stored as set on Halcyon and reads back as 1.99 on Second Life.

**Values, and what is refused** (a script can set nothing a viewer could not: every checked value goes through `SettingsAsset`, which is also what `llGetEnvironment` and the viewers read):

- A list is a rule number, then its values, rule after rule. **`ENV_INVALID_RULE`**: a rule that is not an integer, unknown or read-only, a missing value, a value of the wrong type (a vector for a float, a string for a
  vector, an integer for a texture), a list of more than 512 items. An integer where a float is asked is accepted (**Halcyon's choice**). **`ENV_VALIDATION_FAIL`**: a number outside the range the wiki gives (a range
  with a value inside it is a value stored: **refused, not clamped**, **Halcyon's choice**, asked; the wiki says only "unable to validate values passed"), a number that is not finite, a rotation of no length,
  a texture that names nothing, a value `SettingsAsset` refuses, or a store that failed. A value the wiki gives **no range** for is clamped as a settings sky or water clamps it. A rotation is normalised.
  **A list with one bad rule applies none of it** (**Halcyon's choice**, asked).
- **A number is the decimal the script wrote**: 0.4 is stored as 0.4, not as the nearest float's 0.4000000059604645.
- **`WATER_FOG`'s density** is accepted from -10 to 10 as the wiki says and stored as a settings water keeps it, **raised to 0.001** if lower (a settings water's density is 0.001 to 100 and `llGetEnvironment` reads the
  stored number: the wiki's negative range suggests Second Life's number is an exponent; not decided, asked).
- **A texture** is the name of a **texture item in the script's own prim** (looked up first, so an item named like a key does not make a key) or a key; a key carries no right (as `PRIM_TEXTURE`: the viewers fetch it
  through Aperture like any texture). The null key is the default texture. A name that is neither is `ENV_VALIDATION_FAIL`. Other prims' items and non-texture items are not names.

**Who may: the script's OWNER, by the rule the viewers hold a person to** (**Documented**: "the script owner must have permission to modify the environment on the parcel", "the script owner must be an estate manager to
change the entire region"). It is the same code the `ExtEnvironment` capability uses (`EnvironmentPermission.MayChange`, the pure rule over the real permissions module: **a security gate, the one between a script and
a region's or a parcel's environment**):

| Scope | Allowed |
| --- | --- |
| the region (`<-1,-1,z>`) | an estate manager, the estate owner, a god |
| a parcel | a god always; anyone else only **while the region allows parcel environments**: the parcel's owner, or a member of the owning group with the land-environment power (group power 46). **An estate manager only when one of those holds for them** (an estate manager who owns the parcel, or holds power 46 in the owning group, may; one who is neither may not: **Measured** on group-owned land, not measured on resident-owned land, which follows the same rule). A script **deeded to the group** that owns the parcel acts as the group (the owner is the group; see below) |
| the switch off | a god only; the owner and an estate manager are refused |

The parcel rule is not `Permissions.CanEditParcel`, which every other parcel rule (land options, bans, and so on) uses and which gives an estate manager the run of every parcel: `EnvironmentPermission.MayChange` asks `Permissions.CanEditParcelAsOwner` (the owner or the group power, and nothing else) and checks a god itself.

**A member of the owning group needs no active agent in the region.** (The wiki says the owner "has an active agent in the sim"; Halcyon does not require it.) With the owner in the region the viewer's own group powers are used; with the
owner **logged out, elsewhere, or a group** the permissions module asks the groups service who the owner is a member of and with which powers. A group-owned parcel's check for an owner that is **not a member** therefore **fails
closed**: `ENV_NO_PERMISSIONS`. A groups service that gives no answer is a refusal too. The answer, member or not, is **cached for 15 seconds** for each group and owner (a "not a member" as well as a member's powers), so a
loop of calls costs the groups service one lookup per 15 seconds and not one per call; and a script that was refused is answered `ENV_NO_PERMISSIONS` again, without the rule being worked out again, until a second has passed
since the check that refused it (`ExtEnvironmentModule.PermissionRecheckMs`; for each owner, script and parcel or region). Both are Halcyon's own numbers: **a power granted or a membership gained is seen by a script
after at most 15 seconds**, and an estate manager made in a second after a refusal by the next second.

**A group-deeded script acts as the group.** A script whose owner **is** the group that owns the parcel passes the rule with **no check of group power 46**: the group is the parcel owner. Whoever deeded the object to the
group is the only gate, so **a member who may deed objects to the group can set the parcel's environment without having the "change environment" power** (power 46). This is the permissions module's rule for every
parcel-owner action and `llSetEnvironment` does not change it. Whether Second Life draws the same line is a question in the check request `16-llsetenvironment`. A group that does not want this does not let such members
deed objects (or runs no script in group-deeded objects).

**With `serverside_object_permissions = false` anyone may change the environment: by the operator's choice.** That setting turns the permissions module's every check into "yes" for every user, the two this function and
the capability ask included: any resident's script could set the region's environment (the region logs one warning at start). **The default is `true`** ([configuration.md](configuration.md)); until this release a
configuration that never set the key had it `false`.

An **attachment** acts for its wearer, who is its owner. The function takes **no `PERMISSION_*`** (the wiki lists none), and an experience is not involved. The check is the first thing after the position is found, before
anything is parsed, throttled or written: a script that may not change this costs the region only the check. **The order of the checks is: where, who, throttle, rules (including the limit of 512 items), store, tell.** The
list is **never copied** on its way in (the region reads the script's own list), so a very long list (the VM holds a list to 128 KiB, about sixteen thousand numbers) costs a script that may not change the environment
nothing but the call, and the 512-item limit is **not** checked before the permission: a stranger passing a huge list is told `ENV_NO_PERMISSIONS`, as with any list, and **the length of a list is no oracle**; a refusal
at "who" takes nothing from any bucket and parses nothing (a test passes three hundred hostile lists and counts the texture names looked up: none). `ENV_NO_PERMISSIONS` is a return value and **nothing is said on the debug channel**, so a loop of
refused calls is no chat flood.

**Errors, delay.** `ENV_INVALID_RULE` and `ENV_VALIDATION_FAIL` are also a **fixed phrase on the debug channel** (`llSetEnvironment: ...`) that **never echoes a rule, a number or a name** (a test passes a secret text and
number and looks for them). `ENV_NO_ENVIRONMENT`, `ENV_NO_PERMISSIONS` and `ENV_THROTTLE` are return values only. A failure on the region side is `ENV_NO_ENVIRONMENT` and a debug line with the exception's type only. **No
delay** (the wiki lists none and the keyword file says sleep 0; energy 10 is not charged: Halcyon has no energy).

**Flood rules.** A script that loops `llSetEnvironment` could write a row and tell every agent at the speed it runs; three limits stop it (all Halcyon's own numbers, not Second Life's, not configurable until someone asks):

1. **The throttle** (`ENV_THROTTLE`, **Documented** as a return value, its size not): a token bucket **per script** (10 calls at once, then two a second), one **per owner** (20 at once, then four a second; the owner
   is the avatar the scripts belong to, or the group they are deeded to, so every script of one owner shares it, and a fresh copy of a script, which is a fresh item id, does not get a fresh share) and one **for the region**
   (40 at once, then ten a second), taken after the permission check and before the rules are read. The owner's is asked first: **a refused call takes nothing from any of the three**, so an owner who has used its
   share costs the region's bucket and every other owner nothing (a parcel owner running five scripts used to be able to hold the shared bucket at zero for the estate's own scripts). The three limits stay Halcyon's own
   numbers and the state of the owners' buckets is forgotten as the scripts' is, once they are full again.
2. **A change that changes nothing** stores nothing, raises no version and tells nobody (a script that repeats itself costs a comparison).
3. **The agents are told once an interval** (`EnvironmentBroadcastGate`, `ExtEnvironmentModule.ScriptBroadcastIntervalMs`: 1 s per scope): the first change after a quiet spell at once, then at most one `RegionInfo` for the region, or `ParcelProperties` (the new
   version) for the parcel's agents, however many changes there were (a test: a thousand calls in a second are one telling at the start and one at the end of the second; five hundred calls from five hundred scripts are
   the region's burst of 40 and two tellings). A person's change through the capability is still told at once. The frame loop asks the gate every frame; a frame with nothing marked takes no lock and makes no list (`EnvironmentBroadcastGate.TakeDue`).

A throttled script can go on after the bucket refills. The rows written are bounded by the throttle: at most the region's burst and ten an interval.

**`llReplaceAgentEnvironment` is not built.** It changes one agent's environment, for **experiences**, which Halcyon does not have (**Documented**: it needs a script running as part of an experience, the agent's experience
permission and an experience-enabled parcel); without an experience every call would answer `ENV_NOT_EXPERIENCE`. A per-agent environment also needs a viewer message path that is not written. `ENV_NOT_EXPERIENCE` and
the other experience constants are not defined. `llSetAgentEnvironment` is not a function the wiki lists.

**Decisions that are Halcyon's until Second Life is asked** (each is a question in the request `16-llsetenvironment`): a value outside the wiki's range is refused, not clamped; a list with one bad rule applies none;
an integer is accepted for a float; an empty list at `z` below zero removes the whole scope's overrides and at an altitude that track's; water rules ignore the altitude; calls accumulate; which `ENV_*` a parcel with no
environment of its own gets; a person's change removes the overrides; the throttle's size; `WATER_FOG`'s density against a settings water's range.

## Known limits

- `Set` and `Reset` check `MayChange` and then apply without a lock shared between the two, so a write in flight while an estate manager turns the parcel switch off can land once; it is hidden afterwards, like any
  parcel environment while the switch is off (negligible).
- A script's override on a **sky track whose day cycle has no keyframes** (the default day's tracks 2 to 4, which the viewers fill from the ground-level track) changes nothing a viewer or `llGetEnvironment` sees: the
  layer is on the frames a track plays, and an empty track plays none. `llGetEnvironment` at that altitude reads the track below, which has no override.
- Region database **upgrade 3 must be run** (`hc-database --upgrade --type rdb`) before a region of this release starts: the stores read and write the new column, and a region on an older schema logs the same
  error as for upgrade 2 and answers the capability with an error.
- The UDP asset upload and archive asset loads can store arbitrary bytes as asset type 56 without validation; this predates EEP. The region validates a settings asset when it uses one (every path above), but another
  resident's viewer may parse a hostile settings item that was given to them. A follow-up, not done.

## What is not done yet

`llReplaceAgentEnvironment` (above: it is for experiences). The Second Life answers the check request `16-llsetenvironment` asks for (every row of `llSetEnvironment` that is not Documented). The real-viewer checks in
[viewer-validation.md](viewer-validation.md), the one for `llSetEnvironment` included. What Second Life's simulator does with a sky or water asset applied with no
`trackno` is **Recalled**, not Documented (the rule above). The legacy `waterFogDensity` is converted as the viewers copy it (the old default of 16 may be an exponent, not a density: not decided).
