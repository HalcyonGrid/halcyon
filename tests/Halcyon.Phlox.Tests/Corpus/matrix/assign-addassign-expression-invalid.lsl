// Generated: assign-addassign-expression, every combination the compiler rejects.
// integer += string
f0()
{
        integer a = 3;
        string b = "s";
        llOwnerSay((string)(a += b));
}

// integer += key
f1()
{
        integer a = 3;
        key b = "00000000-0000-0000-0000-000000000001";
        llOwnerSay((string)(a += b));
}

// integer += vector
f2()
{
        integer a = 3;
        vector b = <1.0, 2.0, 3.0>;
        llOwnerSay((string)(a += b));
}

// integer += rotation
f3()
{
        integer a = 3;
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        llOwnerSay((string)(a += b));
}

// float += string
f4()
{
        float a = 2.5;
        string b = "s";
        llOwnerSay((string)(a += b));
}

// float += key
f5()
{
        float a = 2.5;
        key b = "00000000-0000-0000-0000-000000000001";
        llOwnerSay((string)(a += b));
}

// float += vector
f6()
{
        float a = 2.5;
        vector b = <1.0, 2.0, 3.0>;
        llOwnerSay((string)(a += b));
}

// float += rotation
f7()
{
        float a = 2.5;
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        llOwnerSay((string)(a += b));
}

// string += integer
f8()
{
        string a = "s";
        integer b = 3;
        llOwnerSay((string)(a += b));
}

// string += float
f9()
{
        string a = "s";
        float b = 2.5;
        llOwnerSay((string)(a += b));
}

// string += key
f10()
{
        string a = "s";
        key b = "00000000-0000-0000-0000-000000000001";
        llOwnerSay((string)(a += b));
}

// string += vector
f11()
{
        string a = "s";
        vector b = <1.0, 2.0, 3.0>;
        llOwnerSay((string)(a += b));
}

// string += rotation
f12()
{
        string a = "s";
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        llOwnerSay((string)(a += b));
}

// key += integer
f13()
{
        key a = "00000000-0000-0000-0000-000000000001";
        integer b = 3;
        llOwnerSay((string)(a += b));
}

// key += float
f14()
{
        key a = "00000000-0000-0000-0000-000000000001";
        float b = 2.5;
        llOwnerSay((string)(a += b));
}

// key += string
f15()
{
        key a = "00000000-0000-0000-0000-000000000001";
        string b = "s";
        llOwnerSay((string)(a += b));
}

// key += key
f16()
{
        key a = "00000000-0000-0000-0000-000000000001";
        key b = "00000000-0000-0000-0000-000000000001";
        llOwnerSay((string)(a += b));
}

// key += vector
f17()
{
        key a = "00000000-0000-0000-0000-000000000001";
        vector b = <1.0, 2.0, 3.0>;
        llOwnerSay((string)(a += b));
}

// key += rotation
f18()
{
        key a = "00000000-0000-0000-0000-000000000001";
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        llOwnerSay((string)(a += b));
}

// vector += integer
f19()
{
        vector a = <1.0, 2.0, 3.0>;
        integer b = 3;
        llOwnerSay((string)(a += b));
}

// vector += float
f20()
{
        vector a = <1.0, 2.0, 3.0>;
        float b = 2.5;
        llOwnerSay((string)(a += b));
}

// vector += string
f21()
{
        vector a = <1.0, 2.0, 3.0>;
        string b = "s";
        llOwnerSay((string)(a += b));
}

// vector += key
f22()
{
        vector a = <1.0, 2.0, 3.0>;
        key b = "00000000-0000-0000-0000-000000000001";
        llOwnerSay((string)(a += b));
}

// vector += rotation
f23()
{
        vector a = <1.0, 2.0, 3.0>;
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        llOwnerSay((string)(a += b));
}

// rotation += integer
f24()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        integer b = 3;
        llOwnerSay((string)(a += b));
}

// rotation += float
f25()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        float b = 2.5;
        llOwnerSay((string)(a += b));
}

// rotation += string
f26()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        string b = "s";
        llOwnerSay((string)(a += b));
}

// rotation += key
f27()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        key b = "00000000-0000-0000-0000-000000000001";
        llOwnerSay((string)(a += b));
}

// rotation += vector
f28()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        vector b = <1.0, 2.0, 3.0>;
        llOwnerSay((string)(a += b));
}

default
{
    state_entry()
    {
    }
}
