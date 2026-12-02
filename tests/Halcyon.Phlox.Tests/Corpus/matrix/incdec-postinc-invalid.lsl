// Generated: incdec-postinc, every combination the compiler rejects.
// string++
f0()
{
        string a = "s";
        a++;
        llOwnerSay((string)(a++));
}

// key++
f1()
{
        key a = "00000000-0000-0000-0000-000000000001";
        a++;
        llOwnerSay((string)(a++));
}

// vector++
f2()
{
        vector a = <1.0, 2.0, 3.0>;
        a++;
        llOwnerSay((string)(a++));
}

// rotation++
f3()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        a++;
        llOwnerSay((string)(a++));
}

// list++
f4()
{
        list a = [1, 2.0, "x"];
        a++;
        llOwnerSay((string)(a++));
}

default
{
    state_entry()
    {
    }
}
