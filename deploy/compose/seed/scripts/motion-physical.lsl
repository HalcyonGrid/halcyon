// Motion physical (map lab region 0c, "Map Lab Motion"): a physical prim that moves all the time along the course in its "course" notecard, climbing and falling between the ground and 200 m,
// so that the map change notices have moving, stored objects to report. One script serves eight prims; the object's description picks the technique and holds the settings:
//   <technique> <speed m/s> <lowest altitude m> <highest altitude m>        for example   target 7.0 40.0 190.0
//   target  llMoveToTarget toward the next waypoint (a carrot 2 s ahead, so the speed is the speed), buoyancy 1, rotation locked
//   hover   llSetHoverHeight sets the height over the ground that the next waypoint asks for, llSetForce pushes it sideways, buoyancy 1, rotation locked
//   force   llSetForce alone: a push toward the next waypoint with the speed kept at the speed, buoyancy 1, free to tumble
//   drop    lifted with llMoveToTarget to the next high waypoint, let go there (buoyancy 0, no target) to fall under gravity to the ground, rests 6 s, lifted to the next one
// The altitudes clamp the waypoints of the course: lower the highest altitude in the description and the course flattens to it, with no edit of the notecard.
// The course notecard (generated with the region, one line each): "home <x, y, z>" (where it goes when it is lost, and starts), then the waypoints "<x, y, z>" in region metres; lines that start with # are comments.
// It loops for ever. If it is lost (outside the region's edge margin, below the ground, far from its course, above its highest altitude, or no nearer to its waypoint for 45 s) it goes home: physics off,
// llSetRegionPos (a free physical prim does not move that way), physics on, and the course starts again.
// Control: the "Motion control" object says pause, resume, home or report to every moving object (region say, channel -71200); a restarting object asks it how things stand (channel -71201).
// Timer: 0.25 s.

integer CONTROL_CHANNEL = -71200;
integer REPORT_CHANNEL = -71201;
float TICK = 0.25;
float ARRIVE = 4.0;
float EDGE = 5.0;
float LOST_SECONDS = 45.0;
float REST_SECONDS = 6.0;

integer LOADING = 0;
integer RUNNING = 1;
integer HOMING = 2;
integer NO_COURSE = 3;

integer RISE = 0;
integer FALL = 1;
integer REST = 2;

string technique = "target";
float speed = 7.0;
float lowest = 30.0;
float highest = 200.0;

list course;
vector home;
integer haveHome;
integer count;
integer next;
integer phase;
integer paused;
integer homings;
integer homeTries;
integer ticks;
float longestLeg;
float bestDistance;
float progressAt;
float waypointAt;
integer dropStage;
float stageAt;
integer stillTicks;

integer counting;
integer lines;
integer line;
key request;

// The technique and the settings from the description, with the defaults for anything missing.
ReadDescription()
{
    list d = llParseString2List(llGetObjectDesc(), [" ", ","], []);
    if (llGetListLength(d) > 0)
        technique = llToLower(llList2String(d, 0));
    if (llGetListLength(d) > 1 && (float)llList2String(d, 1) > 0.0)
        speed = (float)llList2String(d, 1);
    if (llGetListLength(d) > 2)
        lowest = (float)llList2String(d, 2);
    if (llGetListLength(d) > 3)
        highest = (float)llList2String(d, 3);
    if (highest < lowest)
        highest = lowest;
}

string StateName()
{
    if (phase == LOADING)
        return "reading the course";
    if (phase == NO_COURSE)
        return "no course: the notecard is missing or too short";
    if (phase == HOMING)
        return "going home";
    if (paused)
        return "paused";
    return "running";
}

// The waypoint, with its altitude held between the lowest and the highest of the description.
vector Waypoint(integer i)
{
    vector w = llList2Vector(course, i);
    if (w.z < lowest)
        w.z = lowest;
    if (w.z > highest)
        w.z = highest;
    return w;
}

ParseLine(string text)
{
    text = llStringTrim(text, STRING_TRIM);
    if (text == "" || llGetSubString(text, 0, 0) == "#")
        return;
    if (llSubStringIndex(text, "home") == 0)
    {
        home = (vector)llStringTrim(llGetSubString(text, 4, -1), STRING_TRIM);
        haveHome = TRUE;
        return;
    }
    if (llGetSubString(text, 0, 0) == "<")
        course += [(vector)text];
}

LoadCourse()
{
    phase = LOADING;
    course = [];
    haveHome = FALSE;
    counting = TRUE;
    request = llGetNumberOfNotecardLines("course");
    if (request == NULL_KEY)
    {
        phase = NO_COURSE;
        llSetTimerEvent(0.0);
    }
}

ResetProgress()
{
    bestDistance = 100000.0;
    progressAt = llGetTime();
    waypointAt = llGetTime();
    stillTicks = 0;
}

