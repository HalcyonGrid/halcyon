// Generated: binary-ge, every combination the compiler accepts.
// integer >= integer
f0()
{
        integer a = 3;
        integer b = 3;
        llOwnerSay((string)(a >= b));
}

// integer >= float
f1()
{
        integer a = 3;
        float b = 2.5;
        llOwnerSay((string)(a >= b));
}

// float >= integer
f2()
{
        float a = 2.5;
        integer b = 3;
        llOwnerSay((string)(a >= b));
}

// float >= float
f3()
{
        float a = 2.5;
        float b = 2.5;
        llOwnerSay((string)(a >= b));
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
