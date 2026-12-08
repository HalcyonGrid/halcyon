// Motion bots (map lab region 0c, "Map Lab Motion"): makes six bots, owned by this object's owner and wearing the owner's appearance (no outfit is named, as the bot partner of the walk field does), and keeps
// them moving all the time: two walk loops on the ground (over the hill, so their altitude changes) and four fly loops (botSetNavigationPoints with BOT_TRAVELMODE_FLY, BOT_MOVEMENT_FLAG_FOLLOW_INDEFINITELY)
// through waypoints that climb and descend between 40 m and 200 m. Bots are avatars: the map change notices do not cover them; they are here for a region that has avatars in the air as well as prims.
// The bots and their courses are in the "bots" notecard (generated with the region): a line "bot <first name> <last name> <walk or fly>", then its waypoints "<x, y, z>" in region metres, one per line; lines that
// start with # are comments. Every bot starts on the ground below its first waypoint and flies or walks from there.
// Bots do not survive a region restart and this script keeps no key: every two seconds it asks the region which of its bots exist (botGetAllMyBotsInRegion, by name) and makes the ones that are missing, one
// at a time. A reset of this script, or a region start, never makes a duplicate: it finds the bots it made and gives them their course again. If a bot is lost (outside the region's edge margin, below the
// ground, far from its course, or not moved for 150 s) it is put back at the start of its course (botTeleportTo) and sent again.
// If botCreateBot is refused (the usual cause: its owner has no stored appearance, so Test User must have logged in once; or the name is a registered user's; or the region's bot limit) the reason goes to the owner
// as a script error and this script says so in its hover text and tries again every 30 s.
// Control: the "Motion control" object says pause, resume, home or report to every moving object (region say, channel -71200); a restarting object asks it how things stand (channel -71201).
// Timer: 2 s.

integer CONTROL_CHANNEL = -71200;
integer REPORT_CHANNEL = -71201;
float TICK = 2.0;
float EDGE = 5.0;
float LOST_SECONDS = 150.0;
float RETRY_SECONDS = 30.0;

// The bots: one entry in each of these lists for each bot, in the order of the notecard.
list names;
list modes;
list pts;
list lastPos;
list lastMoved;
list navigated;
list homings;

integer paused;
integer loaded;
integer counting;
integer lines;
integer line;
key request;
float retryAt;
string problem;

integer Total()
{
    return llGetListLength(names);
}

ParseLine(string text)
{
    text = llStringTrim(text, STRING_TRIM);
    if (text == "" || llGetSubString(text, 0, 0) == "#")
        return;
    if (llSubStringIndex(text, "bot ") == 0)
    {
        list p = llParseString2List(text, [" "], []);
        if (llGetListLength(p) >= 4)
        {
            names += [llList2String(p, 1) + " " + llList2String(p, 2)];
            modes += [llToLower(llList2String(p, 3))];
            lastPos += [ZERO_VECTOR];
            lastMoved += [0.0];
            navigated += [FALSE];
            homings += [0];
        }
        return;
    }
    if (llGetSubString(text, 0, 0) == "<" && Total() > 0)
        pts += [Total() - 1, (vector)text];
}

// The waypoints of bot i, in order.
list Course(integer i)
{
    list result;
    integer n = llGetListLength(pts);
    integer k;
    for (k = 0; k < n; k += 2)
    {
        if (llList2Integer(pts, k) == i)
            result += [llList2Vector(pts, k + 1)];
    }
    return result;
}

// Where bot i starts: on the ground below its first waypoint, 1 m up (the height a standing bot's centre is at).
vector StartPosition(integer i)
{
    vector first = llList2Vector(Course(i), 0);
    vector me = llGetPos();
    return <first.x, first.y, llGround(<first.x - me.x, first.y - me.y, 0.0>) + 1.0>;
}

// The key of the bot of this name among those the region says are this owner's, or the null key.
key Find(list mine, string full)
{
    integer n = llGetListLength(mine);
    integer k;
    for (k = 0; k < n; ++k)
    {
        string bot = llList2String(mine, k);
        if (llToLower(botGetName(bot)) == llToLower(full))
            return (key)bot;
    }
    return NULL_KEY;
}

