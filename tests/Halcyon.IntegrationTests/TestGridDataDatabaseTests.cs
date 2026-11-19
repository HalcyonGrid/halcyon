using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Reflection;
using Halcyon.Data;
using Halcyon.Data.Inventory.MySQL;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Communications.Cache;
using Halcyon.Security;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The test grid's data (handoff brief 59): the friendship, the group and the Test Kit of two accounts made through the real user data layer, against the real
    /// inventory store and the real group tables. Each part runs twice, because a restart runs the start-up command again and must change nothing, and a resident's own
    /// items are never touched.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class TestGridDataDatabaseTests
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
        private LibraryRootFolder m_library;

        [OneTimeSetUp]
        public void Open()
        {
            m_data = new MySQLUserData();
            m_data.Initialize(HalcyonDatabase.CoreConnectionString);
            m_store = new MySqlInventoryStorage(HalcyonDatabase.CoreConnectionString);
            ProviderRegistry.Instance.RegisterInterface<InventoryProviders>(new InventoryProviders(m_store));
            m_users = new TestUsers(m_data);
            m_library = new LibraryRootFolder(Path.Combine(HalcyonDatabase.RepositoryRoot, "bin", "inventory", "Libraries.xml"), "Library");
        }

        private UUID Make()
        {
            UUID id = m_users.AddUser("Kit", "T" + Guid.NewGuid().ToString("N").Substring(0, 10), "a long enough password", "k@example.org", 1000, 1000);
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

        private static int Count(string sql, params (string Name, object Value)[] parameters) => int.Parse(Rows(sql, parameters).Single()["n"]);

        // ---- friends ----

        [Test]
        public void TwoAccountsBecomeFriendsWithEveryRightAndASecondRunChangesNothing()
        {
            UUID a = Make(), b = Make();

            Assert.That(TestGridData.EnsureFriends(m_users, a, b), Is.True);
            Assert.That(TestGridData.EnsureFriends(m_users, a, b), Is.False, "a second run");
            Assert.That(TestGridData.EnsureFriends(m_users, b, a), Is.False, "the other way round");

            uint full = (uint)(FriendRights.CanSeeOnline | FriendRights.CanSeeOnMap | FriendRights.CanModifyObjects);
            FriendListItem ofA = m_users.GetUserFriendList(a).Single();
            FriendListItem ofB = m_users.GetUserFriendList(b).Single();
            Assert.That(ofA.Friend, Is.EqualTo(b));
            Assert.That(ofB.Friend, Is.EqualTo(a));
            Assert.That(ofA.FriendListOwnerPerms, Is.EqualTo(full));
            Assert.That(ofA.FriendPerms, Is.EqualTo(full));
            Assert.That(ofB.FriendListOwnerPerms, Is.EqualTo(full));
            Assert.That(ofB.FriendPerms, Is.EqualTo(full));
        }

        // ---- the group ----

        [Test]
        public void TheGroupIsFoundedByTheFirstAccountHasAnExtraRoleWithAPowerAndASecondRunWritesNothing()
        {
            UUID founder = Make(), member = Make();

            int first = TestGridData.EnsureGroup(HalcyonDatabase.CoreConnectionString, founder, member);
            int second = TestGridData.EnsureGroup(HalcyonDatabase.CoreConnectionString, founder, member);
            Assert.That(first, Is.EqualTo(1 + 3 + 2 + 4), "the group, its three roles, two memberships, four role memberships");
            Assert.That(second, Is.EqualTo(0));

            UUID group = TestGridData.GroupId(founder);
            Dictionary<string, string> row = Rows("SELECT * FROM osgroup WHERE GroupID = @g", ("@g", group.ToString())).Single();
            Assert.That(row["Name"], Is.EqualTo("Halcyon Testers"));
            Assert.That(row["FounderID"], Is.EqualTo(founder.ToString()));
            Assert.That(row["OwnerRoleID"], Is.EqualTo(TestGridData.OwnerRoleId(founder).ToString()));

            Dictionary<string, string> extra = Rows("SELECT * FROM osrole WHERE GroupID = @g AND Name = 'Tester'", ("@g", group.ToString())).Single();
            ulong powers = ulong.Parse(extra["Powers"]);
            Assert.That(powers & (ulong)GroupPowers.Invite, Is.Not.EqualTo(0UL), "the extra role has a power");
            Assert.That(powers, Is.Not.EqualTo(ulong.MaxValue), "and is not the Owners role");

            Assert.That(Count("SELECT COUNT(*) AS n FROM osgroupmembership WHERE GroupID = @g", ("@g", group.ToString())), Is.EqualTo(2));
            Assert.That(Count("SELECT COUNT(*) AS n FROM osgrouprolemembership WHERE GroupID = @g AND RoleID = @r AND AgentID = @a",
                ("@g", group.ToString()), ("@r", TestGridData.OwnerRoleId(founder).ToString()), ("@a", founder.ToString())), Is.EqualTo(1), "the founder is an owner");
            Assert.That(Count("SELECT COUNT(*) AS n FROM osgrouprolemembership WHERE GroupID = @g AND RoleID = @r AND AgentID = @a",
                ("@g", group.ToString()), ("@r", TestGridData.ExtraRoleId(founder).ToString()), ("@a", member.ToString())), Is.EqualTo(1), "the other account holds the extra role");
        }

        // ---- the kit ----

        private Dictionary<string, InventoryFolderBase> KitFolders(UUID account)
        {
            List<InventoryFolderBase> all = m_store.GetAllFolders(account);
            InventoryFolderBase kit = all.Single(f => f.Name == TestGridData.KitFolderName);
            return all.Where(f => f.ParentID == kit.ID || f.ID == kit.ID || all.Any(p => p.ID == f.ParentID && p.ParentID == kit.ID) || all.Any(p => p.ID == f.ParentID && all.Any(q => q.ID == p.ParentID && q.ParentID == kit.ID)))
                .ToDictionary(f => f.Name);
        }

        [Test]
        public void TheKitHoldsEveryKindThatTheLibraryHasAnAssetForAndIsMadeOnce()
        {
            UUID account = Make();
            int itemsBefore = Count("SELECT COUNT(*) AS n FROM inventoryitems WHERE avatarID = @a", ("@a", account.ToString()));

            TestGridData.KitResult first = TestGridData.EnsureKit(m_store, m_library, account);
            Assert.That(first.NoInventory, Is.False);
            Assert.That(first.Missing, Is.Empty, "the library has an asset for every kind the kit holds");
            Assert.That(first.FoldersMade, Is.EqualTo(5), "the kit, three nested folders and the big folder");
            Assert.That(first.ItemsMade, Is.EqualTo(11 + 3 + 200));

            Dictionary<string, InventoryFolderBase> folders = KitFolders(account);
            List<InventoryItemBase> kit = m_store.GetItemsInFolders(new[] { folders["Test Kit"].ID });
            Assert.That(kit.Select(i => i.Name), Is.EquivalentTo(new[]
            {
                "Test notecard", "Test script", "Test gesture", "Test animation", "Test texture", "Test sound", "Test shirt", "Test shape",
                "No-copy texture", "No-modify texture", "No-transfer texture",
            }));
            Assert.That(kit.Select(i => (AssetType)i.AssetType), Is.SupersetOf(new[]
            {
                AssetType.Notecard, AssetType.LSLText, AssetType.Gesture, AssetType.Animation, AssetType.Texture, AssetType.Sound, AssetType.Clothing, AssetType.Bodypart,
            }));

            InventoryItemBase noCopy = kit.Single(i => i.Name == "No-copy texture");
            InventoryItemBase noModify = kit.Single(i => i.Name == "No-modify texture");
            InventoryItemBase noTransfer = kit.Single(i => i.Name == "No-transfer texture");
            Assert.That(noCopy.CurrentPermissions & (uint)PermissionMask.Copy, Is.EqualTo(0u));
            Assert.That(noCopy.CurrentPermissions & (uint)PermissionMask.Modify, Is.Not.EqualTo(0u));
            Assert.That(noModify.CurrentPermissions & (uint)PermissionMask.Modify, Is.EqualTo(0u));
            Assert.That(noModify.CurrentPermissions & (uint)PermissionMask.Copy, Is.Not.EqualTo(0u));
            Assert.That(noTransfer.CurrentPermissions & (uint)PermissionMask.Transfer, Is.EqualTo(0u));
            Assert.That(noTransfer.NextPermissions & (uint)PermissionMask.Transfer, Is.EqualTo(0u));
            Assert.That(noTransfer.CurrentPermissions & (uint)PermissionMask.Copy, Is.Not.EqualTo(0u));

            InventoryFolderBase level1 = folders["Level 1"], level2 = folders["Level 2"], level3 = folders["Level 3"];
            Assert.That(level2.ParentID, Is.EqualTo(level1.ID));
            Assert.That(level3.ParentID, Is.EqualTo(level2.ID));
            foreach (InventoryFolderBase level in new[] { level1, level2, level3 })
                Assert.That(m_store.GetItemsInFolders(new[] { level.ID }), Has.Count.EqualTo(1), level.Name);

            Assert.That(m_store.GetItemsInFolders(new[] { folders[TestGridData.BigFolderName].ID }), Has.Count.EqualTo(200));
            Assert.That(Count("SELECT COUNT(*) AS n FROM inventoryitems WHERE avatarID = @a", ("@a", account.ToString())), Is.EqualTo(itemsBefore + 214));

            // The assets are the library's (or the sound's): nothing the asset store would not have.
            HashSet<UUID> known = new HashSet<UUID>(m_library.RequestSelfAndDescendentFolders().Values.SelectMany(f => f.Items).Select(i => i.AssetID)) { TestGridData.SoundAsset };
            foreach (InventoryItemBase item in kit)
                Assert.That(known, Does.Contain(item.AssetID), item.Name);
        }

        [Test]
        public void ASecondRunChangesNothingAndNeverTouchesAResidentsItems()
        {
            UUID account = Make();
            TestGridData.EnsureKit(m_store, m_library, account);
            Dictionary<string, InventoryFolderBase> folders = KitFolders(account);

            // The resident renames a kit item, adds one of their own to the kit, and leaves one of their own at the root.
            InventoryItemBase renamed = m_store.GetItemsInFolders(new[] { folders["Test Kit"].ID }).Single(i => i.Name == "Test notecard");
            renamed.Name = "My notecard now";
            renamed.Description = "edited by the resident";
            m_store.SaveItem(renamed);
            InventoryItemBase own = new InventoryItemBase
            {
                ID = UUID.Random(), Owner = account, CreatorId = account.ToString(), AssetID = UUID.Random(), AssetType = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard,
                Name = "Mine", Folder = folders["Test Kit"].ID, CreationDate = 1, BasePermissions = 0x7FFFFFFF, CurrentPermissions = 0x7FFFFFFF, NextPermissions = 0x7FFFFFFF,
            };
            m_store.CreateItem(own);
            int rowsBefore = Count("SELECT COUNT(*) AS n FROM inventoryitems WHERE avatarID = @a", ("@a", account.ToString()));
            int foldersBefore = m_store.GetAllFolders(account).Count;
            int versionBefore = m_store.GetAllFolders(account).Single(f => f.Name == TestGridData.KitFolderName).Version;

            TestGridData.KitResult again = TestGridData.EnsureKit(m_store, m_library, account);

            Assert.That(again.FoldersMade, Is.EqualTo(0));
            Assert.That(again.ItemsMade, Is.EqualTo(0));
            Assert.That(again.ItemsAlreadyThere, Is.EqualTo(214), "the renamed item still has its id");
            Assert.That(Count("SELECT COUNT(*) AS n FROM inventoryitems WHERE avatarID = @a", ("@a", account.ToString())), Is.EqualTo(rowsBefore));
            Assert.That(m_store.GetAllFolders(account).Count, Is.EqualTo(foldersBefore));
            Assert.That(m_store.GetAllFolders(account).Single(f => f.Name == TestGridData.KitFolderName).Version, Is.EqualTo(versionBefore), "no write at all");
            InventoryItemBase kept = m_store.GetItem(renamed.ID, UUID.Zero);
            Assert.That(kept.Name, Is.EqualTo("My notecard now"));
            Assert.That(kept.Description, Is.EqualTo("edited by the resident"));
            Assert.That(m_store.GetItem(own.ID, UUID.Zero).Name, Is.EqualTo("Mine"));
        }

        [Test]
        public void AKitItemTheResidentMovedOutOfTheKitIsNotPulledBackOrChanged()
        {
            UUID account = Make();
            TestGridData.EnsureKit(m_store, m_library, account);
            Dictionary<string, InventoryFolderBase> folders = KitFolders(account);
            InventoryFolderBase trash = m_store.GetAllFolders(account).Single(f => f.Type == (short)FolderType.Trash);
            InventoryFolderBase root = m_store.GetAllFolders(account).Single(f => f.ParentID == UUID.Zero);

            List<InventoryItemBase> kit = m_store.GetItemsInFolders(new[] { folders["Test Kit"].ID });
            InventoryItemBase trashed = kit.Single(i => i.Name == "Test script");
            InventoryItemBase elsewhere = kit.Single(i => i.Name == "Test sound");
            m_store.MoveItem(trashed, trash);
            elsewhere.Name = "Kept at the top";
            elsewhere.Description = "renamed after moving it out";
            elsewhere.CurrentPermissions = (uint)PermissionMask.Copy;
            m_store.MoveItem(elsewhere, root);
            m_store.SaveItem(elsewhere);

            int rowsBefore = Count("SELECT COUNT(*) AS n FROM inventoryitems WHERE avatarID = @a", ("@a", account.ToString()));
            int kitVersion = m_store.GetAllFolders(account).Single(f => f.Name == TestGridData.KitFolderName).Version;

            TestGridData.KitResult again = TestGridData.EnsureKit(m_store, m_library, account);

            Assert.That(again.ItemsMade, Is.EqualTo(0), "an item that exists anywhere in the account is not made again");
            Assert.That(again.ItemsAlreadyThere, Is.EqualTo(214));
            Assert.That(Count("SELECT COUNT(*) AS n FROM inventoryitems WHERE avatarID = @a", ("@a", account.ToString())), Is.EqualTo(rowsBefore));
            Assert.That(m_store.GetItemsInFolders(new[] { folders["Test Kit"].ID }).Select(i => i.ID), Does.Not.Contain(trashed.ID).And.Not.Contain(elsewhere.ID));
            InventoryItemBase inTrash = m_store.GetItem(trashed.ID, UUID.Zero);
            Assert.That(inTrash.Folder, Is.EqualTo(trash.ID));
            InventoryItemBase top = m_store.GetItem(elsewhere.ID, UUID.Zero);
            Assert.That(top.Folder, Is.EqualTo(root.ID));
            Assert.That(top.Name, Is.EqualTo("Kept at the top"));
            Assert.That(top.Description, Is.EqualTo("renamed after moving it out"));
            Assert.That(top.CurrentPermissions, Is.EqualTo((uint)PermissionMask.Copy));
            Assert.That(m_store.GetAllFolders(account).Single(f => f.Name == TestGridData.KitFolderName).Version, Is.EqualTo(kitVersion), "no write into the kit");
        }

        [Test]
        public void ARunThatStoppedHalfWayIsFinishedWithoutRepeatingWhatWasDone()
        {
            UUID account = Make();
            TestGridData.EnsureKit(m_store, m_library, account);
            Dictionary<string, InventoryFolderBase> folders = KitFolders(account);

            // A purge of ten of the 200 stands for a run that failed after 190: the next run makes the ten and no other.
            List<InventoryItemBase> big = m_store.GetItemsInFolders(new[] { folders[TestGridData.BigFolderName].ID });
            m_store.PurgeItems(big.Take(10).ToList());

            TestGridData.KitResult finish = TestGridData.EnsureKit(m_store, m_library, account);
            Assert.That(finish.ItemsMade, Is.EqualTo(10));
            Assert.That(finish.FoldersMade, Is.EqualTo(0));
            Assert.That(m_store.GetItemsInFolders(new[] { folders[TestGridData.BigFolderName].ID }), Has.Count.EqualTo(200));
        }

        // ---- the command's guards ----

        /// <summary>The storage the kit is made in, with a hook on each call: the hook may throw, or answer for the call (a read that is already out of date).</summary>
        public class Hooked : DispatchProxy
        {
            public IInventoryStorage Target;
            public Func<MethodInfo, object[], (bool Handled, object Result)> Hook;

            protected override object Invoke(MethodInfo method, object[] args)
            {
                if (Hook != null)
                {
                    (bool handled, object result) = Hook(method, args);
                    if (handled)
                        return result;
                }
                try
                {
                    return method.Invoke(Target, args);
                }
                catch (TargetInvocationException e)
                {
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                    throw;
                }
            }
        }

        private (IInventoryStorage Storage, Hooked Hooks) Hooks()
        {
            IInventoryStorage proxy = DispatchProxy.Create<IInventoryStorage, Hooked>();
            Hooked hooked = (Hooked)(object)proxy;
            hooked.Target = m_store;
            return (proxy, hooked);
        }

        [Test]
        public void TheCommandRefusesAccountsThatAreNotTheTestAccountsAndMakesNothing()
        {
            // A real resident called "Test Friend" has another id than the one the start-up file gives the test account.
            UUID a = Make(), b = Make();
            UserProfileData first = m_users.GetUserProfile(a, false), second = m_users.GetUserProfile(b, false);

            TestGridData.RunResult result = TestGridData.Run(m_users, HalcyonDatabase.CoreConnectionString, m_store, m_library, first.FirstName, first.SurName, second.FirstName, second.SurName,
                TestGridData.TestUserId, TestGridData.TestFriendId);

            Assert.That(result.Refusal, Does.Contain(a.ToString()).And.Contain(TestGridData.TestUserId.ToString()));
            Assert.That(result.Done, Is.False);
            Assert.That(m_users.GetUserFriendList(a), Is.Empty, "no friendship");
            Assert.That(Count("SELECT COUNT(*) AS n FROM osgroup WHERE FounderID = @a", ("@a", a.ToString())), Is.EqualTo(0), "no group");
            Assert.That(m_store.GetAllFolders(a).Any(f => f.Name == TestGridData.KitFolderName), Is.False, "no kit");
            Assert.That(m_store.GetAllFolders(b).Any(f => f.Name == TestGridData.KitFolderName), Is.False, "no kit");

            // One of the two being the test account is not enough.
            Assert.That(TestGridData.Run(m_users, HalcyonDatabase.CoreConnectionString, m_store, m_library, first.FirstName, first.SurName, second.FirstName, second.SurName, a, TestGridData.TestFriendId).Refusal, Is.Not.Null);
            Assert.That(m_users.GetUserFriendList(a), Is.Empty);
        }

        [Test]
        public void TheCommandMakesEverythingForTheAccountsWithTheExpectedIdsAndAMissingAccountIsOnlyAWarning()
        {
            UUID a = Make(), b = Make();
            UserProfileData first = m_users.GetUserProfile(a, false), second = m_users.GetUserProfile(b, false);

            TestGridData.RunResult missing = TestGridData.Run(m_users, HalcyonDatabase.CoreConnectionString, m_store, m_library, first.FirstName, first.SurName, "No", "Such" + Guid.NewGuid().ToString("N"), a, b);
            Assert.That(missing.Missing, Is.True);
            Assert.That(missing.Refusal, Is.Null);
            Assert.That(m_users.GetUserFriendList(a), Is.Empty);

            TestGridData.RunResult result = TestGridData.Run(m_users, HalcyonDatabase.CoreConnectionString, m_store, m_library, first.FirstName, first.SurName, second.FirstName, second.SurName, a, b);
            Assert.That(result.Done, Is.True, string.Join(", ", result.Failed));
            Assert.That(m_users.GetUserFriendList(a).Single().Friend, Is.EqualTo(b));
            Assert.That(m_store.GetAllFolders(a).Any(f => f.Name == TestGridData.KitFolderName), Is.True);
            Assert.That(m_store.GetAllFolders(b).Any(f => f.Name == TestGridData.KitFolderName), Is.True);
        }

        [Test]
        public void OnePartThatFailsDoesNotStopTheOthersAndTheNextRunFinishesIt()
        {
            UUID a = Make(), b = Make();
            UserProfileData first = m_users.GetUserProfile(a, false), second = m_users.GetUserProfile(b, false);
            var (storage, hooks) = Hooks();
            hooks.Hook = (method, args) =>
            {
                if (method.Name == "GetAllFolders" && (UUID)args[0] == a)
                    throw new InventoryStorageException("the store is down for this account");
                return (false, null);
            };

            TestGridData.RunResult result = TestGridData.Run(m_users, HalcyonDatabase.CoreConnectionString, storage, m_library, first.FirstName, first.SurName, second.FirstName, second.SurName, a, b);

            Assert.That(result.Failed, Has.Count.EqualTo(1));
            Assert.That(result.Failed.Single(), Does.StartWith("The Test Kit of " + first.FirstName));
            Assert.That(result.Done, Is.False);
            Assert.That(m_users.GetUserFriendList(a).Single().Friend, Is.EqualTo(b), "the friendship before it");
            Assert.That(Count("SELECT COUNT(*) AS n FROM osgroup WHERE FounderID = @a", ("@a", a.ToString())), Is.EqualTo(1), "the group before it");
            Assert.That(m_store.GetAllFolders(b).Any(f => f.Name == TestGridData.KitFolderName), Is.True, "the other account's kit after it");
            Assert.That(m_store.GetAllFolders(a).Any(f => f.Name == TestGridData.KitFolderName), Is.False);

            hooks.Hook = null;
            Assert.That(TestGridData.Run(m_users, HalcyonDatabase.CoreConnectionString, storage, m_library, first.FirstName, first.SurName, second.FirstName, second.SurName, a, b).Done, Is.True);
            Assert.That(m_store.GetAllFolders(a).Any(f => f.Name == TestGridData.KitFolderName), Is.True);
        }

        [Test]
        public void AKitAnotherUserServerMadeAtTheSameMomentIsAcceptedAndTheRunCompletes()
        {
            // The second server read the folders before the first made them, then met the duplicate key: the folders and items the first made
            // are there, which is all the kit wants. Here the read is out of date by hand: it answers the root only, and the items of the kit as none.
            UUID account = Make();
            TestGridData.EnsureKit(m_store, m_library, account);
            InventoryFolderBase kitFolder = KitFolders(account)["Test Kit"];
            m_store.PurgeItems(m_store.GetItemsInFolders(new[] { KitFolders(account)[TestGridData.BigFolderName].ID }).Take(5).ToList());
            var (storage, hooks) = Hooks();
            bool stale = true;
            hooks.Hook = (method, args) =>
            {
                if (stale && method.Name == "GetAllFolders")
                {
                    stale = false;
                    return (true, m_store.GetAllFolders(account).Where(f => f.ParentID == UUID.Zero || f.Type == (short)FolderType.Root).ToList());
                }
                return (false, null);
            };

            TestGridData.KitResult result = TestGridData.EnsureKit(storage, m_library, account);

            Assert.That(result.FoldersMade, Is.EqualTo(0), "every folder was already made by the other process");
            Assert.That(result.ItemsMade, Is.EqualTo(5), "what was missing is made");
            Assert.That(m_store.GetAllFolders(account).Count(f => f.Name == TestGridData.KitFolderName), Is.EqualTo(1));
            Assert.That(m_store.GetItemsInFolders(new[] { KitFolders(account)[TestGridData.BigFolderName].ID }), Has.Count.EqualTo(200));
            Assert.That(kitFolder.ID, Is.EqualTo(KitFolders(account)["Test Kit"].ID));
        }

        [Test]
        public void AnAccountWithNoInventoryGetsNoKitAndNoError()
        {
            TestGridData.KitResult result = TestGridData.EnsureKit(m_store, m_library, UUID.Random());
            Assert.That(result.NoInventory, Is.True);
            Assert.That(result.ItemsMade, Is.EqualTo(0));
        }
    }
}
