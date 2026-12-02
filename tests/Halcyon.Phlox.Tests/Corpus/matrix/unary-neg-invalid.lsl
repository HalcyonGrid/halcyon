// Generated: unary-neg, every combination the compiler rejects.
// -string
f0()
{
        string a = "s";
        llOwnerSay((string)(-a));
}

// -key
f1()
{
        key a = "00000000-0000-0000-0000-000000000001";
        llOwnerSay((string)(-a));
}

// -list
f2()
{
        list a = [1, 2.0, "x"];
        llOwnerSay((string)(-a));
}

default
{
    state_entry()
    {
    }
}
