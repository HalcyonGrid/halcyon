# Estate and region capabilities

The viewer's estate tools, the land's "Script Limits" floater, "My Scripts" and the "Wearing" panel ask a region for
six capabilities ([ADR 0022](adr/0022-viewer-support-target.md)). Halcyon answers five of them, on the same logic and with the same permission test as the `EstateOwnerMessage` messages and the other UDP messages they replace, and **says plainly where it has no
number to give**:

| Capability | Verdict | What it is |
| --- | --- | --- |
| `EstateAccess` | **Answered** | `GET`: the estate's four lists (allowed agents, allowed groups, banned agents, managers). |
| `EstateChangeInfo` | **Answered** | `POST`: the estate's flags and sun, as the `estatechangeinfo` message sets them. |
| `DispatchRegionInfo` | **Answered** | `POST`: the region tab, as the `setregioninfo` message sets it. |
| `AttachmentResources` | **Answered, with no numbers** | `GET`: the agent's attachments by point, for "My Scripts" and the "Wearing" panel's names. |
| `LandResources` | **Answered, with no numbers** | `POST` then two `GET`s: the scripted objects over a parcel, for the "Script Limits" floater. |
| `RegionObjects` | **Not applicable** | The viewer uses it for pathfinding linksets only (below). |

Levels as elsewhere: **Documented** (the viewer's source, with the file and function), **Recalled**, **Measured**. The viewer read is Firestorm's `master` (the OpenSim build). **Nothing here is Recalled or
Measured**: every shape below was read in the viewer, and the answers' contents are Halcyon's own.

## What the viewer does

**Documented** (Firestorm):

- **`EstateAccess`** (`llfloaterregioninfo.cpp`, `LLPanelEstateAccess::updateLists`, `requestEstateGetAccessCoro`): `GET {capability}`; the answer is `{ AllowedAgents: [ { id } ], AllowedGroups: [ { id } ],
  BannedAgents: [ { id, last_login_date, ban_date, banning_id } ], Managers: [ { agent_id } ] }`. The viewer shows `ban_date` cut to 16 characters, "n/a" when it starts with `0` (the comment in the source says the
  server sends `0000-00-00 00:00:00` when it does not know), and "n/a" for a null `banning_id`. **The viewer only reads**: every change is still the `estateaccessdelta` message (`sendEstateAccessDelta`).
- **`EstateChangeInfo`** (`llestateinfomodel.cpp`, `LLEstateInfoModel::sendEstateInfo`, `commitEstateInfoCapsCoro`): `POST` of `{ estate_name, sun_hour, is_sun_fixed, is_externally_visible, allow_direct_teleport,
  deny_anonymous, deny_age_unverified, block_bots, allow_voice_chat, override_public_access, override_environment, invoice }`. **The viewer tries the capability first and falls back to the message only when the
  region does not offer it** (`commitEstateInfoCaps` returns false). It reads nothing but the HTTP status.
- **`DispatchRegionInfo`** (`llfloaterregioninfo.cpp`, `LLPanelRegionGeneralInfo::sendUpdate`): `POST` of `{ block_terraform, block_fly, block_fly_over, allow_damage, allow_land_resell, agent_limit, prim_bonus,
  sim_access, restrict_pushobject, allow_parcel_changes, block_parcel_search }`; the viewer logs success or failure by the HTTP status. The message it falls back to (`setregioninfo`) has nine strings and **no
  `block_fly_over` or `block_parcel_search`**: these two are the capability's.
- **`AttachmentResources`** (`llfloatermyscripts.cpp`, `LLFloaterMyScripts::setAttachmentDetails`, `setAttachmentSummary`; `llpanelwearing.cpp`, `LLPanelWearing::requestAttachmentDetails`, `setAttachmentDetails`): `GET`;
  the answer is `{ attachments: [ { location, objects: [ { id, name, resources: { memory, urls } } ] } ], summary: { used: [ { type, amount } ], available: [ { type, amount } ] } }`. `location` is the key of one of the
  viewer's own strings (the attachment point's name, `strings.xml` "Avatar Skeleton"), looked up with `LLTrans::getString`. `resources.memory` and `urls` are read only `if has(...)`, so a missing one is zero; a missing
  `summary` is logged and leaves the totals blank. The "Wearing" panel takes only `id` and `name` (the temporary attachments' names).
- **`LandResources`** (`llfloaterscriptlimits.cpp`, `LLPanelScriptLimitsRegionMemory::getLandScriptResourcesCoro`, `getLandScriptSummaryCoro`, `getLandScriptDetailsCoro`, `setRegionDetails`, `setRegionSummary`;
  `llfloaterland.cpp`, `LLPanelLandGeneral::postBuild`): `POST { parcel_id }`, answered with `{ ScriptResourceSummary: url, ScriptResourceDetails: url }`; the viewer then `GET`s each URL. The land panel **hides its "Scripts..."
  button when the region does not offer the capability**. The details are `{ parcels: [ { id, local_id, name, owner_id, is_group_owned?, objects: [ { id, name, owner_id, is_group_owned, location, owner_name?, resources:
  { memory, urls } } ] } ] }`; the summary is read from `summary.used` and `summary.available`. The summary request's answer also **clears the floater's "loading" text and enables "Refresh"**, so it must be answered
  with a `200` even when there is no summary.
- **`RegionObjects`** (`llpathfindingmanager.cpp`, `CAP_SERVICE_GET_OBJECT_LINKSETS`): the pathfinding linksets floater. The viewer has no "region object list" that uses it.

## What Halcyon does

Offered to every agent, always (there is no setting: with no estate module the three estate capabilities are not registered), one handler per agent, URLs unguessable, each verb removed with the agent's capabilities
(`Caps.RegisterAdditionalVerb`: the two follow-up `GET`s of `LandResources` are verbs of its own URL, not separate registrations).

### The estate capabilities: one logic with the messages

`EstateCapsModule` (`src/Halcyon.Region/CoreModules/World/Estate/`) holds the capabilities; `EstateManagementModule` holds the logic, and **both the message and the capability call the same two methods**:
`ChangeEstateInfo` (the `estatechangeinfo` message, `handleEstateChangeInfo`, delegates to it) and `SetRegionInfo` (the `setregioninfo` message). `EstateCapsTests` holds the two ways to each other with the same
settings.

- **Permission is the messages' own**: `Scene.Permissions.CanIssueEstateCommand(agent, false)` (the estate owner, a manager, a god; the test every `EstateOwnerMessage` method uses in `LLClientView`). Anyone else is
  refused with `403` and nothing is read or changed.
- **`EstateAccess`** answers the lists the `getinfo` message sends. **Halcyon records neither when nor by whom an agent was banned, nor when they last logged in** (`EstateBan` has the agent and the estate): each banned
  agent carries `ban_date` `0000-00-00 00:00:00` and a null `banning_id` (the viewer shows "n/a" for both), and `last_login_date` is empty (the viewer shows nothing): not made up. **A list is cut at 20000 entries, and the four lists together at 1 MiB of answer** (each kind of entry is measured once, so the bound holds
  whatever the ids are; the managers are listed first, then the allowed agents, the allowed groups and the bans, so a very large list can leave the ones after it short). A request that was cut writes **one Info line of counts**
  (`EstateAccess was cut to its bounds: managers x of y, ...`: no name and no id). The `getinfo` message sends every entry; **the viewer's own limits are 500 to 750**, so a grid with more entries has raised them
  in the viewer as well. A banned entry that is null or has the null id is skipped, as the message skips it (`SendBannedUserList`).
- **`EstateChangeInfo`**: the flags word is **built from the estate's current flags**, then each field the request carries sets or clears its bit (`is_sun_fixed` 0x10, `is_externally_visible` 0x8000,
  `allow_direct_teleport` 0x100000, `deny_anonymous` 0x800000, `allow_voice_chat` 0x10000000, `deny_age_unverified` 0x40000000, `override_environment` bit 9: "Allow parcel environment", [environment.md](environment.md)),
  and the sun is `sun_hour` times 1024. **`sun_hour` is the viewer's own encoding and nothing else** (**Documented**: `llestateinfomodel.cpp`, `LLEstateInfoModel::getSunHour`, `sendEstateInfo`, `commitEstateInfoCapsCoro`; the
  viewer sends the value it was given, which the region built as the sun's position plus six hours, `GetEstateSunParameter`): **0 is "use the global time"** (exactly as the message's 0, and what a viewer that does
  not fix the sun sends: Firestorm never does), **otherwise 6 to 30** (position 0 to 24 plus six). A number strictly between 0 and 6, or outside 0 to 30, is `400` (the message's
  `(parameter - 0x1800)` would underflow to a sun position of about 4.19 million hours). **The same hardening is in the shared logic, so the message cannot do it either**: a sun parameter that is neither 0 nor 0x1800 to
  0x7800 is **ignored** (the sun keeps its setting; the message's other flags are still applied). **A field the request leaves out keeps its setting**, so does one the capability has no field for (deny
  identified, deny transacted). **The estate's name is not changed** (the message does not change it either). `override_public_access` and `block_bots` are accepted and **not stored**: Halcyon has no such settings.
  The agent is sent the estate's info afterwards, as the message sends it, and the region sends `RegionInfo` to everyone.
  **`override_environment` ("Allow parcel environment") is switched first, and only when the request would change it.** When it cannot be switched (the region has no environment state, or the store refused:
  `IExtEnvironment.SetAllowParcelEnvironment` is false) **the capability answers `500` (a text with no more than the reason class) and applies nothing: no other field of the request was applied**, and one Warn
  line is written (the region's name, no more). The message cannot answer, so it **applies its other flags, writes the same one Warn line, and the info the estate tools
  are sent afterwards shows the switch as it is**, not as asked.
- **`DispatchRegionInfo`**: `sim_access` 13, 21 and 42 are PG, Mature and Adult (the message's own mapping: 13 or less, 21 or less, else Adult); `allow_land_resell` is the message's "block land resell" turned round;
  **`block_parcel_search` is stored and enforced** (the region's "show in search" switch, which the message cannot set; see "Block Land Show in Search" below); `block_fly_over` is accepted and **not stored** (no such
  setting). A field left out keeps its setting.
  **`allow_damage` is the region's own damage switch** (handoff brief 123 item B6, [row 339](compatibility.md)), for both the capability and the old message: ticking it sets the switch and the old region
  setting (`regionsettings.allow_damage`, on in nearly every region), unticking clears the switch only and leaves the old setting as it was. The flag the viewers and `llGetRegionFlags` are told is set only when the
  switch and the old setting are both on. **An Apply changes the damage settings only when the box differs from what the viewer was shown** (the old setting and the switch both on, [row 339](compatibility.md)): the window sends the whole tab, so a change of some other setting leaves a switch an operator set through the route as it is, and a field the capability's request leaves out is the box as shown. A switch that cannot be stored is logged and changes nothing. Damage is on where the old setting is on and the switch or the parcel's damage flag is on. **The checkbox is the only combat setting an estate manager has in the viewer**: Second Life's other eight settings are set in its region console, which Halcyon does not have, so they are the operator's through the admin API ([admin-api.md](admin-api.md#the-combat-settings-of-a-region), [row 354](compatibility.md)).
  **Two bounds apply to both ways** (a change to the message's path, made on purpose): the agent limit is brought into 0 to 255 (it was cast to a byte, so 300 became 44), and an object bonus that is not a finite number
  from 0 to 100 leaves the setting as it was.
- **Bounds**: a body of more than 4 KiB is refused with `413` unread; the LLSD is read with the document guard (`LlsdGuard`: depth and node counts); a field of the wrong type, a sun hour that is neither 0 nor 6 to 30, or a body that is
  not a map is `400` and **nothing is applied** (the request is checked whole before any setting changes); an agent may make 30 reads and 20 changes (both changing capabilities share the budget) a minute, then `429`,
  counted before the permission is asked.

### Block Land Show in Search (`block_parcel_search`)

**Documented** (Firestorm: `skins/default/xui/en/panel_region_general.xml`, the check box `block_parcel_search_check`, label "Block Land Show in Search" with a tool tip that reads the other way round, "Let people see this
region and its parcels in search results"; `llfloaterland.cpp`, `LLPanelLandGeneral::refresh`: **a parcel's own "Show in search" box is disabled in a region that has the flag**). The region flag is
`REGION_FLAGS_BLOCK_PARCEL_SEARCH` (bit 29), which `GetRegionFlags` announces. **It means what its label says: the region's parcels are not listed in search.** Halcyon enforces exactly that
in the two searches that list parcels, and nothing else:

- **Places** (`DirPlacesQuery`, the Search floater's Places tab) and **Land for sale** (`DirLandQuery`) leave out every parcel of a region whose `regionsettings.block_show_in_search` is set, on top of the parcel's own
  "Show in search" flag. A region with no settings row blocks nothing. **The flag is read from the database at each query, not remembered**: the search runs over the grid's region databases, so a
  switch set by any region is seen at once by the searches made in every region, and unsetting it lists the parcels again at once. The capability saves the setting when it stores it (`RegionSettings.Save`).
- **Not affected, because the flag does not say so**: Events and Classifieds (listings residents make, not parcels), the People search, and Popular Places (which is not offered: the viewer is told
  "not in place yet").

### `AttachmentResources` and `LandResources`: what Halcyon knows and no number it does not

`ResourceCapsModule` (`src/Halcyon.Region/CoreModules/Capabilities/`). **Halcyon sends no memory, URL or summary number, and leaves the field out** (the viewer reads a missing `resources.memory` as zero and logs a missing
`summary`). Why: the script engine can report a script's memory only through a scheduler request that waits up to ten seconds (`EngineInterface.GetScriptInformation`), one script at a time, which a list of objects on
an HTTP thread cannot afford under an attacker's control; the URL module counts only the region's free URLs; and Halcyon has no per-parcel or per-avatar script budget to show as the maximum. A zero would look like
a measurement. **What the viewer shows therefore is the list** (names, owners, positions, which attachment point) **with a size of 0 KB beside each**; the totals line is blank. If numbers were wanted, the first step would be a
cheap per-region read of the scripts' memory from the scheduler's own bookkeeping, not an HTTP-thread request per script.

- **`AttachmentResources`** lists the capability's agent's attachments (a root agent in this region; otherwise an empty list) grouped by attachment point, with the viewer's own name for the point as `location` (a HUD
  point has no name in the viewer's table, so it is listed without one and the panel shows it blank). At most 255 attachments, names cleaned of what XML cannot carry (`XmlSafeText`) and cut at 255 characters. 30 requests a minute (one budget for this and the three steps of `LandResources`).
- **`LandResources`**: `POST { parcel_id }` is answered with the two URLs, which are this capability's own URL with `/summary/{parcel}` and `/details/{parcel}` (verbs of the same registration, removed with it; the parcel
  id is the parcel's global id, or the "fake" id a viewer is given for a place it was told about by location, which names this region and a point: **a point is two sixteen bit numbers, so one outside the region (256 or
  more) is refused before the land is asked**, with no warning in the log). **The permission is the one the `ParcelObjectOwnersRequest` message uses**
  (`CanEditParcel` with the land-options power: the parcel's owner, a member of its group with the power, a manager, a god), **checked again at each `GET`**, so a URL passed on is of no use to another agent. **A parcel that
  is not in this region, a point outside it and a parcel the agent may not list are all the same `404`**, so the answer says nothing about a parcel the agent may not see. The summary is an empty map (`200`, so that "Refresh" is enabled); the details are the parcel's scripted objects (the set its land impact is counted from, at
  most 2000) with `id`, `name`, `owner_id`, `is_group_owned`, `location` and an empty `resources`, and the parcel's `id`, `local_id`, `name`, `owner_id` and `is_group_owned`. No `owner_name`: the viewer looks the
  owners up itself, as it does for a server that does not send it. A body of more than 1 KiB is `413`; 30 requests a minute in all, shared by the three steps and by `AttachmentResources`.

### `RegionObjects`: not applicable

The only caller is the pathfinding manager (`LLPathfindingManager`, linksets), a feature Halcyon does not have (`DynamicPathfindingEnabled` is false; ADR 0022 point 4). Offering it would only make the viewer's
pathfinding floaters ask for data that cannot exist. The viewer has no other "region object list" over a capability: the top scripts and colliders of the estate tools are the `LandStatRequest` message.

## Where an estate's settings live

**Per estate**: the estate's flags and the sun (`EstateSettings`, the estate tables, shared by every region of the estate: a save by one region is announced to the others, `SaveEstateDataAndUpdateRegions`), and the
four access lists. **Per region**: the region tab (`RegionSettings`: terraform, fly, damage, land resale, agent limit, object bonus, maturity, push, parcel changes, search), and **"Allow parcel environment", which the
viewer shows as an estate setting but Halcyon keeps per region** ([environment.md](environment.md): it is set from whichever region the manager is standing in). `EstateChangeInfo` therefore writes the estate's part for the whole
estate and the one bit for this region only, as the message does.

## Security

- **Who**: the capability's agent, and only with the estate rule; a stranger changes nothing and reads no list.
- **Reads leak nothing more than the message does**: ids only; no name, email or date that is not stored.
- **Logging**: the agent's id and the exception's type; never a body, an id list or a URL.
- **Rates and sizes**: above. The lists are cut at 20000 entries each and 1 MiB together (one Info line of counts when that happens), the details at 2000 objects, the attachments at 255.
- **A client's mistake is not a warning**: a point outside the region, a parcel that is not there and a parcel the agent may not list are answers (`404`), not log lines; the one Warn these capabilities write is the
  parcel environment switch that could not be changed, and it holds the region's name only.

## Known limits

- **The limiters are per region instance** (as [display-names.md](display-names.md#known-limits)): an agent that visits another region has a fresh budget there; and a fixed window.
- **An estate list is cut at 20000 entries, and the four together at 1 MiB, in the capability, and not in the message** (one Info line of counts per request that was cut). The viewer's own
  limits are 500 to 750; a grid with more must change them in the viewer too. Of 20000 entries of one kind about 14000 fit the size bound, so the entry bound is reached only by a list of managers or the like.
- **"Block Land Show in Search" is read from the region's saved settings**, which the region tab saves at once; a region with no settings row (a very old region database) is not blocked.
- **A scripted object over a parcel is listed once per object, not once per script**, and only once the region has counted it over the parcel (the set the land impact is made from); a new object may take a moment to appear.

## Tests

`EstateCapsTests` (`tests/Halcyon.Region.Tests/CoreModules/`: the field names the viewer reads, the permission, the agreement of the capability and the message on the same settings, a field left out, wrong types, a sun
hour of zero, the viewer's sun encoding on both ways, the sun the message ignores, the answer's size bound and its null and zero-id bans, a parcel environment switch that cannot be made, the search switch saved, the bounds and
the rates) and `ResourceCapsTests` (the attachments by point and the viewer's names, no number made up, hostile names, the three steps, the permission at each and the same `404`, a fake parcel id inside and outside the region,
bad requests, the rates, the follow-up URLs gone with the capabilities); `BlockParcelSearchTests` (`tests/Halcyon.IntegrationTests/`, MySQL: the places and land searches with a region that blocks, one that does not and one with no
settings row, read at each query); `RemoteParcelRequestTests` (the "About Landmark" capability: reals and integers, a short or mistyped location, a body that is no map); `EstateCapabilityTests` (`tests/Halcyon.ViewerTests/`: a headless viewer on a real region, a real manager and a god: the capabilities offered, a stranger refused and nothing changed, the lists the messages
set, a change seen through `getinfo` and `RegionInfo` to another agent, a body too large or not LLSD, a flood, and the three steps of `LandResources` on a scripted box); the names are in `capability-names.txt`.

## The terrain tab's texturedetail message

The Terrain tab sends `texturedetail`, `textureheights` and `texturecommit` as `EstateOwnerMessage`s. `texturedetail` is **handled as one message** ([ADR 0043](adr/0043-terrain-pbr.md) point 3, [pbr-materials.md](pbr-materials.md#terrain)): it is parsed without exceptions (a slot is an integer 0 to 3, a null id is ignored, more than four entries refuse the message), a manager may send **ten a minute** (the eleventh is ignored and the manager is told "Too many terrain changes."; the limit is taken before anything is read), each id is classified as a material or a texture, and then four textures are saved, four materials the manager may name are stored as the region's terrain materials, and anything else (a mixture, fewer than four slots, a material the manager has no copy of, an asset read that failed) is refused whole with the alert "The terrain materials could not be set.". A textures message that changes an id clears the material set and its overrides ("The terrain materials were cleared."). The permission is the estate owner, an estate manager or a god.
