g(integer n) { }
f()
{
    integer a;
    vector v;
    a = (a = 2) + 1;
    v.x = v.y = 1.0;
    integer d = (a += 1) * (a -= 1);
    v.z += (v.x -= 2) * (a *= 3);
    llOwnerSay((string)a + (string)v + (string)d);
}
default { state_entry() { f(); } }
