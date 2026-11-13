// Generated: assign-subassign-statement, every combination the compiler rejects.
// integer -= string
f0()
{
        integer a = 3;
        string b = "s";
        a -= b;
}

// integer -= key
f1()
{
        integer a = 3;
        key b = "00000000-0000-0000-0000-000000000001";
        a -= b;
}

// integer -= vector
f2()
{
        integer a = 3;
        vector b = <1.0, 2.0, 3.0>;
        a -= b;
}

// integer -= rotation
f3()
{
        integer a = 3;
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        a -= b;
}

// integer -= list
f4()
{
        integer a = 3;
        list b = [1, 2.0, "x"];
        a -= b;
}

// float -= string
f5()
{
        float a = 2.5;
        string b = "s";
        a -= b;
}

// float -= key
f6()
{
        float a = 2.5;
        key b = "00000000-0000-0000-0000-000000000001";
        a -= b;
}

// float -= vector
f7()
{
        float a = 2.5;
        vector b = <1.0, 2.0, 3.0>;
        a -= b;
}

// float -= rotation
f8()
{
        float a = 2.5;
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        a -= b;
}

// float -= list
f9()
{
        float a = 2.5;
        list b = [1, 2.0, "x"];
        a -= b;
}

// string -= integer
f10()
{
        string a = "s";
        integer b = 3;
        a -= b;
}

// string -= float
f11()
{
        string a = "s";
        float b = 2.5;
        a -= b;
}

// string -= string
f12()
{
        string a = "s";
        string b = "s";
        a -= b;
}

// string -= key
f13()
{
        string a = "s";
        key b = "00000000-0000-0000-0000-000000000001";
        a -= b;
}

// string -= vector
f14()
{
        string a = "s";
        vector b = <1.0, 2.0, 3.0>;
        a -= b;
}

// string -= rotation
f15()
{
        string a = "s";
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        a -= b;
}

// string -= list
f16()
{
        string a = "s";
        list b = [1, 2.0, "x"];
        a -= b;
}

// key -= integer
f17()
{
        key a = "00000000-0000-0000-0000-000000000001";
        integer b = 3;
        a -= b;
}

// key -= float
f18()
{
        key a = "00000000-0000-0000-0000-000000000001";
        float b = 2.5;
        a -= b;
}

// key -= string
f19()
{
        key a = "00000000-0000-0000-0000-000000000001";
        string b = "s";
        a -= b;
}

// key -= key
f20()
{
        key a = "00000000-0000-0000-0000-000000000001";
        key b = "00000000-0000-0000-0000-000000000001";
        a -= b;
}

// key -= vector
f21()
{
        key a = "00000000-0000-0000-0000-000000000001";
        vector b = <1.0, 2.0, 3.0>;
        a -= b;
}

// key -= rotation
f22()
{
        key a = "00000000-0000-0000-0000-000000000001";
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        a -= b;
}

// key -= list
f23()
{
        key a = "00000000-0000-0000-0000-000000000001";
        list b = [1, 2.0, "x"];
        a -= b;
}

// vector -= integer
f24()
{
        vector a = <1.0, 2.0, 3.0>;
        integer b = 3;
        a -= b;
}

// vector -= float
f25()
{
        vector a = <1.0, 2.0, 3.0>;
        float b = 2.5;
        a -= b;
}

// vector -= string
f26()
{
        vector a = <1.0, 2.0, 3.0>;
        string b = "s";
        a -= b;
}

// vector -= key
f27()
{
        vector a = <1.0, 2.0, 3.0>;
        key b = "00000000-0000-0000-0000-000000000001";
        a -= b;
}

// vector -= rotation
f28()
{
        vector a = <1.0, 2.0, 3.0>;
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        a -= b;
}

// vector -= list
f29()
{
        vector a = <1.0, 2.0, 3.0>;
        list b = [1, 2.0, "x"];
        a -= b;
}

// rotation -= integer
f30()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        integer b = 3;
        a -= b;
}

// rotation -= float
f31()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        float b = 2.5;
        a -= b;
}

// rotation -= string
f32()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        string b = "s";
        a -= b;
}

// rotation -= key
f33()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        key b = "00000000-0000-0000-0000-000000000001";
        a -= b;
}

// rotation -= vector
f34()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        vector b = <1.0, 2.0, 3.0>;
        a -= b;
}

// rotation -= list
f35()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        list b = [1, 2.0, "x"];
        a -= b;
}

// list -= integer
f36()
{
        list a = [1, 2.0, "x"];
        integer b = 3;
        a -= b;
}

// list -= float
f37()
{
        list a = [1, 2.0, "x"];
        float b = 2.5;
        a -= b;
}

// list -= string
f38()
{
        list a = [1, 2.0, "x"];
        string b = "s";
        a -= b;
}

// list -= key
f39()
{
        list a = [1, 2.0, "x"];
        key b = "00000000-0000-0000-0000-000000000001";
        a -= b;
}

// list -= vector
f40()
{
        list a = [1, 2.0, "x"];
        vector b = <1.0, 2.0, 3.0>;
        a -= b;
}

// list -= rotation
f41()
{
        list a = [1, 2.0, "x"];
        rotation b = <0.0, 0.0, 0.0, 1.0>;
        a -= b;
}

// list -= list
f42()
{
        list a = [1, 2.0, "x"];
        list b = [1, 2.0, "x"];
        a -= b;
}

default
{
    state_entry()
    {
    }
}
