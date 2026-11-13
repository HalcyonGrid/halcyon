// Generated: assign-subassign-global, every combination the compiler rejects.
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
list g66 = [1, 2.0, "x"];
// integer -= string
f0()
{
        string b = "s";
        g02 -= b;
        llOwnerSay((string)(g02 -= b));
}

// integer -= key
f1()
{
        key b = "00000000-0000-0000-0000-000000000001";
        g03 -= b;
        llOwnerSay((string)(g03 -= b));
}

// integer -= vector
f2()
{
        vector b = <1.0, 2.0, 3.0>;
        g04 -= b;
        llOwnerSay((string)(g04 -= b));
}

// integer -= rotation
f3()
{
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        g05 -= b;
        llOwnerSay((string)(g05 -= b));
}

// integer -= list
f4()
{
        list b = [1, 2.0, "x"];
        g06 -= b;
        llOwnerSay((string)(g06 -= b));
}

// float -= string
f5()
{
        string b = "s";
        g12 -= b;
        llOwnerSay((string)(g12 -= b));
}

// float -= key
f6()
{
        key b = "00000000-0000-0000-0000-000000000001";
        g13 -= b;
        llOwnerSay((string)(g13 -= b));
}

// float -= vector
f7()
{
        vector b = <1.0, 2.0, 3.0>;
        g14 -= b;
        llOwnerSay((string)(g14 -= b));
}

// float -= rotation
f8()
{
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        g15 -= b;
        llOwnerSay((string)(g15 -= b));
}

// float -= list
f9()
{
        list b = [1, 2.0, "x"];
        g16 -= b;
        llOwnerSay((string)(g16 -= b));
}

// string -= integer
f10()
{
        integer b = 3;
        g20 -= b;
        llOwnerSay((string)(g20 -= b));
}

// string -= float
f11()
{
        float b = 2.5;
        g21 -= b;
        llOwnerSay((string)(g21 -= b));
}

// string -= string
f12()
{
        string b = "s";
        g22 -= b;
        llOwnerSay((string)(g22 -= b));
}

// string -= key
f13()
{
        key b = "00000000-0000-0000-0000-000000000001";
        g23 -= b;
        llOwnerSay((string)(g23 -= b));
}

// string -= vector
f14()
{
        vector b = <1.0, 2.0, 3.0>;
        g24 -= b;
        llOwnerSay((string)(g24 -= b));
}

// string -= rotation
f15()
{
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        g25 -= b;
        llOwnerSay((string)(g25 -= b));
}

// string -= list
f16()
{
        list b = [1, 2.0, "x"];
        g26 -= b;
        llOwnerSay((string)(g26 -= b));
}

// key -= integer
f17()
{
        integer b = 3;
        g30 -= b;
        llOwnerSay((string)(g30 -= b));
}

// key -= float
f18()
{
        float b = 2.5;
        g31 -= b;
        llOwnerSay((string)(g31 -= b));
}

// key -= string
f19()
{
        string b = "s";
        g32 -= b;
        llOwnerSay((string)(g32 -= b));
}

// key -= key
f20()
{
        key b = "00000000-0000-0000-0000-000000000001";
        g33 -= b;
        llOwnerSay((string)(g33 -= b));
}

// key -= vector
f21()
{
        vector b = <1.0, 2.0, 3.0>;
        g34 -= b;
        llOwnerSay((string)(g34 -= b));
}

// key -= rotation
f22()
{
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        g35 -= b;
        llOwnerSay((string)(g35 -= b));
}

// key -= list
f23()
{
        list b = [1, 2.0, "x"];
        g36 -= b;
        llOwnerSay((string)(g36 -= b));
}

// vector -= integer
f24()
{
        integer b = 3;
        g40 -= b;
        llOwnerSay((string)(g40 -= b));
}

// vector -= float
f25()
{
        float b = 2.5;
        g41 -= b;
        llOwnerSay((string)(g41 -= b));
}

// vector -= string
f26()
{
        string b = "s";
        g42 -= b;
        llOwnerSay((string)(g42 -= b));
}

// vector -= key
f27()
{
        key b = "00000000-0000-0000-0000-000000000001";
        g43 -= b;
        llOwnerSay((string)(g43 -= b));
}

// vector -= rotation
f28()
{
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        g45 -= b;
        llOwnerSay((string)(g45 -= b));
}

// vector -= list
f29()
{
        list b = [1, 2.0, "x"];
        g46 -= b;
        llOwnerSay((string)(g46 -= b));
}

// rotation -= integer
f30()
{
        integer b = 3;
        g50 -= b;
        llOwnerSay((string)(g50 -= b));
}

// rotation -= float
f31()
{
        float b = 2.5;
        g51 -= b;
        llOwnerSay((string)(g51 -= b));
}

// rotation -= string
f32()
{
        string b = "s";
        g52 -= b;
        llOwnerSay((string)(g52 -= b));
}

// rotation -= key
f33()
{
        key b = "00000000-0000-0000-0000-000000000001";
        g53 -= b;
        llOwnerSay((string)(g53 -= b));
}

// rotation -= vector
f34()
{
        vector b = <1.0, 2.0, 3.0>;
        g54 -= b;
        llOwnerSay((string)(g54 -= b));
}

// rotation -= list
f35()
{
        list b = [1, 2.0, "x"];
        g56 -= b;
        llOwnerSay((string)(g56 -= b));
}

// list -= integer
f36()
{
        integer b = 3;
        g60 -= b;
        llOwnerSay((string)(g60 -= b));
}

// list -= float
f37()
{
        float b = 2.5;
        g61 -= b;
        llOwnerSay((string)(g61 -= b));
}

// list -= string
f38()
{
        string b = "s";
        g62 -= b;
        llOwnerSay((string)(g62 -= b));
}

// list -= key
f39()
{
        key b = "00000000-0000-0000-0000-000000000001";
        g63 -= b;
        llOwnerSay((string)(g63 -= b));
}

// list -= vector
f40()
{
        vector b = <1.0, 2.0, 3.0>;
        g64 -= b;
        llOwnerSay((string)(g64 -= b));
}

// list -= rotation
f41()
{
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        g65 -= b;
        llOwnerSay((string)(g65 -= b));
}

// list -= list
f42()
{
        list b = [1, 2.0, "x"];
        g66 -= b;
        llOwnerSay((string)(g66 -= b));
}

default
{
    state_entry()
    {
    }
}