Navigate(key bot, integer i)
{
    list course = Course(i);
    integer n = llGetListLength(course);
    integer mode = BOT_TRAVELMODE_WALK;
    float stuck = 60.0;
    if (llList2String(modes, i) == "fly")
    {
        mode = BOT_TRAVELMODE_FLY;
        stuck = 120.0;
    }
    list travel;
    integer k;
    for (k = 0; k < n; ++k)
        travel += [mode];
    botSetNavigationPoints(bot, course, travel, [BOT_MOVEMENT_TYPE, BOT_MOVEMENT_FLAG_FOLLOW_INDEFINITELY, BOT_MOVEMENT_TELEPORT_AFTER, stuck]);
    navigated = llListReplaceList(navigated, [TRUE], i, i);
    lastPos = llListReplaceList(lastPos, [botGetPos(bot)], i, i);
    lastMoved = llListReplaceList(lastMoved, [llGetTime()], i, i);
    if (paused)
        botPauseMovement(bot);
}

// Whether bot i is lost: outside the region's margin, under the ground, farther than 40 m from the box of its course, or not moved for LOST_SECONDS.
integer IsLost(integer i, vector p)
{
    if (p.x < EDGE || p.x > 256.0 - EDGE || p.y < EDGE || p.y > 256.0 - EDGE)
        return TRUE;
    vector me = llGetPos();
    if (p.z < llGround(<p.x - me.x, p.y - me.y, 0.0>) - 1.0)
        return TRUE;
    list course = Course(i);
    integer n = llGetListLength(course);
    vector low = llList2Vector(course, 0);
    vector high = low;
    integer k;
    for (k = 1; k < n; ++k)
    {
        vector w = llList2Vector(course, k);
        if (w.x < low.x) low.x = w.x;
        if (w.y < low.y) low.y = w.y;
        if (w.z < low.z) low.z = w.z;
        if (w.x > high.x) high.x = w.x;
        if (w.y > high.y) high.y = w.y;
        if (w.z > high.z) high.z = w.z;
    }
    if (p.x < low.x - 40.0 || p.x > high.x + 40.0 || p.y < low.y - 40.0 || p.y > high.y + 40.0 || p.z > high.z + 40.0)
        return TRUE;
    if (llVecDist(p, llList2Vector(lastPos, i)) > 1.0)
    {
        lastPos = llListReplaceList(lastPos, [p], i, i);
        lastMoved = llListReplaceList(lastMoved, [llGetTime()], i, i);
    }
    else if (!paused && llGetTime() - llList2Float(lastMoved, i) > LOST_SECONDS)
        return TRUE;
    return FALSE;
}

GoHome(key bot, integer i)
{
    botTeleportTo(bot, StartPosition(i));
    homings = llListReplaceList(homings, [llList2Integer(homings, i) + 1], i, i);
    Navigate(bot, i);
}

ShowStatus(integer present)
{
    string text = "Motion bots: " + (string)present + " of " + (string)Total();
    if (paused)
        text += ", paused";
    if (problem != "")
        text += "\n" + problem;
    llSetText(text, <0.7, 1.0, 0.7>, 1.0);
}

// One look at the region's bots: makes the first missing one (they take two seconds each to make, so one a tick), gives a bot it finds its course if it has not been given one since this script started,
// and puts a lost one back. Nothing is remembered between runs.
Ensure()
{
    list mine = botGetAllMyBotsInRegion();
    integer present = 0;
    integer made = FALSE;
    integer total = Total();
    integer i;
    for (i = 0; i < total; ++i)
    {
        key bot = Find(mine, llList2String(names, i));
        if (bot == NULL_KEY)
        {
            if (!made && llGetTime() >= retryAt)
            {
                string first = llList2String(llParseString2List(llList2String(names, i), [" "], []), 0);
                string last = llList2String(llParseString2List(llList2String(names, i), [" "], []), 1);
                bot = botCreateBot(first, last, "", StartPosition(i), BOT_CREATE_DEFAULT);
                made = TRUE;
                if (bot == NULL_KEY)
                {
                    retryAt = llGetTime() + RETRY_SECONDS;
                    problem = llList2String(names, i) + " was not made: botCreateBot refused (see the script error; the owner needs a stored appearance: log in once)";
                    llOwnerSay("Motion bots: " + problem + ". Trying again in " + (string)((integer)RETRY_SECONDS) + " s.");
                }
                else
                {
                    problem = "";
                    Navigate(bot, i);
                    ++present;
                }
            }
        }
        else
        {
            ++present;
            if (!llList2Integer(navigated, i))
                Navigate(bot, i);
            else if (IsLost(i, botGetPos(bot)))
            {
                llOwnerSay("Motion bots: " + llList2String(names, i) + " is lost; sent back to the start of its course.");
                GoHome(bot, i);
            }
        }
    }
    ShowStatus(present);
}

