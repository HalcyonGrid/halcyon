using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Framework.Serialization;
using Halcyon.Region.CoreModules.World.Archiver;
using Halcyon.Region.CoreModules.World.Serializer;
using Halcyon.Region.Data.Thoosa.Engines;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using Halcyon.Region.Tests.CoreModules;
using Halcyon.Testing;
using LibreMetaverse;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// An object item whose asset is there and cannot be read: every way of rezzing it ends without an exception, says which item and which asset, and tells whoever asked.
    /// </summary>
    [TestFixture]
    public class DamagedObjectAssetTests
    {
        private Scene m_scene;
        private UUID m_owner;

        [SetUp]
        public void SetUp()
        {
            ProviderRegistry.Instance.RegisterInterface<ISerializationEngine>(new SerializationEngine());
            m_scene = SceneHelper.CreateFullScene(19153, 1000, 1000);
            m_owner = UUID.Random();

            ILandObject parcel = Substitute.For<ILandObject>();
            parcel.landData.Returns(new LandData { SimwidePrims = 0 });
            parcel.getSimulatorMaxPrimCount(Arg.Any<ILandObject>()).Returns(100000);
            ILandChannel land = Substitute.For<ILandChannel>();
            land.GetLandObject(Arg.Any<float>(), Arg.Any<float>()).Returns(parcel);
            land.GetLandObject(Arg.Any<int>(), Arg.Any<int>()).Returns(parcel);
            m_scene.LandChannel = land;
            new SerializerModule().Initialize(m_scene, new ConfigSource());
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        /// <summary>The ways an asset of type Object can be unreadable: bytes that are nothing, XML cut short, a Thoosa header with nothing sound behind it.</summary>
        private static byte[] Damaged(string kind)
        {
            switch (kind)
            {
                case "noise": return new byte[] { 0x91, 0x12, 0xF3, 0x07, 0x55, 0xAA, 0x01, 0x02, 0xFE, 0x10, 0x33, 0x44, 0x99, 0x00, 0x7F, 0x80 };
                case "cut xml": return Utils.StringToBytes("<SceneObjectGroup><RootPart><SceneObjectPart>");
                case "thoosa": return new byte[] { 0x49, 0x54, 0x47, 0x1, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x7F, 0x03, 0x99 };
                case "coalesced member": return Utils.StringToBytes("<CoalescedObject><ColObjectMember><SceneObjectGroup/></ColObjectMember></CoalescedObject>");
                default: throw new ArgumentException(kind);
            }
        }

        private UUID Store(byte[] bytes)
        {
            AssetBase asset = new AssetBase { FullID = UUID.Random(), Name = "a", Description = "", Type = (sbyte)AssetType.Object, Data = bytes };
            m_scene.CommsManager.AssetCache.AddAsset(asset, AssetRequestInfo.InternalRequest());
            return asset.FullID;
        }

        private InventoryItemBase Item(byte[] bytes, bool coalesced = false)
        {
            uint all = (uint)PermissionMask.All;
            return new InventoryItemBase
            {
                ID = UUID.Random(), AssetID = Store(bytes), Name = "Broken Chair", Owner = m_owner, AssetType = (int)AssetType.Object, InvType = (int)InventoryType.Object,
                BasePermissions = all, CurrentPermissions = all, NextPermissions = all, Flags = coalesced ? (uint)InventoryItemBase.Flag.OBJECT_HAS_MULTIPLE_ITEMS : 0u,
            };
        }

        private static void AssertNames(string text, string name, UUID assetId)
        {
            Assert.That(text, Does.Contain(name).And.Contain(assetId.ToString()));
        }

        [TestCase("noise", false)]
        [TestCase("cut xml", false)]
        [TestCase("thoosa", false)]
        [TestCase("noise", true)]
        [TestCase("coalesced member", true)]
        public void AViewerThatRezzesItIsTold(string kind, bool coalesced)
        {
            InventoryItemBase item = Item(Damaged(kind), coalesced);
            MockClientAPI client = new MockClientAPI { AgentId = m_owner, Scene = m_scene };

            SceneObjectGroup rezzed = m_scene.RezObject(client, UUID.Zero, item.ID, new Vector3(120f, 120f, 40f), new Vector3(120f, 120f, 45f), UUID.Zero, 1, false, false, false, UUID.Zero, false, 0, 0, null, item, true);

            Assert.That(rezzed, Is.Null);
            Assert.That(client.Alerts, Has.Count.EqualTo(1));
            AssertNames(client.Alerts[0], item.Name, item.AssetID);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RestoringItToItsLastPlaceTellsTheViewer(bool coalesced)
        {
            InventoryItemBase item = Item(Damaged("noise"), coalesced);
            MockClientAPI client = new MockClientAPI { AgentId = m_owner, Scene = m_scene };

            Assert.That(m_scene.RestoreObject(client, null, item.ID, item, null, UUID.Zero), Is.False);
            Assert.That(client.Alerts, Has.Count.EqualTo(1));
            AssertNames(client.Alerts[0], item.Name, item.AssetID);
        }

        [Test]
        public void TheObjectOfTheItemIsNoneAndTheLogSaysWhich()
        {
            InventoryItemBase item = Item(Damaged("noise"));

            using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Warn))
            {
                Assert.That(m_scene.GetObjectFromItem(item), Is.Null);
                Assert.That(log.Messages.Any(m => m.Contains(item.Name) && m.Contains(item.AssetID.ToString())), Is.True, string.Join("\n", log.Messages));
            }
        }

        [TestCase("noise", false)]
        [TestCase("thoosa", false)]
        [TestCase("coalesced member", true)]
        public void AScriptsRezAnswersThatTheAssetIsDamaged(string kind, bool coalesced)
        {
            SceneObjectPart root = new SceneObjectPart(m_owner, PrimitiveBaseShape.CreateBox(), new Vector3(100f, 100f, 40f), Quaternion.Identity, Vector3.Zero, false) { Name = "rezzer", OwnerID = m_owner };
            SceneObjectGroup holder = new SceneObjectGroup(root);
            m_scene.AddNewSceneObject(holder, false);
            uint all = (uint)PermissionMask.All;
            TaskInventoryItem item = new TaskInventoryItem
            {
                ItemID = UUID.Random(), AssetID = Store(Damaged(kind)), Name = "Broken Chair", OwnerID = m_owner, CreatorID = m_owner, ParentID = holder.UUID, ParentPartID = holder.UUID,
                Type = (int)AssetType.Object, InvType = (int)InventoryType.Object, BasePermissions = all, CurrentPermissions = all, NextPermissions = all,
                Flags = coalesced ? (uint)InventoryItemBase.Flag.OBJECT_HAS_MULTIPLE_ITEMS : 0u,
            };
            root.Inventory.AddInventoryItem(item, false, false);

            IEnumerable<SceneObjectGroup> rezzed = m_scene.RezObject(root, item, false, new Vector3(120f, 120f, 40f), Quaternion.Identity, Vector3.Zero, null, out string reason);

            Assert.That(rezzed, Is.Null);
            Assert.That(reason, Is.EqualTo("damaged"));
        }

        /// <summary>An archive scan goes on past an object in a prim's contents that cannot be read: the item beside it is still read.</summary>
        [Test]
        public void AnArchiveScanSkipsItSaysSoAndGoesOn()
        {
            SceneObjectPart inside = new SceneObjectPart(m_owner, PrimitiveBaseShape.CreateBox(), new Vector3(100f, 100f, 40f), Quaternion.Identity, Vector3.Zero, false) { Name = "sound", OwnerID = m_owner, CreatorID = m_owner };
            byte[] sound = new InventoryObjectSerializer().SerializeGroupToInventoryBytes(new SceneObjectGroup(inside), SerializationFlags.None);

            SceneObjectPart root = new SceneObjectPart(m_owner, PrimitiveBaseShape.CreateBox(), new Vector3(100f, 100f, 40f), Quaternion.Identity, Vector3.Zero, false) { Name = "box", OwnerID = m_owner };
            SceneObjectGroup box = new SceneObjectGroup(root);
            m_scene.AddNewSceneObject(box, false);
            UUID damaged = Store(Damaged("noise"));
            foreach ((string name, UUID asset) in new[] { ("Broken Chair", damaged), ("Whole Chair", Store(sound)) })
            {
                root.Inventory.AddInventoryItem(new TaskInventoryItem
                {
                    ItemID = UUID.Random(), AssetID = asset, Name = name, OwnerID = m_owner, CreatorID = m_owner, ParentID = box.UUID, ParentPartID = box.UUID,
                    Type = (int)AssetType.Object, InvType = (int)InventoryType.Object,
                }, false, false);
            }

            MemoryStream tar = new MemoryStream();
            TarArchiveWriter writer = new TarArchiveWriter(tar);
            writer.WriteFile("objects/box.xml", Halcyon.Region.Framework.Scenes.Serialization.SceneObjectSerializer.ToXml2Format(box, false));
            writer.Close();

            ArchiveReadRequest request = new ArchiveReadRequest(new ConfigSource(), m_scene, new MemoryStream(tar.ToArray()), false, Guid.NewGuid(), false, false, 0);
            using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Warn))
            {
                ArchiveScanResult result = request.Scan(false);

                Assert.That(result.Objects, Is.EqualTo(2), "the box and the whole chair in it");
                Assert.That(log.Messages.Any(m => m.Contains("Broken Chair") && m.Contains(damaged.ToString())), Is.True, string.Join("\n", log.Messages));
            }
        }

        [Test]
        public void GatheringWhatAnArchiveNeedsSaysWhichAssetItCouldNotReadAndGoesOn()
        {
            UUID damaged = Store(Damaged("noise"));

            using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Warn))
            {
                Dictionary<UUID, int> found = new Dictionary<UUID, int>();
                new UuidGatherer(m_scene.CommsManager.AssetCache).GatherAssetUuids(damaged, AssetType.Object, found);

                Assert.That(found.Keys, Is.EqualTo(new[] { damaged }));
                Assert.That(log.Messages.Any(m => m.Contains(damaged.ToString()) && m.Contains("damaged")), Is.True, string.Join("\n", log.Messages));
            }
        }
    }
}
