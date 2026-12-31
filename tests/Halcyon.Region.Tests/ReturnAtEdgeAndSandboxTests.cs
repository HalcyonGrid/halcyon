using System;
using System.Collections.Generic;
using System.Net;
using System.Reflection;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// <c>STATUS_RETURN_AT_EDGE</c> and <c>STATUS_SANDBOX</c> (SECURITY). The two flags are bits of the root prim's stored object flags (<c>PrimFlags.ReturnAtEdge</c>,
    /// <c>PrimFlags.Sandbox</c>), so a stored object carries them with no new column. An object that leaves the world is returned to <b>its own owner</b> through the one return path the region already has
    /// (<c>Scene.returnObjects</c>: the off-world return uses it), never deleted and never given to anyone else; a sandboxed object is held within 10 m of where it was when the flag was set and inside its region,
    /// and never starts a crossing.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public sealed class ReturnAtEdgeAndSandboxTests
    {
        private Scene m_scene;
        private int m_begun;
        private readonly UUID m_owner = UUID.Random();

        [OneTimeSetUp]
        public void StartThePool()
        {
            try { Util.InitThreadPool(Util.PoolSelection.Default, 4); }
            catch (InvalidOperationException) { }
        }

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(19351, 1000, 1000);
            // A move is refused where there is no parcel and the harness scene has no land: a stand-in parcel that is everywhere.
            ILandObject parcel = Substitute.For<ILandObject>();
            parcel.landData.Returns(new LandData { SimwidePrims = 0 });
            parcel.getSimulatorMaxPrimCount(Arg.Any<ILandObject>()).Returns(100000);
            ILandChannel land = Substitute.For<ILandChannel>();
            land.GetLandObject(Arg.Any<float>(), Arg.Any<float>()).Returns(parcel);
            land.GetLandObject(Arg.Any<int>(), Arg.Any<int>()).Returns(parcel);
            m_scene.LandChannel = land;
            m_begun = 0;
            m_scene.EventManager.OnGroupBeginInTransit += group => Interlocked.Increment(ref m_begun);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private void AddNeighbourAt(uint x, uint y)
        {
            SimpleRegionInfo neighbour = new SimpleRegionInfo(x, y, new IPEndPoint(IPAddress.Loopback, 9002), "127.0.0.1");
            FieldInfo field = typeof(SurroundingRegionManager).GetField("_knownNeighbors", BindingFlags.Instance | BindingFlags.NonPublic);
            Dictionary<ulong, KnownNeighborRegion> known = (Dictionary<ulong, KnownNeighborRegion>)field.GetValue(m_scene.SurroundingRegions);
            lock (known)
                known[neighbour.RegionHandle] = new KnownNeighborRegion { RegionInfo = neighbour, LastPingReceivedOn = Util.GetLongTickCount() };
        }

        private SceneObjectGroup Box(Vector3 at, PrimFlags flags = PrimFlags.None, UUID? owner = null)
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.Scale = new Vector3(1f, 1f, 1f);
            UUID who = owner ?? m_owner;
            SceneObjectPart part = new SceneObjectPart(who, shape, at, Quaternion.Identity, Vector3.Zero, false) { Name = "Box", OwnerID = who, CreatorID = who };
            SceneObjectGroup group = new SceneObjectGroup(part);
            m_scene.AddNewSceneObject(group, false);
            part.Flags |= flags;
            return group;
        }

        private ScenePresence Sitter(SceneObjectGroup group)
        {
            ScenePresence presence = new ScenePresence(m_scene, 256f, new MockClientAPI { AgentId = UUID.Random() });
            presence.IsChildAgent = false;
            presence.AgentInRegion = AgentInRegionFlags.CanExitRegion;
            group.AddSeatedAvatar(group.RootPart.UUID, presence, false);
            return presence;
        }

        /// <summary>The owners the region has an object waiting to tell about a return, and how many each (the record <c>returnObjects</c> makes).</summary>
        private Dictionary<UUID, int> Returns()
        {
            FieldInfo field = typeof(Scene).GetField("m_returns", BindingFlags.Instance | BindingFlags.NonPublic);
            return ((ReturnNotices)field.GetValue(m_scene)).Waiting();
        }

        private static bool Gone(SceneObjectGroup group)
        {
            return SpinWait.SpinUntil(() => group.IsDeleted, 5000);
        }

        private static readonly Vector3 PastTheEdge = new Vector3(257f, 100f, 40f);

        // ---------------------------------------------------------------- STATUS_RETURN_AT_EDGE

        [Test]
        public void TheFlagsAreBitsOfTheStoredObjectFlagsAndNeedNoColumn()
        {
            Assert.That((uint)PrimFlags.ReturnAtEdge, Is.Not.EqualTo(0u));
            Assert.That((uint)PrimFlags.Sandbox, Is.Not.EqualTo(0u));
            Assert.That((uint)PrimFlags.ReturnAtEdge & (uint)PrimFlags.Sandbox, Is.EqualTo(0u), "two different bits");
            Assert.That((uint)PrimFlags.ReturnAtEdge & (uint)PrimFlags.DieAtEdge, Is.EqualTo(0u));
            SceneObjectGroup group = Box(new Vector3(100f, 100f, 40f), PrimFlags.ReturnAtEdge | PrimFlags.Sandbox);
            uint stored = group.RootPart.ObjectFlags;   // what the database's ObjectFlags column holds
            Assert.That(stored & (uint)PrimFlags.ReturnAtEdge, Is.Not.EqualTo(0u));
            Assert.That(stored & (uint)PrimFlags.Sandbox, Is.Not.EqualTo(0u));
        }

        [Test]
        public void AnObjectWithTheFlagThatLeavesTheWorldIsReturnedToItsOwner()
        {
            SceneObjectGroup group = Box(new Vector3(255f, 100f, 40f), PrimFlags.ReturnAtEdge);

            group.SetAbsolutePosition(PastTheEdge, false);

            Assert.That(Gone(group), Is.True, "the object left the scene");
            Assert.That(Returns(), Is.EqualTo(new Dictionary<UUID, int> { { m_owner, 1 } }), "returned to its owner, once, and to no one else");
            Assert.That(m_begun, Is.EqualTo(0), "no crossing: there is no region to cross into");
        }

        [Test]
        public void AnObjectWithoutTheFlagIsPutBackAndNothingIsReturned()
        {
            SceneObjectGroup group = Box(new Vector3(255f, 100f, 40f));

            group.SetAbsolutePosition(PastTheEdge, false);

            Assert.That(group.IsDeleted, Is.False);
            Assert.That(Returns(), Is.Empty);
        }

        [Test]
        public void AFlaggedObjectThatReachesARegionBorderIsReturnedEvenWhereANeighbourWaits()
        {
            // Second Life's edge is the region's border, not only the world's: the objects its scripts rez die at the border they reach whether a region is beyond it or not. The flag returns the object there.
            AddNeighbourAt(1001, 1000);
            SceneObjectGroup group = Box(new Vector3(255f, 100f, 40f), PrimFlags.ReturnAtEdge);

            group.SetAbsolutePosition(PastTheEdge, false);

            Assert.That(Gone(group), Is.True, "returned at the border");
            Assert.That(Returns(), Is.EqualTo(new Dictionary<UUID, int> { { m_owner, 1 } }));
            Assert.That(m_begun, Is.EqualTo(0), "it does not cross: no transit starts");
        }

        [Test]
        public void AnObjectWithoutTheFlagStillCrossesWhereANeighbourWaits()
        {
            AddNeighbourAt(1001, 1000);
            SceneObjectGroup group = Box(new Vector3(255f, 100f, 40f));

            group.SetAbsolutePosition(PastTheEdge, false);

            Assert.That(Returns(), Is.Empty);
        }

        [Test]
        public void AFlaggedObjectInsideTheRegionIsNotReturned()
        {
            AddNeighbourAt(1001, 1000);
            SceneObjectGroup group = Box(new Vector3(100f, 100f, 40f), PrimFlags.ReturnAtEdge);

            group.SetAbsolutePosition(new Vector3(255.5f, 100f, 40f), false);

            Assert.That(group.IsDeleted, Is.False);
            Assert.That(Returns(), Is.Empty);
        }

        [Test]
        public void ARiddenFlaggedVehicleAtABorderWithANeighbourIsReturnedAndItsRidersStandInTheRegion()
        {
            AddNeighbourAt(1001, 1000);
            SceneObjectGroup group = Box(new Vector3(255f, 100f, 40f), PrimFlags.ReturnAtEdge);
            ScenePresence rider = Sitter(group);

            group.SetAbsolutePosition(PastTheEdge, false);

            Assert.That(Gone(group), Is.True);
            Assert.That(Returns()[m_owner], Is.EqualTo(1), "one return");
            Assert.That(m_begun, Is.EqualTo(0), "the riders do not cross with it: nothing is in transit");
            Assert.That(rider.IsDeleted, Is.False);
            Assert.That(rider.IsChildAgent, Is.False, "the rider is still a root agent of this region");
        }

        [Test]
        public void DieAtEdgeAlsoWinsWhereANeighbourWaits()
        {
            AddNeighbourAt(1001, 1000);
            SceneObjectGroup group = Box(new Vector3(255f, 100f, 40f), PrimFlags.ReturnAtEdge);
            group.RootPart.DIE_AT_EDGE = true;

            group.SetAbsolutePosition(PastTheEdge, false);

            Assert.That(Gone(group), Is.True);
            Assert.That(Returns(), Is.Empty, "delete and do not return");
        }

        [Test]
        public void DieAtEdgeWinsAndTheObjectIsNotReturnedToAnyone()
        {
            SceneObjectGroup group = Box(new Vector3(255f, 100f, 40f), PrimFlags.ReturnAtEdge);
            group.RootPart.DIE_AT_EDGE = true;

            group.SetAbsolutePosition(PastTheEdge, false);

            Assert.That(Gone(group), Is.True);
            Assert.That(Returns(), Is.Empty, "DIE_AT_EDGE is 'delete and do not return'");
        }

        [Test]
        public void ATemporaryObjectIsDeletedNotReturnedAsAnOffWorldTemporaryIs()
        {
            SceneObjectGroup group = Box(new Vector3(255f, 100f, 40f), PrimFlags.ReturnAtEdge | PrimFlags.TemporaryOnRez);

            group.SetAbsolutePosition(PastTheEdge, false);

            Assert.That(Gone(group), Is.True);
            Assert.That(Returns(), Is.Empty, "a temporary object has no inventory to go back to");
        }

        [Test]
        public void AFlaggedObjectsRidersAreLetGoAndTheObjectIsReturnedOnce()
        {
            SceneObjectGroup group = Box(new Vector3(255f, 100f, 40f), PrimFlags.ReturnAtEdge);
            ScenePresence rider = Sitter(group);

            group.SetAbsolutePosition(PastTheEdge, false);

            Assert.That(Gone(group), Is.True);
            Assert.That(Returns()[m_owner], Is.EqualTo(1), "one return, not one for the rider");
            Assert.That(rider.IsDeleted, Is.False, "the rider is not removed with the object");
        }

        [Test]
        public void AnObjectOtherThanTheOwnersIsReturnedToItsOwnerWhoeverWasRidingIt()
        {
            UUID stranger = UUID.Random();
            SceneObjectGroup group = Box(new Vector3(255f, 100f, 40f), PrimFlags.ReturnAtEdge, stranger);
            Sitter(group);

            group.SetAbsolutePosition(PastTheEdge, false);

            Assert.That(Gone(group), Is.True);
            Assert.That(Returns().Keys, Is.EquivalentTo(new[] { stranger }), "the owner of the object, not the owner of the region and not the rider");
        }

        // ---------------------------------------------------------------- STATUS_SANDBOX

        [Test]
        public void ASandboxedObjectMovedFarIsHeldTenMetresFromWhereItStarted()
        {
            SceneObjectGroup group = Box(new Vector3(100f, 100f, 40f), PrimFlags.Sandbox);

            group.SetAbsolutePosition(new Vector3(140f, 100f, 40f), false);

            Vector3 held = group.AbsolutePosition;
            Assert.That(Vector3.Distance(held, new Vector3(100f, 100f, 40f)), Is.EqualTo(10f).Within(0.01f), "on the sphere of 10 m, not beyond it and not back at the start");
            Assert.That(held.X, Is.GreaterThan(109.9f), "in the direction it was sent");
        }

        [Test]
        public void ASandboxedObjectMovedWithinTenMetresMovesAsAsked()
        {
            SceneObjectGroup group = Box(new Vector3(100f, 100f, 40f), PrimFlags.Sandbox);

            group.SetAbsolutePosition(new Vector3(105f, 103f, 44f), false);

            Assert.That(group.AbsolutePosition, Is.EqualTo(new Vector3(105f, 103f, 44f)));
        }

        [Test]
        public void TheSandboxIsCentredOnTheFirstPositionAndDoesNotFollowTheObject()
        {
            SceneObjectGroup group = Box(new Vector3(100f, 100f, 40f), PrimFlags.Sandbox);
            group.SetAbsolutePosition(new Vector3(108f, 100f, 40f), false);
            group.SetAbsolutePosition(new Vector3(116f, 100f, 40f), false);   // 16 m from the start: more than the sphere allows

            Assert.That(Vector3.Distance(group.AbsolutePosition, new Vector3(100f, 100f, 40f)), Is.LessThanOrEqualTo(10.01f), "small steps do not carry the sphere along");
        }

        [Test]
        public void ASandboxedObjectNeverStartsACrossingAndStaysInItsRegion()
        {
            AddNeighbourAt(1001, 1000);
            SceneObjectGroup group = Box(new Vector3(252f, 100f, 40f), PrimFlags.Sandbox);

            group.SetAbsolutePosition(PastTheEdge, false);

            Assert.That(m_begun, Is.EqualTo(0), "no crossing");
            Assert.That(group.InTransit, Is.False);
            Assert.That(group.AbsolutePosition.X, Is.LessThan(256f), "still inside the region");
            Assert.That(group.AbsolutePosition.X, Is.GreaterThanOrEqualTo(0f));
        }

        [Test]
        public void ASandboxIsHeldInsideTheRegionOnEveryEdgeAndAtNaNAndInfinity()
        {
            SceneObjectGroup group = Box(new Vector3(3f, 3f, 40f), PrimFlags.Sandbox);
            foreach (Vector3 target in new[] { new Vector3(-8f, 3f, 40f), new Vector3(3f, -8f, 40f), new Vector3(float.NaN, 3f, 40f), new Vector3(3f, float.PositiveInfinity, 40f) })
            {
                Assert.DoesNotThrow(() => group.SetAbsolutePosition(target, false), target.ToString());
                Vector3 p = group.AbsolutePosition;
                Assert.That(float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z), Is.True, "a finite position after " + target);
                Assert.That(p.X, Is.InRange(0f, 256f));
                Assert.That(p.Y, Is.InRange(0f, 256f));
            }
            Assert.That(m_begun, Is.EqualTo(0));
        }

        /// <summary>The first return is told at the next backup, those that follow are collected, and a region that stops tells the rest and waits until the message is handed over.</summary>
        [Test]
        public void ReturnsAreToldInBatchesAndTheRestWhenTheRegionStops()
        {
            List<string> told = new List<string>();
            IMessageTransferModule transfer = Substitute.For<IMessageTransferModule>();
            transfer.When(t => t.SendInstantMessage(Arg.Any<GridInstantMessage>(), Arg.Any<MessageResultNotification>())).Do(call =>
            {
                GridInstantMessage message = call.Arg<GridInstantMessage>();
                MessageResultNotification result = call.Arg<MessageResultNotification>();
                System.Threading.Tasks.Task.Run(() =>
                {
                    Thread.Sleep(200);
                    lock (told) told.Add(message.message);
                    result(true);
                });
            });
            m_scene.RegisterModuleInterface<IMessageTransferModule>(transfer);

            m_scene.AddReturn(m_owner, "Chair", new Vector3(1f, 2f, 3f), "parcel auto return");
            m_scene.Backup(false);
            for (int i = 0; i < 3; i++) m_scene.AddReturn(m_owner, "Lamp", new Vector3(1f, 2f, 3f), "parcel auto return");
            m_scene.Backup(false);
            Assert.That(Returns()[m_owner], Is.EqualTo(3), "collected");

            m_scene.Backup(true);

            lock (told)
            {
                Assert.That(told, Has.Count.EqualTo(2));
                Assert.That(told, Has.Some.StartsWith("Your object Chair was returned"));
                Assert.That(told, Has.Some.StartsWith("Your 3 objects were returned").And.Some.EndsWith("3 x Lamp"));
            }
        }

        [Test]
        public void AnObjectWithoutTheFlagIsNotHeld()
        {
            SceneObjectGroup group = Box(new Vector3(100f, 100f, 40f));

            group.SetAbsolutePosition(new Vector3(140f, 100f, 40f), false);

            Assert.That(group.AbsolutePosition, Is.EqualTo(new Vector3(140f, 100f, 40f)));
        }

        [Test]
        public void ClearingTheFlagFreesTheObject()
        {
            SceneObjectGroup group = Box(new Vector3(100f, 100f, 40f), PrimFlags.Sandbox);
            group.SetAbsolutePosition(new Vector3(140f, 100f, 40f), false);
            group.RootPart.Flags &= ~PrimFlags.Sandbox;

            group.SetAbsolutePosition(new Vector3(140f, 100f, 40f), false);

            Assert.That(group.AbsolutePosition, Is.EqualTo(new Vector3(140f, 100f, 40f)));
        }

        [Test]
        public void ASandboxedObjectThatIsAlsoReturnAtEdgeIsKeptInAndNotReturned()
        {
            SceneObjectGroup group = Box(new Vector3(252f, 100f, 40f), PrimFlags.Sandbox | PrimFlags.ReturnAtEdge);

            group.SetAbsolutePosition(PastTheEdge, false);

            Assert.That(group.IsDeleted, Is.False, "it never reached the edge of the world");
            Assert.That(Returns(), Is.Empty);
        }
    }
}
