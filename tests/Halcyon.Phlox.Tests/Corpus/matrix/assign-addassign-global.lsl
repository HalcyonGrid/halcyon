// Generated: assign-addassign-global, every combination the compiler accepts.
integer g00 = 3;
integer g01 = 3;
integer g06 = 3;
float g10 = 2.5;
float g11 = 2.5;
float g16 = 2.5;
string g22 = "s";
string g26 = "s";
key g36 = "00000000-0000-0000-0000-000000000001";
vector g44 = <1.0, 2.0, 3.0>;
vector g46 = <1.0, 2.0, 3.0>;
rotation g55 = <0.0, 0.0, 0.0, 1.0>;
rotation g56 = <0.0, 0.0, 0.0, 1.0>;
list g60 = [1, 2.0, "x"];
list g61 = [1, 2.0, "x"];
list g62 = [1, 2.0, "x"];
list g63 = [1, 2.0, "x"];
list g64 = [1, 2.0, "x"];
list g65 = [1, 2.0, "x"];
list g66 = [1, 2.0, "x"];
// integer += integer
f0()
{
        integer b = 3;
        g00 += b;
        llOwnerSay((string)(g00 += b));
}

// integer += float
f1()
{
        float b = 2.5;
        g01 += b;
        llOwnerSay((string)(g01 += b));
}

// integer += list
f2()
{
        list b = [1, 2.0, "x"];
        g06 += b;
        llOwnerSay((string)(g06 += b));
}

// float += integer
f3()
{
        integer b = 3;
        g10 += b;
        llOwnerSay((string)(g10 += b));
}

// float += float
f4()
{
        float b = 2.5;
        g11 += b;
        llOwnerSay((string)(g11 += b));
}

// float += list
f5()
{
        list b = [1, 2.0, "x"];
        g16 += b;
        llOwnerSay((string)(g16 += b));
}

// string += string
f6()
{
        string b = "s";
        g22 += b;
        llOwnerSay((string)(g22 += b));
}

// string += list
f7()
{
        list b = [1, 2.0, "x"];
        g26 += b;
        llOwnerSay((string)(g26 += b));
}

// key += list
f8()
{
        list b = [1, 2.0, "x"];
        g36 += b;
        llOwnerSay((string)(g36 += b));
}

// vector += vector
f9()
{
        vector b = <1.0, 2.0, 3.0>;
        g44 += b;
        llOwnerSay((string)(g44 += b));
}

// vector += list
f10()
{
        list b = [1, 2.0, "x"];
        g46 += b;
        llOwnerSay((string)(g46 += b));
}

// rotation += rotation
f11()
{
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        g55 += b;
        llOwnerSay((string)(g55 += b));
}

// rotation += list
f12()
{
        list b = [1, 2.0, "x"];
        g56 += b;
        llOwnerSay((string)(g56 += b));
}

// list += integer
f13()
{
        integer b = 3;
        g60 += b;
        llOwnerSay((string)(g60 += b));
}

// list += float
f14()
{
        float b = 2.5;
        g61 += b;
        llOwnerSay((string)(g61 += b));
}

// list += string
f15()
{
        string b = "s";
        g62 += b;
        llOwnerSay((string)(g62 += b));
}

// list += key
f16()
{
        key b = "00000000-0000-0000-0000-000000000001";
        g63 += b;
        llOwnerSay((string)(g63 += b));
}

// list += vector
f17()
{
        vector b = <1.0, 2.0, 3.0>;
        g64 += b;
        llOwnerSay((string)(g64 += b));
}

// list += rotation
f18()
{
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        g65 += b;
        llOwnerSay((string)(g65 += b));
}

// list += list
f19()
{
        list b = [1, 2.0, "x"];
        g66 += b;
        llOwnerSay((string)(g66 += b));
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
        f11();
        f12();
        f13();
        f14();
        f15();
        f16();
        f17();
        f18();
        f19();
    }
}
