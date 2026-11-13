// Generated: assign-shrassign-statement, every combination the compiler accepts.
// integer >>= integer
f0()
{
        integer a = 3;
        integer b = 3;
        a >>= b;
}

default
{
    state_entry()
    {
        f0();
    }
}
