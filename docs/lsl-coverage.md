# LSL coverage: what Second Life's LSL has that Halcyon lacks

The answer to "is X supported?" for every name in Second Life's LSL, and the record of the **LSL gap check** (2026-11-21): the list of the names Halcyon's Phlox tables lack, a verdict for each, and the functions this pass added.

Levels as elsewhere: **Documented** (the Second Life LSL wiki, read 2026-11-21), **Recalled** (not read), **Measured** (run in Second Life). **Nothing here is Measured**: the check request `63-lsl-gap` asks for what the wiki does not say. No wiki text is copied; behaviour is restated.

## How the list was made

The names of Second Life's LSL are those of the keyword file the viewer ships (functions, constants, events: names only, no text from it). They were compared with Halcyon's tables (`Defaults.SystemMethods`, `DefaultConstants`, `SupportedEventList`) by a small script run once; the numbers below are that comparison.

| | Second Life | Halcyon before | Missing before | Added now | Missing now | Halcyon only |
| --- | --- | --- | --- | --- | --- | --- |
| Functions | 519 | 549 | 109 | 26 | 83 | 139 |
| Constants | 1015 | 828 | 349 | 0 | 349 | 162 |
| Events | 43 | 36 | 8 | 0 | 8 | 1 |

Verdicts: **IMPLEMENT NOW** (done: the 26 below), **LATER** (clean but needs a subsystem, a stored field, a decision of the owner or a check), **NOT APPLICABLE** (a Second Life service or feature Halcyon does not have), **DEPRECATED** (deprecated in Second Life). Functions missing now: 83 (58 later, 24 not applicable, 1 deprecated).

## Added in this pass (function table 549 to 574)

Each is a Phlox table entry (the next free numbers), `ISystemAPI`, a shim and its map entry, a method of `LSLSystemAPI` in a partial file (`LSLSystemAPI.Gap*.cs`) and tests through the real compiler and VM (`LslGap*FunctionTests`). **None has a forced delay** (the wiki and the keyword file give 0). Every error is a fixed phrase on the debug channel that never echoes an argument; a key is read with `TryParse`; no loop runs by a script-chosen count without a bound.

