// A paged dialog menu over inventory items, with a listener that times out.
integer PAGE_SIZE = 9;
integer gChannel;
integer gListener;
integer gPage;
key gUser = NULL_KEY;
list gItems;

list buttons(integer page)
{
    list out = [];
    integer start = page * PAGE_SIZE;
    integer end = start + PAGE_SIZE - 1;
    integer count = llGetListLength(gItems);
    if (end >= count) end = count - 1;
    if (start > 0) out += ["<< Prev"];
    out += llList2List(gItems, start, end);
    if (end < count - 1) out += ["Next >>"];
    return out;
}

closeMenu()
{
    if (gListener) llListenRemove(gListener);
    gListener = 0;
    gUser = NULL_KEY;
    llSetTimerEvent(0.0);
}

openMenu(key user)
{
    closeMenu();
    gUser = user;
    gChannel = -1 - (integer)llFrand(1000000.0);
    gListener = llListen(gChannel, "", user, "");
    llDialog(user, "Page " + (string)(gPage + 1) + ": choose an item", buttons(gPage), gChannel);
    llSetTimerEvent(60.0);
}

refresh()
{
    gItems = [];
    integer n = llGetInventoryNumber(INVENTORY_ALL);
    integer i;
    for (i = 0; i < n; ++i)
    {
        string name = llGetInventoryName(INVENTORY_ALL, i);
        if (name != llGetScriptName())
            gItems += [llGetSubString(name, 0, 23)];
    }
}

default
{
    state_entry()
    {
        refresh();
    }

    changed(integer change)
    {
        if (change & CHANGED_INVENTORY) refresh();
        if (change & (CHANGED_OWNER | CHANGED_REGION_START)) llResetScript();
    }

    touch_start(integer total)
    {
        gPage = 0;
        openMenu(llDetectedKey(0));
    }

    listen(integer channel, string name, key id, string message)
    {
        if (message == "Next >>") { ++gPage; openMenu(id); return; }
        if (message == "<< Prev") { --gPage; openMenu(id); return; }
        integer index = llListFindList(gItems, [message]);
        if (index != -1)
        {
            llGiveInventory(id, llList2String(gItems, index));
            llRegionSayTo(id, 0, "Here is " + message);
        }
        closeMenu();
    }

    timer()
    {
        if (gUser != NULL_KEY) llRegionSayTo(gUser, 0, "Menu timed out.");
        closeMenu();
    }
}
