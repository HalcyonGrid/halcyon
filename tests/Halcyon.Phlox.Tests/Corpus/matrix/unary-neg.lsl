// Generated: unary-neg, every combination the compiler accepts.
// -integer
f0()
{
        integer a = 3;
        llOwnerSay((string)(-a));
}

// -float
f1()
{
        float a = 2.5;
        llOwnerSay((string)(-a));
}

// -vector
f2()
{
        vector a = <1.0, 2.0, 3.0>;
        llOwnerSay((string)(-a));
}

// -rotation
f3()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        llOwnerSay((string)(-a));
}

default
{
    state_entry()
    {
        f0();
        f1();
        f2();
        f3();
    }
}
