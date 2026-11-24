// A timer that counts, keeps a list of what it saw, and stops itself.
integer gTicks;
float gStep = 0.5;
list gLog;

default
{
    state_entry()
    {
        gTicks = 0;
        llSetTimerEvent(gStep);
        llOwnerSay("start");
    }

    timer()
    {
        gTicks++;
        gLog += [gTicks, (string)gTicks];
        llOwnerSay("tick " + (string)gTicks);
        if (gTicks >= 3)
        {
            llSetTimerEvent(0.0);
            llOwnerSay("done " + llDumpList2String(gLog, ","));
        }
    }

    touch_start(integer n)
    {
        gTicks += 10;
        llOwnerSay("touched " + llDetectedName(0));
    }
}
