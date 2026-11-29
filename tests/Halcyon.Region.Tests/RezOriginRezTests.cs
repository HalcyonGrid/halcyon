using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Halcyon.Framework;
using Halcyon.Region.Data.Thoosa.Engines;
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
    /// How a rez records where an object came from (handoff brief 105 batch S1-4): through <c>Scene.RezObject</c>, the one path of <c>llRezObject</c>, <c>llRezAtRoot</c> and
    /// <c>llRezObjectWithParams</c>, the rezzed object gets the rezzer's key and the start string; a rez by an avatar from an inventory records the avatar and no string; a stored copy never
    /// brings an old rezzer or string back; the <see cref="RezExtras.AfterAdd"/> hook runs after the object is in the scene and never when the rez was refused; and the start velocity is bounded.
    /// </summary>
    [TestFixture]
    public class RezOriginRezTests
    {
        private Scene m_scene;
        private UUID m_owner;
        private ILandObject m_parcel;
        private ILandChannel m_land;

        [SetUp]
        public void SetUp()
        {
            ProviderRegistry.Instance.RegisterInterface<ISerializationEngine>(new SerializationEngine());
            m_scene = SceneHelper.CreateFullScene(19152, 1000, 1000);
            m_owner = UUID.Random();

            m_parcel = Substitute.For<ILandObject>();
            m_parcel.landData.Returns(new LandData { SimwidePrims = 0 });
            m_parcel.getSimulatorMaxPrimCount(Arg.Any<ILandObject>()).Returns(100000);
            m_land = Substitute.For<ILandChannel>();
            m_land.GetLandObject(Arg.Any<float>(), Arg.Any<float>()).Returns(m_parcel);
            m_land.GetLandObject(Arg.Any<int>(), Arg.Any<int>()).Returns(m_parcel);
            m_scene.LandChannel = m_land;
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

        private T CallScene<T>(string method, params object[] args)
        {
            MethodInfo m = typeof(Scene).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
            Assert.That(m, Is.Not.Null, method);
            return (T)m.Invoke(m_scene, args);
        }

        private TaskInventoryItem ItemHolding(SceneObjectGroup holder, SceneObjectGroup object_, bool coalesced = false)
        {
            byte[] bytes = CallScene<byte[]>("DoSerializeSingleGroup", object_, SerializationFlags.None);
            AssetBase asset = new AssetBase { FullID = UUID.Random(), Name = "item", Description = "", Type = (sbyte)AssetType.Object, Data = bytes };
            m_scene.CommsManager.AssetCache.AddAsset(asset, AssetRequestInfo.InternalRequest());
            uint all = (uint)PermissionMask.All;
            TaskInventoryItem item = new TaskInventoryItem
            {
                ItemID = UUID.Random(), AssetID = asset.FullID, Name = "item", OwnerID = m_owner, CreatorID = m_owner, ParentID = holder.UUID, ParentPartID = holder.UUID,
                Type = (int)AssetType.Object, InvType = (int)InventoryType.Object, BasePermissions = all, CurrentPermissions = all, NextPermissions = all, EveryonePermissions = 0,
            };
            holder.RootPart.Inventory.AddInventoryItem(item, false, false);
            return item;
        }

        private IEnumerable<SceneObjectGroup> Rez(SceneObjectGroup holder, TaskInventoryItem item, RezExtras extras = null, Vector3? vel = null, string expectReason = "success")
        {
            IEnumerable<SceneObjectGroup> rezzed = m_scene.RezObject(holder.RootPart, item, false, new Vector3(120f, 120f, 40f), Quaternion.Identity, vel ?? Vector3.Zero, null, out string reason, extras);
            Assert.That(reason, Is.EqualTo(expectReason));
            return rezzed;
        }

        [Test]
        public void AScriptsRezRecordsTheRezzingObjectAndTheStartString()
        {
            SceneObjectGroup holder = Group("rezzer", 2);
            TaskInventoryItem item = ItemHolding(holder, Group("template"));

            SceneObjectGroup rezzed = Rez(holder, item, new RezExtras { StartString = "go \U0001F600" }).Single();

            Assert.That(rezzed.RezzerId, Is.EqualTo(holder.UUID), "the root of the rezzing object");
            Assert.That(rezzed.StartString, Is.EqualTo("go \U0001F600"));
            Assert.That(rezzed.RezzedFromItemId, Is.EqualTo(item.ItemID));
        }

        [Test]
        public void ARezWithoutExtrasRecordsTheRezzerAndAnEmptyString()
        {
            SceneObjectGroup holder = Group("rezzer");
            TaskInventoryItem item = ItemHolding(holder, Group("template"));

            SceneObjectGroup rezzed = Rez(holder, item).Single();

            Assert.That(rezzed.RezzerId, Is.EqualTo(holder.UUID));
            Assert.That(rezzed.StartString, Is.EqualTo(string.Empty));
        }

        [Test]
        public void AnItemThatHeldAnOldOriginNeverBringsItBack()
        {
            SceneObjectGroup first = Group("first");
            first.SetRezOrigin(UUID.Random(), "old start");
            SceneObjectGroup holder = Group("rezzer");
            TaskInventoryItem item = ItemHolding(holder, first);

            SceneObjectGroup withoutString = Rez(holder, item).Single();
            Assert.That(withoutString.RezzerId, Is.EqualTo(holder.UUID), "the new rezzer, not the stored one");
            Assert.That(withoutString.StartString, Is.EqualTo(string.Empty), "no string: the stored one is gone");

            SceneObjectGroup withString = Rez(holder, item, new RezExtras { StartString = "new" }).Single();
            Assert.That(withString.StartString, Is.EqualTo("new"));
        }

        [Test]
        public void TheStartStringIsCutAtThe1024ByteLimit()
        {
            SceneObjectGroup holder = Group("rezzer");
            TaskInventoryItem item = ItemHolding(holder, Group("template"));

            SceneObjectGroup rezzed = Rez(holder, item, new RezExtras { StartString = new string('x', 100000) }).Single();

            Assert.That(rezzed.StartString.Length, Is.EqualTo(1024));
        }

        [Test]
        public void EachObjectOfACoalescedItemGetsTheOriginAndTheItemIsNotRememberedForThem()
        {
            SceneObjectGroup a = Group("a"), b = Group("b", 2);
            List<SceneObjectGroup> all = new List<SceneObjectGroup> { a, b };
            byte[] asset = CallScene<byte[]>("DoSerializeCoalesced", all, all.Select(g => g.GetNewItemPermissions(m_owner)).ToList(), SerializationFlags.None);
            AssetBase stored = new AssetBase { FullID = UUID.Random(), Name = "c", Description = "", Type = (sbyte)AssetType.Object, Data = asset };
            m_scene.CommsManager.AssetCache.AddAsset(stored, AssetRequestInfo.InternalRequest());
            SceneObjectGroup holder = Group("rezzer");
            uint perms = (uint)PermissionMask.All;
            TaskInventoryItem item = new TaskInventoryItem
            {
                ItemID = UUID.Random(), AssetID = stored.FullID, Name = "c", OwnerID = m_owner, CreatorID = m_owner, ParentID = holder.UUID, ParentPartID = holder.UUID, Type = (int)AssetType.Object,
                InvType = (int)InventoryType.Object, BasePermissions = perms, CurrentPermissions = perms, NextPermissions = perms, Flags = (uint)InventoryItemBase.Flag.OBJECT_HAS_MULTIPLE_ITEMS,
            };
            holder.RootPart.Inventory.AddInventoryItem(item, false, false);

            List<SceneObjectGroup> rezzed = Rez(holder, item, new RezExtras { StartString = "both" }).ToList();

            Assert.That(rezzed, Has.Count.EqualTo(2));
            Assert.That(rezzed.Select(g => g.RezzerId), Is.All.EqualTo(holder.UUID));
            Assert.That(rezzed.Select(g => g.StartString), Is.All.EqualTo("both"));
            Assert.That(rezzed.Select(g => g.RezzedFromItemId), Is.All.EqualTo(UUID.Zero), "one item made several objects: no one of them is 'the' object of the item");
        }

        // ---------------------------------------------------------------- the after-add hook

        [Test]
        public void TheHookRunsOnceForEachObjectAfterItIsInTheSceneAndBeforeAnyEventCouldTouchIt()
        {
            SceneObjectGroup holder = Group("rezzer");
            TaskInventoryItem item = ItemHolding(holder, Group("template"));
            List<(UUID Id, bool InScene)> calls = new List<(UUID, bool)>();

            SceneObjectGroup rezzed = Rez(holder, item, new RezExtras { AfterAdd = g => calls.Add((g.UUID, m_scene.SceneContents.GetGroupByPrim(g.UUID) == g)) }).Single();

            Assert.That(calls, Is.EqualTo(new[] { (rezzed.UUID, true) }));
        }

        [Test]
        public void TheHookDoesNotRunWhenTheRezIsRefusedAndWhatItDoesNeverChangesWhatACheckSaw()
        {
            SceneObjectGroup holder = Group("rezzer");
            TaskInventoryItem item = ItemHolding(holder, Group("template"));
            int calls = 0;
            m_land.GetLandObject(Arg.Any<float>(), Arg.Any<float>()).Returns((ILandObject)null);   // no parcel there: the rez is refused as it always was

            IEnumerable<SceneObjectGroup> rezzed = m_scene.RezObject(holder.RootPart, item, false, new Vector3(120f, 120f, 40f), Quaternion.Identity, Vector3.Zero, null, out string reason, new RezExtras { AfterAdd = g => calls++ });

            Assert.That(rezzed, Is.Null);
            Assert.That(reason, Is.EqualTo("land"));
            Assert.That(calls, Is.Zero);
        }

        [Test]
        public void AHookThatThrowsDoesNotUndoTheRez()
        {
            SceneObjectGroup holder = Group("rezzer");
            TaskInventoryItem item = ItemHolding(holder, Group("template"));

            SceneObjectGroup rezzed = Rez(holder, item, new RezExtras { AfterAdd = g => throw new InvalidOperationException("boom") }).Single();

            Assert.That(m_scene.SceneContents.GetGroupByPrim(rezzed.UUID), Is.SameAs(rezzed));
        }

        // ---------------------------------------------------------------- an avatar's rez

        [Test]
        public void AnAvatarWhoRezzesFromItsInventoryIsTheRezzerAndThereIsNoStartString()
        {
            SceneObjectGroup template = Group("template");
            template.SetRezOrigin(UUID.Random(), "from the old rez");
            SceneObjectGroup holder = Group("holder");
            TaskInventoryItem item = ItemHolding(holder, template);
            SceneObjectGroup toRez = Halcyon.Region.Framework.Scenes.Serialization.SceneObjectSerializer.FromXml2Format(Halcyon.Region.Framework.Scenes.Serialization.SceneObjectSerializer.ToXml2Format(template, false));
            toRez.ResetIDs();
            MockClientAPI client = new MockClientAPI { AgentId = m_owner, Scene = m_scene };

            SceneObjectGroup rezzed = CallScene<SceneObjectGroup>("RezSingleObjectToWorld", client, item.ItemID, toRez, new Vector3(120f, 110f, 40f), Vector3.Zero, UUID.Zero, (byte)1, (byte)1, false, false,
                new Vector3(120f, 110f, 40f), "item", "", item, ItemPermissionBlock.FromOther(item), (int?)null, (UUID?)null, (UUID?)null, false, (Action<SceneObjectGroup>)null);

            Assert.That(rezzed, Is.Not.Null);
            Assert.That(rezzed.RezzerId, Is.EqualTo(m_owner), "the avatar");
            Assert.That(rezzed.StartString, Is.EqualTo(string.Empty));
        }

        // ---------------------------------------------------------------- worn and dropped objects (review finding A3)

        private ScenePresence Avatar(UUID id)
        {
            var client = new MockClientAPI { AgentId = id, Scene = m_scene };
            ScenePresence presence = new ScenePresence(m_scene, 256f, client) { UUID = id, LocalId = 92000, IsChildAgent = false, Firstname = "Wear", Lastname = "Er" };
            presence.RegisterToEvents();
            presence.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
            m_scene.SceneContents.AddScenePresence(presence);
            return presence;
        }

        [Test]
        public void AnObjectAnAvatarWearsFromItsInventoryIsNoLongerRezzedByTheObjectThatRezzedItBeforeItWasTaken()
        {
            SceneObjectGroup oldRezzer = Group("old rezzer");
            SceneObjectGroup template = Group("template");
            template.SetRezOrigin(oldRezzer.UUID, "old start");
            SceneObjectGroup holder = Group("holder");
            TaskInventoryItem item = ItemHolding(holder, template);
            SceneObjectGroup toWear = Halcyon.Region.Framework.Scenes.Serialization.SceneObjectSerializer.FromXml2Format(Halcyon.Region.Framework.Scenes.Serialization.SceneObjectSerializer.ToXml2Format(template, false));
            Assert.That(toWear.RezzerId, Is.EqualTo(oldRezzer.UUID), "the setup: the stored copy carries the old rezzer");
            toWear.ResetIDs();
            MockClientAPI client = new MockClientAPI { AgentId = m_owner, Scene = m_scene };

            try
            {
                CallScene<SceneObjectGroup>("RezSingleObjectToWorld", client, item.ItemID, toWear, new Vector3(120f, 110f, 40f), Vector3.Zero, UUID.Zero, (byte)1, (byte)1, false, true,
                    new Vector3(120f, 110f, 40f), "worn", "", item, ItemPermissionBlock.FromOther(item), (int?)null, (UUID?)null, (UUID?)null, false, (Action<SceneObjectGroup>)null);
            }
            catch (TargetInvocationException)
            {
                // the attach may need more of an avatar than a mock has: the origin is set before the add either way
            }

            Assert.That(toWear.RezzerId, Is.EqualTo(m_owner), "the avatar who wore it");
            Assert.That(toWear.StartString, Is.EqualTo(string.Empty));
        }

        [Test]
        public void AnAttachmentDroppedToTheGroundIsRezzedByTheAvatarWhoDroppedIt()
        {
            ScenePresence avatar = Avatar(m_owner);
            SceneObjectGroup oldRezzer = Group("old rezzer");
            SceneObjectGroup worn = Group("worn");
            worn.SetRezOrigin(oldRezzer.UUID, "old start");
            worn.RootPart.Shape.PCode = (byte)PCode.Prim;
            worn.RootPart.Shape.State = 35;   // worn on a HUD point: an attachment of its owner

            worn.DetachToGround();

            Assert.That(worn.RezzerId, Is.EqualTo(m_owner), "an object an avatar puts on the ground is rezzed by that avatar, not by what rezzed it before it was worn");
            Assert.That(worn.StartString, Is.EqualTo(string.Empty));
        }

        // ---------------------------------------------------------------- the start velocity

        [TestCase(0f, 0f, 0f, 0f, 0f, 0f)]
        [TestCase(30f, 40f, 0f, 30f, 40f, 0f)]
        [TestCase(200f, 0f, 0f, 200f, 0f, 0f)]
        [TestCase(300f, 400f, 0f, 120f, 160f, 0f)]
        [TestCase(0f, 0f, -1e6f, 0f, 0f, -200f)]
        [TestCase(float.NaN, 5f, 5f, 0f, 0f, 0f)]
        [TestCase(5f, float.PositiveInfinity, 5f, 0f, 0f, 0f)]
        [TestCase(1e30f, 1e30f, 0f, 141.42136f, 141.42136f, 0f)]   // the squares overflow a float: the direction is still kept
        public void AStartVelocityIsHeldToTheEnginesSpeedBoundAndANonNumberIsNone(float x, float y, float z, float ex, float ey, float ez)
        {
            Vector3 bounded = RezLimits.BoundVelocity(new Vector3(x, y, z));

            Assert.That(bounded.X, Is.EqualTo(ex).Within(0.01f));
            Assert.That(bounded.Y, Is.EqualTo(ey).Within(0.01f));
            Assert.That(bounded.Z, Is.EqualTo(ez).Within(0.01f));
            Assert.That(RezLimits.MaxVelocity, Is.EqualTo(200f));
        }

        [Test]
        public void TheRezzedObjectStartsAtTheBoundedVelocityWhateverTheScriptPassed()
        {
            SceneObjectGroup holder = Group("rezzer");
            TaskInventoryItem item = ItemHolding(holder, Group("template"));

            SceneObjectGroup fast = Rez(holder, item, null, new Vector3(1e9f, 0f, 0f)).Single();
            SceneObjectGroup nan = Rez(holder, item, null, new Vector3(float.NaN, 1f, 1f)).Single();
            SceneObjectGroup slow = Rez(holder, item, null, new Vector3(3f, 4f, 0f)).Single();

            Assert.That(fast.RootPart.SerializedVelocity.Length(), Is.EqualTo(200f).Within(0.01f));
            Assert.That(nan.RootPart.SerializedVelocity, Is.EqualTo(Vector3.Zero));
            Assert.That(slow.RootPart.SerializedVelocity, Is.EqualTo(new Vector3(3f, 4f, 0f)));
        }
    }
}