// The longest leg of the course, so that "far from the course" means something for this course.
MeasureCourse()
{
    count = llGetListLength(course);
    longestLeg = 0.0;
    integer i;
    for (i = 0; i < count; ++i)
    {
        float leg = llVecDist(Waypoint(i), Waypoint((i + 1) % count));
        if (leg > longestLeg)
            longestLeg = leg;
    }
    if (technique == "drop")
        longestLeg = longestLeg + 200.0;
}

// The physical state of the technique: buoyancy first, then physics, so that nothing falls while it is made physical.
Start()
{
    llSetBuoyancy(1.0);
    llSetStatus(STATUS_PHYSICS, TRUE);
    if (technique == "force" || technique == "drop")
        llSetStatus(STATUS_ROTATE_X | STATUS_ROTATE_Y | STATUS_ROTATE_Z, TRUE);
    else
        llSetStatus(STATUS_ROTATE_X | STATUS_ROTATE_Y | STATUS_ROTATE_Z, FALSE);
    next = 0;
    dropStage = RISE;
    stageAt = llGetTime();
    ticks = 0;
    ResetProgress();
    phase = RUNNING;
    if (paused)
        Hold();
    else
        llSetTimerEvent(TICK);
}

// Holds the object where it is: no hover, no force, a move target on its own place.
Hold()
{
    llSetTimerEvent(0.0);
    llStopHover();
    llSetForce(ZERO_VECTOR, FALSE);
    llSetBuoyancy(1.0);
    llMoveToTarget(llGetPos(), 0.4);
}

// Back to the course after a hold.
Release()
{
    llStopMoveToTarget();
    if (technique == "drop" && dropStage == FALL)
        llSetBuoyancy(0.0);
    else
        llSetBuoyancy(1.0);
    ResetProgress();
    llSetTimerEvent(TICK);
}

GoHome()
{
    ++homings;
    phase = HOMING;
    homeTries = 0;
    llStopMoveToTarget();
    llStopHover();
    llSetForce(ZERO_VECTOR, FALSE);
    llSetStatus(STATUS_PHYSICS, FALSE);
    llSetTimerEvent(0.3);
}

// A free physical root does not move by llSetRegionPos, and the physics engine takes the physics off at its next step: so this is tried every 0.3 s until the object is there.
HomeStep()
{
    ++homeTries;
    llSetRegionPos(home);
    if (llVecDist(llGetPos(), home) < 1.5 || homeTries >= 12)
        Start();
}

integer Lost(vector pos)
{
    if (pos.x < EDGE || pos.x > 256.0 - EDGE || pos.y < EDGE || pos.y > 256.0 - EDGE)
        return TRUE;
    if (pos.z > highest + 40.0)
        return TRUE;
    if (pos.z < llGround(ZERO_VECTOR) - 2.0)
        return TRUE;
    float distance = llVecDist(pos, Waypoint(next));
    if (distance > longestLeg + 40.0)
        return TRUE;
    return FALSE;
}

integer NoProgress(vector pos)
{
    float distance = llVecDist(pos, Waypoint(next));
    if (distance < bestDistance - 1.0)
    {
        bestDistance = distance;
        progressAt = llGetTime();
    }
    return llGetTime() - progressAt > LOST_SECONDS;
}

Advance()
{
    next = (next + 1) % count;
    bestDistance = 100000.0;
    progressAt = llGetTime();
    waypointAt = llGetTime();
}

// The aim for llMoveToTarget: the waypoint, or a point on the way to it that is two seconds' travel at the speed away.
vector Carrot(vector pos, vector w)
{
    vector to = w - pos;
    float distance = llVecMag(to);
    float reach = speed * 2.0;
    if (distance > reach)
        return pos + to * (reach / distance);
    return w;
}

// A push toward the horizontal part of a direction, bringing the horizontal velocity to the speed (or to half the distance left, when that is less).
vector Push(vector to, vector velocity)
{
    vector flat = <to.x, to.y, 0.0>;
    float distance = llVecMag(flat);
    vector wanted = ZERO_VECTOR;
    if (distance > 0.01)
    {
        float s = speed;
        if (distance * 0.5 < s)
            s = distance * 0.5;
        wanted = flat * (s / distance);
    }
    vector change = <wanted.x - velocity.x, wanted.y - velocity.y, 0.0>;
    vector force = change * llGetMass() * 2.0;
    float most = llGetMass() * 6.0;
    if (llVecMag(force) > most)
        force = llVecNorm(force) * most;
    return force;
}

TickTarget(vector pos, vector w)
{
    if (llVecDist(pos, w) < ARRIVE)
    {
        Advance();
        w = Waypoint(next);
    }
    llMoveToTarget(Carrot(pos, w), 2.0);
}

TickHover(vector pos, vector w)
{
    vector to = w - pos;
    float across = llVecMag(<to.x, to.y, 0.0>);
    if (across < ARRIVE * 2.0 && (llFabs(to.z) < 6.0 || llGetTime() - waypointAt > 25.0))
    {
        Advance();
        w = Waypoint(next);
        to = w - pos;
    }
    if (ticks % 4 == 0)
    {
        float height = w.z - llGround(ZERO_VECTOR);
        if (height < 2.0)
            height = 2.0;
        llSetHoverHeight(height, FALSE, 4.0);
    }
    llSetForce(Push(to, llGetVel()), FALSE);
}

