// Generated: assign-mulassign-expression, every combination the compiler accepts.
// integer *= integer
f0()
{
        integer a = 3;
        integer b = 3;
        llOwnerSay((string)(a *= b));
}

// integer *= float
f1()
{
        integer a = 3;
        float b = 2.5;
        llOwnerSay((string)(a *= b));
}

// integer *= vector
f2()
{
        integer a = 3;
        vector b = <1.0, 2.0, 3.0>;
        llOwnerSay((string)(a *= b));
}

// float *= integer
f3()
{
        float a = 2.5;
        integer b = 3;
        llOwnerSay((string)(a *= b));
}

// float *= float
f4()
{
        float a = 2.5;
        float b = 2.5;
        llOwnerSay((string)(a *= b));
}

// float *= vector
f5()
{
        float a = 2.5;
        vector b = <1.0, 2.0, 3.0>;
        llOwnerSay((string)(a *= b));
}

// vector *= integer
f6()
{
        vector a = <1.0, 2.0, 3.0>;
        integer b = 3;
        llOwnerSay((string)(a *= b));
}

// vector *= float
f7()
{
        vector a = <1.0, 2.0, 3.0>;
        float b = 2.5;
        llOwnerSay((string)(a *= b));
}

// vector *= vector
f8()
{
        vector a = <1.0, 2.0, 3.0>;
        vector b = <1.0, 2.0, 3.0>;
        llOwnerSay((string)(a *= b));
}

// vector *= rotation
f9()
{
        vector a = <1.0, 2.0, 3.0>;
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        llOwnerSay((string)(a *= b));
}

// rotation *= rotation
f10()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        llOwnerSay((string)(a *= b));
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
