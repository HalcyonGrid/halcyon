// Sensor-driven follower with vector math, rotations and a moving target.
float RANGE = 20.0;
float HOVER = 1.5;
key gTarget;
vector gHome;

vector offsetFrom(vector target, rotation facing)
{
    return target + <-1.0, 0.5, HOVER> * facing;
}

rotation faceTowards(vector from, vector to)
{
    vector fwd = llVecNorm(to - from);
    vector left = llVecNorm(<0.0, 0.0, 1.0> % fwd);
    vector up = fwd % left;
    return llAxes2Rot(fwd, left, up);
}

default
{
    state_entry()
    {
        gHome = llGetPos();
        llSensorRepeat("", NULL_KEY, AGENT, RANGE, PI, 1.0);
    }

    sensor(integer n)
    {
        integer i;
        float best = RANGE + 1;
        integer pick = -1;
        vector here = llGetPos();
        for (i = 0; i < n; i++)
        {
            float d = llVecDist(here, llDetectedPos(i));
            if (d < best) { best = d; pick = i; }
        }
        if (pick < 0) return;
        gTarget = llDetectedKey(pick);
        vector goal = offsetFrom(llDetectedPos(pick), llDetectedRot(pick));
        llSetRegionPos(here + (goal - here) * 0.5);
        llSetRot(faceTowards(here, llDetectedPos(pick)));
        vector v = goal - here;
        v.z = 0;
        if (llVecMag(v) < 0.1) v = ZERO_VECTOR;
    }

    no_sensor()
    {
        gTarget = NULL_KEY;
        if (llVecDist(llGetPos(), gHome) > 0.5) llSetRegionPos(gHome);
    }

    on_rez(integer p)
    {
        llResetScript();
    }
}
