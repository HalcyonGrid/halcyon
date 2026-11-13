// Generated: binary-mod-globals, every combination the compiler accepts.
integer ga00 = 3;
integer gb00 = 3;
vector ga44 = <1.0, 2.0, 3.0>;
vector gb44 = <1.0, 2.0, 3.0>;
// integer % integer
f0()
{
        llOwnerSay((string)(ga00 % gb00));
}

// vector % vector
f1()
{
        llOwnerSay((string)(ga44 % gb44));
}

default
{
    state_entry()
    {
        f0();
        f1();
    }
}
