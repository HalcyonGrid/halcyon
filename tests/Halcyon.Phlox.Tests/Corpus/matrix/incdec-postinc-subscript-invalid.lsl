// Generated: incdec-postinc-subscript, every combination the compiler rejects.
vector gv = <1.0, 2.0, 3.0>;
// vector.s++
f0()
{
        vector a = <1.0, 2.0, 3.0>;
        a.s++;
        llOwnerSay((string)(a.s++));
        gv.s++;
        llOwnerSay((string)(gv.s++));
}

default
{
    state_entry()
    {
    }
}
