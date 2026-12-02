// Generated: binary-sub-globals, every combination the compiler accepts.
integer ga00 = 3;
integer gb00 = 3;
integer ga01 = 3;
float gb01 = 2.5;
float ga10 = 2.5;
integer gb10 = 3;
float ga11 = 2.5;
float gb11 = 2.5;
vector ga44 = <1.0, 2.0, 3.0>;
vector gb44 = <1.0, 2.0, 3.0>;
rotation ga55 = <0.0, 0.0, 0.0, 1.0>;
rotation gb55 = <0.0, 0.0, 0.0, 1.0>;
// integer - integer
f0()
{
        llOwnerSay((string)(ga00 - gb00));
}

// integer - float
f1()
{
        llOwnerSay((string)(ga01 - gb01));
}

// float - integer
f2()
{
        llOwnerSay((string)(ga10 - gb10));
}

// float - float
f3()
{
        llOwnerSay((string)(ga11 - gb11));
}

// vector - vector
f4()
{
        llOwnerSay((string)(ga44 - gb44));
}

// rotation - rotation
f5()
{
        llOwnerSay((string)(ga55 - gb55));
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
    }
}
