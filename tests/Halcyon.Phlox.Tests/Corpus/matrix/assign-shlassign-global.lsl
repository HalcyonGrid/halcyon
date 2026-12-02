// Generated: assign-shlassign-global, every combination the compiler accepts.
integer g00 = 3;
// integer <<= integer
f0()
{
        integer b = 3;
        g00 <<= b;
        llOwnerSay((string)(g00 <<= b));
}

default
{
    state_entry()
    {
        f0();
    }
}
