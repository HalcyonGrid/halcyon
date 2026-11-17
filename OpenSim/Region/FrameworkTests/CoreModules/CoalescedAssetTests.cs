using System.Collections.Generic;
using System.Linq;
using InWorldz.Testing;
using LibreMetaverse;
using NUnit.Framework;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.Framework.Scenes.Serialization;

namespace OpenSim.Region.FrameworkTests.CoreModules
{
    /// <summary>
    /// Whether an object asset holds one object or several (a coalesced object, what taking more than one selected object
    /// into inventory makes). llGodLikeRezObject has only an asset id, and no inventory item whose flag says so, so it asks
    /// the asset; a coalesced one is refused there rather than merged into one object.
    /// </summary>
    [TestFixture]
    public class CoalescedAssetTests
    {
        private Scene m_scene;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(9207, 1000, 1000);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private static SceneObjectGroup Group(string name)
        {
            return new SceneObjectGroup(SceneUtil.RandomSOP(name, 1));
        }

        private static CoalescedObject Coalesced()
        {
            SceneObjectGroup first = Group("One"), second = Group("Two");
            var perms = new Dictionary<UUID, ItemPermissionBlock>
            {
                [first.UUID] = first.GetNewItemPermissions(UUID.Random()),
                [second.UUID] = second.GetNewItemPermissions(UUID.Random()),
            };
            return new CoalescedObject(new List<SceneObjectGroup> { first, second }, perms);
        }

        [Test]
        public void ACoalescedXmlAssetIsCoalescedAndASingleObjectAndJunkAreNot()
        {
            SceneObjectGroup first = Group("One"), second = Group("Two");
            byte[] several = Utils.StringToBytes(CoalescedSceneObjectSerializer.ToXmlFormat(new[] { first, second },
                new[] { first.GetNewItemPermissions(UUID.Random()), second.GetNewItemPermissions(UUID.Random()) }, StopScriptReason.None));
            byte[] one = Utils.StringToBytes(SceneObjectSerializer.ToOriginalXmlFormat(Group("Single"), StopScriptReason.None));

            Assert.That(m_scene.IsCoalescedObjectAsset(several), Is.True);
            Assert.That(m_scene.IsCoalescedObjectAsset(one), Is.False);
            Assert.That(m_scene.IsCoalescedObjectAsset(System.Text.Encoding.UTF8.GetBytes("not an object")), Is.False);
            Assert.That(m_scene.IsCoalescedObjectAsset(new byte[0]), Is.False);
        }

        [Test]
        public void ACoalescedBinaryAssetIsCoalescedAndASingleObjectIsNot()
        {
            var engine = new InWorldz.Region.Data.Thoosa.Engines.SerializationEngine();
            ProviderRegistry.Instance.RegisterInterface<ISerializationEngine>(engine);
            byte[] several = engine.InventoryObjectSerializer.SerializeCoalescedObjToInventoryBytes(Coalesced(), SerializationFlags.None);
            byte[] one = engine.InventoryObjectSerializer.SerializeGroupToInventoryBytes(Group("Single"), SerializationFlags.None);

            Assert.That(m_scene.IsCoalescedObjectAsset(several), Is.True);
            Assert.That(m_scene.IsCoalescedObjectAsset(one), Is.False);
        }
    }
}
