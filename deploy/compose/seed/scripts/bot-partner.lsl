// The bot partner of the walk field (region B): makes, drives and removes a second avatar for check 18 of docs/physics-validation.md (avatars and avatars),
// so that one person can walk into another avatar and push it. The commands come from a touch (a dialog) or are said on channel 7018 by anyone in the region:
//   make | walk at me | walk through | follow me | stand | remove
// The partner is a bot owned by the owner of this object (the test account), wearing that owner's appearance (no outfit is named). Only one at a time. It is removed after 10 minutes without a
// command (the object's description, when it holds a number of seconds, sets that time instead, for a test), and by a reset of this script or a region start: nothing is left behind.
// Bots do not survive a region restart and this script keeps no key: it asks the region which partner exists each time.
// Why a refusal cannot be explained here: botCreateBot returns the null key and shouts its reason on the debug channel to the owner, which a script cannot hear; the reply names the usual causes.

integer CHANNEL = 7018;
integer IDLE_SECONDS = 600;
string FIRST = "Pair";
list LASTS = ["Partner", "Partner2", "Partner3", "Partner4"];

// The pair spot (the blue disc) is 5 m east of this object.
vector SPOT = <5.0, 0.0, 0.0>;

integer lastCommand;

Say(string text)
{
    llSay(0, text);
}

// The seconds without a command after which the partner goes: 10 minutes, or the number in the description when there is one.
integer IdleLimit()
{
    integer fromDescription = (integer)llGetObjectDesc();
    if (fromDescription > 0)
        return fromDescription;
    return IDLE_SECONDS;
}

// The partner this object made, or the null key: asked of the region each time, never remembered.
key Partner()
{
    list mine = botGetAllMyBotsInRegion();
    integer count = llGetListLength(mine);
    integer i;
    for (i = 0; i < count; ++i)
    {
        string bot = llList2String(mine, i);
        if (llSubStringIndex(botGetName(bot), FIRST + " " + llList2String(LASTS, 0)) == 0)
            return (key)bot;
    }
    return NULL_KEY;
}

// Removes every partner left from before (a bot made by this script's earlier run).
integer RemoveAll()
{
    integer removed = 0;
    key bot = Partner();
    while (bot != NULL_KEY && removed < 10)
    {
        botRemoveBot(bot);
        ++removed;
        bot = Partner();
    }
    return removed;
}

// The position of whoever spoke: an avatar in the region, or an object. The zero vector when it is neither.
vector Where(key who)
{
    list details = llGetObjectDetails(who, [OBJECT_POS]);
    if (llGetListLength(details) == 0)
        return ZERO_VECTOR;
    return llList2Vector(details, 0);
}

// The first of the partner's names that no bot in the region has.
string FreeLastName()
{
    list all = botGetAllBotsInRegion();
    integer n = llGetListLength(LASTS);
    integer i;
    integer j;
    for (i = 0; i < n; ++i)
    {
        string name = FIRST + " " + llList2String(LASTS, i);
        integer taken = FALSE;
        for (j = 0; j < llGetListLength(all); ++j)
        {
            if (llToLower(botGetName(llList2String(all, j))) == llToLower(name))
                taken = TRUE;
        }
        if (!taken)
            return llList2String(LASTS, i);
    }
    return llList2String(LASTS, 0);
}

Make(key who)
{
    if (Partner() != NULL_KEY)
    {
        Say("The partner is already here: say /" + (string)CHANNEL + " remove first.");
        return;
    }

    // On the far side of the pair spot from the speaker, 2.5 m from its middle, facing the speaker.
    vector spot = llGetPos() + SPOT;
    vector me = Where(who);
    if (me == ZERO_VECTOR)
        me = spot - <2.5, 0.0, 0.0>;
    vector away = spot - me;
    away.z = 0.0;
    if (llVecMag(away) < 0.3)
        away = <1.0, 0.0, 0.0>;
    else
        away = llVecNorm(away);
    vector at = spot + away * 2.5;
    at.z = llGround(at - llGetPos()) + 1.0;

    string last = FreeLastName();
    key bot = botCreateBot(FIRST, last, "", at, BOT_CREATE_DEFAULT);
    if (bot == NULL_KEY)
    {
        Say(FIRST + " " + last + " was not made: botCreateBot refused. The reason is sent to my owner as a script error. The usual causes: the name is a registered user's, the region's bot limit, no rez rights at the spot, or the owner has no stored appearance.");
        return;
    }

    vector toMe = me - at;
    toMe.z = 0.0;
    if (llVecMag(toMe) > 0.1)
        botSetRotation(bot, llRotBetween(<1.0, 0.0, 0.0>, llVecNorm(toMe)));
    llSetTimerEvent(5.0);
    Say(FIRST + " " + last + " is here, " + (string)((integer)llVecDist(at, me)) + " m from you, wearing my owner's appearance.");
}

