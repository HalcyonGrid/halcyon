// The sun and moon direction functions, each called once: the table indexes llGetSunDirection (177) and 575 to 577 are part of the compiled script.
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
