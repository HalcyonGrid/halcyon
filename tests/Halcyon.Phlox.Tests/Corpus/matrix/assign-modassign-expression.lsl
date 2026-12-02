// Generated: assign-modassign-expression, every combination the compiler accepts.
// integer %= integer
f0()
{
        integer a = 3;
        integer b = 3;
        llOwnerSay((string)(a %= b));
}

// vector %= vector
f1()
{
        vector a = <1.0, 2.0, 3.0>;
        vector b = <1.0, 2.0, 3.0>;
        llOwnerSay((string)(a %= b));
}

default
{
    state_entry()
    {
        f0();
        f1();
    }
}
