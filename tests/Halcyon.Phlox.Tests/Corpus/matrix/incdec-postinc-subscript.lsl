// Generated: incdec-postinc-subscript, every combination the compiler accepts.
vector gv = <1.0, 2.0, 3.0>;
rotation gr = <0.0, 0.0, 0.0, 1.0>;
// vector.x++
f0()
{
        vector a = <1.0, 2.0, 3.0>;
        a.x++;
        llOwnerSay((string)(a.x++));
        gv.x++;
        llOwnerSay((string)(gv.x++));
}

// vector.y++
f1()
{
        vector a = <1.0, 2.0, 3.0>;
        a.y++;
        llOwnerSay((string)(a.y++));
        gv.y++;
        llOwnerSay((string)(gv.y++));
}

// vector.z++
f2()
{
        vector a = <1.0, 2.0, 3.0>;
        a.z++;
        llOwnerSay((string)(a.z++));
        gv.z++;
        llOwnerSay((string)(gv.z++));
}

// rotation.x++
f3()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        a.x++;
        llOwnerSay((string)(a.x++));
        gr.x++;
        llOwnerSay((string)(gr.x++));
}

// rotation.y++
f4()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        a.y++;
        llOwnerSay((string)(a.y++));
        gr.y++;
        llOwnerSay((string)(gr.y++));
}

// rotation.z++
f5()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        a.z++;
        llOwnerSay((string)(a.z++));
        gr.z++;
        llOwnerSay((string)(gr.z++));
}

// rotation.s++
f6()
{
        rotation a = <0.0, 0.0, 0.0, 1.0>;
        a.s++;
        llOwnerSay((string)(a.s++));
        gr.s++;
        llOwnerSay((string)(gr.s++));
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
    }
}
