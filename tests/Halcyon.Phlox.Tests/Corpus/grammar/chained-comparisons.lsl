// Chained comparisons in every context, with every comparison operator, mixed types.
integer gA = 1 == 2 != 3;
float gF = 1.5;

integer f(integer a, float b)
{
    if (a == 1 != 0) return a < 2 < 3;
    while (a > 1 > 0) a--;
    for (; a <= 2 >= 1 == 1; a++) ;
    do a++; while (b < 2.5 > 0 != 1);
    integer r = <1.0, 2.0, 3.0> == <1.0, 2.0, 3.0> != 0;
    r = "a" == "b" == 0;
    r = a < b > a <= b >= a;
    r = (a == 1) != (b == 2.0) == r;
    llOwnerSay((string)(a != 1 == 0));
    return a == 1 == 1 == 1 && b < 1 < 2 || r != 0 != 1;
}

default
{
    state_entry()
    {
        llOwnerSay((string)f(gA, gF));
    }
}
