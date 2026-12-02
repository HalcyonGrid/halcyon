// Generated: incdec-postdec-global, every combination the compiler accepts.
integer g0 = 3;
float g1 = 2.5;
// integer--
f0()
{
        g0--;
        llOwnerSay((string)(g0--));
}

// float--
f1()
{
        g1--;
        llOwnerSay((string)(g1--));
}

default
{
    state_entry()
    {
        f0();
        f1();
    }
}
