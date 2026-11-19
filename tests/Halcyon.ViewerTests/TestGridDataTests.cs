using System;
using System.Collections;
using System.Collections.Generic;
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
    /// What the test grid comes with besides its accounts (handoff brief 59), seen from two viewers: the command a start-up file runs
    /// (<c>ensure test-data</c>, typed into the user server's console as the file's line would be) makes the two accounts friends with
    /// every right, puts both in the group "Halcyon Testers" with its extra role, and fills each inventory's "Test Kit"; a viewer reads all of it
    /// through the real services. A second run changes nothing.
    /// </summary>
    [TestFixture]
    public class TestGridDataTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        private static long Scalar(string sql, params (string Name, object Value)[] parameters)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                {
                    foreach ((string name, object value) in parameters)
                        command.Parameters.AddWithValue(name, value);
                    return Convert.ToInt64(command.ExecuteScalar());
                }
            }
        }

        /// <summary>The two test accounts as the start-up command file makes them (<c>ensure user</c> with the fixed ids): the command serves no others.</summary>
        private static async Task<(ViewerAccount Test, ViewerAccount Friend)> FixedAccounts()
        {
            ViewerAccount test = new ViewerAccount("Test", "User", "viewer-test-password", Halcyon.Data.TestGridData.TestUserId);
            ViewerAccount friend = new ViewerAccount("Test", "Friend", "viewer-test-password", Halcyon.Data.TestGridData.TestFriendId);
            foreach (ViewerAccount account in new[] { test, friend })
            {
                World.UserServer.WriteLine("ensure user " + account.First + " " + account.Last + " " + account.Password + " 1000 1000 " + account.First.ToLowerInvariant() + "@example.com " + account.Id);
                ViewerAccount waiting = account;
                await LoginTests.WaitFor(() => Scalar("SELECT COUNT(*) FROM users WHERE UUID = @a", ("@a", waiting.Id.ToString())) == 1
                    && Scalar("SELECT COUNT(*) FROM inventoryfolders WHERE agentID = @a", ("@a", waiting.Id.ToString())) >= Halcyon.Data.InventorySkeleton.Create(UUID.Zero).Count,
                    "the account " + account.First + " " + account.Last, 60);
            }
            return (test, friend);
        }

        private static async Task<(ViewerAccount Test, ViewerAccount Friend)> MadeAccounts()
        {
            var (test, friend) = await FixedAccounts();
            World.UserServer.WriteLine("ensure test-data " + test.First + " " + test.Last + " " + friend.First + " " + friend.Last);
            // 11 items of the kind, 3 nested notes and 200 small ones, in each account.
            foreach (ViewerAccount account in new[] { test, friend })
            {
                ViewerAccount waiting = account;
                await LoginTests.WaitFor(() => Scalar("SELECT COUNT(*) FROM inventoryitems WHERE avatarID = @a AND inventoryName LIKE 'Small item%'", ("@a", waiting.Id.ToString())) == 200,
                    "the Test Kit of " + account.First + " " + account.Last, 60);
            }
            return (test, friend);
        }

        private static Hashtable[] Skeleton(ViewerSession viewer)
        {
            return ((ArrayList)viewer.LoginResponse["inventory-skeleton"]).Cast<Hashtable>().ToArray();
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

        [Test]
        public async Task TheTwoAccountsAreFriendsWithEveryRightAndInOneGroupWithItsExtraRole()
        {
            var (test, friend) = await MadeAccounts();
            // The group list is pushed to a viewer at login, so the handlers are in place before it.
            Dictionary<UUID, Group> ofTest = null, ofFriend = null;
            Dictionary<UUID, GroupRole> roles = null;
            await using ViewerSession testViewer = await ViewerSession.LogIn(World, test, prepare: c =>
            {
                c.Groups.CurrentGroups += (s, e) => ofTest = new Dictionary<UUID, Group>(e.Groups);
                c.Groups.GroupRoleDataReply += (s, e) => roles = new Dictionary<UUID, GroupRole>(e.Roles);
            });
            await using ViewerSession friendViewer = await ViewerSession.LogIn(World, friend, prepare: c => c.Groups.CurrentGroups += (s, e) => ofFriend = new Dictionary<UUID, Group>(e.Groups));

            // The login response's buddy list: the friend, with every right each way.
            ArrayList buddies = (ArrayList)testViewer.LoginResponse["buddy-list"];
            Hashtable buddy = buddies.Cast<Hashtable>().Single();
            Assert.That(buddy["buddy_id"].ToString(), Is.EqualTo(friend.Id.ToString()));
            Assert.That(Convert.ToInt32(buddy["buddy_rights_given"]), Is.EqualTo(7), "see online, see on the map, modify objects");
            Assert.That(Convert.ToInt32(buddy["buddy_rights_has"]), Is.EqualTo(7));
            Hashtable reverse = ((ArrayList)friendViewer.LoginResponse["buddy-list"]).Cast<Hashtable>().Single();
            Assert.That(reverse["buddy_id"].ToString(), Is.EqualTo(test.Id.ToString()));

            // The group, in both viewers' lists, founded by the first account.
            await GroupTestKit.Eventually(() => ofTest, "Test User's groups", done: g => g != null && g.Count > 0);
            await GroupTestKit.Eventually(() => ofFriend, "Test Friend's groups", done: g => g != null && g.Count > 0);
            Group group = ofTest.Values.Single();
            Assert.That(group.Name, Is.EqualTo("Halcyon Testers"));
            Assert.That(ofFriend.Keys.Single(), Is.EqualTo(group.ID));

            // Its roles: Everyone, Owners and the extra one, which holds a power that Everyone does not.
            testViewer.Client.Groups.RequestGroupRoles(group.ID);
            await GroupTestKit.Eventually(() => roles, "the group's roles");
            Assert.That(roles.Values.Select(r => r.Name), Is.EquivalentTo(new[] { "Everyone", "Owners", "Tester" }));
            GroupRole tester = roles.Values.Single(r => r.Name == "Tester");
            GroupRole everyone = roles.Values.Single(r => r.Name == "Everyone");
            Assert.That((tester.Powers & GroupPowers.Invite) != 0 && (everyone.Powers & GroupPowers.Invite) == 0, Is.True, "the extra role has a power Everyone lacks");
        }

        [Test]
        public async Task TheConsoleCommandRefusesAResidentCalledTestFriendAndMakesNothing()
        {
            // Two accounts with the names a start-up file would name but not the test accounts' ids (what a real grid's residents have).
            await FixedAccounts();
            string suffix = Guid.NewGuid().ToString("N").Substring(0, 6);
            ViewerAccount resident = await World.CreateAccount("Test" + suffix, "User");
            ViewerAccount other = await World.CreateAccount("Test" + suffix, "Friend");

            World.UserServer.WriteLine("ensure test-data " + resident.First + " " + resident.Last + " " + other.First + " " + other.Last);
            await LoginTests.WaitFor(() => World.Logs().Contains("[TEST DATA]: Refused"), "the console's refusal", 60);

            Assert.That(Scalar("SELECT COUNT(*) FROM inventoryfolders WHERE agentID = @a AND folderName = 'Test Kit'", ("@a", resident.Id.ToString())), Is.EqualTo(0));
            Assert.That(Scalar("SELECT COUNT(*) FROM inventoryfolders WHERE agentID = @a AND folderName = 'Test Kit'", ("@a", other.Id.ToString())), Is.EqualTo(0));
            Assert.That(Scalar("SELECT COUNT(*) FROM osgroup WHERE FounderID = @a", ("@a", resident.Id.ToString())), Is.EqualTo(0));
            Assert.That(Scalar("SELECT COUNT(*) FROM userfriends WHERE ownerID = @a", ("@a", resident.Id.ToString())), Is.EqualTo(0));
        }

        [Test]
        public async Task EachAccountsTestKitArrivesByEveryPathAndASecondRunAddsNothing()
        {
            var (test, friend) = await MadeAccounts();
            World.UserServer.WriteLine("ensure test-data " + test.First + " " + test.Last + " " + friend.First + " " + friend.Last);
            await Task.Delay(1500);
            Assert.That(Scalar("SELECT COUNT(*) FROM inventoryitems WHERE avatarID = @a AND inventoryName LIKE 'Small item%'", ("@a", test.Id.ToString())), Is.EqualTo(200), "after a second run");
            Assert.That(Scalar("SELECT COUNT(*) FROM osgroup WHERE Name = 'Halcyon Testers' AND FounderID = @a", ("@a", test.Id.ToString())), Is.EqualTo(1));

            foreach (ViewerAccount account in new[] { test, friend })
            {
                await using ViewerSession viewer = await ViewerSession.LogIn(World, account);
                Hashtable[] folders = Skeleton(viewer);
                Hashtable kit = folders.Single(f => (string)f["name"] == "Test Kit");
                Hashtable big = folders.Single(f => (string)f["name"] == "200 small items");
                Assert.That(folders.Count(f => (string)f["name"] == "Test Kit"), Is.EqualTo(1));
                Assert.That((string)big["parent_id"], Is.EqualTo((string)kit["folder_id"]));
                Hashtable level1 = folders.Single(f => (string)f["name"] == "Level 1");
                Hashtable level2 = folders.Single(f => (string)f["name"] == "Level 2");
                Hashtable level3 = folders.Single(f => (string)f["name"] == "Level 3");
                Assert.That((string)level2["parent_id"], Is.EqualTo((string)level1["folder_id"]));
                Assert.That((string)level3["parent_id"], Is.EqualTo((string)level2["folder_id"]));

                OSDMap kitAnswer = await Fetch(viewer, account, (string)kit["folder_id"]);
                Assert.That(((OSDArray)kitAnswer["items"]).Count, Is.EqualTo(11));
                Assert.That(((OSDArray)kitAnswer["categories"]).Count, Is.EqualTo(2), "Level 1 and the big folder");

                OSDMap bigAnswer = await Fetch(viewer, account, (string)big["folder_id"]);
                Assert.That(((OSDArray)bigAnswer["items"]).Count, Is.EqualTo(200));
                Assert.That(bigAnswer["descendents"].AsInteger(), Is.EqualTo(200));

                foreach (Hashtable level in new[] { level1, level2, level3 })
                    Assert.That(((OSDArray)(await Fetch(viewer, account, (string)level["folder_id"]))["items"]).Count, Is.GreaterThanOrEqualTo(1), (string)level["name"]);

                // The three permission cases arrive with their masks.
                Dictionary<string, OSDMap> byName = ((OSDArray)kitAnswer["items"]).Cast<OSDMap>().ToDictionary(i => i["name"].AsString());
                int Mask(string name) => ((OSDMap)byName[name]["permissions"])["owner_mask"].AsInteger();
                Assert.That(Mask("No-copy texture") & (int)PermissionMask.Copy, Is.EqualTo(0));
                Assert.That(Mask("No-modify texture") & (int)PermissionMask.Modify, Is.EqualTo(0));
                Assert.That(Mask("No-transfer texture") & (int)PermissionMask.Transfer, Is.EqualTo(0));
                Assert.That(Mask("Test texture") & (int)PermissionMask.All, Is.EqualTo((int)PermissionMask.All));
            }
        }
    }
}
