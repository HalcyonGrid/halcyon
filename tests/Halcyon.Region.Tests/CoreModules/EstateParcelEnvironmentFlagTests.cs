using System.Reflection;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.Estate;
using Halcyon.Region.CoreModules.World.LightShare;
using Halcyon.Region.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// The estate's "Allow parcel environment" (handoff brief 16, review H2): region flag bit 9 (<c>REGION_FLAGS_ALLOW_ENVIRONMENT_OVERRIDE</c>) is announced in the region flags and the estate flags
    /// while the region allows parcel environments, and the viewer's estate tools switch it with the flags they send in <c>estatechangeinfo</c> (the old, EstateOwnerMessage way: the <c>EstateChangeInfo</c>
    /// capability has its own tests, <c>EstateCapsTests</c>, on the same logic).
    /// </summary>
    [TestFixture]
    public class EstateParcelEnvironmentFlagTests
    {
        private const uint Bit9 = 1u << 9;

        private sealed class NoEstateStore : IEstateDataStore
        {
            public void Initialize(string connectstring) { }
            public EstateSettings LoadEstateSettings(UUID regionID, string regionName, UUID masterAvatarID, bool writable) { return null; }
            public EstateSettings LoadEstateSettings(UUID regionID) { return null; }
            public void StoreEstateSettings(EstateSettings es, uint listsToSave) { }
            public System.Collections.Generic.List<UUID> GetEstateRegions(uint estateID) { return new System.Collections.Generic.List<UUID>(); }
            public Telehub FindTelehub(UUID regionID) { return null; }
            public void AddTelehub(Telehub telehub) { }
            public void RemoveTelehub(UUID regionID) { }
        }

        private Scene m_scene;
        private EstateManagementModule m_estate;
        private ExtEnvironmentModule m_environment;
        private MockClientAPI m_client;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(9263, 1000, 1000);
            typeof(StorageManager).GetField("m_estateDataStore", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(m_scene.StorageManager, new NoEstateStore());
            m_estate = new EstateManagementModule();
            m_estate.Initialize(m_scene, new global::Halcyon.Configuration.ConfigSource());
            m_environment = new ExtEnvironmentModule();
            m_environment.Initialize(new global::Halcyon.Configuration.ConfigSource());
            m_environment.AddRegion(m_scene);
            m_client = new MockClientAPI { AgentId = UUID.Random() };
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        [Test]
        public void TheFlagIsAnnouncedInTheRegionFlagsAndTheEstateFlagsWhileParcelEnvironmentsAreAllowed()
        {
            Assert.That(m_environment.AllowParcelEnvironment, Is.True, "allowed until an estate manager says otherwise");
            Assert.That(m_estate.GetRegionFlags() & Bit9, Is.EqualTo(Bit9), "what RegionHandshake, RegionInfo, the simulator stats and llGetRegionFlags carry");
            Assert.That(m_estate.GetEstateFlags() & Bit9, Is.EqualTo(Bit9), "what the estate tools read and echo back");
        }

        [Test]
        public void TheFlagIsLeftOutOnceTheyAreSwitchedOffAndBackInOnceTheyAreSwitchedBackOn()
        {
            Assert.That(m_environment.SetAllowParcelEnvironment(false), Is.True);
            Assert.That(m_estate.GetRegionFlags() & Bit9, Is.EqualTo(0u));
            Assert.That(m_estate.GetEstateFlags() & Bit9, Is.EqualTo(0u));

            Assert.That(m_environment.SetAllowParcelEnvironment(true), Is.True);
            Assert.That(m_estate.GetRegionFlags() & Bit9, Is.EqualTo(Bit9));
        }

        [Test]
        public void TheEstateToolsSwitchItWithTheFlagsTheySend()
        {
            uint flags = m_estate.GetEstateFlags();

            m_estate.handleEstateChangeInfo(m_client, UUID.Random(), m_client.AgentId, flags & ~Bit9, 0);
            Assert.That(m_environment.AllowParcelEnvironment, Is.False, "the checkbox cleared");
            Assert.That(m_estate.GetRegionFlags() & Bit9, Is.EqualTo(0u));

            m_estate.handleEstateChangeInfo(m_client, UUID.Random(), m_client.AgentId, flags | Bit9, 0);
            Assert.That(m_environment.AllowParcelEnvironment, Is.True, "the checkbox ticked");
            Assert.That(m_estate.GetRegionFlags() & Bit9, Is.EqualTo(Bit9));
        }

        [Test]
        public void AnotherEstateSettingChangedThroughTheSameMessageKeepsTheSwitchWhileTheToolsEchoTheFlag()
        {
            m_environment.SetAllowParcelEnvironment(false);
            uint flags = m_estate.GetEstateFlags();   // without bit 9, as the tools were told

            m_estate.handleEstateChangeInfo(m_client, UUID.Random(), m_client.AgentId, flags | 0x10, 0);   // fixed sun

            Assert.That(m_environment.AllowParcelEnvironment, Is.False);
            Assert.That(m_scene.RegionInfo.EstateSettings.FixedSun, Is.True);
        }

        [Test]
        public void ARegionWithoutTheEnvironmentModuleDoesNotAnnounceTheFlagAndTheEstateToolsStillWork()
        {
            Scene scene = SceneHelper.CreateFullScene(9264, 1000, 1000);
            try
            {
                typeof(StorageManager).GetField("m_estateDataStore", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(scene.StorageManager, new NoEstateStore());
                EstateManagementModule estate = new EstateManagementModule();
                estate.Initialize(scene, new global::Halcyon.Configuration.ConfigSource());

                Assert.That(estate.GetRegionFlags() & Bit9, Is.EqualTo(0u));
                Assert.That(() => estate.handleEstateChangeInfo(m_client, UUID.Random(), m_client.AgentId, Bit9, 0), Throws.Nothing);
            }
            finally
            {
                SceneHelper.TearDownScene(scene);
            }
        }
    }
}
