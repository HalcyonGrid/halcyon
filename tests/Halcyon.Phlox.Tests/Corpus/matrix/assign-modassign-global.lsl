// Generated: assign-modassign-global, every combination the compiler accepts.
integer g00 = 3;
vector g44 = <1.0, 2.0, 3.0>;
// integer %= integer
f0()
{
        integer b = 3;
        g00 %= b;
        llOwnerSay((string)(g00 %= b));
}

// vector %= vector
f1()
{
        vector b = <1.0, 2.0, 3.0>;
        g44 %= b;
        llOwnerSay((string)(g44 %= b));
}

default
{
    state_entry()
    {
        f0();
        f1();
    }
}
