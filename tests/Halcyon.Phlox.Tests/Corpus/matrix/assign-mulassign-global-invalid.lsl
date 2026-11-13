// Generated: assign-mulassign-global, every combination the compiler rejects.
integer g02 = 3;
integer g03 = 3;
integer g05 = 3;
integer g06 = 3;
float g12 = 2.5;
float g13 = 2.5;
float g15 = 2.5;
float g16 = 2.5;
string g20 = "s";
string g21 = "s";
string g22 = "s";
string g23 = "s";
string g24 = "s";
string g25 = "s";
string g26 = "s";
key g30 = "00000000-0000-0000-0000-000000000001";
key g31 = "00000000-0000-0000-0000-000000000001";
key g32 = "00000000-0000-0000-0000-000000000001";
key g33 = "00000000-0000-0000-0000-000000000001";
key g34 = "00000000-0000-0000-0000-000000000001";
key g35 = "00000000-0000-0000-0000-000000000001";
key g36 = "00000000-0000-0000-0000-000000000001";
vector g42 = <1.0, 2.0, 3.0>;
vector g43 = <1.0, 2.0, 3.0>;
vector g46 = <1.0, 2.0, 3.0>;
rotation g50 = <0.0, 0.0, 0.0, 1.0>;
rotation g51 = <0.0, 0.0, 0.0, 1.0>;
rotation g52 = <0.0, 0.0, 0.0, 1.0>;
rotation g53 = <0.0, 0.0, 0.0, 1.0>;
rotation g54 = <0.0, 0.0, 0.0, 1.0>;
rotation g56 = <0.0, 0.0, 0.0, 1.0>;
list g60 = [1, 2.0, "x"];
list g61 = [1, 2.0, "x"];
list g62 = [1, 2.0, "x"];
list g63 = [1, 2.0, "x"];
list g64 = [1, 2.0, "x"];
list g65 = [1, 2.0, "x"];
list g66 = [1, 2.0, "x"];
// integer *= string
f0()
{
        string b = "s";
        g02 *= b;
        llOwnerSay((string)(g02 *= b));
}

// integer *= key
f1()
{
        key b = "00000000-0000-0000-0000-000000000001";
        g03 *= b;
        llOwnerSay((string)(g03 *= b));
}

// integer *= rotation
f2()
{
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        g05 *= b;
        llOwnerSay((string)(g05 *= b));
}

// integer *= list
f3()
{
        list b = [1, 2.0, "x"];
        g06 *= b;
        llOwnerSay((string)(g06 *= b));
}

// float *= string
f4()
{
        string b = "s";
        g12 *= b;
        llOwnerSay((string)(g12 *= b));
}

// float *= key
f5()
{
        key b = "00000000-0000-0000-0000-000000000001";
        g13 *= b;
        llOwnerSay((string)(g13 *= b));
}

// float *= rotation
f6()
{
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        g15 *= b;
        llOwnerSay((string)(g15 *= b));
}

// float *= list
f7()
{
        list b = [1, 2.0, "x"];
        g16 *= b;
        llOwnerSay((string)(g16 *= b));
}

// string *= integer
f8()
{
        integer b = 3;
        g20 *= b;
        llOwnerSay((string)(g20 *= b));
}

// string *= float
f9()
{
        float b = 2.5;
        g21 *= b;
        llOwnerSay((string)(g21 *= b));
}

// string *= string
f10()
{
        string b = "s";
        g22 *= b;
        llOwnerSay((string)(g22 *= b));
}

// string *= key
f11()
{
        key b = "00000000-0000-0000-0000-000000000001";
        g23 *= b;
        llOwnerSay((string)(g23 *= b));
}

// string *= vector
f12()
{
        vector b = <1.0, 2.0, 3.0>;
        g24 *= b;
        llOwnerSay((string)(g24 *= b));
}

// string *= rotation
f13()
{
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        g25 *= b;
        llOwnerSay((string)(g25 *= b));
}

// string *= list
f14()
{
        list b = [1, 2.0, "x"];
        g26 *= b;
        llOwnerSay((string)(g26 *= b));
}

// key *= integer
f15()
{
        integer b = 3;
        g30 *= b;
        llOwnerSay((string)(g30 *= b));
}

// key *= float
f16()
{
        float b = 2.5;
        g31 *= b;
        llOwnerSay((string)(g31 *= b));
}

// key *= string
f17()
{
        string b = "s";
        g32 *= b;
        llOwnerSay((string)(g32 *= b));
}

// key *= key
f18()
{
        key b = "00000000-0000-0000-0000-000000000001";
        g33 *= b;
        llOwnerSay((string)(g33 *= b));
}

// key *= vector
f19()
{
        vector b = <1.0, 2.0, 3.0>;
        g34 *= b;
        llOwnerSay((string)(g34 *= b));
}

// key *= rotation
f20()
{
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        g35 *= b;
        llOwnerSay((string)(g35 *= b));
}

// key *= list
f21()
{
        list b = [1, 2.0, "x"];
        g36 *= b;
        llOwnerSay((string)(g36 *= b));
}

// vector *= string
f22()
{
        string b = "s";
        g42 *= b;
        llOwnerSay((string)(g42 *= b));
}

// vector *= key
f23()
{
        key b = "00000000-0000-0000-0000-000000000001";
        g43 *= b;
        llOwnerSay((string)(g43 *= b));
}

// vector *= list
f24()
{
        list b = [1, 2.0, "x"];
        g46 *= b;
        llOwnerSay((string)(g46 *= b));
}

// rotation *= integer
f25()
{
        integer b = 3;
        g50 *= b;
        llOwnerSay((string)(g50 *= b));
}

// rotation *= float
f26()
{
        float b = 2.5;
        g51 *= b;
        llOwnerSay((string)(g51 *= b));
}

// rotation *= string
f27()
{
        string b = "s";
        g52 *= b;
        llOwnerSay((string)(g52 *= b));
}

// rotation *= key
f28()
{
        key b = "00000000-0000-0000-0000-000000000001";
        g53 *= b;
        llOwnerSay((string)(g53 *= b));
}

// rotation *= vector
f29()
{
        vector b = <1.0, 2.0, 3.0>;
        g54 *= b;
        llOwnerSay((string)(g54 *= b));
}

// rotation *= list
f30()
{
        list b = [1, 2.0, "x"];
        g56 *= b;
        llOwnerSay((string)(g56 *= b));
}

// list *= integer
f31()
{
        integer b = 3;
        g60 *= b;
        llOwnerSay((string)(g60 *= b));
}

// list *= float
f32()
{
        float b = 2.5;
        g61 *= b;
        llOwnerSay((string)(g61 *= b));
}

// list *= string
f33()
{
        string b = "s";
        g62 *= b;
        llOwnerSay((string)(g62 *= b));
}

// list *= key
f34()
{
        key b = "00000000-0000-0000-0000-000000000001";
        g63 *= b;
        llOwnerSay((string)(g63 *= b));
}

// list *= vector
f35()
{
        vector b = <1.0, 2.0, 3.0>;
        g64 *= b;
        llOwnerSay((string)(g64 *= b));
}

// list *= rotation
f36()
{
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        g65 *= b;
        llOwnerSay((string)(g65 *= b));
}

// list *= list
f37()
{
        list b = [1, 2.0, "x"];
        g66 *= b;
        llOwnerSay((string)(g66 *= b));
}

default
{
    state_entry()
    {
    }
}
