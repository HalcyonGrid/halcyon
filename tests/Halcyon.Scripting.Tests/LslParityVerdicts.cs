// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The verdict lists of the parity guard (<see cref="LslNameParityGuardTests"/>, handoff brief 105 stage 0): the Second Life names Halcyon does not implement. Each name is in exactly one list.
    /// A name that is neither implemented, nor in <see cref="Delayed"/>, nor in <see cref="Planned"/>, nor deprecated in Second Life (Excluded: no work) fails the guard.
    /// </summary>
    internal static class LslParityVerdicts
    {
        /// <summary>
        /// <b>Delayed</b>: the only names allowed to stay missing for good. Each group says which missing subsystem or server feature it needs and what unblocks it.
        /// </summary>
        public static readonly ParityGroup[] Delayed =
        {
            new ParityGroup(
                "Experiences",
                "An experience service: experience keys, the experience key-value database, permission grants, and the experience-gated results of other functions.",
                "A Halcyon experience service (see \"What an experience service would need\" in docs/lsl-coverage.md); a subsystem brief of its own if the owner wants experiences.",
                "llAgentInExperience llCreateKeyValue llDataSizeKeyValue llDeleteKeyValue llGetExperienceDetails llGetExperienceErrorMessage llKeyCountKeyValue " +
                "llKeysKeyValue llReadKeyValue llRequestExperiencePermissions llUpdateKeyValue",
                "ENV_NOT_EXPERIENCE ENV_NO_EXPERIENCE_LAND ENV_NO_EXPERIENCE_PERMISSION SIT_NOT_EXPERIENCE SIT_NO_EXPERIENCE_PERMISSION XP_ERROR_EXPERIENCES_DISABLED " +
                "XP_ERROR_EXPERIENCE_DISABLED XP_ERROR_EXPERIENCE_SUSPENDED XP_ERROR_INVALID_EXPERIENCE XP_ERROR_INVALID_PARAMETERS XP_ERROR_KEY_NOT_FOUND " +
                "XP_ERROR_MATURITY_EXCEEDED XP_ERROR_NONE XP_ERROR_NOT_FOUND XP_ERROR_NOT_PERMITTED XP_ERROR_NOT_PERMITTED_LAND XP_ERROR_NO_EXPERIENCE " +
                "XP_ERROR_QUOTA_EXCEEDED XP_ERROR_REQUEST_PERM_TIMEOUT XP_ERROR_RETRY_UPDATE XP_ERROR_STORAGE_EXCEPTION XP_ERROR_STORE_DISABLED XP_ERROR_THROTTLED " +
                "XP_ERROR_UNKNOWN_ERROR",
                "experience_permissions experience_permissions_denied"),
            new ParityGroup(
                "Company experiences",
                "llOpenFloater works only for a script compiled in a Second Life-company experience.",
                "Delayed with experiences: needs the experience service and a viewer window the grid may open.",
                "llOpenFloater",
                "",
                ""),
            new ParityGroup(
                "Pathfinding",
                "A navigation mesh builder and a path follower (no navmesh, no character controller driven by paths).",
                "A navmesh builder for a region (and a pathfinding character in the physics engine); a subsystem brief of its own.",
                "llCreateCharacter llDeleteCharacter llEvade llExecCharacterCmd llFleeFrom llGetClosestNavPoint llGetStaticPath llNavigateTo llPatrolPoints llPursue " +
                "llUpdateCharacter llWanderWithin",
                "AVOID_CHARACTERS AVOID_DYNAMIC_OBSTACLES AVOID_NONE CHARACTER_ACCOUNT_FOR_SKIPPED_FRAMES CHARACTER_AVOIDANCE_MODE CHARACTER_CMD_JUMP " +
                "CHARACTER_CMD_SMOOTH_STOP CHARACTER_CMD_STOP CHARACTER_DESIRED_SPEED CHARACTER_DESIRED_TURN_SPEED CHARACTER_LENGTH CHARACTER_MAX_ACCEL " +
                "CHARACTER_MAX_DECEL CHARACTER_MAX_SPEED CHARACTER_MAX_TURN_RADIUS CHARACTER_ORIENTATION CHARACTER_RADIUS CHARACTER_STAY_WITHIN_PARCEL CHARACTER_TYPE " +
                "CHARACTER_TYPE_A CHARACTER_TYPE_B CHARACTER_TYPE_C CHARACTER_TYPE_D CHARACTER_TYPE_NONE FORCE_DIRECT_PATH GCNP_RADIUS GCNP_STATIC HORIZONTAL " +
                "PATROL_PAUSE_AT_WAYPOINTS PURSUIT_FUZZ_FACTOR PURSUIT_GOAL_TOLERANCE PURSUIT_INTERCEPT PURSUIT_OFFSET PU_EVADE_HIDDEN PU_EVADE_SPOTTED " +
                "PU_FAILURE_DYNAMIC_PATHFINDING_DISABLED PU_FAILURE_INVALID_GOAL PU_FAILURE_INVALID_START PU_FAILURE_NO_NAVMESH PU_FAILURE_NO_VALID_DESTINATION " +
                "PU_FAILURE_OTHER PU_FAILURE_PARCEL_UNREACHABLE PU_FAILURE_TARGET_GONE PU_FAILURE_UNREACHABLE PU_GOAL_REACHED PU_SLOWDOWN_DISTANCE_REACHED " +
                "REQUIRE_LINE_OF_SIGHT TRAVERSAL_TYPE TRAVERSAL_TYPE_FAST TRAVERSAL_TYPE_NONE TRAVERSAL_TYPE_SLOW VERTICAL WANDER_PAUSE_AT_WAYPOINTS",
                "path_update"),
        };

        /// <summary>
        /// <b>Planned (brief 105 stage 1 and 2)</b>: a temporary state. A name here is not built yet and has a batch that will build it; the group name is the batch (S1-n a stage 1 batch, S2-n a stage 2
        /// subsystem). A batch deletes its group when it lands (the guard fails on a Planned name that is implemented, so the list cannot go stale); a name a batch finds it cannot build moves to
        /// <see cref="Delayed"/> with its reason. <b>Stage 1 and 2 drive this to zero</b> (<see cref="LslNameParityGuardTests.NothingIsPlannedAnyMore"/>, an explicit test that fails until it is empty); when it is
        /// empty, delete this list, the "Planned" state in the guard and the test.
        /// </summary>
        public static readonly ParityGroup[] Planned =
        {
            new ParityGroup(
                "S1-1",
                "Link sound functions, SOUND_* and PRIM_COLLISION_SOUND (and the four sound stubs that shout \"not implemented\": llLoopSoundMaster, llLoopSoundSlave, llPlaySoundSlave, llTriggerSoundLimited)",
                "",
                "llLinkPlaySound llLinkStopSound llLinkSetSoundQueueing llLinkSetSoundRadius llLinkAdjustSoundVolume llLoopSoundMaster llLoopSoundSlave " +
                "llPlaySoundSlave llTriggerSoundLimited",
                "PRIM_COLLISION_SOUND SOUND_LOOP SOUND_PLAY SOUND_SYNC SOUND_TRIGGER",
                ""),
            new ParityGroup(
                "S1-2",
                "The small functions, the remaining Other and Object details constants (and the stubs llCollisionFilter and llGetCenterOfMass)",
                "",
                "llRequestUserKey llIsFriend llGetInventoryAcquireTime llSetAgentRot llMapBeacon llSignRSA llVerifyRSA llGetVisualParams llGetAttachedListFiltered " +
                "llFindNotecardTextCount llFindNotecardTextSync llGetNotecardLineSync llCollisionFilter llGetCenterOfMass",
                "OBJECT_ACCOUNT_LEVEL OBJECT_ANIMATED_COUNT OBJECT_ANIMATED_SLOTS_AVAILABLE OBJECT_ATTACHED_SLOTS_AVAILABLE OBJECT_CREATION_TIME OBJECT_GROUP_TAG " +
                "OBJECT_LINK_NUMBER OBJECT_LOCKED OBJECT_MASS OBJECT_MATERIAL OBJECT_OMEGA OBJECT_PERMS OBJECT_PERMS_COMBINED OBJECT_PRIM_COUNT OBJECT_REZ_TIME " +
                "OBJECT_SCALE OBJECT_SELECT_COUNT OBJECT_SIT_COUNT OBJECT_TEMP_ATTACHED OBJECT_TEXT OBJECT_TEXT_ALPHA OBJECT_TEXT_COLOR OBJECT_TOTAL_INVENTORY_COUNT " +
                "OBJECT_UNKNOWN_DETAIL OBJECT_VOLUME_DETECT AGENT_AUTOMATED AGENT_AUTOPILOT AGENT_BY_LEGACY_NAME AGENT_BY_USERNAME " +
                "AGENT_FLOATING_VIA_SCRIPTED_ATTACHMENT ATTACH_ANY_HUD BEACON_MAP CHANGED_RENDER_MATERIAL CLICK_ACTION_DISABLED CLICK_ACTION_IGNORE DATA_RESERVED_0 " +
                "FILTER_FLAGS FILTER_FLAG_HUDS FILTER_INCLUDE HTTP_ACCEPT HTTP_BODY_TRUNCATED HTTP_EXTENDED_ERROR HTTP_USER_AGENT INVENTORY_SETTING LAND_BRUSH_LARGE " +
                "LAND_BRUSH_MEDIUM LAND_BRUSH_SMALL MASK_COMBINED NAK PASS_ALWAYS PASS_IF_NOT_HANDLED PASS_NEVER PAYMENT_INFO_ON_FILE PAYMENT_INFO_USED " +
                "PERMISSION_PRIVILEGED_LAND_ACCESS PRIM_CLICK_ACTION PRIM_PROJECTOR PRIM_SCULPT_FLAG_ANIMESH PRIM_SCULPT_TYPE_MASK PRIM_SCULPT_TYPE_MESH " +
                "STATUS_DIE_AT_NO_ENTRY VEHICLE_FLAG_BLOCK_INTERFERENCE",
                ""),
            new ParityGroup(
                "S1-3",
                "Camera: llGetCameraAspect, llGetCameraFOV, llWorldPosToHUD",
                "",
                "llGetCameraAspect llGetCameraFOV llWorldPosToHUD",
                "",
                ""),
            new ParityGroup(
                "S1-4",
                "Rez and derez: llRezObjectWithParams, llGetStartString, llDerezObject, llDetectedRezzer, REZ_*, DEREZ_*, OBJECT_REZZER_KEY (SECURITY: derez)",
                "",
                "llRezObjectWithParams llGetStartString llDerezObject llDetectedRezzer",
                "DEREZ_DIE DEREZ_MAKE_TEMP DEREZ_TO_INVENTORY REZ_ACCEL REZ_FLAGS REZ_FLAG_BLOCK_GRAB_OBJECT REZ_FLAG_DIE_ON_COLLIDE REZ_FLAG_DIE_ON_NOENTRY " +
                "REZ_FLAG_NO_COLLIDE_FAMILY REZ_FLAG_NO_COLLIDE_OWNER REZ_FLAG_PHANTOM REZ_FLAG_PHYSICAL REZ_FLAG_TEMP REZ_LOCK_AXES REZ_OMEGA REZ_PARAM " +
                "REZ_PARAM_STRING REZ_POS REZ_ROT REZ_SOUND REZ_SOUND_COLLIDE REZ_VEL OBJECT_REZZER_KEY",
                ""),
            new ParityGroup(
                "S1-5",
                "Parcel and region: PARCEL_DETAILS_*, llSetParcelForSale, llSetGroundTexture and TERRAIN_*, llGetSimStats and SIM_STAT_*",
                "",
                "llSetParcelForSale llSetGroundTexture llGetSimStats",
                "PARCEL_DETAILS_FLAGS PARCEL_DETAILS_LANDING_LOOKAT PARCEL_DETAILS_LANDING_POINT PARCEL_DETAILS_PRIM_CAPACITY PARCEL_DETAILS_PRIM_USED " +
                "PARCEL_DETAILS_SCRIPT_DANGER PARCEL_DETAILS_TP_ROUTING PARCEL_MEDIA_COMMAND_LOOP_SET PARCEL_SALE_AGENT PARCEL_SALE_ERROR_BAD_PARAMS " +
                "PARCEL_SALE_ERROR_INVALID_PRICE PARCEL_SALE_ERROR_IN_ESCROW PARCEL_SALE_ERROR_NO_PARCEL PARCEL_SALE_ERROR_NO_PERMISSIONS PARCEL_SALE_OBJECTS " +
                "PARCEL_SALE_OK PARCEL_SALE_PRICE REGION_FLAG_BLOCK_FLYOVER TP_ROUTING_BLOCKED TP_ROUTING_FREE TP_ROUTING_LANDINGP TERRAIN_DETAIL_1 TERRAIN_DETAIL_2 " +
                "TERRAIN_DETAIL_3 TERRAIN_DETAIL_4 TERRAIN_HEIGHT_RANGE_NE TERRAIN_HEIGHT_RANGE_NW TERRAIN_HEIGHT_RANGE_SE TERRAIN_HEIGHT_RANGE_SW TERRAIN_PBR_OFFSET_1 " +
                "TERRAIN_PBR_OFFSET_2 TERRAIN_PBR_OFFSET_3 TERRAIN_PBR_OFFSET_4 TERRAIN_PBR_ROTATION_1 TERRAIN_PBR_ROTATION_2 TERRAIN_PBR_ROTATION_3 " +
                "TERRAIN_PBR_ROTATION_4 TERRAIN_PBR_SCALE_1 TERRAIN_PBR_SCALE_2 TERRAIN_PBR_SCALE_3 TERRAIN_PBR_SCALE_4 SIM_STAT_ACTIVE_SCRIPT_COUNT " +
                "SIM_STAT_AGENT_COUNT SIM_STAT_AGENT_MS SIM_STAT_AGENT_UPDATES SIM_STAT_AI_MS SIM_STAT_ASSET_DOWNLOADS SIM_STAT_ASSET_UPLOADS " +
                "SIM_STAT_CHILD_AGENT_COUNT SIM_STAT_FRAME_MS SIM_STAT_IMAGE_MS SIM_STAT_IO_PUMP_MS SIM_STAT_NET_MS SIM_STAT_OTHER_MS SIM_STAT_PACKETS_IN " +
                "SIM_STAT_PACKETS_OUT SIM_STAT_PCT_CHARS_STEPPED SIM_STAT_PHYSICS_FPS SIM_STAT_PHYSICS_MS SIM_STAT_PHYSICS_OTHER_MS SIM_STAT_PHYSICS_SHAPE_MS " +
                "SIM_STAT_PHYSICS_STEP_MS SIM_STAT_SCRIPT_EPS SIM_STAT_SCRIPT_MS SIM_STAT_SCRIPT_RUN_PCT SIM_STAT_SLEEP_MS SIM_STAT_SPARE_MS SIM_STAT_UNACKED_BYTES",
                ""),
            new ParityGroup(
                "S1-6",
                "Giving and ownership: llGiveAgentInventory, llTransferOwnership, llTargetedEmail, llTeleportAgent, llTeleportAgentGlobalCoords (SECURITY)",
                "",
                "llGiveAgentInventory llTransferOwnership llTargetedEmail llTeleportAgent llTeleportAgentGlobalCoords",
                "TRANSFER_BAD_OPTS TRANSFER_BAD_ROOT TRANSFER_DEST TRANSFER_FLAGS TRANSFER_FLAG_COPY TRANSFER_FLAG_RESERVED TRANSFER_FLAG_TAKE TRANSFER_NO_ATTACHMENT " +
                "TRANSFER_NO_ITEMS TRANSFER_NO_PERMS TRANSFER_NO_TARGET TRANSFER_OK TRANSFER_THROTTLE TARGETED_EMAIL_OBJECT_OWNER TARGETED_EMAIL_ROOT_CREATOR",
                ""),
            new ParityGroup(
                "S1-7",
                "Environment per agent: llSetAgentEnvironment, llReplaceAgentEnvironment, llReplaceEnvironment, ENV_INVALID_AGENT",
                "",
                "llSetAgentEnvironment llReplaceAgentEnvironment llReplaceEnvironment",
                "ENV_INVALID_AGENT",
                ""),
            new ParityGroup(
                "S1-8",
                "PRIM_REFLECTION_PROBE* (implement if a probe can be stored as an extra parameter; otherwise Delayed with that reason)",
                "",
                "",
                "PRIM_REFLECTION_PROBE PRIM_REFLECTION_PROBE_BOX PRIM_REFLECTION_PROBE_DYNAMIC PRIM_REFLECTION_PROBE_MIRROR",
                ""),
            new ParityGroup(
                "S1-9",
                "Baked layers IMG_USE_BAKED_*",
                "",
                "",
                "IMG_USE_BAKED_AUX1 IMG_USE_BAKED_AUX2 IMG_USE_BAKED_AUX3 IMG_USE_BAKED_EYES IMG_USE_BAKED_HAIR IMG_USE_BAKED_HEAD IMG_USE_BAKED_LEFTARM " +
                "IMG_USE_BAKED_LEFTLEG IMG_USE_BAKED_LOWER IMG_USE_BAKED_SKIRT IMG_USE_BAKED_UPPER",
                ""),
            new ParityGroup(
                "S1-10",
                "Media limits PRIM_MEDIA_MAX_* (small and clean; added by stage 0)",
                "",
                "",
                "PRIM_MEDIA_MAX_HEIGHT_PIXELS PRIM_MEDIA_MAX_URL_LENGTH PRIM_MEDIA_MAX_WHITELIST_COUNT PRIM_MEDIA_MAX_WHITELIST_SIZE PRIM_MEDIA_MAX_WIDTH_PIXELS " +
                "PRIM_MEDIA_PARAM_MAX",
                ""),
            new ParityGroup(
                "S2-1",
                "Linkset data (llLinksetData*, linkset_data, LINKSETDATA_*)",
                "",
                "llLinksetDataAvailable llLinksetDataCountFound llLinksetDataCountKeys llLinksetDataDelete llLinksetDataDeleteFound llLinksetDataDeleteProtected " +
                "llLinksetDataFindKeys llLinksetDataListKeys llLinksetDataRead llLinksetDataReadProtected llLinksetDataReset llLinksetDataWrite " +
                "llLinksetDataWriteProtected",
                "LINKSETDATA_DELETE LINKSETDATA_EMEMORY LINKSETDATA_ENOKEY LINKSETDATA_EPROTECTED LINKSETDATA_MULTIDELETE LINKSETDATA_NOTFOUND LINKSETDATA_NOUPDATE " +
                "LINKSETDATA_OK LINKSETDATA_RESET LINKSETDATA_UPDATE",
                "linkset_data"),
            new ParityGroup(
                "S2-2",
                "Damage and health (llAdjustDamage, llDamage, llDetectedDamage, llGetHealth, llSetDamage which is a stub today, on_damage, on_death, final_damage, DAMAGE_TYPE_*, DAMAGEABLE, COMBAT_*)",
                "",
                "llAdjustDamage llDamage llDetectedDamage llGetHealth llSetDamage",
                "COMBAT_CHANNEL COMBAT_LOG_ID DAMAGEABLE DAMAGE_TYPE_ACID DAMAGE_TYPE_BLUDGEONING DAMAGE_TYPE_COLD DAMAGE_TYPE_ELECTRIC DAMAGE_TYPE_EMOTIONAL " +
                "DAMAGE_TYPE_FIRE DAMAGE_TYPE_FORCE DAMAGE_TYPE_GENERIC DAMAGE_TYPE_IMPACT DAMAGE_TYPE_NECROTIC DAMAGE_TYPE_PIERCING DAMAGE_TYPE_POISON " +
                "DAMAGE_TYPE_PSYCHIC DAMAGE_TYPE_RADIANT DAMAGE_TYPE_SLASHING DAMAGE_TYPE_SONIC OBJECT_DAMAGE OBJECT_DAMAGE_TYPE OBJECT_HEALTH PRIM_DAMAGE PRIM_HEALTH " +
                "REZ_DAMAGE REZ_DAMAGE_TYPE",
                "final_damage on_damage on_death"),
            new ParityGroup(
                "S2-3",
                "Sit flags and scripted sitting (llSetLinkSitFlags, llGetLinkSitFlags, llSitOnLink, PRIM_SIT_FLAGS, SIT_*)",
                "",
                "llGetLinkSitFlags llSetLinkSitFlags llSitOnLink",
                "PRIM_SIT_FLAGS SIT_FLAG_ALLOW_UNSIT SIT_FLAG_NO_COLLIDE SIT_FLAG_SCRIPTED_ONLY SIT_FLAG_SIT_TARGET SIT_INVALID_AGENT SIT_INVALID_LINK " +
                "SIT_INVALID_OBJECT SIT_NO_ACCESS SIT_NO_SIT_TARGET SIT_OK SIT_FLAG_NO_DAMAGE",
                ""),
            new ParityGroup(
                "S2-4",
                "Game controls (game_control, GAME_CONTROL_*, PERMISSION_GAME_CONTROL; four button names exist only in the wiki index)",
                "",
                "",
                "GAME_CONTROL_AXIS_LEFTX GAME_CONTROL_AXIS_LEFTY GAME_CONTROL_AXIS_RIGHTX GAME_CONTROL_AXIS_RIGHTY GAME_CONTROL_AXIS_TRIGGERLEFT " +
                "GAME_CONTROL_AXIS_TRIGGERRIGHT GAME_CONTROL_BUTTON_A GAME_CONTROL_BUTTON_B GAME_CONTROL_BUTTON_BACK GAME_CONTROL_BUTTON_DPAD_DOWN " +
                "GAME_CONTROL_BUTTON_DPAD_LEFT GAME_CONTROL_BUTTON_DPAD_RIGHT GAME_CONTROL_BUTTON_DPAD_UP GAME_CONTROL_BUTTON_GUIDE GAME_CONTROL_BUTTON_LEFTSHOULDER " +
                "GAME_CONTROL_BUTTON_LEFTSTICK GAME_CONTROL_BUTTON_MISC1 GAME_CONTROL_BUTTON_PADDLE1 GAME_CONTROL_BUTTON_PADDLE2 GAME_CONTROL_BUTTON_PADDLE3 " +
                "GAME_CONTROL_BUTTON_PADDLE4 GAME_CONTROL_BUTTON_RIGHTSHOULDER GAME_CONTROL_BUTTON_RIGHTSTICK GAME_CONTROL_BUTTON_START GAME_CONTROL_BUTTON_TOUCHPAD " +
                "GAME_CONTROL_BUTTON_X GAME_CONTROL_BUTTON_Y GAME_CONTROL_BUTTON_EAST GAME_CONTROL_BUTTON_NORTH GAME_CONTROL_BUTTON_SOUTH GAME_CONTROL_BUTTON_WEST " +
                "PERMISSION_GAME_CONTROL",
                "game_control"),
            new ParityGroup(
                "S2-5",
                "Animation overrides (llGetAnimationOverride, llSetAnimationOverride, llResetAnimationOverride: stubs that shout \"not implemented\" today; found by stage 0)",
                "",
                "llGetAnimationOverride llSetAnimationOverride llResetAnimationOverride",
                "",
                ""),
        };
    }
}
