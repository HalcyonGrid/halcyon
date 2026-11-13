// Generated: binary-mul-globals, every combination the compiler accepts.
integer ga00 = 3;
integer gb00 = 3;
integer ga01 = 3;
float gb01 = 2.5;
integer ga04 = 3;
vector gb04 = <1.0, 2.0, 3.0>;
float ga10 = 2.5;
integer gb10 = 3;
float ga11 = 2.5;
float gb11 = 2.5;
float ga14 = 2.5;
vector gb14 = <1.0, 2.0, 3.0>;
vector ga40 = <1.0, 2.0, 3.0>;
integer gb40 = 3;
vector ga41 = <1.0, 2.0, 3.0>;
float gb41 = 2.5;
vector ga44 = <1.0, 2.0, 3.0>;
vector gb44 = <1.0, 2.0, 3.0>;
vector ga45 = <1.0, 2.0, 3.0>;
rotation gb45 = <0.0, 0.0, 0.0, 1.0>;
rotation ga55 = <0.0, 0.0, 0.0, 1.0>;
rotation gb55 = <0.0, 0.0, 0.0, 1.0>;
// integer * integer
f0()
{
        llOwnerSay((string)(ga00 * gb00));
}

// integer * float
f1()
{
        llOwnerSay((string)(ga01 * gb01));
}

// integer * vector
f2()
{
        llOwnerSay((string)(ga04 * gb04));
}

// float * integer
f3()
{
        llOwnerSay((string)(ga10 * gb10));
}

// float * float
f4()
{
        llOwnerSay((string)(ga11 * gb11));
}

// float * vector
f5()
{
        llOwnerSay((string)(ga14 * gb14));
}

// vector * integer
f6()
{
        llOwnerSay((string)(ga40 * gb40));
}

// vector * float
f7()
{
        llOwnerSay((string)(ga41 * gb41));
}

// vector * vector
f8()
{
        llOwnerSay((string)(ga44 * gb44));
}

// vector * rotation
f9()
{
        llOwnerSay((string)(ga45 * gb45));
}

// rotation * rotation
f10()
{
        llOwnerSay((string)(ga55 * gb55));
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
        f6();
        f7();
        f8();
        f9();
        f10();
    }
}
