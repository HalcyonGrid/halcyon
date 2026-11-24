// A long-running loop that sleeps between steps and never finishes on its own.
integer gSum;
integer gStep;
string gNote = "begin";

default
{
    state_entry()
    {
        integer i;
        for (i = 0; i < 100; i++)
        {
            gSum += i * 2;
            gStep = i;
            gNote = "step " + (string)i;
            llOwnerSay(gNote + " sum " + (string)gSum);
            llSleep(0.5);
        }
        llOwnerSay("loop ended");
    }

    touch_start(integer n)
    {
        gNote = "touched at " + (string)gStep;
    }
}
