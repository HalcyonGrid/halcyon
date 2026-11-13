// Generated: assign-shrassign-statement, every combination the compiler rejects.
// integer >>= float
f0()
{
        integer a = 3;
        float b = 2.5;
        a >>= b;
}

// integer >>= string
f1()
{
        integer a = 3;
        string b = "s";
        a >>= b;
}

// integer >>= key
f2()
{
        integer a = 3;
        key b = "00000000-0000-0000-0000-000000000001";
        a >>= b;
}

// integer >>= vector
f3()
{
        integer a = 3;
        vector b = <1.0, 2.0, 3.0>;
        a >>= b;
}

// integer >>= rotation
f4()
{
        integer a = 3;
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        a >>= b;
}

// integer >>= list
f5()
{
        integer a = 3;
        list b = [1, 2.0, "x"];
        a >>= b;
}

// float >>= integer
f6()
{
        float a = 2.5;
        integer b = 3;
        a >>= b;
}

// float >>= float
f7()
{
        float a = 2.5;
        float b = 2.5;
        a >>= b;
}

// float >>= string
f8()
{
        float a = 2.5;
        string b = "s";
        a >>= b;
}

// float >>= key
f9()
{
        float a = 2.5;
        key b = "00000000-0000-0000-0000-000000000001";
        a >>= b;
}

// float >>= vector
f10()
{
        float a = 2.5;
        vector b = <1.0, 2.0, 3.0>;
        a >>= b;
}

// float >>= rotation
f11()
{
        float a = 2.5;
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        a >>= b;
}

// float >>= list
f12()
{
        float a = 2.5;
        list b = [1, 2.0, "x"];
        a >>= b;
}

// string >>= integer
f13()
{
        string a = "s";
        integer b = 3;
        a >>= b;
}

// string >>= float
f14()
{
        string a = "s";
        float b = 2.5;
        a >>= b;
}

// string >>= string
f15()
{
        string a = "s";
        string b = "s";
        a >>= b;
}

// string >>= key
f16()
{
        string a = "s";
        key b = "00000000-0000-0000-0000-000000000001";
        a >>= b;
}

// string >>= vector
f17()
{
        string a = "s";
        vector b = <1.0, 2.0, 3.0>;
        a >>= b;
}

// string >>= rotation
f18()
{
        string a = "s";
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        a >>= b;
}

// string >>= list
f19()
{
        string a = "s";
        list b = [1, 2.0, "x"];
        a >>= b;
}

// key >>= integer
f20()
{
        key a = "00000000-0000-0000-0000-000000000001";
        integer b = 3;
        a >>= b;
}

// key >>= float
f21()
{
        key a = "00000000-0000-0000-0000-000000000001";
        float b = 2.5;
        a >>= b;
}

// key >>= string
f22()
{
        key a = "00000000-0000-0000-0000-000000000001";
        string b = "s";
        a >>= b;
}

// key >>= key
f23()
{
        key a = "00000000-0000-0000-0000-000000000001";
        key b = "00000000-0000-0000-0000-000000000001";
        a >>= b;
}

// key >>= vector
f24()
{
        key a = "00000000-0000-0000-0000-000000000001";
        vector b = <1.0, 2.0, 3.0>;
        a >>= b;
}

// key >>= rotation
f25()
{
        key a = "00000000-0000-0000-0000-000000000001";
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        a >>= b;
}

// key >>= list
f26()
{
        key a = "00000000-0000-0000-0000-000000000001";
        list b = [1, 2.0, "x"];
        a >>= b;
}

// vector >>= integer
f27()
{
        vector a = <1.0, 2.0, 3.0>;
        integer b = 3;
        a >>= b;
}

// vector >>= float
f28()
{
        vector a = <1.0, 2.0, 3.0>;
        float b = 2.5;
        a >>= b;
}

// vector >>= string
f29()
{
        vector a = <1.0, 2.0, 3.0>;
        string b = "s";
        a >>= b;
}

// vector >>= key
f30()
{
        vector a = <1.0, 2.0, 3.0>;
        key b = "00000000-0000-0000-0000-000000000001";
        a >>= b;
}

// vector >>= vector
f31()
{
        vector a = <1.0, 2.0, 3.0>;
        vector b = <1.0, 2.0, 3.0>;
        a >>= b;
}

// vector >>= rotation
f32()
{
        vector a = <1.0, 2.0, 3.0>;
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        a >>= b;
}

// vector >>= list
f33()
{
        vector a = <1.0, 2.0, 3.0>;
        list b = [1, 2.0, "x"];
        a >>= b;
}

// rotation >>= integer
f34()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        integer b = 3;
        a >>= b;
}

// rotation >>= float
f35()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        float b = 2.5;
        a >>= b;
}

// rotation >>= string
f36()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        string b = "s";
        a >>= b;
}

// rotation >>= key
f37()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        key b = "00000000-0000-0000-0000-000000000001";
        a >>= b;
}

// rotation >>= vector
f38()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        vector b = <1.0, 2.0, 3.0>;
        a >>= b;
}

// rotation >>= rotation
f39()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        a >>= b;
}

// rotation >>= list
f40()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        list b = [1, 2.0, "x"];
        a >>= b;
}

// list >>= integer
f41()
{
        list a = [1, 2.0, "x"];
        integer b = 3;
        a >>= b;
}

// list >>= float
f42()
{
        list a = [1, 2.0, "x"];
        float b = 2.5;
        a >>= b;
}

// list >>= string
f43()
{
        list a = [1, 2.0, "x"];
        string b = "s";
        a >>= b;
}

// list >>= key
f44()
{
        list a = [1, 2.0, "x"];
        key b = "00000000-0000-0000-0000-000000000001";
        a >>= b;
}

// list >>= vector
f45()
{
        list a = [1, 2.0, "x"];
        vector b = <1.0, 2.0, 3.0>;
        a >>= b;
}

// list >>= rotation
f46()
{
        list a = [1, 2.0, "x"];
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        a >>= b;
}

// list >>= list
f47()
{
        list a = [1, 2.0, "x"];
        list b = [1, 2.0, "x"];
        a >>= b;
}

default
{
    state_entry()
    {
    }
}
