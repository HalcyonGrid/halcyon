// The hal* and HAL_* spellings of Halcyon's iw* functions and IW_* constants (ADR phlox/0010).
// hal-names-iw.lsl is the same script written with the iw* names: the two goldens must differ only in the syscall names of the
// assembly listing, never in the compiled script.
integer gLast;

default
{
    state_entry()
    {
        gLast = iwIntRand(10);
        string s = iwReverseString("abc");
        list l = iwParseString2List("a,b,c", [","], [], []);
        vector n = iwGroundSurfaceNormal(<1.0, 1.0, 0.0>);
        float c = iwClampFloat(1.5, 0.0, 1.0);
        if (iwDeliverInventory(0, NULL_KEY, "y") == IW_DELIVER_OK)
        {
            llOwnerSay(s);
        }
        llOwnerSay((string)IW_REMOTELOAD_SUCCESS);
    }
}
