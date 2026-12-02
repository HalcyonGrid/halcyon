using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Data;
using Caps = Halcyon.Framework.Communications.Capabilities.Caps;
using CapsHandler = Halcyon.Framework.Communications.Capabilities.CapsHandler;
using Halcyon.Framework.Materials;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.Avatar.DisplayNames;
using Halcyon.Region.CoreModules.Capabilities;
using Halcyon.Region.CoreModules.World.Estate;
using Halcyon.Region.CoreModules.World.Permissions;
using Halcyon.Region.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests.CoreModules;
using Halcyon.Testing;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.Region.Tests.Terrain
{
    /// <summary>
    /// The <c>ModifyRegion</c> capability (handoff brief 61 stage T3, ADR 0043 point 6, Firestorm <c>llpbrterrainfeatures.cpp</c>: <c>queryRegionCoro</c>, <c>modifyRegionCoro</c>): <c>GET</c> is the
    /// region's four override maps for any agent that holds the capability; <c>POST</c> is the estate manager's, from a root agent, one rate-limit unit before the body is parsed, exactly four
    /// maps, all four or none. Through the real permissions module with <c>serverside_object_permissions</c> set.
    /// </summary>
    [TestFixture]
    public class TerrainModifyRegionTests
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
            public override string ContentType { get; set; }
        }

        private readonly UUID m_regionId = UUID.Random();
        private readonly UUID m_estateOwner = UUID.Random();
        private readonly UUID m_manager = UUID.Random();
        private readonly UUID m_god = UUID.Random();
        private readonly UUID m_stranger = UUID.Random();
        private readonly UUID m_parcelOwner = UUID.Random();

        private RecordingDataStore m_store;
        private Scene m_scene;
        private EstateManagementModule m_estate;
        private TerrainModifyRegionModule m_module;
        private AgentRateLimiter m_reads, m_posts;
        private readonly Dictionary<UUID, MockClientAPI> m_clients = new Dictionary<UUID, MockClientAPI>();

        [SetUp]
        public void SetUp()
        {
            m_clients.Clear();
            m_store = new RecordingDataStore();
            m_scene = SceneHelper.CreateFullScene(9431, 1000, 1000, m_regionId, "ModifyRegion Region", null, m_store);
            typeof(StorageManager).GetField("m_estateDataStore", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(m_scene.StorageManager, new NoEstateStore());

            ConfigSource startup = new ConfigSource();
            IConfig config = startup.AddConfig("Startup");
            config.Set("serverside_object_permissions", true);
            config.Set("allow_grid_gods", true);
            new PermissionsModule().Initialize(m_scene, startup);

            TestCommunicationsManager comms = (TestCommunicationsManager)m_scene.CommsManager;
            comms.Profiles.Set(m_god, 200);
            foreach (UUID agent in new[] { m_manager, m_stranger, m_parcelOwner, m_estateOwner })
                comms.Profiles.Set(agent, 0);
            m_scene.RegionInfo.EstateSettings.AddEstateManager(m_manager);
            m_scene.RegionInfo.EstateSettings.EstateOwner = m_estateOwner;

            m_estate = new EstateManagementModule();
            m_estate.Initialize(m_scene, new ConfigSource());
            m_scene.RegisterModuleInterface<IEstateModule>(m_estate);

            m_module = new TerrainModifyRegionModule();
            m_module.Initialize(startup);
            m_module.AddRegion(m_scene);
            m_module.RegionLoaded(m_scene);
            m_reads = new AgentRateLimiter();
            m_posts = new AgentRateLimiter();
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private MockClientAPI Viewer(UUID agent, bool child = false)
        {
            if (!m_clients.TryGetValue(agent, out MockClientAPI client))
                m_clients[agent] = client = TerrainTestViewers.Arrive(m_scene, agent, child);
            return client;
        }

        private TerrainModifyRegionModule.ModifyRegion For(UUID agent)
        {
            Viewer(agent);
            return new TerrainModifyRegionModule.ModifyRegion(m_scene, agent, m_reads, m_posts);
        }

        private static OSDMap Slot(float roughness)
        {
            return new GltfOverride { Roughness = roughness, BaseColorTransform = new GltfTextureTransform { Scale = new[] { 2f, 2f }, Rotation = 0.5f } }.ToLlsd();
        }

        private static string Body(params OSDMap[] maps)
        {
            OSDArray array = new OSDArray();
            foreach (OSDMap map in maps)
                array.Add(map);
            return OSDParser.SerializeLLSDXmlString(new OSDMap { ["overrides"] = array });
        }

        private static string Four(float roughness = 0.5f) { return Body(Slot(roughness), new OSDMap(), Slot(0.25f), new OSDMap()); }

        private static OSDMap Answer(TerrainModifyRegionModule.ModifyRegion.Reply reply) { return (OSDMap)reply.Body; }

        // ---- GET

        [Test]
        public void GetAnswersExactlyFourMapsAnEmptyOneForASlotWithNone()
        {
            TerrainModifyRegionModule.ModifyRegion.Reply reply = For(m_stranger).Get();

            Assert.That(reply.Status, Is.EqualTo(200));
            OSDMap answer = Answer(reply);
            Assert.That(answer["success"].AsBoolean(), Is.True);
            OSDArray overrides = (OSDArray)answer["overrides"];
            Assert.That(overrides.Count, Is.EqualTo(4));
            Assert.That(overrides.Cast<OSDMap>().Select(m => m.Count), Is.EqualTo(new[] { 0, 0, 0, 0 }));
        }

        [Test]
        public void GetCarriesTheStoredOverridesBySlot()
        {
            m_scene.TerrainMaterials.SetOverrides(new List<GltfOverride> { new GltfOverride { Face = 1, Roughness = 0.5f }, new GltfOverride { Face = 3, Metallic = 0.25f } });

            OSDArray overrides = (OSDArray)Answer(For(m_stranger).Get())["overrides"];

            Assert.That(((OSDMap)overrides[1])["rf"].AsReal(), Is.EqualTo(0.5));
            Assert.That(((OSDMap)overrides[3])["mf"].AsReal(), Is.EqualTo(0.25));
            Assert.That(((OSDMap)overrides[0]).Count, Is.EqualTo(0));
        }

        [Test]
        public void GetIsAnswerableToAChildAgentToo()
        {
            Viewer(m_stranger, child: true);

            Assert.That(new TerrainModifyRegionModule.ModifyRegion(m_scene, m_stranger, m_reads, m_posts).Get().Status, Is.EqualTo(200));
        }

        [Test]
        public void GetIsLimitedTo60AMinutePerAgent()
        {
            TerrainModifyRegionModule.ModifyRegion get = For(m_stranger);
            for (int i = 0; i < 60; i++)
                Assert.That(get.Get().Status, Is.EqualTo(200), "request " + i);

            Assert.That(get.Get().Status, Is.EqualTo(429));
            Assert.That(For(m_manager).Get().Status, Is.EqualTo(200), "per agent");
        }

        [Test]
        public void GetReadsNothingFromTheStoreOrTheAssets()
        {
            m_scene.TerrainMaterials.SetOverrides(new List<GltfOverride> { new GltfOverride { Face = 0, Roughness = 0.5f } });
            int loads = m_store.TerrainMaterialLoads;
            long reads = m_scene.StoredMaterialReads;

            For(m_stranger).Get();

            Assert.That(m_store.TerrainMaterialLoads, Is.EqualTo(loads));
            Assert.That(m_scene.StoredMaterialReads, Is.EqualTo(reads));
        }

        [Test]
        public void TheAnswerStaysSmallWhateverIsStored()
        {
            List<GltfOverride> worst = new List<GltfOverride>();
            for (uint face = 0; face < 4; face++)
            {
                GltfTextureTransform t = new GltfTextureTransform { Offset = new[] { -0.12345679f, -0.98765432f }, Scale = new[] { -0.33333334f, -0.66666669f }, Rotation = -0.12345679f };
                worst.Add(new GltfOverride
                {
                    Face = face, BaseColorTexture = Guid.NewGuid(), NormalTexture = Guid.NewGuid(), MetallicRoughnessTexture = Guid.NewGuid(), EmissiveTexture = Guid.NewGuid(),
                    BaseColor = new[] { 0.1234568f, 0.2345679f, 0.3456789f, 0.4567891f }, Emissive = new[] { 0.1234568f, 0.2345679f, 0.3456789f }, Metallic = 0.1234568f, Roughness = 0.1234568f,
                    AlphaMode = 2, AlphaCutoff = 0.1234568f, DoubleSided = true, BaseColorTransform = t, NormalTransform = t, MetallicRoughnessTransform = t, EmissiveTransform = t,
                });
            }
            m_scene.TerrainMaterials.SetOverrides(worst);

            string xml = OSDParser.SerializeLLSDXmlString(For(m_stranger).Get().Body);

            Assert.That(xml.Length, Is.LessThan(8 * 1024), "length " + xml.Length);
        }

        // ---- POST: who

        [Test]
        public void TheEstateOwnerAManagerAndAGodMayPost()
        {
            foreach (UUID who in new[] { m_manager, m_estateOwner, m_god })
            {
                m_scene.TerrainMaterials.Clear();
                Assert.That(For(who).Post(Four()).Status, Is.EqualTo(200), who.ToString());
                Assert.That(m_scene.TerrainMaterials.Overrides(), Has.Count.EqualTo(2));
            }
        }

        [Test]
        public void AStrangerAndAParcelOwnerAreRefusedWithNothingParsedOrChanged()
        {
            foreach (UUID who in new[] { m_stranger, m_parcelOwner })
            {
                Assert.That(For(who).Post(Four()).Status, Is.EqualTo(403), who.ToString());
                Assert.That(For(who).Post("this is not llsd").Status, Is.EqualTo(403), "refused before the body is read");
            }

            Assert.That(m_scene.TerrainMaterials.Overrides(), Is.Empty);
            Assert.That(m_store.TerrainMaterialStores, Is.EqualTo(0));
        }

        [Test]
        public void AChildAgentAndAnAgentWithNoPresenceAreRefusedEvenAManager()
        {
            Viewer(m_manager, child: true);
            Assert.That(new TerrainModifyRegionModule.ModifyRegion(m_scene, m_manager, m_reads, m_posts).Post(Four()).Status, Is.EqualTo(403), "a child agent");
            Assert.That(new TerrainModifyRegionModule.ModifyRegion(m_scene, m_god, m_reads, m_posts).Post(Four()).Status, Is.EqualTo(403), "a stale capability: no presence");
            Assert.That(m_scene.TerrainMaterials.Overrides(), Is.Empty);
        }

        // ---- POST: limits

        [Test]
        public void TheEleventhPostInAMinuteIs429AndNothingIsParsed()
        {
            TerrainModifyRegionModule.ModifyRegion post = For(m_manager);
            for (int i = 0; i < 10; i++)
                Assert.That(post.Post(Four(i / 100f)).Status, Is.EqualTo(200), "post " + i);

            Assert.That(post.Post(Four(0.9f)).Status, Is.EqualTo(429));
            Assert.That(post.Post("not even llsd").Status, Is.EqualTo(429));
            Assert.That(m_scene.TerrainMaterials.Overrides().First().Roughness, Is.EqualTo(0.09f), "the eleventh changed nothing");
        }

        [Test]
        public void ABodyThatCannotBeParsedStillCostsTheUnit()
        {
            TerrainModifyRegionModule.ModifyRegion post = For(m_manager);
            for (int i = 0; i < 10; i++)
                Assert.That(post.Post("garbage").Status, Is.EqualTo(400));

            Assert.That(post.Post(Four()).Status, Is.EqualTo(429), "the limit is taken before the parse");
        }

        [Test]
        public void ThePostersLimitIsPerAgent()
        {
            for (int i = 0; i < 10; i++)
                For(m_manager).Post("garbage");

            Assert.That(For(m_estateOwner).Post(Four()).Status, Is.EqualTo(200));
        }

        [Test]
        public void TheCapabilityIsRegisteredWithA16KiBBoundAndAGetBesideIt()
        {
            Caps caps = new Caps(m_scene.CommsManager.HttpServer, "caps-x", m_manager, "ModifyRegion Region");

            m_scene.EventManager.TriggerOnRegisterCaps(m_manager, caps);

            CapsHandler handler = caps.CapsHandlers["ModifyRegion"];
            Assert.That(((RestStreamHandler)handler.RequestHandler).MaxRequestBytes, Is.EqualTo(16 * 1024), "a body over it is 413, unread");
            Assert.That(handler.RequestHandler.HttpMethod, Is.EqualTo("POST"));
            Assert.That(handler.AdditionalHandlers.Select(h => h.HttpMethod), Is.EqualTo(new[] { "GET" }));
            Assert.That(handler.AdditionalHandlers[0].Path, Is.EqualTo(handler.RequestHandler.Path), "one URL for both verbs");
        }

        [Test]
        public void ABodyOf5MiBSentToTheGetIsRefusedWith413AndNeverRead()
        {
            // Review finding: the GET had no bound, so RestStreamHandler read the whole body into memory before Get() took the agent's unit.
            Caps caps = new Caps(m_scene.CommsManager.HttpServer, "caps-g", m_manager, "ModifyRegion Region");
            m_scene.EventManager.TriggerOnRegisterCaps(m_manager, caps);
            RestStreamHandler get = (RestStreamHandler)caps.CapsHandlers["ModifyRegion"].AdditionalHandlers.Single();
            Assert.That(get.HttpMethod, Is.EqualTo("GET"));
            ReadCountingStream body = new ReadCountingStream(5 * 1024 * 1024);
            FakeResponse response = new FakeResponse();

            byte[] answer = get.Handle(get.Path, body, new FakeRequest(-1), response);

            Assert.That(response.StatusCode, Is.EqualTo(413));
            Assert.That(answer, Is.Empty);
            Assert.That(body.BytesRead, Is.LessThan(64 * 1024), "refused unread: no more than a chunk past the bound");
        }

        [Test]
        public void AGetWithNoBodyIsStillAnswered()
        {
            Caps caps = new Caps(m_scene.CommsManager.HttpServer, "caps-h", m_manager, "ModifyRegion Region");
            m_scene.EventManager.TriggerOnRegisterCaps(m_manager, caps);
            RestStreamHandler get = (RestStreamHandler)caps.CapsHandlers["ModifyRegion"].AdditionalHandlers.Single();
            FakeResponse response = new FakeResponse();

            byte[] answer = get.Handle(get.Path, new System.IO.MemoryStream(), new FakeRequest(0), response);

            Assert.That(response.StatusCode, Is.EqualTo(200));
            Assert.That(Encoding.UTF8.GetString(answer), Does.Contain("overrides"));
        }

        /// <summary>A body of the given length that counts what is read from it.</summary>
        private sealed class ReadCountingStream : System.IO.Stream
        {
            private readonly long m_length;
            public long BytesRead { get; private set; }
            public ReadCountingStream(long length) { m_length = length; }
            public override int Read(byte[] buffer, int offset, int count)
            {
                int n = (int)Math.Min(count, m_length - BytesRead);
                BytesRead += n;
                return n;
            }
            public override bool CanRead { get { return true; } }
            public override bool CanSeek { get { return false; } }
            public override bool CanWrite { get { return false; } }
            public override long Length { get { return m_length; } }
            public override long Position { get { return BytesRead; } set { throw new NotSupportedException(); } }
            public override void Flush() { }
            public override long Seek(long offset, System.IO.SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
            public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
        }

        [Test]
        public void TheHandlerIsRemovedWithTheAgentsCapabilities()
        {
            Caps caps = new Caps(m_scene.CommsManager.HttpServer, "caps-y", m_manager, "ModifyRegion Region");
            m_scene.EventManager.TriggerOnRegisterCaps(m_manager, caps);
            string path = caps.CapsHandlers["ModifyRegion"].RequestHandler.Path;
            Assert.That(((BaseHttpServer)m_scene.CommsManager.HttpServer).GetStreamHandlerKeys().Count(k => k.EndsWith(":" + path)), Is.EqualTo(2));

            caps.DeregisterHandlers();

            Assert.That(((BaseHttpServer)m_scene.CommsManager.HttpServer).GetStreamHandlerKeys().Where(k => k.EndsWith(":" + path)), Is.Empty);
        }

        [Test]
        public void ARegionWhoseTableIsUnavailableRegistersNothing()
        {
            SceneHelper.TearDownScene(m_scene);
            SetUpUnavailable();
            Caps caps = new Caps(m_scene.CommsManager.HttpServer, "caps-z", m_manager, "ModifyRegion Region");

            m_scene.EventManager.TriggerOnRegisterCaps(m_manager, caps);

            Assert.That(caps.CapsHandlers.ContainsCap("ModifyRegion"), Is.False);
        }

        private void SetUpUnavailable()
        {
            m_clients.Clear();
            m_store = new RecordingDataStore { TerrainMaterialsFailing = true };
            m_scene = SceneHelper.CreateFullScene(9432, 1000, 1000, UUID.Random(), "ModifyRegion Region", null, m_store);
            m_module = new TerrainModifyRegionModule();
            m_module.Initialize(new ConfigSource());
            m_module.AddRegion(m_scene);
            m_module.RegionLoaded(m_scene);
        }

        // ---- POST: the body

        [Test]
        public void ABodyThatIsNotLlsdXmlIs400WithAFixedPhraseAndChangesNothing()
        {
            foreach (string bad in new[] { "", "not llsd", "<llsd><map><key>overrides</key><array></array></map></llsd><!DOCTYPE x>", "{'overrides':[{},{},{},{}]}", "<llsd><array/></llsd>", "<llsd><map/></llsd>", "<llsd><integer>1</integer></llsd>" })
            {
                MockPost(bad, out int status, out OSDMap answer);
                Assert.That(status, Is.EqualTo(400), bad);
                Assert.That(answer["success"].AsBoolean(), Is.False);
                Assert.That(answer["message"].AsString(), Is.Not.Empty);
            }
            Assert.That(m_scene.TerrainMaterials.Overrides(), Is.Empty);
        }

        private void MockPost(string body, out int status, out OSDMap answer)
        {
            m_posts = new AgentRateLimiter();   // each case a fresh budget
            TerrainModifyRegionModule.ModifyRegion.Reply reply = For(m_manager).Post(body);
            status = reply.Status;
            answer = reply.Body as OSDMap ?? new OSDMap();
        }

        [Test]
        public void ThreeMapsAndFiveMapsAreRefusedAndNothingIsApplied()
        {
            MockPost(Body(Slot(0.5f), Slot(0.5f), Slot(0.5f)), out int three, out _);
            MockPost(Body(Slot(0.5f), Slot(0.5f), Slot(0.5f), Slot(0.5f), Slot(0.5f)), out int five, out _);
            MockPost(Body(), out int none, out _);

            Assert.That(new[] { three, five, none }, Is.EqualTo(new[] { 400, 400, 400 }));
            Assert.That(m_scene.TerrainMaterials.Overrides(), Is.Empty);
        }

        [Test]
        public void AnEntryThatIsNotAMapIsRefused()
        {
            OSDArray array = new OSDArray { Slot(0.5f), OSD.FromString("x"), new OSDMap(), new OSDMap() };
            string body = OSDParser.SerializeLLSDXmlString(new OSDMap { ["overrides"] = array });

            MockPost(body, out int status, out _);

            Assert.That(status, Is.EqualTo(400));
            Assert.That(m_scene.TerrainMaterials.Overrides(), Is.Empty);
        }

        [Test]
        public void OneBadMapAppliesNoneOfTheFour()
        {
            OSDMap bad = new OSDMap { ["mf"] = OSD.FromString("not a number") };

            MockPost(Body(Slot(0.5f), Slot(0.6f), bad, Slot(0.7f)), out int status, out _);

            Assert.That(status, Is.EqualTo(400));
            Assert.That(m_scene.TerrainMaterials.Overrides(), Is.Empty, "all four or none");
            Assert.That(m_store.TerrainMaterialStores, Is.EqualTo(0));
        }

        [Test]
        public void ANumberThatIsNotFiniteIsRefusedWhole()
        {
            OSDMap nan = new OSDMap { ["rf"] = OSD.FromReal(double.NaN) };

            MockPost(Body(Slot(0.5f), nan, new OSDMap(), new OSDMap()), out int status, out _);

            Assert.That(status, Is.EqualTo(400));
            Assert.That(m_scene.TerrainMaterials.Overrides(), Is.Empty);
        }

        [Test]
        public void ATextLongerThanTheGuardAllowsIsRefused()
        {
            OSDMap longText = new OSDMap { ["unknown"] = OSD.FromString(new string('x', 5000)) };

            MockPost(Body(longText, new OSDMap(), new OSDMap(), new OSDMap()), out int status, out _);

            Assert.That(status, Is.EqualTo(400));
        }

        // ---- POST: what it does

        [Test]
        public void AGoodPostIsStoredBySlotWhetherOrNotTheRegionHasASet()
        {
            Assert.That(m_scene.TerrainMaterials.HasMaterials, Is.False);

            TerrainModifyRegionModule.ModifyRegion.Reply reply = For(m_manager).Post(Four(0.5f));

            Assert.That(reply.Status, Is.EqualTo(200));
            Assert.That(Answer(reply)["success"].AsBoolean(), Is.True);
            Assert.That(m_scene.TerrainMaterials.Overrides().Select(o => o.Face), Is.EqualTo(new uint[] { 0, 2 }));
            Assert.That(m_store.LoadTerrainMaterials(m_regionId).Overrides, Has.Count.EqualTo(2));
        }

        [Test]
        public void ATerrainTabsBodyOfTransformsOnFourInfosIsStored()
        {
            GltfTextureTransform t = new GltfTextureTransform { Offset = new[] { 1f, 2f }, Scale = new[] { 3f, 4f }, Rotation = 0.5f };
            OSDMap slot = new GltfOverride { BaseColorTransform = t, NormalTransform = t, MetallicRoughnessTransform = t, EmissiveTransform = t }.ToLlsd();

            Assert.That(For(m_manager).Post(Body(slot, slot, slot, slot)).Status, Is.EqualTo(200));

            Assert.That(m_scene.TerrainMaterials.Overrides(), Has.Count.EqualTo(4));
            Assert.That(m_scene.TerrainMaterials.Overrides()[3].EmissiveTransform.Scale, Is.EqualTo(new[] { 3f, 4f }));
        }

        [Test]
        public void AnUnchangedPostIs200WritesNothingAndSendsNoHandshake()
        {
            Viewer(m_stranger);
            For(m_manager).Post(Four());
            int stores = m_store.TerrainMaterialStores;
            int handshakes = Viewer(m_stranger).RegionHandshakes.Count;

            TerrainModifyRegionModule.ModifyRegion.Reply reply = For(m_manager).Post(Four());

            Assert.That(reply.Status, Is.EqualTo(200));
            Assert.That(Answer(reply)["success"].AsBoolean(), Is.True);
            Assert.That(m_store.TerrainMaterialStores, Is.EqualTo(stores));
            Assert.That(Viewer(m_stranger).RegionHandshakes.Count, Is.EqualTo(handshakes));
        }

        [Test]
        public void AnEffectivePostSendsOneHandshakeToEveryAgentRootAndChild()
        {
            MockClientAPI root = Viewer(m_stranger);
            MockClientAPI child = Viewer(m_parcelOwner, child: true);
            int rootBefore = root.RegionHandshakes.Count, childBefore = child.RegionHandshakes.Count;

            For(m_manager).Post(Four());

            Assert.That(root.RegionHandshakes.Count, Is.EqualTo(rootBefore + 1));
            Assert.That(child.RegionHandshakes.Count, Is.EqualTo(childBefore + 1));
        }

        [Test]
        public void AStoreFailureIs500WithTheFixedPhraseAndMemoryUnchanged()
        {
            For(m_manager).Post(Four(0.5f));
            m_store.TerrainMaterialsFailing = true;
            int handshakes = Viewer(m_stranger).RegionHandshakes.Count;

            TerrainModifyRegionModule.ModifyRegion.Reply reply = For(m_manager).Post(Four(0.9f));

            Assert.That(reply.Status, Is.EqualTo(500));
            Assert.That(Answer(reply)["success"].AsBoolean(), Is.False);
            Assert.That(m_scene.TerrainMaterials.Overrides().First().Roughness, Is.EqualTo(0.5f));
            Assert.That(Viewer(m_stranger).RegionHandshakes.Count, Is.EqualTo(handshakes), "nobody is told of a change that did not happen");
        }

        [Test]
        public void APostBeforeAnySetIsStoredAndASetMadeLaterKeepsIt()
        {
            For(m_manager).Post(Four(0.5f));

            m_scene.TerrainMaterials.SetMaterials(new[] { UUID.Random(), UUID.Random(), UUID.Random(), UUID.Random() });

            Assert.That(m_scene.TerrainMaterials.Overrides(), Has.Count.EqualTo(2));
        }

        [Test]
        public void ARepliesBodyNeverCarriesTheCapabilityOrTheRequest()
        {
            string body = Four();
            TerrainModifyRegionModule.ModifyRegion.Reply reply = For(m_manager).Post("<llsd>" + new string('x', 20) + "</llsd>");

            Assert.That(OSDParser.SerializeLLSDXmlString(reply.Body), Does.Not.Contain("xxxx"));
            Assert.That(body, Is.Not.Empty);
        }

        // ---- the announcement

        [Test]
        public void BothTerrainKeysAreAnnouncedTogetherWhenTheWholePathWorks()
        {
            SimulatorFeaturesModule features = Features();

            Assert.That(features.GetFeatures()["PBRTerrainEnabled"].AsBoolean(), Is.True);
            Assert.That(features.GetFeatures()["PBRTerrainTransformsEnabled"].AsBoolean(), Is.True);
        }

        private SimulatorFeaturesModule Features()
        {
            SimulatorFeaturesModule features = new SimulatorFeaturesModule();
            features.Initialize(new ConfigSource());
            features.AddRegion(m_scene);
            // The terrain module finds the features module when the region has loaded.
            TerrainModifyRegionModule module = new TerrainModifyRegionModule();
            module.Initialize(new ConfigSource());
            module.AddRegion(m_scene);
            module.RegionLoaded(m_scene);
            return features;
        }

        [Test]
        public void NeitherKeyIsAnnouncedWhenTheTableIsUnavailable()
        {
            SceneHelper.TearDownScene(m_scene);
            m_store = new RecordingDataStore { TerrainMaterialsFailing = true };
            m_scene = SceneHelper.CreateFullScene(9433, 1000, 1000, UUID.Random(), "ModifyRegion Region", null, m_store);

            OSDMap features = Features().GetFeatures();

            Assert.That(features.ContainsKey("PBRTerrainEnabled"), Is.False);
            Assert.That(features.ContainsKey("PBRTerrainTransformsEnabled"), Is.False);
        }

        [Test]
        public void TheKeysAreRemovedWhenTheRegionGoes()
        {
            SimulatorFeaturesModule features = Features();
            TerrainModifyRegionModule module = new TerrainModifyRegionModule();
            module.Initialize(new ConfigSource());
            module.AddRegion(m_scene);
            module.RegionLoaded(m_scene);

            module.RemoveRegion(m_scene);

            Assert.That(features.GetFeatures().ContainsKey("PBRTerrainEnabled"), Is.False);
            Assert.That(features.GetFeatures().ContainsKey("PBRTerrainTransformsEnabled"), Is.False);
        }
    }
}
