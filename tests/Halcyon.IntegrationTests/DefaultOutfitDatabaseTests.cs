using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Halcyon.Data;
using Halcyon.Data.Inventory.MySQL;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Security;
using LibreMetaverse;
using log4net.Appender;
using log4net.Core;
using log4net.Repository.Hierarchy;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The default outfit (handoff brief 49) for accounts made through the real user data layer, the real inventory store and the real <c>avatarappearance</c> table:
    /// <c>UserProfileManager.AddUser</c> is what the admin API's create-account route, the console's <c>create user</c> and <c>ensure user</c> (the Compose test account) call, so
    /// every one of them gets what these tests check; the route itself is in <c>AdminApiAccountRoutesTests</c> and <c>grid init</c> in <c>GridInitTests</c>.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class DefaultOutfitDatabaseTests
    {
        private sealed class TestUsers : UserProfileManager
        {
            public TestUsers(MySQLUserData users) : base(null)
            {
                AddPlugin(users);
                Passwords = new PasswordVerifier(new Argon2idHasher(new Argon2Settings { MemoryKib = 256, Iterations = 1, Parallelism = 1, MaxConcurrent = 8, AllowLegacyHashes = true }));
            }

            public override UserProfileData SetupMasterUser(string firstName, string lastName) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(string firstName, string lastName, string password) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(UUID uuid) { throw new NotSupportedException(); }
        }

        private MySQLUserData m_data;
        private MySqlInventoryStorage m_store;
        private TestUsers m_users;

        [OneTimeSetUp]
        public void Open()
        {
            m_data = new MySQLUserData();
            m_data.Initialize(HalcyonDatabase.CoreConnectionString);
            m_store = new MySqlInventoryStorage(HalcyonDatabase.CoreConnectionString);
            ProviderRegistry.Instance.RegisterInterface<InventoryProviders>(new InventoryProviders(m_store));
            m_users = new TestUsers(m_data);
        }

        private static DefaultOutfit Shipped(string folder = DefaultOutfit.ShippedFolder)
        {
            return DefaultOutfit.FromLibraryFiles(Path.Combine(HalcyonDatabase.RepositoryRoot, "bin", "inventory", "Libraries.xml"), "Library", folder);
        }

        private static string UniqueName() => "Out" + Guid.NewGuid().ToString("N").Substring(0, 10);

        private UUID Make(string first = "Outfit", string last = null)
        {
            UUID id = m_users.AddUser(first, last ?? UniqueName(), "a long enough password", "o@example.org", 1000, 1000);
            Assert.That(id, Is.Not.EqualTo(UUID.Zero));
            return id;
        }

        private static List<Dictionary<string, string>> Rows(string sql, params (string Name, object Value)[] parameters)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                {
                    foreach ((string name, object value) in parameters)
                        command.Parameters.AddWithValue(name, value);
                    using (MySqlDataReader reader = command.ExecuteReader())
                    {
                        List<Dictionary<string, string>> rows = new List<Dictionary<string, string>>();
                        while (reader.Read())
                        {
                            Dictionary<string, string> row = new Dictionary<string, string>();
                            for (int i = 0; i < reader.FieldCount; i++)
                                row[reader.GetName(i)] = reader.IsDBNull(i) ? null : Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture);
                            rows.Add(row);
                        }
                        return rows;
                    }
                }
            }
        }

        private static int ItemCount(UUID account) => Rows("SELECT COUNT(*) AS n FROM inventoryitems WHERE avatarID = @id", ("@id", account.ToString())).Select(r => int.Parse(r["n"])).Single();

        private static int AppearanceRows(UUID account) => Rows("SELECT owner FROM avatarappearance WHERE owner = @id", ("@id", account.ToString())).Count;

        private Dictionary<string, InventoryFolderBase> Folders(UUID account) => m_store.GetTopLevelFolders(account).Where(f => f.ParentID != UUID.Zero).ToDictionary(f => f.Name);

        // ---- dressed ----

        [Test]
        public void AnAccountAddedThroughTheUserDataLayerIsDressedInTheShippedOutfitWithRealRowsEverywhere()
        {
            m_users.DefaultOutfit = Shipped();
            try
            {
                UUID id = Make();

                Dictionary<string, InventoryFolderBase> folders = Folders(id);
                List<InventoryItemBase> body = m_store.GetItemsInFolders(new[] { folders["Body Parts"].ID });
                List<InventoryItemBase> clothing = m_store.GetItemsInFolders(new[] { folders["Clothing"].ID });
                Assert.That(body.Select(i => (int)i.Flags), Is.EquivalentTo(new[] { 0, 1, 2, 3 }));
                Assert.That(clothing.Select(i => (int)i.Flags), Is.EquivalentTo(new[] { 4, 5 }));

                List<InventoryItemBase> cof = m_store.GetItemsInFolders(new[] { folders["Current Outfit"].ID });
                Assert.That(cof, Has.Count.EqualTo(6));
                Assert.That(cof.Select(l => l.AssetID), Is.EquivalentTo(body.Concat(clothing).Select(i => i.ID)));
                Assert.That(cof.All(l => l.AssetType == (int)AssetType.Link), Is.True);

                InventoryFolderBase outfit = m_store.GetTopLevelFolders(id).Single(f => f.Name == "My Outfits");
                InventoryFolderBase outfitFolder = m_store.GetAllFolders(id).Single(f => f.ParentID == outfit.ID);
                Assert.That(m_store.GetItemsInFolders(new[] { outfitFolder.ID }), Has.Count.EqualTo(6));

                // The folders' versions are the store's: each insert raised its folder, and a viewer that reads the login skeleton sees them.
                Assert.That(m_store.GetFolderAttributes(folders["Current Outfit"].ID).Version, Is.GreaterThan(1));

                AvatarAppearance appearance = m_data.GetUserAppearance(id);
                Assert.That(appearance, Is.Not.Null);
                Assert.That(appearance.Serial, Is.EqualTo(1));
                foreach (InventoryItemBase item in body.Concat(clothing))
                {
                    AvatarWearable wearable = appearance.GetWearableOfType((int)item.Flags);
                    Assert.That(wearable.ItemID, Is.EqualTo(item.ID));
                    Assert.That(wearable.AssetID, Is.EqualTo(item.AssetID));
                }
                Assert.That(AppearanceRows(id), Is.EqualTo(1));
            }
            finally
            {
                m_users.DefaultOutfit = null;
            }
        }

        [Test]
        public void MakingAnAccountWritesNoNoAppearanceWarningForTheNewAccount()
        {
            MemoryAppender appender = new MemoryAppender();
            Hierarchy repository = (Hierarchy)log4net.LogManager.GetRepository(typeof(MySQLUserData).Assembly);
            Level level = repository.Root.Level;
            repository.Root.AddAppender(appender);
            repository.Root.Level = Level.All;
            repository.Configured = true;
            m_users.DefaultOutfit = Shipped();
            try
            {
                UUID id = Make();

                Assert.That(AppearanceRows(id), Is.EqualTo(1));
                Assert.That(appender.GetEvents().Where(e => e.Level >= Level.Warn && e.RenderedMessage.Contains("No appearance found") && e.RenderedMessage.Contains(id.ToString())),
                    Is.Empty, "the pre-check of a new account finds nothing on purpose; that is not a warning");
            }
            finally
            {
                m_users.DefaultOutfit = null;
                repository.Root.RemoveAppender(appender);
                repository.Root.Level = level;
            }
        }

        [Test]
        public void ASecondAddOfTheSameNameIsRefusedAndTheOutfitIsInTheInventoryOnce()
        {
            m_users.DefaultOutfit = Shipped();
            try
            {
                string last = UniqueName();
                UUID id = Make("Twice", last);
                int items = ItemCount(id);

                UUID again = m_users.AddUser("Twice", last, "another long password", "o@example.org", 1000, 1000);

                Assert.That(again, Is.EqualTo(UUID.Zero));
                Assert.That(ItemCount(id), Is.EqualTo(items));
                Assert.That(items, Is.EqualTo(6 + 6 + 6));
                Assert.That(AppearanceRows(id), Is.EqualTo(1));

                // And the outfit itself, asked again for the same account, adds nothing.
                DefaultOutfitResult second = Shipped().Apply(id, m_store, m_data.GetUserAppearance, m_data.UpdateUserAppearance);
                Assert.That(second.Outcome, Is.EqualTo(DefaultOutfitOutcome.AlreadyDressed));
                Assert.That(ItemCount(id), Is.EqualTo(items));
            }
            finally
            {
                m_users.DefaultOutfit = null;
            }
        }

        [Test]
        public void AnExistingAccountIsNeverTouchedByTheOutfitOrByAnotherAccountBeingMade()
        {
            UUID existing = Make("Before");
            int items = ItemCount(existing);
            Assert.That(items, Is.EqualTo(0));
            Assert.That(AppearanceRows(existing), Is.EqualTo(0));

            m_users.DefaultOutfit = Shipped();
            try
            {
                Make("After");
            }
            finally
            {
                m_users.DefaultOutfit = null;
            }

            Assert.That(ItemCount(existing), Is.EqualTo(0));
            Assert.That(AppearanceRows(existing), Is.EqualTo(0));
            Assert.That(m_data.GetUserAppearance(existing), Is.Null);
        }

        [Test]
        public void WithNoDefaultOutfitAnAccountStartsAsItAlwaysDid()
        {
            m_users.DefaultOutfit = null;

            UUID id = Make();

            Assert.That(ItemCount(id), Is.EqualTo(0));
            Assert.That(AppearanceRows(id), Is.EqualTo(0));
            Assert.That(m_store.GetTopLevelFolders(id), Has.Count.EqualTo(21));
        }

        [Test]
        public void AMissingLibraryFolderStillMakesTheAccountWithItsInventoryAndAnUndressedAppearance()
        {
            m_users.DefaultOutfit = Shipped("Initial Outfits/No Such Outfit");
            try
            {
                string last = UniqueName();
                UUID id = m_users.AddUser("Undressed", last, "a long enough password", "o@example.org", 1000, 1000, UUID.Random(), out bool inventoryCreated);

                Assert.That(id, Is.Not.EqualTo(UUID.Zero));
                Assert.That(inventoryCreated, Is.True, "the inventory is made: only the outfit is missing");
                Assert.That(m_store.GetTopLevelFolders(id), Has.Count.EqualTo(21));
                Assert.That(ItemCount(id), Is.EqualTo(0));
                Assert.That(AppearanceRows(id), Is.EqualTo(0));
            }
            finally
            {
                m_users.DefaultOutfit = null;
            }
        }
    }
}
