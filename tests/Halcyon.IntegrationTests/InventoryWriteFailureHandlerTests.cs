using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using Halcyon.Data.Inventory.MySQL;
using Halcyon.Security;
using Halcyon.Testing;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using log4net.Appender;
using log4net.Core;
using log4net.Repository.Hierarchy;
using NUnit.Framework;
using Halcyon.Data;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Communications.Cache;
using Halcyon.Region.CoreModules.Agent.AssetTransaction;
using Halcyon.Region.CoreModules.Avatar.Gestures;
using Halcyon.Region.CoreModules.Avatar.Inventory.Archiver;
using Halcyon.Region.CoreModules.Avatar.Inventory.Transfer;
using Halcyon.Region.Framework;
using Halcyon.Region.Framework.Scenes;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// What every caller of an inventory write does when the store does not complete the write (handoff brief 36 stage 2, the
    /// policy in docs/inventory/write-failures.md). The storage under test is the real MySQL one wrapped in
    /// <see cref="FailingWritesInventoryStorage"/>, which throws what the real storage will throw once stage 3 lands. Every
    /// test asks four things of its handler: it does not throw, the viewer's alerts are exactly the guard's text (or the class's
    /// own), the stored data is unchanged, and no log line carries the exception.
    /// </summary>
    [TestFixture]
    public class InventoryWriteFailureHandlerTests
    {
        private const ushort ScenePort = 9341;

        private static readonly string[] s_alert = { InventoryWriteGuard.AlertText };

        private MySqlInventoryStorage m_storage;
        private FailingWritesInventoryStorage m_failing;
        private InventoryProvidersSwap m_swap;
        private Scene m_scene;
        private readonly RecordingMoney m_money = new RecordingMoney();

        private UUID m_agent;
        private MockClientAPI m_client;
        private Dictionary<short, InventoryFolderBase> m_system;
        private InventoryFolderBase m_root;

        [OneTimeSetUp]
        public void StartScene()
        {
            try { Util.InitThreadPool(Util.PoolSelection.LongIO, 4); }
            catch (InvalidOperationException) { /* already started by an earlier fixture */ }
            m_storage = new MySqlInventoryStorage(HalcyonDatabase.CoreConnectionString);
            ProviderRegistry.Instance.RegisterInterface<InventoryProviders>(new InventoryProviders(m_storage));
            m_scene = SceneHelper.CreateFullScene(ScenePort, 1000, 1000);
            // Two tests upload a notecard, which is recorded before it is stored (handoff brief 48) and fails closed with no record; this fixture is about the
            // inventory store, so the record is the in-memory one.
            m_scene.NotecardRecords = new NotecardRecordKeeper(new MemoryNotecardRecords(), null);
            m_scene.RegisterModuleInterface<IMoneyModule>(m_money);
        }

        [OneTimeTearDown]
        public void StopScene()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        [SetUp]
        public void NewAccount()
        {
            m_agent = NewAgent("Handler");
            m_client = new MockClientAPI { AgentId = m_agent };
            List<InventoryFolderBase> all = m_storage.GetAllFolders(m_agent);
            m_root = all.Single(f => f.ParentID == UUID.Zero);
            m_system = all.Where(f => f.ParentID == m_root.ID).ToDictionary(f => f.Type);

            m_money.Charges = 0;
            m_money.MeshCharges = 0;
            m_money.MeshAmount = 0;
            m_failing = new FailingWritesInventoryStorage(m_storage);
            m_swap = new InventoryProvidersSwap(new InventoryProviders(m_failing));
        }

        [TearDown]
        public void RestoreProviders()
        {
            m_swap.Dispose();
        }


        /// <summary>A money module that only counts the upload charges.</summary>
        private sealed class RecordingMoney : IMoneyModule
        {
            public int Charges;
            public int MeshCharges;
            public int MeshAmount;
            public int MeshCount, TextureCount;
            public string GetCurrencySymbol() { return "$"; }
            public bool UploadChargeApplies(AssetType type) { return true; }
            public bool UploadCovered(UUID agentID) { return true; }
            public void ApplyUploadCharge(UUID agentID) { Charges++; }
            public int MeshUploadCharge(int meshCount, int textureCount) { return meshCount * 20 + textureCount * 10; }
            public bool MeshUploadCovered(UUID agentID, int meshCount, int textureCount) { return true; }
            public void ApplyMeshUploadCharge(UUID agentID, int meshCount, int textureCount) { MeshCharges++; MeshCount = meshCount; TextureCount = textureCount; MeshAmount += MeshUploadCharge(meshCount, textureCount); }
            public bool GroupCreationCovered(UUID agentID) { return true; }
            public void ApplyGroupCreationCharge(UUID agentID) { }
            public bool AmountCovered(UUID agentID, int amount) { return true; }
            public UUID ApplyCharge(UUID agentID, int transCode, int transAmount, string transDesc) { return UUID.Zero; }
            public string ObjectGiveMoney(UUID objectID, UUID fromID, UUID toID, int amount, out string reason) { reason = ""; return ""; }
            public EconomyData GetEconomyData() { return new EconomyData(); }
            public event ObjectPaid OnObjectPaid { add { } remove { } }
        }

        // ---- helpers ----

        private UUID NewAgent(string first)
        {
            UUID agent = UUID.Random();
            foreach (InventoryFolderBase folder in InventorySkeleton.Create(agent))
                m_storage.CreateFolder(folder);
            ((UserProfileManager)m_scene.CommsManager.UserService).PreloadUserCache(
                new UserProfileData { ID = agent, FirstName = first, SurName = "Tester" + agent.ToString().Substring(0, 8) });
            return agent;
        }

        private InventoryFolderBase Objects { get { return m_system[6]; } }
        private InventoryFolderBase Notecards { get { return m_system[7]; } }
        private InventoryFolderBase Trash { get { return m_system[14]; } }

        private InventoryFolderBase NewFolder(UUID parent, string name, short type = -1)
        {
            InventoryFolderBase folder = InventorySkeleton.NewFolder(m_agent, parent, name, type);
            m_storage.CreateFolder(folder);
            return folder;
        }

        private InventoryItemBase NewItem(UUID owner, UUID folder, string name, uint current = (uint)PermissionMask.All)
        {
            InventoryItemBase item = new InventoryItemBase(UUID.Random(), owner)
            {
                Name = name,
                Description = "",
                Folder = folder,
                CreatorId = owner.ToString(),
                AssetID = UUID.Random(),
                AssetType = (int)AssetType.Notecard,
                InvType = (int)InventoryType.Notecard,
                BasePermissions = (uint)PermissionMask.All,
                CurrentPermissions = current,
                NextPermissions = (uint)PermissionMask.All,
                CreationDate = Util.UnixTimeSinceEpoch(),
            };
            m_storage.CreateItem(item);
            return item;
        }

        private InventoryFolderBase Stored(UUID id) { return m_storage.GetFolderAttributes(id); }
        private InventoryItemBase StoredItem(UUID id) { return m_storage.GetItem(id, UUID.Zero); }

        private static void WaitUntil(Func<bool> condition, string what)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(10);
            while (!condition())
            {
                if (DateTime.UtcNow > deadline)
                    Assert.Fail("Timed out waiting for " + what);
                Thread.Sleep(20);
            }
        }

        /// <summary>Every warning and error logged while the action runs, with the exception each carried.</summary>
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

        /// <summary>The log names each id, and never the exception.</summary>
        private static void AssertLoggedWithIds(string[] lines, params UUID[] ids)
        {
            string all = string.Join("\n", lines);
            foreach (UUID id in ids)
                Assert.That(all, Does.Contain(id.ToString()), "the log names " + id);
            Assert.That(all, Does.Not.Contain("InventoryStorageException"), "the exception is not printed");
            Assert.That(all, Does.Not.Contain(FailingWritesInventoryStorage.FailureMessage));
        }

        // ---- the five folder handlers ----

        [Test]
        public void ACreateFolderTheStoreFailsToWriteAlertsTheViewerAndStoresNothing()
        {
            UUID id = UUID.Random();
            m_failing.FailWrites = true;

            string[] lines = Logged(() =>
                Assert.That(() => m_scene.HandleCreateInventoryFolder(m_client, id, 0xFFFF, "Boxes", Objects.ID), Throws.Nothing));

            Assert.That(m_client.Alerts, Is.EqualTo(s_alert));
            Assert.That(Stored(id), Is.Null);
            AssertLoggedWithIds(lines, id);
        }

        [Test]
        public void AnUpdateOfAFolderTheStoreFailsToWriteAlertsTheViewerAndChangesNothing()
        {
            InventoryFolderBase folder = NewFolder(Objects.ID, "Before");
            m_failing.FailWrites = true;

            string[] lines = Logged(() =>
                Assert.That(() => m_scene.HandleUpdateInventoryFolder(m_client, folder.ID, 0xFFFF, "After", Objects.ID), Throws.Nothing));

            Assert.That(m_client.Alerts, Is.EqualTo(s_alert));
            Assert.That(Stored(folder.ID).Name, Is.EqualTo("Before"));
            AssertLoggedWithIds(lines, folder.ID);
        }

        [Test]
        public void AMoveOfAFolderTheStoreFailsToWriteAlertsTheViewerAndMovesNothing()
        {
            InventoryFolderBase folder = NewFolder(Objects.ID, "Moving");
            int versionBefore = Stored(Objects.ID).Version;
            m_failing.FailWrites = true;

            string[] lines = Logged(() =>
                Assert.That(() => m_scene.HandleMoveInventoryFolder(m_client, folder.ID, Notecards.ID), Throws.Nothing));

            Assert.That(m_client.Alerts, Is.EqualTo(s_alert));
            Assert.That(Stored(folder.ID).ParentID, Is.EqualTo(Objects.ID));
            Assert.That(Stored(Objects.ID).Version, Is.EqualTo(versionBefore));
            AssertLoggedWithIds(lines, folder.ID);
        }

        [Test]
        public void APurgeTheStoreFailsToWriteAlertsTheViewerAndKeepsTheFolderAndWhatIsInIt()
        {
            InventoryFolderBase folder = NewFolder(Trash.ID, "Doomed");
            InventoryItemBase item = NewItem(m_agent, folder.ID, "inside");
            InventoryFolderBase folder2 = NewFolder(Trash.ID, "Doomed too");
            m_failing.FailWrites = true;

            string[] lines = Logged(() =>
            {
                m_scene.HandlePurgeInventoryFolder(m_client, folder.ID);
                m_scene.HandlePurgeInventoryDescendents(m_client, folder2.ID);
                WaitUntil(() => m_client.Alerts.Count >= 2, "the alerts of the two purges");
            });

            Assert.That(m_client.Alerts, Is.EqualTo(new[] { InventoryWriteGuard.AlertText, InventoryWriteGuard.AlertText }));
            Assert.That(Stored(folder.ID), Is.Not.Null);
            Assert.That(StoredItem(item.ID), Is.Not.Null);
            Assert.That(Stored(folder2.ID), Is.Not.Null);
            AssertLoggedWithIds(lines, folder.ID, folder2.ID);
        }

        [Test]
        public void ARefusalIsNotAFailureTheViewerGetsNoAlertAndTheStoreIsNotAsked()
        {
            m_failing.FailWrites = true;

            m_scene.HandleMoveInventoryFolder(m_client, m_root.ID, Objects.ID);        // the rules refuse moving the root

            Assert.That(m_client.Alerts, Is.Empty);
            Assert.That(m_failing.FailedWrites, Is.EqualTo(0));
        }

        // ---- the item handlers ----

        [Test]
        public void AnItemUpdateTheStoreFailsToWriteAlertsTheViewerAndSendsTheStoredItemBack()
        {
            InventoryItemBase item = NewItem(m_agent, Notecards.ID, "Before");
            InventoryItemBase update = (InventoryItemBase)item.Clone();
            update.Name = "After";
            m_failing.FailWrites = true;

            string[] lines = Logged(() =>
                Assert.That(() => m_scene.UpdateInventoryItemAsset(m_client, UUID.Zero, item.ID, update), Throws.Nothing));

            Assert.That(m_client.Alerts, Is.EqualTo(s_alert));
            Assert.That(StoredItem(item.ID).Name, Is.EqualTo("Before"));
            Assert.That(m_client.InventoryItemDetails.Select(i => i.Name), Is.EqualTo(new[] { "Before" }), "the viewer is sent what is stored");
            AssertLoggedWithIds(lines, item.ID);
        }

        [Test]
        public void AnItemMoveTheStoreFailsToWriteAlertsTheViewerAndSendsTheStoredItemBack()
        {
            InventoryItemBase item = NewItem(m_agent, Notecards.ID, "Moving");
            m_failing.FailWrites = true;

            string[] lines = Logged(() =>
            {
                Assert.That(() => m_scene.MoveInventoryItem(m_client, Objects.ID, item.ID, 0, ""), Throws.Nothing);
                Assert.That(() => m_scene.MoveInventoryItem(m_client, Objects.ID, item.ID, 0, "Renamed"), Throws.Nothing);
            });

            Assert.That(m_client.Alerts, Is.EqualTo(new[] { InventoryWriteGuard.AlertText, InventoryWriteGuard.AlertText }));
            Assert.That(StoredItem(item.ID).Folder, Is.EqualTo(Notecards.ID));
            Assert.That(StoredItem(item.ID).Name, Is.EqualTo("Moving"));
            Assert.That(m_client.InventoryItemDetails.Count, Is.EqualTo(2));
            AssertLoggedWithIds(lines, item.ID);
        }

        [Test]
        public void ADeleteOfAnItemTheStoreFailsToWriteAlertsTheViewerAndKeepsTheItem()
        {
            InventoryItemBase item = NewItem(m_agent, Notecards.ID, "Keep me");
            m_failing.FailWrites = true;
            MethodInfo remove = typeof(Scene).GetMethod("RemoveInventoryItem", BindingFlags.Instance | BindingFlags.NonPublic, null,
                new[] { typeof(IClientAPI), typeof(UUID), typeof(bool) }, null);

            string[] lines = Logged(() =>
                Assert.That(() => remove.Invoke(m_scene, new object[] { m_client, item.ID, false }), Throws.Nothing));

            Assert.That(m_client.Alerts, Is.EqualTo(s_alert));
            Assert.That(StoredItem(item.ID), Is.Not.Null);
            AssertLoggedWithIds(lines, item.ID);
        }

        [Test]
        public void AnAddTheStoreFailsToWriteAlertsTheViewerAndSendsNothingAsCreated()
        {
            InventoryItemBase item = new InventoryItemBase(UUID.Random(), m_agent)
            {
                Name = "new", Folder = Notecards.ID, CreatorId = m_agent.ToString(), AssetType = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard,
            };
            m_failing.FailWrites = true;

            string[] lines = Logged(() =>
                Assert.That(() => m_scene.AddInventoryItem(m_client, item), Throws.Nothing));

            Assert.That(m_client.Alerts, Is.EqualTo(s_alert));
            Assert.That(m_client.InventoryItemUpdates, Is.Empty);
            Assert.That(StoredItem(item.ID), Is.Null);
            AssertLoggedWithIds(lines, item.ID);
        }

        [Test]
        public void ACopyTheStoreFailsToWriteAlertsTheViewerAndMakesNoCopy()
        {
            InventoryItemBase item = NewItem(m_agent, Notecards.ID, "Original");
            m_failing.FailWrites = true;

            Assert.That(() => m_scene.CopyInventoryItem(m_client, 0, m_agent, item.ID, Objects.ID, "Copy"), Throws.Nothing);

            Assert.That(m_client.Alerts, Is.EqualTo(s_alert));
            Assert.That(m_client.InventoryItemUpdates, Is.Empty);
            Assert.That(m_storage.GetItemsInFolders(new[] { Objects.ID }), Is.Empty);
        }

        [Test]
        public void GesturesTheStoreFailsToWriteAlertTheViewerAndStopAtTheFirst()
        {
            InventoryItemBase gesture = NewItem(m_agent, m_system[21].ID, "wave");
            m_failing.FailWrites = true;
            GesturesModule module = new GesturesModule();

            Assert.That(() => module.ActivateGestures(m_client, new List<UUID> { gesture.ID }), Throws.Nothing);
            Assert.That(() => module.DeactivateGesture(m_client, new List<UUID> { gesture.ID }), Throws.Nothing);

            Assert.That(m_client.Alerts, Is.EqualTo(new[] { InventoryWriteGuard.AlertText, InventoryWriteGuard.AlertText }));
            Assert.That(StoredItem(gesture.ID).Flags & 1, Is.EqualTo(0u));
        }

        [Test]
        public void DecliningAnOfferTheStoreFailsToWriteAlertsTheViewerWithItsOwnText()
        {
            InventoryItemBase item = NewItem(m_agent, Notecards.ID, "Offered");
            m_failing.FailWrites = true;
            GridInstantMessage im = new GridInstantMessage { imSessionID = item.ID.Guid };
            MethodInfo decline = typeof(InventoryTransferModule).GetMethod("TaskInventoryOfferDecline", BindingFlags.Instance | BindingFlags.NonPublic);

            Assert.That(() => decline.Invoke(new InventoryTransferModule(), new object[] { m_client, m_scene, im }), Throws.Nothing);

            Assert.That(m_client.Alerts, Is.EqualTo(new[] { "Unable to decline received inventory." }));
            Assert.That(StoredItem(item.ID).Folder, Is.EqualTo(Notecards.ID));
        }

        // ---- gives and sequences ----

        private sealed class NoBypass : IDisposable
        {
            private readonly Scene m_scene;
            private readonly BypassPermissionsHandler m_handler = () => false;
            public NoBypass(Scene scene) { m_scene = scene; m_scene.Permissions.OnBypassPermissions += m_handler; }
            public void Dispose() { m_scene.Permissions.OnBypassPermissions -= m_handler; }
        }

        private int ItemsOf(UUID agent)
        {
            return m_storage.GetItemsInFolders(m_storage.GetAllFolders(agent).Select(f => f.ID)).Count;
        }

        [Test]
        public void ANoCopyItemWhoseOriginalCannotBeDeletedIsNotGivenAndOnlyTheSenderHasIt()
        {
            UUID recipient = NewAgent("Recipient");
            InventoryItemBase item = NewItem(m_agent, Notecards.ID, "No copy", (uint)(PermissionMask.Transfer | PermissionMask.Modify));
            int purges = 0;
            m_failing.FailOnly = write => write == "PurgeItem" && Interlocked.Increment(ref purges) == 1;   // the sender's delete fails, the clean-up works

            InventoryItemBase given = null;
            using (new NoBypass(m_scene))
            {
                Logged(() => Assert.That(() => given = m_scene.GiveInventoryItem(recipient, m_agent, item.ID), Throws.Nothing));
            }

            Assert.That(given, Is.Null, "the give failed");
            Assert.That(StoredItem(item.ID), Is.Not.Null, "the sender still has the item");
            Assert.That(ItemsOf(recipient), Is.EqualTo(0), "the recipient's copy was taken back");
        }

        [Test]
        public void IfTheCopyCannotBeTakenBackEitherOneLineNamesBothItemsAndBothAgents()
        {
            UUID recipient = NewAgent("Recipient");
            InventoryItemBase item = NewItem(m_agent, Notecards.ID, "No copy", (uint)(PermissionMask.Transfer | PermissionMask.Modify));
            m_failing.FailOnly = write => write == "PurgeItem";

            string[] lines;
            using (new NoBypass(m_scene))
            {
                lines = Logged(() => Assert.That(() => m_scene.GiveInventoryItem(recipient, m_agent, item.ID), Throws.Nothing));
            }

            List<InventoryItemBase> theirs = m_storage.GetItemsInFolders(m_storage.GetAllFolders(recipient).Select(f => f.ID));
            Assert.That(theirs.Count, Is.EqualTo(1), "the copy is still there");
            string[] duplicate = lines.Where(l => l.Contains("possible duplicate of a no-copy item")).ToArray();
            Assert.That(duplicate.Length, Is.EqualTo(1), string.Join("\n", lines));
            AssertLoggedWithIds(duplicate, item.ID, theirs[0].ID, m_agent, recipient);
        }

        [Test]
        public void AGivenItemTheRecipientsStoreFailsToWriteIsNotGivenAndTheSenderKeepsIt()
        {
            UUID recipient = NewAgent("Recipient");
            InventoryItemBase item = NewItem(m_agent, Notecards.ID, "Copyable");
            m_failing.FailOnly = write => write == "CreateItem";

            InventoryItemBase given = new InventoryItemBase();
            Assert.That(() => given = m_scene.GiveInventoryItem(recipient, m_agent, item.ID), Throws.Nothing);

            Assert.That(given, Is.Null);
            Assert.That(StoredItem(item.ID), Is.Not.Null);
            Assert.That(ItemsOf(recipient), Is.EqualTo(0));
        }

        [Test]
        public void AGroupNoticeAttachmentTheRecipientsStoreFailsToWriteIsNotDelivered()
        {
            InventoryItemBase groupItem = new InventoryItemBase(UUID.Random(), UUID.Random())
            {
                Name = "Notice attachment", Description = "", CreatorId = m_agent.ToString(), AssetID = UUID.Random(),
                AssetType = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard,
                BasePermissions = (uint)PermissionMask.All, CurrentPermissions = (uint)PermissionMask.All, NextPermissions = (uint)PermissionMask.All,
            };
            m_failing.FailWrites = true;

            InventoryItemBase delivered = new InventoryItemBase();
            Assert.That(() => delivered = m_scene.CheckDeliverGroupItem(groupItem, m_agent, groupItem.Owner, null), Throws.Nothing);

            Assert.That(delivered, Is.Null, "the module answers a null with 'Attachment not saved - delivery failed.'");
            Assert.That(ItemsOf(m_agent), Is.EqualTo(0));
        }

        [Test]
        public void GivingAFolderTheRecipientsStoreFailsToCreateIsNotGivenAndDoesNotThrow()
        {
            UUID recipient = NewAgent("Recipient");
            InventoryFolderBase folder = NewFolder(Objects.ID, "A gift");
            NewItem(m_agent, folder.ID, "inside");
            m_failing.FailWrites = true;

            InventoryFolderBase given = new InventoryFolderBase();
            Assert.That(() => given = m_scene.GiveInventoryFolder(recipient, m_agent, folder.ID, UUID.Zero), Throws.Nothing);

            Assert.That(given, Is.Null);
            Assert.That(ItemsOf(recipient), Is.EqualTo(0));
            Assert.That(m_storage.GetAllFolders(recipient).Count, Is.EqualTo(m_storage.GetAllFolders(recipient).Count(f => f.ParentID != UUID.Zero || f.Type == 8)), "no folder of the gift was created");
        }

        [Test]
        public void ABuyOfACopyTheStoreFailsToWriteIsRefusedBeforeAnyChargeAndTheBuyerIsTold()
        {
            SceneObjectPart part = new SceneObjectPart(UUID.Random(), PrimitiveBaseShape.CreateBox(), new Vector3(10, 10, 10), Quaternion.Identity, Vector3.Zero, false) { Name = "for sale" };
            part.ObjectSaleType = (byte)SaleType.Copy;
            m_scene.AddNewSceneObject(new SceneObjectGroup(part), false);
            m_failing.FailWrites = true;

            bool bought = true;
            Assert.That(() => bought = m_scene.PerformObjectBuy(m_client, Objects.ID, part.LocalId, 2), Throws.Nothing);

            Assert.That(bought, Is.False, "AvatarCurrency charges only after PerformObjectBuy answers true");
            Assert.That(ItemsOf(m_agent), Is.EqualTo(0));
            Assert.That(m_client.InventoryItemUpdates, Is.Empty);
        }

        [Test]
        public void ABuyOfContentsTheStoreFailsToWriteIsRefusedBeforeAnyChargeAndTheBuyerIsTold()
        {
            // Review of brief 36, A1: AvatarCurrency charges after PerformObjectBuy answers true; case 3 ignored a UUID.Zero.
            TaskInventoryItem taskItem;
            SceneObjectPart part = PartWithAnItem(UUID.Random(), out taskItem, (uint)(PermissionMask.Transfer | PermissionMask.Copy));
            m_failing.FailWrites = true;

            bool bought = true;
            Assert.That(() => bought = m_scene.PerformObjectBuy(m_client, Objects.ID, part.LocalId, 3), Throws.Nothing);

            Assert.That(bought, Is.False, "no charge follows a false");
            Assert.That(m_client.Alerts.Any(a => a.StartsWith("Purchase failed")), Is.True, string.Join(" | ", m_client.Alerts));
            Assert.That(part.Inventory.GetInventoryItem(taskItem.ItemID), Is.Not.Null);
        }

        // ---- takes and returns that the store cannot write (review of brief 36, A4) ----

        private SceneObjectGroup NewObjectInScene(UUID owner, string name)
        {
            SceneObjectPart part = new SceneObjectPart(owner, PrimitiveBaseShape.CreateBox(), new Vector3(10, 10, 10), Quaternion.Identity, Vector3.Zero, false) { Name = name };
            SceneObjectGroup group = new SceneObjectGroup(part);
            m_scene.AddNewSceneObject(group, false);
            return group;
        }

        /// <summary>Runs what the deleter's timer runs: the queued stores, then the deletes of what was stored.</summary>
        private void RunTheDeleter()
        {
            object deleter = typeof(Scene).GetField("m_asyncSceneObjectDeleter", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(m_scene);
            MethodInfo run = deleter.GetType().GetMethod("InventoryDeQueueAndDelete");
            while ((bool)run.Invoke(deleter, null))
            {
            }
        }

        [Test]
        public void ATakeTheStoreFailsToWriteLeavesTheObjectVisibleInTheSceneAndATakeWorksOnceTheStoreDoes()
        {
            SceneObjectGroup group = NewObjectInScene(m_agent, "takeme");
            m_failing.FailWrites = true;

            m_scene.DeRezObjects(m_client, new List<uint> { group.LocalId }, UUID.Zero, DeRezAction.Take, Objects.ID);
            RunTheDeleter();

            Assert.That(group.IsDeleted, Is.False, "the viewers were told the object is gone and it is not");
            Assert.That(group.IsBeingDerezzed, Is.False, "a retry is not refused");
            Assert.That(m_scene.GetSceneObjectPart(group.LocalId), Is.Not.Null);
            Assert.That(m_client.Alerts, Is.EqualTo(s_alert), "one alert for the request");
            Assert.That(m_storage.GetItemsInFolders(new[] { Objects.ID }), Is.Empty);

            m_failing.FailWrites = false;
            Assert.That(m_scene.DeRezObjects(m_client, new List<uint> { group.LocalId }, UUID.Zero, DeRezAction.Take, Objects.ID), Is.EqualTo(1), "the retry is accepted");
            RunTheDeleter();
            Assert.That(m_scene.GetSceneObjectPart(group.LocalId), Is.Null, "and takes the object");
            Assert.That(m_storage.GetItemsInFolders(new[] { Objects.ID }).Count, Is.EqualTo(1));
        }

        [Test]
        public void AReturnOfTwoObjectsWhoseSecondCopyCannotBeStoredDeletesOnlyTheFirstAndAlertsOnce()
        {
            // Per object: a copy that was stored is deleted from the scene; one that was not is restored. A no-copy object is
            // never in the scene and in inventory at once.
            SceneObjectGroup first = NewObjectInScene(m_agent, "first");
            SceneObjectGroup second = NewObjectInScene(m_agent, "second");
            int creates = 0;
            m_failing.FailOnly = write => write == "CreateItem" && Interlocked.Increment(ref creates) == 2;

            m_scene.DeRezObjects(m_client, new List<uint> { first.LocalId, second.LocalId }, UUID.Zero, DeRezAction.Return, UUID.Zero);
            RunTheDeleter();

            Assert.That(m_scene.GetSceneObjectPart(first.LocalId), Is.Null, "the object whose copy was stored is gone");
            Assert.That(second.IsDeleted, Is.False);
            Assert.That(second.IsBeingDerezzed, Is.False);
            Assert.That(m_scene.GetSceneObjectPart(second.LocalId), Is.Not.Null, "the other is still there");
            Assert.That(m_storage.GetItemsInFolders(new[] { m_system[16].ID }).Count, Is.EqualTo(1), "one copy in Lost And Found");
            Assert.That(m_client.Alerts, Is.EqualTo(s_alert), "one alert for the request");
        }

        [Test]
        public void AGiveWhoseWriteTheStoreFailsToCompleteTellsTheCallerWhichSoItCanAlertOnceWithTheRightText()
        {
            // Review of brief 36, A8: the module answered a failed give with a second, wrong alert ("Can't find item to give").
            UUID recipient = NewAgent("Recipient");
            InventoryItemBase item = NewItem(m_agent, Notecards.ID, "Copyable");
            InventoryFolderBase folder = NewFolder(Objects.ID, "A gift");
            NewItem(m_agent, folder.ID, "one");
            NewItem(m_agent, folder.ID, "two");
            m_failing.FailOnly = write => write == "CreateItem";

            Scene.GiveOutcome itemOutcome = new Scene.GiveOutcome();
            Assert.That(m_scene.GiveInventoryItem(recipient, m_agent, item.ID, itemOutcome), Is.Null);
            Assert.That(itemOutcome.StoreFailed, Is.True);

            Scene.GiveOutcome folderOutcome = new Scene.GiveOutcome();
            InventoryFolderBase given = m_scene.GiveInventoryFolder(recipient, m_agent, folder.ID, UUID.Zero, folderOutcome);
            Assert.That(folderOutcome.StoreFailed, Is.True, "the items of the folder failed to be given");
            Assert.That(given, Is.Not.Null, "the folder itself was made");

            Scene.GiveOutcome refused = new Scene.GiveOutcome();
            Assert.That(m_scene.GiveInventoryItem(recipient, m_agent, UUID.Random(), refused), Is.Null, "an item that is not there");
            Assert.That(refused.StoreFailed, Is.False, "a refusal is not a store failure");
        }

        [Test]
        public void AnAttachmentWhoseItemTheStoreFailsToWriteIsNotWornWithAnItemIdThatHasNoItem()
        {
            SceneObjectGroup group = NewObjectInScene(m_agent, "hat");
            m_failing.FailWrites = true;

            UUID itemId = UUID.Random();
            UUID asset = UUID.Random();
            Assert.That(() => asset = m_scene.AttachObjectAssetStore(m_client, group, m_agent, Objects.ID, out itemId), Throws.Nothing);

            Assert.That(asset, Is.EqualTo(UUID.Zero));
            Assert.That(group.GetFromItemID(), Is.EqualTo(UUID.Zero), "no item id on an object whose item was never stored");
            Assert.That(m_client.Alerts, Is.EqualTo(s_alert));
        }

        [Test]
        public void SeveralItemMovesOfOneRequestAlertOnce()
        {
            InventoryItemBase a = NewItem(m_agent, Notecards.ID, "a");
            InventoryItemBase b = NewItem(m_agent, Notecards.ID, "b");
            m_failing.FailWrites = true;

            using (InventoryWriteGuard.OneAlertPerRequest(m_client))
            {
                m_scene.MoveInventoryItem(m_client, Objects.ID, a.ID, 0, "");
                m_scene.MoveInventoryItem(m_client, Objects.ID, b.ID, 0, "");
            }

            Assert.That(m_client.Alerts, Is.EqualTo(s_alert));
        }

        // ---- the deleter's other failures (final review of brief 36, items 2 and 3) ----

        /// <summary>A group a test can make fail at each step the deleter takes.</summary>
        private sealed class PoisonedGroup : SceneObjectGroup
        {
            public bool ThrowOnName, ThrowOnRestore, ThrowOnDelete;
            private int m_deletes;

            public PoisonedGroup(SceneObjectPart part) : base(part) { }

            public override string Name
            {
                get { if (ThrowOnName) throw new InvalidOperationException("poisoned (test)"); return base.Name; }
                set { base.Name = value; }
            }

            public override void RestoreAfterFailedDerez()
            {
                if (ThrowOnRestore) throw new InvalidOperationException("poisoned (test)");
                base.RestoreAfterFailedDerez();
            }

            public override void DeleteGroup(bool silent, bool fromCrossing)
            {
                // The first call is the deleter hiding the object from the viewers; the second is the real delete.
                bool secondOrLater = m_deletes++ >= 1;
                if (ThrowOnDelete && secondOrLater) throw new InvalidOperationException("poisoned (test)");
                base.DeleteGroup(silent, fromCrossing);
            }
        }

        private PoisonedGroup NewPoisonedObject(string name)
        {
            SceneObjectPart part = new SceneObjectPart(m_agent, PrimitiveBaseShape.CreateBox(), new Vector3(10, 10, 10), Quaternion.Identity, Vector3.Zero, false) { Name = name };
            PoisonedGroup group = new PoisonedGroup(part);
            m_scene.AddNewSceneObject(group, false);
            return group;
        }

        private void ReturnObjects(params SceneObjectGroup[] groups)
        {
            m_scene.DeRezObjects(m_client, groups.Select(g => g.LocalId).ToList(), UUID.Zero, DeRezAction.Return, UUID.Zero);
        }

        [Test]
        public void ATakeThatIsRefusedBecauseTheAccountHasNoRootAlertsOnceAndTheObjectComesBack()
        {
            // Final review of brief 36, item 6d: a refusal (no root folder to take into) alerted nobody: the object vanished and
            // reappeared with no message.
            SceneObjectGroup group = NewObjectInScene(m_agent, "nowhere to go");
            InventoryAccountTests.Execute("DELETE FROM inventoryfolders WHERE agentID = @a", ("@a", m_agent.ToString()));
            m_scene.DeRezObjects(m_client, new List<uint> { group.LocalId }, UUID.Zero, DeRezAction.Take, UUID.Zero);

            Logged(() => RunTheDeleter());

            Assert.That(group.IsDeleted, Is.False);
            Assert.That(m_scene.GetSceneObjectPart(group.LocalId), Is.Not.Null);
            Assert.That(m_client.Alerts, Is.EqualTo(s_alert));
        }

        [Test]
        public void AFailureOutsideTheUnitsPutsEveryObjectBackAndLogsAtError()
        {
            PoisonedGroup first = NewPoisonedObject("first");
            SceneObjectGroup second = NewObjectInScene(m_agent, "second");
            ReturnObjects(first, second);
            first.ThrowOnName = true;     // StoreToInventory lists the names before it stores anything

            string[] lines = Logged(() => RunTheDeleter());

            Assert.That(first.IsDeleted, Is.False);
            Assert.That(second.IsDeleted, Is.False, "nothing is left invisible but in the scene");
            Assert.That(m_scene.GetSceneObjectPart(first.LocalId), Is.Not.Null);
            Assert.That(m_scene.GetSceneObjectPart(second.LocalId), Is.Not.Null);
            Assert.That(m_storage.GetItemsInFolders(new[] { m_system[16].ID }), Is.Empty, "and nothing was stored");
            Assert.That(lines.Any(l => l.Contains(first.UUID.ToString()) && l.Contains(second.UUID.ToString())), Is.True, "an error line with the ids: " + string.Join("\n", lines));
            Assert.That(m_client.Alerts, Is.EqualTo(s_alert));
        }

        [Test]
        public void ARestoreThatThrowsOnTheFirstObjectDoesNotStopTheRestoreOfTheOthers()
        {
            PoisonedGroup first = NewPoisonedObject("first");
            SceneObjectGroup second = NewObjectInScene(m_agent, "second");
            m_failing.FailWrites = true;
            ReturnObjects(first, second);
            first.ThrowOnRestore = true;

            RunTheDeleter();

            Assert.That(second.IsDeleted, Is.False);
            Assert.That(second.IsBeingDerezzed, Is.False);
        }

        [Test]
        public void ADeleteThatThrowsOnAStoredObjectDoesNotLeaveTheOthersStoredAndUndeleted()
        {
            // The two poisoned objects bracket the healthy one, so whichever order the stored list has, a delete that throws
            // comes before it.
            PoisonedGroup first = NewPoisonedObject("first");
            SceneObjectGroup middle = NewObjectInScene(m_agent, "middle");
            PoisonedGroup last = NewPoisonedObject("last");
            ReturnObjects(first, middle, last);
            first.ThrowOnDelete = true;
            last.ThrowOnDelete = true;

            Logged(() => RunTheDeleter());

            Assert.That(m_storage.GetItemsInFolders(new[] { m_system[16].ID }).Count, Is.EqualTo(3), "all three copies were stored");
            Assert.That(m_scene.GetSceneObjectPart(middle.LocalId), Is.Null, "so the healthy object is gone from the scene");
        }

        [Test]
        public void AnObjectAnotherPathRemovedWhileItWasHiddenIsNotResurrected()
        {
            // llDie, an estate return or a god delete running while the take is queued: the group is already out of the scene.
            SceneObjectGroup group = NewObjectInScene(m_agent, "doomed");
            m_failing.FailWrites = true;
            m_scene.DeRezObjects(m_client, new List<uint> { group.LocalId }, UUID.Zero, DeRezAction.Take, Objects.ID);
            m_scene.DeleteSceneObject(group, true);

            Logged(() => RunTheDeleter());

            Assert.That(group.IsDeleted, Is.True, "a removed object stays removed");
            Assert.That(m_scene.GetSceneObjectPart(group.LocalId), Is.Null);
        }

        [Test]
        public void ASecondDeleteOfAHiddenGroupDoesNotForgetThatItWasOnTheBackupList()
        {
            SceneObjectGroup group = NewObjectInScene(m_agent, "persisted");
            FieldInfo backedUp = typeof(SceneObjectGroup).GetField("m_isBackedUp", BindingFlags.Instance | BindingFlags.NonPublic);
            backedUp.SetValue(group, true);

            group.DeleteGroup(false);       // the deleter hides it
            group.DeleteGroup(true);        // another path deletes it too: the group was no longer on the backup list by then
            group.RestoreAfterFailedDerez();

            Assert.That((bool)backedUp.GetValue(group), Is.True, "the state of the first delete is the one restored");
        }

        // ---- scripts and bots ----

        private SceneObjectPart PartWithAnItem(UUID owner, out TaskInventoryItem taskItem, uint current = (uint)(PermissionMask.Transfer | PermissionMask.Modify))
        {
            SceneObjectPart part = new SceneObjectPart(owner, PrimitiveBaseShape.CreateBox(), new Vector3(10, 10, 10), Quaternion.Identity, Vector3.Zero, false) { Name = "box" };
            m_scene.AddNewSceneObject(new SceneObjectGroup(part), false);
            taskItem = new TaskInventoryItem
            {
                ItemID = UUID.Random(), Name = "contents", Description = "", OwnerID = owner, CreatorID = owner, AssetID = UUID.Random(),
                Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, ParentPartID = part.UUID,
                BasePermissions = (uint)PermissionMask.All, CurrentPermissions = current, NextPermissions = (uint)PermissionMask.All,
            };
            part.Inventory.AddInventoryItem(taskItem, false, true);
            return part;
        }

        [Test]
        public void AScriptMovingATaskItemTheStoreFailsToWriteGetsNullAndTheNoCopyItemStaysInThePrim()
        {
            TaskInventoryItem taskItem;
            SceneObjectPart part = PartWithAnItem(m_agent, out taskItem);
            m_failing.FailWrites = true;

            string reason = null;
            InventoryItemBase moved = new InventoryItemBase();
            string[] lines = Logged(() =>
                Assert.That(() => moved = m_scene.MoveTaskInventoryItem(m_agent, m_client, Objects.ID, part, taskItem.ItemID, true, out reason), Throws.Nothing));

            Assert.That(moved, Is.Null);
            Assert.That(reason, Is.EqualTo("user"));
            Assert.That(part.Inventory.GetInventoryItem(taskItem.ItemID), Is.Not.Null, "the item was not removed from the prim");
            Assert.That(ItemsOf(m_agent), Is.EqualTo(0));
            AssertLoggedWithIds(lines, m_agent, taskItem.ItemID);
        }

        [Test]
        public void AScriptGiveToAnAgentWhoseInventoryCannotBeResolvedKeepsTheNoCopyItemInThePrimAndStoresNothing()
        {
            // Final review of brief 36, item 6a: AddInventoryItem returned silently for an agent it could not resolve, the guard
            // reported success, and the no-copy item was removed from the prim with nothing stored.
            TaskInventoryItem taskItem;
            SceneObjectPart part = PartWithAnItem(m_agent, out taskItem);
            UUID nobody = UUID.Random();

            string reason = null;
            InventoryItemBase moved = new InventoryItemBase();
            Logged(() => moved = m_scene.MoveTaskInventoryItem(nobody, m_client, Objects.ID, part, taskItem.ItemID, true, out reason));

            Assert.That(moved, Is.Null);
            Assert.That(reason, Is.EqualTo("user"));
            Assert.That(part.Inventory.GetInventoryItem(taskItem.ItemID), Is.Not.Null, "the item stayed in the prim");
        }

        [Test]
        public void AScriptGivingAFolderOfItemsTheStoreFailsToWriteGetsZeroAndTheReasonUser()
        {
            TaskInventoryItem taskItem;
            SceneObjectPart part = PartWithAnItem(m_agent, out taskItem);
            m_failing.FailWrites = true;

            string reason = null;
            UUID folder = UUID.Random();
            Assert.That(() => folder = m_scene.MoveTaskInventoryItems(m_agent, "gift", part, new List<UUID> { taskItem.ItemID }, out reason), Throws.Nothing);

            Assert.That(folder, Is.EqualTo(UUID.Zero));
            Assert.That(reason, Is.EqualTo("user"));
            Assert.That(part.Inventory.GetInventoryItem(taskItem.ItemID), Is.Not.Null);
        }

        // ---- uploads ----

        /// <summary>A viewer whose inventory writes run on another thread, as the simulator's write pool runs them.</summary>
        private sealed class ThreadedWriteClient : MockClientAPI
        {
            public override void HandleWithInventoryWriteThread(Action toHandle)
            {
                // The pool logs what a work item throws and never rethrows it.
                new Thread(() => { try { toHandle(); } catch (Exception) { } }) { IsBackground = true }.Start();
            }
        }

        [Test]
        public void ATransactionUpdateTheStoreFailsToWriteReleasesTheThreadThatWaitsForItAndAlertsTheViewer()
        {
            // AgentAssetTransactions.RequestUpdateInventoryItem queues the write on the inventory write pool and waits for it with
            // no timeout: a write that threw before it signalled left the waiting thread there for ever. The timeout is this test's.
            InventoryItemBase item = NewItem(m_agent, Notecards.ID, "Script");
            ThreadedWriteClient client = new ThreadedWriteClient { AgentId = m_agent };
            AssetTransactionModule module = new AssetTransactionModule();
            typeof(AssetTransactionModule).GetField("m_scene", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(module, m_scene);
            AgentAssetTransactions transactions = new AgentAssetTransactions(m_agent, module);
            UUID transactionId = UUID.Random();
            AssetXferUploader uploader = transactions.RequestXferUploader(transactionId);
            uploader.Initialize(client, UUID.Combine(transactionId, client.SecureSessionId), transactionId, (sbyte)AssetType.Notecard, new byte[] { 1, 2, 3, 4 }, false, false);
            InventoryItemBase update = (InventoryItemBase)item.Clone();
            m_failing.FailWrites = true;

            System.Threading.Tasks.Task<bool> call = System.Threading.Tasks.Task.Run(() => transactions.RequestUpdateInventoryItem(client, transactionId, update));

            Assert.That(call.Wait(TimeSpan.FromSeconds(10)), Is.True, "the thread that waits for the write was never released");
            Assert.That(client.Alerts, Is.EqualTo(s_alert));
            Assert.That(StoredItem(item.ID).AssetID, Is.EqualTo(item.AssetID), "the asset of the item is as it was");
        }

        [Test]
        public void AnUploadedItemTheStoreFailsToWriteIsNotChargedForAndTheViewerIsTold()
        {
            // The charge follows the add in AssetXferUploader.DoCreateItem: a failed add means no charge.
            m_failing.FailWrites = true;
            MockClientAPI client = new MockClientAPI { AgentId = m_agent };
            AssetTransactionModule module = new AssetTransactionModule();
            typeof(AssetTransactionModule).GetField("m_scene", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(module, m_scene);
            AgentAssetTransactions transactions = new AgentAssetTransactions(m_agent, module);
            UUID transactionId = UUID.Random();
            AssetXferUploader uploader = transactions.RequestXferUploader(transactionId);
            uploader.Initialize(client, UUID.Combine(transactionId, client.SecureSessionId), transactionId, (sbyte)AssetType.Notecard, new byte[] { 1, 2, 3, 4 }, false, false);

            Assert.That(() => uploader.RequestCreateInventoryItem(client, transactionId, Notecards.ID, 0, "d", "uploaded", (sbyte)InventoryType.Notecard, (sbyte)AssetType.Notecard, 0, (uint)PermissionMask.All), Throws.Nothing);

            Assert.That(client.Alerts, Is.EqualTo(s_alert));
            Assert.That(client.InventoryItemUpdates, Is.Empty);
            Assert.That(m_storage.GetItemsInFolders(new[] { Notecards.ID }), Is.Empty);
            Assert.That(m_money.Charges, Is.EqualTo(0), "the charge follows the add");
        }

        /// <summary>The LLSD a viewer sends for a mesh upload: one mesh, one texture, one prim.</summary>
        private static byte[] MeshUploadRequest()
        {
            OSDMap face = new OSDMap
            {
                ["image"] = OSD.FromInteger(0), ["imagerot"] = OSD.FromInteger(0), ["offsets"] = OSD.FromReal(0), ["offsett"] = OSD.FromReal(0),
                ["scales"] = OSD.FromReal(1), ["scalet"] = OSD.FromReal(1), ["fullbright"] = OSD.FromBoolean(false), ["diffuse_color"] = OSD.FromColor4(Color4.White),
            };
            OSDMap instance = new OSDMap
            {
                ["face_list"] = new OSDArray { face }, ["scale"] = OSD.FromVector3(new Vector3(1, 1, 1)), ["position"] = OSD.FromVector3(new Vector3(10, 10, 10)),
                ["rotation"] = OSD.FromQuaternion(Quaternion.Identity),
            };
            OSDMap request = new OSDMap
            {
                ["instance_list"] = new OSDArray { instance },
                ["mesh_list"] = new OSDArray { OSD.FromBinary(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }) },
                ["texture_list"] = new OSDArray { OSD.FromBinary(new byte[] { 9, 9, 9, 9 }) },
            };
            return OSDParser.SerializeLLSDXmlBytes(request);
        }

        private sealed class RefusingAssetServer : Chattel.IAssetServer
        {
            public Chattel.Stratus.StratusAsset RequestAssetSync(Guid assetID) { return null; }
            private int m_stored;
            /// <summary>The first <c>Accept</c> writes work, then every one fails.</summary>
            public int Accept = 0;
            public void StoreAssetSync(Chattel.Stratus.StratusAsset asset)
            {
                if (m_stored++ >= Accept)
                    throw new InvalidOperationException("the asset server is down (test)");
            }
            public void Dispose() { }
        }

        private void MeshUpload(UUID item, UUID folder, bool assetStoreFails = false, int acceptedWrites = 0)
        {
            Type handlerType = typeof(Halcyon.Region.CoreModules.Capabilities.InventoryCapsModule).GetNestedType("InventoryCapsHandler", BindingFlags.NonPublic);
            Halcyon.Framework.Communications.Capabilities.Caps caps = new Halcyon.Framework.Communications.Capabilities.Caps(m_scene.CommsManager.HttpServer, "/caps/", m_agent, "test");
            object handler = Activator.CreateInstance(handlerType, new object[] { m_scene, m_agent, caps });
            if (assetStoreFails)
            {
                // An asset store whose upstream server refuses every write: AddAsset throws AssetServerException.
                Halcyon.Framework.AssetStore broken = new Halcyon.Framework.AssetStore(new Chattel.ChattelConfiguration((string)null, new RefusingAssetServer { Accept = acceptedWrites }));
                    handlerType.GetField("m_assetCache", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(handler, broken);
            }
            try
            {
                handlerType.GetMethod("UploadCompleteHandler").Invoke(handler, new object[]
                {
                    "uploaded mesh", "d", UUID.Random(), item, folder, MeshUploadRequest(), "object", "", PermissionMask.All, PermissionMask.None, PermissionMask.None,
                });
            }
            catch (TargetInvocationException e) when (e.InnerException is AssetServerException || e.InnerException is Halcyon.Framework.AssetServerException)
            {
                // The upload failed on the asset service: what the caps layer does with it is not this test's business.
            }
        }

        [Test]
        public void AMeshUploadWhoseItemTheStoreFailsToWriteIsNotChargedFor()
        {
            // Review of brief 36 (final), item 1: the mesh charge was applied inside ObjectUploadComplete, before the item.
            UUID item = UUID.Random();
            m_failing.FailWrites = true;

            Assert.That(() => MeshUpload(item, Objects.ID), Throws.Nothing);

            Assert.That(m_money.MeshCharges, Is.EqualTo(0));
            Assert.That(m_money.Charges, Is.EqualTo(0));
            Assert.That(StoredItem(item), Is.Null);
        }

        [Test]
        public void AMeshUploadWhoseAssetCannotBeStoredIsNotChargedFor()
        {
            UUID item = UUID.Random();

            // The texture and the mesh are stored (two writes), the whole object's asset is refused: the last of the three writes.
            MeshUpload(item, Objects.ID, assetStoreFails: true, acceptedWrites: 2);

            Assert.That(m_money.MeshCharges, Is.EqualTo(0));
            Assert.That(StoredItem(item), Is.Null);
        }

        [Test]
        public void AMeshUploadThatWorksIsChargedForExactlyOnceAfterTheItemWithTheRightCounts()
        {
            UUID item = UUID.Random();

            MeshUpload(item, Objects.ID);

            Assert.That(StoredItem(item), Is.Not.Null);
            Assert.That(m_money.MeshCharges, Is.EqualTo(1));
            Assert.That(m_money.MeshCount, Is.EqualTo(1));
            Assert.That(m_money.TextureCount, Is.EqualTo(1));
            Assert.That(m_money.MeshAmount, Is.EqualTo(30));
        }

        private void CapsUpload(UUID item, UUID folder)
        {
            Type handlerType = typeof(Halcyon.Region.CoreModules.Capabilities.InventoryCapsModule).GetNestedType("InventoryCapsHandler", BindingFlags.NonPublic);
            Halcyon.Framework.Communications.Capabilities.Caps caps = new Halcyon.Framework.Communications.Capabilities.Caps(m_scene.CommsManager.HttpServer, "/caps/", m_agent, "test");
            object handler = Activator.CreateInstance(handlerType, new object[] { m_scene, m_agent, caps });
            handlerType.GetMethod("UploadCompleteHandler").Invoke(handler, new object[]
            {
                "uploaded sound", "d", UUID.Random(), item, folder, new byte[] { 1, 2, 3, 4 }, "sound", "", PermissionMask.All, PermissionMask.None, PermissionMask.None,
            });
        }

        [Test]
        public void ACapsUploadWhoseItemTheStoreFailsToWriteIsNotChargedFor()
        {
            // Review of brief 36, A5: a failed add must not cost money.
            UUID item = UUID.Random();
            m_failing.FailWrites = true;

            Assert.That(() => CapsUpload(item, Notecards.ID), Throws.Nothing);

            Assert.That(m_money.Charges, Is.EqualTo(0));
            Assert.That(StoredItem(item), Is.Null);
        }

        [Test]
        public void ACapsUploadThatWorksIsChargedForOnceAfterTheAdd()
        {
            UUID item = UUID.Random();

            Assert.That(() => CapsUpload(item, Notecards.ID), Throws.Nothing);

            Assert.That(StoredItem(item), Is.Not.Null);
            Assert.That(m_money.Charges, Is.EqualTo(1));
        }

        // ---- the archive loader ----

        [Test]
        public void TheArchiveLoaderStopsWhenTheStoreFailsToCreateAFolder()
        {
            CachedUserInfo user = m_scene.CommsManager.UserService.GetUserDetails(m_agent);
            InventoryArchiveReadRequest request = new InventoryArchiveReadRequest(user, "/", (System.IO.Stream)null, m_scene.CommsManager);
            InventoryFolderImpl destination = new InventoryFolderImpl { ID = Objects.ID, Owner = m_agent, Name = "Objects" };
            Dictionary<string, InventoryFolderImpl> created = new Dictionary<string, InventoryFolderImpl>();
            List<InventoryNodeBase> loaded = new List<InventoryNodeBase>();
            int foldersBefore = m_storage.GetAllFolders(m_agent).Count;
            m_failing.FailWrites = true;

            InventoryFolderImpl result = null;
            Assert.That(() => result = request.ReplicateArchivePathToUserInventory("inventory/A__1/B__2/", true, destination, created, loaded), Throws.Nothing);

            Assert.That(result, Is.Null);
            Assert.That(loaded, Is.Empty);
            Assert.That(m_storage.GetAllFolders(m_agent).Count, Is.EqualTo(foldersBefore), "nothing was created");
        }

        // ---- accounts and the login ----

        private sealed class TestUserManager : UserProfileManager
        {
            public TestUserManager(MySQLUserData users) : base(null)
            {
                AddPlugin(users);
                Passwords = new PasswordVerifier(new Argon2idHasher(
                    new Argon2Settings { MemoryKib = 256, Iterations = 1, Parallelism = 1, MaxConcurrent = 4, AllowLegacyHashes = true }));
            }

            public override UserProfileData SetupMasterUser(string firstName, string lastName) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(string firstName, string lastName, string password) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(UUID uuid) { throw new NotSupportedException(); }
        }

        [Test]
        public void AnAccountWhoseInventoryCannotBeCreatedLeavesNoFoldersAndAddUserAnswersItsRealId()
        {
            MySQLUserData users = new MySQLUserData();
            users.Initialize(HalcyonDatabase.CoreConnectionString);
            TestUserManager manager = new TestUserManager(users);
            UUID id = UUID.Random();
            int creates = 0;
            m_failing.FailOnly = write => write == "CreateFolder" && Interlocked.Increment(ref creates) == 3;   // the root and one folder are made, then it fails

            UUID answered = UUID.Zero;
            bool inventoryCreated = true;
            string last = "Fail" + id.ToString().Substring(0, 8);
            string[] lines = Logged(() =>
                Assert.That(() => answered = manager.AddUser("Add", last, "pass word", "x@example.org", 1000, 1000, id, out inventoryCreated), Throws.Nothing));

            // Review of brief 36, A3: the account exists, so its id is the answer (a retry would be refused: the name is taken).
            Assert.That(answered, Is.EqualTo(id));
            Assert.That(inventoryCreated, Is.False);
            Assert.That(manager.GetUserProfile("Add", last), Is.Not.Null, "the account row exists");
            Assert.That(manager.AddUser("Add", last, "pass word", "x@example.org", 1000, 1000), Is.EqualTo(UUID.Zero), "a retry says the name is taken");
            Assert.That(m_storage.GetAllFolders(id), Is.Empty, "the half skeleton was taken back");
            AssertLoggedWithIds(lines, id);
        }

        [Test]
        public void AnAccountWithNoFoldersWhoseSkeletonStopsHalfWayLosesThePartialTreeAndTheNextLoginBuildsAFullOne()
        {
            // Review of brief 36, A2: a partial skeleton has one zero-parent root, so the repair would never add the original
            // folders to it. The failed repair takes the partial tree back, as AddUser does.
            UUID agent = UUID.Random();
            int creates = 0;
            m_failing.FailOnly = write => write == "CreateFolder" && Interlocked.Increment(ref creates) == 4;

            Assert.That(() => InventoryAccountMaintenance.PrepareForLogin(m_failing, agent), Throws.InstanceOf<InventoryWriteFailedException>());
            Assert.That(m_storage.GetAllFolders(agent), Is.Empty, "the partial tree was taken back");

            m_failing.FailOnly = null;
            Assert.That(() => InventoryAccountMaintenance.PrepareForLogin(m_failing, agent), Throws.Nothing);
            Assert.That(m_storage.GetAllFolders(agent).Count, Is.EqualTo(21), "a whole skeleton, original folders included");
        }

        [Test]
        public void ALoginWhoseSystemFolderCannotBeCreatedIsRefusedAndTheNextOneBuildsIt()
        {
            InventoryFolderBase settings = m_system[56];
            InventoryAccountTests.Execute("DELETE FROM inventoryfolders WHERE folderID = @f", ("@f", settings.ID.ToString()));
            m_failing.FailWrites = true;

            Assert.That(() => InventoryAccountMaintenance.PrepareForLogin(m_failing, m_agent), Throws.InstanceOf<InventoryWriteFailedException>());
            Assert.That(m_storage.GetTopLevelFolders(m_agent).Any(f => f.Type == 56), Is.False);

            m_failing.FailWrites = false;
            Assert.That(() => InventoryAccountMaintenance.PrepareForLogin(m_failing, m_agent), Throws.Nothing);
            Assert.That(m_storage.GetTopLevelFolders(m_agent).Any(f => f.Type == 56), Is.True, "the next login added what was missing");
        }
    }
}
