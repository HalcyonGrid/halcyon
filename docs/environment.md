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
- Everybody may **read** a region's or a parcel's environment: it is what they see.

### Which assets a set may name

A `PUT` that names `day_asset` (a sky, a water or a day cycle) makes the region read that settings asset by id. **Halcyon's rule** (Second Life's rule is **not verified**; nothing here claims it): the agent
who sends the request must have a right to the asset, which is one of

- an asset an **item in the agent's own inventory** names: a settings item (asset type 56, inventory type 25) the agent owns, that is **not** a no-transfer item the agent did not make (a no-transfer item
  given to the agent may be worn by them but is not shown to everyone in a region; the creator of it already holds its contents);
- one of the three **shipped defaults** (the library's Settings folder, fixed ids);
- the asset the **region's** environment already holds (`day_asset` of its row), or the target parcel's: anyone can read those from the capability already.

Anything else answers `400` with the message a missing asset gets, so the answer does not tell an agent whether an id exists. The inventory is looked up by asset id from the agent's own folders (the folders of
folder type 56 first, then the others); there is no storage query by asset, so a very large inventory costs a read of its folders for each such request (a request is a person's click, not a stream). A
storage failure is a refusal. An inline `day_cycle` is a document the viewer sent, not an asset id, and needs no item. The `flags` field of the request (the item's no-modify and
no-transfer bits) is **stored and echoed for the viewer's display only**: no decision reads it, so a client cannot claim an item is free by sending it. A region archive's environment is the operator's
and may name any settings asset in the asset store, as the archive's own assets are loaded.

## What Halcyon stores

Region database upgrade 2 ([database.md](database.md)) adds `region_environment` and `parcel_environment`; settings assets are ordinary assets of type 56 in the asset store, served by
Aperture. The legacy `regionenvironment` table is read once, to make a region's first EEP environment, and left as it was.

## The estate's "Allow parcel environment"

The viewer's estate tools hold it as region flag bit 9, `REGION_FLAGS_ALLOW_ENVIRONMENT_OVERRIDE` (**Documented**: `llregionflags.h`; `llpanelenvironment.cpp`, `LLPanelEnvironmentInfo::refreshFromEstate`, which takes it from the flags
the viewer got in `RegionHandshake`, `RegionInfo` and the simulator stats, and from the estate info it was sent; `llestateinfomodel.cpp`, `LLEstateInfoModel::commitEstateInfoCaps` and `commitEstateInfoDataserver`, which send
the whole flags word back; LibreMetaverse names the bit `NullLayer`). Halcyon receives the checkbox both ways, on one logic: the flags of an `EstateOwnerMessage` `estatechangeinfo`, and the `override_environment` field of the `EstateChangeInfo` capability, which the viewer tries first ([estate-capabilities.md](estate-capabilities.md); Firestorm's `commitEstateInfoCapsCoro` sends it).

- Halcyon announces bit 9 in the region flags (`RegionHandshake`, `RegionInfo`, the simulator stats, `llGetRegionFlags`) and in the estate flags the estate tools read and echo back, **while the region allows parcel
  environments**, and the checkbox is the bit in the flags an estate manager's tools send. A change sends `RegionInfo` to every agent and re-sends every parcel's properties (they carry
  `RegionAllowEnvironmentOverride` too).
- **It is stored per region**, in the region's `region_environment` row (`allow_parcel_override`, true until someone clears it; a region with no row yet gets one with no day cycle of its own, so the version does not
  rise, and that row does **not** stop the one-time conversion of the region's legacy Windlight row at the next start: only a row that holds a day cycle or has been changed does). Viewers show the checkbox as an estate setting; in Halcyon each region of an estate has its own, set from whichever region the manager is standing in. No schema change.
- **While it is off** (the reviewer's recommendation, adopted as the owner's decision): a parcel's environment is **refused for everybody but a god** (an estate manager included, as the viewer's own rule has it) and **hidden**: a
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
  **Values.** A parsed document is also held to **152000 values** (`LlsdGuard.MaxNodes`: every map, array and scalar), sized from measurement: the shipped sky frame is 105 values and the water 26; the largest sky a viewer can make
  is the shipped one with each of its three atmosphere configurations at the 8 layers allowed (a layer is a map of five numbers, six with anisotropy): 105 - 28 + 49 + 49 + 57 = **232**, rounded up to 250 for a few extra keys.
  300 frames x 250 = 75000, plus 1000 for a day's tracks (5 x 56 keys x 3 values = 840, and the maps round them), is 76000; twice that is the limit, so the largest realistic day fits with 100% to spare. The byte limit (512 KiB)
  still bounds what is read first (300 default-sized frames are about 470 KB; 300 of the largest are over it, so bytes are the binding limit for real documents); the value limit bounds the tree a terse document
  (two bytes a value in notation) could build from those bytes.
