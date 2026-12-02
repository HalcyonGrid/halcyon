// Generated: cast, every combination the compiler rejects.
// (key) integer
f0()
{
        integer a = 3;
        key b = (key)a;
        llOwnerSay((string)b);
}

// (vector) integer
f1()
{
        integer a = 3;
        vector b = (vector)a;
        llOwnerSay((string)b);
}

// (rotation) integer
f2()
{
        integer a = 3;
        rotation b = (rotation)a;
        llOwnerSay((string)b);
}

// (key) float
f3()
{
        float a = 2.5;
        key b = (key)a;
        llOwnerSay((string)b);
}

// (vector) float
f4()
{
        float a = 2.5;
        vector b = (vector)a;
        llOwnerSay((string)b);
}

// (rotation) float
f5()
{
        float a = 2.5;
        rotation b = (rotation)a;
        llOwnerSay((string)b);
}

// (integer) key
f6()
{
        key a = "00000000-0000-0000-0000-000000000001";
        integer b = (integer)a;
        llOwnerSay((string)b);
}

// (float) key
f7()
{
        key a = "00000000-0000-0000-0000-000000000001";
        float b = (float)a;
        llOwnerSay((string)b);
}

// (vector) key
f8()
{
        key a = "00000000-0000-0000-0000-000000000001";
        vector b = (vector)a;
        llOwnerSay((string)b);
}

// (rotation) key
f9()
{
        key a = "00000000-0000-0000-0000-000000000001";
        rotation b = (rotation)a;
        llOwnerSay((string)b);
}

// (integer) vector
f10()
{
        vector a = <1.0, 2.0, 3.0>;
        integer b = (integer)a;
        llOwnerSay((string)b);
}

// (float) vector
f11()
{
        vector a = <1.0, 2.0, 3.0>;
        float b = (float)a;
        llOwnerSay((string)b);
}

// (key) vector
f12()
{
        vector a = <1.0, 2.0, 3.0>;
        key b = (key)a;
        llOwnerSay((string)b);
}

// (rotation) vector
f13()
{
        vector a = <1.0, 2.0, 3.0>;
        rotation b = (rotation)a;
        llOwnerSay((string)b);
}

// (integer) rotation
f14()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        integer b = (integer)a;
        llOwnerSay((string)b);
}

// (float) rotation
f15()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        float b = (float)a;
        llOwnerSay((string)b);
}

// (key) rotation
f16()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        key b = (key)a;
        llOwnerSay((string)b);
}

// (vector) rotation
f17()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        vector b = (vector)a;
        llOwnerSay((string)b);
}

// (integer) list
f18()
{
        list a = [1, 2.0, "x"];
        integer b = (integer)a;
        llOwnerSay((string)b);
}

// (float) list
f19()
{
        list a = [1, 2.0, "x"];
        float b = (float)a;
        llOwnerSay((string)b);
}

// (key) list
f20()
{
        list a = [1, 2.0, "x"];
        key b = (key)a;
        llOwnerSay((string)b);
}

// (vector) list
f21()
{
        list a = [1, 2.0, "x"];
        vector b = (vector)a;
        llOwnerSay((string)b);
}

// (rotation) list
f22()
{
        list a = [1, 2.0, "x"];
        rotation b = (rotation)a;
        llOwnerSay((string)b);
}

default
{
    state_entry()
    {
    }
}
