// Expression forms: precedence, grouping, chained assignment, vectors next to
// comparisons, constants of every kind, calls, lists and subscripts.
integer gI = 1;
vector gV = <1.0, 2.0, 3.0>;
rotation gR = <0.1, 0.2, 0.3, 0.4>;
vector gNegV = -<1.0, 2.0, 3.0>;
list gList = [gI, 2.5, "three", <1.0, 1.0, 1.0>, <0.0, 0.0, 0.0, 1.0>, NULL_KEY];
integer gHex = 0xFF;
integer gNeg = -5;
float gNegF = -2.5;

integer twice(integer x) { return x * 2; }
float half(float x) { return x / 2; }
vector vec() { return <1, 2, 3>; }
list nothing() { return []; }

precedence()
{
    integer a = 1 + 2 * 3 - 4 / 2 % 3;
    a = (1 + 2) * (3 - 4);
    a = 1 << 2 + 3 >> 1;
    a = 1 | 2 & 3 ^ 4;
    a = 1 || 0 && 1;
    a = (1 == 2) != 3;
    a = 1 < 2 == 2 > 1;
    a = 1 <= 2 != 3 >= 4;
    a = -a * -a;
    a = !a + ~a;
    a = !!a;
    a = ~~a;
    a = - -a;
    a = -(-a);
    a = (integer)"5" + (integer)2.5;
    a = (integer)-2.5;
    a = -(integer)2.5;
    a = ((a));
    a = twice(twice(a)) + twice(1) * twice(2);
    float f = 1 + 2.0;
    f = 2.0 * 3;
    f = -f;
    f = half(f) + half(1);
    f = (float)a / 3;
}

chained()
{
    integer a;
    integer b;
    integer c;
    a = b = c = 3;
    a += b -= c *= 2;
    (a = 5);
    if ((a = b) == c) a = 0;
    while ((b -= 1) > 0) c++;
    vector v;
    v.y += (v.z = 2.0);
    float f = v.x + v.y * v.z;
    rotation r;
    r.s = r.x = r.y = r.z = 0.5;
    f = gV.x + gR.s - v.z;
}

vectors()
{
    vector a = <1.0, 2.0, 3.0>;
    vector b = <1, 2, 3>;
    vector c = <a.x, a.y + 1, -a.z>;
    vector d = <1.0, 2.0, 3.0> + <4.0, 5.0, 6.0>;
    vector e = -<1.0, 2.0, 3.0>;
    vector g = <-1.0, -2.0, -3.0>;
    vector h = <1.5 * 2, (2 < 1), 3 - 1>;
    rotation r = <0.0, 0.0, 0.0, 1.0>;
    rotation s = <1, 2, 3, 4>;
    rotation t = <a.x, a.y, a.z, 1.0>;
    rotation u = -<0.0, 0.0, 0.0, 1.0>;
    integer cmp = 1 < 2;
    cmp = 2 > 1;
    cmp = 1 > 2 || 2 < 3;
    cmp = a == <1.0, 2.0, 3.0>;
    cmp = <1.0, 2.0, 3.0> == a;
    cmp = r != <0.0, 0.0, 0.0, 1.0>;
    a = a * r;
    a = a / r;
    r = r * s;
    a = vec();
    float x = a.x;
    x = <1.0, 2.0, 3.0> * <4.0, 5.0, 6.0>;
    a = <1.0, 2.0, 3.0> % <4.0, 5.0, 6.0>;
    a = a * 2.0;
    a = 2 * a;
    a = a / 2;
}

constants()
{
    integer i = TRUE + FALSE + ALL_SIDES + AGENT + STATUS_PHYSICS + (integer)PI_BY_TWO;
    float f = PI + TWO_PI + DEG_TO_RAD + RAD_TO_DEG + SQRT2;
    string s = EOF + (string)NULL_KEY;
    key k = NULL_KEY;
    vector v = ZERO_VECTOR + TOUCH_INVALID_TEXCOORD;
    rotation r = ZERO_ROTATION;
    list l = [ZERO_VECTOR, ZERO_ROTATION, NULL_KEY, EOF, PI, TRUE];
    llOwnerSay((string)i + (string)f + s + (string)k + (string)v + (string)r + (string)l);
}

lists()
{
    list empty = [];
    list one = [1];
    list mixed = [1, 2.0, "3", (key)"4", <5.0, 5.0, 5.0>, <6.0, 6.0, 6.0, 6.0>];
    list exprs = [1 + 2, twice(3), gList != [], -gI, (string)gI];
    list joined = empty + one + mixed + exprs;
    joined += 7;
    joined += [8];
    joined = 9 + joined;
    joined = "x" + joined;
    joined = joined + <1.0, 1.0, 1.0>;
    integer len = joined != [];
    len = [] == [];
    joined = (list)"x" + (list)1 + (list)2.0;
    joined = nothing();
    llOwnerSay(llList2CSV(joined) + (string)len);
}

calls()
{
    llOwnerSay("hello");
    llSetText("text", <1.0, 1.0, 1.0>, 1.0);
    llSetTimerEvent(0);
    float t = llGetTime();
    integer r = llRound(llFrand(10.0));
    string s = llGetSubString(llToUpper("abc"), 0, -1);
    list l = llParseString2List("a,b", [","], []);
    key k = llGetOwner();
    llSay(0, (string)t + (string)r + s + llDumpList2String(l, "|") + (string)k);
    precedence();
    chained();
    vectors();
    constants();
    lists();
}

default
{
    state_entry()
    {
        calls();
    }

    touch_start(integer n)
    {
        integer i;
        for (i = 0; i < n; ++i)
            llSay(0, llDetectedName(i) + " " + (string)llDetectedKey(i));
    }
}
