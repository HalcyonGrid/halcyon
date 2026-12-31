//start_unprocessed_text
/*key gAvatar;

default
{
    state_entry()
    {
        llSitTarget(<0.0, 0.0, 0.5>, ZERO_ROTATION);
        llListen(5, "", llGetOwner(), "");
        llOwnerSay("touch: ask the toucher. on /5: sit, hold, free, only, anyone, unsit, flags");
    }

    touch_start(integer n)
    {
        gAvatar = llDetectedKey(0);
        llRequestPermissions(gAvatar, HAL_PERMISSION_FORCE_SIT);
    }

    run_time_permissions(integer p)
    {
        llOwnerSay("run_time_permissions " + (string)p);
    }

    listen(integer c, string name, key id, string m)
    {
        if (m == "sit") llOwnerSay("llSitOnLink: " + (string)llSitOnLink(gAvatar, LINK_THIS));
        else if (m == "hold") llSetLinkSitFlags(LINK_THIS, 0);
        else if (m == "free") llSetLinkSitFlags(LINK_THIS, SIT_FLAG_ALLOW_UNSIT);
        else if (m == "only") llSetLinkSitFlags(LINK_THIS, SIT_FLAG_ALLOW_UNSIT | SIT_FLAG_SCRIPTED_ONLY);
        else if (m == "anyone") llSetLinkSitFlags(LINK_THIS, SIT_FLAG_ALLOW_UNSIT);
        else if (m == "unsit") llUnSit(gAvatar);
        else if (m == "flags") llOwnerSay("flags " + (string)llGetLinkSitFlags(LINK_THIS));
    }
}*/
//end_unprocessed_text
//nfo_preprocessor_version 0
//program_version Firestorm-private 7.4.0.263452042 - Test User
//last_compiled 12/13/2026 17:16:50
//mono




key gAvatar;

default
{
    state_entry()
    {
        llSitTarget(<0.0, 0.0, 0.5>, ZERO_ROTATION);
        llListen(5, "", llGetOwner(), "");
        llOwnerSay("touch: ask the toucher. on /5: sit, hold, free, only, anyone, unsit, flags");
    }

    touch_start(integer n)
    {
        gAvatar = llDetectedKey(0);
        llRequestPermissions(gAvatar, HAL_PERMISSION_FORCE_SIT);
    }

    run_time_permissions(integer p)
    {
        llOwnerSay("run_time_permissions " + (string)p);
    }

    listen(integer c, string name, key id, string m)
    {
        if (m == "sit") llOwnerSay("llSitOnLink: " + (string)llSitOnLink(gAvatar, LINK_THIS));
        else if (m == "hold") llSetLinkSitFlags(LINK_THIS, 0);
        else if (m == "free") llSetLinkSitFlags(LINK_THIS, SIT_FLAG_ALLOW_UNSIT);
        else if (m == "only") llSetLinkSitFlags(LINK_THIS, SIT_FLAG_ALLOW_UNSIT | SIT_FLAG_SCRIPTED_ONLY);
        else if (m == "anyone") llSetLinkSitFlags(LINK_THIS, SIT_FLAG_ALLOW_UNSIT);
        else if (m == "unsit") llUnSit(gAvatar);
        else if (m == "flags") llOwnerSay("flags " + (string)llGetLinkSitFlags(LINK_THIS));
    }
}
