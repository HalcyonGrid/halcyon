// Generated: incdec-postinc, every combination the compiler accepts.
// integer++
f0()
{
        integer a = 3;
        a++;
        llOwnerSay((string)(a++));
}

// float++
f1()
{
        float a = 2.5;
        a++;
        llOwnerSay((string)(a++));
}

default
{
    state_entry()
    {
        f0();
        f1();
    }
}
