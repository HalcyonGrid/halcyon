// The reflection probe, baked layer and media constants: the reflection probe parameter and its flags, the eleven baked layer texture ids and the media limits.
list gProbe;
string gLayer;
integer gMediaLimit;

default
{
    state_entry()
    {
        llSetPrimitiveParams([PRIM_REFLECTION_PROBE, TRUE, 0.5, 10.0, PRIM_REFLECTION_PROBE_BOX | PRIM_REFLECTION_PROBE_DYNAMIC | PRIM_REFLECTION_PROBE_MIRROR]);
        gProbe = llGetPrimitiveParams([PRIM_REFLECTION_PROBE]);
        llSetTexture(IMG_USE_BAKED_HEAD, 0);
        llSetPrimitiveParams([PRIM_TEXTURE, 1, IMG_USE_BAKED_UPPER, <1.0, 1.0, 0.0>, <0.0, 0.0, 0.0>, 0.0]);
        llSetLinkTexture(LINK_THIS, IMG_USE_BAKED_AUX3, 2);
        gLayer = llGetTexture(0);
        if (gLayer == IMG_USE_BAKED_HEAD)
            llOwnerSay("head layer: " + IMG_USE_BAKED_EYES + IMG_USE_BAKED_HAIR + IMG_USE_BAKED_SKIRT + IMG_USE_BAKED_LOWER + IMG_USE_BAKED_LEFTARM + IMG_USE_BAKED_LEFTLEG + IMG_USE_BAKED_AUX1 + IMG_USE_BAKED_AUX2);
        gMediaLimit = PRIM_MEDIA_MAX_WIDTH_PIXELS * PRIM_MEDIA_MAX_HEIGHT_PIXELS;
        string url = "http://example.org/";
        if (llStringLength(url) <= PRIM_MEDIA_MAX_URL_LENGTH)
            llSetPrimMediaParams(0, [PRIM_MEDIA_CURRENT_URL, url, PRIM_MEDIA_WIDTH_PIXELS, PRIM_MEDIA_MAX_WIDTH_PIXELS, PRIM_MEDIA_HEIGHT_PIXELS, PRIM_MEDIA_MAX_HEIGHT_PIXELS]);
        list whitelist = [];
        if (llGetListLength(whitelist) < PRIM_MEDIA_MAX_WHITELIST_COUNT && llStringLength(llDumpList2String(whitelist, ",")) < PRIM_MEDIA_MAX_WHITELIST_SIZE)
            llSetPrimMediaParams(0, [PRIM_MEDIA_WHITELIST, llDumpList2String(whitelist, ",")]);
        if (PRIM_MEDIA_PARAM_MAX == PRIM_MEDIA_PERMS_CONTROL)
            llOwnerSay("last parameter");
    }
}
