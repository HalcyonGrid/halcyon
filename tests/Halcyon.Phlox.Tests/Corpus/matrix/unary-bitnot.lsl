// Generated: unary-bitnot, every combination the compiler accepts.
// ~integer
f0()
{
        integer a = 3;
        llOwnerSay((string)(~a));
}

default
{
    state_entry()
    {
        f0();
    }
}
