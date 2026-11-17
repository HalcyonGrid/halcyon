using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Halcyon.Data.Inventory.MySQL;
using InWorldz.Testing;
using LibreMetaverse;
using log4net.Appender;
using log4net.Core;
using log4net.Repository.Hierarchy;
using MySqlConnector;
using NUnit.Framework;
using OpenSim.Data;
using OpenSim.Data.MySQL;
using OpenSim.Framework;
using OpenSim.Framework.Communications;
using OpenSim.Framework.Communications.Services;
using OpenSim.Region.Framework;
using OpenSim.Region.Framework.Scenes;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The store throws (handoff brief 36, stage 3): every write of <c>MysqlStorageImpl</c> that does not commit throws
    /// <see cref="InventoryWriteFailedException"/>, with the fixed text and nothing else, and logs its cause once with ids and the
    /// database's error number and state, never its message or any SQL. Each failure is provoked with a MySQL trigger, the
    /// way a lock timeout or a lost connection fails a statement; the triggers are dropped in a finally (a leaked trigger breaks
    /// every other fixture) and are named with a unique suffix.
    /// </summary>
    [TestFixture]
    public class InventoryWriteFailureTests
    {
        private const ushort ScenePort = 9342;

        private MySqlInventoryStorage m_storage;
        private UUID m_agent;
        private Dictionary<short, InventoryFolderBase> m_system;
        private InventoryFolderBase m_root;
        private Scene m_scene;
        private MockClientAPI m_client;

        [OneTimeSetUp]
        public void StartScene()
        {
            try { Util.InitThreadPool(Util.PoolSelection.LongIO, 4); }
            catch (InvalidOperationException) { }
            m_storage = new MySqlInventoryStorage(HalcyonDatabase.CoreConnectionString);
            ProviderRegistry.Instance.RegisterInterface<InventoryProviders>(new InventoryProviders(m_storage));
            m_scene = SceneHelper.CreateFullScene(ScenePort, 1000, 1000);
        }

        [OneTimeTearDown]
        public void StopScene()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        [SetUp]
        public void NewAccount()
        {
            m_agent = NewAgent();
            m_client = new MockClientAPI { AgentId = m_agent };
            List<InventoryFolderBase> all = m_storage.GetAllFolders(m_agent);
            m_root = all.Single(f => f.ParentID == UUID.Zero);
            m_system = all.Where(f => f.ParentID == m_root.ID).ToDictionary(f => f.Type);
        }

        private UUID NewAgent()
        {
            UUID agent = UUID.Random();
            foreach (InventoryFolderBase folder in InventorySkeleton.Create(agent))
                m_storage.CreateFolder(folder);
            ((UserProfileManager)m_scene.CommsManager.UserService).PreloadUserCache(
                new UserProfileData { ID = agent, FirstName = "Failure", SurName = "Tester" + agent.ToString().Substring(0, 8) });
            return agent;
        }

        // ---- helpers ----

        private InventoryFolderBase Objects { get { return m_system[6]; } }
        private InventoryFolderBase Notecards { get { return m_system[7]; } }

        private InventoryFolderBase NewFolder(UUID parent, string name)
        {
            InventoryFolderBase folder = InventorySkeleton.NewFolder(m_agent, parent, name, -1);
            m_storage.CreateFolder(folder);
            return folder;
        }

        private InventoryItemBase NewItem(UUID folder, string name, UUID? owner = null, uint current = (uint)PermissionMask.All)
        {
            UUID who = owner ?? m_agent;
            InventoryItemBase item = new InventoryItemBase(UUID.Random(), who)
            {
                Name = name, Description = "", Folder = folder, CreatorId = who.ToString(), AssetID = UUID.Random(),
                AssetType = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard,
                BasePermissions = (uint)PermissionMask.All, CurrentPermissions = current, NextPermissions = (uint)PermissionMask.All,
                CreationDate = Util.UnixTimeSinceEpoch(),
            };
            m_storage.CreateItem(item);
            return item;
        }

        private int Version(UUID folder) { return m_storage.GetFolderAttributes(folder).Version; }

        private static string Unique() { return Guid.NewGuid().ToString("N").Substring(0, 12); }

        private sealed class Cleanup : IDisposable
        {
            private readonly Action m_action;
            public Cleanup(Action action) { m_action = action; }
            public void Dispose() { m_action(); }
        }

        /// <summary>
        /// A trigger that fails a statement of the given kind on <paramref name="table"/> for the row whose <paramref name="column"/>
        /// is <paramref name="value"/>: a signal in the way a lock timeout or a constraint is one. Dropped on dispose.
        /// </summary>
        private static IDisposable Fail(string table, string operation, string column, UUID value)
        {
            string name = "fail_" + Unique();
            string row = operation == "DELETE" ? "OLD" : "NEW";
            InventoryAccountTests.Execute("CREATE TRIGGER " + name + " BEFORE " + operation + " ON " + table + " FOR EACH ROW " +
                "IF " + row + "." + column + " = '" + value + "' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'blocked by the test'; END IF");
            return new Cleanup(() => InventoryAccountTests.Execute("DROP TRIGGER IF EXISTS " + name));
        }

        private static string[] Logged(Action action)
        {
            Hierarchy hierarchy = (Hierarchy)log4net.LogManager.GetRepository(typeof(InventoryFolderRules).Assembly);
            MemoryAppender appender = new MemoryAppender();
            Level before = hierarchy.Root.Level;
            log4net.Config.BasicConfigurator.Configure(hierarchy, appender);
            hierarchy.Root.Level = Level.All;
            try
            {
                action();
            }
            finally
            {
                hierarchy.Root.RemoveAppender(appender);
                hierarchy.Root.Level = before;
            }
            return appender.GetEvents().Where(e => e.Level >= Level.Warn)
                .Select(e => e.RenderedMessage + (e.ExceptionObject != null ? " " + e.ExceptionObject : "")).ToArray();
        }

        /// <summary>
        /// The write throws exactly the fixed exception, with nothing else attached; the cause is logged once, with the ids, the
        /// database's error number and state, and none of its message, no SQL, no connection string and no name.
        /// </summary>
        private static void AssertFixedFailure(Action write, UUID id, params string[] namesThatMustNotBeLogged)
        {
            InventoryWriteFailedException thrown = null;
            string[] lines = Logged(() =>
            {
                Assert.That(write, Throws.TypeOf<InventoryWriteFailedException>());
                try { write(); } catch (InventoryWriteFailedException e) { thrown = e; }
            });

            Assert.That(thrown, Is.Not.Null);
            Assert.That(thrown.Message, Is.EqualTo("The inventory store did not complete the change."));
            Assert.That(thrown.ErrorDetails, Is.Empty);
            Assert.That(thrown.InnerException, Is.Null);

            // The write ran twice here (once to assert the type, once to hold the exception): one line each.
            string[] ours = lines.Where(l => l.Contains(id.ToString())).ToArray();
            Assert.That(ours.Length, Is.EqualTo(2), "one line per failure: " + string.Join("\n", lines));
            string all = string.Join("\n", lines);
            Assert.That(ours[0], Does.Contain("45000"), "the SqlState");
            Assert.That(ours[0], Does.Contain("1644"), "the database's error number");
            foreach (string forbidden in new[] { "INSERT", "UPDATE", "DELETE", "Server=", "Password", "blocked by the test", "InventoryStorageException" }.Concat(namesThatMustNotBeLogged))
                Assert.That(all, Does.Not.Contain(forbidden), "the log carries no " + forbidden);
        }

        // ---- the eight writes ----

        [Test]
        public void CreateItemThrowsTheFixedExceptionWhenItsTransactionDoesNotCommit()
        {
            InventoryItemBase item = new InventoryItemBase(UUID.Random(), m_agent)
            { Name = "Secret item name", Description = "", Folder = Notecards.ID, CreatorId = m_agent.ToString(), AssetType = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard };
            using (Fail("inventoryitems", "INSERT", "inventoryID", item.ID))
                AssertFixedFailure(() => m_storage.CreateItem(item), item.ID, "Secret item name");
            Assert.That(m_storage.GetItem(item.ID, UUID.Zero), Is.Null);
        }

        [Test]
        public void SaveItemThrowsTheFixedExceptionWhenItsTransactionDoesNotCommit()
        {
            InventoryItemBase item = NewItem(Notecards.ID, "Before");
            item.Name = "Secret new name";
            using (Fail("inventoryitems", "UPDATE", "inventoryID", item.ID))
                AssertFixedFailure(() => m_storage.SaveItem(item), item.ID, "Secret new name");
            Assert.That(m_storage.GetItem(item.ID, UUID.Zero).Name, Is.EqualTo("Before"));
        }

        [Test]
        public void PurgeItemThrowsTheFixedExceptionWhenItsTransactionDoesNotCommit()
        {
            InventoryItemBase item = NewItem(Notecards.ID, "Secret kept name");
            using (Fail("inventoryitems", "DELETE", "inventoryID", item.ID))
                AssertFixedFailure(() => m_storage.PurgeItem(item), item.ID, "Secret kept name");
            Assert.That(m_storage.GetItem(item.ID, UUID.Zero), Is.Not.Null);
        }

        [Test]
        public void CreateFolderThrowsTheFixedExceptionWhenItsTransactionDoesNotCommit()
        {
            InventoryFolderBase folder = InventorySkeleton.NewFolder(m_agent, Objects.ID, "Secret folder name", -1);
            using (Fail("inventoryfolders", "INSERT", "folderID", folder.ID))
                AssertFixedFailure(() => m_storage.CreateFolder(folder), folder.ID, "Secret folder name");
            Assert.That(m_storage.GetFolderAttributes(folder.ID), Is.Null);
        }

        [Test]
        public void SaveFolderThrowsTheFixedExceptionWhenItsTransactionDoesNotCommit()
        {
            InventoryFolderBase folder = NewFolder(Objects.ID, "Before");
            folder.Name = "Secret new folder name";
            using (Fail("inventoryfolders", "UPDATE", "folderID", folder.ID))
                AssertFixedFailure(() => m_storage.SaveFolder(folder), folder.ID, "Secret new folder name");
            Assert.That(m_storage.GetFolderAttributes(folder.ID).Name, Is.EqualTo("Before"));
        }

        [Test]
        public void MoveFolderThrowsTheFixedExceptionWhenItsTransactionDoesNotCommit()
        {
            InventoryFolderBase folder = NewFolder(Objects.ID, "Moving");
            using (Fail("inventoryfolders", "UPDATE", "folderID", folder.ID))
                AssertFixedFailure(() => m_storage.MoveFolder(folder, Notecards.ID), folder.ID);
            Assert.That(m_storage.GetFolderAttributes(folder.ID).ParentID, Is.EqualTo(Objects.ID));
        }

        [Test]
        public void PurgeFolderContentsThrowsTheFixedExceptionWhenItsTransactionDoesNotCommit()
        {
            InventoryFolderBase folder = NewFolder(Objects.ID, "Full");
            InventoryItemBase item = NewItem(folder.ID, "Secret inside name");
            using (Fail("inventoryitems", "DELETE", "inventoryID", item.ID))
                AssertFixedFailure(() => m_storage.PurgeFolderContents(folder), folder.ID, "Secret inside name");
            Assert.That(m_storage.GetItem(item.ID, UUID.Zero), Is.Not.Null);
        }

        [Test]
        public void PurgeFolderThrowsTheFixedExceptionWhenItsTransactionDoesNotCommit()
        {
            InventoryFolderBase folder = NewFolder(Objects.ID, "Doomed");
            using (Fail("inventoryfolders", "DELETE", "folderID", folder.ID))
                AssertFixedFailure(() => m_storage.PurgeFolder(folder), folder.ID);
            Assert.That(m_storage.GetFolderAttributes(folder.ID), Is.Not.Null);
        }

        [Test]
        public void ACreateOfAFolderWithAZeroIdIsRefusedAsTheCheckedStorageRefusesIt()
        {
            InventoryFolderBase folder = InventorySkeleton.NewFolder(m_agent, Objects.ID, "Zero", -1);
            folder.ID = UUID.Zero;

            Assert.That(() => m_storage.CreateFolder(folder), Throws.TypeOf<InventoryRuleException>().With.Property("Rule").EqualTo("ZeroFolderId"));
        }

        [Test]
        public void ACreateNamingAFolderThatExistsThrowsAndLeavesTheRowAsItWas()
        {
            InventoryFolderBase existing = NewFolder(Objects.ID, "Original");
            InventoryFolderBase again = InventorySkeleton.NewFolder(m_agent, Notecards.ID, "Replacement", -1);
            again.ID = existing.ID;

            Assert.That(() => Logged(() => m_storage.CreateFolder(again)), Throws.TypeOf<InventoryWriteFailedException>());

            Assert.That(m_storage.GetFolderAttributes(existing.ID).Name, Is.EqualTo("Original"));
            Assert.That(m_storage.GetFolderAttributes(existing.ID).ParentID, Is.EqualTo(Objects.ID));
        }

        [Test]
        public void ALegacyRootSavedWithTheOldRootTypeIsFoundNotAnsweredNull()
        {
            // Final review of brief 36, item 6b: FindFolderForType(Root) found the root saved with the old type (9) and then fell
            // through to "return null" (so a group of such an account got a second root).
            InventoryAccountTests.Execute("UPDATE inventoryfolders SET type = 9 WHERE folderID = @f", ("@f", m_root.ID.ToString()));

            InventoryFolderBase found = m_storage.FindFolderForType(m_agent, (AssetType)FolderType.Root);

            Assert.That(found, Is.Not.Null);
            Assert.That(found.ID, Is.EqualTo(m_root.ID));
        }

        // ---- no half-applied state ----

        [Test]
        public void AnItemAddWhoseFolderVersionCannotBeRaisedLeavesNoItemAndTheVersionAsItWas()
        {
            InventoryItemBase item = new InventoryItemBase(UUID.Random(), m_agent)
            { Name = "x", Description = "", Folder = Notecards.ID, CreatorId = m_agent.ToString(), AssetType = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard };
            int before = Version(Notecards.ID);

            using (Fail("inventoryfolders", "UPDATE", "folderID", Notecards.ID))
                Assert.That(() => Logged(() => m_storage.CreateItem(item)), Throws.TypeOf<InventoryWriteFailedException>());

            Assert.That(m_storage.GetItem(item.ID, UUID.Zero), Is.Null, "the item insert ran first and was rolled back");
            Assert.That(Version(Notecards.ID), Is.EqualTo(before));
        }

        [Test]
        public void AnItemUpdateWithAMoveWhoseSecondFolderRaiseFailsChangesNothing()
        {
            InventoryFolderBase from = NewFolder(Objects.ID, "From");
            InventoryFolderBase to = NewFolder(Objects.ID, "To");
            InventoryItemBase item = NewItem(from.ID, "Moving");
            // The folders are raised in ascending ID order: the second one is the one to fail.
            UUID second = string.CompareOrdinal(from.ID.ToString(), to.ID.ToString()) < 0 ? to.ID : from.ID;
            int vFrom = Version(from.ID), vTo = Version(to.ID);
            item.Folder = to.ID;
            item.Name = "Renamed";

            using (Fail("inventoryfolders", "UPDATE", "folderID", second))
                Assert.That(() => Logged(() => m_storage.SaveItem(item)), Throws.TypeOf<InventoryWriteFailedException>());

            InventoryItemBase stored = m_storage.GetItem(item.ID, UUID.Zero);
            Assert.That(stored.Folder, Is.EqualTo(from.ID));
            Assert.That(stored.Name, Is.EqualTo("Moving"));
            Assert.That(Version(from.ID), Is.EqualTo(vFrom));
            Assert.That(Version(to.ID), Is.EqualTo(vTo));
        }

        [Test]
        public void AFolderUpdateWithAParentChangeWhoseThirdRaiseFailsChangesNothing()
        {
            InventoryFolderBase oldParent = NewFolder(Objects.ID, "Old parent");
            InventoryFolderBase newParent = NewFolder(Objects.ID, "New parent");
            InventoryFolderBase folder = NewFolder(oldParent.ID, "Before");
            UUID third = new[] { folder.ID, oldParent.ID, newParent.ID }.OrderBy(i => i.ToString(), StringComparer.Ordinal).Last();
            int[] before = { Version(folder.ID), Version(oldParent.ID), Version(newParent.ID) };
            folder.Name = "After";
            folder.ParentID = newParent.ID;

            using (Fail("inventoryfolders", "UPDATE", "folderID", third))
                Assert.That(() => Logged(() => m_storage.SaveFolder(folder)), Throws.TypeOf<InventoryWriteFailedException>());

            InventoryFolderBase stored = m_storage.GetFolderAttributes(folder.ID);
            Assert.That(stored.Name, Is.EqualTo("Before"));
            Assert.That(stored.ParentID, Is.EqualTo(oldParent.ID));
            Assert.That(new[] { Version(folder.ID), Version(oldParent.ID), Version(newParent.ID) }, Is.EqualTo(before));
        }

        [Test]
        public void APurgeOfATreeWhoseNestedRowCannotBeDeletedLeavesEverythingAndEveryVersion()
        {
            InventoryFolderBase top = NewFolder(Objects.ID, "Top");
            InventoryFolderBase nested = NewFolder(top.ID, "Nested");
            InventoryItemBase a = NewItem(top.ID, "a");
            InventoryItemBase b = NewItem(nested.ID, "b");
            int vObjects = Version(Objects.ID), vTop = Version(top.ID);

            using (Fail("inventoryitems", "DELETE", "inventoryID", b.ID))
            {
                Assert.That(() => Logged(() => m_storage.PurgeFolder(top)), Throws.TypeOf<InventoryWriteFailedException>());
                Assert.That(() => Logged(() => m_storage.PurgeFolderContents(top)), Throws.TypeOf<InventoryWriteFailedException>());
            }

            Assert.That(m_storage.GetFolderAttributes(top.ID), Is.Not.Null);
            Assert.That(m_storage.GetFolderAttributes(nested.ID), Is.Not.Null);
            Assert.That(m_storage.GetItem(a.ID, UUID.Zero), Is.Not.Null);
            Assert.That(m_storage.GetItem(b.ID, UUID.Zero), Is.Not.Null);
            Assert.That(Version(Objects.ID), Is.EqualTo(vObjects));
            Assert.That(Version(top.ID), Is.EqualTo(vTop));
        }

        [Test]
        public void AFailedAttachmentListUpdateLeavesTheOldListBecauseTheDeleteIsRolledBack()
        {
            MySQLUserData users = new MySQLUserData();
            users.Initialize(HalcyonDatabase.CoreConnectionString);
            UUID agent = UUID.Random();
            List<AvatarAttachment> old = new List<AvatarAttachment> { new AvatarAttachment(2, UUID.Random(), UUID.Random()) };
            users.UpdateUserAttachments(agent, old);

            string trigger = "fail_" + Unique();
            InventoryAccountTests.Execute("CREATE TRIGGER " + trigger + " BEFORE INSERT ON avatarattachments FOR EACH ROW " +
                "IF NEW.UUID = '" + agent + "' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'blocked by the test'; END IF");
            try
            {
                Assert.That(() => users.UpdateUserAttachments(agent, new List<AvatarAttachment> { new AvatarAttachment(3, UUID.Random(), UUID.Random()) }), Throws.Exception);
            }
            finally
            {
                InventoryAccountTests.Execute("DROP TRIGGER IF EXISTS " + trigger);
            }

            List<AvatarAttachment> kept = users.GetUserAttachments(agent);
            Assert.That(kept.Count, Is.EqualTo(1));
            Assert.That(kept[0].AttachPoint, Is.EqualTo(2));
            Assert.That(kept[0].ItemID, Is.EqualTo(old[0].ItemID));
        }

        // ---- the deadlock rerun ----

        /// <summary>
        /// A trigger on item inserts that counts its attempts in a MyISAM table (which a rollback does not undo) and signals a
        /// deadlock (1213, SQLSTATE 40001) for the first <paramref name="failures"/> of them.
        /// </summary>
        private static IDisposable DeadlockForTheFirst(int failures, UUID owner, out string counterTable)
        {
            string suffix = Unique();
            string table = "deadlock_attempts_" + suffix;
            string trigger = "deadlock_" + suffix;
            counterTable = table;
            InventoryAccountTests.Execute("CREATE TABLE " + table + " (n INT) ENGINE=MyISAM");
            InventoryAccountTests.Execute("CREATE TRIGGER " + trigger + " BEFORE INSERT ON inventoryitems FOR EACH ROW " +
                "BEGIN IF NEW.avatarID = '" + owner + "' THEN INSERT INTO " + table + " VALUES (1); " +
                "IF (SELECT COUNT(*) FROM " + table + ") <= " + failures + " THEN SIGNAL SQLSTATE '40001' SET MYSQL_ERRNO = 1213, MESSAGE_TEXT = 'Deadlock found when trying to get lock'; END IF; END IF; END");
            return new Cleanup(() =>
            {
                InventoryAccountTests.Execute("DROP TRIGGER IF EXISTS " + trigger);
                InventoryAccountTests.Execute("DROP TABLE IF EXISTS " + table);
            });
        }

        private static int Attempts(string table)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                return Convert.ToInt32(new MySqlCommand("SELECT COUNT(*) FROM " + table, connection).ExecuteScalar());
            }
        }

        [Test]
        public void ADeadlockStillRerunsTheWholeWriteAndTheWriteSucceeds()
        {
            InventoryItemBase item = new InventoryItemBase(UUID.Random(), m_agent)
            { Name = "rerun", Description = "", Folder = Notecards.ID, CreatorId = m_agent.ToString(), AssetType = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard };
            int before = Version(Notecards.ID);
            IReadOnlyDictionary<UUID, int> versions;

            using (DeadlockForTheFirst(2, m_agent, out string table))
            {
                versions = m_storage.CreateItem(item);
                Assert.That(Attempts(table), Is.EqualTo(3), "two deadlocks, then the write that worked");
            }

            Assert.That(m_storage.GetItem(item.ID, UUID.Zero), Is.Not.Null, "exactly one change is stored");
            Assert.That(versions[Notecards.ID], Is.EqualTo(before + 1), "the version was raised once");
            Assert.That(Version(Notecards.ID), Is.EqualTo(before + 1));
        }

        [Test]
        public void EightDeadlockedAttemptsThenTheWriteThrowsAndNothingIsStored()
        {
            InventoryItemBase item = new InventoryItemBase(UUID.Random(), m_agent)
            { Name = "exhausted", Description = "", Folder = Notecards.ID, CreatorId = m_agent.ToString(), AssetType = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard };
            int before = Version(Notecards.ID);

            using (DeadlockForTheFirst(1000, m_agent, out string table))
            {
                Assert.That(() => Logged(() => m_storage.CreateItem(item)), Throws.TypeOf<InventoryWriteFailedException>());
                Assert.That(Attempts(table), Is.EqualTo(8), "exactly the eight attempts of ADR inventory/0003 point 5");
            }

            Assert.That(m_storage.GetItem(item.ID, UUID.Zero), Is.Null);
            Assert.That(Version(Notecards.ID), Is.EqualTo(before));
        }

        // ---- the whole chain, one test per caller class ----

        [Test]
        public void AUdpMoveOfAFolderTheStoreFailsToWriteAlertsTheViewerAndMovesNothing()
        {
            InventoryFolderBase folder = NewFolder(Objects.ID, "Moving");
            using (Fail("inventoryfolders", "UPDATE", "folderID", folder.ID))
                Logged(() => m_scene.HandleMoveInventoryFolder(m_client, folder.ID, Notecards.ID));

            Assert.That(m_client.Alerts, Is.EqualTo(new[] { InventoryWriteGuard.AlertText }));
            Assert.That(m_storage.GetFolderAttributes(folder.ID).ParentID, Is.EqualTo(Objects.ID));
        }

        [Test]
        public void AUdpUpdateOfAnItemTheStoreFailsToWriteAlertsTheViewerSendsTheStoredItemAndChangesNothing()
        {
            InventoryItemBase item = NewItem(Notecards.ID, "Before");
            InventoryItemBase update = (InventoryItemBase)item.Clone();
            update.Name = "After";
            using (Fail("inventoryitems", "UPDATE", "inventoryID", item.ID))
                Logged(() => m_scene.UpdateInventoryItemAsset(m_client, UUID.Zero, item.ID, update));

            Assert.That(m_client.Alerts, Is.EqualTo(new[] { InventoryWriteGuard.AlertText }));
            Assert.That(m_client.InventoryItemDetails.Select(i => i.Name), Is.EqualTo(new[] { "Before" }));
            Assert.That(m_storage.GetItem(item.ID, UUID.Zero).Name, Is.EqualTo("Before"));
        }

        private sealed class TestLoginService : LoginService
        {
            public TestLoginService() : base(null, null, null, null, null) { }
            protected override RegionInfo RequestClosestRegion(string region) { return null; }
            protected override RegionInfo GetRegionInfo(ulong homeRegionHandle) { return null; }
            protected override RegionInfo GetRegionInfo(UUID homeRegionId) { return null; }
            protected override bool PrepareLoginToRegion(RegionInfo regionInfo, UserProfileData user, LoginResponse response, string clientVersion) { return false; }
            public LoginService.InventoryData Skeleton(UUID id) { return GetInventorySkeleton(id); }
        }

        [Test]
        public void ALoginWhoseSystemFolderTheStoreFailsToCreateIsRefusedAndTheNextOneBuildsItAndTheLoginDoesNotSucceedWithoutIt()
        {
            // The brief's hypothesis, tested against the real store: before the store threw, the create was logged and the login
            // went on without the folder (EnsureSystemFolders read it back, logged and continued).
            InventoryFolderBase settings = m_system[56];
            InventoryAccountTests.Execute("DELETE FROM inventoryfolders WHERE folderID = @f", ("@f", settings.ID.ToString()));
            TestLoginService login = new TestLoginService();
            string[] lines;

            using (Fail("inventoryfolders", "INSERT", "agentID", m_agent))
            {
                lines = Logged(() => Assert.That(() => login.Skeleton(m_agent), Throws.InstanceOf<InventoryStorageException>(), "the login is refused"));
            }
            Assert.That(m_storage.GetTopLevelFolders(m_agent).Any(f => f.Type == 56), Is.False);

            LoginService.InventoryData data = login.Skeleton(m_agent);
            Assert.That(data, Is.Not.Null);
            Assert.That(m_storage.GetTopLevelFolders(m_agent).Any(f => f.Type == 56), Is.True, "the next login built the folder");
            Assert.That(string.Join("\n", lines), Does.Not.Contain("blocked by the test"));
        }

        [Test]
        public void ANoCopyGiveWhoseSenderSideDeleteFailsLeavesTheItemWithTheSenderOnly()
        {
            UUID recipient = NewAgent();
            InventoryItemBase item = NewItem(Notecards.ID, "No copy", null, (uint)(PermissionMask.Transfer | PermissionMask.Modify));
            BypassPermissionsHandler noBypass = () => false;
            m_scene.Permissions.OnBypassPermissions += noBypass;
            InventoryItemBase given = new InventoryItemBase();
            try
            {
                using (Fail("inventoryitems", "DELETE", "inventoryID", item.ID))
                    Logged(() => given = m_scene.GiveInventoryItem(recipient, m_agent, item.ID));
            }
            finally
            {
                m_scene.Permissions.OnBypassPermissions -= noBypass;
            }

            Assert.That(given, Is.Null);
            Assert.That(m_storage.GetItem(item.ID, UUID.Zero), Is.Not.Null, "the sender still has it");
            Assert.That(m_storage.GetItemsInFolders(m_storage.GetAllFolders(recipient).Select(f => f.ID)), Is.Empty, "the recipient's copy was taken back");
        }

        // ---- a throw may still have committed (review of brief 36, A6) ----

        private FailingWritesInventoryStorage Lost(out InventoryProvidersSwap swap)
        {
            FailingWritesInventoryStorage failing = new FailingWritesInventoryStorage(m_storage) { CommitThenThrow = true };
            swap = new InventoryProvidersSwap(new InventoryProviders(failing));
            return failing;
        }

        [Test]
        public void IfTheSenderSideDeleteCommittedButReportedFailureTheGiveStandsAndNoCopyIsLost()
        {
            // The limit: a connection that drops during the commit may have committed. A no-copy item must never be lost: the
            // original is read again, found gone, and the give is the success it was.
            UUID recipient = NewAgent();
            InventoryItemBase item = NewItem(Notecards.ID, "No copy", null, (uint)(PermissionMask.Transfer | PermissionMask.Modify));
            BypassPermissionsHandler noBypass = () => false;
            m_scene.Permissions.OnBypassPermissions += noBypass;
            InventoryItemBase given = null;
            try
            {
                FailingWritesInventoryStorage failing = Lost(out InventoryProvidersSwap swap);
                using (swap)
                {
                    failing.FailOnly = write => write == "PurgeItem";
                    Logged(() => given = m_scene.GiveInventoryItem(recipient, m_agent, item.ID));
                }
            }
            finally
            {
                m_scene.Permissions.OnBypassPermissions -= noBypass;
            }

            int theirs = m_storage.GetItemsInFolders(m_storage.GetAllFolders(recipient).Select(f => f.ID)).Count;
            Assert.That(m_storage.GetItem(item.ID, UUID.Zero), Is.Null, "the sender's delete did commit");
            Assert.That(theirs, Is.EqualTo(1), "so the recipient keeps the copy: the item is not lost");
            Assert.That(given, Is.Not.Null);
        }

        [Test]
        public void IfTheRecipientsAddCommittedButReportedFailureTheSenderKeepsTheOriginalAndTheOnlyCostIsADuplicate()
        {
            UUID recipient = NewAgent();
            InventoryItemBase item = NewItem(Notecards.ID, "No copy", null, (uint)(PermissionMask.Transfer | PermissionMask.Modify));
            BypassPermissionsHandler noBypass = () => false;
            m_scene.Permissions.OnBypassPermissions += noBypass;
            InventoryItemBase given = new InventoryItemBase();
            try
            {
                FailingWritesInventoryStorage failing = Lost(out InventoryProvidersSwap swap);
                using (swap)
                {
                    failing.FailOnly = write => write == "CreateItem";
                    Logged(() => given = m_scene.GiveInventoryItem(recipient, m_agent, item.ID));
                }
            }
            finally
            {
                m_scene.Permissions.OnBypassPermissions -= noBypass;
            }

            Assert.That(given, Is.Null);
            Assert.That(m_storage.GetItem(item.ID, UUID.Zero), Is.Not.Null, "the sender kept the original (the delete was never tried)");
            Assert.That(m_storage.GetItemsInFolders(m_storage.GetAllFolders(recipient).Select(f => f.ID)).Count, Is.EqualTo(1), "a duplicate, not a loss");
        }

        [Test]
        public void ATakeWhoseItemCommittedButReportedFailureLeavesTheObjectInTheSceneAndADuplicateInInventory()
        {
            SceneObjectPart part = new SceneObjectPart(m_agent, PrimitiveBaseShape.CreateBox(), new Vector3(10, 10, 10), Quaternion.Identity, Vector3.Zero, false) { Name = "takeme" };
            SceneObjectGroup group = new SceneObjectGroup(part);
            m_scene.AddNewSceneObject(group, false);
            FailingWritesInventoryStorage failing = Lost(out InventoryProvidersSwap swap);
            using (swap)
            {
                failing.FailOnly = write => write == "CreateItem";
                m_scene.DeRezObjects(m_client, new List<uint> { group.LocalId }, UUID.Zero, DeRezAction.Take, Objects.ID);
                object deleter = typeof(Scene).GetField("m_asyncSceneObjectDeleter", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(m_scene);
                MethodInfo run = deleter.GetType().GetMethod("InventoryDeQueueAndDelete");
                Logged(() => { while ((bool)run.Invoke(deleter, null)) { } });
            }

            Assert.That(m_scene.GetSceneObjectPart(group.LocalId), Is.Not.Null, "the object is restored: never lost");
            Assert.That(m_storage.GetItemsInFolders(new[] { Objects.ID }).Count, Is.EqualTo(1), "and its copy committed: a duplicate, not a loss");
        }
    }
}
