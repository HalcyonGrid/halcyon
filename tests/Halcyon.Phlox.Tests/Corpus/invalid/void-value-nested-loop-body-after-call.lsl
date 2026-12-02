g() { }
integer n;
f()
{
    while (g()) { llSay(0, "x"); if (g()) ; }
}
default { state_entry() { } }
