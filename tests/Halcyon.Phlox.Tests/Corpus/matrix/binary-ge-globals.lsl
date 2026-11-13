// Generated: binary-ge-globals, every combination the compiler accepts.
integer ga00 = 3;
integer gb00 = 3;
integer ga01 = 3;
float gb01 = 2.5;
float ga10 = 2.5;
integer gb10 = 3;
float ga11 = 2.5;
float gb11 = 2.5;
key ga33 = "00000000-0000-0000-0000-000000000001";
key gb33 = "00000000-0000-0000-0000-000000000001";
vector ga44 = <1.0, 2.0, 3.0>;
vector gb44 = <1.0, 2.0, 3.0>;
rotation ga55 = <0.0, 0.0, 0.0, 1.0>;
rotation gb55 = <0.0, 0.0, 0.0, 1.0>;
list ga66 = [1, 2.0, "x"];
list gb66 = [1, 2.0, "x"];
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

// key >= key
f4()
{
        llOwnerSay((string)(ga33 >= gb33));
}

// vector >= vector
f5()
{
        llOwnerSay((string)(ga44 >= gb44));
}

// rotation >= rotation
f6()
{
        llOwnerSay((string)(ga55 >= gb55));
}

// list >= list
f7()
{
        llOwnerSay((string)(ga66 >= gb66));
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
    }
}
