// Generated: assign-addassign-global, every combination the compiler rejects.
integer g02 = 3;
integer g03 = 3;
integer g04 = 3;
integer g05 = 3;
float g12 = 2.5;
float g13 = 2.5;
float g14 = 2.5;
float g15 = 2.5;
string g20 = "s";
string g21 = "s";
string g23 = "s";
string g24 = "s";
string g25 = "s";
key g30 = "00000000-0000-0000-0000-000000000001";
key g31 = "00000000-0000-0000-0000-000000000001";
key g32 = "00000000-0000-0000-0000-000000000001";
key g33 = "00000000-0000-0000-0000-000000000001";
key g34 = "00000000-0000-0000-0000-000000000001";
key g35 = "00000000-0000-0000-0000-000000000001";
vector g40 = <1.0, 2.0, 3.0>;
vector g41 = <1.0, 2.0, 3.0>;
vector g42 = <1.0, 2.0, 3.0>;
vector g43 = <1.0, 2.0, 3.0>;
vector g45 = <1.0, 2.0, 3.0>;
rotation g50 = <0.0, 0.0, 0.0, 1.0>;
rotation g51 = <0.0, 0.0, 0.0, 1.0>;
rotation g52 = <0.0, 0.0, 0.0, 1.0>;
rotation g53 = <0.0, 0.0, 0.0, 1.0>;
rotation g54 = <0.0, 0.0, 0.0, 1.0>;
// integer += string
f0()
{
        string b = "s";
        g02 += b;
        llOwnerSay((string)(g02 += b));
}

// integer += key
f1()
{
        key b = "00000000-0000-0000-0000-000000000001";
        g03 += b;
        llOwnerSay((string)(g03 += b));
}

// integer += vector
f2()
{
        vector b = <1.0, 2.0, 3.0>;
        g04 += b;
        llOwnerSay((string)(g04 += b));
}

// integer += rotation
f3()
{
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        g05 += b;
        llOwnerSay((string)(g05 += b));
}

// float += string
f4()
{
        string b = "s";
        g12 += b;
        llOwnerSay((string)(g12 += b));
}

// float += key
f5()
{
        key b = "00000000-0000-0000-0000-000000000001";
        g13 += b;
        llOwnerSay((string)(g13 += b));
}

// float += vector
f6()
{
        vector b = <1.0, 2.0, 3.0>;
        g14 += b;
        llOwnerSay((string)(g14 += b));
}

// float += rotation
f7()
{
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        g15 += b;
        llOwnerSay((string)(g15 += b));
}

// string += integer
f8()
{
        integer b = 3;
        g20 += b;
        llOwnerSay((string)(g20 += b));
}

// string += float
f9()
{
        float b = 2.5;
        g21 += b;
        llOwnerSay((string)(g21 += b));
}

// string += key
f10()
{
        key b = "00000000-0000-0000-0000-000000000001";
        g23 += b;
        llOwnerSay((string)(g23 += b));
}

// string += vector
f11()
{
        vector b = <1.0, 2.0, 3.0>;
        g24 += b;
        llOwnerSay((string)(g24 += b));
}

// string += rotation
f12()
{
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        g25 += b;
        llOwnerSay((string)(g25 += b));
}

// key += integer
f13()
{
        integer b = 3;
        g30 += b;
        llOwnerSay((string)(g30 += b));
}

// key += float
f14()
{
        float b = 2.5;
        g31 += b;
        llOwnerSay((string)(g31 += b));
}

// key += string
f15()
{
        string b = "s";
        g32 += b;
        llOwnerSay((string)(g32 += b));
}

// key += key
f16()
{
        key b = "00000000-0000-0000-0000-000000000001";
        g33 += b;
        llOwnerSay((string)(g33 += b));
}

// key += vector
f17()
{
        vector b = <1.0, 2.0, 3.0>;
        g34 += b;
        llOwnerSay((string)(g34 += b));
}

// key += rotation
f18()
{
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        g35 += b;
        llOwnerSay((string)(g35 += b));
}

// vector += integer
f19()
{
        integer b = 3;
        g40 += b;
        llOwnerSay((string)(g40 += b));
}

// vector += float
f20()
{
        float b = 2.5;
        g41 += b;
        llOwnerSay((string)(g41 += b));
}

// vector += string
f21()
{
        string b = "s";
        g42 += b;
        llOwnerSay((string)(g42 += b));
}

// vector += key
f22()
{
        key b = "00000000-0000-0000-0000-000000000001";
        g43 += b;
        llOwnerSay((string)(g43 += b));
}

// vector += rotation
f23()
{
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        g45 += b;
        llOwnerSay((string)(g45 += b));
}

// rotation += integer
f24()
{
        integer b = 3;
        g50 += b;
        llOwnerSay((string)(g50 += b));
}

// rotation += float
f25()
{
        float b = 2.5;
        g51 += b;
        llOwnerSay((string)(g51 += b));
}

// rotation += string
f26()
{
        string b = "s";
        g52 += b;
        llOwnerSay((string)(g52 += b));
}

// rotation += key
f27()
{
        key b = "00000000-0000-0000-0000-000000000001";
        g53 += b;
        llOwnerSay((string)(g53 += b));
}

// rotation += vector
f28()
{
        vector b = <1.0, 2.0, 3.0>;
        g54 += b;
        llOwnerSay((string)(g54 += b));
}

default
{
    state_entry()
    {
    }
}
