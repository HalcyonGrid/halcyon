// Generated: assign-subassign-global, every combination the compiler accepts.
integer g00 = 3;
integer g01 = 3;
float g10 = 2.5;
float g11 = 2.5;
vector g44 = <1.0, 2.0, 3.0>;
rotation g55 = <0.0, 0.0, 0.0, 1.0>;
// integer -= integer
f0()
{
        integer b = 3;
        g00 -= b;
        llOwnerSay((string)(g00 -= b));
}

// integer -= float
f1()
{
        float b = 2.5;
        g01 -= b;
        llOwnerSay((string)(g01 -= b));
}

// float -= integer
f2()
{
        integer b = 3;
        g10 -= b;
        llOwnerSay((string)(g10 -= b));
}

// float -= float
f3()
{
        float b = 2.5;
        g11 -= b;
        llOwnerSay((string)(g11 -= b));
}

// vector -= vector
f4()
{
        vector b = <1.0, 2.0, 3.0>;
        g44 -= b;
        llOwnerSay((string)(g44 -= b));
}

// rotation -= rotation
f5()
{
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        g55 -= b;
        llOwnerSay((string)(g55 -= b));
}

default
{
    state_entry()
    {
        f0();
        f1();
        f2();
        f3();
        f4();
        f5();
    }
}
