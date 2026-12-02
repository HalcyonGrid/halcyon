// Generated: assign-divassign-subscript, every combination the compiler accepts.
// vector.x /= integer
f0()
{
        vector a = <1.0, 2.0, 3.0>;
        integer b = 3;
        a.x /= b;
        llOwnerSay((string)(a.x /= b));
}

// vector.x /= float
f1()
{
        vector a = <1.0, 2.0, 3.0>;
        float b = 2.5;
        a.x /= b;
        llOwnerSay((string)(a.x /= b));
}

// rotation.x /= integer
f2()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        integer b = 3;
        a.x /= b;
        llOwnerSay((string)(a.x /= b));
}

// rotation.x /= float
f3()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        float b = 2.5;
        a.x /= b;
        llOwnerSay((string)(a.x /= b));
}

// vector.y /= integer
f4()
{
        vector a = <1.0, 2.0, 3.0>;
        integer b = 3;
        a.y /= b;
        llOwnerSay((string)(a.y /= b));
}

// vector.y /= float
f5()
{
        vector a = <1.0, 2.0, 3.0>;
        float b = 2.5;
        a.y /= b;
        llOwnerSay((string)(a.y /= b));
}

// rotation.y /= integer
f6()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        integer b = 3;
        a.y /= b;
        llOwnerSay((string)(a.y /= b));
}

// rotation.y /= float
f7()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        float b = 2.5;
        a.y /= b;
        llOwnerSay((string)(a.y /= b));
}

// vector.z /= integer
f8()
{
        vector a = <1.0, 2.0, 3.0>;
        integer b = 3;
        a.z /= b;
        llOwnerSay((string)(a.z /= b));
}

// vector.z /= float
f9()
{
        vector a = <1.0, 2.0, 3.0>;
        float b = 2.5;
        a.z /= b;
        llOwnerSay((string)(a.z /= b));
}

// rotation.z /= integer
f10()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        integer b = 3;
        a.z /= b;
        llOwnerSay((string)(a.z /= b));
}

// rotation.z /= float
f11()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        float b = 2.5;
        a.z /= b;
        llOwnerSay((string)(a.z /= b));
}

// rotation.s /= integer
f12()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        integer b = 3;
        a.s /= b;
        llOwnerSay((string)(a.s /= b));
}

// rotation.s /= float
f13()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        float b = 2.5;
        a.s /= b;
        llOwnerSay((string)(a.s /= b));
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
    }
}