TickForce(vector pos, vector w)
{
    vector to = w - pos;
    float distance = llVecMag(to);
    if (distance < ARRIVE)
    {
        Advance();
        w = Waypoint(next);
        to = w - pos;
        distance = llVecMag(to);
    }
    vector wanted = ZERO_VECTOR;
    if (distance > 0.01)
    {
        float s = speed;
        if (distance * 0.5 < s)
            s = distance * 0.5;
        wanted = to * (s / distance);
    }
    vector force = (wanted - llGetVel()) * llGetMass() * 1.5;
    float most = llGetMass() * 8.0;
    if (llVecMag(force) > most)
        force = llVecNorm(force) * most;
    llSetForce(force, FALSE);
}

// The lift, the fall and the rest of the dropped object. A fall is not a loss: only the edges and the ground are checked, and a lift that takes more than 90 s.
integer TickDrop(vector pos, vector w)
{
    float above = pos.z - llGround(ZERO_VECTOR);
    if (dropStage == RISE)
    {
        if (llVecDist(pos, w) < ARRIVE + 2.0)
        {
            llStopMoveToTarget();
            llSetBuoyancy(0.0);
            dropStage = FALL;
            stageAt = llGetTime();
            stillTicks = 0;
            return FALSE;
        }
        llMoveToTarget(Carrot(pos, w), 2.0);
        return llGetTime() - stageAt > 90.0;
    }
    if (dropStage == FALL)
    {
        if (llVecMag(llGetVel()) < 1.5 && above < 4.0)
            ++stillTicks;
        else
            stillTicks = 0;
        if (stillTicks >= 3 || llGetTime() - stageAt > 30.0)
        {
            dropStage = REST;
            stageAt = llGetTime();
        }
        return FALSE;
    }
    if (llGetTime() - stageAt > REST_SECONDS)
    {
        llSetBuoyancy(1.0);
        Advance();
        dropStage = RISE;
        stageAt = llGetTime();
    }
    return FALSE;
}

Tick()
{
    ++ticks;
    vector pos = llGetPos();
    if (technique == "drop")
    {
        if (pos.x < EDGE || pos.x > 256.0 - EDGE || pos.y < EDGE || pos.y > 256.0 - EDGE || pos.z < llGround(ZERO_VECTOR) - 2.0 || TickDrop(pos, Waypoint(next)))
            GoHome();
        return;
    }
    if (Lost(pos) || NoProgress(pos))
    {
        GoHome();
        return;
    }
    vector w = Waypoint(next);
    if (technique == "hover")
        TickHover(pos, w);
    else if (technique == "force")
        TickForce(pos, w);
    else
        TickTarget(pos, w);
}

Report(key to)
{
    llRegionSayTo(to, REPORT_CHANNEL, "report|" + llGetObjectName() + "|" + technique + "|" + StateName() + "|" + (string)llGetPos() + "|waypoint " + (string)next + " of " + (string)count + "|homings " + (string)homings);
}

Command(key from, string message)
{
    if (llGetOwnerKey(from) != llGetOwner())
        return;
    if (message == "pause")
    {
        paused = TRUE;
        if (phase == RUNNING)
            Hold();
    }
    else if (message == "resume")
    {
        paused = FALSE;
        if (phase == RUNNING)
            Release();
    }
    else if (message == "home")
    {
        if (phase == RUNNING || phase == HOMING)
            GoHome();
    }
    else if (message == "report")
        Report(from);
}

default
{
    state_entry()
    {
        ReadDescription();
        llListen(CONTROL_CHANNEL, "", NULL_KEY, "");
        llSetTimerEvent(0.0);
        LoadCourse();
    }

    on_rez(integer start)
    {
        llResetScript();
    }

    changed(integer change)
    {
        // A region start: the object is where it was left and physical, and falls until this runs; start again from home.
        if (change & CHANGED_REGION_START)
            llResetScript();
    }

    dataserver(key id, string data)
    {
        if (id != request || phase != LOADING)
            return;
        if (counting)
        {
            counting = FALSE;
            lines = (integer)data;
            line = 0;
            request = llGetNotecardLine("course", 0);
            return;
        }
        if (data != EOF)
        {
            ParseLine(data);
            ++line;
            if (line < lines)
            {
                request = llGetNotecardLine("course", line);
                return;
            }
        }
        if (!haveHome || llGetListLength(course) < 2)
        {
            phase = NO_COURSE;
            return;
        }
        MeasureCourse();
        // Ask the control how things stand (paused or not), then go home and start: a reset of this script in a paused region does not set everything going.
        llRegionSay(REPORT_CHANNEL, "ask");
        GoHome();
    }

    listen(integer channel, string name, key id, string message)
    {
        if (channel == CONTROL_CHANNEL)
            Command(id, message);
    }

    timer()
    {
        if (phase == HOMING)
            HomeStep();
        else if (phase == RUNNING && !paused)
            Tick();
    }
}
