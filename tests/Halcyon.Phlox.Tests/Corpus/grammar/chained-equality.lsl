// A chained equality compiles left to right: (1 == 2) != 3.
f()
{
    integer a = 1 == 2 != 3;
}

default { state_entry() { } }
