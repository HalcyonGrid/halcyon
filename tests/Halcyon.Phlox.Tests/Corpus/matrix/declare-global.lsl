// Generated: declare-global, every combination the compiler accepts.
integer g00 = 3;
float g10 = 3;
float g11 = 2.5;
string g22 = "s";
string g23 = "00000000-0000-0000-0000-000000000001";
key g32 = "s";
key g33 = "00000000-0000-0000-0000-000000000001";
vector g44 = <1.0, 2.0, 3.0>;
rotation g55 = <0.0, 0.0, 0.0, 1.0>;
list g66 = [1, 2.0, "x"];
// integer = integer literal
f0()
{
        llOwnerSay((string)g00);
}

// float = integer literal
f1()
{
        llOwnerSay((string)g10);
}

// float = float literal
f2()
{
        llOwnerSay((string)g11);
}

// string = string literal
f3()
{
        llOwnerSay((string)g22);
}

// string = key literal
f4()
{
        llOwnerSay((string)g23);
}

// key = string literal
f5()
{
        llOwnerSay((string)g32);
}

// key = key literal
f6()
{
        llOwnerSay((string)g33);
}

// vector = vector literal
f7()
{
        llOwnerSay((string)g44);
}

// rotation = rotation literal
f8()
{
        llOwnerSay((string)g55);
}

// list = list literal
f9()
{
        llOwnerSay((string)g66);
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
