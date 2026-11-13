// Generated: assign-assign-global, every combination the compiler accepts.
integer g00 = 3;
float g10 = 2.5;
float g11 = 2.5;
string g22 = "s";
string g23 = "s";
key g32 = "00000000-0000-0000-0000-000000000001";
key g33 = "00000000-0000-0000-0000-000000000001";
vector g44 = <1.0, 2.0, 3.0>;
rotation g55 = <0.0, 0.0, 0.0, 1.0>;
list g66 = [1, 2.0, "x"];
// integer = integer
f0()
{
        integer b = 3;
        g00 = b;
        llOwnerSay((string)(g00 = b));
}

// float = integer
f1()
{
        integer b = 3;
        g10 = b;
        llOwnerSay((string)(g10 = b));
}

// float = float
f2()
{
        float b = 2.5;
        g11 = b;
        llOwnerSay((string)(g11 = b));
}

// string = string
f3()
{
        string b = "s";
        g22 = b;
        llOwnerSay((string)(g22 = b));
}

// string = key
f4()
{
        key b = "00000000-0000-0000-0000-000000000001";
        g23 = b;
        llOwnerSay((string)(g23 = b));
}

// key = string
f5()
{
        string b = "s";
        g32 = b;
        llOwnerSay((string)(g32 = b));
}

// key = key
f6()
{
        key b = "00000000-0000-0000-0000-000000000001";
        g33 = b;
        llOwnerSay((string)(g33 = b));
}

// vector = vector
f7()
{
        vector b = <1.0, 2.0, 3.0>;
        g44 = b;
        llOwnerSay((string)(g44 = b));
}

// rotation = rotation
f8()
{
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        g55 = b;
        llOwnerSay((string)(g55 = b));
}

// list = list
f9()
{
        list b = [1, 2.0, "x"];
        g66 = b;
        llOwnerSay((string)(g66 = b));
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
