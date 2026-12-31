// The Hello box of the Compose test grid's world: says Hello in local chat when touched and every 60 seconds.
// Checked by hand in a viewer: scripts run and chat.

default
{
    state_entry()
    {
        llSetTimerEvent(60.0);
    }

    touch_start(integer total_number)
    {
        llSay(0, "Hello");
    }

    timer()
    {
        llSay(0, "Hello");
    }
}