Report(key to)
{
    list mine = botGetAllMyBotsInRegion();
    integer total = Total();
    integer i;
    for (i = 0; i < total; ++i)
    {
        key bot = Find(mine, llList2String(names, i));
        string where = "not in the region";
        string status = "missing";
        if (bot != NULL_KEY)
        {
            where = (string)botGetPos(bot);
            status = "running";
            if (paused)
                status = "paused";
        }
        llRegionSayTo(to, REPORT_CHANNEL, "report|" + llList2String(names, i) + "|bot " + llList2String(modes, i) + "|" + status + "|" + where + "|waypoints " + (string)(llGetListLength(Course(i))) + "|homings " + (string)llList2Integer(homings, i));
    }
}

Command(key from, string message)
{
    if (llGetOwnerKey(from) != llGetOwner())
        return;
    list mine = botGetAllMyBotsInRegion();
    integer total = Total();
    integer i;
    if (message == "pause" || message == "resume")
    {
        paused = (message == "pause");
        for (i = 0; i < total; ++i)
        {
            key bot = Find(mine, llList2String(names, i));
            if (bot != NULL_KEY)
            {
                if (paused)
                    botPauseMovement(bot);
                else
                {
                    botResumeMovement(bot);
                    lastMoved = llListReplaceList(lastMoved, [llGetTime()], i, i);
                }
            }
        }
        ShowStatus(llGetListLength(mine));
    }
    else if (message == "home")
    {
        for (i = 0; i < total; ++i)
        {
            key bot = Find(mine, llList2String(names, i));
            if (bot != NULL_KEY)
                GoHome(bot, i);
        }
    }
    else if (message == "report")
        Report(from);
}

default
{
    state_entry()
    {
        llListen(CONTROL_CHANNEL, "", NULL_KEY, "");
        llSetTimerEvent(0.0);
        llSetText("Motion bots: reading the notecard", <0.7, 1.0, 0.7>, 1.0);
        counting = TRUE;
        request = llGetNumberOfNotecardLines("bots");
        if (request == NULL_KEY)
            llSetText("Motion bots: the \"bots\" notecard is missing", <1.0, 0.5, 0.5>, 1.0);
    }

    on_rez(integer start)
    {
        llResetScript();
    }

    changed(integer change)
    {
        // A region start: the bots did not survive it; this finds none and makes them again.
        if (change & CHANGED_REGION_START)
            llResetScript();
    }

    dataserver(key id, string data)
    {
        if (id != request || loaded)
            return;
        if (counting)
        {
            counting = FALSE;
            lines = (integer)data;
            line = 0;
            request = llGetNotecardLine("bots", 0);
            return;
        }
        if (data != EOF)
        {
            ParseLine(data);
            ++line;
            if (line < lines)
            {
                request = llGetNotecardLine("bots", line);
                return;
            }
        }
        loaded = TRUE;
        if (Total() == 0)
        {
            llSetText("Motion bots: the \"bots\" notecard has no bots", <1.0, 0.5, 0.5>, 1.0);
            return;
        }
        // Ask the control how things stand (paused or not), then look at the region's bots at once and every two seconds.
        llRegionSay(REPORT_CHANNEL, "ask");
        retryAt = 0.0;
        Ensure();
        llSetTimerEvent(TICK);
    }

    listen(integer channel, string name, key id, string message)
    {
        if (channel == CONTROL_CHANNEL && loaded)
            Command(id, message);
    }

    timer()
    {
        Ensure();
    }
}
