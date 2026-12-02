// Generated: binary-ge-globals, every combination the compiler accepts.
integer ga00 = 3;
integer gb00 = 3;
integer ga01 = 3;
float gb01 = 2.5;
float ga10 = 2.5;
integer gb10 = 3;
float ga11 = 2.5;
float gb11 = 2.5;
// integer >= integer
f0()
{
        llOwnerSay((string)(ga00 >= gb00));
}

// integer >= float
f1()
{
        llOwnerSay((string)(ga01 >= gb01));
}

// float >= integer
f2()
{
        llOwnerSay((string)(ga10 >= gb10));
}

// float >= float
f3()
{
        llOwnerSay((string)(ga11 >= gb11));
}

default
{
    state_entry()
    {
        f0();
        f1();
        f2();
        f3();
    }
}
