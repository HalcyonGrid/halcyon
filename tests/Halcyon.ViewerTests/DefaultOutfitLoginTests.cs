using System;
using System.Collections;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// A new account made by the user server's console (<c>create user</c>, what <c>ensure user</c> of the Compose test account and the admin API's create route share) is dressed
    /// in the default outfit (handoff brief 49): what a viewer is handed at its first login says so. What this cannot check is the bake: a viewer turning the six wearables into textures
    /// and the avatar looking right is seen by eye in a real viewer.
    /// </summary>
    [TestFixture]
    public class DefaultOutfitLoginTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        private static async Task<ViewerAccount> DressedAccount()
        {
            ViewerAccount account = await World.CreateAccount();
            // The console makes the folders and then dresses the account; CreateAccount returns when the folders are there.
            await LoginTests.WaitFor(() => AppearanceRows(account) == 1, "the new account's appearance to be stored");
            return account;
        }

        private static int AppearanceRows(ViewerAccount account)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("SELECT COUNT(*) FROM avatarappearance WHERE owner = @a", connection))
                {
                    command.Parameters.AddWithValue("@a", account.Id.ToString());
                    return Convert.ToInt32(command.ExecuteScalar());
                }
            }
        }

        [Test]
        public async Task ANewAccountsFirstLoginHasTheCofVersionTheOutfitsFolderAndASkeletonWithTheCurrentOutfitFolder()
        {
            ViewerAccount account = await DressedAccount();

            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                Assert.That((string)viewer.LoginResponse["cof_version"], Is.EqualTo("1"), "the appearance's serial, which a viewer takes as the version of what is worn");

                Hashtable[] folders = ((ArrayList)viewer.LoginResponse["inventory-skeleton"]).Cast<Hashtable>().ToArray();
                Hashtable myOutfits = folders.Single(f => (int)f["type_default"] == 48);
                Hashtable outfit = folders.Single(f => (string)f["parent_id"] == (string)myOutfits["folder_id"]);
                Assert.That((string)outfit["name"], Is.EqualTo("Default"));
                Assert.That((int)outfit["type_default"], Is.EqualTo(47), "an outfit folder");
            }
        }

        [Test]
        public async Task TheCurrentOutfitFolderAFreshAccountFetchesHoldsOneLinkToEachWornWearableAndTheBodyPartsAreInTheInventory()
        {
            ViewerAccount account = await DressedAccount();

            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                Hashtable[] folders = ((ArrayList)viewer.LoginResponse["inventory-skeleton"]).Cast<Hashtable>().ToArray();
                OSDMap cof = await Fetch(viewer, account, (string)folders.Single(f => (int)f["type_default"] == 46)["folder_id"]);
                OSDMap bodyParts = await Fetch(viewer, account, (string)folders.Single(f => (int)f["type_default"] == 13)["folder_id"]);
                OSDMap clothing = await Fetch(viewer, account, (string)folders.Single(f => (int)f["type_default"] == 5)["folder_id"]);

                // FetchInventoryDescendents2 also answers the item each link points at, so the Current Outfit folder's answer holds the six worn wearables.
                OSDMap[] fromCof = ((OSDArray)cof["items"]).Cast<OSDMap>().ToArray();
                OSDMap[] worn = ((OSDArray)bodyParts["items"]).Cast<OSDMap>().Concat(((OSDArray)clothing["items"]).Cast<OSDMap>()).ToArray();
                Assert.That(worn, Has.Length.EqualTo(6));
                Assert.That(fromCof.Select(i => i["item_id"].AsUUID()), Is.SupersetOf(worn.Select(w => w["item_id"].AsUUID())), "each link names an item the account owns");
                Assert.That(worn.Select(w => w["flags"].AsInteger() & 0xFF), Is.EquivalentTo(new[] { 0, 1, 2, 3, 4, 5 }), "the wearable type is in each item's flags");

                // The links themselves, as stored: type 24, the linked item's id as the asset, the wearable type kept in the flags.
                using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
                {
                    connection.Open();
                    using (MySqlCommand command = new MySqlCommand("SELECT assetType, assetID, flags FROM inventoryitems WHERE parentFolderID = @f", connection))
                    {
                        command.Parameters.AddWithValue("@f", (string)folders.Single(f => (int)f["type_default"] == 46)["folder_id"]);
                        using (MySqlDataReader reader = command.ExecuteReader())
                        {
                            System.Collections.Generic.List<(int Type, string Asset, int Flags)> rows = new System.Collections.Generic.List<(int, string, int)>();
                            while (reader.Read())
                                rows.Add((Convert.ToInt32(reader.GetValue(0)), reader.GetValue(1).ToString(), Convert.ToInt32(reader.GetValue(2))));
                            Assert.That(rows, Has.Count.EqualTo(6));
                            Assert.That(rows.Select(r => r.Type), Is.All.EqualTo((int)AssetType.Link));
                            Assert.That(rows.Select(r => new UUID(r.Asset)), Is.EquivalentTo(worn.Select(w => w["item_id"].AsUUID())));
                            Assert.That(rows.Select(r => r.Flags & 0xFF), Is.EquivalentTo(new[] { 0, 1, 2, 3, 4, 5 }));
                        }
                    }
                }
            }
        }

        [Test]
        public async Task TheStoredAppearanceNamesTheSameItemsTheInventoryHolds()
        {
            ViewerAccount account = await DressedAccount();

            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                string[] columns = { "body", "skin", "hair", "eyes", "shirt", "pants" };
                using (MySqlCommand command = new MySqlCommand("SELECT serial, " + string.Join(", ", columns.Select(c => c + "_item, " + c + "_asset")) + " FROM avatarappearance WHERE owner = @a", connection))
                {
                    command.Parameters.AddWithValue("@a", account.Id.ToString());
                    using (MySqlDataReader reader = command.ExecuteReader())
                    {
                        Assert.That(reader.Read(), Is.True);
                        Assert.That(reader.GetInt32("serial"), Is.EqualTo(1));
                        foreach (string column in columns)
                        {
                            string item = reader.GetValue(reader.GetOrdinal(column + "_item")).ToString();
                            string asset = reader.GetValue(reader.GetOrdinal(column + "_asset")).ToString();
                            Assert.That(item, Is.Not.EqualTo(UUID.Zero.ToString()), column);
                            Assert.That(asset, Is.Not.EqualTo(UUID.Zero.ToString()), column);
                            using (MySqlConnection other = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
                            {
                                other.Open();
                                using (MySqlCommand find = new MySqlCommand("SELECT assetID, avatarID FROM inventoryitems WHERE inventoryID = @i", other))
                                {
                                    find.Parameters.AddWithValue("@i", item);
                                    using (MySqlDataReader row = find.ExecuteReader())
                                    {
                                        Assert.That(row.Read(), Is.True, column + " names an item that is not in the inventory");
                                        Assert.That(row.GetValue(0).ToString(), Is.EqualTo(asset), column);
                                        Assert.That(row.GetValue(1).ToString(), Is.EqualTo(account.Id.ToString()), column);
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }

        private static async Task<OSDMap> Fetch(ViewerSession viewer, ViewerAccount account, string folderId)
        {
            OSDMap folder = new OSDMap
            {
                ["folder_id"] = OSD.FromUUID(new UUID(folderId)),
                ["owner_id"] = OSD.FromUUID(account.Id),
                ["fetch_folders"] = OSD.FromBoolean(true),
                ["fetch_items"] = OSD.FromBoolean(true),
                ["sort_order"] = OSD.FromInteger(0),
            };
            LlsdResponse response = await viewer.PostCapability("FetchInventoryDescendents2", new OSDMap { ["folders"] = new OSDArray { folder } });
            Assert.That(response.Status, Is.EqualTo(HttpStatusCode.OK), response.Raw);
            return (OSDMap)((OSDArray)((OSDMap)response.Body)["folders"])[0];
        }
    }
}
