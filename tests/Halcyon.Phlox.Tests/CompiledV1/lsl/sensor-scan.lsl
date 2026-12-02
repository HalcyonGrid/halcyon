// A repeating sensor that keeps the names it detected.
list gSeen;
integer gScans;
integer gEmpty;

default
{
    state_entry()
    {
        llSensorRepeat("", NULL_KEY, AGENT, 20.0, PI, 5.0);
        llOwnerSay("scanning");
    }

    sensor(integer n)
    {
        gScans++;
        string who = llDetectedName(0);
        vector where = llDetectedPos(0);
        gSeen += [who, where];
        llOwnerSay("saw " + who + " at " + (string)where + " scan " + (string)gScans);
    }

    no_sensor()
    {
        gEmpty++;
        llOwnerSay("nobody, " + (string)gEmpty);
    }
}
