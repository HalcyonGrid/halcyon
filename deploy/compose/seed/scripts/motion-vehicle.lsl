// Motion vehicle (map lab region 0c, "Map Lab Motion"): a real vehicle (llSetVehicleType and the vehicle parameters), physical, with NO driver: the script is the driver. Its motors steer it
// along the course in its "course" notecard all the time, and the course changes its altitude (up to 200 m), so that the map change notices have moving, stored objects to report.
// One script serves four vehicles; the object's description picks the kind and holds the settings:
//   <kind> <speed m/s> <lowest altitude m> <highest altitude m>        for example   airplane 14.0 60.0 200.0
//   airplane    VEHICLE_TYPE_AIRPLANE, buoyancy 1: the linear motor drives it along its nose and up or down toward the waypoint's altitude, the angular motor turns it
//   balloon     VEHICLE_TYPE_BALLOON with a global hover height (VEHICLE_FLAG_HOVER_GLOBAL_HEIGHT) that steps to the altitude of each waypoint; the linear motor drives it along its nose
//   car         VEHICLE_TYPE_CAR on the ground: the linear motor drives it forward, the angular motor steers it, and the course climbs the hill and comes down again
//   hovercraft  VEHICLE_TYPE_BOAT made to hover over the terrain (VEHICLE_FLAG_HOVER_TERRAIN_ONLY): the hover height over the ground steps to the altitude of each waypoint
// The altitudes clamp the waypoints of the course (a car ignores them: it stays on the ground).
// The course notecard (generated with the region, one line each): "home <x, y, z>" (where it goes when it is lost, and starts), then the waypoints "<x, y, z>" in region metres; lines that start with # are comments.
// Its nose is the object's +X. It loops for ever. If it is lost (outside the region's edge margin, below the ground, turned over for 6 s, far from its course, above its highest altitude, or no nearer to its
// waypoint for 60 s) it goes home: physics off, llSetRegionPos and llSetRot (a free physical prim does not move that way), physics on, the vehicle set up again, and the course starts again.
// Control: the "Motion control" object says pause, resume, home or report to every moving object (region say, channel -71200); a restarting object asks it how things stand (channel -71201).
// Timer: 0.25 s.

integer CONTROL_CHANNEL = -71200;
integer REPORT_CHANNEL = -71201;
float TICK = 0.25;
float EDGE = 5.0;
float LOST_SECONDS = 60.0;
float FLIPPED_SECONDS = 6.0;

integer LOADING = 0;
integer RUNNING = 1;
integer HOMING = 2;
integer NO_COURSE = 3;

string kind = "car";
float speed = 8.0;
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
integer needSetup;
float longestLeg;
float bestDistance;
float progressAt;
float waypointAt;
float flippedAt;

integer counting;
integer lines;
integer line;
key request;

// The kind and the settings from the description, with the defaults for anything missing.
ReadDescription()
{
    list d = llParseString2List(llGetObjectDesc(), [" ", ","], []);
    if (llGetListLength(d) > 0)
        kind = llToLower(llList2String(d, 0));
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
    flippedAt = 0.0;
}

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
}

// The way the object faces at home: toward its first waypoint.
rotation HomeRotation()
{
    vector to = Waypoint(0) - home;
    if (count > 1)
        to = Waypoint(1) - Waypoint(0);
    return llEuler2Rot(<0.0, 0.0, llAtan2(to.y, to.x)>);
}

