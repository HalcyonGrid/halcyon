// Generated: assign-shlassign-expression, every combination the compiler accepts.
// integer <<= integer
f0()
{
        integer a = 3;
        integer b = 3;
        llOwnerSay((string)(a <<= b));
}

default
{
    state_entry()
    {
        f0();
    }
}
