using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Halcyon.Framework;
using Halcyon.Region.Data.Thoosa.Engines;
using Halcyon.Region.Data.Thoosa.Serialization;
using SceneObjectSerializer = Halcyon.Region.Framework.Scenes.Serialization.SceneObjectSerializer;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using Halcyon.Testing;
using LibreMetaverse;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Linkset data through inventory (handoff brief 105 batch S2-1, ADR scripting/0003 point 9 and test plan item 5), in an in-process scene: what a take, a take copy, a coalesced take and a return store
    /// is the scene's own serialization of the object (the asset <c>CopyItemsToFolder</c> makes, and the one a return makes for each owner), and what a rez from inventory or from an object's contents
    /// (<c>llRezObject</c>: <c>Scene.RezObject</c>) reads back. Each test serializes as the take does, stores the asset in the scene's asset cache, rezzes it through the scene's rez path and asks the
    /// rezzed object for its store. The inventory folders and the item bookkeeping of a take are not part of this (they need an inventory service); the storing of the item is not what carries the data.
    /// </summary>
    [TestFixture]
    public class LinksetDataInventoryTests
    {
        private Scene m_scene;
        private UUID m_owner;

        [SetUp]
        public void SetUp()
        {
            ProviderRegistry.Instance.RegisterInterface<ISerializationEngine>(new SerializationEngine());
            m_scene = SceneHelper.CreateFullScene(19143, 1000, 1000);
            m_owner = UUID.Random();

            // the test scene has no parcels: one parcel with room, so that the scene's rez path (which asks the parcel for its prim room) can run
            ILandObject parcel = Substitute.For<ILandObject>();
            parcel.landData.Returns(new LandData { SimwidePrims = 0 });
            parcel.getSimulatorMaxPrimCount(Arg.Any<ILandObject>()).Returns(100000);
            ILandChannel land = Substitute.For<ILandChannel>();
            land.GetLandObject(Arg.Any<float>(), Arg.Any<float>()).Returns(parcel);
            land.GetLandObject(Arg.Any<int>(), Arg.Any<int>()).Returns(parcel);
            m_scene.LandChannel = land;
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private SceneObjectGroup Group(string name, int parts = 1)
        {
            SceneObjectPart root = new SceneObjectPart(m_owner, PrimitiveBaseShape.CreateBox(), new Vector3(100f, 100f + 3 * m_scene.GetEntities().Count, 40f), Quaternion.Identity, Vector3.Zero, false) { Name = name, OwnerID = m_owner, CreatorID = m_owner };
            SceneObjectGroup group = new SceneObjectGroup(root);
            for (int i = 1; i < parts; i++)
                group.AddPart(new SceneObjectPart(m_owner, PrimitiveBaseShape.CreateBox(), new Vector3(101f, 100f, 40f), Quaternion.Identity, Vector3.Zero, false) { Name = name + "." + i, OwnerID = m_owner });
            m_scene.AddNewSceneObject(group, false);
            return group;
        }

        private static void Fill(SceneObjectGroup group, string tag)
        {
            group.LinksetData.Write("name-" + tag, "value-" + tag, out _);
            group.LinksetData.Write("é€", "\U0001F600", out _);
            group.LinksetData.WriteProtected("secret-" + tag, "hidden", "pw-" + tag, out _);
        }

        private T CallScene<T>(string method, params object[] args)
        {
            MethodInfo m = typeof(Scene).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
            Assert.That(m, Is.Not.Null, method);
            return (T)m.Invoke(m_scene, args);
        }

        /// <summary>The bytes a take puts in the inventory asset of one object (<c>CopyItemsToFolder</c>: the scene's single-group serialization).</summary>
        private byte[] TakeAsset(SceneObjectGroup group, SerializationFlags flags)
        {
            return CallScene<byte[]>("DoSerializeSingleGroup", group, flags);
        }

        private TaskInventoryItem ItemFor(SceneObjectGroup source, byte[] assetBytes, uint permissions, bool coalesced)
        {
            AssetBase asset = new AssetBase { FullID = UUID.Random(), Name = "taken", Description = "", Type = (sbyte)AssetType.Object, Data = assetBytes };
            m_scene.CommsManager.AssetCache.AddAsset(asset, AssetRequestInfo.InternalRequest());
            TaskInventoryItem item = new TaskInventoryItem
            {
                ItemID = UUID.Random(), AssetID = asset.FullID, Name = "taken", OwnerID = m_owner, CreatorID = m_owner, ParentID = source.UUID, ParentPartID = source.UUID,
                Type = (int)AssetType.Object, InvType = (int)InventoryType.Object, BasePermissions = permissions, CurrentPermissions = permissions, NextPermissions = permissions, EveryonePermissions = 0,
                Flags = coalesced ? (uint)InventoryItemBase.Flag.OBJECT_HAS_MULTIPLE_ITEMS : 0u,
            };
            source.RootPart.Inventory.AddInventoryItem(item, false, false);
            return item;
        }

        private IEnumerable<SceneObjectGroup> Rez(SceneObjectGroup source, TaskInventoryItem item)
        {
            IEnumerable<SceneObjectGroup> rezzed = m_scene.RezObject(source.RootPart, item, false, new Vector3(120f, 120f, 40f), Quaternion.Identity, Vector3.Zero, null, out string reason);
            Assert.That(rezzed, Is.Not.Null, "the rez: " + reason);
            return rezzed;
        }

        private const uint AllPermissions = (uint)PermissionMask.All;
        private const uint NoCopy = (uint)PermissionMask.All & ~(uint)PermissionMask.Copy;

        [TestCase(SerializationFlags.StopScripts, "a take (the scripts are stopped)")]
        [TestCase(SerializationFlags.None, "a take copy")]
        public void ATakenObjectIsRezzedWithItsStoreAndTheOriginalKeepsItsOwn(SerializationFlags flags, string what)
        {
            SceneObjectGroup original = Group("original", 2);
            Fill(original, "a");
            byte[] store = original.LinksetData.ToBytes();
            SceneObjectGroup holder = Group("holder");
            TaskInventoryItem item = ItemFor(holder, TakeAsset(original, flags), AllPermissions, false);

            SceneObjectGroup rezzed = Rez(holder, item).Single();

            Assert.That(rezzed, Is.Not.SameAs(original), what);
            Assert.That(rezzed.LinksetData.ToBytes(), Is.EqualTo(store), what + ": the store the item held");
            Assert.That(rezzed.LinksetData.ReadProtected("secret-a", "pw-a"), Is.EqualTo("hidden"), "a protected pair still opens with its pass phrase");
            Assert.That(rezzed.PartCount, Is.EqualTo(2));
            Assert.That(original.LinksetData.ToBytes(), Is.EqualTo(store), "the original keeps its own");

            rezzed.LinksetData.Write("only-in-the-rezzed", "x", out _);
            Assert.That(original.LinksetData.Read("only-in-the-rezzed"), Is.EqualTo(string.Empty), "a store of its own");
        }

        [Test]
        public void TheItemStaysAtTheStoreItHeldWhenTheObjectChangesAfterTheTake()
        {
            SceneObjectGroup original = Group("original");
            Fill(original, "a");
            byte[] atTheTake = original.LinksetData.ToBytes();
            byte[] asset = TakeAsset(original, SerializationFlags.None);
            original.LinksetData.Write("after", "the take", out _);
            SceneObjectGroup holder = Group("holder");
            TaskInventoryItem item = ItemFor(holder, asset, AllPermissions, false);

            Assert.That(Rez(holder, item).Single().LinksetData.ToBytes(), Is.EqualTo(atTheTake), "the inventory asset holds the store as it was at that moment");
        }

        [Test]
        public void ACoalescedTakeKeepsEachObjectsOwnStore()
        {
            SceneObjectGroup first = Group("first"), second = Group("second", 2), third = Group("third");
            Fill(first, "1");
            Fill(second, "2");   // the third has none
            byte[] s1 = first.LinksetData.ToBytes(), s2 = second.LinksetData.ToBytes();
            List<SceneObjectGroup> all = new List<SceneObjectGroup> { first, second, third };
            List<ItemPermissionBlock> permissions = all.Select(g => g.GetNewItemPermissions(m_owner)).ToList();
            byte[] asset = CallScene<byte[]>("DoSerializeCoalesced", all, permissions, SerializationFlags.StopScripts);
            Assert.That(m_scene.IsCoalescedObjectAsset(asset), Is.True, "the setup");
            SceneObjectGroup holder = Group("holder");
            TaskInventoryItem item = ItemFor(holder, asset, AllPermissions, true);

            List<SceneObjectGroup> rezzed = Rez(holder, item).ToList();

            Assert.That(rezzed, Has.Count.EqualTo(3));
            Assert.That(rezzed.Select(g => g.LinksetData.ToBytes()).Where(b => b != null).ToList(), Is.EquivalentTo(new[] { s1, s2 }));
            Assert.That(rezzed.Single(g => g.PartCount == 2).LinksetData.ToBytes(), Is.EqualTo(s2), "each object's own store, not a neighbour's");
            Assert.That(rezzed.Count(g => g.LinksetData.IsEmpty), Is.EqualTo(1));
        }

        [Test]
        public void ARezFromAnObjectsContentsKeepsTheStoreAndTheRezzedObjectHasItsOwnKeyAndStore()
        {
            // llRezObject: the source prim holds an object item; the object it rezzes has the store the item holds, whatever its new key
            SceneObjectGroup template = Group("template");
            Fill(template, "t");
            byte[] store = template.LinksetData.ToBytes();
            SceneObjectGroup source = Group("rezzer");
            TaskInventoryItem item = ItemFor(source, TakeAsset(template, SerializationFlags.None), AllPermissions, false);
            m_scene.DeleteSceneObject(template, false);

            SceneObjectGroup first = Rez(source, item).Single();
            SceneObjectGroup second = Rez(source, item).Single();

            Assert.That(first.UUID, Is.Not.EqualTo(template.UUID).And.Not.EqualTo(second.UUID), "a new key on each rez");
            Assert.That(first.LinksetData.ToBytes(), Is.EqualTo(store));
            Assert.That(second.LinksetData.ToBytes(), Is.EqualTo(store));
            first.LinksetData.Reset();
            Assert.That(second.LinksetData.ToBytes(), Is.EqualTo(store), "each rez has a store of its own");
        }

        [Test]
        public void ANoCopyObjectKeepsItsStoreThroughTheTakeAndTheRez()
        {
            SceneObjectGroup original = Group("nocopy");
            Fill(original, "n");
            byte[] store = original.LinksetData.ToBytes();
            byte[] asset = TakeAsset(original, SerializationFlags.StopScripts);
            m_scene.DeleteSceneObject(original, false);   // a take of a no-copy object removes it from the world once the item is stored
            SceneObjectGroup holder = Group("holder");
            TaskInventoryItem item = ItemFor(holder, asset, NoCopy, false);

            SceneObjectGroup rezzed = Rez(holder, item).Single();

            Assert.That(rezzed.LinksetData.ToBytes(), Is.EqualTo(store), "the store is in the object that came out of a no-copy item (whether the item is used up is the permission rule's, unchanged)");
            Assert.That(rezzed.LinksetData.ReadProtected("secret-n", "pw-n"), Is.EqualTo("hidden"));
        }

        [Test]
        public void AReturnToTheOwnerStoresTheSameBytesAsATake()
        {
            // a return stores each owner's objects through the same CopyItemsToFolder with the scripts stopped
            SceneObjectGroup original = Group("returned", 2);
            Fill(original, "r");
            byte[] store = original.LinksetData.ToBytes();
            byte[] asset = TakeAsset(original, SerializationFlags.StopScripts);
            m_scene.DeleteSceneObject(original, false);
            SceneObjectGroup holder = Group("holder");

            SceneObjectGroup back = Rez(holder, ItemFor(holder, asset, AllPermissions, false)).Single();

            Assert.That(back.LinksetData.ToBytes(), Is.EqualTo(store));
            Assert.That(back.LinksetData.ReadProtected("secret-r", "pw-r"), Is.EqualTo("hidden"));
        }

        [Test]
        public void ACorruptStoreInAnInventoryAssetRezzesTheObjectWithAnEmptyStore()
        {
            SceneObjectGroup original = Group("original");
            Fill(original, "a");
            SceneObjectGroupSnapshot snapshot = SceneObjectGroupSnapshot.FromSceneObjectGroup(original, SerializationFlags.None);
            Assert.That(snapshot.LinksetData, Is.Not.Null);
            snapshot.LinksetData[snapshot.LinksetData.Length / 2] ^= 0xFF;
            snapshot.LinksetData[0] = 9;   // the version byte: refused whatever else was flipped
            ISerializationEngine engine = new SerializationEngine();
            byte[] clean = engine.InventoryObjectSerializer.SerializeGroupToInventoryBytes(original, SerializationFlags.None);
            SceneObjectGroup read = engine.InventoryObjectSerializer.DeserializeGroupFromInventoryBytes(clean);
            Assert.That(read.LinksetData.ToBytes(), Is.EqualTo(original.LinksetData.ToBytes()), "the engine's inventory form carries it");

            SceneObjectGroup damaged = snapshot.ToSceneObjectGroup();

            Assert.That(damaged.LinksetData.IsEmpty, Is.True);
            Assert.That(damaged.RootPart.Name, Is.EqualTo("original"));
        }

        [Test]
        public void TheXmlInventoryFormsCarryTheStoreToo()
        {
            // an object asset in XML (a 0.9 asset, or a region with no serialization engine): single, and coalesced
            SceneObjectGroup one = Group("one"), two = Group("two");
            Fill(one, "1");
            Fill(two, "2");

            SceneObjectGroup single = SceneObjectSerializer.FromOriginalXmlFormat(SceneObjectSerializer.ToOriginalXmlFormat(one, StopScriptReason.None));
            Assert.That(single.LinksetData.ToBytes(), Is.EqualTo(one.LinksetData.ToBytes()));

            string coalesced = Utils.BytesToString(Utils.StringToBytes(CoalescedSceneObjectSerializer.ToXmlFormat(new[] { one, two }, new[] { one.GetNewItemPermissions(m_owner), two.GetNewItemPermissions(m_owner) }, StopScriptReason.None)));
            CoalescedObject back = CoalescedSceneObjectSerializer.FromXmlFormat(UUID.Random(), coalesced);
            Assert.That(back.Groups.Select(g => g.LinksetData.ToBytes()).ToList(), Is.EquivalentTo(new[] { one.LinksetData.ToBytes(), two.LinksetData.ToBytes() }));
        }
    }
}
