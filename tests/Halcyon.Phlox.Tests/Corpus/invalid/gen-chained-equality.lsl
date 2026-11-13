// The parser and type checker accept a chained equality; the generator does not.
f()
{
    integer a = 1 == 2 != 3;
}

default { state_entry() { } }
