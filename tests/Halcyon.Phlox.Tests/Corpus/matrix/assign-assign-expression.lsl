// Generated: assign-assign-expression, every combination the compiler accepts.
// integer = integer
f0()
{
        integer a = 3;
        integer b = 3;
        llOwnerSay((string)(a = b));
}

// float = integer
f1()
{
        float a = 2.5;
        integer b = 3;
        llOwnerSay((string)(a = b));
}

// float = float
f2()
{
        float a = 2.5;
        float b = 2.5;
        llOwnerSay((string)(a = b));
}

// string = string
f3()
{
        string a = "s";
        string b = "s";
        llOwnerSay((string)(a = b));
}

// string = key
f4()
{
        string a = "s";
        key b = "00000000-0000-0000-0000-000000000001";
        llOwnerSay((string)(a = b));
}

// key = string
f5()
{
        key a = "00000000-0000-0000-0000-000000000001";
        string b = "s";
        llOwnerSay((string)(a = b));
}

// key = key
f6()
{
        key a = "00000000-0000-0000-0000-000000000001";
        key b = "00000000-0000-0000-0000-000000000001";
        llOwnerSay((string)(a = b));
}

// vector = vector
f7()
{
        vector a = <1.0, 2.0, 3.0>;
        vector b = <1.0, 2.0, 3.0>;
        llOwnerSay((string)(a = b));
}

// rotation = rotation
f8()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        llOwnerSay((string)(a = b));
}

// list = list
f9()
{
        list a = [1, 2.0, "x"];
        list b = [1, 2.0, "x"];
        llOwnerSay((string)(a = b));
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
    }
}
