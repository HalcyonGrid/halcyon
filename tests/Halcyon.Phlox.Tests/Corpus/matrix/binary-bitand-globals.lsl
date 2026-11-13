// Generated: binary-bitand-globals, every combination the compiler accepts.
integer ga00 = 3;
integer gb00 = 3;
// integer & integer
f0()
{
        llOwnerSay((string)(ga00 & gb00));
}

default
{
    state_entry()
    {
        f0();
    }
}
