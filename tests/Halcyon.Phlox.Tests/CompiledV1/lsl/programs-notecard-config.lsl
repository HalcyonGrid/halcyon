// Reads key=value configuration from a notecard with dataserver events.
string CARD = "config";
integer gLine;
key gQuery;
list gKeys;
list gValues;

string trim(string s)
{
    return llStringTrim(s, STRING_TRIM);
}

setting(string name, string value)
{
    integer at = llListFindList(gKeys, [name]);
    if (at == -1)
    {
        gKeys += name;
        gValues += value;
    }
    else gValues = llListReplaceList(gValues, [value], at, at);
}

string get(string name, string fallback)
{
    integer at = llListFindList(gKeys, [name]);
    if (at == -1) return fallback;
    return llList2String(gValues, at);
}

default
{
    state_entry()
    {
        if (llGetInventoryType(CARD) != INVENTORY_NOTECARD)
        {
            llOwnerSay("Missing notecard '" + CARD + "'");
            return;
        }
        gLine = 0;
        gQuery = llGetNotecardLine(CARD, gLine);
    }

    dataserver(key query, string data)
    {
        if (query != gQuery) return;
        if (data == EOF)
        {
            state running;
        }
        data = trim(data);
        if (data != "" && llGetSubString(data, 0, 0) != "#")
        {
            integer eq = llSubStringIndex(data, "=");
            if (eq > 0)
                setting(llToLower(trim(llGetSubString(data, 0, eq - 1))), trim(llGetSubString(data, eq + 1, -1)));
        }
        gQuery = llGetNotecardLine(CARD, ++gLine);
    }

    changed(integer c)
    {
        if (c & CHANGED_INVENTORY) llResetScript();
    }
}

state running
{
    state_entry()
    {
        llSetText(get("title", "Untitled"), (vector)get("color", "<1,1,1>"), (float)get("alpha", "1.0"));
        llSetTimerEvent((float)get("interval", "30"));
    }

    timer()
    {
        llRegionSay((integer)get("channel", "-42"), get("message", "ping"));
    }

    changed(integer c)
    {
        if (c & CHANGED_INVENTORY) llResetScript();
    }
}
