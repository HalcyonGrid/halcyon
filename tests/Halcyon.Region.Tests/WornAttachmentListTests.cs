using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The list of worn attachments an avatar's appearance holds and the store saves (<c>avatarattachments</c>) is what the next login rezzes. Two
    /// ways it lost items (issue #62 and the crossing harness's finding that a login restored one of ten): an object attached from the world was never
    /// written, and an attachment that did not rez at login was dropped from the list by the save that follows the login.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class WornAttachmentListTests
    {
        private sealed class RecordingAvatarFactory : IAvatarFactory
        {
            public readonly List<List<AvatarAttachment>> Saves = new List<List<AvatarAttachment>>();
            private AvatarAppearance m_appearance;
            /// <summary>What the delayed save would write if it ran now: the real one reads the appearance it was queued with when its timer fires, not when it was queued.</summary>
            public List<UUID> StoredNow() { return m_appearance == null ? new List<UUID>() : m_appearance.GetAttachmentsForSave().Select(a => a.ItemID).ToList(); }
            public bool TryGetAvatarAppearance(UUID avatarId, out AvatarAppearance appearance) { appearance = null; return false; }
            public void UpdateDatabase(UUID userID, AvatarAppearance appearance, Action callback, Dictionary<UUID, UUID> bakedTextures)
            {
                m_appearance = appearance;
                Saves.Add(appearance.GetAttachments());
            }
        }

        private Scene _scene;
        private TestCommunicationsManager _comm;
        private MockClientAPI _client;
        private ScenePresence _presence;
        private UUID _agent;
        private ItemsOnlyInventoryStorage _inventory;
        private InventoryProvidersSwap _inventorySwap;
        private RecordingAvatarFactory _factory;

        [SetUp]
        public void SetUp()
        {
            _scene = SceneHelper.CreateFullScene(0, 1000, 1000);
            _comm = (TestCommunicationsManager)_scene.CommsManager;
            _agent = UUID.Random();
            _client = new MockClientAPI { AgentId = _agent, Scene = _scene };
            _presence = new ScenePresence(_scene, 256f, _client) { UUID = _agent, LocalId = 4242, IsChildAgent = false, Appearance = new AvatarAppearance(_agent) };
            _scene.SceneContents.AddScenePresence(_presence);
            _inventory = new ItemsOnlyInventoryStorage();
            _inventorySwap = new InventoryProvidersSwap(new Halcyon.Data.InventoryProviders(_inventory));
            _factory = new RecordingAvatarFactory();
            _scene.RegisterModuleInterface<IAvatarFactory>(_factory);
            // the avatar's cached inventory info
            _comm.Profiles.SetFriendRights(_agent, UUID.Random(), 0);
        }

        [TearDown]
        public void TearDown()
        {
            _inventorySwap.Dispose();
            SceneHelper.TearDownScene(_scene);
        }

        [Test]
        public void AnAttachmentThatDidNotRezAtLoginStaysInTheListAndOneWhoseItemIsGoneDoesNot()
        {
            UUID stays1 = UUID.Random(), stays2 = UUID.Random(), gone = UUID.Random();
            // the items are in the inventory; their assets are not in the asset store, so every rez fails, as when the asset store is away
            _inventory.Add(_agent, stays1);
            _inventory.Add(_agent, stays2);
            _presence.Appearance.SetAttachment((int)AttachmentPoint.Chest, true, stays1, UUID.Zero);
            _presence.Appearance.SetAttachment((int)AttachmentPoint.Skull, true, stays2, UUID.Zero);
            _presence.Appearance.SetAttachment((int)AttachmentPoint.LeftHand, true, gone, UUID.Zero);

            _presence.InitialAttachmentRez();

            List<UUID> worn = _presence.Appearance.GetAttachments().Select(a => a.ItemID).ToList();
            Assert.That(worn, Is.EquivalentTo(new[] { stays1, stays2 }), "the two items that exist are still worn in the list; the one that was deleted is not");
            Assert.That(_presence.Appearance.GetAttachpoint(stays2), Is.EqualTo((int)AttachmentPoint.Skull), "at the point they were at");
            Assert.That(_factory.Saves.Last().Select(a => a.ItemID), Is.EquivalentTo(new[] { stays1, stays2 }), "and that is what is saved");
        }

        [Test]
        public void AnInventoryThatCannotBeReadDropsNothing()
        {
            UUID a = UUID.Random(), b = UUID.Random();
            _inventory.Add(_agent, a);
            _inventory.Add(_agent, b);
            _inventory.FailReads = true;
            _presence.Appearance.SetAttachment((int)AttachmentPoint.Chest, true, a, UUID.Zero);
            _presence.Appearance.SetAttachment((int)AttachmentPoint.Skull, true, b, UUID.Zero);

            _presence.InitialAttachmentRez();

            Assert.That(_presence.Appearance.GetAttachments().Select(x => x.ItemID), Is.EquivalentTo(new[] { a, b }), "a store that is away does not say the items are gone");
        }

        [Test]
        public void AnInventoryWhoseReadsAnswerNullOnAFailureDropsNothingAndOneThatHasNoSuchItemDoes()
        {
            // the MySQL storage's GetItem logs every failure and answers null: a failed read looks like an absent row there, so only FindItem tells them apart
            UUID kept = UUID.Random(), gone = UUID.Random();
            _inventory.Add(_agent, kept);
            _presence.Appearance.SetAttachment((int)AttachmentPoint.Chest, true, kept, UUID.Zero);
            _presence.Appearance.SetAttachment((int)AttachmentPoint.Skull, true, gone, UUID.Zero);
            _inventory.FailReads = true;
            Assert.That(_inventory.GetItem(kept, UUID.Zero), Is.Null, "the double does what getInventoryItem does: null for a read that failed");

            _presence.InitialAttachmentRez();

            Assert.That(_presence.Appearance.GetAttachments().Select(x => x.ItemID), Is.EquivalentTo(new[] { kept, gone }), "with the database away nothing is known to be gone");

            // the database is back: the item that is not there goes
            _inventory.FailReads = false;
            _presence.InitialAttachmentRez();

            Assert.That(_presence.Appearance.GetAttachments().Select(x => x.ItemID), Is.EqualTo(new[] { kept }));
        }

        [Test]
        public void AnItemAnotherAvatarOwnsIsGoneForThisAvatarAndIsDropped()
        {
            // a foreign item id in the worn list (a corrupted row, an item given away) would otherwise stay for good and warn at every login
            UUID foreign = UUID.Random(), own = UUID.Random();
            _inventory.Add(UUID.Random(), foreign);
            _inventory.Add(_agent, own);
            _presence.Appearance.SetAttachment((int)AttachmentPoint.Chest, true, foreign, UUID.Zero);
            _presence.Appearance.SetAttachment((int)AttachmentPoint.Skull, true, own, UUID.Zero);

            _presence.InitialAttachmentRez();

            Assert.That(_presence.Appearance.GetAttachments().Select(x => x.ItemID), Is.EqualTo(new[] { own }));
        }

        private List<UUID> ThreeItemsWorn(out UUID a, out UUID b, out UUID c)
        {
            a = UUID.Random();
            b = UUID.Random();
            c = UUID.Random();
            _inventory.Add(_agent, a);
            _inventory.Add(_agent, b);
            _inventory.Add(_agent, c);
            _presence.Appearance.SetAttachment((int)AttachmentPoint.Chest, true, a, UUID.Zero);
            _presence.Appearance.SetAttachment((int)AttachmentPoint.Skull, true, b, UUID.Zero);
            _presence.Appearance.SetAttachment((int)AttachmentPoint.LeftHand, true, c, UUID.Zero);
            return new List<UUID> { a, b, c };
        }

        [Test]
        public void ASaveThatFallsInTheMiddleOfTheLoginRezStillWritesTheItemsNotYetProcessed()
        {
            // the appearance is saved after a delay, from the live object: a timer firing (or the viewer's own appearance message queuing a save) while the
            // rez is between two items must not write the list as far as it has been rebuilt
            List<UUID> all = ThreeItemsWorn(out _, out _, out _);
            List<List<UUID>> timerSaves = new List<List<UUID>>();
            _inventory.OnRead = id => timerSaves.Add(_factory.StoredNow());
            // a save is queued before the rez (anything that touches the appearance does it)
            _factory.UpdateDatabase(_agent, _presence.Appearance, null, null);

            _presence.InitialAttachmentRez();

            Assert.That(timerSaves, Is.Not.Empty);
            foreach (List<UUID> saved in timerSaves)
                Assert.That(saved, Is.EquivalentTo(all), "a save at any moment of the rez holds every item");
            Assert.That(_presence.Appearance.GetAttachments().Select(x => x.ItemID), Is.EquivalentTo(all));
            Assert.That(_factory.StoredNow(), Is.EquivalentTo(all), "and after it");
        }

        [Test]
        public void AnItemThatIsGoneIsNotInASaveAfterItsTurnAndOneNotYetProcessedIs()
        {
            UUID a = UUID.Random(), gone = UUID.Random(), c = UUID.Random();
            _inventory.Add(_agent, a);
            _inventory.Add(_agent, c);
            _presence.Appearance.SetAttachment((int)AttachmentPoint.Chest, true, gone, UUID.Zero);
            _presence.Appearance.SetAttachment((int)AttachmentPoint.Skull, true, a, UUID.Zero);
            _presence.Appearance.SetAttachment((int)AttachmentPoint.LeftHand, true, c, UUID.Zero);
            _factory.UpdateDatabase(_agent, _presence.Appearance, null, null);
            List<List<UUID>> timerSaves = new List<List<UUID>>();
            _inventory.OnRead = id => { if (id == c) timerSaves.Add(_factory.StoredNow()); };

            _presence.InitialAttachmentRez();

            Assert.That(timerSaves, Is.Not.Empty);
            foreach (List<UUID> saved in timerSaves)
                Assert.That(saved, Is.EquivalentTo(new[] { a, c }), "the deleted item went at its turn, the later one is still there");
            Assert.That(_factory.StoredNow(), Is.EquivalentTo(new[] { a, c }));
        }

        [Test]
        public void ARezCutShortKeepsTheStoredListAndLeavesNothingHeld()
        {
            List<UUID> all = ThreeItemsWorn(out _, out UUID b, out _);
            _factory.UpdateDatabase(_agent, _presence.Appearance, null, null);
            _inventory.OnRead = id => { if (id == b) throw new InvalidOperationException("the region is going down"); };

            Assert.That(() => _presence.InitialAttachmentRez(), Throws.TypeOf<InvalidOperationException>());

            Assert.That(_presence.Appearance.GetAttachments().Select(x => x.ItemID), Is.EquivalentTo(all), "the live list is the stored one again, not what was rebuilt so far");
            Assert.That(_factory.StoredNow(), Is.EquivalentTo(all));
        }

        [Test]
        public void AnAvatarWhoLeavesInTheMiddleOfTheRezKeepsEveryItemInTheList()
        {
            List<UUID> all = ThreeItemsWorn(out _, out UUID b, out _);
            _factory.UpdateDatabase(_agent, _presence.Appearance, null, null);
            _inventory.OnRead = id => { if (id == b) _client.IsActiveOverride = false; };

            _presence.InitialAttachmentRez();

            Assert.That(_presence.Appearance.GetAttachments().Select(x => x.ItemID), Is.EquivalentTo(all));
            Assert.That(_factory.StoredNow(), Is.EquivalentTo(all), "what a save after the logout would write");
        }

        [Test]
        public void AnItemTwiceInTheStoredListIsRezzedAndKeptOnce()
        {
            UUID item = UUID.Random();
            _inventory.Add(_agent, item);
            _presence.Appearance.SetAttachment((int)AttachmentPoint.Chest, true, item, UUID.Zero);
            _presence.Appearance.SetAttachment((int)AttachmentPoint.Skull, true, item, UUID.Zero);

            _presence.InitialAttachmentRez();

            Assert.That(_presence.Appearance.GetAttachments().Count(x => x.ItemID == item), Is.EqualTo(1));
        }

        private SceneObjectGroup WornObject(UUID item, byte point)
        {
            SceneObjectPart part = new SceneObjectPart(_agent, PrimitiveBaseShape.CreateBox(), new Vector3(10f, 10f, 10f), Quaternion.Identity, Vector3.Zero, false) { Name = "worn" };
            SceneObjectGroup group = new SceneObjectGroup(part);
            group.SetFromItemID(item);
            group.SetAttachmentPoint(point);
            return group;
        }

        [Test]
        public void AnObjectAttachedFromTheWorldIsWrittenToTheWornList()
        {
            UUID item = UUID.Random();
            SceneObjectGroup group = WornObject(item, (byte)AttachmentPoint.RightHand);

            // the viewer's attach packet names the point (here the object's last one: 0) and "add"
            bool changed = _scene.RecordWornAttachment(_client, group, 0, true);

            Assert.That(changed, Is.True);
            Assert.That(_presence.Appearance.GetAttachpoint(item), Is.EqualTo((int)AttachmentPoint.RightHand), "at the point it ended on");
            Assert.That(_factory.Saves, Has.Count.EqualTo(1), "and the list is saved");
            Assert.That(_factory.Saves[0].Select(a => a.ItemID), Is.EqualTo(new[] { item }));
        }

        [Test]
        public void TenObjectsAttachedFromTheWorldAreAllInTheSavedList()
        {
            List<UUID> items = new List<UUID>();
            for (int i = 0; i < 10; i++)
            {
                UUID item = UUID.Random();
                items.Add(item);
                _scene.RecordWornAttachment(_client, WornObject(item, (byte)(i + 1)), (uint)(i + 1), true);
            }

            Assert.That(_factory.Saves.Last().Select(a => a.ItemID), Is.EquivalentTo(items));
        }

        [Test]
        public void AnObjectMovedToAnotherPointIsInTheListOnce()
        {
            UUID item = UUID.Random();
            _scene.RecordWornAttachment(_client, WornObject(item, (byte)AttachmentPoint.Chest), (uint)AttachmentPoint.Chest, true);

            _scene.RecordWornAttachment(_client, WornObject(item, (byte)AttachmentPoint.Skull), (uint)AttachmentPoint.Skull, true);

            Assert.That(_presence.Appearance.GetAttachments(), Has.Count.EqualTo(1));
            Assert.That(_presence.Appearance.GetAttachpoint(item), Is.EqualTo((int)AttachmentPoint.Skull));
        }

        [Test]
        public void ATemporaryAttachmentIsNotInTheList()
        {
            SceneObjectGroup group = WornObject(UUID.Random(), (byte)AttachmentPoint.Chest);
            group.IsTempAttachment = true;

            Assert.That(_scene.RecordWornAttachment(_client, group, (uint)AttachmentPoint.Chest, true), Is.False);
            Assert.That(_factory.Saves, Is.Empty);
        }

        [Test]
        public void AWornAttachmentIsNeverReturnedToLostAndFound()
        {
            // issue #62's symptom: every return path (a parcel return, an auto return, a script's return, the off-world cleanup at start) ends in
            // DeRezObjects with the Return action; none may take what an avatar wears
            UUID item = UUID.Random();
            SceneObjectGroup group = WornObject(item, (byte)AttachmentPoint.Chest);
            _scene.AddNewSceneObject(group, false);
            group.SetAttachmentPoint((byte)AttachmentPoint.Chest);

            int returned = _scene.returnObjects(new[] { group }, "parcel owner return");

            Assert.That(returned, Is.EqualTo(0));
            Assert.That(group.IsDeleted, Is.False, "the attachment is still on the avatar");
            Assert.That(_scene.GetSceneObjectPart(group.UUID), Is.Not.Null);
        }
    }
}
