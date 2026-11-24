// Keys put into lists by the script, taken out again and compared; a string that looks like a key stays a string.
key gOwner;
list gKeys;
list gTexts;

default
{
    state_entry()
    {
        gOwner = llGetOwner();
        gKeys = [gOwner, llGetKey()];
        gKeys += (key)"44444444-4444-4444-4444-444444444444";
        gTexts = ["55555555-5555-5555-5555-555555555555", (string)gOwner];
        gTexts += gKeys;
        llOwnerSay("keys " + llList2CSV(gKeys));
        llOwnerSay("types " + (string)llGetListEntryType(gKeys, 0) + " " + (string)llGetListEntryType(gTexts, 0));
    }

    touch_start(integer n)
    {
        key who = llDetectedKey(0);
        gKeys = gKeys + who;
        gTexts = (list)who + gTexts;
        if (llList2Key(gKeys, -1) == who)
        {
            llOwnerSay("toucher is last: " + (string)llList2Key(gKeys, -1));
        }
        llOwnerSay("count " + (string)llGetListLength(gKeys) + " " + (string)llGetListLength(gTexts));
    }
}
