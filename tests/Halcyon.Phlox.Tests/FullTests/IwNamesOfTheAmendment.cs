namespace CompilerTests.FullTests
{
    /// <summary>
    /// The <c>iw</c> functions and <c>IW_</c> constants there are, as of the amendment of 2026-11-24 to ADR phlox/0010 (item 3): <b>no <c>iw</c> name is added from now on</b>, and a new function or
    /// constant takes the <c>hal</c> / <c>HAL_</c> prefix alone. The list is fixed: <c>HalAliases.NoIwNameIsAddedAfterTheFixedList</c> fails on any <c>iw</c> name that is not in it, so a new one is a
    /// decision of the owner's and not an edit of this file. The names go when the <c>iw</c> family is removed (11.0 at the earliest, never in 10.x).
    /// </summary>
    internal static class IwNamesOfTheAmendment
    {
        public static readonly string[] Functions =
        {
            "iwActiveGroup", "iwAvatarName2Key", "iwAvatarOnLink", "iwChar2Int", "iwCheckRezError", "iwClampFloat", "iwClampInt", "iwColorConvert",
            "iwDeliverInventory", "iwDeliverInventoryList", "iwDetectedBot", "iwFormatString", "iwFormatTime", "iwFrandRange", "iwGetAgentData",
            "iwGetAgentList", "iwGetAngularVelocity", "iwGetAppearanceParam", "iwGetLastOwner", "iwGetLinkInventoryCreator", "iwGetLinkInventoryDesc",
            "iwGetLinkInventoryKey", "iwGetLinkInventoryLastOwner", "iwGetLinkInventoryName", "iwGetLinkInventoryNumber",
            "iwGetLinkInventoryPermMask", "iwGetLinkInventoryType", "iwGetLinkNotecardLine", "iwGetLinkNotecardSegment",
            "iwGetLinkNumberOfNotecardLines", "iwGetLocalTime", "iwGetLocalTimeOffset", "iwGetNotecardSegment", "iwGetObjectMassMKS",
            "iwGetWorldBoundingBox", "iwGiveLinkInventory", "iwGiveLinkInventoryList", "iwGiveMoney", "iwGroundSurfaceNormal", "iwGroupEject",
            "iwGroupInvite", "iwHasParcelPowers", "iwInt2Char", "iwIntRand", "iwIntRandRange", "iwIsPlusUser", "iwLinkStandTarget",
            "iwLinkTargetOmega", "iwListIncludesElements", "iwListRemoveDuplicates", "iwListRemoveElements", "iwMakeNotecard", "iwMatchList",
            "iwMatchString", "iwNameToColor", "iwParseString2List", "iwRemoteLoadScriptPin", "iwRemoveLinkInventory", "iwReplaceString",
            "iwRequestAnimationData", "iwReverseList", "iwReverseString", "iwRezAtRoot", "iwRezObject", "iwRezPrim", "iwSHA256String",
            "iwSearchInventory", "iwSearchLinkInventory", "iwSearchLinksByDesc", "iwSearchLinksByName", "iwSetGround", "iwSetWind", "iwStandTarget",
            "iwStartLinkAnimation", "iwStopLinkAnimation", "iwStringCodec", "iwSubStringIndex", "iwTeleportAgent", "iwValidateURL", "iwVerifyType",
            "iwWind",
        };

        public static readonly string[] Constants =
        {
            "IW_APPEARANCE_GENDER", "IW_COLORSPACE_HSL", "IW_COLORSPACE_HSV", "IW_COLORSPACE_RGB", "IW_DELIVER_BADKEY", "IW_DELIVER_ITEM",
            "IW_DELIVER_MUTED", "IW_DELIVER_NONE", "IW_DELIVER_OK", "IW_DELIVER_PERM", "IW_DELIVER_PRIM", "IW_DELIVER_USER", "IW_MATCH_COUNT",
            "IW_MATCH_COUNT_REGEX", "IW_MATCH_EQUAL", "IW_MATCH_HEAD", "IW_MATCH_INCLUDE", "IW_MATCH_REGEX", "IW_MATCH_TAIL",
            "IW_OBJECT_SCRIPT_MEMORY_USED", "IW_POWER_ACCOUNTABLE", "IW_POWER_ALLOW_FLY", "IW_POWER_ALLOW_HOME", "IW_POWER_ALLOW_LANDMARK",
            "IW_POWER_ALLOW_REZ", "IW_POWER_ALLOW_TERRAIN", "IW_POWER_ALLOW_VOICE", "IW_POWER_ASSIGN_ANY", "IW_POWER_ASSIGN_LIMITED",
            "IW_POWER_CHANGE_ABILITIES", "IW_POWER_CHANGE_MEDIA", "IW_POWER_CHAT_JOIN", "IW_POWER_CHAT_MODERATE", "IW_POWER_CREATE_ROLE",
            "IW_POWER_DELETE_ROLE", "IW_POWER_EJECT", "IW_POWER_FIND_PLACES", "IW_POWER_FREEZE_EJECT", "IW_POWER_GROUP_IDENTITY",
            "IW_POWER_GROUP_OPTIONS", "IW_POWER_HOST_EVENT", "IW_POWER_INVITE", "IW_POWER_LANDING_POINT", "IW_POWER_LANDSCAPE_PLANTS",
            "IW_POWER_LAND_DEED", "IW_POWER_LAND_IDENTITY", "IW_POWER_LAND_JOIN", "IW_POWER_LAND_OPTIONS", "IW_POWER_LAND_RELEASE",
            "IW_POWER_LAND_SALE", "IW_POWER_MANAGE_BANNED", "IW_POWER_MANAGE_LAND", "IW_POWER_MANAGE_PASSES", "IW_POWER_NOTICE_RECV",
            "IW_POWER_NOTICE_SEND", "IW_POWER_OBJECT_DEED", "IW_POWER_OBJECT_MOVE", "IW_POWER_OBJECT_RETURN", "IW_POWER_OBJECT_SALE",
            "IW_POWER_PROPOSAL_ADD", "IW_POWER_PROPOSAL_VOTE", "IW_POWER_REMOVE_ANY", "IW_POWER_RETURN_GROUP", "IW_POWER_RETURN_NONGROUP",
            "IW_POWER_ROLE_PROPERTIES", "IW_POWER_TERRAIN_OPTION", "IW_POWER_VISIBLE", "IW_PRIM_ALPHA", "IW_PRIM_PROJECTOR",
            "IW_PRIM_PROJECTOR_AMBIENCE", "IW_PRIM_PROJECTOR_ENABLED", "IW_PRIM_PROJECTOR_FOCUS", "IW_PRIM_PROJECTOR_FOV",
            "IW_PRIM_PROJECTOR_TEXTURE", "IW_REMOTELOAD_BAD_PIN", "IW_REMOTELOAD_FAILURE", "IW_REMOTELOAD_NO_PIN", "IW_REMOTELOAD_SUCCESS",
            "IW_REZ_NOT_PERMITTED", "IW_REZ_NO_LAND_PARCEL", "IW_REZ_OK", "IW_REZ_PARCEL_LAND_IMPACT", "IW_REZ_REGION_LAND_IMPACT",
            "IW_REZ_REGION_SCENIC", "IW_SUCCESS",
        };
    }
}
