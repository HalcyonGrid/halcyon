// Builds a bot outfit from items in this prim's inventory, with no copy of them in the owner's inventory.
// Put an object called "Wings" (copyable, yours) in this prim, then touch it.

string outfitName = "Winged guard";

default
{
    touch_start(integer n)
    {
        // The outfit has to exist before items can be added: save what the owner wears now, or save an existing bot.
        botSetOutfit(outfitName);

        integer rc = botOutfitAdd(outfitName, "Wings", ATTACH_BACK);
        if (rc != BOT_SUCCESS)
        {
            // BOT_NOT_FOUND: no such item here, or no such outfit. BOT_ERROR: not copyable, not yours, not an object (clothing and body parts are refused).
            // The reason has been said on the debug channel.
            llOwnerSay("Could not add the wings: " + (string)rc);
            return;
        }

        key bot = botCreateBot("Winged", "Guard", outfitName, llGetPos() + <1.0, 0.0, 0.0>, BOT_CREATE_DEFAULT);

        // Later: keep this look under another name, or take the wings off the outfit.
        botOutfitSaveAs(bot, outfitName + " copy");
        botOutfitRemove(outfitName, "Wings");
    }
}
