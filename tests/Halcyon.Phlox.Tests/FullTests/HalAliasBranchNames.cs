namespace CompilerTests.FullTests
{
    /// <summary>
    /// The names the owner's 2018 branch <c>phlox/hal_prefixes</c> ("iw* to hal* with aliasing for the former") gave the
    /// Halcyon-specific functions and constants, taken from its Defaults.cs and DefaultConstants.cs (its funcs.txt has the
    /// one typo halIntRange for halIntRandRange). ADR phlox/0010 adopts them as compiler aliases; the tests check that every
    /// one of these names works, that each resolves to the same entry as its <c>iw</c> original and that no <c>hal</c> name
    /// exists that the branch did not have.
    /// </summary>
    internal static class HalAliasBranchNames
    {
        public static readonly string[] Functions =
        {
            "halActiveGroup", "halAvatarName2Key", "halAvatarOnLink", "halChar2Int", "halCheckRezError",
            "halClampFloat", "halClampInt", "halColorConvert", "halDeliverInventory", "halDeliverInventoryList",
            "halDetectedBot", "halFormatString", "halFormatTime", "halFrandRange", "halGetAgentData",
            "halGetAgentList", "halGetAngularVelocity", "halGetAppearanceParam", "halGetLastOwner",
            "halGetLinkInventoryCreator", "halGetLinkInventoryDesc", "halGetLinkInventoryKey",
            "halGetLinkInventoryLastOwner", "halGetLinkInventoryName", "halGetLinkInventoryNumber",
            "halGetLinkInventoryPermMask", "halGetLinkInventoryType", "halGetLinkNotecardLine",
            "halGetLinkNotecardSegment", "halGetLinkNumberOfNotecardLines", "halGetLocalTime",
            "halGetLocalTimeOffset", "halGetNotecardSegment", "halGetObjectMassMKS", "halGetWorldBoundingBox",
            "halGiveLinkInventory", "halGiveLinkInventoryList", "halGiveMoney", "halGroundSurfaceNormal",
            "halGroupEject", "halGroupInvite", "halHasParcelPowers", "halInt2Char", "halIntRand", "halIntRandRange",
            "halIsPlusUser", "halLinkStandTarget", "halLinkTargetOmega", "halListIncludesElements",
            "halListRemoveDuplicates", "halListRemoveElements", "halMakeNotecard", "halMatchList", "halMatchString",
            "halNameToColor", "halParseString2List", "halRemoteLoadScriptPin", "halRemoveLinkInventory",
            "halReplaceString", "halRequestAnimationData", "halReverseList", "halReverseString", "halRezAtRoot",
            "halRezObject", "halRezPrim", "halSHA256String", "halSearchInventory", "halSearchLinkInventory",
            "halSearchLinksByDesc", "halSearchLinksByName", "halSetGround", "halSetWind", "halStandTarget",
            "halStartLinkAnimation", "halStopLinkAnimation", "halStringCodec", "halSubStringIndex",
            "halTeleportAgent", "halValidateURL", "halVerifyType", "halWind",
        };

        public static readonly string[] Constants =
        {
            "HAL_APPEARANCE_GENDER", "HAL_COLORSPACE_HSL", "HAL_COLORSPACE_HSV", "HAL_COLORSPACE_RGB",
            "HAL_DELIVER_BADKEY", "HAL_DELIVER_ITEM", "HAL_DELIVER_MUTED", "HAL_DELIVER_NONE", "HAL_DELIVER_OK",
            "HAL_DELIVER_PERM", "HAL_DELIVER_PRIM", "HAL_DELIVER_USER", "HAL_MATCH_COUNT", "HAL_MATCH_COUNT_REGEX",
            "HAL_MATCH_EQUAL", "HAL_MATCH_HEAD", "HAL_MATCH_INCLUDE", "HAL_MATCH_REGEX", "HAL_MATCH_TAIL",
            "HAL_OBJECT_SCRIPT_MEMORY_USED", "HAL_POWER_ACCOUNTABLE", "HAL_POWER_ALLOW_FLY", "HAL_POWER_ALLOW_HOME",
            "HAL_POWER_ALLOW_LANDMARK", "HAL_POWER_ALLOW_REZ", "HAL_POWER_ALLOW_TERRAIN", "HAL_POWER_ALLOW_VOICE",
            "HAL_POWER_ASSIGN_ANY", "HAL_POWER_ASSIGN_LIMITED", "HAL_POWER_CHANGE_ABILITIES",
            "HAL_POWER_CHANGE_MEDIA", "HAL_POWER_CHAT_JOIN", "HAL_POWER_CHAT_MODERATE", "HAL_POWER_CREATE_ROLE",
            "HAL_POWER_DELETE_ROLE", "HAL_POWER_EJECT", "HAL_POWER_FIND_PLACES", "HAL_POWER_FREEZE_EJECT",
            "HAL_POWER_GROUP_IDENTITY", "HAL_POWER_GROUP_OPTIONS", "HAL_POWER_HOST_EVENT", "HAL_POWER_INVITE",
            "HAL_POWER_LAND_DEED", "HAL_POWER_LAND_IDENTITY", "HAL_POWER_LANDING_POINT", "HAL_POWER_LAND_JOIN",
            "HAL_POWER_LAND_OPTIONS", "HAL_POWER_LAND_RELEASE", "HAL_POWER_LAND_SALE", "HAL_POWER_LANDSCAPE_PLANTS",
            "HAL_POWER_MANAGE_BANNED", "HAL_POWER_MANAGE_LAND", "HAL_POWER_MANAGE_PASSES", "HAL_POWER_NOTICE_RECV",
            "HAL_POWER_NOTICE_SEND", "HAL_POWER_OBJECT_DEED", "HAL_POWER_OBJECT_MOVE", "HAL_POWER_OBJECT_RETURN",
            "HAL_POWER_OBJECT_SALE", "HAL_POWER_PROPOSAL_ADD", "HAL_POWER_PROPOSAL_VOTE", "HAL_POWER_REMOVE_ANY",
            "HAL_POWER_RETURN_GROUP", "HAL_POWER_RETURN_NONGROUP", "HAL_POWER_ROLE_PROPERTIES",
            "HAL_POWER_TERRAIN_OPTION", "HAL_POWER_VISIBLE", "HAL_PRIM_ALPHA", "HAL_PRIM_PROJECTOR",
            "HAL_PRIM_PROJECTOR_AMBIENCE", "HAL_PRIM_PROJECTOR_ENABLED", "HAL_PRIM_PROJECTOR_FOCUS",
            "HAL_PRIM_PROJECTOR_FOV", "HAL_PRIM_PROJECTOR_TEXTURE", "HAL_REMOTELOAD_BAD_PIN",
            "HAL_REMOTELOAD_FAILURE", "HAL_REMOTELOAD_NO_PIN", "HAL_REMOTELOAD_SUCCESS", "HAL_REZ_NO_LAND_PARCEL",
            "HAL_REZ_NOT_PERMITTED", "HAL_REZ_OK", "HAL_REZ_PARCEL_LAND_IMPACT", "HAL_REZ_REGION_LAND_IMPACT",
            "HAL_REZ_REGION_SCENIC", "HAL_SUCCESS",
        };
    }
}
