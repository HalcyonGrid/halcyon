//start_unprocessed_text
/*default
{
    state_entry()
    {
        llListen(202612010, "", NULL_KEY, "");
        llOwnerSay("ready");
    }
    
    touch(integer num)
    {
        llWhisper(0, "whisper");
        llWhisper(202612010, "whisper");
        llSay(0, "say");
        llSay(202612010, "say");
        llShout(0, "shout");
        llShout(202612010, "shout");
    }
    
    listen(integer channel, string name, key id, string message) {
        llOwnerSay(llList2CSV(["msg recv", "ch", channel, "name",name,"id",id,"msg",message]));
    }
}*/
//end_unprocessed_text
//nfo_preprocessor_version 0
//program_version Firestorm-private 7.3.0.82970 - Test User
//last_compiled 12/01/2026 12:42:55
//mono




default
{
    state_entry()
    {
        llListen(202612010, "", NULL_KEY, "");
        llOwnerSay("ready");
    }
    
    touch(integer num)
    {
        llWhisper(0, "whisper");
        llWhisper(202612010, "whisper");
        llSay(0, "say");
        llSay(202612010, "say");
        llShout(0, "shout");
        llShout(202612010, "shout");
    }
    
    listen(integer channel, string name, key id, string message) {
        llOwnerSay(llList2CSV(["msg recv", "ch", channel, "name",name,"id",id,"msg",message]));
    }
}
