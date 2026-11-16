using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// A bot that wears an attachment taken from the asset an outfit stores for it (brief 23 item 6; HalcyonGrid/phlox#9),
    /// in a real region: the rez path that has no inventory item in the owner's inventory to look up (it makes a transient
    /// one from the asset), the permission-sensitive part of the feature. The outfit's attachment row is written the way
    /// <c>botOutfitAdd</c> writes it (source 1, the asset, the item's name); what the function checks of the prim's item is in
    /// the unit tests (it needs an object item in a prim's inventory, which a headless viewer has no way to drop in).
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
            "        else if (message == \"saveas\") { integer rc = botOutfitSaveAs(bot, \"Guard copy\"); llSay(0, \"saveas \" + (string)rc); }\n" +
            "        else if (message == \"remove\") { integer rc = botOutfitRemove(\"Guard copy\", \"Wings\"); llSay(0, \"remove \" + (string)rc); }\n" +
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
            }
        }
    }
}
