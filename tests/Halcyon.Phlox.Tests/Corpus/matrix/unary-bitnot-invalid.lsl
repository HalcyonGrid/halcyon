// Generated: unary-bitnot, every combination the compiler rejects.
// ~float
f0()
{
        float a = 2.5;
        llOwnerSay((string)(~a));
}

// ~string
f1()
{
        string a = "s";
        llOwnerSay((string)(~a));
}

// ~key
f2()
{
        key a = "00000000-0000-0000-0000-000000000001";
        llOwnerSay((string)(~a));
}

// ~vector
f3()
{
        vector a = <1.0, 2.0, 3.0>;
        llOwnerSay((string)(~a));
}

// ~rotation
f4()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        llOwnerSay((string)(~a));
}

// ~list
f5()
{
        list a = [1, 2.0, "x"];
        llOwnerSay((string)(~a));
}

default
{
    state_entry()
    {
    }
}
