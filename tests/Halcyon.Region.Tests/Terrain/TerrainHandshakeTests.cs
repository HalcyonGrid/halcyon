using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Data;
using Caps = Halcyon.Framework.Communications.Capabilities.Caps;
using CapsHandler = Halcyon.Framework.Communications.Capabilities.CapsHandler;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.Capabilities;
using Halcyon.Region.CoreModules.World.Estate;
using Halcyon.Region.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.Terrain
{
    /// <summary>
    /// What each viewer is told (handoff brief 61 stage T2, ADR 0043 point 5 and the owner's decision of 2026-11-21): <b>one set of ids for every viewer</b>, the material set's ids in
    /// <c>TerrainDetail0..3</c> when the region has a set and the legacy ids when it has none, with no per-viewer content; the seed request bounded at 32 KiB and still not read; and one more
    /// handshake to an agent alone, the first time its <c>SimulatorFeatures</c> capability is requested, in a region with a set.
    /// </summary>
    [TestFixture]
    public class TerrainHandshakeTests
    {
        private sealed class NoEstateStore : IEstateDataStore
        {
            public void Initialize(string connectstring) { }
            public EstateSettings LoadEstateSettings(UUID regionID, string regionName, UUID masterAvatarID, bool writable) { return null; }
            public EstateSettings LoadEstateSettings(UUID regionID) { return null; }
            public void StoreEstateSettings(EstateSettings es, uint listsToSave) { }
            public List<UUID> GetEstateRegions(uint estateID) { return new List<UUID>(); }
            public Telehub FindTelehub(UUID regionID) { return null; }
            public void AddTelehub(Telehub telehub) { }
            public void RemoveTelehub(UUID regionID) { }
        }

        private sealed class FakeRequest : OSHttpRequest
        {
            private readonly long m_declared;
            public FakeRequest(long declared) { m_declared = declared; }
            public override long ContentLength { get { return m_declared; } }
        }

        private sealed class FakeResponse : OSHttpResponse
        {
            private int m_status = 200;
            public override int StatusCode { get { return m_status; } set { m_status = value; } }
        }

        private Scene m_scene;
        private RecordingDataStore m_store;
        private EstateManagementModule m_estate;
        private SimulatorFeaturesModule m_features;
        private SeedCapModule m_seed;

        [SetUp]
        public void SetUp()
        {
            m_store = new RecordingDataStore();
            m_scene = SceneHelper.CreateFullScene(9421, 1000, 1000, UUID.Random(), "Handshake Region", null, m_store);
            typeof(StorageManager).GetField("m_estateDataStore", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(m_scene.StorageManager, new NoEstateStore());
            m_estate = new EstateManagementModule();
            m_estate.Initialize(m_scene, new ConfigSource());
            m_scene.RegisterModuleInterface<IEstateModule>(m_estate);

            ConfigSource source = new ConfigSource();
            m_features = new SimulatorFeaturesModule();
            m_features.Initialize(source);
            m_features.AddRegion(m_scene);
            m_seed = new SeedCapModule();
            m_seed.Initialize(source);
            m_seed.AddRegion(m_scene);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private MockClientAPI Arrive(UUID agent)
        {
            return TerrainTestViewers.Arrive(m_scene, agent);
        }

        private static UUID[] Four() { return new[] { UUID.Random(), UUID.Random(), UUID.Random(), UUID.Random() }; }

        private static UUID[] DetailOf(RegionHandshakeArgs args)
        {
            return new[] { args.terrainDetail0, args.terrainDetail1, args.terrainDetail2, args.terrainDetail3 };
        }

        private UUID[] Legacy
        {
            get
            {
                RegionSettings s = m_scene.RegionInfo.RegionSettings;
                return new[] { s.TerrainTexture1, s.TerrainTexture2, s.TerrainTexture3, s.TerrainTexture4 };
            }
        }

        private Caps NewCaps(UUID agent)
        {
            Caps caps = new Caps(m_scene.CommsManager.HttpServer, "caps-" + agent, agent, "Handshake Region");
            m_features.RegisterCaps(m_scene, agent, caps);
            m_seed.RegisterCaps(agent, caps);
            return caps;
        }

        private static void RequestFeatures(Caps caps)
        {
            RestHTTPHandler handler = (RestHTTPHandler)caps.CapsHandlers["SimulatorFeatures"].RequestHandler;
            Hashtable answer = handler.Handle("/", new Hashtable());
            Assert.That(answer["int_response_code"], Is.EqualTo(200));
        }

        // ---- one set for everyone

        [Test]
        public void ARegionWithNoSetTellsEveryViewerTheLegacyIds()
        {
            MockClientAPI first = Arrive(UUID.Random());
            MockClientAPI second = Arrive(UUID.Random());

            Assert.That(DetailOf(first.RegionHandshakes.Last()), Is.EqualTo(Legacy));
            Assert.That(DetailOf(second.RegionHandshakes.Last()), Is.EqualTo(Legacy));
        }

        [Test]
        public void ARegionWithASetTellsEveryViewerTheSetsIdsWhateverItSentToTheSeed()
        {
            UUID[] ids = Four();
            m_scene.TerrainMaterials.SetMaterials(ids);

            // Two viewers whose seed requests name different lists: the one set goes to both (no per-viewer content).
            UUID aware = UUID.Random(), unaware = UUID.Random();
            Caps awareCaps = NewCaps(aware), unawareCaps = NewCaps(unaware);
            PostSeed(awareCaps, "<llsd><array><string>ModifyRegion</string><string>VETPBR</string></array></llsd>");
            PostSeed(unawareCaps, "<llsd><array><string>EventQueueGet</string></array></llsd>");
            MockClientAPI awareClient = Arrive(aware);
            MockClientAPI unawareClient = Arrive(unaware);

            Assert.That(DetailOf(awareClient.RegionHandshakes.Last()), Is.EqualTo(ids));
            Assert.That(DetailOf(unawareClient.RegionHandshakes.Last()), Is.EqualTo(ids));
        }

        [Test]
        public void TheSetIsTheOnlyThingThatChangesAndTheHeightsAreStillTheRegions()
        {
            UUID[] ids = Four();
            m_scene.RegionInfo.RegionSettings.Elevation1SW = 12;
            m_scene.RegionInfo.RegionSettings.Elevation2NE = 34;
            m_scene.TerrainMaterials.SetMaterials(ids);

            RegionHandshakeArgs args = Arrive(UUID.Random()).RegionHandshakes.Last();

            Assert.That(args.terrainStartHeight0, Is.EqualTo(12f));
            Assert.That(args.terrainHeightRange3, Is.EqualTo(34f));
        }

        [Test]
        public void ClearingTheSetGoesBackToTheLegacyIdsAndTheLegacyColumnsWereNeverTouched()
        {
            UUID legacy = UUID.Random();
            m_scene.RegionInfo.RegionSettings.TerrainTexture1 = legacy;
            m_scene.TerrainMaterials.SetMaterials(Four());
            m_scene.TerrainMaterials.Clear();

            RegionHandshakeArgs args = Arrive(UUID.Random()).RegionHandshakes.Last();

            Assert.That(args.terrainDetail0, Is.EqualTo(legacy));
            Assert.That(m_scene.RegionInfo.RegionSettings.TerrainTexture1, Is.EqualTo(legacy));
        }

        [Test]
        public void AnUnavailableTableTellsTheLegacyIds()
        {
            SceneHelper.TearDownScene(m_scene);
            m_store = new RecordingDataStore { TerrainMaterialsFailing = true };
            m_scene = SceneHelper.CreateFullScene(9422, 1000, 1000, UUID.Random(), "Handshake Region", null, m_store);
            typeof(StorageManager).GetField("m_estateDataStore", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(m_scene.StorageManager, new NoEstateStore());
            m_estate = new EstateManagementModule();
            m_estate.Initialize(m_scene, new ConfigSource());

            RegionHandshakeArgs args = Arrive(UUID.Random()).RegionHandshakes.Last();

            Assert.That(DetailOf(args), Is.EqualTo(Legacy));
        }

        [Test]
        public void ATextureCommitSendsTheSetToEveryAgent()
        {
            MockClientAPI a = Arrive(UUID.Random()), b = Arrive(UUID.Random());
            UUID[] ids = Four();
            m_scene.TerrainMaterials.SetMaterials(ids);
            int before = a.RegionHandshakes.Count;

            m_estate.sendRegionHandshakeToAll();

            Assert.That(DetailOf(a.RegionHandshakes.Last()), Is.EqualTo(ids));
            Assert.That(DetailOf(b.RegionHandshakes.Last()), Is.EqualTo(ids));
            Assert.That(a.RegionHandshakes.Count, Is.EqualTo(before + 1));
        }

        // ---- the one more handshake

        [Test]
        public void TheFirstSimulatorFeaturesRequestOfAnAgentInARegionWithASetSendsThatAgentOneHandshakeAndNoOtherAgent()
        {
            m_scene.TerrainMaterials.SetMaterials(Four());
            UUID agent = UUID.Random(), other = UUID.Random();
            MockClientAPI client = Arrive(agent), bystander = Arrive(other);
            Caps caps = NewCaps(agent);
            int clientBefore = client.RegionHandshakes.Count, bystanderBefore = bystander.RegionHandshakes.Count;

            RequestFeatures(caps);

            Assert.That(client.RegionHandshakes.Count, Is.EqualTo(clientBefore + 1));
            Assert.That(DetailOf(client.RegionHandshakes.Last()), Is.EqualTo(m_scene.TerrainMaterials.Ids()));
            Assert.That(bystander.RegionHandshakes.Count, Is.EqualTo(bystanderBefore), "that agent alone");
        }

        [Test]
        public void TheExtraHandshakeIsSentOnceForEachCapsWhateverTheNumberOfRequests()
        {
            m_scene.TerrainMaterials.SetMaterials(Four());
            UUID agent = UUID.Random();
            MockClientAPI client = Arrive(agent);
            Caps caps = NewCaps(agent);
            int before = client.RegionHandshakes.Count;

            RequestFeatures(caps);
            RequestFeatures(caps);
            RequestFeatures(caps);

            Assert.That(client.RegionHandshakes.Count, Is.EqualTo(before + 1));
        }

        [Test]
        public void ANewCapsForTheSameAgentIsAnotherFirstRequest()
        {
            // A new circuit (a teleport back, a relog) has new capabilities: the viewer holds a new ModifyRegion URL and has to ask again.
            m_scene.TerrainMaterials.SetMaterials(Four());
            UUID agent = UUID.Random();
            MockClientAPI client = Arrive(agent);
            int before = client.RegionHandshakes.Count;

            RequestFeatures(NewCaps(agent));
            RequestFeatures(NewCaps(agent));

            Assert.That(client.RegionHandshakes.Count, Is.EqualTo(before + 2));
        }

        [Test]
        public void ARegionWithNoSetSendsNothingExtra()
        {
            UUID agent = UUID.Random();
            MockClientAPI client = Arrive(agent);
            Caps caps = NewCaps(agent);
            int before = client.RegionHandshakes.Count;

            RequestFeatures(caps);
            RequestFeatures(caps);

            Assert.That(client.RegionHandshakes.Count, Is.EqualTo(before));
        }

        [Test]
        public void ARequestWhoseAgentHasNoPresenceHereSendsNothingAndDoesNotThrow()
        {
            m_scene.TerrainMaterials.SetMaterials(Four());
            Caps caps = NewCaps(UUID.Random());

            Assert.DoesNotThrow(() => RequestFeatures(caps));
        }

        [Test]
        public void TheSetThatAppearsAfterTheFirstRequestIsNotSentAgainByASecondRequest()
        {
            // The first request in a region with no set spends the once; a set made later reaches the viewer through the commit's handshake, not through this trigger.
            UUID agent = UUID.Random();
            MockClientAPI client = Arrive(agent);
            Caps caps = NewCaps(agent);
            RequestFeatures(caps);
            m_scene.TerrainMaterials.SetMaterials(Four());
            int before = client.RegionHandshakes.Count;

            RequestFeatures(caps);

            Assert.That(client.RegionHandshakes.Count, Is.EqualTo(before));
        }

        // ---- the seed

        private string PostSeed(Caps caps, string body, long declared = -2)
        {
            RestStreamHandler handler = (RestStreamHandler)caps.CapsHandlers["SEED"].RequestHandler;
            byte[] bytes = Encoding.UTF8.GetBytes(body);
            FakeResponse response = new FakeResponse();
            byte[] answer = handler.Handle("/", new MemoryStream(bytes), new FakeRequest(declared == -2 ? bytes.Length : declared), response);
            LastSeedStatus = response.StatusCode;
            return Encoding.UTF8.GetString(answer);
        }

        private int LastSeedStatus;

        [Test]
        public void TheSeedRequestIsBoundedAt32KiB()
        {
            Caps caps = NewCaps(UUID.Random());

            Assert.That(((RestStreamHandler)caps.CapsHandlers["SEED"].RequestHandler).MaxRequestBytes, Is.EqualTo(32 * 1024));
        }

        [Test]
        public void AnyBodyWithinTheBoundIsIgnoredAndTheSeedIsAnswered()
        {
            Caps caps = NewCaps(UUID.Random());

            string plain = PostSeed(caps, "<llsd><array/></llsd>");
            string asked = PostSeed(caps, "<llsd><array><string>ModifyRegion</string></array></llsd>");
            string junk = PostSeed(caps, new string('x', 30 * 1024));
            string empty = PostSeed(caps, "");

            Assert.That(LastSeedStatus, Is.EqualTo(200));
            Assert.That(plain, Does.Contain("SimulatorFeatures"));
            Assert.That(asked, Is.EqualTo(plain), "what was asked changes nothing: every registered capability is answered");
            Assert.That(junk, Is.EqualTo(plain));
            Assert.That(empty, Is.EqualTo(plain));
        }

        [Test]
        public void ABodyOver32KiBIs413AndTheSeedIsNotAnswered()
        {
            Caps caps = NewCaps(UUID.Random());

            string answer = PostSeed(caps, new string('x', 32 * 1024 + 1));

            Assert.That(LastSeedStatus, Is.EqualTo(413));
            Assert.That(answer, Is.Empty);
        }

        [Test]
        public void ADeclaredLengthOver32KiBIs413WithoutReadingTheBody()
        {
            Caps caps = NewCaps(UUID.Random());

            PostSeed(caps, "<llsd/>", declared: 5L * 1024 * 1024);

            Assert.That(LastSeedStatus, Is.EqualTo(413));
        }
    }
}
