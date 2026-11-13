// Generated: assign-assign-global, every combination the compiler rejects.
integer g01 = 3;
integer g02 = 3;
integer g03 = 3;
integer g04 = 3;
integer g05 = 3;
integer g06 = 3;
float g12 = 2.5;
float g13 = 2.5;
float g14 = 2.5;
float g15 = 2.5;
float g16 = 2.5;
string g20 = "s";
string g21 = "s";
string g24 = "s";
string g25 = "s";
string g26 = "s";
key g30 = "00000000-0000-0000-0000-000000000001";
key g31 = "00000000-0000-0000-0000-000000000001";
key g34 = "00000000-0000-0000-0000-000000000001";
key g35 = "00000000-0000-0000-0000-000000000001";
key g36 = "00000000-0000-0000-0000-000000000001";
vector g40 = <1.0, 2.0, 3.0>;
vector g41 = <1.0, 2.0, 3.0>;
vector g42 = <1.0, 2.0, 3.0>;
vector g43 = <1.0, 2.0, 3.0>;
vector g45 = <1.0, 2.0, 3.0>;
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
// integer = float
f0()
{
        float b = 2.5;
        g01 = b;
        llOwnerSay((string)(g01 = b));
}

// integer = string
f1()
{
        string b = "s";
        g02 = b;
        llOwnerSay((string)(g02 = b));
}

// integer = key
f2()
{
        key b = "00000000-0000-0000-0000-000000000001";
        g03 = b;
        llOwnerSay((string)(g03 = b));
}

// integer = vector
f3()
{
        vector b = <1.0, 2.0, 3.0>;
        g04 = b;
        llOwnerSay((string)(g04 = b));
}

// integer = rotation
f4()
{
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        g05 = b;
        llOwnerSay((string)(g05 = b));
}

// integer = list
f5()
{
        list b = [1, 2.0, "x"];
        g06 = b;
        llOwnerSay((string)(g06 = b));
}

// float = string
f6()
{
        string b = "s";
        g12 = b;
        llOwnerSay((string)(g12 = b));
}

// float = key
f7()
{
        key b = "00000000-0000-0000-0000-000000000001";
        g13 = b;
        llOwnerSay((string)(g13 = b));
}

// float = vector
f8()
{
        vector b = <1.0, 2.0, 3.0>;
        g14 = b;
        llOwnerSay((string)(g14 = b));
}

// float = rotation
f9()
{
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        g15 = b;
        llOwnerSay((string)(g15 = b));
}

// float = list
f10()
{
        list b = [1, 2.0, "x"];
        g16 = b;
        llOwnerSay((string)(g16 = b));
}

// string = integer
f11()
{
        integer b = 3;
        g20 = b;
        llOwnerSay((string)(g20 = b));
}

// string = float
f12()
{
        float b = 2.5;
        g21 = b;
        llOwnerSay((string)(g21 = b));
}

// string = vector
f13()
{
        vector b = <1.0, 2.0, 3.0>;
        g24 = b;
        llOwnerSay((string)(g24 = b));
}

// string = rotation
f14()
{
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        g25 = b;
        llOwnerSay((string)(g25 = b));
}

// string = list
f15()
{
        list b = [1, 2.0, "x"];
        g26 = b;
        llOwnerSay((string)(g26 = b));
}

// key = integer
f16()
{
        integer b = 3;
        g30 = b;
        llOwnerSay((string)(g30 = b));
}

// key = float
f17()
{
        float b = 2.5;
        g31 = b;
        llOwnerSay((string)(g31 = b));
}

// key = vector
f18()
{
        vector b = <1.0, 2.0, 3.0>;
        g34 = b;
        llOwnerSay((string)(g34 = b));
}

// key = rotation
f19()
{
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        g35 = b;
        llOwnerSay((string)(g35 = b));
}

// key = list
f20()
{
        list b = [1, 2.0, "x"];
        g36 = b;
        llOwnerSay((string)(g36 = b));
}

// vector = integer
f21()
{
        integer b = 3;
        g40 = b;
        llOwnerSay((string)(g40 = b));
}

// vector = float
f22()
{
        float b = 2.5;
        g41 = b;
        llOwnerSay((string)(g41 = b));
}

// vector = string
f23()
{
        string b = "s";
        g42 = b;
        llOwnerSay((string)(g42 = b));
}

// vector = key
f24()
{
        key b = "00000000-0000-0000-0000-000000000001";
        g43 = b;
        llOwnerSay((string)(g43 = b));
}

// vector = rotation
f25()
{
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        g45 = b;
        llOwnerSay((string)(g45 = b));
}

// vector = list
f26()
{
        list b = [1, 2.0, "x"];
        g46 = b;
        llOwnerSay((string)(g46 = b));
}

// rotation = integer
f27()
{
        integer b = 3;
        g50 = b;
        llOwnerSay((string)(g50 = b));
}

// rotation = float
f28()
{
        float b = 2.5;
        g51 = b;
        llOwnerSay((string)(g51 = b));
}

// rotation = string
f29()
{
        string b = "s";
        g52 = b;
        llOwnerSay((string)(g52 = b));
}

// rotation = key
f30()
{
        key b = "00000000-0000-0000-0000-000000000001";
        g53 = b;
        llOwnerSay((string)(g53 = b));
}

// rotation = vector
f31()
{
        vector b = <1.0, 2.0, 3.0>;
        g54 = b;
        llOwnerSay((string)(g54 = b));
}

// rotation = list
f32()
{
        list b = [1, 2.0, "x"];
        g56 = b;
        llOwnerSay((string)(g56 = b));
}

// list = integer
f33()
{
        integer b = 3;
        g60 = b;
        llOwnerSay((string)(g60 = b));
}

// list = float
f34()
{
        float b = 2.5;
        g61 = b;
        llOwnerSay((string)(g61 = b));
}

// list = string
f35()
{
        string b = "s";
        g62 = b;
        llOwnerSay((string)(g62 = b));
}

// list = key
f36()
{
        key b = "00000000-0000-0000-0000-000000000001";
        g63 = b;
        llOwnerSay((string)(g63 = b));
}

// list = vector
f37()
{
        vector b = <1.0, 2.0, 3.0>;
        g64 = b;
        llOwnerSay((string)(g64 = b));
}

// list = rotation
f38()
{
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        g65 = b;
        llOwnerSay((string)(g65 = b));
}

default
{
    state_entry()
    {
    }
}
