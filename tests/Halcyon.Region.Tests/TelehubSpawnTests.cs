using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.Estate;
using Halcyon.Region.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// A visitor routed through a telehub lands at one of its spawn points, which are stored as offsets from the telehub in the world frame; the viewer's telehub window is told the offsets in the frame it
    /// draws them from, which is that of the telehub's object as it is now.
    /// </summary>
    [TestFixture]
    public class TelehubSpawnTests
    {
        private static readonly Quaternion QuarterTurn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)(System.Math.PI / 2));

        private sealed class HubStore : IEstateDataStore
        {
            public Telehub Hub;
            public EstateSettings Settings = new EstateSettings { AllowDirectTeleport = false };
            public Telehub Added;
            public void Initialize(string connectstring) { }
            public EstateSettings LoadEstateSettings(UUID regionID, string regionName, UUID masterAvatarID, bool writable) { return Settings; }
            public EstateSettings LoadEstateSettings(UUID regionID) { return Settings; }
            public void StoreEstateSettings(EstateSettings es, uint listsToSave) { }
            public List<UUID> GetEstateRegions(uint estateID) { return new List<UUID>(); }
            public Telehub FindTelehub(UUID regionID) { return Hub; }
            public void AddTelehub(Telehub telehub) { Added = telehub; Hub = telehub; }
            public void RemoveTelehub(UUID regionID) { Hub = null; }
        }

        private PrivacyWorld m_world;
        private HubStore m_store;

        [SetUp]
        public void SetUp()
        {
            AnimationTable.Load();   // a teleport resets the avatar's animations
            m_world = new PrivacyWorld();
            m_store = new HubStore();
            typeof(StorageManager).GetField("m_estateDataStore", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(m_world.Scene.StorageManager, m_store);
            m_world.Scene.RegisterModuleInterface<IEventQueue>(new MockEventQueue());
            ((TestCommunicationsManager)m_world.Scene.CommsManager).UseGridService(new FakeGridServices { LandAt = (handle, x, y) => new LandData() });
        }

        [TearDown]
        public void TearDown()
        {
            m_world.Dispose();
        }

        private Vector3 VisitorLandsAt(Vector3 asked, out PrivacyWorld.Avatar visitor)
        {
            visitor = m_world.AddAvatar(new Vector3(20f, 20f, 40f));
            m_world.Scene.RequestTeleportToLocation(visitor.Presence, m_world.Scene.RegionInfo.RegionHandle, asked, Vector3.UnitX, TeleportFlags.ViaLocation);
            Assert.That(visitor.Viewer.TeleportFailures, Is.Empty);
            Assert.That(visitor.Viewer.LocalTeleports, Has.Count.EqualTo(1), "the teleport was sent to the viewer");
            return visitor.Viewer.LocalTeleports[0].Position;
        }

        [Test]
        public void AVisitorLandsAtASpawnPointNotAtTheRegionsCorner()
        {
            m_store.Hub = new Telehub { TelehubLoc = new Vector3(100f, 120f, 40f), TelehubRot = QuarterTurn };
            m_store.Hub.SpawnPos.Add(new Vector3(5f, -3f, 2f));

            Vector3 landed = VisitorLandsAt(new Vector3(200f, 200f, 40f), out _);

            Assert.That(landed, Is.EqualTo(new Vector3(105f, 117f, 42f)), "the telehub's place plus the stored offset, whatever the telehub's rotation");
        }

        [Test]
        public void AVisitorLandsAtOneOfTheSpawnPoints()
        {
            m_store.Hub = new Telehub { TelehubLoc = new Vector3(100f, 120f, 40f) };
            m_store.Hub.SpawnPos.Add(new Vector3(5f, 0f, 2f));
            m_store.Hub.SpawnPos.Add(new Vector3(-5f, 0f, 2f));

            for (int i = 0; i < 6; i++)
            {
                Vector3 landed = VisitorLandsAt(new Vector3(200f, 200f, 40f), out _);
                Assert.That(landed, Is.AnyOf(new Vector3(105f, 120f, 42f), new Vector3(95f, 120f, 42f)));
            }
        }

        [Test]
        public void ATelehubWithNoSpawnPointsLandsTheVisitorAtTheTelehub()
        {
            m_store.Hub = new Telehub { TelehubLoc = new Vector3(100f, 120f, 40f), TelehubRot = QuarterTurn };

            Vector3 landed = VisitorLandsAt(new Vector3(200f, 200f, 40f), out _);

            Assert.That(landed, Is.EqualTo(new Vector3(100f, 120f, 40f)));
        }

        [Test]
        public void AnEstateThatAllowsDirectTeleportIsNotRoutedThroughItsTelehub()
        {
            m_store.Settings = new EstateSettings { AllowDirectTeleport = true };
            m_store.Hub = new Telehub { TelehubLoc = new Vector3(100f, 120f, 40f) };
            m_store.Hub.SpawnPos.Add(new Vector3(5f, 0f, 2f));

            Vector3 landed = VisitorLandsAt(new Vector3(200f, 200f, 40f), out _);

            Assert.That(landed, Is.EqualTo(new Vector3(200f, 200f, 40f)));
        }

        private Telehub ConnectedHub(Quaternion rotation)
        {
            return m_store.Hub = new Telehub { RegionID = m_world.Scene.RegionInfo.RegionID, TelehubLoc = new Vector3(100f, 120f, 40f), TelehubRot = rotation, Name = "Hub" };
        }

        private static List<Vector3> InfoFor(PrivacyWorld.Avatar admin, EstateManagementModule module, Telehub hub)
        {
            module.GodlikeMessage(admin.Viewer, UUID.Random(), "telehub", new List<string> { "info ui" });
            Assert.That(admin.Viewer.TelehubInfos, Has.Count.EqualTo(1));
            return admin.Viewer.TelehubInfos[0].SpawnPoints;
        }

        private EstateManagementModule Module()
        {
            EstateManagementModule module = new EstateManagementModule();
            module.Initialize(m_world.Scene, new global::Halcyon.Configuration.ConfigSource());
            return module;
        }

        [Test]
        public void TheViewerIsToldTheOffsetsInTheTelehubsOwnFrameSoItDrawsThemWhereTheyAre()
        {
            Telehub hub = ConnectedHub(QuarterTurn);
            hub.SpawnPos.Add(new Vector3(1f, 0f, 0f));   // stored in the world frame: 1 m east of the telehub
            PrivacyWorld.Avatar admin = m_world.AddAvatar(new Vector3(20f, 20f, 40f));

            List<Vector3> told = InfoFor(admin, Module(), hub);

            Assert.That(Vector3.Distance(told[0], new Vector3(0f, -1f, 0f)), Is.LessThan(1e-4f), "the viewer turns it by the telehub's rotation, and 1 m south turned a quarter is 1 m east");
            var info = admin.Viewer.TelehubInfos[0];
            Assert.That(Vector3.Distance(hub.TelehubLoc + told[0] * info.Rotation, new Vector3(101f, 120f, 40f)), Is.LessThan(1e-4f), "where the viewer draws it");
            Assert.That(info.Position, Is.EqualTo(hub.TelehubLoc));
            Assert.That(info.Rotation, Is.EqualTo(QuarterTurn));
            Assert.That(hub.SpawnPos[0], Is.EqualTo(new Vector3(1f, 0f, 0f)), "the stored offset is not changed by telling the viewer");
        }

        [Test]
        public void ATelehubWithNoRotationStoredIsToldAsIdentityAndItsOffsetsAsStored()
        {
            Telehub hub = ConnectedHub(new Quaternion(0f, 0f, 0f, 0f));
            hub.SpawnPos.Add(new Vector3(4f, 5f, 6f));
            PrivacyWorld.Avatar admin = m_world.AddAvatar(new Vector3(20f, 20f, 40f));

            List<Vector3> told = InfoFor(admin, Module(), hub);

            Assert.That(told, Is.EqualTo(new[] { new Vector3(4f, 5f, 6f) }));
            Assert.That(admin.Viewer.TelehubInfos[0].Rotation, Is.EqualTo(Quaternion.Identity));
        }

        private SceneObjectGroup Prim(uint localId, Vector3 position)
        {
            SceneObjectPart part = SceneUtil.RandomSOP("Prim" + localId, localId);
            part.Shape.PCode = (byte)PCode.Prim;
            SceneObjectGroup group = new SceneObjectGroup(part);
            m_world.Scene.AddNewSceneObject(group, false);
            group.AbsolutePosition = position;
            part.OffsetPosition = Vector3.Zero;
            part.RotationOffset = Quaternion.Identity;
            return group;
        }

        private static void Estate(EstateManagementModule module, PrivacyWorld.Avatar admin, params string[] parameters)
        {
            module.GodlikeMessage(admin.Viewer, UUID.Random(), "telehub", parameters.ToList());
        }

        private static readonly Vector3 HubPlace = new Vector3(100f, 120f, 40f);
        private static readonly Vector3[] SpawnOffsets = { new Vector3(5f, 0f, 1f), new Vector3(0f, 5f, 1f) };

        /// <summary>Connects the telehub to the object and adds a spawn point 5 m east and one 5 m north of it, as the estate window does.</summary>
        private void Connect(EstateManagementModule module, PrivacyWorld.Avatar admin, SceneObjectGroup hub)
        {
            Estate(module, admin, "connect", hub.RootPart.LocalId.ToString());
            for (int i = 0; i < SpawnOffsets.Length; i++)
            {
                SceneObjectGroup marker = Prim((uint)(92000 + i), hub.AbsolutePosition + SpawnOffsets[i]);
                Estate(module, admin, "spawnpoint add", marker.RootPart.LocalId.ToString());
            }
        }

        /// <summary>
        /// Asks for the telehub's details and draws the beacons as the viewer's telehub window does (<c>LLFloaterTelehub::addBeacons</c>): from the object's own position and rotation when it knows the object,
        /// from the message's otherwise. Each must be where a visitor lands.
        /// </summary>
        private void AssertBeaconsAreWhereVisitorsLand(EstateManagementModule module, PrivacyWorld.Avatar admin, SceneObjectGroup known)
        {
            admin.Viewer.TelehubInfos.Clear();
            Estate(module, admin, "info ui");
            var info = admin.Viewer.TelehubInfos.Single();
            Vector3 from = known != null ? known.AbsolutePosition : info.Position;
            Quaternion turned = known != null ? known.RootPart.GetWorldRotation() : info.Rotation;
            List<Vector3> beacons = info.SpawnPoints.ConvertAll(offset => from + offset * turned);

            Assert.That(beacons, Has.Count.EqualTo(SpawnOffsets.Length));
            for (int i = 0; i < SpawnOffsets.Length; i++)
                Assert.That(Vector3.Distance(beacons[i], HubPlace + SpawnOffsets[i]), Is.LessThan(1e-3f), "beacon " + i + " drawn at " + beacons[i]);

            Vector3 landed = VisitorLandsAt(new Vector3(200f, 200f, 40f), out _);
            Assert.That(beacons.Min(beacon => Vector3.Distance(beacon, landed)), Is.LessThan(1e-3f), "landed at " + landed);
        }

        [Test]
        public void ATurnedObjectConnectedAsTheTelehubHasItsBeaconsWhereVisitorsLand()
        {
            PrivacyWorld.Avatar admin = m_world.AddAvatar(new Vector3(20f, 20f, 40f));
            EstateManagementModule module = Module();
            SceneObjectGroup hub = Prim(91000, HubPlace);
            hub.UpdateGroupRotation(QuarterTurn, true);

            Connect(module, admin, hub);

            Assert.That(m_store.Hub.TelehubRot, Is.EqualTo(hub.RootPart.GetWorldRotation()), "the stored rotation is the object's");
            AssertBeaconsAreWhereVisitorsLand(module, admin, hub);
        }

        [Test]
        public void ATelehubTurnedAfterItWasConnectedHasItsBeaconsWhereVisitorsLand()
        {
            PrivacyWorld.Avatar admin = m_world.AddAvatar(new Vector3(20f, 20f, 40f));
            EstateManagementModule module = Module();
            SceneObjectGroup hub = Prim(91000, HubPlace);
            Connect(module, admin, hub);

            hub.UpdateSingleRotation(QuarterTurn, hub.RootPart.LocalId);

            AssertBeaconsAreWhereVisitorsLand(module, admin, hub);
        }

        [Test]
        public void ATelehubMovedAfterItWasConnectedHasItsBeaconsWhereVisitorsLand()
        {
            PrivacyWorld.Avatar admin = m_world.AddAvatar(new Vector3(20f, 20f, 40f));
            EstateManagementModule module = Module();
            SceneObjectGroup hub = Prim(91000, HubPlace);
            hub.UpdateGroupRotation(QuarterTurn, true);
            Connect(module, admin, hub);

            hub.UpdateGroupPosition(HubPlace + new Vector3(12f, -7f, 3f), false);

            AssertBeaconsAreWhereVisitorsLand(module, admin, hub);
        }

        [Test]
        public void ATurnedTelehubStoredWithNoRotationHasItsBeaconsWhereVisitorsLand()
        {
            PrivacyWorld.Avatar admin = m_world.AddAvatar(new Vector3(20f, 20f, 40f));
            SceneObjectGroup hub = Prim(91000, HubPlace);
            hub.UpdateGroupRotation(QuarterTurn, true);
            Telehub stored = ConnectedHub(new Quaternion(0f, 0f, 0f, 0f));
            stored.ObjectUUID = hub.RootPart.UUID;
            stored.SpawnPos.AddRange(SpawnOffsets);

            AssertBeaconsAreWhereVisitorsLand(Module(), admin, hub);
        }

        [Test]
        public void ATelehubWhoseObjectIsGoneIsDrawnFromWhatIsStored()
        {
            PrivacyWorld.Avatar admin = m_world.AddAvatar(new Vector3(20f, 20f, 40f));
            EstateManagementModule module = Module();
            SceneObjectGroup hub = Prim(91000, HubPlace);
            hub.UpdateGroupRotation(QuarterTurn, true);
            Connect(module, admin, hub);

            m_world.Scene.DeleteSceneObject(hub, false);

            AssertBeaconsAreWhereVisitorsLand(module, admin, null);
            Assert.That(admin.Viewer.TelehubInfos.Single().Position, Is.EqualTo(HubPlace));
            Assert.That(admin.Viewer.TelehubInfos.Single().Rotation, Is.EqualTo(m_store.Hub.EffectiveRotation));
        }

        [Test]
        public void AnUnturnedTelehubIsToldTheStoredOffsets()
        {
            PrivacyWorld.Avatar admin = m_world.AddAvatar(new Vector3(20f, 20f, 40f));
            EstateManagementModule module = Module();
            SceneObjectGroup hub = Prim(91000, HubPlace);
            Connect(module, admin, hub);

            AssertBeaconsAreWhereVisitorsLand(module, admin, hub);
            var info = admin.Viewer.TelehubInfos.Single();
            Assert.That(info.Position, Is.EqualTo(HubPlace));
            Assert.That(info.Rotation, Is.EqualTo(Quaternion.Identity));
            Assert.That(info.SpawnPoints, Is.EqualTo(SpawnOffsets));
        }

        [Test]
        public void AddingASpawnPointStoresItsOffsetFromTheTelehubInTheWorldFrame()
        {
            Telehub hub = ConnectedHub(QuarterTurn);
            PrivacyWorld.Avatar admin = m_world.AddAvatar(new Vector3(20f, 20f, 40f));
            SceneObjectPart part = SceneUtil.RandomSOP("Spawn", 91000);
            part.Shape.PCode = (byte)PCode.Prim;
            SceneObjectGroup group = new SceneObjectGroup(part);
            m_world.Scene.AddNewSceneObject(group, false);
            group.AbsolutePosition = new Vector3(103f, 118f, 41f);
            part.OffsetPosition = Vector3.Zero;
            part.RotationOffset = Quaternion.Identity;
            group.Rotation = Quaternion.Identity;

            Module().GodlikeMessage(admin.Viewer, UUID.Random(), "telehub", new List<string> { "spawnpoint add", part.LocalId.ToString() });

            Assert.That(m_store.Added, Is.Not.Null);
            Assert.That(m_store.Added.SpawnPos, Is.EqualTo(new[] { new Vector3(3f, -2f, 1f) }));
            Assert.That(admin.Viewer.TelehubInfos.Last().SpawnPoints[0].X, Is.EqualTo(-2f).Within(1e-4f), "the viewer is told it turned back a quarter: (3, -2) becomes (-2, -3)");
            Assert.That(admin.Viewer.TelehubInfos.Last().SpawnPoints[0].Y, Is.EqualTo(-3f).Within(1e-4f));
        }
    }
}
