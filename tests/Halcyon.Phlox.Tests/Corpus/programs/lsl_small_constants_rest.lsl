// The constants brief 123 item B1 added (the second half of the small functions): the agent and sensor flags, the lock and selection counts, the combined mask, the render material change, the projector and mesh sculpt, the vehicle flag and the http options.
integer gInfo;
integer gLocked;
integer gSelected;
integer gMask;
list gProjector;
list gSculpt;
key gRequest;

default
{
    state_entry()
    {
        gInfo = llGetAgentInfo(llGetOwner()) & (AGENT_AUTOMATED | AGENT_AUTOPILOT);
        gLocked = (integer)llList2String(llGetObjectDetails(llGetKey(), [OBJECT_LOCKED]), 0);
        gSelected = (integer)llList2String(llGetObjectDetails(llGetKey(), [OBJECT_SELECT_COUNT]), 0);
        gMask = llGetObjectPermMask(MASK_OWNER | MASK_COMBINED);
        llSensor("Ann", NULL_KEY, AGENT_BY_USERNAME | AGENT_BY_LEGACY_NAME, 10.0, PI);
        llSetPrimitiveParams([PRIM_PROJECTOR, "texture", 1.5, 0.1, 0.0]);
        gProjector = llGetPrimitiveParams([PRIM_PROJECTOR]);
        llSetPrimitiveParams([PRIM_TYPE, PRIM_TYPE_SCULPT, "sculpt", PRIM_SCULPT_TYPE_MESH | PRIM_SCULPT_FLAG_ANIMESH]);
        gSculpt = llGetPrimitiveParams([PRIM_TYPE]);
        llSetVehicleFlags(VEHICLE_FLAG_BLOCK_INTERFERENCE);
        gRequest = llHTTPRequest("https://example.com/", [HTTP_ACCEPT, "application/json", HTTP_USER_AGENT, "Demo/1", HTTP_EXTENDED_ERROR, TRUE], "");
    }

    http_response(key request, integer status, list metadata, string body)
    {
        if (llListFindList(metadata, [HTTP_BODY_TRUNCATED]) != -1)
            llOwnerSay("cut at " + llList2String(metadata, llListFindList(metadata, [HTTP_BODY_TRUNCATED]) + 1));
    }

    changed(integer change)
    {
        if (change & CHANGED_RENDER_MATERIAL)
            llOwnerSay("material changed");
        if (PRIM_SCULPT_TYPE_MASK == 7)
            llOwnerSay("mask");
    }
}
