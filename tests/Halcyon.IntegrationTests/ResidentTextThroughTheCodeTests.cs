using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Data.Inventory.MySQL;
using Halcyon.Region.Data.Thoosa.Engines;
using Halcyon.Testing;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;
using Halcyon.Data;
using Halcyon.Data.MySQL;
using Halcyon.Data.SimpleDB;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.Land;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using Halcyon.Region.Tests;
using Halcyon.Region.OptionalModules.Avatar.FlexiGroups;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// An emoji in the text a resident types, through the code that stores it (brief 42): until the columns were utf8mb4 and the
    /// session said so, each of these came back cut at the first emoji. The columns themselves are covered one by one by
    /// EmojiRoundTripTests; these are the paths that reach them: groups, inventory, profiles, bot outfits, the region's objects and
    /// parcels, estates and the offline message table.
    /// </summary>
    [TestFixture]
    public class ResidentTextThroughTheCodeTests
    {
        private const string Grin = "\U0001F600";
        private const string Fish = "\U0001F41F";

        private static string Text(string what) { return what + " " + Grin + " tail " + Fish; }

        [Test]
        public void AGroupsNameCharterRoleAndNoticeKeepTheirEmoji()
        {
            var provider = new NativeGroupDataProvider(new ConnectionFactory("MySQL", HalcyonDatabase.CoreConnectionString));
            UUID founder = UUID.Random();
            var request = new GroupRequestID { AgentID = founder, SessionID = UUID.Random() };
            string name = Text("Group " + Guid.NewGuid().ToString("N").Substring(0, 8));

            UUID group = provider.CreateGroup(request, name, Text("Charter"), true, UUID.Zero, 0, true, false, false, founder);
            Assert.That(group, Is.Not.EqualTo(UUID.Zero), "the group was created");

            GroupRecord record = provider.GetGroupRecord(request, group, null);
            Assert.That(record.GroupName, Is.EqualTo(name));
            Assert.That(record.Charter, Is.EqualTo(Text("Charter")));

            UUID role = UUID.Random();
            provider.AddGroupRole(request, group, role, Text("Role"), Text("Role description"), Text("Role title"), 0, true);
            GroupRolesData back = provider.GetGroupRoles(request, group).Single(r => r.RoleID == role);
            Assert.That(back.Name, Is.EqualTo(Text("Role")));
            Assert.That(back.Description, Is.EqualTo(Text("Role description")));
            Assert.That(back.Title, Is.EqualTo(Text("Role title")));

            UUID notice = UUID.Random();
            Assert.That(provider.AddGroupNotice(request, group, notice, Text("From"), Text("Subject"), Text("Message"), new byte[] { 1 }), Is.True);
            GroupNoticeInfo read = provider.GetGroupNotice(request, notice);
            Assert.That(read.noticeData.Subject, Is.EqualTo(Text("Subject")));
            Assert.That(read.noticeData.FromName, Is.EqualTo(Text("From")));
            Assert.That(read.Message, Is.EqualTo(Text("Message")));
            Assert.That(provider.GetGroupNotices(request, group).Single().Subject, Is.EqualTo(Text("Subject")));
        }

        [Test]
        public void AnInventoryFolderAndItemKeepTheirEmojiNamesAndDescriptions()
        {
            var storage = new MySqlInventoryStorage(HalcyonDatabase.CoreConnectionString);
            UUID agent = UUID.Random();
            foreach (InventoryFolderBase folder in InventorySkeleton.Create(agent))
                storage.CreateFolder(folder);
            InventoryFolderBase root = storage.GetAllFolders(agent).Single(f => f.ParentID == UUID.Zero);

            InventoryFolderBase made = InventorySkeleton.NewFolder(agent, root.ID, Text("Folder"), -1);
            storage.CreateFolder(made);
            Assert.That(storage.GetFolderAttributes(made.ID).Name, Is.EqualTo(Text("Folder")));

            InventoryItemBase item = new InventoryItemBase
            {
                ID = UUID.Random(),
                AssetID = UUID.Random(),
                AssetType = (int)AssetType.Notecard,
                InvType = (int)InventoryType.Notecard,
                Folder = made.ID,
                Owner = agent,
                CreatorId = agent.ToString(),
                Name = Text("Item"),
                Description = Text("Item description"),
                BasePermissions = 0x7fffffff,
                CurrentPermissions = 0x7fffffff,
                NextPermissions = 0x7fffffff,
            };
            storage.CreateItem(item);

            InventoryItemBase back = storage.GetItem(item.ID, made.ID);
            Assert.That(back.Name, Is.EqualTo(Text("Item")));
            Assert.That(back.Description, Is.EqualTo(Text("Item description")));
        }

        [Test]
        public void AProfilesAboutTextsKeepTheirEmoji()
        {
            MySQLUserData users = new MySQLUserData();
            users.Initialize(HalcyonDatabase.CoreConnectionString);
            UserProfileData profile = new UserProfileData
            {
                ID = UUID.Random(),
                FirstName = "Emoji",
                PasswordHash = "hash",
                PasswordSalt = "salt",
                HomeRegionX = 1000,
                HomeRegionY = 1000,
                HomeLocation = new Vector3(128f, 128f, 30f),
                HomeLookAt = new Vector3(1f, 0f, 0f),
                Created = 1700000000,
            };
            profile.SurName = "Profile" + profile.ID.ToString().Substring(0, 8);
            users.AddNewUserProfile(profile);

            profile.AboutText = Text("About");
            profile.FirstLifeAboutText = Text("First life");
            Assert.That(users.UpdateUserProfile(profile, UserProfileFields.AboutText | UserProfileFields.FirstLifeAboutText), Is.True);

            UserProfileData back = users.GetUserByUUID(profile.ID);
            Assert.That(back.AboutText, Is.EqualTo(Text("About")));
            Assert.That(back.FirstLifeAboutText, Is.EqualTo(Text("First life")));
        }

        [Test]
        public void TwoBotOutfitsNamedByDifferentEmojiAreTwoOutfitsAndTheirItemNamesKeepTheEmoji()
        {
            // Under utf8mb4_general_ci every four-byte character is one value, so a key made of an outfit name would hold only
            // one of these (V1); utf8mb4_unicode_520_ci tells them apart.
            MySQLUserData users = new MySQLUserData();
            users.Initialize(HalcyonDatabase.CoreConnectionString);
            UUID owner = UUID.Random();
            Func<string, AvatarAppearance> outfit = itemName =>
            {
                var appearance = new AvatarAppearance(owner);
                appearance.SetAttachments(new List<AvatarAttachment>
                {
                    new AvatarAttachment(6, UUID.Random(), UUID.Random()) { Source = AvatarAttachment.SourcePrimAsset, Name = itemName },
                });
                return appearance;
            };

            Assert.That(users.AddOrUpdateBotOutfit(owner, Grin, outfit(Text("Wings")), int.MaxValue), Is.EqualTo(BotOutfitStoreResult.Stored));
            Assert.That(users.AddOrUpdateBotOutfit(owner, "\U0001F60E", outfit("Halo"), int.MaxValue), Is.EqualTo(BotOutfitStoreResult.Stored));

            Assert.That(users.GetBotOutfitsByOwner(owner), Is.EquivalentTo(new[] { Grin, "\U0001F60E" }), "two outfits, not one");
            Assert.That(users.GetBotOutfit(owner, Grin).GetAttachments().Single().Name, Is.EqualTo(Text("Wings")));
            Assert.That(users.GetBotOutfit(owner, "\U0001F60E").GetAttachments().Single().Name, Is.EqualTo("Halo"));
        }

        [Test]
        public void APrimItsTaskItemAndAParcelKeepTheirEmojiInTheRegionDatabase()
        {
            ProviderRegistry.Instance.RegisterInterface<ISerializationEngine>(new SerializationEngine());
            MySQLDataStore store = new MySQLDataStore();
            store.Initialize(HalcyonDatabase.RegionConnectionString);
            Scene scene = SceneHelper.CreateFullScene(9331, 1000, 1000);
            try
            {
                UUID regionId = UUID.Random();
                scene.RegionInfo.RegionID = regionId;

                SceneObjectPart root = SceneUtil.RandomSOP(Text("Prim"), 1);
                root.Description = Text("Prim description");
                root.Text = Text("Hover");
                root.SitName = Text("Sit");
                root.TouchName = Text("Touch");
                SceneObjectGroup group = new SceneObjectGroup(root);
                scene.AddNewSceneObject(group, false);
                TaskInventoryItem item = new TaskInventoryItem
                {
                    ItemID = UUID.Random(),
                    AssetID = UUID.Random(),
                    Name = Text("Task item"),
                    Description = Text("Task item description"),
                    OwnerID = UUID.Random(),
                    CreatorID = UUID.Random(),
                    ParentID = root.UUID,
                    ParentPartID = root.UUID,
                    Type = (int)AssetType.Notecard,
                    InvType = (int)InventoryType.Notecard,
                    BasePermissions = 0x7fffffff,
                    CurrentPermissions = 0x7fffffff,
                };
                root.Inventory.AddInventoryItem(item, false, false);
                store.BulkStoreObjects(new[] { group });
                store.BulkStoreObjectInventories(new[] { root.Inventory.CollectInventoryForBackup() }, new[] { root.Inventory.GetDeletedItemList() });

                SceneObjectGroup back = store.LoadObjects(regionId).Single(g => g.UUID == group.UUID);
                Assert.That(back.RootPart.Name, Is.EqualTo(Text("Prim")));
                Assert.That(back.RootPart.Description, Is.EqualTo(Text("Prim description")));
                Assert.That(back.RootPart.Text, Is.EqualTo(Text("Hover")));
                Assert.That(back.RootPart.SitName, Is.EqualTo(Text("Sit")));
                Assert.That(back.RootPart.TouchName, Is.EqualTo(Text("Touch")));
                TaskInventoryItem backItem = back.RootPart.Inventory.GetInventoryItem(item.ItemID);
                Assert.That(backItem.Name, Is.EqualTo(Text("Task item")));
                Assert.That(backItem.Description, Is.EqualTo(Text("Task item description")));

                LandObject parcel = new LandObject(UUID.Random(), false, scene);
                parcel.landData.GlobalID = UUID.Random();
                parcel.landData.LocalID = 1;
                parcel.landData.Name = Text("Parcel");
                parcel.landData.Description = Text("Parcel description");
                parcel.landData.Area = 65536;
                parcel.landData.Bitmap = new byte[512];
                store.StoreLandObject(parcel);
                LandData land = store.LoadLandObjects(regionId).Single(l => l.GlobalID == parcel.landData.GlobalID);
                Assert.That(land.Name, Is.EqualTo(Text("Parcel")));
                Assert.That(land.Description, Is.EqualTo(Text("Parcel description")));
                store.RemoveLandObject(parcel.landData.GlobalID);
            }
            finally
            {
                SceneHelper.TearDownScene(scene);
                store.Dispose();
            }
        }

        [Test]
        public void AnEstateNameAndATelehubNameKeepTheirEmoji()
        {
            MySQLEstateStore store = new MySQLEstateStore();
            store.Initialize(HalcyonDatabase.CoreConnectionString);
            UUID regionId = UUID.Random();

            EstateSettings estate = store.LoadEstateSettings(regionId, "Emoji estate", UUID.Random(), true);
            estate.EstateName = Text("Estate");
            store.StoreEstateSettings(estate, (uint)EstateSettings.EstateSaveOptions.EstateSaveSettingsOnly);
            Assert.That(store.LoadEstateSettings(regionId).EstateName, Is.EqualTo(Text("Estate")));

            store.AddTelehub(new Telehub { RegionID = regionId, ObjectUUID = UUID.Random(), Name = Text("Telehub"), TelehubLoc = new Vector3(1, 2, 3), TelehubRot = Quaternion.Identity });
            Assert.That(store.FindTelehub(regionId).Name, Is.EqualTo(Text("Telehub")));
            store.RemoveTelehub(regionId);
        }

        [Test]
        public void AnOfflineRowWithAnEmojiIsWrittenAndReadByBothTheSimpleDbAndARawConnection()
        {
            // The toolkit's offline page writes the same columns as whatever serves the offline URL; either may write and either read.
            string simpleId = Guid.NewGuid().ToString();
            string rawId = Guid.NewGuid().ToString();
            string insert = "INSERT INTO offlines (fromAgentId, fromAgentName, toAgentId, dialogVal, fromGroupVal, offlineMessage, messageId, xPos, yPos, zPos, binaryBucket, parentEstateId, regionId, messageTimestamp, offlineVal) " +
                "VALUES (?id, ?name, '22222222-2222-2222-2222-222222222222', 0, 'false', ?message, ?id, '1', '2', '3', '', 1, '44444444-4444-4444-4444-444444444444', 1700000000, 1)";

            using (ISimpleDB db = new ConnectionFactory("MySQL", HalcyonDatabase.CoreConnectionString).GetConnection())
            {
                db.QueryNoResults(insert, new Dictionary<string, object> { { "?id", simpleId }, { "?name", Text("Sender") }, { "?message", Text("Hello") } });
            }

            using (MySqlConnection raw = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                raw.Open();
                using (MySqlCommand command = new MySqlCommand(insert.Replace("?", "@"), raw))
                {
                    command.Parameters.AddWithValue("@id", rawId);
                    command.Parameters.AddWithValue("@name", Text("Sender"));
                    command.Parameters.AddWithValue("@message", Text("Hello"));
                    command.ExecuteNonQuery();
                }

                foreach (string id in new[] { simpleId, rawId })
                {
                    using (MySqlCommand select = new MySqlCommand("SELECT CONCAT(fromAgentName, '|', offlineMessage) FROM offlines WHERE fromAgentId = @id", raw))
                    {
                        select.Parameters.AddWithValue("@id", id);
                        Assert.That(select.ExecuteScalar(), Is.EqualTo(Text("Sender") + "|" + Text("Hello")), "read by a raw connection, row written by " + (id == simpleId ? "ISimpleDB" : "a raw connection"));
                    }
                }
            }

            using (ISimpleDB db = new ConnectionFactory("MySQL", HalcyonDatabase.CoreConnectionString).GetConnection())
            {
                foreach (string id in new[] { simpleId, rawId })
                {
                    Dictionary<string, string> row = db.QueryWithResults("SELECT fromAgentName, offlineMessage FROM offlines WHERE fromAgentId = ?id", new Dictionary<string, object> { { "?id", id } }).Single();
                    Assert.That(row["fromAgentName"], Is.EqualTo(Text("Sender")), "read through ISimpleDB");
                    Assert.That(row["offlineMessage"], Is.EqualTo(Text("Hello")));
                }
                db.QueryNoResults("DELETE FROM offlines WHERE toAgentId = '22222222-2222-2222-2222-222222222222' AND fromAgentId IN (?a, ?b)",
                    new Dictionary<string, object> { { "?a", simpleId }, { "?b", rawId } });
            }
        }
    }
}
