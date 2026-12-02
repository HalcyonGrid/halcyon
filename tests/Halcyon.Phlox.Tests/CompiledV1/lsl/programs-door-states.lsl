// A door as a state machine: closed, opening, open, closing, locked.
vector gClosedPos;
rotation gClosedRot;
float SWING = 90.0;
integer STEPS = 10;
integer gStep;
key gOwner;

swingTo(integer step)
{
    float angle = SWING * DEG_TO_RAD * step / STEPS;
    rotation r = llEuler2Rot(<0.0, 0.0, angle>);
    llSetLocalRot(r * gClosedRot);
}

default
{
    state_entry()
    {
        gOwner = llGetOwner();
        gClosedPos = llGetLocalPos();
        gClosedRot = llGetLocalRot();
        state closed;
    }
}

state closed
{
    state_entry()
    {
        llSetLocalRot(gClosedRot);
        llSetText("", <1, 1, 1>, 0);
    }

    touch_start(integer n)
    {
        key who = llDetectedKey(0);
        if (who == gOwner && llDetectedTouchFace(0) == 0) state locked;
        state opening;
    }
}

state opening
{
    state_entry()
    {
        gStep = 0;
        llSetTimerEvent(0.05);
    }

    timer()
    {
        swingTo(++gStep);
        if (gStep >= STEPS) state open;
    }

    state_exit()
    {
        llSetTimerEvent(0);
    }
}

state open
{
    state_entry()
    {
        llSetTimerEvent(10.0);
    }

    touch_start(integer n)
    {
        state closing;
    }

    timer()
    {
        state closing;
    }

    state_exit()
    {
        llSetTimerEvent(0);
    }
}

state closing
{
    state_entry()
    {
        gStep = STEPS;
        llSetTimerEvent(0.05);
    }

    timer()
    {
        swingTo(--gStep);
        if (gStep <= 0) state closed;
    }

    collision_start(integer n)
    {
        state opening;
    }

    state_exit()
    {
        llSetTimerEvent(0.0);
    }
}

state locked
{
    state_entry()
    {
        llSetText("Locked", <1.0, 0.2, 0.2>, 1.0);
    }

    touch_start(integer n)
    {
        if (llDetectedKey(0) == gOwner) state closed;
        else llRegionSayTo(llDetectedKey(0), 0, "The door is locked.");
    }

    on_rez(integer param)
    {
        llResetScript();
    }
}