| # | Function | What it does here | Level |
| --- | --- | --- | --- |
| 549 | `llOrd` | The code point at an index, negative from the end; 0 outside the string, no error; a half of a surrogate pair is 63. **An index is a UTF-16 code unit** (as `llStringLength` counts), and a pair read at its first unit is one character. | Documented (0, 63, the index); Halcyon's choice (units, pairs): **Recalled** for Second Life, asked |
| 550 | `llChar` | The character of a code point; 0 is the empty string; a negative number, a surrogate, U+FFFE, U+FFFF or above U+10FFFF is U+FFFD. Above U+FFFF it is a pair, length 2. | Documented |
| 551 | `llReplaceSubString` | Replaces `count` matches of a **plain-text** pattern: 0 all, positive from the left, negative from the right, matches never overlap, ordinal and case sensitive; an empty pattern or no match returns the source; a result over 1 MiB is refused (the source is returned, one fixed phrase). | Documented (count); plain text: **Recalled**, asked |
| 552 | `llHash` | SDBM over the code points, 32 bits wrapping, signed; the empty string is 0. | Documented |
| 553 | `llXorBase64` | XOR of the decoded bytes with the second repeated; unpadded base64 accepted; either input not base64 is the empty string and a fixed phrase (the wiki says unpredictable); an empty first is empty, an empty second returns the first. | Documented (bytes, repetition); errors: Halcyon's choice |
| 554 | `llList2ListSlice` | One entry of each stride, strides counted from `start`; negative indexes from the end; start after end is an exclusion range; out-of-range indexes select what exists; a stride below 1 is 1; a slice outside the stride is empty. A negative slice counts from the end of the **full** stride, so a last stride that is short has no entry for it (the wiki's `[4]` example). | Documented (the five examples); the short-stride and exclusion corners: **Recalled**, asked |
| 555 | `llListFindStrided` | The index of the first match whose first element is on a stride position in the inclusive range and which lies wholly inside it; exact type and case; an empty test list is 0. | Documented (the table of examples) |
| 556 | `llListFindListNext` | The nth match (0 is the first, then 2nd, 3rd; negative from the end); matches may overlap; -1 when there is none; the empty-test cases of the wiki (0 for two empty lists, else the instance as the index; a negative instance is counted from the end: Halcyon's reading). | Documented (the examples); negative instance with an empty test: Halcyon's choice |
| 557 | `llListSortStrided` | Sorts records by one column (negative from the end), ascending only for exactly 1; whole records move; a list that is not a whole number of strides is returned as it is; a key outside the stride is an empty list; strings by ordinal code unit, numbers as numbers (no overflow), vectors by magnitude, rotations and mixed types never reordered; at most 10000 records. | Documented |
| 558 | `llComputeHash` | Lower-case hex of the UTF-8 bytes: `md5`, `md5_sha1` (the MD5 digest then the SHA-1 digest), `sha1`, `sha224`, `sha256`, `sha384`, `sha512`, name in any case; any other name is the empty string and a fixed phrase. | Documented (names); hex case, UTF-8, `md5_sha1`'s form, the error: **Recalled**, asked |
| 559 | `llHMAC` | Base64 of the HMAC of the UTF-8 message under the UTF-8 key: `md5`, `sha1`, `sha224`, `sha256`, `sha384`, `sha512`; a key longer than the block is hashed first; any other name is empty and a fixed phrase. The wiki's example is a test. | Documented |
| 560 | `llSHA256String` | Lower-case hex SHA-256 of the UTF-8 bytes. The wiki's example is a test. | Documented |
| 561 | `llsRGB2Linear` | The IEC 61966-2-1 curve on each component (knee 0.04045); no clamping. | Formula: Documented by name only (the page cites the standard); clamping: **Recalled**, asked |
| 562 | `llLinear2sRGB` | The inverse (knee 0.0031308); no clamping. | as above |
| 563 | `llGetInventoryDesc` | The description of an item of this prim, by exact name; the empty string for none; a name that is not there is the empty string and a fixed phrase. | Documented (error shouted); what it returns on error: **Recalled** |
| 564 | `llGetObjectLinkKey` | The key of a link of another object in the region by its key (any prim's key names the object): 0 and 1 the root, 2 and up the prims, then seated avatars (the numbers `llGetLinkKey` takes); `LINK_THIS` only in the script's own object; everything else NULL_KEY. | Documented (signature, numbering); the rest: **Recalled**, asked |
| 565 | `llName2Key` | The key of a **root** agent of this region by `First Last`, `first.last` or the user name (first name alone for `Resident`), ignoring case; NULL_KEY when none; the name is trimmed. No history of names. | Documented |
| 566, 567 | `llGetDayLength`, `llGetDayOffset` | The day cycle's length and offset in seconds applied to the parcel under the script (the region's when the parcel has no day of its own); 0 over no parcel or without an environment module. | Documented (units); 0 cases: Halcyon's choice |
| 568, 569 | `llGetRegionDayLength`, `llGetRegionDayOffset` | The same for the whole region. | Documented |
| 570 | `llGetRegionTimeOfDay` | Seconds into the region's day cycle now (`ENVIRONMENT_DAYINFO`'s third value); 0 without a module. | Documented |
| 571, 573 | `llGetSunRotation`, `llGetMoonRotation` | The sun's / the moon's rotation in the frame of the parcel's day now, at the script's height for the track (the region's when the parcel has none); the zero rotation over no parcel. | Documented (parcel, altitude); it is `llGetEnvironment`'s `SKY_SUN` / `SKY_MOON` first value: **Recalled** |
| 572, 574 | `llGetRegionSunRotation`, `llGetRegionMoonRotation` | The same for the region's day. | as above |

The editor's `LSLSyntax` file lists each (generated from the tables; `LslSyntaxDocumentTests.EveryFunctionOfTheGapCheckIsInTheFileWithItsSignatureAndNoGodMark` holds it to the names). `tests/Halcyon.Phlox.Tests/Corpus/programs/lsl_gap_functions.lsl` calls every one, so the table numbers are in the golden corpus.

## Functions still missing, with a verdict

### LATER

| Function | Why |
| --- | --- |
| `llAdjustDamage`, `llDamage`, `llDetectedDamage`, `llGetHealth` | The damage system (health on avatars and objects, damage-enabled land, `on_damage`, `on_death`, `final_damage`) is a new subsystem with rules the owner has to choose; there is nothing to read health from. |
| `llDerezObject` | Deletes or takes an object by key: security-sensitive (who may derez whose object), a decision for the owner. |
| `llDetectedRezzer` | Needs the key of the object that rezzed another kept on the rezzed object (and read back as `OBJECT_REZZER_KEY`): a stored field, so a stored-format decision. |
| `llFindNotecardTextCount`, `llFindNotecardTextSync`, `llGetNotecardLineSync` | The synchronous reads answer from a cache the simulator keeps; Halcyon has no notecard cache (rule 7: no asset caching), so they could only ever answer `NAK`, and the constant is not there either. |
| `llGetAttachedListFiltered` | The filter constants' numeric values were not read from a page and are not guessed; the HUD part is gated on an experience. |
| `llGetCameraAspect`, `llGetCameraFOV` | Clean in the script engine, but the region ignores the two viewer messages that carry the values (`AgentFOV`, `AgentHeightWidth`): the client stack has to keep them on the presence first. |
| `llGetInventoryAcquireTime` | Needs the time an item was added to this prim. `TaskInventoryItem.CreationDate` is when the item was made, not when it came here, and a new stored field is a stored-format change. |
| `llGetLinkSitFlags`, `llSetLinkSitFlags`, `llSitOnLink` | The sit machinery (sit flags per link, a script sitting an avatar on a prim) is large; `llSitOnLink` also moves an avatar, which needs a permission rule. |
| `llGetMoonDirection`, `llGetRegionMoonDirection`, `llGetRegionSunDirection` | The direction of a body is its rotation applied to a base vector; the base is not documented, and `llGetSunDirection` here reads the legacy sun module, not the day cycle. Check request `63-lsl-gap` asks for numbers. |
| `llGetSimStats` | A list of 26 statistics of Second Life's simulator; Halcyon has some of them under other names (its metrics, [metrics.md](metrics.md)) and none for the rest. Which to answer, and with what, is the owner's call. |
| `llGetStartString`, `llRezObjectWithParams` | A new rez path (the `REZ_*` parameters: position, velocity, flags, damage, sound, a string for the rezzed script) and a function to read it back; a pair, built on the rez code. |
| `llGetVisualParams` | Reads an avatar's appearance parameters by id; `iwGetAppearanceParam` is the Halcyon function. Needs the mapping of Second Life's ids and the permission rule decided. |
| `llGiveAgentInventory` | Gives a list of items as a folder to an avatar: it changes what a resident receives, and needs a decision about the folder name and the throttle (`iwDeliverInventoryList` is the Halcyon function). |
| `llIsFriend` | Needs a bounded, cached friends query on the friends module (the data is a remote call today; a script loop must not become a flood to the user server). |
| `llLinkAdjustSoundVolume`, `llLinkPlaySound`, `llLinkSetSoundQueueing`, `llLinkSetSoundRadius`, `llLinkStopSound` | Clean next batch: the sound functions that take a link number, built on the one-prim sound code and the `SOUND_*` flags (not yet defined). |
| `llLinksetDataAvailable`, `llLinksetDataCountFound`, `llLinksetDataCountKeys`, `llLinksetDataDelete`, `llLinksetDataDeleteFound`, `llLinksetDataDeleteProtected`, `llLinksetDataFindKeys`, `llLinksetDataListKeys`, `llLinksetDataRead`, `llLinksetDataReadProtected`, `llLinksetDataReset`, `llLinksetDataWrite`, `llLinksetDataWriteProtected` | The most useful of the later ones. A linkset's key-value store must survive a restart and a take, so it is a **stored-format change** (object XML, Thoosa, the region database: rule 5 of AGENTS.md) with a memory bound, and it raises the `linkset_data` event; it is a decision about storage and limits, not a function. |
| `llMapBeacon` | Asks the viewer to show a map beacon: a viewer message and its rules (who may be sent one) to decide. |
| `llReplaceAgentEnvironment`, `llReplaceEnvironment`, `llSetAgentEnvironment` | Agent-scoped environments are a layer `llSetEnvironment` does not have (per-agent state sent to one viewer), and `llReplaceEnvironment` takes a settings asset from the script's inventory. Experience-gated in Second Life for others' agents. |
| `llRequestUserKey` | A dataserver lookup by name for any account, with the throttle the wiki describes per owner and region; Halcyon has no name history, so only current names would resolve. Small, not done in this batch. |
| `llSetAgentRot` | Turns an avatar (needs `PERMISSION_TRIGGER_ANIMATION`); the interaction with sitting, mouselook and the avatar's own updates has to be settled. |
| `llSetGroundTexture` | Terrain textures (PBR terrain, the `TERRAIN_*` rules) change what every resident sees and who may do it is an estate rule: owner decision. |
| `llSetParcelForSale` | Sells land: money and parcel ownership, owner decision. |
| `llSignRSA`, `llVerifyRSA` | RSA over a PEM key a script supplies: needs a bound on the key's size (the cost of one call) and the wiki's algorithm names, which were not read. |
| `llTargetedEmail` | Sends e-mail to the owner or creator: abuse and rate limits, owner decision. |
| `llTeleportAgent`, `llTeleportAgentGlobalCoords` | Needs `PERMISSION_TELEPORT` and the parcel's routing rules; a script moves a resident, so the permission rule is the owner's (`iwTeleportAgent` is the Halcyon function). |
| `llTransferOwnership` | Changes who owns an object: security-sensitive, owner decision. |
| `llWorldPosToHUD` | Needs the camera's field of view and aspect (above). |

### NOT APPLICABLE

| Function | Why |
| --- | --- |
| `llAgentInExperience`, `llCreateKeyValue`, `llDataSizeKeyValue`, `llDeleteKeyValue`, `llGetExperienceDetails`, `llGetExperienceErrorMessage`, `llKeyCountKeyValue`, `llKeysKeyValue`, `llReadKeyValue`, `llRequestExperiencePermissions`, `llUpdateKeyValue` | Experiences are a Second Life service (an experience key, the experience's key-value database, its permission grants). Halcyon has no experiences and no such service to call. |
| `llCreateCharacter`, `llDeleteCharacter`, `llEvade`, `llExecCharacterCmd`, `llFleeFrom`, `llGetClosestNavPoint`, `llGetStaticPath`, `llNavigateTo`, `llPatrolPoints`, `llPursue`, `llUpdateCharacter`, `llWanderWithin` | Pathfinding needs the navmesh, which Halcyon does not build (no pathfinding characters, no `path_update` event). |
| `llOpenFloater` | Opens a viewer window; Second Life allows it only to a script compiled in a Linden-owned experience, which Halcyon has none of. |

### DEPRECATED

| Function | Why |
| --- | --- |
| `llRemoteDataSetRegion` | Deprecated in Second Life (re-registers an XML-RPC channel after the prim changes region). Not added: see the note below on what Halcyon's channels do on a crossing. |

## Constants still missing

A constant is added **with the feature it belongs to**: a name that compiles and does nothing would be worse for a script than a compile error. The 349 missing names, by what they belong to:

| Verdict | Family | Names | Reason |
| --- | --- | --- | --- |
| NOT APPLICABLE | Experiences (25) | `ENV_INVALID_AGENT`, `ENV_NOT_EXPERIENCE`, `ENV_NO_EXPERIENCE_LAND`, `ENV_NO_EXPERIENCE_PERMISSION`, `SIT_NOT_EXPERIENCE`, `SIT_NO_EXPERIENCE_PERMISSION`, `XP_ERROR_EXPERIENCES_DISABLED`, `XP_ERROR_EXPERIENCE_DISABLED`, `XP_ERROR_EXPERIENCE_SUSPENDED`, `XP_ERROR_INVALID_EXPERIENCE`, `XP_ERROR_INVALID_PARAMETERS`, `XP_ERROR_KEY_NOT_FOUND`, `XP_ERROR_MATURITY_EXCEEDED`, `XP_ERROR_NONE`, `XP_ERROR_NOT_FOUND`, `XP_ERROR_NOT_PERMITTED`, `XP_ERROR_NOT_PERMITTED_LAND`, `XP_ERROR_NO_EXPERIENCE`, `XP_ERROR_QUOTA_EXCEEDED`, `XP_ERROR_REQUEST_PERM_TIMEOUT`, `XP_ERROR_RETRY_UPDATE`, `XP_ERROR_STORAGE_EXCEPTION`, `XP_ERROR_STORE_DISABLED`, `XP_ERROR_THROTTLED`, `XP_ERROR_UNKNOWN_ERROR` | Experiences (above): no experience, no experience error to report. |
| NOT APPLICABLE | Pathfinding (53) | `AVOID_CHARACTERS`, `AVOID_DYNAMIC_OBSTACLES`, `AVOID_NONE`, `CHARACTER_ACCOUNT_FOR_SKIPPED_FRAMES`, `CHARACTER_AVOIDANCE_MODE`, `CHARACTER_CMD_JUMP`, `CHARACTER_CMD_SMOOTH_STOP`, `CHARACTER_CMD_STOP`, `CHARACTER_DESIRED_SPEED`, `CHARACTER_DESIRED_TURN_SPEED`, `CHARACTER_LENGTH`, `CHARACTER_MAX_ACCEL`, `CHARACTER_MAX_DECEL`, `CHARACTER_MAX_SPEED`, `CHARACTER_MAX_TURN_RADIUS`, `CHARACTER_ORIENTATION`, `CHARACTER_RADIUS`, `CHARACTER_STAY_WITHIN_PARCEL`, `CHARACTER_TYPE`, `CHARACTER_TYPE_A`, `CHARACTER_TYPE_B`, `CHARACTER_TYPE_C`, `CHARACTER_TYPE_D`, `CHARACTER_TYPE_NONE`, `FORCE_DIRECT_PATH`, `GCNP_RADIUS`, `GCNP_STATIC`, `HORIZONTAL`, `PATROL_PAUSE_AT_WAYPOINTS`, `PURSUIT_FUZZ_FACTOR`, `PURSUIT_GOAL_TOLERANCE`, `PURSUIT_INTERCEPT`, `PURSUIT_OFFSET`, `PU_EVADE_HIDDEN`, `PU_EVADE_SPOTTED`, `PU_FAILURE_DYNAMIC_PATHFINDING_DISABLED`, `PU_FAILURE_INVALID_GOAL`, `PU_FAILURE_INVALID_START`, `PU_FAILURE_NO_NAVMESH`, `PU_FAILURE_NO_VALID_DESTINATION`, `PU_FAILURE_OTHER`, `PU_FAILURE_PARCEL_UNREACHABLE`, `PU_FAILURE_TARGET_GONE`, `PU_FAILURE_UNREACHABLE`, `PU_GOAL_REACHED`, `PU_SLOWDOWN_DISTANCE_REACHED`, `REQUIRE_LINE_OF_SIGHT`, `TRAVERSAL_TYPE`, `TRAVERSAL_TYPE_FAST`, `TRAVERSAL_TYPE_NONE`, `TRAVERSAL_TYPE_SLOW`, `VERTICAL`, `WANDER_PAUSE_AT_WAYPOINTS` | Pathfinding (above). |
| LATER | Damage (27) | `COMBAT_CHANNEL`, `COMBAT_LOG_ID`, `DAMAGEABLE`, `DAMAGE_TYPE_ACID`, `DAMAGE_TYPE_BLUDGEONING`, `DAMAGE_TYPE_COLD`, `DAMAGE_TYPE_ELECTRIC`, `DAMAGE_TYPE_EMOTIONAL`, `DAMAGE_TYPE_FIRE`, `DAMAGE_TYPE_FORCE`, `DAMAGE_TYPE_GENERIC`, `DAMAGE_TYPE_IMPACT`, `DAMAGE_TYPE_NECROTIC`, `DAMAGE_TYPE_PIERCING`, `DAMAGE_TYPE_POISON`, `DAMAGE_TYPE_PSYCHIC`, `DAMAGE_TYPE_RADIANT`, `DAMAGE_TYPE_SLASHING`, `DAMAGE_TYPE_SONIC`, `OBJECT_DAMAGE`, `OBJECT_DAMAGE_TYPE`, `OBJECT_HEALTH`, `PRIM_DAMAGE`, `PRIM_HEALTH`, `REZ_DAMAGE`, `REZ_DAMAGE_TYPE`, `SIT_FLAG_NO_DAMAGE` | The damage system (above); a constant without the system behind it would compile and mean nothing. |
| LATER | Linkset data (10) | `LINKSETDATA_DELETE`, `LINKSETDATA_EMEMORY`, `LINKSETDATA_ENOKEY`, `LINKSETDATA_EPROTECTED`, `LINKSETDATA_MULTIDELETE`, `LINKSETDATA_NOTFOUND`, `LINKSETDATA_NOUPDATE`, `LINKSETDATA_OK`, `LINKSETDATA_RESET`, `LINKSETDATA_UPDATE` | Linkset data (above). |
| LATER | Game controls (27) | `GAME_CONTROL_AXIS_LEFTX`, `GAME_CONTROL_AXIS_LEFTY`, `GAME_CONTROL_AXIS_RIGHTX`, `GAME_CONTROL_AXIS_RIGHTY`, `GAME_CONTROL_AXIS_TRIGGERLEFT`, `GAME_CONTROL_AXIS_TRIGGERRIGHT`, `GAME_CONTROL_BUTTON_A`, `GAME_CONTROL_BUTTON_B`, `GAME_CONTROL_BUTTON_BACK`, `GAME_CONTROL_BUTTON_DPAD_DOWN`, `GAME_CONTROL_BUTTON_DPAD_LEFT`, `GAME_CONTROL_BUTTON_DPAD_RIGHT`, `GAME_CONTROL_BUTTON_DPAD_UP`, `GAME_CONTROL_BUTTON_GUIDE`, `GAME_CONTROL_BUTTON_LEFTSHOULDER`, `GAME_CONTROL_BUTTON_LEFTSTICK`, `GAME_CONTROL_BUTTON_MISC1`, `GAME_CONTROL_BUTTON_PADDLE1`, `GAME_CONTROL_BUTTON_PADDLE2`, `GAME_CONTROL_BUTTON_PADDLE3`, `GAME_CONTROL_BUTTON_PADDLE4`, `GAME_CONTROL_BUTTON_RIGHTSHOULDER`, `GAME_CONTROL_BUTTON_RIGHTSTICK`, `GAME_CONTROL_BUTTON_START`, `GAME_CONTROL_BUTTON_TOUCHPAD`, `GAME_CONTROL_BUTTON_X`, `GAME_CONTROL_BUTTON_Y` | Game controller input (the `game_control` event): needs the viewer's controller messages and an input model; Firestorm's support was not checked. |
| NOT APPLICABLE | Reflection probes (4) | `PRIM_REFLECTION_PROBE`, `PRIM_REFLECTION_PROBE_BOX`, `PRIM_REFLECTION_PROBE_DYNAMIC`, `PRIM_REFLECTION_PROBE_MIRROR` | Reflection probes are a rendering feature with no stored form in Halcyon (no probe parameter on a prim, no `PRIM_REFLECTION_PROBE` rule); not applicable until one is stored. |
| LATER | Terrain textures (20) | `TERRAIN_DETAIL_1`, `TERRAIN_DETAIL_2`, `TERRAIN_DETAIL_3`, `TERRAIN_DETAIL_4`, `TERRAIN_HEIGHT_RANGE_NE`, `TERRAIN_HEIGHT_RANGE_NW`, `TERRAIN_HEIGHT_RANGE_SE`, `TERRAIN_HEIGHT_RANGE_SW`, `TERRAIN_PBR_OFFSET_1`, `TERRAIN_PBR_OFFSET_2`, `TERRAIN_PBR_OFFSET_3`, `TERRAIN_PBR_OFFSET_4`, `TERRAIN_PBR_ROTATION_1`, `TERRAIN_PBR_ROTATION_2`, `TERRAIN_PBR_ROTATION_3`, `TERRAIN_PBR_ROTATION_4`, `TERRAIN_PBR_SCALE_1`, `TERRAIN_PBR_SCALE_2`, `TERRAIN_PBR_SCALE_3`, `TERRAIN_PBR_SCALE_4` | `llSetGroundTexture` and the PBR terrain rules (above). |
| LATER | Rez and derez (22) | `DEREZ_DIE`, `DEREZ_MAKE_TEMP`, `DEREZ_TO_INVENTORY`, `REZ_ACCEL`, `REZ_FLAGS`, `REZ_FLAG_BLOCK_GRAB_OBJECT`, `REZ_FLAG_DIE_ON_COLLIDE`, `REZ_FLAG_DIE_ON_NOENTRY`, `REZ_FLAG_NO_COLLIDE_FAMILY`, `REZ_FLAG_NO_COLLIDE_OWNER`, `REZ_FLAG_PHANTOM`, `REZ_FLAG_PHYSICAL`, `REZ_FLAG_TEMP`, `REZ_LOCK_AXES`, `REZ_OMEGA`, `REZ_PARAM`, `REZ_PARAM_STRING`, `REZ_POS`, `REZ_ROT`, `REZ_SOUND`, `REZ_SOUND_COLLIDE`, `REZ_VEL` | `llRezObjectWithParams` and `llDerezObject` (above). |
| LATER | Giving inventory (13) | `TRANSFER_BAD_OPTS`, `TRANSFER_BAD_ROOT`, `TRANSFER_DEST`, `TRANSFER_FLAGS`, `TRANSFER_FLAG_COPY`, `TRANSFER_FLAG_RESERVED`, `TRANSFER_FLAG_TAKE`, `TRANSFER_NO_ATTACHMENT`, `TRANSFER_NO_ITEMS`, `TRANSFER_NO_PERMS`, `TRANSFER_NO_TARGET`, `TRANSFER_OK`, `TRANSFER_THROTTLE` | `llGiveAgentInventory` (above). |
| LATER | Simulator statistics (27) | `SIM_STAT_ACTIVE_SCRIPT_COUNT`, `SIM_STAT_AGENT_COUNT`, `SIM_STAT_AGENT_MS`, `SIM_STAT_AGENT_UPDATES`, `SIM_STAT_AI_MS`, `SIM_STAT_ASSET_DOWNLOADS`, `SIM_STAT_ASSET_UPLOADS`, `SIM_STAT_CHILD_AGENT_COUNT`, `SIM_STAT_FRAME_MS`, `SIM_STAT_IMAGE_MS`, `SIM_STAT_IO_PUMP_MS`, `SIM_STAT_NET_MS`, `SIM_STAT_OTHER_MS`, `SIM_STAT_PACKETS_IN`, `SIM_STAT_PACKETS_OUT`, `SIM_STAT_PCT_CHARS_STEPPED`, `SIM_STAT_PHYSICS_FPS`, `SIM_STAT_PHYSICS_MS`, `SIM_STAT_PHYSICS_OTHER_MS`, `SIM_STAT_PHYSICS_SHAPE_MS`, `SIM_STAT_PHYSICS_STEP_MS`, `SIM_STAT_SCRIPT_EPS`, `SIM_STAT_SCRIPT_MS`, `SIM_STAT_SCRIPT_RUN_PCT`, `SIM_STAT_SLEEP_MS`, `SIM_STAT_SPARE_MS`, `SIM_STAT_UNACKED_BYTES` | `llGetSimStats` (above). |
| LATER | Sitting (11) | `PRIM_SIT_FLAGS`, `SIT_FLAG_ALLOW_UNSIT`, `SIT_FLAG_NO_COLLIDE`, `SIT_FLAG_SCRIPTED_ONLY`, `SIT_FLAG_SIT_TARGET`, `SIT_INVALID_AGENT`, `SIT_INVALID_LINK`, `SIT_INVALID_OBJECT`, `SIT_NO_ACCESS`, `SIT_NO_SIT_TARGET`, `SIT_OK` | The sit flag functions (above). |
| LATER | Sound (5) | `PRIM_COLLISION_SOUND`, `SOUND_LOOP`, `SOUND_PLAY`, `SOUND_SYNC`, `SOUND_TRIGGER` | The link sound functions (above), and `PRIM_COLLISION_SOUND`, a prim rule with its own stored field. |
| LATER | Parcel details and sale (21) | `PARCEL_DETAILS_FLAGS`, `PARCEL_DETAILS_LANDING_LOOKAT`, `PARCEL_DETAILS_LANDING_POINT`, `PARCEL_DETAILS_PRIM_CAPACITY`, `PARCEL_DETAILS_PRIM_USED`, `PARCEL_DETAILS_SCRIPT_DANGER`, `PARCEL_DETAILS_TP_ROUTING`, `PARCEL_MEDIA_COMMAND_LOOP_SET`, `PARCEL_SALE_AGENT`, `PARCEL_SALE_ERROR_BAD_PARAMS`, `PARCEL_SALE_ERROR_INVALID_PRICE`, `PARCEL_SALE_ERROR_IN_ESCROW`, `PARCEL_SALE_ERROR_NO_PARCEL`, `PARCEL_SALE_ERROR_NO_PERMISSIONS`, `PARCEL_SALE_OBJECTS`, `PARCEL_SALE_OK`, `PARCEL_SALE_PRICE`, `REGION_FLAG_BLOCK_FLYOVER`, `TP_ROUTING_BLOCKED`, `TP_ROUTING_FREE`, `TP_ROUTING_LANDINGP` | `llGetParcelDetails`'s extra fields, `llSetParcelForSale` and teleport routing: each needs its parcel field or rule; none is a script-engine change alone. |
| LATER | Baked layers (11) | `IMG_USE_BAKED_AUX1`, `IMG_USE_BAKED_AUX2`, `IMG_USE_BAKED_AUX3`, `IMG_USE_BAKED_EYES`, `IMG_USE_BAKED_HAIR`, `IMG_USE_BAKED_HEAD`, `IMG_USE_BAKED_LEFTARM`, `IMG_USE_BAKED_LEFTLEG`, `IMG_USE_BAKED_LOWER`, `IMG_USE_BAKED_SKIRT`, `IMG_USE_BAKED_UPPER` | Texture ids that name an avatar's baked layer (`IMG_USE_BAKED_*`), used on mirrors and the like: the viewer resolves them; the region would only have to store them, which it does as any texture id. Not verified; left. |
| LATER | Media limits (6) | `PRIM_MEDIA_MAX_HEIGHT_PIXELS`, `PRIM_MEDIA_MAX_URL_LENGTH`, `PRIM_MEDIA_MAX_WHITELIST_COUNT`, `PRIM_MEDIA_MAX_WHITELIST_SIZE`, `PRIM_MEDIA_MAX_WIDTH_PIXELS`, `PRIM_MEDIA_PARAM_MAX` | Limits of the media-on-a-prim rules; the constants come with a check that the region enforces them. |
| LATER | Object details (26) | `OBJECT_ACCOUNT_LEVEL`, `OBJECT_ANIMATED_COUNT`, `OBJECT_ANIMATED_SLOTS_AVAILABLE`, `OBJECT_ATTACHED_SLOTS_AVAILABLE`, `OBJECT_CREATION_TIME`, `OBJECT_GROUP_TAG`, `OBJECT_LINK_NUMBER`, `OBJECT_LOCKED`, `OBJECT_MASS`, `OBJECT_MATERIAL`, `OBJECT_OMEGA`, `OBJECT_PERMS`, `OBJECT_PERMS_COMBINED`, `OBJECT_PRIM_COUNT`, `OBJECT_REZZER_KEY`, `OBJECT_REZ_TIME`, `OBJECT_SCALE`, `OBJECT_SELECT_COUNT`, `OBJECT_SIT_COUNT`, `OBJECT_TEMP_ATTACHED`, `OBJECT_TEXT`, `OBJECT_TEXT_ALPHA`, `OBJECT_TEXT_COLOR`, `OBJECT_TOTAL_INVENTORY_COUNT`, `OBJECT_UNKNOWN_DETAIL`, `OBJECT_VOLUME_DETECT` | More `llGetObjectDetails` fields. A field is added with its value, never as a constant alone (a constant that reads as nothing would be worse than a compile error); the cheap ones are next in line. |
| LATER | Other (41) | `AGENT_AUTOMATED`, `AGENT_AUTOPILOT`, `AGENT_BY_LEGACY_NAME`, `AGENT_BY_USERNAME`, `AGENT_FLOATING_VIA_SCRIPTED_ATTACHMENT`, `ATTACH_ANY_HUD`, `BEACON_MAP`, `CHANGED_RENDER_MATERIAL`, `CLICK_ACTION_DISABLED`, `CLICK_ACTION_IGNORE`, `DATA_RESERVED_0`, `FILTER_FLAGS`, `FILTER_FLAG_HUDS`, `FILTER_INCLUDE`, `HTTP_ACCEPT`, `HTTP_BODY_TRUNCATED`, `HTTP_EXTENDED_ERROR`, `HTTP_USER_AGENT`, `INVENTORY_SETTING`, `LAND_BRUSH_LARGE`, `LAND_BRUSH_MEDIUM`, `LAND_BRUSH_SMALL`, `MASK_COMBINED`, `NAK`, `PASS_ALWAYS`, `PASS_IF_NOT_HANDLED`, `PASS_NEVER`, `PAYMENT_INFO_ON_FILE`, `PAYMENT_INFO_USED`, `PERMISSION_PRIVILEGED_LAND_ACCESS`, `PRIM_CLICK_ACTION`, `PRIM_PROJECTOR`, `PRIM_SCULPT_FLAG_ANIMESH`, `PRIM_SCULPT_TYPE_MASK`, `PRIM_SCULPT_TYPE_MESH`, `STATUS_DIE_AT_NO_ENTRY`, `TARGETED_EMAIL_OBJECT_OWNER`, `TARGETED_EMAIL_ROOT_CREATOR`, `VEHICLE_FLAG_BLOCK_INTERFERENCE`, `VEHICLE_FLAG_NO_FLY_UP`, `default` | Each belongs to a function, rule or event above or to a feature not built (HTTP parameters, `CLICK_ACTION_*`, `PASS_*`, `PRIM_CLICK_ACTION`, `PRIM_PROJECTOR`, `PRIM_SCULPT_*`, `VEHICLE_FLAG_*`, `LAND_BRUSH_*`, `PAYMENT_INFO_*`, `BEACON_MAP`, `NAK`, `FILTER_*`, `TARGETED_EMAIL_*`, `STATUS_DIE_AT_NO_ENTRY`, ...); listed below. |

`default` appears in the keyword file's constants group; it is the state keyword and Halcyon's compiler has it as a keyword, not a constant.

## Events still missing

| Event | Verdict | Why |
| --- | --- | --- |
| `experience_permissions` | NOT APPLICABLE | Experiences. |
| `experience_permissions_denied` | NOT APPLICABLE | Experiences. |
| `final_damage` | LATER | Damage system. |
| `game_control` | LATER | Game controllers (above). |
| `linkset_data` | LATER | Linkset data (above). |
| `on_damage` | LATER | Damage system. |
| `on_death` | LATER | Damage system. |
| `path_update` | NOT APPLICABLE | Pathfinding. |

A new event also needs its argument names in `LslSyntaxDocument.EventArgumentNames` ([script-editor-syntax.md](script-editor-syntax.md)).

## Names Halcyon has that Second Life's file lacks

Expected: the `iw*`, `bot*` and `hal*` families are Halcyon's own, and `IW_*`, `IWERR_*`, `BOT_*` and `bot_update` with them. The others (2 functions that are not Halcyon's, from the comparison):

- Functions: `llPointAt`, `llStopPointAt` (`llPointAt` and `llStopPointAt` are old Second Life functions the current keyword file no longer lists).
- Constants (37, besides `IW_*`, `IWERR_*` and `BOT_*`): `CAMERA_FOCUS_OFFSET_X`, `CAMERA_FOCUS_OFFSET_Y`, `CAMERA_FOCUS_OFFSET_Z`, `CAMERA_FOCUS_X`, `CAMERA_FOCUS_Y`, `CAMERA_FOCUS_Z`, `CAMERA_POSITION_X`, `CAMERA_POSITION_Y`, `CAMERA_POSITION_Z`, `CHANGED_ANIMATION`, `CHANGED_REGION_RESTART`, `DATA_ACCOUNT_TYPE`, `DATA_SIM_RELEASE`, `ESTATE_ACCESS_QUERY_ALLOWED_AGENT`, `ESTATE_ACCESS_QUERY_ALLOWED_GROUP`, `ESTATE_ACCESS_QUERY_BANNED_AGENT`, `ESTATE_ACCESS_QUERY_CAN_MANAGE`, `LIST_STAT_HARMONIC_MEAN`, `OBJECT_TOTAL_UPDATES`, `VEHICLE_ANGULAR_WIND_EFFICIENCY`, `VEHICLE_BANKING_AZIMUTH`, `VEHICLE_DISABLE_MOTORS_DELAY`, `VEHICLE_DISABLE_MOTORS_HEIGHT`, `VEHICLE_FLAG_LIMIT_MOTOR_DOWN`, `VEHICLE_FLAG_MOUSEPOINT_BANK`, `VEHICLE_FLAG_MOUSEPOINT_STEER`, `VEHICLE_FLAG_REACT_TO_CURRENTS`, `VEHICLE_FLAG_REACT_TO_WIND`, `VEHICLE_INVERTED_BANKING_MODIFIER`, `VEHICLE_LINEAR_WIND_EFFICIENCY`, `VEHICLE_MOUSELOOK_ALTITUDE`, `VEHICLE_MOUSELOOK_AZIMUTH`, `VEHICLE_TYPE_MOTORCYCLE`, `VEHICLE_TYPE_SAILBOAT`, `WIND_SPEED_DEFAULT`, `WIND_SPEED_FIXED`, `WIND_SPEED_TERRAIN_TURBULENCE`. Several of these are Halcyon spellings or old names of Second Life constants (`CHANGED_REGION_RESTART` for `CHANGED_REGION_START`) or constants the file does not list; none was changed.
- Events: `bot_update`.

## Halcyon's choices and what the owner may want to decide

1. **Strings are UTF-16 here** ([unicode.md](unicode.md#lsl)): `llOrd` indexes code units and reads a pair as one character, `llChar` above U+FFFF gives a pair, `llHash` hashes code points. Second Life's unit is asked by the existing check request `62-unicode-lsl`; `63-lsl-gap` asks it for `llOrd`.
2. **`llReplaceSubString` takes the pattern as plain text.** The wiki's parameter names say "pattern", and nothing on the page says more. If Second Life's is a pattern language, a script that relies on it differs here; the check asks. Recommended: keep plain text until measured.
3. **`llComputeHash` and `llHMAC` accept the algorithm name in any case** (lenient; the wiki lists lower case). MD5 and SHA-1 are offered because Second Life offers them.
4. **`llGetObjectLinkKey` and `llName2Key` take no permission** (the wiki lists none): any script can learn the keys of the prims of any object in the region whose key it knows, and a root agent's key by name. `llGetObjectDetails` already gives a script most of it (`OBJECT_ROOT`, an object's owner); `llName2Key` is `iwAvatarName2Key`'s region half. Recommended: keep.
5. **The day functions follow `llGetEnvironment`'s day**, so a script and a viewer see one day; the sun and moon rotation are that read's first value. Whether Second Life's functions are exactly that rotation is the check's question.
6. **Deferred for the owner**: linkset data (a stored-format change), the damage system, giving inventory to an agent, teleporting an agent, transferring ownership, selling a parcel and derezzing by key (all change what other residents see or own).
7. **`llRemoteDataSetRegion`** (deprecated): what Halcyon's XML-RPC remote data channels do when a prim crosses a region border is not known to this pass; the function stays missing until it is.

## Tests

`LslGapTextFunctionTests` (29), `LslGapListFunctionTests` (36), `LslGapHashFunctionTests` (29), `LslGapObjectFunctionTests` (19) and `LslGapEnvironmentFunctionTests` (12) in `tests/Halcyon.Scripting.Tests/` (one case per documented behaviour and per error path, the extreme integers, hostile keys and names, no delay); the shared harness is `LslGapFixture`. `FunctionTables` (Phlox) holds the table, the shim map and `ISystemAPI` together; `LslSyntaxDocumentTests` the editor's file; the golden corpus gained `programs/lsl_gap_functions` and no existing golden moved. **Red first**: each group's tests were run against throwing stubs and failed (29, 36, 29, 19 and 12 red) before the code was written.

## Check request

`63-lsl-gap` (the handoff folder's `sl-checks/requests/`): a procedure with one script that asks Second Life what the wiki does not say: the unit of `llOrd`'s index, whether `llReplaceSubString`'s pattern is plain text, the form of `md5_sha1` and the case of the hex, an unsupported algorithm, whether the colour curves clamp, `llList2ListSlice`'s short-stride and exclusion corners, `llListFindListNext` with an empty test, the day functions and the sun and moon rotation against `llGetEnvironment`, and the directions' relation to the rotations.
