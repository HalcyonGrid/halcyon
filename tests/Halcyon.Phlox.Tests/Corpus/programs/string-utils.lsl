// String and list utilities: padding, replace, split/join, sorting, number formatting.
string pad(string s, integer width, string fill)
{
    while (llStringLength(s) < width) s = fill + s;
    return s;
}

string replaceAll(string src, string find, string repl)
{
    if (find == "") return src;
    integer at = llSubStringIndex(src, find);
    string out = "";
    while (at != -1)
    {
        out += llGetSubString(src, 0, at - 1) + repl;
        src = llDeleteSubString(src, 0, at + llStringLength(find) - 1);
        at = llSubStringIndex(src, find);
    }
    return out + src;
}

string formatFloat(float f, integer places)
{
    integer negative = f < 0;
    if (negative) f = -f;
    integer scale = 1;
    integer i;
    for (i = 0; i < places; i++) scale *= 10;
    integer whole = (integer)f;
    integer frac = llRound((f - whole) * scale);
    if (frac >= scale) { whole += 1; frac -= scale; }
    string s = (string)whole;
    if (places > 0) s += "." + pad((string)frac, places, "0");
    if (negative) s = "-" + s;
    return s;
}

list bubbleSort(list items)
{
    integer n = llGetListLength(items);
    integer swapped = TRUE;
    while (swapped)
    {
        swapped = FALSE;
        integer i;
        for (i = 1; i < n; ++i)
        {
            if (llList2Integer(items, i - 1) > llList2Integer(items, i))
            {
                items = llListReplaceList(items, [llList2Integer(items, i), llList2Integer(items, i - 1)], i - 1, i);
                swapped = TRUE;
            }
        }
        --n;
    }
    return items;
}

string hex(integer value)
{
    string digits = "0123456789abcdef";
    string out = "";
    integer i;
    for (i = 0; i < 8; ++i)
    {
        out = llGetSubString(digits, value & 0xF, value & 0xF) + out;
        value = value >> 4;
    }
    return "0x" + out;
}

integer bitCount(integer v)
{
    integer count = 0;
    while (v)
    {
        count += v & 1;
        v = (v >> 1) & 0x7FFFFFFF;
    }
    return count;
}

default
{
    state_entry()
    {
        llOwnerSay(pad("7", 3, "0"));
        llOwnerSay(replaceAll("a-b-c", "-", "+"));
        llOwnerSay(formatFloat(-3.14159, 2) + " " + formatFloat(2.999, 2));
        llOwnerSay(llList2CSV(bubbleSort([5, 3, 9, 1, 7, 2])));
        llOwnerSay(hex(-1) + " " + hex(255) + " " + (string)bitCount(0xF0F0));
        list parts = llParseStringKeepNulls("a,,b;c", [",", ";"], []);
        llOwnerSay(llDumpList2String(parts, "|") + " " + (string)llGetListLength(parts));
        llOwnerSay(llToLower("MiXeD") + llToUpper("case") + llStringTrim("  x  ", STRING_TRIM));
        llOwnerSay((string)llListStatistics(LIST_STAT_MEAN, [1, 2, 3, 4]));
    }
}