// The vehicle: type first (it sets every parameter to the type's own), then what this kind changes. Buoyancy 1 for the three that fly.
Setup()
{
    if (kind == "airplane")
    {
        llSetVehicleType(VEHICLE_TYPE_AIRPLANE);
        llSetVehicleFloatParam(VEHICLE_BUOYANCY, 1.0);
        llSetVehicleFloatParam(VEHICLE_LINEAR_DEFLECTION_EFFICIENCY, 0.0);
        llSetVehicleFloatParam(VEHICLE_ANGULAR_DEFLECTION_EFFICIENCY, 0.0);
        llSetVehicleFloatParam(VEHICLE_LINEAR_MOTOR_TIMESCALE, 1.5);
        llSetVehicleFloatParam(VEHICLE_ANGULAR_MOTOR_TIMESCALE, 0.8);
        llSetVehicleFloatParam(VEHICLE_LINEAR_MOTOR_DECAY_TIMESCALE, 10.0);
        llSetVehicleFloatParam(VEHICLE_ANGULAR_MOTOR_DECAY_TIMESCALE, 3.0);
    }
    else if (kind == "balloon")
    {
        llSetVehicleType(VEHICLE_TYPE_BALLOON);
        llSetVehicleFlags(VEHICLE_FLAG_HOVER_GLOBAL_HEIGHT);
        llSetVehicleFloatParam(VEHICLE_BUOYANCY, 1.0);
        vector at = llGetPos();
        llSetVehicleFloatParam(VEHICLE_HOVER_HEIGHT, at.z);
        llSetVehicleFloatParam(VEHICLE_HOVER_EFFICIENCY, 0.7);
        llSetVehicleFloatParam(VEHICLE_HOVER_TIMESCALE, 4.0);
        llSetVehicleFloatParam(VEHICLE_LINEAR_MOTOR_TIMESCALE, 3.0);
        llSetVehicleFloatParam(VEHICLE_LINEAR_MOTOR_DECAY_TIMESCALE, 10.0);
        llSetVehicleFloatParam(VEHICLE_ANGULAR_MOTOR_DECAY_TIMESCALE, 3.0);
    }
    else if (kind == "hovercraft")
    {
        llSetVehicleType(VEHICLE_TYPE_BOAT);
        llRemoveVehicleFlags(VEHICLE_FLAG_HOVER_WATER_ONLY);
        llSetVehicleFlags(VEHICLE_FLAG_HOVER_TERRAIN_ONLY);
        llSetVehicleFloatParam(VEHICLE_BUOYANCY, 1.0);
        llSetVehicleFloatParam(VEHICLE_HOVER_HEIGHT, 4.0);
        llSetVehicleFloatParam(VEHICLE_HOVER_EFFICIENCY, 0.7);
        llSetVehicleFloatParam(VEHICLE_HOVER_TIMESCALE, 3.0);
        llSetVehicleFloatParam(VEHICLE_LINEAR_DEFLECTION_EFFICIENCY, 0.0);
        llSetVehicleFloatParam(VEHICLE_ANGULAR_DEFLECTION_EFFICIENCY, 0.0);
        llSetVehicleFloatParam(VEHICLE_LINEAR_MOTOR_TIMESCALE, 2.0);
        llSetVehicleFloatParam(VEHICLE_LINEAR_MOTOR_DECAY_TIMESCALE, 10.0);
        llSetVehicleFloatParam(VEHICLE_ANGULAR_MOTOR_DECAY_TIMESCALE, 3.0);
    }
    else
    {
        llSetVehicleType(VEHICLE_TYPE_CAR);
        llSetVehicleFloatParam(VEHICLE_LINEAR_MOTOR_DECAY_TIMESCALE, 10.0);
    }
    llSetVehicleVectorParam(VEHICLE_LINEAR_MOTOR_DIRECTION, ZERO_VECTOR);
    llSetVehicleVectorParam(VEHICLE_ANGULAR_MOTOR_DIRECTION, ZERO_VECTOR);
}

// Physics on, and the vehicle set up on the first tick after (the physics engine takes the change at its next step).
Start()
{
    llSetStatus(STATUS_PHYSICS, TRUE);
    next = 0;
    ticks = 0;
    needSetup = TRUE;
    ResetProgress();
    phase = RUNNING;
    llSetTimerEvent(TICK);
    if (paused)
    {
        // Still paused (a reset or a restart in a paused region): set up and held where it stands, not falling.
        needSetup = FALSE;
        Setup();
        Hold();
    }
}

// Stopped where it is: both motors off, and a strong friction so that it does not coast (a motor of zero lets go of the vehicle). A hovering one holds its height.
Hold()
{
    llSetTimerEvent(0.0);
    llSetVehicleVectorParam(VEHICLE_LINEAR_MOTOR_DIRECTION, ZERO_VECTOR);
    llSetVehicleVectorParam(VEHICLE_ANGULAR_MOTOR_DIRECTION, ZERO_VECTOR);
    llSetVehicleVectorParam(VEHICLE_LINEAR_FRICTION_TIMESCALE, <1.0, 1.0, 1.0>);
    vector at = llGetPos();
    if (kind == "balloon")
        llSetVehicleFloatParam(VEHICLE_HOVER_HEIGHT, at.z);
    if (kind == "hovercraft")
        llSetVehicleFloatParam(VEHICLE_HOVER_HEIGHT, at.z - llGround(ZERO_VECTOR));
}

// Back to the course: the vehicle is set up again (its friction is the type's again).
Release()
{
    Setup();
    ResetProgress();
    llSetTimerEvent(TICK);
}

GoHome()
{
    ++homings;
    phase = HOMING;
    homeTries = 0;
    llSetVehicleVectorParam(VEHICLE_LINEAR_MOTOR_DIRECTION, ZERO_VECTOR);
    llSetVehicleVectorParam(VEHICLE_ANGULAR_MOTOR_DIRECTION, ZERO_VECTOR);
    llSetStatus(STATUS_PHYSICS, FALSE);
    llSetTimerEvent(0.3);
}

