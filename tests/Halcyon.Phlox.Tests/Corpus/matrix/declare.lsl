// Generated: declare, every combination the compiler accepts.
// integer = integer
f0()
{
        integer b = 3;
        integer a = b;
        llOwnerSay((string)a);
}

// float = integer
f1()
{
        integer b = 3;
        float a = b;
        llOwnerSay((string)a);
}

// float = float
f2()
{
        float b = 2.5;
        float a = b;
        llOwnerSay((string)a);
}

// string = string
f3()
{
        string b = "s";
        string a = b;
        llOwnerSay((string)a);
}

// string = key
f4()
{
        key b = "00000000-0000-0000-0000-000000000001";
        string a = b;
        llOwnerSay((string)a);
}

// key = string
f5()
{
        string b = "s";
        key a = b;
        llOwnerSay((string)a);
}

// key = key
f6()
{
        key b = "00000000-0000-0000-0000-000000000001";
        key a = b;
        llOwnerSay((string)a);
}

// vector = vector
f7()
{
        vector b = <1.0, 2.0, 3.0>;
        vector a = b;
        llOwnerSay((string)a);
}

// rotation = rotation
f8()
{
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        rotation a = b;
        llOwnerSay((string)a);
}

// list = list
f9()
{
        list b = [1, 2.0, "x"];
        list a = b;
        llOwnerSay((string)a);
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
