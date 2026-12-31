// Motion control (map lab region 0c, "Map Lab Motion"): the one switch for everything that moves in this region: the bots, the vehicles and the physical prims.
// Touch it (a dialog), or say on channel 7120 (as the owner):
//   pause    every moving object stops where it is and holds there: the bots stand (a flying bot hovers), the vehicles brake and hold their height, the physical prims hold their place
//   resume   they go on along their courses from where they are
//   home     every object goes to its home and starts its course again (what an object does by itself when it is lost)
//   report   every object says where it is and what it is doing; this object lists them, with the count of each kind (it takes four seconds)
// How it works: this object says the command to every moving object at once (llRegionSay on channel -71200); each answers a report to this object (llRegionSayTo, channel -71201). An object that has just
// started (a script reset, a region restart) asks here on -71201 how things stand, and is told to pause if everything is paused. Only the object's owner is obeyed, both ways.
// Nothing here moves, and it does nothing by itself: no timer runs unless a report is being collected.

integer CHANNEL = 7120;
integer CONTROL_CHANNEL = -71200;
integer REPORT_CHANNEL = -71201;
float COLLECT_SECONDS = 4.0;

integer paused;
integer collecting;
list reports;

ShowStatus()
{
    string text = "Motion control: running";
    if (paused)
        text = "Motion control: PAUSED";
    llSetText(text + "\nTouch, or say /" + (string)CHANNEL + " pause | resume | home | report", <1.0, 1.0, 0.6>, 1.0);
}

Say(string text)
{
    llOwnerSay(text);
}

// The report an object sent, made readable: "name (kind): state, at <x, y, z>, where it is on its course, how often it went home".
string Readable(string entry)
{
    list f = llParseString2List(entry, ["|"], []);
    vector at = (vector)llList2String(f, 4);
    return llList2String(f, 1) + " (" + llList2String(f, 2) + "): " + llList2String(f, 3) + ", at <" + (string)((integer)at.x) + ", " + (string)((integer)at.y) + ", " + (string)((integer)at.z) + ">, "
        + llList2String(f, 5) + ", " + llList2String(f, 6);
}

// How many of the reports are of each group, by the kind each says.
Summary()
{
    integer bots;
    integer vehicles;
    integer physical;
    integer n = llGetListLength(reports);
    integer i;
    for (i = 0; i < n; ++i)
    {
        string kind = llList2String(llParseString2List(llList2String(reports, i), ["|"], []), 2);
        if (llSubStringIndex(kind, "bot ") == 0)
            ++bots;
        else if (kind == "airplane" || kind == "balloon" || kind == "car" || kind == "hovercraft")
            ++vehicles;
        else
            ++physical;
    }
    Say("Motion: " + (string)n + " moving objects report: " + (string)bots + " bots, " + (string)vehicles + " vehicles, " + (string)physical + " physical prims.");
}

Finish()
{
    collecting = FALSE;
    llSetTimerEvent(0.0);
    reports = llListSort(reports, 1, TRUE);
    integer n = llGetListLength(reports);
    integer i;
    Summary();
    for (i = 0; i < n; ++i)
        Say(Readable(llList2String(reports, i)));
}

Command(string text)
{
    string command = llToLower(llStringTrim(text, STRING_TRIM));
    if (command == "pause" || command == "resume" || command == "home")
    {
        paused = (command == "pause") || (paused && command == "home");
        llRegionSay(CONTROL_CHANNEL, command);
        ShowStatus();
        Say("Motion: " + command + " sent to every moving object.");
    }
    else if (command == "report")
    {
        reports = [];
        collecting = TRUE;
        llRegionSay(CONTROL_CHANNEL, "report");
        llSetTimerEvent(COLLECT_SECONDS);
        Say("Motion: asked every moving object to report; the list follows in " + (string)((integer)COLLECT_SECONDS) + " s.");
    }
    else
        Say("Say /" + (string)CHANNEL + " pause | resume | home | report");
}

default
{
    state_entry()
    {
        llListen(CHANNEL, "", NULL_KEY, "");
        llListen(REPORT_CHANNEL, "", NULL_KEY, "");
        paused = FALSE;
        ShowStatus();
    }

    on_rez(integer start)
    {
        llResetScript();
    }

    touch_start(integer total)
    {
        key toucher = llDetectedKey(0);
        if (toucher != llGetOwner())
            return;
        llDialog(toucher, "Motion control: everything that moves in this region. Now " + (string)(paused) + " (1 is paused).", ["pause", "resume", "report", "home"], CHANNEL);
    }

    listen(integer channel, string name, key id, string message)
    {
        if (llGetOwnerKey(id) != llGetOwner())
            return;
        if (channel == CHANNEL)
            Command(message);
        else if (channel == REPORT_CHANNEL)
        {
            if (message == "ask")
            {
                if (paused)
                    llRegionSay(CONTROL_CHANNEL, "pause");
            }
            else if (collecting && llSubStringIndex(message, "report|") == 0)
                reports += [message];
        }
    }

    timer()
    {
        Finish();
    }
}
