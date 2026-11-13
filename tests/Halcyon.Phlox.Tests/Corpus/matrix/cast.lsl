// Generated: cast, every combination the compiler accepts.
// (integer) integer
f0()
{
        integer a = 3;
        integer b = (integer)a;
        llOwnerSay((string)b);
}

// (float) integer
f1()
{
        integer a = 3;
        float b = (float)a;
        llOwnerSay((string)b);
}

// (string) integer
f2()
{
        integer a = 3;
        string b = (string)a;
        llOwnerSay((string)b);
}

// (list) integer
f3()
{
        integer a = 3;
        list b = (list)a;
        llOwnerSay((string)b);
}

// (integer) float
f4()
{
        float a = 2.5;
        integer b = (integer)a;
        llOwnerSay((string)b);
}

// (float) float
f5()
{
        float a = 2.5;
        float b = (float)a;
        llOwnerSay((string)b);
}

// (string) float
f6()
{
        float a = 2.5;
        string b = (string)a;
        llOwnerSay((string)b);
}

// (list) float
f7()
{
        float a = 2.5;
        list b = (list)a;
        llOwnerSay((string)b);
}

// (integer) string
f8()
{
        string a = "s";
        integer b = (integer)a;
        llOwnerSay((string)b);
}

// (float) string
f9()
{
        string a = "s";
        float b = (float)a;
        llOwnerSay((string)b);
}

// (string) string
f10()
{
        string a = "s";
        string b = (string)a;
        llOwnerSay((string)b);
}

// (key) string
f11()
{
        string a = "s";
        key b = (key)a;
        llOwnerSay((string)b);
}

// (vector) string
f12()
{
        string a = "s";
        vector b = (vector)a;
        llOwnerSay((string)b);
}

// (rotation) string
f13()
{
        string a = "s";
        rotation b = (rotation)a;
        llOwnerSay((string)b);
}

// (list) string
f14()
{
        string a = "s";
        list b = (list)a;
        llOwnerSay((string)b);
}

// (string) key
f15()
{
        key a = "00000000-0000-0000-0000-000000000001";
        string b = (string)a;
        llOwnerSay((string)b);
}

// (key) key
f16()
{
        key a = "00000000-0000-0000-0000-000000000001";
        key b = (key)a;
        llOwnerSay((string)b);
}

// (list) key
f17()
{
        key a = "00000000-0000-0000-0000-000000000001";
        list b = (list)a;
        llOwnerSay((string)b);
}

// (string) vector
f18()
{
        vector a = <1.0, 2.0, 3.0>;
        string b = (string)a;
        llOwnerSay((string)b);
}

// (vector) vector
f19()
{
        vector a = <1.0, 2.0, 3.0>;
        vector b = (vector)a;
        llOwnerSay((string)b);
}

// (list) vector
f20()
{
        vector a = <1.0, 2.0, 3.0>;
        list b = (list)a;
        llOwnerSay((string)b);
}

// (string) rotation
f21()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        string b = (string)a;
        llOwnerSay((string)b);
}

// (rotation) rotation
f22()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        rotation b = (rotation)a;
        llOwnerSay((string)b);
}

// (list) rotation
f23()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        list b = (list)a;
        llOwnerSay((string)b);
}

// (string) list
f24()
{
        list a = [1, 2.0, "x"];
        string b = (string)a;
        llOwnerSay((string)b);
}

// (list) list
f25()
{
        list a = [1, 2.0, "x"];
        list b = (list)a;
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
    }
}
