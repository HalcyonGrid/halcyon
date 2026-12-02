// Every statement form the grammar accepts, in functions, events and nested blocks.
/* a block comment at global scope */
integer gCount;
integer gInit = 7;
float gF = 1.5;
string gS = "global";
key gK = "00000000-0000-0000-0000-000000000002";
vector gV = <1.0, 2.0, 3.0>;
rotation gR = <0.0, 0.0, 0.0, 1.0>;
list gL = [1, 2, 3];
float gF2;
string gS2;
key gK2;
vector gV2;
rotation gR2;
list gL2;

noReturn()
{
    // a comment inside a function body
    /* and a block one */
    ;
    ;;
    {
        integer inner = 1;
        {
            integer deeper = inner;
        }
    }
    {}
    return;
}

integer withReturn(integer a, float b, string c)
{
    if (a > 0) return a;
    else if (a < 0)
    {
        return -a;
    }
    else
        return (integer)b + (integer)c;
}

loops(integer n)
{
    integer i;
    while (i < n) i++;
    while (i > 0)
    {
        --i;
    }
    while (FALSE);
    do i++; while (i < n);
    do
    {
        i--;
    }
    while (i > 0);
    for (i = 0; i < n; i++) gCount++;
    for (i = 0; i < n; i += 2)
    {
        gCount += i;
    }
    for (; i < n; ) i++;
    for (i = 0; ; i++) jump done;
    for (;;) jump done;
    @done;
    float f = 1.0;
    while (f) f = 0.0;
    string s = "x";
    if (s) s = "";
    key k = NULL_KEY;
    if (k) k = "";
    vector v = ZERO_VECTOR;
    if (v) v = ZERO_VECTOR;
    rotation r = ZERO_ROTATION;
    while (r) r = ZERO_ROTATION;
    list l = [];
    do l = []; while (l);
    for (; f; ) f = 0.0;
}

jumps(integer n)
{
    jump forward;
    n = 1;
    @forward;
    @back;
    n++;
    if (n < 10) jump back;
    @first; @second;
    jump first;
}

ifs(integer a)
{
    if (a) ;
    if (a) ; else ;
    if (a) { } else { }
    if (a) if (a > 1) a = 2; else a = 3;
    if (a == 1) a = 1; else if (a == 2) a = 2; else if (a == 3) a = 3; else a = 4;
    if (!a) {
        a = 5;
    }
}

default
{
    // a comment inside a state
    /* a block comment inside a state */
    state_entry()
    {
        noReturn();
        integer r = withReturn(1, 2.0, "3");
        loops(r);
        jumps(r);
        ifs(r);
        state other;
    }

    touch_start(integer total)
    {
        if (total > 1) state default;
        return;
    }
}

state other
{
    state_entry()
    {
        state default;
    }
}

state empty_events
{
    timer()
    {
    }
    touch_end(integer n) { }
}
