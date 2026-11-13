// Generated: cast-literal, every combination the compiler rejects.
// (key) integer literal
f0()
{
        key b = (key)3;
        llOwnerSay((string)b);
}

// (vector) integer literal
f1()
{
        vector b = (vector)3;
        llOwnerSay((string)b);
}

// (rotation) integer literal
f2()
{
        rotation b = (rotation)3;
        llOwnerSay((string)b);
}

// (key) float literal
f3()
{
        key b = (key)2.5;
        llOwnerSay((string)b);
}

// (vector) float literal
f4()
{
        vector b = (vector)2.5;
        llOwnerSay((string)b);
}

// (rotation) float literal
f5()
{
        rotation b = (rotation)2.5;
        llOwnerSay((string)b);
}

// (integer) vector literal
f6()
{
        integer b = (integer)<1.0, 2.0, 3.0>;
        llOwnerSay((string)b);
}

// (float) vector literal
f7()
{
        float b = (float)<1.0, 2.0, 3.0>;
        llOwnerSay((string)b);
}

// (key) vector literal
f8()
{
        key b = (key)<1.0, 2.0, 3.0>;
        llOwnerSay((string)b);
}

// (rotation) vector literal
f9()
{
        rotation b = (rotation)<1.0, 2.0, 3.0>;
        llOwnerSay((string)b);
}

// (integer) rotation literal
f10()
{
        integer b = (integer)<0.0, 0.0, 0.0, 1.0>;
        llOwnerSay((string)b);
}

// (float) rotation literal
f11()
{
        float b = (float)<0.0, 0.0, 0.0, 1.0>;
        llOwnerSay((string)b);
}

// (key) rotation literal
f12()
{
        key b = (key)<0.0, 0.0, 0.0, 1.0>;
        llOwnerSay((string)b);
}

// (vector) rotation literal
f13()
{
        vector b = (vector)<0.0, 0.0, 0.0, 1.0>;
        llOwnerSay((string)b);
}

// (integer) list literal
f14()
{
        integer b = (integer)[1, 2.0, "x"];
        llOwnerSay((string)b);
}

// (float) list literal
f15()
{
        float b = (float)[1, 2.0, "x"];
        llOwnerSay((string)b);
}

// (key) list literal
f16()
{
        key b = (key)[1, 2.0, "x"];
        llOwnerSay((string)b);
}

// (vector) list literal
f17()
{
        vector b = (vector)[1, 2.0, "x"];
        llOwnerSay((string)b);
}

// (rotation) list literal
f18()
{
        rotation b = (rotation)[1, 2.0, "x"];
        llOwnerSay((string)b);
}

default
{
    state_entry()
    {
    }
}
