using System.Linq;
using LibreMetaverse;
using NUnit.Framework;
using OpenSim.Data.MySQL;
using OpenSim.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// Storing a bot outfit against MySQL (findings 4 and 5 of the review of bot outfits and the god functions): a write the
    /// database refuses is reported, never "success", and leaves the outfit that was there whole, because the appearance row
    /// and the attachment rows are one transaction. (The user server's XML-RPC answer to a region, and the region's reading
    /// of it, are tested through a real grid in <c>BotOutfitFromPrimTests</c>.)
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class BotOutfitStoreTests
    {
        private static MySQLUserData s_users;

        [OneTimeSetUp]
        public void OpenUserData()
        {
            s_users = new MySQLUserData();
            s_users.Initialize(HalcyonDatabase.CoreConnectionString);
            Sql("DROP TRIGGER IF EXISTS botoutfit_store_test_refuse");
            Sql("CREATE TRIGGER botoutfit_store_test_refuse BEFORE INSERT ON botattachments FOR EACH ROW " +
                "BEGIN IF NEW.name = 'force-failure' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'refused for the test'; END IF; END");
        }

        private static AvatarAppearance OutfitOf(UUID owner, float height, params AvatarAttachment[] attachments)
        {
            var outfit = new AvatarAppearance(owner) { AvatarHeight = height };
            outfit.SetAttachments(attachments.ToList());
            return outfit;
        }

        private static AvatarAttachment Worn(string name, int point = 6)
        {
            return new AvatarAttachment(point, UUID.Random(), UUID.Random()) { Source = AvatarAttachment.SourcePrimAsset, Name = name };
        }

        // The attachment name the trigger below refuses. (The schema dumps are loaded with sql_mode cleared, so a name that is
        // too long is cut and not refused here; a trigger refuses whatever the mode is.)
        private const string TooLong = "force-failure";

        private static void Sql(string statement)
        {
            using (var connection = new MySqlConnector.MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (var command = new MySqlConnector.MySqlCommand(statement, connection))
                    command.ExecuteNonQuery();
            }
        }

        [OneTimeTearDown]
        public void DropTheTrigger()
        {
            Sql("DROP TRIGGER IF EXISTS botoutfit_store_test_refuse");
        }

        [Test]
        public void AnOutfitIsStoredAndTheAnswerSaysSo()
        {
            UUID owner = UUID.Random();

            BotOutfitStoreResult result = s_users.AddOrUpdateBotOutfit(owner, "Guard", OutfitOf(owner, 1.7f, Worn("Wings")), int.MaxValue);

            Assert.That(result, Is.EqualTo(BotOutfitStoreResult.Stored));
            Assert.That(s_users.GetBotOutfit(owner, "Guard").GetAttachments().Single().Name, Is.EqualTo("Wings"));
        }

        [Test]
        public void AWriteTheDatabaseRefusesIsReportedAndStoresNothing()
        {
            UUID owner = UUID.Random();

            BotOutfitStoreResult result = s_users.AddOrUpdateBotOutfit(owner, "Guard", OutfitOf(owner, 1.7f, Worn(TooLong)), int.MaxValue);

            Assert.That(result, Is.EqualTo(BotOutfitStoreResult.Failed), "botOutfitAdd must not say BOT_SUCCESS for this");
            Assert.That(s_users.GetBotOutfit(owner, "Guard"), Is.Null, "not even the appearance row of an outfit whose attachments were refused");
            Assert.That(s_users.GetBotOutfitsByOwner(owner), Is.Empty);
        }

        [Test]
        public void AFailureOfTheAttachmentRowsLeavesTheOutfitThatWasThereAsItWas()
        {
            UUID owner = UUID.Random();
            s_users.AddOrUpdateBotOutfit(owner, "Guard", OutfitOf(owner, 1.7f, Worn("Wings"), Worn("Halo", 7)), int.MaxValue);

            BotOutfitStoreResult result = s_users.AddOrUpdateBotOutfit(owner, "Guard", OutfitOf(owner, 2.5f, Worn("Cape", 8), Worn(TooLong, 9)), int.MaxValue);

            Assert.That(result, Is.EqualTo(BotOutfitStoreResult.Failed));
            AvatarAppearance read = s_users.GetBotOutfit(owner, "Guard");
            Assert.That(read.AvatarHeight, Is.EqualTo(1.7f), "the appearance row is not rewritten when the attachments could not be");
            Assert.That(read.GetAttachments().Select(a => a.Name), Is.EquivalentTo(new[] { "Wings", "Halo" }));
        }
    }
}
