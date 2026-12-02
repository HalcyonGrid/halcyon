// A listener that answers what it hears and removes itself when told to.
integer gHandle;
integer gHeard;
string gLastSpeaker = "nobody";

default
{
    state_entry()
    {
        gHandle = llListen(0, "", NULL_KEY, "");
        llOwnerSay("listening on handle " + (string)gHandle);
    }

    listen(integer channel, string name, key id, string message)
    {
        gHeard++;
        gLastSpeaker = name;
        llOwnerSay(name + " said " + message + " on " + (string)channel + " (" + (string)gHeard + ")");
        if (message == "bye" || gHeard >= 2)
        {
            llListenRemove(gHandle);
            llOwnerSay("not listening");
        }
    }

    touch_start(integer n)
    {
        llSay(0, "I last heard " + gLastSpeaker);
    }
}
