// CRLF line endings throughout.
integer x = 1; // comment ending in CRLF
/* block
comment */
default
{
    state_entry()
    {
        string s = "a
b";
        llOwnerSay(s + (string)x);
    }
}
