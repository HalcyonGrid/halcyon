using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.Permissions;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Handoff brief 64 stage b, item 2: a child agent update from another region carries the avatar's state, but its <b>group powers</b> and <b>god level</b> are the sender's word. The receiving region
    /// keeps the group table its own groups service gave it (it takes the active group the message names only when the avatar is a member, with the powers the service gave), and a god level only up to
    /// what the user server says the account has.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class RemoteAgentDataTests
    {
        private Scene _scene;
        private TestCommunicationsManager _comm;
        private MockClientAPI _client;
        private ScenePresence _presence;
        private UUID _agent;
        private ItemsOnlyInventoryStorage _inventory;
        private InventoryProvidersSwap _inventorySwap;

        [SetUp]
        public void SetUp()
        {
            _scene = SceneHelper.CreateFullScene(0, 1000, 1000);
            _comm = (TestCommunicationsManager)_scene.CommsManager;
            ConfigSource startup = new ConfigSource();
            IConfig config = startup.AddConfig("Startup");
            config.Set("serverside_object_permissions", true);
            config.Set("allow_grid_gods", true);
            new PermissionsModule().Initialize(_scene, startup);
            _agent = UUID.Random();
            _client = new MockClientAPI { AgentId = _agent };
            _presence = new ScenePresence(_scene, 256f, _client);
            _inventory = new ItemsOnlyInventoryStorage();
            _inventorySwap = new InventoryProvidersSwap(new Halcyon.Data.InventoryProviders(_inventory));
        }

        [TearDown]
        public void TearDown()
        {
            _inventorySwap.Dispose();
            SceneHelper.TearDownScene(_scene);
        }

        private AgentData Update(UUID active, ulong powers, byte god = 0)
        {
            AgentData data = new AgentData
            {
                AgentID = _agent,
                Appearance = new AvatarAppearance(_agent),
                AgentPrefs = new AgentPreferencesData(),
                ActiveGroupID = active,
                Groups = new[] { new AgentGroupData(active, powers, true), new AgentGroupData(UUID.Random(), ulong.MaxValue, true) },
                GodLevel = god,
            };
            return data;
        }

        [Test]
        public void TheGroupTableInAMessageIsNeverApplied()
        {
            UUID forged = UUID.Random();

            _presence.CopyFrom(Update(forged, ulong.MaxValue));

            Assert.That(_client.SetGroupPowersCalls, Is.EqualTo(0), "the powers come from the groups service, not from the message");
        }

        [Test]
        public void AnActiveGroupTheAvatarIsNotAMemberOfIsNotTakenAndTheServiceIsAskedAgain()
        {
            UUID forged = UUID.Random();
            _client.Memberships = new Dictionary<UUID, ulong>();

            _presence.CopyFrom(Update(forged, ulong.MaxValue));

            Assert.That(_client.ActiveGroupSet, Is.Null);
            Assert.That(_client.GroupMembershipRefreshes, Is.EqualTo(1), "the membership is re-read once in case the avatar only just joined");
        }

        [Test]
        public void AnActiveGroupTheAvatarIsAMemberOfIsTakenWithTheLocalPowersNotTheMessages()
        {
            UUID group = UUID.Random();
            _client.Memberships = new Dictionary<UUID, ulong> { [group] = 0x55 };

            _presence.CopyFrom(Update(group, ulong.MaxValue));

            Assert.That(_client.ActiveGroupSet, Is.Not.Null);
            Assert.That(_client.ActiveGroupSet.GroupID, Is.EqualTo(group));
            Assert.That(_client.ActiveGroupSet.GroupPowers, Is.EqualTo(0x55UL));
            Assert.That(_client.GroupMembershipRefreshes, Is.EqualTo(0));
        }

        [Test]
        public void TheMembershipIsReReadAtMostOncePerIntervalHoweverManyUpdatesNameANonMemberGroup()
        {
            // review of brief 64b, item 7: the re-read is a groups database read, and an update can be sent as often as its sender likes
            _client.Memberships = new Dictionary<UUID, ulong>();

            for (int i = 0; i < 20; i++)
                _presence.CopyFrom(Update(UUID.Random(), ulong.MaxValue));

            Assert.That(_client.GroupMembershipRefreshes, Is.EqualTo(1));
            Assert.That(_client.ActiveGroupSet, Is.Null);

            _presence.GroupRefreshInterval = TimeSpan.Zero;
            _presence.CopyFrom(Update(UUID.Random(), ulong.MaxValue));
            Assert.That(_client.GroupMembershipRefreshes, Is.EqualTo(2), "after the interval it is read again");
        }

        [Test]
        public void AGroupsServiceThatFailsDoesNotFailTheUpdateAndTheOldTableStays()
        {
            UUID known = UUID.Random();
            _client.Memberships = new Dictionary<UUID, ulong> { [known] = 0x33 };
            _client.OnRefreshGroupMembership = () => throw new InvalidOperationException("the groups database is down");

            Assert.DoesNotThrow(() => _presence.CopyFrom(Update(UUID.Random(), ulong.MaxValue)), "a database hiccup does not fail the whole child agent update");

            Assert.That(_client.GetGroupPowersOrNull(known), Is.EqualTo(0x33UL), "the table the client had is kept");
            Assert.That(_presence.GodLevel, Is.EqualTo(0f));
            Assert.That(_presence.Appearance, Is.Not.Null, "the rest of the update was applied");
        }

        [Test]
        public void AGroupTheAvatarJoinedMomentsAgoIsFoundByTheReRead()
        {
            UUID group = UUID.Random();
            _client.Memberships = new Dictionary<UUID, ulong>();
            _client.OnRefreshGroupMembership = () => _client.Memberships[group] = 0x10;

            _presence.CopyFrom(Update(group, ulong.MaxValue));

            Assert.That(_client.ActiveGroupSet?.GroupID, Is.EqualTo(group));
            Assert.That(_client.ActiveGroupSet.GroupPowers, Is.EqualTo(0x10UL));
        }

        [Test]
        public void ANoGroupMessageChangesNothing()
        {
            _presence.CopyFrom(Update(UUID.Zero, 0));

            Assert.That(_client.ActiveGroupSet, Is.Null);
            Assert.That(_client.SetGroupPowersCalls, Is.EqualTo(0));
        }

        [Test]
        public void AGodLevelIsKeptOnlyUpToWhatTheUserServerSaysTheAccountHas()
        {
            _comm.Profiles.Set(_agent, 200);

            _presence.CopyFrom(Update(UUID.Zero, 0, god: 255));

            Assert.That(_presence.GodLevel, Is.EqualTo(200f));
        }

        [Test]
        public void AGodLevelBelowTheAccountsIsKept()
        {
            _comm.Profiles.Set(_agent, 250);

            _presence.CopyFrom(Update(UUID.Zero, 0, god: 200));

            Assert.That(_presence.GodLevel, Is.EqualTo(200f));
        }

        [Test]
        public void ANonGodAccountGetsNoGodLevelWhateverTheMessageSays()
        {
            _comm.Profiles.Set(_agent, 0);

            _presence.CopyFrom(Update(UUID.Zero, 0, god: 255));

            Assert.That(_presence.GodLevel, Is.EqualTo(0f));
        }

        [Test]
        public void AnAccountTheUserServerCannotProduceGetsNoGodLevel()
        {
            _presence.CopyFrom(Update(UUID.Zero, 0, god: 255));

            Assert.That(_presence.GodLevel, Is.EqualTo(0f));
        }

        // ---- the attachments a message carries ------------------------------------------------------------------------------------------

        private byte[] Attachment(UUID owner, int children = 0, bool attached = true, Action<SceneObjectGroup> tamper = null, UUID? item = null, bool temp = false)
        {
            SceneObjectPart root = new SceneObjectPart(owner, PrimitiveBaseShape.CreateBox(), new Vector3(1, 1, 1), Quaternion.Identity, Vector3.Zero, false);
            root.Name = "Worn thing";
            root.OwnerID = owner;
            root.CreatorID = owner;
            root.LocalId = 10;
            if (attached)
                root.Shape.State = (byte)AttachmentPoint.Chest;
            SceneObjectGroup group = new SceneObjectGroup(root);
            for (int i = 0; i < children; i++)
            {
                SceneObjectPart child = new SceneObjectPart(owner, PrimitiveBaseShape.CreateBox(), new Vector3(1, 1, 1), Quaternion.Identity, Vector3.Zero, false);
                child.OwnerID = owner;
                child.LocalId = (uint)(20 + i);
                group.AddPart(child);
            }
            group.SetFromItemID(item ?? UUID.Zero);
            group.IsTempAttachment = temp;
            tamper?.Invoke(group);
            Halcyon.Framework.ProviderRegistry.Instance.RegisterInterface<Halcyon.Region.Framework.Scenes.Serialization.ISerializationEngine>(new Halcyon.Region.Data.Thoosa.Engines.SerializationEngine());
            return Halcyon.Framework.ProviderRegistry.Instance.Get<Halcyon.Region.Framework.Scenes.Serialization.ISerializationEngine>().SceneObjectSerializer.SerializeGroupToBytes(group, Halcyon.Region.Framework.Scenes.Serialization.SerializationFlags.None);
        }

        [Test]
        public void AnAttachmentOwnedByTheAvatarIsAccepted()
        {
            UUID item = UUID.Random();
            _inventory.Add(_agent, item);

            Assert.That(_presence.TryAcceptIncomingAttachment(Attachment(_agent, item: item), out SceneObjectGroup attachment), Is.True);
            Assert.That(attachment, Is.Not.Null);
        }

        [Test]
        public void AnAttachmentOwnedBySomeoneElseIsRefused()
        {
            Assert.That(_presence.TryAcceptIncomingAttachment(Attachment(UUID.Random()), out _), Is.False);
        }

        [Test]
        public void AnAttachmentWithAPartOwnedBySomeoneElseIsRefused()
        {
            byte[] data = Attachment(_agent, 1, tamper: g => g.GetParts().Last().OwnerID = UUID.Random());

            Assert.That(_presence.TryAcceptIncomingAttachment(data, out _), Is.False);
        }

        [Test]
        public void AnObjectThatIsNotAnAttachmentIsRefused()
        {
            Assert.That(_presence.TryAcceptIncomingAttachment(Attachment(_agent, attached: false), out _), Is.False);
        }

        [Test]
        public void AnAttachmentOverThePartBoundIsRefusedBeforeItIsBuilt()
        {
            byte[] data = Attachment(_agent, RemoteObjectRules.MaxParts);   // the root and one part too many

            Assert.That(_presence.TryAcceptIncomingAttachment(data, out _), Is.False);
        }

        [Test]
        public void BytesThatAreNotAnAttachmentAreRefused()
        {
            Assert.That(_presence.TryAcceptIncomingAttachment(new byte[] { 1, 2, 3 }, out _), Is.False);
        }

        // ---- the inventory item an attachment names (review of brief 64b, item 1): the avatar's own, an object, not worn already ------------

        [Test]
        public void AnAttachmentNamingAnItemNotInTheAvatarsInventoryIsDropped()
        {
            Assert.That(_presence.TryAcceptIncomingAttachment(Attachment(_agent, item: UUID.Random()), out SceneObjectGroup attachment), Is.False);
            Assert.That(attachment, Is.Null);
        }

        [Test]
        public void AnAttachmentNamingNoItemAtAllIsDropped()
        {
            Assert.That(_presence.TryAcceptIncomingAttachment(Attachment(_agent), out _), Is.False);
        }

        [Test]
        public void AnAttachmentNamingAnItemOfAnotherAvatarIsDropped()
        {
            UUID item = UUID.Random();
            _inventory.Add(UUID.Random(), item);   // someone else's item

            Assert.That(_presence.TryAcceptIncomingAttachment(Attachment(_agent, item: item), out _), Is.False);
        }

        [Test]
        public void AnAttachmentNamingAnItemThatIsNotAnObjectIsDropped()
        {
            UUID linkItem = UUID.Random();
            UUID notecard = UUID.Random();
            _inventory.Add(_agent, linkItem, AssetType.Link, InventoryType.Object);
            _inventory.Add(_agent, notecard, AssetType.Notecard, InventoryType.Notecard);

            Assert.That(_presence.TryAcceptIncomingAttachment(Attachment(_agent, item: linkItem), out _), Is.False, "a link item would be overwritten with the object");
            Assert.That(_presence.TryAcceptIncomingAttachment(Attachment(_agent, item: notecard), out _), Is.False);
        }

        [Test]
        public void AnAttachmentItemTheInventoryCannotBeReadForIsDropped()
        {
            UUID item = UUID.Random();
            _inventory.Add(_agent, item);
            _inventory.FailReads = true;

            Assert.That(_presence.TryAcceptIncomingAttachment(Attachment(_agent, item: item), out _), Is.False, "a store that cannot be read is a no, never a yes");
        }

        [Test]
        public void ATemporaryAttachmentNeedsNoInventoryItem()
        {
            // llAttachToAvatarTemp: the object is rezzed by a script and has no item (an id is made up when it is attached).
            Assert.That(_presence.TryAcceptIncomingAttachment(Attachment(_agent, item: UUID.Random(), temp: true), out SceneObjectGroup attachment), Is.True);
            Assert.That(attachment.IsTempAttachment, Is.True);
        }

        [Test]
        public void TheSameItemTwiceInOneUpdateIsWornOnce()
        {
            UUID item = UUID.Random();
            _inventory.Add(_agent, item);
            HashSet<UUID> seen = new HashSet<UUID>();

            Assert.That(_presence.TryAcceptIncomingAttachment(Attachment(_agent, item: item), out _, seen), Is.True);
            Assert.That(_presence.TryAcceptIncomingAttachment(Attachment(_agent, item: item), out _, seen), Is.False, "an item is one attachment");
        }

        [Test]
        public void AnItemAlreadyWornByTheAvatarIsNotWornASecondTime()
        {
            UUID item = UUID.Random();
            _inventory.Add(_agent, item);
            SceneObjectGroup worn = new SceneObjectGroup(new SceneObjectPart(_agent, PrimitiveBaseShape.CreateBox(), Vector3.Zero, Quaternion.Identity, Vector3.Zero, false));
            worn.SetFromItemID(item);
            _presence.AddAttachment(worn);

            Assert.That(_presence.TryAcceptIncomingAttachment(Attachment(_agent, item: item), out _), Is.False);
        }

        [Test]
        public void AttachmentsOfAMessageAreCappedAtTheAvatarsCeiling()
        {
            Assert.That(ScenePresence.LimitIncomingAttachments(new List<byte[]>(new byte[RemoteObjectRules.MaxAttachments + 10][])).Count, Is.EqualTo(RemoteObjectRules.MaxAttachments));
            Assert.That(ScenePresence.LimitIncomingAttachments(null), Is.Null);
        }
    }
}