- **Text.** A name is cut on a text-element boundary (never inside a surrogate pair or between a letter and its accents) and loses control characters, the bidirectional embedding, override and isolate characters
  (U+202A to U+202E, U+2066 to U+2069), the direction marks (U+200E, U+200F, U+061C) and the zero-width characters (U+200B to U+200D, U+2060, U+FEFF; a zero-width joiner inside an emoji sequence goes too, so the name shows its parts);
  a frame name with any of them is refused. A keyframe with only a `key_id` is refused (see the day cycle above).
- **Uploaders.** An agent has at most **32** outstanding one-shot uploader URLs (a new one past that takes down the oldest), each lives **ten minutes**, and all of an agent's go when its capabilities do (see `OneShotUploaders`). The settings uploader refuses a body larger than the settings size limit with 413.
- A refusal is `403` (not allowed; the body says nothing about any other parcel) or `400` (not valid), with `{ success: false, message }`. Capability URLs are secrets and are never logged.
- The defaults are Halcyon's own: a clear daytime sky, a calm water and a 24-hour day cycle, written from the structure above and shipped as library assets with fixed ids
  (`bin/assets/EnvironmentAssetSet`); they are generated by code and a test fails when the files differ from it.

## The legacy capability

`EnvironmentSettings` still answers (brief 19 retires it). Its **GET answers from the region's extended day** when the region has one: a lossy reverse of the Windlight conversion above. The legacy form has
one day of skies and one water, so only the **ground-level sky track (1)** and the **first water keyframe** are carried; the three higher sky tracks, the other water keyframes, the atmosphere layers and the textures
are not. A sky keeps the haze values it holds in `legacy_haze` whole; the cloud scroll of a sky whose scroll was off keeps no rate (Windlight stored it 10 high and the EEP form zeroes it); the sun angles are rewritten
from `sun_rotation` (the same direction, not necessarily the angles first written); `lightnorm` and `preset_num` are not made; a colour's fourth component is its largest. A frame name loses its `sky:` prefix. A region with
no extended day of its own answers from its legacy row as it always did. A legacy viewer's **POST** converts to the extended day and is then read back through the reverse: **a Windlight save is not byte-stable**
(the values above), and a viewer that reads it back sees the day it saved, as converted.

## Region archives

A region archive (OAR) written by this release has the region's environment in its own entry, `environment/<region>.xml`: LLSD XML `{ environment: ... }`, the shape the capability answers with (day cycle inline, day
length, offset, altitudes, flags). A load applies it as a viewer's request is applied (checked whole; **a bad entry is logged and left out, and does not fail the load**; a leading UTF-8 byte order mark is not part of the document;
**only the first** of several `environment/` entries is applied and a warning names how many were left out, so the agents are told once); an entry that says `is_default` (the region had no day cycle of its own) is **not stored as an explicit
row**: a region that has a day of its own is reset to the default, only the numbers the entry carries that differ from the region's are applied, and a region that is already as the entry says stores nothing and tells nobody; an archive made by an earlier build has no such entry and loads
as it always did, leaving the region's environment as it was; a merge load does not touch it. The estate's parcel-environment switch is not in an archive (it is an estate setting). **Parcels are not in an archive at all**
(it holds no land data), so their environments are not either. A settings asset in an object's contents has an archive file extension now (`_settings.llsd`), so an archive of an object that holds one saves whole.
An older simulator reading a new archive ignores the entry.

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
diffuse colours (the ambient; the sun's colour, the moon's brightness), `SKY_DOME`'s offset and radius (0.96 and 15000), and a glow's size and focus (its first and third numbers). An unknown rule (a rule only
`llSetEnvironment` takes) is an error on the debug channel and an empty list; a position with no parcel is an empty list. A failure on the region side (the region going away, a land lookup that throws) is an empty list and a debug line with the exception's type only, never a script fault. No script permission and no delay.

**Not done:** `llSetEnvironment` (a script changing a region's or parcel's environment: needs the settable rule set with its ranges, track-by-track overrides and a permission rule of its own) and
`llReplaceAgentEnvironment` (its function is for experiences, which Halcyon does not have: it would only answer `ENV_NOT_EXPERIENCE`; a per-agent environment also needs a viewer message path that is not
written). `llSetAgentEnvironment` is not a function the wiki lists. Their constants (`ENV_OK` and the others) are not defined.

## Known limits

- `Set` and `Reset` check `MayChange` and then apply without a lock shared between the two, so a write in flight while an estate manager turns the parcel switch off can land once; it is hidden afterwards, like any
  parcel environment while the switch is off (negligible).
- The UDP asset upload and archive asset loads can store arbitrary bytes as asset type 56 without validation; this predates EEP. The region validates a settings asset when it uses one (every path above), but another
  resident's viewer may parse a hostile settings item that was given to them. A follow-up, not done.

## What is not done yet

`llSetEnvironment` and `llReplaceAgentEnvironment`, above. The real-viewer checks in [viewer-validation.md](viewer-validation.md). What Second Life's simulator does with a sky or water asset applied with no
`trackno` is **Recalled**, not Documented (the rule above). The legacy `waterFogDensity` is converted as the viewers copy it (the old default of 16 may be an exponent, not a density: not decided).
