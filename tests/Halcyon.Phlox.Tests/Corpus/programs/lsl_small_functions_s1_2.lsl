// The small functions and constants of brief 105 batch S1-2, each used once: the table indexes llGetVisualParams to llFindNotecardTextCount (595 to 605), the Second Life values of ESTATE_ACCESS_*, TOUCH_INVALID_FACE and the new constants are part of the compiled script.
list gList;
integer gInt;
string gString;
key gKey;

default
{
    state_entry()
    {
        gList = llGetVisualParams(llGetOwner(), [33, "male", 692]);
        gList = llGetAttachedListFiltered(llGetOwner(), [FILTER_INCLUDE, ATTACH_RHAND, FILTER_FLAGS, FILTER_FLAG_HUDS, FILTER_INCLUDE, ATTACH_ANY_HUD]);
        gKey = llRequestUserKey("First Last");
        gInt = llIsFriend(llGetOwner());
        llSetAgentRot(ZERO_ROTATION, 0);
        llMapBeacon("Region", <128.0, 128.0, 30.0>, [BEACON_MAP, TRUE, TRUE]);
        gString = llSignRSA("-----BEGIN RSA PRIVATE KEY-----AAAA-----END RSA PRIVATE KEY-----", "message", "sha256");
        gInt = llVerifyRSA("-----BEGIN PUBLIC KEY-----AAAA-----END PUBLIC KEY-----", "message", gString, "sha1");
        gString = llGetNotecardLineSync("card", 0);
        if (gString == NAK || gString == EOF) gString = "";
        gList = llFindNotecardTextSync("card", "[[:digit:]]+", 0, 8, []);
        gKey = llFindNotecardTextCount("card", "(?i)cat", []);
        llCollisionFilter("name", NULL_KEY, FALSE);
        llModifyLand(LAND_RAISE, LAND_BRUSH_LARGE);
        gString = llXorBase64StringsCorrect("QUJD", "AQ==");
        llManageEstateAccess(ESTATE_ACCESS_BANNED_AGENT_ADD, llGetOwner());
        llSetPrimitiveParams([PRIM_CLICK_ACTION, CLICK_ACTION_IGNORE]);
        gList = llGetObjectDetails(llGetKey(), [OBJECT_PERMS, OBJECT_TEXT_COLOR, OBJECT_MASS, OBJECT_REZ_TIME, OBJECT_UNKNOWN_DETAIL, OBJECT_VOLUME_DETECT, OBJECT_ACCOUNT_LEVEL]);
        gInt = llDetectedTouchFace(0) == TOUCH_INVALID_FACE;
        gInt = PAYMENT_INFO_ON_FILE | PAYMENT_INFO_USED | DATA_RESERVED_0 | INVENTORY_SETTING;
        gList = [llGetCenterOfMass()];
    }
}
