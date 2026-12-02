// Vector and rotation literals next to comparisons: LSL.g disables '>' inside a literal.
f()
{
    vector a = <llVecMag(<1,2,3>), 0, 0>;
    vector b = <0, 0, llVecMag(<1,2,3>)>;
    list l = [<1,2,3>, 2 > 1];
    rotation r = <1, 2, 3, llVecMag(<1,2,3>)>;
    integer i = 3 >= 2;
    i = <1,2,3> == <1,2,3>;
    vector c = < 1 , 2 , - 3 >;
    vector d = <1 < 2, 2 <= 3, -1>;
    i = 1 < 2 == 3 > 2;
    llOwnerSay((string)a + (string)b + (string)l + (string)r + (string)i + (string)c + (string)d);
}

default { state_entry() { f(); } }
