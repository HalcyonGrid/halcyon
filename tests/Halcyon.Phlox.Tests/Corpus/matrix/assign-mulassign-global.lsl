// Generated: assign-mulassign-global, every combination the compiler accepts.
integer g00 = 3;
integer g01 = 3;
integer g04 = 3;
float g10 = 2.5;
float g11 = 2.5;
float g14 = 2.5;
vector g40 = <1.0, 2.0, 3.0>;
vector g41 = <1.0, 2.0, 3.0>;
vector g44 = <1.0, 2.0, 3.0>;
vector g45 = <1.0, 2.0, 3.0>;
rotation g55 = <0.0, 0.0, 0.0, 1.0>;
// integer *= integer
f0()
{
        integer b = 3;
        g00 *= b;
        llOwnerSay((string)(g00 *= b));
}

// integer *= float
f1()
{
        float b = 2.5;
        g01 *= b;
        llOwnerSay((string)(g01 *= b));
}

// integer *= vector
f2()
{
        vector b = <1.0, 2.0, 3.0>;
        g04 *= b;
        llOwnerSay((string)(g04 *= b));
}

// float *= integer
f3()
{
        integer b = 3;
        g10 *= b;
        llOwnerSay((string)(g10 *= b));
}

// float *= float
f4()
{
        float b = 2.5;
        g11 *= b;
        llOwnerSay((string)(g11 *= b));
}

// float *= vector
f5()
{
        vector b = <1.0, 2.0, 3.0>;
        g14 *= b;
        llOwnerSay((string)(g14 *= b));
}

// vector *= integer
f6()
{
        integer b = 3;
        g40 *= b;
        llOwnerSay((string)(g40 *= b));
}

// vector *= float
f7()
{
        float b = 2.5;
        g41 *= b;
        llOwnerSay((string)(g41 *= b));
}

// vector *= vector
f8()
{
        vector b = <1.0, 2.0, 3.0>;
        g44 *= b;
        llOwnerSay((string)(g44 *= b));
}

// vector *= rotation
f9()
{
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        g45 *= b;
        llOwnerSay((string)(g45 *= b));
}

// rotation *= rotation
f10()
{
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        g55 *= b;
        llOwnerSay((string)(g55 *= b));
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
        f6();
        f7();
        f8();
        f9();
        f10();
    }
}
