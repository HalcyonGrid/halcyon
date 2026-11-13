// Generated: assign-addassign-statement, every combination the compiler accepts.
// integer += integer
f0()
{
        integer a = 3;
        integer b = 3;
        a += b;
}

// integer += float
f1()
{
        integer a = 3;
        float b = 2.5;
        a += b;
}

// integer += list
f2()
{
        integer a = 3;
        list b = [1, 2.0, "x"];
        a += b;
}

// float += integer
f3()
{
        float a = 2.5;
        integer b = 3;
        a += b;
}

// float += float
f4()
{
        float a = 2.5;
        float b = 2.5;
        a += b;
}

// float += list
f5()
{
        float a = 2.5;
        list b = [1, 2.0, "x"];
        a += b;
}

// string += string
f6()
{
        string a = "s";
        string b = "s";
        a += b;
}

// string += list
f7()
{
        string a = "s";
        list b = [1, 2.0, "x"];
        a += b;
}

// key += list
f8()
{
        key a = "00000000-0000-0000-0000-000000000001";
        list b = [1, 2.0, "x"];
        a += b;
}

// vector += vector
f9()
{
        vector a = <1.0, 2.0, 3.0>;
        vector b = <1.0, 2.0, 3.0>;
        a += b;
}

// vector += list
f10()
{
        vector a = <1.0, 2.0, 3.0>;
        list b = [1, 2.0, "x"];
        a += b;
}

// rotation += rotation
f11()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        a += b;
}

// rotation += list
f12()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        list b = [1, 2.0, "x"];
        a += b;
}

// list += integer
f13()
{
        list a = [1, 2.0, "x"];
        integer b = 3;
        a += b;
}

// list += float
f14()
{
        list a = [1, 2.0, "x"];
        float b = 2.5;
        a += b;
}

// list += string
f15()
{
        list a = [1, 2.0, "x"];
        string b = "s";
        a += b;
}

// list += key
f16()
{
        list a = [1, 2.0, "x"];
        key b = "00000000-0000-0000-0000-000000000001";
        a += b;
}

// list += vector
f17()
{
        list a = [1, 2.0, "x"];
        vector b = <1.0, 2.0, 3.0>;
        a += b;
}

// list += rotation
f18()
{
        list a = [1, 2.0, "x"];
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        a += b;
}

// list += list
f19()
{
        list a = [1, 2.0, "x"];
        list b = [1, 2.0, "x"];
        a += b;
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
