// Generated: incdec-postinc-global, every combination the compiler rejects.
string g2 = "s";
key g3 = "00000000-0000-0000-0000-000000000001";
vector g4 = <1.0, 2.0, 3.0>;
rotation g5 = <0.0, 0.0, 0.0, 1.0>;
list g6 = [1, 2.0, "x"];
// string++
f0()
{
        g2++;
        llOwnerSay((string)(g2++));
}

// key++
f1()
{
        g3++;
        llOwnerSay((string)(g3++));
}

// vector++
f2()
{
        g4++;
        llOwnerSay((string)(g4++));
}

// rotation++
f3()
{
        g5++;
        llOwnerSay((string)(g5++));
}

// list++
f4()
{
        g6++;
        llOwnerSay((string)(g6++));
}

default
{
    state_entry()
    {
    }
}
