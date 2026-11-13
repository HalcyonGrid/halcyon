// Generated: assign-divassign-global, every combination the compiler accepts.
integer g00 = 3;
integer g01 = 3;
float g10 = 2.5;
float g11 = 2.5;
vector g40 = <1.0, 2.0, 3.0>;
vector g41 = <1.0, 2.0, 3.0>;
vector g45 = <1.0, 2.0, 3.0>;
rotation g55 = <0.0, 0.0, 0.0, 1.0>;
// integer /= integer
f0()
{
        integer b = 3;
        g00 /= b;
        llOwnerSay((string)(g00 /= b));
}

// integer /= float
f1()
{
        float b = 2.5;
        g01 /= b;
        llOwnerSay((string)(g01 /= b));
}

// float /= integer
f2()
{
        integer b = 3;
        g10 /= b;
        llOwnerSay((string)(g10 /= b));
}

// float /= float
f3()
{
        float b = 2.5;
        g11 /= b;
        llOwnerSay((string)(g11 /= b));
}

// vector /= integer
f4()
{
        integer b = 3;
        g40 /= b;
        llOwnerSay((string)(g40 /= b));
}

// vector /= float
f5()
{
        float b = 2.5;
        g41 /= b;
        llOwnerSay((string)(g41 /= b));
}

// vector /= rotation
f6()
{
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        g45 /= b;
        llOwnerSay((string)(g45 /= b));
}

// rotation /= rotation
f7()
{
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        g55 /= b;
        llOwnerSay((string)(g55 /= b));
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
    }
}
