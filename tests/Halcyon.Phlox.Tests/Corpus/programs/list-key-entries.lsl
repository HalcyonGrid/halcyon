// Which entries of a list are keys (handoff brief 69): an entry whose type in the script is key is marked after the list is built or added to (list.key); an entry of type string, integer, float,
// vector or rotation is not, whatever its text looks like.
key gOwner;
list gGuests;
list gMixed;

addGuest(key who, string label)
{
    gGuests += who;
    gGuests = gGuests + label;
    gGuests = who + gGuests;
    gGuests = gGuests + [who, label];
    gGuests = gGuests + (list)who;
}

default
{
    state_entry()
    {
        gOwner = llGetOwner();
        key anon = NULL_KEY;
        string text = (string)gOwner;
        gMixed = [gOwner, text, 1, 2.5, <1.0, 2.0, 3.0>, (key)text, (string)anon, llGetKey(), llList2Key(gGuests, 0), NULL_KEY];
        gMixed = (list)anon;
        gMixed = [];
        gMixed += anon;
        gMixed += text;
        addGuest(gOwner, text);
        if (llGetListEntryType(gGuests, 0) == TYPE_KEY)
        {
            llSay(0, "the first guest is a key");
        }
    }
}
