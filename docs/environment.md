# Environments (EEP)

Halcyon serves Second Life's extended environment protocol (EEP) to the target viewers ([ADR 0022](adr/0022-viewer-support-target.md), handoff brief 16): a region
and each of its parcels can have a sky, a water and a day cycle of their own, a viewer saves them as settings assets in its inventory, and everyone in the region
sees the change. The legacy Windlight capability (`EnvironmentSettings`) is still offered beside it until the legacy paths are retired ([viewer-support.md](viewer-support.md)).

This page is the protocol as read from the viewers' source, what Halcyon stores, and the rules it applies. Every claim about Second Life or a viewer is labelled
**Documented** (read in the viewer's source, with the file and function) or **Recalled** (not read; nothing here rests on one for a behaviour). None is Measured.
The viewers read are Firestorm 7.3.0 and 7.2.5; where a name is a function of the viewer's, it is given without code.

## The capabilities

| Capability | Method | What it does |
| --- | --- | --- |
| `ExtEnvironment` | `GET`, `PUT`, `DELETE` | Read, set and reset the environment of the region (no query) or of a parcel (`?parcelid={local id}`); `?trackno={0..4}` addresses one track |
| `UpdateSettingsAgentInventory` | `POST`, then the bytes to the uploader | Replace the settings asset of an item in the agent's inventory |
| `UpdateSettingsTaskInventory` | `POST`, then the bytes to the uploader | The same for an item in an object's contents |
| `EnvironmentSettings` | `GET`, `POST` | The legacy Windlight settings; kept until brief 19 |

**Documented** (`indra/newview/llviewerregion.cpp`, the capability list; `llenvironment.cpp`, `LLEnvironment::isExtendedEnvironmentEnabled` and `isInventoryEnabled`): the viewer
takes a region as EEP-capable when it offers `ExtEnvironment`, and as able to hold settings in inventory only when it offers **both** `UpdateSettingsAgentInventory` and
`UpdateSettingsTaskInventory`. Without `ExtEnvironment` it falls back to `EnvironmentSettings`, and, in Firestorm's OpenSim build, to the Windlight presets in the viewer.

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

The viewer ignores an answer whose `region_id` is not the region it is in (an absent or null one is taken). With no `day_cycle` it treats a parcel as having no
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
  to hold the default; the viewer then expects the simulator to have given the item the default asset of that sub type ("Simulator should have given it the default for the type").
  A settings made in the viewer is uploaded through `UpdateSettingsAgentInventory`: `POST { item_id }` answers `{ uploader, state: "upload" }`, the bytes go to the uploader, which answers
  `{ state: "complete", new_asset, new_inventory_item }`. For an item in an object the same body also has `task_id`; **the viewer posts that one to the `UpdateSettingsAgentInventory` URL**
  (`updateInventoryItem`, the object overload), so Halcyon's agent capability accepts a `task_id` too.
- A sky has keys such as `sun_rotation`, `moon_rotation`, `sunlight_color`, `ambient`/`blue_horizon` (inside `legacy_haze`), `cloud_color`, `glow`, `gamma`, `star_brightness`, the
  texture ids `sun_id`, `moon_id`, `cloud_id`, `bloom_id`, `halo_id`, `rainbow_id`, and the atmosphere layers `rayleigh_config`, `mie_config` and `absorption_config`; a water has
  `water_fog_color`, `water_fog_density`, `underwater_fog_mod`, `blur_multiplier`, `fresnel_scale`, `fresnel_offset`, `normal_map`, `normal_scale`, `scale_above`, `scale_below`,
  `wave1_direction`, `wave2_direction` and `transparent_texture`; each has `type` (`"sky"`, `"water"`, `"daycycle"`) and a `name`. The viewer's own validator clamps numbers to a range and
  requires the keys marked required in `LLSettingsSky::validationList` and `LLSettingsWater::validationList` (`llsettingssky.cpp`, `llsettingswater.cpp`).
- A day cycle (`llsettingsdaycycle.cpp`: `validateDayCycleTrack`, `validateDayCycleFrames`) has `tracks`, an array of at most **5** tracks (0 water, 1 to 4 sky), each an array of at most
  **56** keyframes `{ key_keyframe: real 0..1, key_name: string }` (or `key_id`), and `frames`, a map from a frame's name to a complete sky or water settings map. It needs a water keyframe, a
  sky keyframe and a frame of each type. The day length is 14400 s (4 h) to 604800 s (7 d), the offset 0 to 86400 s (`MINIMUM_DAYLENGTH`, `MAXIMUM_DAYLENGTH`, `MAXIMUM_DAYOFFSET`).

### Permissions

**Documented** (`llenvironment.cpp`: `canAgentUpdateRegionEnvironment`, `canAgentUpdateParcelEnvironment`; `llviewerparcelmgr.cpp`: `isParcelOwnedByAgent`, `isParcelModifiableByAgent`;
`roles_constants.h`: `GP_LAND_ALLOW_ENVIRONMENT` is group power bit 46; `llregionflags.h`: `REGION_FLAGS_ALLOW_ENVIRONMENT_OVERRIDE`, bit 9):

- The **region**'s environment is changed by a god or an estate manager (the estate owner included).
- A **parcel**'s is changed by a god, or by anyone who is allowed to change the parcel when the region allows parcel environments: the parcel's owner, or a member of the owning group with the
  land-environment power. Nobody else, not even an estate manager, unless the region allows it (the estate "Allow parcel environment" setting is the region flag).
- Everybody may **read** a region's or a parcel's environment: it is what they see.

## What Halcyon stores

Region database upgrade 2 ([database.md](database.md)) adds `region_environment` and `parcel_environment`; settings assets are ordinary assets of type 56 in the asset store, served by
Aperture. The legacy `regionenvironment` table is read once, to make a region's first EEP environment, and left as it was.

## Halcyon's rules

- **Everything a viewer sends is checked before it is stored.** A settings asset or an inline day cycle is parsed from LLSD notation or XML (binary is refused) after its size
  (at most 512 KiB) and its nesting depth (at most 16) are measured on the bytes, before any parser runs; it must be a sky, a water or a day cycle with the required keys of the right
  types; numbers outside the viewer's ranges are clamped as the viewer clamps them, and a number that is not finite refuses the whole document; a day cycle is limited to the 5 and 56
  above and 300 frames; what is stored is Halcyon's own serialisation of the checked document, never the bytes the viewer sent.
- A refusal is `403` (not allowed; the body says nothing about any other parcel) or `400` (not valid), with `{ success: false, message }`. Capability URLs are secrets and are never logged.
- The defaults are Halcyon's own: a clear daytime sky, a calm water and a 24-hour day cycle, written from the structure above and shipped as library assets with fixed ids
  (`bin/assets/EnvironmentAssetSet`); they are generated by code and a test fails when the files differ from it.

## What is not done yet

Brief 16's second session: `llGetEnvironment`, `llSetAgentEnvironment` and `llReplaceAgentEnvironment` (item 5, with their Second Life check); the estate's "Allow parcel environment" checkbox (the
switch exists, `region_environment.allow_parcel_override`, true until it is wired to the estate tools, which also announce the region flag, bit 9); library items for the three defaults (a library change
has to be in every process's library files); the legacy `EnvironmentSettings` capability answering from the extended environment (today it answers from the legacy row, which a legacy viewer's save and the
first start keep in step with the extended one in one direction only: legacy to extended); environments in region archives; the estate-manager (not god) path of the permission tests in the harness;
and the real-viewer checks in [viewer-validation.md](viewer-validation.md). What Second Life's simulator does with a sky or water asset applied with no `trackno` is **Recalled**, not Documented:
Halcyon takes a sky as the whole sky (the ground-level track, the three above it emptied) and a water as the water track.
