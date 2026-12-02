// Generated: cast-literal, every combination the compiler accepts.
// (integer) integer literal
f0()
{
        integer b = (integer)3;
        llOwnerSay((string)b);
}

// (float) integer literal
f1()
{
        float b = (float)3;
        llOwnerSay((string)b);
}

// (string) integer literal
f2()
{
        string b = (string)3;
        llOwnerSay((string)b);
}

// (list) integer literal
f3()
{
        list b = (list)3;
        llOwnerSay((string)b);
}

// (integer) float literal
f4()
{
        integer b = (integer)2.5;
        llOwnerSay((string)b);
}

// (float) float literal
f5()
{
        float b = (float)2.5;
        llOwnerSay((string)b);
}

// (string) float literal
f6()
{
        string b = (string)2.5;
        llOwnerSay((string)b);
}

// (list) float literal
f7()
{
        list b = (list)2.5;
        llOwnerSay((string)b);
}

// (integer) string literal
f8()
{
        integer b = (integer)"s";
        llOwnerSay((string)b);
}

// (float) string literal
f9()
{
        float b = (float)"s";
        llOwnerSay((string)b);
}

// (string) string literal
f10()
{
        string b = (string)"s";
        llOwnerSay((string)b);
}

// (key) string literal
f11()
{
        key b = (key)"s";
        llOwnerSay((string)b);
}

// (vector) string literal
f12()
{
        vector b = (vector)"s";
        llOwnerSay((string)b);
}

// (rotation) string literal
f13()
{
        rotation b = (rotation)"s";
        llOwnerSay((string)b);
}

// (list) string literal
f14()
{
        list b = (list)"s";
        llOwnerSay((string)b);
}

// (integer) key literal
f15()
{
        integer b = (integer)"00000000-0000-0000-0000-000000000001";
        llOwnerSay((string)b);
}

// (float) key literal
f16()
{
        float b = (float)"00000000-0000-0000-0000-000000000001";
        llOwnerSay((string)b);
}

// (string) key literal
f17()
{
        string b = (string)"00000000-0000-0000-0000-000000000001";
        llOwnerSay((string)b);
}

// (key) key literal
f18()
{
        key b = (key)"00000000-0000-0000-0000-000000000001";
        llOwnerSay((string)b);
}

// (vector) key literal
f19()
{
        vector b = (vector)"00000000-0000-0000-0000-000000000001";
        llOwnerSay((string)b);
}

// (rotation) key literal
f20()
{
        rotation b = (rotation)"00000000-0000-0000-0000-000000000001";
        llOwnerSay((string)b);
}

// (list) key literal
f21()
{
        list b = (list)"00000000-0000-0000-0000-000000000001";
        llOwnerSay((string)b);
}

// (string) vector literal
f22()
{
        string b = (string)<1.0, 2.0, 3.0>;
        llOwnerSay((string)b);
}

// (vector) vector literal
f23()
{
        vector b = (vector)<1.0, 2.0, 3.0>;
        llOwnerSay((string)b);
}

// (list) vector literal
f24()
{
        list b = (list)<1.0, 2.0, 3.0>;
        llOwnerSay((string)b);
}

// (string) rotation literal
f25()
{
        string b = (string)<0.0, 0.0, 0.0, 1.0>;
        llOwnerSay((string)b);
}

// (rotation) rotation literal
f26()
{
        rotation b = (rotation)<0.0, 0.0, 0.0, 1.0>;
        llOwnerSay((string)b);
}

// (list) rotation literal
f27()
{
        list b = (list)<0.0, 0.0, 0.0, 1.0>;
        llOwnerSay((string)b);
}

// (string) list literal
f28()
{
        string b = (string)[1, 2.0, "x"];
        llOwnerSay((string)b);
}

// (list) list literal
f29()
{
        list b = (list)[1, 2.0, "x"];
        llOwnerSay((string)b);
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
        f20();
        f21();
        f22();
        f23();
        f24();
        f25();
        f26();
        f27();
        f28();
        f29();
    }
}