// A free physical root does not move by llSetRegionPos, and the physics engine takes the physics off at its next step: so this is tried every 0.3 s until the object is there.
HomeStep()
{
    ++homeTries;
    llSetRegionPos(home);
    llSetRot(HomeRotation());
    if (llVecDist(llGetPos(), home) < 1.5 || homeTries >= 12)
        Start();
}

integer Lost(vector pos, rotation rot)
{
    if (pos.x < EDGE || pos.x > 256.0 - EDGE || pos.y < EDGE || pos.y > 256.0 - EDGE)
        return TRUE;
    if (pos.z > highest + 40.0)
        return TRUE;
    if (pos.z < llGround(ZERO_VECTOR) - 2.0)
        return TRUE;
    if (llVecDist(pos, Waypoint(next)) > longestLeg + 60.0)
        return TRUE;
    vector up = llRot2Up(rot);
    if (up.z < 0.2)
    {
        if (flippedAt == 0.0)
            flippedAt = llGetTime();
        if (llGetTime() - flippedAt > FLIPPED_SECONDS)
            return TRUE;
    }
    else
        flippedAt = 0.0;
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

// Whether it has reached the waypoint: a plane by the distance across (it changes altitude on the way), the others across and, for the two that hover, up or down as well, or after a wait.
integer Arrived(vector to)
{
    float across = llVecMag(<to.x, to.y, 0.0>);
    if (kind == "airplane")
        return across < 25.0;
    if (kind == "car")
        return across < 10.0;
    if (kind == "balloon")
        return across < 10.0 && (llFabs(to.z) < 12.0 || llGetTime() - waypointAt > 40.0);
    return across < 9.0 && (llFabs(to.z) < 8.0 || llGetTime() - waypointAt > 25.0);
}

Tick()
{
    if (needSetup)
    {
        needSetup = FALSE;
        Setup();
        return;
    }
    ++ticks;
    vector pos = llGetPos();
    rotation rot = llGetRot();
    if (Lost(pos, rot) || NoProgress(pos))
    {
        GoHome();
        return;
    }

    vector w = Waypoint(next);
    vector to = w - pos;
    if (Arrived(to))
    {
        Advance();
        w = Waypoint(next);
        to = w - pos;
    }

    // The turn: toward the waypoint, at most a rate that the kind can follow; and the speed falls to a fifth when the nose is more than a radian off, so that a waypoint is never circled.
    vector nose = llRot2Fwd(rot);
    float error = llAtan2(to.y, to.x) - llAtan2(nose.y, nose.x);
    while (error > PI)
        error -= TWO_PI;
    while (error < -PI)
        error += TWO_PI;
    float most = 0.7;
    if (kind == "car")
        most = 1.2;
    if (kind == "balloon")
        most = 0.6;
    float turn = error * 1.5;
    if (turn > most)
        turn = most;
    if (turn < -most)
        turn = -most;
    float off = llFabs(error);
    if (off > 1.0)
        off = 1.0;
    float pace = speed * (1.0 - 0.8 * off);

    vector level = <nose.x, nose.y, 0.0>;
    if (llVecMag(level) < 0.05)
        level = <1.0, 0.0, 0.0>;
    else
        level = llVecNorm(level);

    vector drive;
    if (kind == "car")
        drive = <pace, 0.0, 0.0>;
    else if (kind == "airplane")
    {
        float climb = (w.z - pos.z) * 0.3;
        if (climb > 8.0)
            climb = 8.0;
        if (climb < -8.0)
            climb = -8.0;
        drive = (level * pace + <0.0, 0.0, climb>) / rot;
    }
    else
        drive = (level * pace) / rot;
    llSetVehicleVectorParam(VEHICLE_LINEAR_MOTOR_DIRECTION, drive);
    llSetVehicleVectorParam(VEHICLE_ANGULAR_MOTOR_DIRECTION, <0.0, 0.0, turn>);

    // The two that hover step their height to the waypoint's altitude, now and then.
    if (ticks % 4 == 0)
    {
        if (kind == "balloon")
            llSetVehicleFloatParam(VEHICLE_HOVER_HEIGHT, w.z);
        else if (kind == "hovercraft")
        {
            float height = w.z - llGround(ZERO_VECTOR);
            if (height < 2.0)
                height = 2.0;
            llSetVehicleFloatParam(VEHICLE_HOVER_HEIGHT, height);
        }
    }
}

Report(key to)
{
    llRegionSayTo(to, REPORT_CHANNEL, "report|" + llGetObjectName() + "|" + kind + "|" + StateName() + "|" + (string)llGetPos() + "|waypoint " + (string)next + " of " + (string)count + "|homings " + (string)homings);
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
        // Ask the control how things stand (paused or not), then go home and start.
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
