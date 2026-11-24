// A list of strings with a key among them, grown and cut by events.
key gOwner;
list gNames = ["ann", "bob"];
list gSeen;
integer gCount;

default
{
    state_entry()
    {
        gOwner = llGetOwner();
        gNames += gOwner;
        gNames += ["cy", 3, 2.5, <1.0, 2.0, 3.0>];
        gSeen = llList2List(gNames, 0, 1);
        llOwnerSay("names " + llDumpList2String(gNames, "|") + " length " + (string)llGetListLength(gNames));
    }

    link_message(integer sender, integer num, string str, key id)
    {
        gSeen += [str, id];
        gNames = llDeleteSubList(gNames, 0, 0);
        gCount += num;
        if (llList2Key(gSeen, -1) == id)
        {
            llOwnerSay("same key " + (string)llList2Key(gSeen, -1));
        }
        llOwnerSay("seen " + llList2CSV(gSeen) + " first " + llList2String(gNames, 0));
    }

    touch_start(integer n)
    {
        gNames = llListInsertList(gNames, [llDetectedKey(0)], 1);
        llOwnerSay("now " + (string)llGetListLength(gNames) + " entries, owner at " + (string)llListFindList(gNames, [gOwner]));
    }
}
