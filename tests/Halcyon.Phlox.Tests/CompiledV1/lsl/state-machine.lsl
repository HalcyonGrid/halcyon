// Three states, changed by a touch, a timer and a link message, with a counter that outlives the changes.
integer gVisits;
string gLast = "none";

default
{
    state_entry()
    {
        gVisits++;
        gLast = "default";
        llOwnerSay("idle " + (string)gVisits);
    }

    touch_start(integer n)
    {
        gLast = "touched by " + llDetectedName(0);
        state active;
    }
}

state active
{
    state_entry()
    {
        gVisits++;
        llOwnerSay("active " + (string)gVisits + " after " + gLast);
        llSetTimerEvent(1.0);
    }

    timer()
    {
        gVisits += 10;
        state cooldown;
    }

    state_exit()
    {
        llSetTimerEvent(0.0);
        llOwnerSay("leaving active");
    }
}

state cooldown
{
    state_entry()
    {
        gVisits++;
        llOwnerSay("cooldown " + (string)gVisits);
    }

    link_message(integer sender, integer num, string str, key id)
    {
        gLast = str;
        llOwnerSay("woken by " + str + " " + (string)num);
        state default;
    }
}
