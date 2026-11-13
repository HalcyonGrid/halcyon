// Generated: assign-subassign-expression, every combination the compiler accepts.
// integer -= integer
f0()
{
        integer a = 3;
        integer b = 3;
        llOwnerSay((string)(a -= b));
}

// integer -= float
f1()
{
        integer a = 3;
        float b = 2.5;
        llOwnerSay((string)(a -= b));
}

// float -= integer
f2()
{
        float a = 2.5;
        integer b = 3;
        llOwnerSay((string)(a -= b));
}

// float -= float
f3()
{
        float a = 2.5;
        float b = 2.5;
        llOwnerSay((string)(a -= b));
}

// vector -= vector
f4()
{
        vector a = <1.0, 2.0, 3.0>;
        vector b = <1.0, 2.0, 3.0>;
        llOwnerSay((string)(a -= b));
}

// rotation -= rotation
f5()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        llOwnerSay((string)(a -= b));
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
