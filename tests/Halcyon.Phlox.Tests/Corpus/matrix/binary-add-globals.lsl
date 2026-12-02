// Generated: binary-add-globals, every combination the compiler accepts.
integer ga00 = 3;
integer gb00 = 3;
integer ga01 = 3;
float gb01 = 2.5;
integer ga06 = 3;
list gb06 = [1, 2.0, "x"];
float ga10 = 2.5;
integer gb10 = 3;
float ga11 = 2.5;
float gb11 = 2.5;
float ga16 = 2.5;
list gb16 = [1, 2.0, "x"];
string ga22 = "s";
string gb22 = "s";
string ga26 = "s";
list gb26 = [1, 2.0, "x"];
key ga36 = "00000000-0000-0000-0000-000000000001";
list gb36 = [1, 2.0, "x"];
vector ga44 = <1.0, 2.0, 3.0>;
vector gb44 = <1.0, 2.0, 3.0>;
vector ga46 = <1.0, 2.0, 3.0>;
list gb46 = [1, 2.0, "x"];
rotation ga55 = <0.0, 0.0, 0.0, 1.0>;
rotation gb55 = <0.0, 0.0, 0.0, 1.0>;
rotation ga56 = <0.0, 0.0, 0.0, 1.0>;
list gb56 = [1, 2.0, "x"];
list ga60 = [1, 2.0, "x"];
integer gb60 = 3;
list ga61 = [1, 2.0, "x"];
float gb61 = 2.5;
list ga62 = [1, 2.0, "x"];
string gb62 = "s";
list ga63 = [1, 2.0, "x"];
key gb63 = "00000000-0000-0000-0000-000000000001";
list ga64 = [1, 2.0, "x"];
vector gb64 = <1.0, 2.0, 3.0>;
list ga65 = [1, 2.0, "x"];
rotation gb65 = <0.0, 0.0, 0.0, 1.0>;
list ga66 = [1, 2.0, "x"];
list gb66 = [1, 2.0, "x"];
// integer + integer
f0()
{
        llOwnerSay((string)(ga00 + gb00));
}

// integer + float
f1()
{
        llOwnerSay((string)(ga01 + gb01));
}

// integer + list
f2()
{
        llOwnerSay((string)(ga06 + gb06));
}

// float + integer
f3()
{
        llOwnerSay((string)(ga10 + gb10));
}

// float + float
f4()
{
        llOwnerSay((string)(ga11 + gb11));
}

// float + list
f5()
{
        llOwnerSay((string)(ga16 + gb16));
}

// string + string
f6()
{
        llOwnerSay((string)(ga22 + gb22));
}

// string + list
f7()
{
        llOwnerSay((string)(ga26 + gb26));
}

// key + list
f8()
{
        llOwnerSay((string)(ga36 + gb36));
}

// vector + vector
f9()
{
        llOwnerSay((string)(ga44 + gb44));
}

// vector + list
f10()
{
        llOwnerSay((string)(ga46 + gb46));
}

// rotation + rotation
f11()
{
        llOwnerSay((string)(ga55 + gb55));
}

// rotation + list
f12()
{
        llOwnerSay((string)(ga56 + gb56));
}

// list + integer
f13()
{
        llOwnerSay((string)(ga60 + gb60));
}

// list + float
f14()
{
        llOwnerSay((string)(ga61 + gb61));
}

// list + string
f15()
{
        llOwnerSay((string)(ga62 + gb62));
}

// list + key
f16()
{
        llOwnerSay((string)(ga63 + gb63));
}

// list + vector
f17()
{
        llOwnerSay((string)(ga64 + gb64));
}

// list + rotation
f18()
{
        llOwnerSay((string)(ga65 + gb65));
}

// list + list
f19()
{
        llOwnerSay((string)(ga66 + gb66));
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
        f11();
        f12();
        f13();
        f14();
        f15();
        f16();
        f17();
        f18();
        f19();
    }
}
