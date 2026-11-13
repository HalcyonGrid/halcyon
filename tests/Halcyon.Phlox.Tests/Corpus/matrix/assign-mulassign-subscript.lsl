// Generated: assign-mulassign-subscript, every combination the compiler accepts.
// vector.x *= integer
f0()
{
        vector a = <1.0, 2.0, 3.0>;
        integer b = 3;
        a.x *= b;
        llOwnerSay((string)(a.x *= b));
}

// vector.x *= float
f1()
{
        vector a = <1.0, 2.0, 3.0>;
        float b = 2.5;
        a.x *= b;
        llOwnerSay((string)(a.x *= b));
}

// vector.x *= vector
f2()
{
        vector a = <1.0, 2.0, 3.0>;
        vector b = <1.0, 2.0, 3.0>;
        a.x *= b;
        llOwnerSay((string)(a.x *= b));
}

// rotation.x *= integer
f3()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        integer b = 3;
        a.x *= b;
        llOwnerSay((string)(a.x *= b));
}

// rotation.x *= float
f4()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        float b = 2.5;
        a.x *= b;
        llOwnerSay((string)(a.x *= b));
}

// rotation.x *= vector
f5()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        vector b = <1.0, 2.0, 3.0>;
        a.x *= b;
        llOwnerSay((string)(a.x *= b));
}

// vector.y *= integer
f6()
{
        vector a = <1.0, 2.0, 3.0>;
        integer b = 3;
        a.y *= b;
        llOwnerSay((string)(a.y *= b));
}

// vector.y *= float
f7()
{
        vector a = <1.0, 2.0, 3.0>;
        float b = 2.5;
        a.y *= b;
        llOwnerSay((string)(a.y *= b));
}

// vector.y *= vector
f8()
{
        vector a = <1.0, 2.0, 3.0>;
        vector b = <1.0, 2.0, 3.0>;
        a.y *= b;
        llOwnerSay((string)(a.y *= b));
}

// rotation.y *= integer
f9()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        integer b = 3;
        a.y *= b;
        llOwnerSay((string)(a.y *= b));
}

// rotation.y *= float
f10()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        float b = 2.5;
        a.y *= b;
        llOwnerSay((string)(a.y *= b));
}

// rotation.y *= vector
f11()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        vector b = <1.0, 2.0, 3.0>;
        a.y *= b;
        llOwnerSay((string)(a.y *= b));
}

// vector.z *= integer
f12()
{
        vector a = <1.0, 2.0, 3.0>;
        integer b = 3;
        a.z *= b;
        llOwnerSay((string)(a.z *= b));
}

// vector.z *= float
f13()
{
        vector a = <1.0, 2.0, 3.0>;
        float b = 2.5;
        a.z *= b;
        llOwnerSay((string)(a.z *= b));
}

// vector.z *= vector
f14()
{
        vector a = <1.0, 2.0, 3.0>;
        vector b = <1.0, 2.0, 3.0>;
        a.z *= b;
        llOwnerSay((string)(a.z *= b));
}

// rotation.z *= integer
f15()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        integer b = 3;
        a.z *= b;
        llOwnerSay((string)(a.z *= b));
}

// rotation.z *= float
f16()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        float b = 2.5;
        a.z *= b;
        llOwnerSay((string)(a.z *= b));
}

// rotation.z *= vector
f17()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        vector b = <1.0, 2.0, 3.0>;
        a.z *= b;
        llOwnerSay((string)(a.z *= b));
}

// rotation.s *= integer
f18()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        integer b = 3;
        a.s *= b;
        llOwnerSay((string)(a.s *= b));
}

// rotation.s *= float
f19()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        float b = 2.5;
        a.s *= b;
        llOwnerSay((string)(a.s *= b));
}

// rotation.s *= vector
f20()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        vector b = <1.0, 2.0, 3.0>;
        a.s *= b;
        llOwnerSay((string)(a.s *= b));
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
    }
}
