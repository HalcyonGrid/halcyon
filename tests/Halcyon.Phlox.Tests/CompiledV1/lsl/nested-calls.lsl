// Functions calling functions, with a sleep at the bottom of the stack and a result built on the way back.
integer gResult;
string gTrail;

integer descend(integer n, string tag)
{
    if (n == 0)
    {
        llSleep(1.0);
        gTrail = gTrail + "bottom";
        return 100;
    }
    gTrail = gTrail + tag + (string)n + ">";
    integer below = descend(n - 1, tag);
    return below + n;
}

integer outer(integer n)
{
    integer total = descend(n, "d");
    return total * 2;
}

default
{
    state_entry()
    {
        gResult = outer(3);
        llOwnerSay("result " + (string)gResult + " trail " + gTrail);
    }

    touch_start(integer n)
    {
        gResult = outer(1);
        llOwnerSay("again " + (string)gResult);
    }
}
