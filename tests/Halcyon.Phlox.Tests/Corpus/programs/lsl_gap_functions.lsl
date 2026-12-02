// The functions of the LSL gap check (docs/lsl-coverage.md), each called once with its own signature: the table indexes they were given are part of the compiled script.
list gList;
string gText;
integer gInt;
float gFloat;
vector gVec;
rotation gRot;

default
{
    state_entry()
    {
        gInt = llOrd("abc", 1);
        gText = llChar(97);
        gText = llReplaceSubString("a-b-c", "-", "+", 0);
        gInt = llHash("hash me");
        gText = llXorBase64("SGVsbG8=", "S0VZ");

        gList = llList2ListSlice([0, 1, 2, 3, 4, 5, 6], 0, -1, 3, 1);
        gInt = llListFindStrided(["a", 0, "b", 1], ["b"], 0, -1, 2);
        gInt = llListFindListNext([1, 2, 1, 2], [1, 2], 1);
        gList = llListSortStrided(["b", 2, "a", 1], 2, 1, TRUE);

        gText = llComputeHash("message", "sha256");
        gText = llHMAC("key", "message", "sha1");
        gText = llSHA256String("message");
        gVec = llsRGB2Linear(<0.5, 0.5, 0.5>);
        gVec = llLinear2sRGB(<0.5, 0.5, 0.5>);

        gText = llGetInventoryDesc("notecard");
        key k = llGetObjectLinkKey(llGetKey(), 1);
        k = llName2Key("Someone Resident");

        gInt = llGetDayLength();
        gInt = llGetDayOffset();
        gInt = llGetRegionDayLength();
        gInt = llGetRegionDayOffset();
        gFloat = llGetRegionTimeOfDay();
        gRot = llGetSunRotation();
        gRot = llGetRegionSunRotation();
        gRot = llGetMoonRotation();
        gRot = llGetRegionMoonRotation();
    }
}
