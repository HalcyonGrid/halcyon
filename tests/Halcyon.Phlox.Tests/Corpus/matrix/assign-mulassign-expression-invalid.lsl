// Generated: assign-mulassign-expression, every combination the compiler rejects.
// integer *= string
f0()
{
        integer a = 3;
        string b = "s";
        llOwnerSay((string)(a *= b));
}

// integer *= key
f1()
{
        integer a = 3;
        key b = "00000000-0000-0000-0000-000000000001";
        llOwnerSay((string)(a *= b));
}

// integer *= rotation
f2()
{
        integer a = 3;
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        llOwnerSay((string)(a *= b));
}

// integer *= list
f3()
{
        integer a = 3;
        list b = [1, 2.0, "x"];
        llOwnerSay((string)(a *= b));
}

// float *= string
f4()
{
        float a = 2.5;
        string b = "s";
        llOwnerSay((string)(a *= b));
}

// float *= key
f5()
{
        float a = 2.5;
        key b = "00000000-0000-0000-0000-000000000001";
        llOwnerSay((string)(a *= b));
}

// float *= rotation
f6()
{
        float a = 2.5;
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        llOwnerSay((string)(a *= b));
}

// float *= list
f7()
{
        float a = 2.5;
        list b = [1, 2.0, "x"];
        llOwnerSay((string)(a *= b));
}

// string *= integer
f8()
{
        string a = "s";
        integer b = 3;
        llOwnerSay((string)(a *= b));
}

// string *= float
f9()
{
        string a = "s";
        float b = 2.5;
        llOwnerSay((string)(a *= b));
}

// string *= string
f10()
{
        string a = "s";
        string b = "s";
        llOwnerSay((string)(a *= b));
}

// string *= key
f11()
{
        string a = "s";
        key b = "00000000-0000-0000-0000-000000000001";
        llOwnerSay((string)(a *= b));
}

// string *= vector
f12()
{
        string a = "s";
        vector b = <1.0, 2.0, 3.0>;
        llOwnerSay((string)(a *= b));
}

// string *= rotation
f13()
{
        string a = "s";
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        llOwnerSay((string)(a *= b));
}

// string *= list
f14()
{
        string a = "s";
        list b = [1, 2.0, "x"];
        llOwnerSay((string)(a *= b));
}

// key *= integer
f15()
{
        key a = "00000000-0000-0000-0000-000000000001";
        integer b = 3;
        llOwnerSay((string)(a *= b));
}

// key *= float
f16()
{
        key a = "00000000-0000-0000-0000-000000000001";
        float b = 2.5;
        llOwnerSay((string)(a *= b));
}

// key *= string
f17()
{
        key a = "00000000-0000-0000-0000-000000000001";
        string b = "s";
        llOwnerSay((string)(a *= b));
}

// key *= key
f18()
{
        key a = "00000000-0000-0000-0000-000000000001";
        key b = "00000000-0000-0000-0000-000000000001";
        llOwnerSay((string)(a *= b));
}

// key *= vector
f19()
{
        key a = "00000000-0000-0000-0000-000000000001";
        vector b = <1.0, 2.0, 3.0>;
        llOwnerSay((string)(a *= b));
}

// key *= rotation
f20()
{
        key a = "00000000-0000-0000-0000-000000000001";
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        llOwnerSay((string)(a *= b));
}

// key *= list
f21()
{
        key a = "00000000-0000-0000-0000-000000000001";
        list b = [1, 2.0, "x"];
        llOwnerSay((string)(a *= b));
}

// vector *= string
f22()
{
        vector a = <1.0, 2.0, 3.0>;
        string b = "s";
        llOwnerSay((string)(a *= b));
}

// vector *= key
f23()
{
        vector a = <1.0, 2.0, 3.0>;
        key b = "00000000-0000-0000-0000-000000000001";
        llOwnerSay((string)(a *= b));
}

// vector *= list
f24()
{
        vector a = <1.0, 2.0, 3.0>;
        list b = [1, 2.0, "x"];
        llOwnerSay((string)(a *= b));
}

// rotation *= integer
f25()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        integer b = 3;
        llOwnerSay((string)(a *= b));
}

// rotation *= float
f26()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        float b = 2.5;
        llOwnerSay((string)(a *= b));
}

// rotation *= string
f27()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        string b = "s";
        llOwnerSay((string)(a *= b));
}

// rotation *= key
f28()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        key b = "00000000-0000-0000-0000-000000000001";
        llOwnerSay((string)(a *= b));
}

// rotation *= vector
f29()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        vector b = <1.0, 2.0, 3.0>;
        llOwnerSay((string)(a *= b));
}

// rotation *= list
f30()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        list b = [1, 2.0, "x"];
        llOwnerSay((string)(a *= b));
}

// list *= integer
f31()
{
        list a = [1, 2.0, "x"];
        integer b = 3;
        llOwnerSay((string)(a *= b));
}

// list *= float
f32()
{
        list a = [1, 2.0, "x"];
        float b = 2.5;
        llOwnerSay((string)(a *= b));
}

// list *= string
f33()
{
        list a = [1, 2.0, "x"];
        string b = "s";
        llOwnerSay((string)(a *= b));
}

// list *= key
f34()
{
        list a = [1, 2.0, "x"];
        key b = "00000000-0000-0000-0000-000000000001";
        llOwnerSay((string)(a *= b));
}

// list *= vector
f35()
{
        list a = [1, 2.0, "x"];
        vector b = <1.0, 2.0, 3.0>;
        llOwnerSay((string)(a *= b));
}

// list *= rotation
f36()
{
        list a = [1, 2.0, "x"];
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        llOwnerSay((string)(a *= b));
}

// list *= list
f37()
{
        list a = [1, 2.0, "x"];
        list b = [1, 2.0, "x"];
        llOwnerSay((string)(a *= b));
}

default
{
    state_entry()
    {
    }
}
