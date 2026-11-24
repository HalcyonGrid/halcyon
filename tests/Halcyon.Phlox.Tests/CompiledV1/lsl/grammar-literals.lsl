// Every literal form: integers (decimal, hex, limits), floats (every lexer
// alternative, exponents), strings (every escape), and negated literals.
list ints = [0, 1, 42, 2147483647, -2147483648, 0x0, 0x7fffffff, 0xFFFFFFFF, 0xDeadBeef, 0x10, 007, -0x10];
list floats = [0.0, 1.0, 1., 0.5, .5, .25e1, 1.5e3, 1.5E3, 1.5e+3, 1.5e-3, 1e3, 1E-3, 1e+3, 3.402823466e38,
    1.175494351e-38, 1e-45, 0.1, 0.2, 0.3, 123456789.0, 1.23456789, -0.0, -1.5, -.5, -1e3, 100000000000000000000.0];
string escapes = "tab\tnewline\nquote\"backslash\\end";
string plain = "";
string spaces = "   ";
string unicode = "héllo wörld ✓ 日本";
string literalNewline = "line one
line two";
string quotes = "\"\"";
string backslashes = "\\\\";
string ctrl = "a	b";
vector constVec = <1.5, -2.5, 3.0e2>;
vector mixedVec = <1, 2.5, -3>;
rotation constRot = <0.5, -0.5, 1.5e-2, 1.0>;
rotation intRot = <1, 0, 0, -1>;

default
{
    state_entry()
    {
        integer i = -1;
        i = -0;
        i = 0xabcdef;
        float f = -1.;
        f = -.0;
        f = 1e10;
        llOwnerSay(llList2CSV(ints) + llList2CSV(floats) + escapes + plain + spaces + unicode
            + literalNewline + quotes + backslashes + ctrl + (string)constVec + (string)mixedVec
            + (string)constRot + (string)intRot + (string)i + (string)f);
    }
}
