using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LibreMetaverse;
using LibreMetaverse.Packets;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// A bot that wears an attachment taken from the asset an outfit stores for it (brief 23 item 6; HalcyonGrid/phlox#9),
    /// in a real region: the rez path that has no inventory item in the owner's inventory to look up (it makes a transient
    /// one from the asset), the permission-sensitive part of the feature.
    ///
    /// One test writes the outfit's attachment row by hand, the way a writer other than <c>botOutfitAdd</c> would (source 1, the
    /// asset of another account's object): the wear-time checks must let it through because the object passes them. Two
    /// others use <c>botOutfitAdd</c> itself, from an object the owner drops into the script's prim as a viewer does: one
    /// that is stored, worn by a bot, saved again and removed by name; one whose write the database refuses (a trigger), which
    /// the script must be told is BOT_ERROR, not BOT_SUCCESS, all the way through the real user server.
    ///
    /// A script in a prim of the owner saves the owner's appearance as an outfit, creates a bot with it, and saves the bot as a
    /// second outfit; the test reads what the viewer is told about the bot's attachments and what the database holds.
    /// </summary>
    [TestFixture]
    public class BotOutfitFromPrimTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        private const string Script =
            "key bot;\n" +
            "default\n{\n" +
            "    state_entry()\n    {\n        llListen(CHANNEL, \"\", NULL_KEY, \"\");\n        llSay(0, \"ready\");\n    }\n" +
            "    listen(integer channel, string name, key id, string message)\n    {\n" +
            "        if (message == \"save\") { botSetOutfit(\"Guard\"); llSay(0, \"saved\"); }\n" +
            "        else if (message == \"create\") { bot = botCreateBot(\"Winged\", \"NAMEPART\", \"Guard\", llGetPos() + <2.0, 0.0, 0.0>, BOT_CREATE_DEFAULT); llSay(0, \"bot \" + (string)bot); }\n" +
            "        else if (message == \"kill\") { botRemoveBot(bot); llSay(0, \"killed\"); }\n" +
            "        else if (message == \"saveas\") { integer rc = botOutfitSaveAs(bot, \"Guard copy\"); llSay(0, \"saveas \" + (string)rc); }\n" +
            "        else if (message == \"remove\") { integer rc = botOutfitRemove(\"Guard copy\", \"Wings\"); llSay(0, \"remove \" + (string)rc); }\n" +
            "        else if (message == \"add\") { integer rc = botOutfitAdd(\"Guard\", \"ITEMNAME\", 9); llSay(0, \"add \" + (string)rc); }\n" +
            "        else if (message == \"removeadded\") { integer rc = botOutfitRemove(\"Guard copy\", \"ITEMNAME\"); llSay(0, \"remove \" + (string)rc); }\n" +
            "    }\n}\n";

        private static int s_channel = 2000;

        private static void WriteWingsRow(ViewerAccount owner, UUID asset)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(
                    "INSERT INTO botattachments (UUID, outfitName, attachpoint, item, asset, source, name) VALUES (@owner, 'Guard', 9, @item, @asset, 1, 'Wings')", connection))
                {
                    command.Parameters.AddWithValue("@owner", owner.Id.ToString());
                    command.Parameters.AddWithValue("@item", UUID.Random().ToString());
                    command.Parameters.AddWithValue("@asset", asset.ToString());
                    command.ExecuteNonQuery();
                }
            }
        }

        /// <summary>Puts the owner's object item (the one made from the asset) into the prim's inventory, as a viewer's drag and drop does.</summary>
        private static void DropIntoPrim(GodRezObjectTests.Visitor visitor, Primitive prim, ViewerAccount owner, UUID asset, string name = GodRezObjectTests.ObjectName)
        {
            UUID item = new UUID(GodRezObjectTests.Scalar("SELECT inventoryID FROM inventoryitems WHERE avatarID = @a AND assetID = '" + asset + "' LIMIT 1", owner));
            UUID folder = new UUID(GodRezObjectTests.Scalar("SELECT parentFolderID FROM inventoryitems WHERE inventoryID = '" + item + "'", owner));
            visitor.Viewer.Client.Network.SendPacket(new UpdateTaskInventoryPacket
            {
                AgentData = new UpdateTaskInventoryPacket.AgentDataBlock { AgentID = visitor.Viewer.Client.Self.AgentID, SessionID = visitor.Viewer.Client.Self.SessionID },
                UpdateData = new UpdateTaskInventoryPacket.UpdateDataBlock { LocalID = prim.LocalID, Key = 0 },
                InventoryData = new UpdateTaskInventoryPacket.InventoryDataBlock
                {
                    ItemID = item, FolderID = folder, CreatorID = owner.Id, OwnerID = owner.Id, GroupID = UUID.Zero,
                    BaseMask = 0x7FFFFFFF, OwnerMask = 0x7FFFFFFF, GroupMask = 0, EveryoneMask = 0, NextOwnerMask = 0x7FFFFFFF,
                    GroupOwned = false, TransactionID = UUID.Zero, Type = (sbyte)AssetType.Object, InvType = (sbyte)InventoryType.Object,
                    Flags = 0, SaleType = 0, SalePrice = 0, Name = Utils.StringToBytes(name), Description = new byte[0], CreationDate = 0, CRC = 0,
                },
            });
        }

        private static List<string> Rows(ViewerAccount owner, string outfit)
        {
            List<string> rows = new List<string>();
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(
                    "SELECT CONCAT(attachpoint, '|', source, '|', name, '|', asset) FROM botattachments WHERE UUID = @owner AND outfitName = @outfit ORDER BY name", connection))
                {
                    command.Parameters.AddWithValue("@owner", owner.Id.ToString());
                    command.Parameters.AddWithValue("@outfit", outfit);
                    using (MySqlDataReader reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                            rows.Add(reader.GetString(0));
                    }
                }
            }
            return rows;
        }

        /// <summary>Creates the bot with the outfit "Guard", waits for it and its wings to reach the viewer and checks the wings.</summary>
        private static async Task<(UUID Bot, Primitive Wings)> CreateTheBotAndSeeItsWings(GodRezObjectTests.Visitor visitor, int channel)
        {
            visitor.Viewer.Client.Self.Chat("create", channel, ChatType.Normal);
            await LoginTests.WaitFor(() => visitor.HeardStartingWith("bot ") != null, "the bot to be created");
            UUID bot = new UUID(visitor.HeardStartingWith("bot ").Substring(4));
            Assert.That(bot, Is.Not.EqualTo(UUID.Zero), "botCreateBot said: " + visitor.HeardStartingWith("bot ") + "\n" + World.Logs());

            // The bot arrives in the viewer's world, and the wings on it: an object whose parent is the bot, of the asset's size.
            Simulator sim = visitor.Viewer.Client.Network.CurrentSim;
            Avatar botAvatar = null;
            await LoginTests.WaitFor(() => (botAvatar = sim.ObjectsAvatars.Values.FirstOrDefault(a => a.ID == bot)) != null, "the bot to be seen");

            Primitive wings = null;
            await LoginTests.WaitFor(() =>
            {
                lock (visitor.Objects)
                    wings = visitor.Objects.Values.FirstOrDefault(p => p.ParentID == botAvatar.LocalID);
                return wings != null;
            }, "the bot to wear the wings\n" + World.Logs());

            Assert.That(wings.Scale.X, Is.EqualTo(GodRezObjectTests.DistinctScale.X).Within(0.01), "the object is the one the stored asset holds");
            Assert.That(wings.Scale.Y, Is.EqualTo(GodRezObjectTests.DistinctScale.Y).Within(0.01));
            Assert.That(wings.Scale.Z, Is.EqualTo(GodRezObjectTests.DistinctScale.Z).Within(0.01));
            Assert.That((int)wings.PrimData.AttachmentPoint, Is.EqualTo(9), "at the point the outfit says");

            // The bot, not the owner, owns what it wears (the same rule as for an attachment from the owner's inventory).
            Primitive.ObjectProperties properties = null;
            await LoginTests.WaitFor(() =>
            {
                lock (visitor.Properties)
                {
                    if (visitor.Properties.TryGetValue(wings.ID, out properties))
                        return true;
                }
                visitor.Viewer.Client.Objects.SelectObject(sim, wings.LocalID);
                visitor.Viewer.Client.Objects.DeselectObject(sim, wings.LocalID);
                return false;
            }, "the properties of the wings");
            Assert.That(properties.OwnerID, Is.EqualTo(bot));

            return (bot, wings);
        }

        /// <summary>
        /// Removes the bot the script made, and waits for the viewer to be told it is gone. A bot outlives the avatar that owns it (it goes by script, or when the region stops), and the region
        /// is shared by every fixture of the assembly: one left here is an avatar in the way of whatever counts avatars after (the bot partner fixture's tests failed on two of them).
        /// </summary>
        private static async Task RemoveTheBot(GodRezObjectTests.Visitor visitor, int channel, UUID bot)
        {
            visitor.Viewer.Client.Self.Chat("kill", channel, ChatType.Normal);
            await LoginTests.WaitFor(() => visitor.HasHeard("killed"), "the script to remove the bot");
            Simulator sim = visitor.Viewer.Client.Network.CurrentSim;
            await LoginTests.WaitFor(() => !sim.ObjectsAvatars.Values.Any(a => a.ID == bot), "the bot to leave the viewer's world", 60);
        }

        [Test]
        public async Task ABotWearsAnAttachmentRezzedFromTheAssetAnOutfitStoresAndSavesItAgain()
        {
            ViewerAccount maker = await World.CreateAccount();
            UUID asset = await GodRezObjectTests.MakeAnObjectAsset(maker);

            ViewerAccount owner = await World.CreateAccount();
            int channel = System.Threading.Interlocked.Increment(ref s_channel);
            string namePart = "Guard" + channel;

            await using (GodRezObjectTests.Visitor visitor = await GodRezObjectTests.Visitor.Enter(owner, null))
            {
                await GodRezObjectTests.InstallScript(visitor, Script.Replace("CHANNEL", channel.ToString()).Replace("NAMEPART", namePart));

                // The owner's appearance becomes the outfit "Guard"; then the wings are added to it as botOutfitAdd stores them.
                visitor.Viewer.Client.Self.Chat("save", channel, ChatType.Normal);
                await LoginTests.WaitFor(() => visitor.HasHeard("saved"), "the outfit to be saved");
                Assert.That(GodRezObjectTests.Scalar("SELECT COUNT(*) FROM botappearance WHERE Owner = @a AND OutfitName = 'Guard'", owner), Is.EqualTo("1"), "the saved outfit");
                WriteWingsRow(owner, asset);

                (UUID bot, Primitive wings) = await CreateTheBotAndSeeItsWings(visitor, channel);

                // Save what the bot wears as a new outfit: the wings keep the asset, the source and the name.
                visitor.Viewer.Client.Self.Chat("saveas", channel, ChatType.Normal);
                await LoginTests.WaitFor(() => visitor.HeardStartingWith("saveas ") != null, "botOutfitSaveAs to return");
                Assert.That(visitor.HeardStartingWith("saveas "), Is.EqualTo("saveas 0"), "BOT_SUCCESS");
                Assert.That(Rows(owner, "Guard copy"), Is.EqualTo(new[] { "9|1|Wings|" + asset }), "what the bot wore, as the outfit holds it");
                Assert.That(Rows(owner, "Guard"), Is.EqualTo(new[] { "9|1|Wings|" + asset }), "the outfit it was made from is as it was");

                // And take them off the copy again, by the name.
                visitor.Viewer.Client.Self.Chat("remove", channel, ChatType.Normal);
                await LoginTests.WaitFor(() => visitor.HeardStartingWith("remove ") != null, "botOutfitRemove to return");
                Assert.That(visitor.HeardStartingWith("remove "), Is.EqualTo("remove 0"));
                Assert.That(Rows(owner, "Guard copy"), Is.Empty);
                Assert.That(Rows(owner, "Guard"), Has.Count.EqualTo(1), "only the copy changed");

                await RemoveTheBot(visitor, channel, bot);
            }
        }

        private static async Task<(GodRezObjectTests.Visitor Visitor, Primitive Prim)> ScriptedOwner(ViewerAccount owner, int channel, string itemName)
        {
            GodRezObjectTests.Visitor visitor = await GodRezObjectTests.Visitor.Enter(owner, null);
            Primitive prim = await GodRezObjectTests.InstallScript(visitor,
                Script.Replace("CHANNEL", channel.ToString()).Replace("NAMEPART", "Guard" + channel).Replace("ITEMNAME", itemName));
            visitor.Viewer.Client.Self.Chat("save", channel, ChatType.Normal);
            await LoginTests.WaitFor(() => visitor.HasHeard("saved"), "the outfit to be saved");
            return (visitor, prim);
        }

        [Test]
        public async Task BotOutfitAddStoresAnObjectFromThePrimAndABotWearsItAndItIsRemovedByName()
        {
            ViewerAccount owner = await World.CreateAccount();
            UUID asset = await GodRezObjectTests.MakeAnObjectAsset(owner);   // the owner's own object, as botOutfitAdd requires
            int channel = System.Threading.Interlocked.Increment(ref s_channel);

            (GodRezObjectTests.Visitor visitor, Primitive prim) = await ScriptedOwner(owner, channel, GodRezObjectTests.ObjectName);
            await using (visitor)
            {
                DropIntoPrim(visitor, prim, owner, asset);
                await Task.Delay(3000);

                visitor.Viewer.Client.Self.Chat("add", channel, ChatType.Normal);
                await LoginTests.WaitFor(() => visitor.HeardStartingWith("add ") != null, "botOutfitAdd to return");
                Assert.That(visitor.HeardStartingWith("add "), Is.EqualTo("add 0"), "BOT_SUCCESS\n" + World.Logs());
                Assert.That(Rows(owner, "Guard"), Is.EqualTo(new[] { "9|1|" + GodRezObjectTests.ObjectName + "|" + asset }),
                    "the row botOutfitAdd wrote, through the user server");

                (UUID bot, _) = await CreateTheBotAndSeeItsWings(visitor, channel);

                visitor.Viewer.Client.Self.Chat("saveas", channel, ChatType.Normal);
                await LoginTests.WaitFor(() => visitor.HeardStartingWith("saveas ") != null, "botOutfitSaveAs to return");
                Assert.That(visitor.HeardStartingWith("saveas "), Is.EqualTo("saveas 0"));

                visitor.Viewer.Client.Self.Chat("removeadded", channel, ChatType.Normal);
                await LoginTests.WaitFor(() => visitor.HeardStartingWith("remove ") != null, "botOutfitRemove to return");
                Assert.That(visitor.HeardStartingWith("remove "), Is.EqualTo("remove 0"));
                Assert.That(Rows(owner, "Guard copy"), Is.Empty);

                await RemoveTheBot(visitor, channel, bot);
            }
        }

        [Test]
        public async Task ABotOutfitAddTheDatabaseRefusesIsBotErrorNotBotSuccess()
        {
            // The whole way: script, region, XML-RPC to the user server, MySQL. A trigger refuses the attachment row of an
            // object with the name below, so the write fails after the checks have passed and the user server must say so.
            const string refused = "force-failure";
            string trigger = "botoutfit_viewer_refuse_" + System.Threading.Interlocked.Increment(ref s_channel);
            Sql("CREATE TRIGGER " + trigger + " BEFORE INSERT ON botattachments FOR EACH ROW " +
                "BEGIN IF NEW.name = '" + refused + "' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'refused for the test'; END IF; END");
            try
            {
                ViewerAccount owner = await World.CreateAccount();
                UUID asset = await GodRezObjectTests.MakeAnObjectAsset(owner, refused);
                int channel = System.Threading.Interlocked.Increment(ref s_channel);

                (GodRezObjectTests.Visitor visitor, Primitive prim) = await ScriptedOwner(owner, channel, refused);
                await using (visitor)
                {
                    DropIntoPrim(visitor, prim, owner, asset, refused);
                    await Task.Delay(3000);

                    visitor.Viewer.Client.Self.Chat("add", channel, ChatType.Normal);
                    await LoginTests.WaitFor(() => visitor.HeardStartingWith("add ") != null, "botOutfitAdd to return");

                    Assert.That(visitor.HeardStartingWith("add "), Is.EqualTo("add -3"), "BOT_ERROR: nothing was stored\n" + World.Logs());
                    Assert.That(Rows(owner, "Guard"), Is.Empty);
                }
            }
            finally
            {
                Sql("DROP TRIGGER IF EXISTS " + trigger);
            }
        }

        private static void Sql(string statement)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(statement, connection))
                    command.ExecuteNonQuery();
            }
        }
    }
}
