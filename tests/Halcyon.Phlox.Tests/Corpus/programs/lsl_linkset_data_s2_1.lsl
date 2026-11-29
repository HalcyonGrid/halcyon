// Linkset data (brief 105 batch S2-1): the thirteen functions (table indexes 606 to 618), the linkset_data event and the ten LINKSETDATA_* constants, each used once.
list gList;
integer gInt;
string gString;

default
{
    state_entry()
    {
        gInt = llLinksetDataWrite("count", "1");
        gInt = llLinksetDataWriteProtected("secret", "value", "pass phrase");
        gString = llLinksetDataRead("count");
        gString = llLinksetDataReadProtected("secret", "pass phrase");
        gInt = llLinksetDataDelete("count");
        gInt = llLinksetDataDeleteProtected("secret", "pass phrase");
        gList = llLinksetDataDeleteFound("^tmp_", "");
        gList = llLinksetDataFindKeys("(?i)^[[:alpha:]]+$", 0, 10);
        gList = llLinksetDataListKeys(0, 0);
        gInt = llLinksetDataCountKeys();
        gInt = llLinksetDataCountFound("^k");
        gInt = llLinksetDataAvailable();
        llLinksetDataReset();
        if (gInt == LINKSETDATA_OK || gInt == LINKSETDATA_EMEMORY || gInt == LINKSETDATA_ENOKEY || gInt == LINKSETDATA_EPROTECTED || gInt == LINKSETDATA_NOTFOUND || gInt == LINKSETDATA_NOUPDATE)
            gString = "return code";
    }

    linkset_data(integer action, string name, string value)
    {
        if (action == LINKSETDATA_RESET) gString = "reset";
        else if (action == LINKSETDATA_UPDATE) gString = name + "=" + value;
        else if (action == LINKSETDATA_DELETE) gString = "deleted " + name;
        else if (action == LINKSETDATA_MULTIDELETE) gString = "deleted " + name;
    }
}
