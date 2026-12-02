// The sun and moon direction functions (LSL alignment, handoff brief 67 item 6), each called once: the table indexes llGetSunDirection (177, as before) and 575 to 577 are part of the compiled script.
vector gVec;

default
{
    state_entry()
    {
        gVec = llGetSunDirection();
        gVec = llGetRegionSunDirection();
        gVec = llGetMoonDirection();
        gVec = llGetRegionMoonDirection();
    }
}
