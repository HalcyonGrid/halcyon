// The mover of the walk field (region B): a non-physical platform that travels by the vector in its description (<0,0,3> rises 3 m, <6,0,0> slides 6 m east), waits, and comes back, again and again.
// It moves in small llSetPos steps, the way a resident's elevator script does, from the place it has when the script starts.
// Checklist: avatars against objects, riding (docs/physics-validation.md, check 19).

integer STEPS = 10;

vector home;
vector travel;
integer out;

default
{
    state_entry()
    {
        home = llGetPos();
        travel = (vector)llGetObjectDesc();
        out = TRUE;
        llSetTimerEvent(5.0);
    }

    timer()
    {
        integer i;
        for (i = 1; i <= STEPS; ++i)
        {
            float fraction = (float)i / (float)STEPS;
            if (!out)
                fraction = 1.0 - fraction;
            llSetPos(home + travel * fraction);
        }
        out = !out;
    }
}
