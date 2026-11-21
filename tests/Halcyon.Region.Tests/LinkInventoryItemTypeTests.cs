using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The UDP <c>LinkInventoryItem</c> makes links and nothing else (handoff brief 17 review, finding 1): the packet's type, inventory type and old item id used to go straight into a new item with full
    /// permissions, so a viewer could make an item of any asset type naming any asset id it had seen (a material, a settings asset, a notecard, a script, an object, a texture). The viewer only ever sends
    /// types 24 (<c>AT_LINK</c>) and 25 (<c>AT_LINK_FOLDER</c>).
    /// </summary>
    [TestFixture]
    public class LinkInventoryItemTypeTests
    {
        private Scene m_scene;
        private IInventoryStorage m_storage;
        private InventoryProvidersSwap m_swap;
        private MockClientAPI m_client;
        private readonly UUID m_agent = UUID.Random();
        private readonly UUID m_folder = UUID.Random();
        private readonly List<InventoryItemBase> m_created = new List<InventoryItemBase>();

        [SetUp]
        public void SetUp()
        {
            m_created.Clear();
            m_scene = SceneHelper.CreateFullScene(9374, 1000, 1000);
            m_storage = Substitute.For<IInventoryStorage>();
            m_storage.CreateItem(Arg.Any<InventoryItemBase>()).Returns(call => { m_created.Add(call.Arg<InventoryItemBase>()); return new Dictionary<UUID, int>(); });
            InventoryFolderBase root = new InventoryFolderBase(UUID.Random(), "My Inventory", m_agent, (short)FolderType.Root, UUID.Zero, 1);
            m_storage.FindFolderForType(m_agent, Arg.Any<AssetType>()).Returns(root);   // a folder link looks for the current outfit folder, and falls back to the root
            m_swap = new InventoryProvidersSwap(new InventoryProviders(m_storage));

            TestCommunicationsManager comms = (TestCommunicationsManager)m_scene.CommsManager;
            comms.Profiles.Set(m_agent, 0);
            comms.Profiles.SetFriendRights(m_agent, UUID.Random(), 0);   // gives the account a cached user info, whose items are the stubbed storage's

            m_client = new MockClientAPI { AgentId = m_agent, Scene = m_scene };
            m_scene.SceneContents.AddScenePresence(new ScenePresence(m_scene, 256f, m_client) { UUID = m_agent, LocalId = 901, IsChildAgent = false });
            // What a connecting client gets (Scene.SubscribeToClientEvents does the whole list; the test scene has no gods module for it): the scene's handler on the client's event.
            MethodInfo handler = typeof(Scene).GetMethod("HandleLinkInventoryItem", BindingFlags.NonPublic | BindingFlags.Instance);
            m_client.OnLinkInventoryItem += (LinkInventoryItem)Delegate.CreateDelegate(typeof(LinkInventoryItem), m_scene, handler);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
            m_swap.Dispose();
        }

        private void Link(sbyte type, sbyte invType, UUID target)
        {
            m_client.RaiseLinkInventoryItem(m_folder, "a link", "d", invType, type, target);
        }

        [TestCase((sbyte)AssetType.Material, (sbyte)26, TestName = "ALinkOfTypeMaterialIsNotMade")]
        [TestCase((sbyte)AssetType.Settings, (sbyte)25, TestName = "ALinkOfTypeSettingsIsNotMade")]
        [TestCase((sbyte)AssetType.Object, (sbyte)6, TestName = "ALinkOfTypeObjectIsNotMade")]
        [TestCase((sbyte)AssetType.Notecard, (sbyte)7, TestName = "ALinkOfTypeNotecardIsNotMade")]
        [TestCase((sbyte)AssetType.LSLText, (sbyte)10, TestName = "ALinkOfTypeScriptIsNotMade")]
        [TestCase((sbyte)AssetType.Texture, (sbyte)0, TestName = "ALinkOfTypeTextureIsNotMade")]
        [TestCase((sbyte)AssetType.Sound, (sbyte)1, TestName = "ALinkOfTypeSoundIsNotMade")]
        [TestCase((sbyte)AssetType.Animation, (sbyte)19, TestName = "ALinkOfTypeAnimationIsNotMade")]
        [TestCase((sbyte)AssetType.Clothing, (sbyte)18, TestName = "ALinkOfTypeWearableIsNotMade")]
        [TestCase((sbyte)AssetType.Folder, (sbyte)8, TestName = "ALinkOfTypeFolderIsNotMade")]
        public void AnItemThatIsNotALinkIsNotMadeWhateverItNames(sbyte type, sbyte invType)
        {
            Link(type, invType, UUID.Random());

            Assert.That(m_created, Is.Empty, "nothing was stored");
            Assert.That(m_client.InventoryItemUpdates, Is.Empty, "and the viewer was told of nothing");
        }

        [TestCase((sbyte)AssetType.Link, (sbyte)InventoryType.Wearable, TestName = "AnItemLinkIsMade")]
        [TestCase((sbyte)AssetType.Link, (sbyte)26, TestName = "AnItemLinkToAMaterialItemIsMadeAsALink")]
        [TestCase((sbyte)AssetType.LinkFolder, (sbyte)InventoryType.Folder, TestName = "AFolderLinkIsMade")]
        public void AnItemLinkAndAFolderLinkAreMade(sbyte type, sbyte invType)
        {
            UUID target = UUID.Random();

            Link(type, invType, target);

            InventoryItemBase made = m_created.SingleOrDefault();
            Assert.That(made, Is.Not.Null, "the link was stored");
            Assert.That(made.AssetType, Is.EqualTo((int)type));
            Assert.That(made.AssetID, Is.EqualTo(target), "a link names the item or folder it points at");
            Assert.That(made.Owner, Is.EqualTo(m_agent));
            Assert.That(m_client.InventoryItemUpdates.Select(i => i.ID), Is.EqualTo(new[] { made.ID }));
        }
    }
}
