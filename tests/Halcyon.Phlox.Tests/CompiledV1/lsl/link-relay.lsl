// Passes link messages on with the number raised, and remembers the last sender.
integer gRelayed;
key gLastId;

default
{
    link_message(integer sender, integer num, string str, key id)
    {
        gRelayed++;
        gLastId = id;
        llMessageLinked(LINK_SET, num + 1, str + "!", id);
        llMessageLinked(sender, gRelayed, llStringTrim(str, STRING_TRIM) + (string)num, NULL_KEY);
        llOwnerSay("relayed " + (string)gRelayed + " from " + (string)sender);
    }

    touch_start(integer n)
    {
        llMessageLinked(LINK_THIS, 0, "touch", gLastId);
    }
}