Command(key who, string text)
{
    string command = llToLower(llStringTrim(text, STRING_TRIM));
    lastCommand = llGetUnixTime();

    if (command == "make")
    {
        Make(who);
        return;
    }
    if (command != "walk at me" && command != "walk through" && command != "follow me" && command != "stand" && command != "remove")
    {
        Say("Say /" + (string)CHANNEL + " make | walk at me | walk through | follow me | stand | remove");
        return;
    }

    key bot = Partner();
    if (bot == NULL_KEY)
    {
        Say("There is no partner: say /" + (string)CHANNEL + " make first.");
        return;
    }

    if (command == "remove")
    {
        botRemoveBot(bot);
        llSetTimerEvent(0.0);
        Say("The partner is removed.");
        return;
    }
    if (command == "stand")
    {
        botStopMovement(bot);
        Say("The partner stands still: walk into it, and push it.");
        return;
    }

    vector me = Where(who);
    if (me == ZERO_VECTOR)
    {
        Say("I cannot find where you are: you must be in this region.");
        return;
    }

    if (command == "follow me")
    {
        // On foot only: no running, flying or jumping.
        integer result = botFollowAvatar(bot, (string)who, [BOT_ALLOW_RUNNING, 0, BOT_ALLOW_FLYING, 0, BOT_ALLOW_JUMPING, 0]);
        if (result == BOT_SUCCESS)
            Say("The partner follows you on foot: stand still and it comes to you.");
        else if (result == BOT_USER_NOT_FOUND)
            Say("The partner cannot follow you: only an avatar in the region can be followed.");
        else
            Say("The partner could not follow you (botFollowAvatar said " + (string)result + ").");
        return;
    }

    // Along the line from the partner to the speaker, on level ground. A stuck bot would be dropped on its node after BOT_MOVEMENT_TELEPORT_AFTER seconds, which would be on top
    // of the speaker: the time is long, so that a partner stopped by the speaker stays stopped.
    vector from = botGetPos(bot);
    vector line = me - from;
    line.z = 0.0;
    if (llVecMag(line) < 0.1)
        line = <1.0, 0.0, 0.0>;
    else
        line = llVecNorm(line);

    if (command == "walk at me")
    {
        // Aimed 1.5 m beyond the speaker (a node counts as reached within 1 m), so that the partner walks into the speaker and does not stop short of them.
        vector node = me + line * 1.5;
        botSetNavigationPoints(bot, [node], [BOT_TRAVELMODE_WALK], [BOT_MOVEMENT_TELEPORT_AFTER, 3600.0]);
        Say("The partner walks at you: walk into it, or let it walk into you.");
        return;
    }

    // walk through: from 4 m on one side of the speaker to 4 m on the other, through where the speaker stands.
    vector start = me - line * 4.0;
    vector end = me + line * 4.0;
    botTeleportTo(bot, start);
    botSetNavigationPoints(bot, [end], [BOT_TRAVELMODE_WALK], [BOT_MOVEMENT_TELEPORT_AFTER, 3600.0]);
    Say("The partner walks from one side of you to the other, through where you stand.");
}

Clean(string why)
{
    integer removed = RemoveAll();
    llSetTimerEvent(0.0);
    if (removed > 0)
        Say(why + ": " + (string)removed + " partner left from before is removed.");
}

default
{
    state_entry()
    {
        llListen(CHANNEL, "", NULL_KEY, "");
        lastCommand = llGetUnixTime();
        Clean("Bot partner starting");
    }

    on_rez(integer start)
    {
        llResetScript();
    }

    changed(integer change)
    {
        // A region start: the bots did not survive it, but a partner of this run might have been made at once.
        if (change & CHANGED_REGION_START)
            Clean("Region start");
    }

    touch_start(integer total)
    {
        key toucher = llDetectedKey(0);
        lastCommand = llGetUnixTime();
        llDialog(toucher, "Bot partner (check 18). Make a second avatar to walk into, push, or have walk into you. You can also say these on channel " + (string)CHANNEL + ".",
            ["make", "walk at me", "walk through", "follow me", "stand", "remove"], CHANNEL);
    }

    listen(integer channel, string name, key id, string message)
    {
        if (channel == CHANNEL)
            Command(id, message);
    }

    timer()
    {
        // Nothing is left behind: a partner with no command for the idle time goes, and the timer stops with it.
        if (Partner() == NULL_KEY)
        {
            llSetTimerEvent(0.0);
            return;
        }
        if (llGetUnixTime() - lastCommand >= IdleLimit())
        {
            RemoveAll();
            llSetTimerEvent(0.0);
            Say("The partner is removed: no command for " + (string)IdleLimit() + " seconds.");
        }
    }
}
