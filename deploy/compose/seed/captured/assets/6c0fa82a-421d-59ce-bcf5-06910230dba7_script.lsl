// The ride platform (region A, over the border): the owner's own test of 2026-11-27, for check 62 of docs/physics-validation.md and the platform block of docs/viewer-validation.md.
// A 2 m box that waits at its home, NON-physical, and, when it is started, turns physical and drives round trips along +x over the A/B border at the speed and travel of the description:
//   <speed in m/s, travel in m, round trips>   (<2.0, 60.0, 1.0>: 2 m/s, 60 m east of home and back, once; home is 30 m west of the border, so the far end is 30 m into region B)
// Started by: a sit (click it, "Ride": it leaves 2 s later), or, for a rider who wants to STAND on it, the pie menu's Touch or the words "go" said on channel 7062: it leaves 5 s later,
// so step onto it (it is a 0.4 m step) and stand still in the middle. "home" said on channel 7062 sends it home early. At home it turns non-physical again and stops.
// It holds its home in GLOBAL coordinates (the target is global too), so a region restart or a run that ends in the other region cannot make it creep. The move target is set every 0.1 s with
// llMoveToTarget (tau 0.3), the way the owner's script does; rotation is locked and buoyancy is 1.

integer CHANNEL = 7062;
float TICK = 0.1;
float TAU = 0.3;
integer SIT_SECONDS = 2;
integer TOUCH_SECONDS = 5;
float ARRIVED = 0.3;

integer IDLE = 0;
integer COUNTDOWN = 1;
integer RUNNING = 2;
integer HOMING = 3;

integer mode;
integer listening;
vector homeGlobal;
float speed;
float travel;
integer trips;
integer tripsLeft;
float offset;
integer direction;
integer seconds;

Say(string text)
{
    llSay(0, "Ride platform: " + text);
}

// The speed, travel and round trips from the description, with the defaults for anything missing.
ReadDescription()
{
    vector d = (vector)llGetObjectDesc();
    speed = d.x;
    travel = d.y;
    trips = (integer)d.z;
    if (speed <= 0.0)
        speed = 2.0;
    if (travel <= 0.0)
        travel = 60.0;
    if (trips < 1)
        trips = 1;
}

Listen()
{
    llListenRemove(listening);
    listening = llListen(CHANNEL, "", NULL_KEY, "");
}

Idle()
{
    mode = IDLE;
    llSetTimerEvent(0.0);
    llStopMoveToTarget();
    llSetStatus(STATUS_PHYSICS, FALSE);
    llSetPos(homeGlobal - llGetRegionCorner());
    Listen();
}

Arm(integer wait, string why)
{
    if (mode != IDLE)
        return;
    mode = COUNTDOWN;
    seconds = wait;
    llSetTimerEvent(1.0);
    Say(why + ": leaving in " + (string)wait + " s (it makes the trip over the border and comes home).");
}

Start()
{
    ReadDescription();
    tripsLeft = trips;
    offset = 0.0;
    direction = 1;
    mode = RUNNING;
    llSetStatus(STATUS_ROTATE_X | STATUS_ROTATE_Y | STATUS_ROTATE_Z, FALSE);
    llSetStatus(STATUS_PHYSICS, TRUE);
    llSetBuoyancy(1.0);
    llSetTimerEvent(TICK);
    Say("off at " + (string)speed + " m/s, " + (string)travel + " m and back, " + (string)trips + " time(s).");
}

// The target is held in global coordinates and handed to the region the platform is in now.
Chase(vector targetGlobal)
{
    llMoveToTarget(targetGlobal - llGetRegionCorner(), TAU);
}

default
{
    state_entry()
    {
        homeGlobal = llGetPos() + llGetRegionCorner();
        llSetClickAction(CLICK_ACTION_SIT);
        llSetSitText("Ride");
        llSitTarget(<0.0, 0.0, 0.65>, ZERO_ROTATION);
        Idle();
    }

    on_rez(integer param)
    {
        llResetScript();
    }

    touch_start(integer count)
    {
        if (mode == IDLE)
            Arm(TOUCH_SECONDS, "touched");
        else
            Say("already going.");
    }

    listen(integer channel, string name, key id, string message)
    {
        message = llToLower(llStringTrim(message, STRING_TRIM));
        if (message == "go")
        {
            if (mode == IDLE)
                Arm(TOUCH_SECONDS, "told to go");
            else
                Say("already going.");
        }
        else if (message == "home" && (mode == RUNNING || mode == COUNTDOWN))
        {
            if (mode == COUNTDOWN)
                Idle();
            else
                mode = HOMING;
        }
    }

    changed(integer change)
    {
        if ((change & CHANGED_LINK) && mode == IDLE && llAvatarOnSitTarget() != NULL_KEY)
            Arm(SIT_SECONDS, "a rider sat");
    }

    timer()
    {
        if (mode == COUNTDOWN)
        {
            --seconds;
            if (seconds > 0)
                Say((string)seconds + "...");
            else
                Start();
        }
        else if (mode == RUNNING)
        {
            offset += direction * speed * TICK;
            if (direction > 0 && offset >= travel)
            {
                offset = travel;
                direction = -1;
            }
            else if (direction < 0 && offset <= 0.0)
            {
                offset = 0.0;
                direction = 1;
                --tripsLeft;
                if (tripsLeft <= 0)
                    mode = HOMING;
            }
            Chase(homeGlobal + <offset, 0.0, 0.0>);
        }
        else if (mode == HOMING)
        {
            Chase(homeGlobal);
            if (llVecDist(llGetPos() + llGetRegionCorner(), homeGlobal) < ARRIVED)
            {
                Idle();
                Say("home.");
            }
        }
    }
}
