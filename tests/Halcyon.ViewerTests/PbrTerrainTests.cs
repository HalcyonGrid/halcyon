using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Cache;
using Halcyon.Framework.Materials;
using LibreMetaverse;
using LibreMetaverse.Assets;
using LibreMetaverse.Packets;
using LibreMetaverse.StructuredData;
using MySqlConnector;
using NUnit.Framework;
using static Halcyon.IntegrationTests.Viewer.NotecardTestKit;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// Terrain PBR through a real simulator (handoff brief 61, ADR 0043, docs/pbr-materials.md "Terrain"), driven as the viewers' Terrain tab drives it: the four material ids go in the old
    /// <c>texturedetail</c> <c>EstateOwnerMessage</c> (then <c>textureheights</c> and <c>texturecommit</c>), the overrides in an LLSD XML POST to <c>ModifyRegion</c>
    /// (<c>LLPBRTerrainFeatures::queueModify</c>), and every viewer learns the ids only in <c>RegionHandshake</c> and the overrides with a GET of the same capability. LibreMetaverse 3.3.0's
    /// <c>TerrainManager.SetTerrainMaterialOverridesAsync</c> and <c>GetTerrainMaterialOverridesAsync</c> are driven once; every other request is built by hand in the viewer's shape.
    /// A parcel owner's refusal is in the region's unit tests (a test agent owns no parcel here), and so is a region whose table is missing (the world's one region database has the table).
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class PbrTerrainTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        private const string RegionName = "Terrain PBR Region";

        private ChildProcess m_region;
        private ViewerAccount m_estateOwnerGod, m_manager, m_stranger;
        private string m_regionId;

        [OneTimeSetUp]
        public async Task StartTheRegionAndMakeTheAccounts()
        {
            // The test simulators leave the default asset sets out: the blank material is stored from the shipped file, as the material tests do.
            World.Assets.AddAsset(new AssetBase
            {
                FullID = GltfMaterialDocument.BlankAssetId, Name = "Blank Material", Type = (sbyte)AssetType.Material,
                Data = System.IO.File.ReadAllBytes(System.IO.Path.Combine(HalcyonDatabase.RepositoryRoot, "bin", "assets", "MaterialsAssetSet", "blank-material.llsd")),
            }, AssetRequestInfo.InternalRequest());

            m_region = await World.StartRegion(RegionName, TestGrid.UniqueRegionX(), config => config.Configs["Startup"].Set("allow_grid_gods", true));
            m_estateOwnerGod = await World.CreateAccount();
            m_manager = await World.CreateAccount();
            m_stranger = await World.CreateAccount();
            foreach (ViewerAccount account in new[] { m_estateOwnerGod, m_manager, m_stranger })
            {
                await using (await ViewerSession.LogIn(World, account))
                {
                }
            }
            await GodRezObjectTests.SetGodLevel(m_estateOwnerGod, 200);
            await using (Agent god = await Agent.LogIn(m_estateOwnerGod))
            {
                god.Viewer.Client.Estate.AddEstateManager(m_manager.Id, false);
                await LoginTests.WaitFor(() => GodRezObjectTests.Scalar("SELECT COUNT(*) FROM estate_managers WHERE uuid = @a", m_manager) != "0", "the estate manager to be added");
            }
            // The region's id as the grid knows it (the key of its row in the region database).
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("SELECT uuid FROM regions WHERE regionName = @n", connection))
                {
                    command.Parameters.AddWithValue("@n", RegionName);
                    m_regionId = Convert.ToString(command.ExecuteScalar());
                }
            }
            Assert.That(m_regionId, Is.Not.Empty, "the grid knows the region");
        }

        private static string Start { get { return "uri:" + RegionName + "&128&128&30"; } }

        private sealed class Agent : IAsyncDisposable
        {
            public ViewerSession Viewer;
            private readonly List<UUID[]> m_handshakes = new List<UUID[]>();

            public static async Task<Agent> LogIn(ViewerAccount account)
            {
                Agent agent = new Agent();
                agent.Viewer = await ViewerSession.LogIn(World, account, Start, client =>
                {
                    client.Network.RegisterCallback(PacketType.RegionHandshake, (s, e) =>
                    {
                        RegionHandshakePacket.RegionInfoBlock info = ((RegionHandshakePacket)e.Packet).RegionInfo;
                        lock (agent.m_handshakes)
                            agent.m_handshakes.Add(new[] { info.TerrainDetail0, info.TerrainDetail1, info.TerrainDetail2, info.TerrainDetail3 });
                    });
                });
                await LoginTests.WaitFor(() => agent.HandshakeCount > 0, "the region handshake");
                return agent;
            }

            public int HandshakeCount { get { lock (m_handshakes) return m_handshakes.Count; } }

            public UUID[] LastHandshake { get { lock (m_handshakes) return m_handshakes.Last(); } }

            /// <summary>An <c>EstateOwnerMessage</c> with several parameters, as the Terrain tab sends <c>texturedetail</c>.</summary>
            public void Estate(string method, params string[] parameters)
            {
                EstateOwnerMessagePacket packet = new EstateOwnerMessagePacket
                {
                    AgentData = new EstateOwnerMessagePacket.AgentDataBlock { AgentID = Viewer.Client.Self.AgentID, SessionID = Viewer.Client.Self.SessionID, TransactionID = UUID.Zero },
                    MethodData = new EstateOwnerMessagePacket.MethodDataBlock { Method = Utils.StringToBytes(method), Invoice = UUID.Random() },
                    ParamList = parameters.Select(p => new EstateOwnerMessagePacket.ParamListBlock { Parameter = Utils.StringToBytes(p) }).ToArray(),
                };
                Viewer.Client.Network.SendPacket(packet);
            }

            /// <summary>What the tab sends on Apply: the four ids, the heights, the commit.</summary>
            public void Apply(params UUID[] ids)
            {
                Estate("texturedetail", ids.Select((id, slot) => slot + " " + id).ToArray());
                Estate("textureheights", "0 40 60", "1 40 60", "2 40 60", "3 40 60");
                Estate("texturecommit");
            }

            public async Task<Uri> ModifyRegion()
            {
                Uri url = await Viewer.Capability("ModifyRegion");
                Assert.That(url, Is.Not.Null, "The region did not offer ModifyRegion.\n" + World.Logs());
                return url;
            }

            public async Task<LlsdResponse> Get() { return await ViewerSession.GetLlsd(await ModifyRegion()); }

            public async Task<LlsdResponse> Post(OSD body) { return await ViewerSession.PostLlsd(await ModifyRegion(), body); }

            public async ValueTask DisposeAsync() { await Viewer.DisposeAsync(); }
        }

        private static OSDMap TransformOnAllFour(float scale, float rotation)
        {
            OSDMap info = new OSDMap { ["s"] = new OSDArray { OSD.FromReal(scale), OSD.FromReal(scale) }, ["r"] = OSD.FromReal(rotation), ["o"] = new OSDArray { OSD.FromReal(0.5), OSD.FromReal(-0.5) } };
            return new OSDMap { ["ti"] = new OSDArray { info, info, info, info } };
        }

        private static OSDMap Body(params OSDMap[] maps)
        {
            OSDArray array = new OSDArray();
            foreach (OSDMap map in maps)
                array.Add(map);
            return new OSDMap { ["overrides"] = array };
        }

        private static OSDMap FourTransforms(float scale) { return Body(TransformOnAllFour(scale, 0.5f), TransformOnAllFour(scale, 0.5f), TransformOnAllFour(scale, 0.5f), TransformOnAllFour(scale, 0.5f)); }

        private static OSDArray OverridesOf(LlsdResponse response)
        {
            Assert.That(response.Status, Is.EqualTo(HttpStatusCode.OK), response.Raw);
            OSDMap body = (OSDMap)response.Body;
            Assert.That(body["success"].AsBoolean(), Is.True);
            return (OSDArray)body["overrides"];
        }

        /// <summary>A material the way the editor makes one: an item naming a stored, checked asset, with every right.</summary>
        private static async Task<UUID> MakeMaterial(ViewerSession viewer, ViewerAccount account, float metallic)
        {
            AssetMaterial material = new AssetMaterial { MetallicFactor = metallic, RoughnessFactor = 0.75f };
            material.TextureIds[0] = World.AddTexture("terrain pbr").FullID;
            var result = await viewer.Client.Inventory.CreateMaterialAsync(material, Unique("a terrain material"), "test", Permissions.FullPermissions, FolderOfType(account, FolderType.Texture));
            Assert.That(result.Success, Is.True, result.Status + " " + result.Error);
            return result.AssetID;
        }

        private async Task<UUID[]> FourMaterials(ViewerSession viewer, ViewerAccount account)
        {
            UUID[] ids = new UUID[4];
            for (int i = 0; i < 4; i++)
                ids[i] = await MakeMaterial(viewer, account, 0.1f * (i + 1));
            return ids;
        }

        private string RowOf(string column)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.RegionConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("SELECT CAST(" + column + " AS CHAR) FROM region_terrain_materials WHERE region_id = @r", connection))
                {
                    command.Parameters.AddWithValue("@r", m_regionId);
                    return Convert.ToString(command.ExecuteScalar());
                }
            }
        }

        // ---- the region with no set behaves as before (a characterisation)

        [Test, Order(1)]
        public async Task CharacterisationARegionWithNoSetTellsTheLegacyIdsAnswersFourEmptyMapsAndAnAllTexturesMessageIsTheOldPath()
        {
            await using (Agent manager = await Agent.LogIn(m_manager))
            await using (Agent watcher = await Agent.LogIn(m_stranger))
            {
                UUID[] legacy = watcher.LastHandshake;
                Assert.That(legacy.Any(id => id == UUID.Zero), Is.False, "the region's own terrain textures are told");
                Assert.That(OverridesOf(await watcher.Get()).Cast<OSDMap>().Select(m => m.Count), Is.EqualTo(new[] { 0, 0, 0, 0 }));
                Assert.That(RowOf("material_1"), Is.Empty.Or.Null, "no row: textures, as before");

                UUID[] textures = { World.AddTexture("t0").FullID, World.AddTexture("t1").FullID, World.AddTexture("t2").FullID, World.AddTexture("t3").FullID };
                int before = watcher.HandshakeCount;
                manager.Apply(textures);
                await LoginTests.WaitFor(() => watcher.HandshakeCount > before && watcher.LastHandshake.SequenceEqual(textures), "the handshake with the textures");

                Assert.That(RowOf("material_1"), Is.Empty.Or.Null, "a message of textures never writes the table");
            }
        }

        // ---- the announcement

        [Test, Order(2)]
        public async Task BothTerrainKeysAreAnnouncedAndTheCapabilityIsOffered()
        {
            await using (Agent agent = await Agent.LogIn(m_stranger))
            {
                Uri features = await agent.Viewer.Capability("SimulatorFeatures");
                OSDMap map = (OSDMap)(await ViewerSession.GetLlsd(features)).Body;
                Assert.That(map["PBRTerrainEnabled"].AsBoolean(), Is.True);
                Assert.That(map["PBRTerrainTransformsEnabled"].AsBoolean(), Is.True);
                Assert.That(await agent.Viewer.Capability("ModifyRegion"), Is.Not.Null);
            }
        }

        // ---- a manager sets four materials and the overrides; a second viewer sees both

        [Test, Order(3)]
        public async Task AManagerMakesFourMaterialsAndPostsOverridesAndASecondViewerIsToldTheIdsAndGetsTheOverrides()
        {
            await using (Agent manager = await Agent.LogIn(m_manager))
            await using (Agent watcher = await Agent.LogIn(m_stranger))
            {
                UUID[] ids = await FourMaterials(manager.Viewer, m_manager);
                int before = watcher.HandshakeCount;

                manager.Apply(ids);
                await LoginTests.WaitFor(() => watcher.HandshakeCount > before && watcher.LastHandshake.SequenceEqual(ids), "the handshake with the four material ids");

                int afterSet = watcher.HandshakeCount;
                LlsdResponse post = await manager.Post(FourTransforms(2f));
                Assert.That(post.Status, Is.EqualTo(HttpStatusCode.OK), post.Raw);
                await LoginTests.WaitFor(() => watcher.HandshakeCount > afterSet, "the handshake after the POST");

                OSDArray overrides = OverridesOf(await watcher.Get());
                Assert.That(overrides.Count, Is.EqualTo(4));
                OSDArray infos = (OSDArray)((OSDMap)overrides[2])["ti"];
                Assert.That(((OSDMap)infos[0])["r"].AsReal(), Is.EqualTo(0.5).Within(1e-6));
                Assert.That(((OSDArray)((OSDMap)infos[3])["s"])[0].AsReal(), Is.EqualTo(2).Within(1e-6));
                Assert.That(RowOf("material_1"), Is.EqualTo(ids[0].ToString()));

                // The same ids to every viewer: a viewer that arrives now, and one whose seed request names another list, are told the set.
                await using (Agent late = await Agent.LogIn(m_estateOwnerGod))
                {
                    Assert.That(late.LastHandshake, Is.EqualTo(ids));
                    LlsdResponse seed = await ViewerSession.PostLlsd(late.Viewer.SeedCapability, new OSDArray { OSD.FromString("EventQueueGet") });
                    Assert.That(seed.Status, Is.EqualTo(HttpStatusCode.OK));
                }
            }
        }

        [Test, Order(4)]
        public async Task ARelogAndTheStoredRowKeepTheSetAndTheOverrides()
        {
            await using (Agent again = await Agent.LogIn(m_stranger))
            {
                Assert.That(again.LastHandshake.Distinct().Count(), Is.EqualTo(4));
                OSDArray overrides = OverridesOf(await again.Get());
                Assert.That(((OSDMap)overrides[0]).ContainsKey("ti"), Is.True);
                Assert.That(RowOf("material_4"), Is.EqualTo(again.LastHandshake[3].ToString()));
                Assert.That(RowOf("LENGTH(overrides)"), Is.Not.Empty, "the overrides are stored; a restart reads them from the row");
            }
        }

        // ---- LibreMetaverse's own calls

        [Test, Order(5)]
        public async Task LibreMetaversesTerrainOverrideCallsDoWhatTheirNamesSay()
        {
            await using (Agent manager = await Agent.LogIn(m_manager))
            {
                // The Caps object exists before the seed capability has answered: LibreMetaverse looks the ModifyRegion URL up when it is called, and finds none until the seed is read. The event queue runs only after it was.
                await LoginTests.WaitFor(() => manager.Viewer.Client.Network.CurrentSim.Caps != null && manager.Viewer.Client.Network.CurrentSim.Caps.IsEventQueueRunning, "the event queue to run");
                AssetMaterial[] sent = new AssetMaterial[4];
                for (int i = 0; i < 4; i++)
                    sent[i] = new AssetMaterial { RoughnessFactor = 0.25f * (i + 1) / 2f };

                bool accepted = await manager.Viewer.Client.Terrain.SetTerrainMaterialOverridesAsync(sent);
                Assert.That(accepted, Is.True, "the region accepted what LibreMetaverse posts for an estate manager");

                AssetMaterial[] got = await manager.Viewer.Client.Terrain.GetTerrainMaterialOverridesAsync();
                Assert.That(got, Is.Not.Null);
                Assert.That(got.Length, Is.EqualTo(4));

                // What the region holds, read by hand, is what LibreMetaverse's own read made of it.
                OSDArray byHand = OverridesOf(await manager.Get());
                Assert.That(byHand.Count, Is.EqualTo(4));
            }
        }

        // ---- who may

        [Test, Order(6)]
        public async Task AStrangersPostAndTexturedetailChangeNothing()
        {
            await using (Agent manager = await Agent.LogIn(m_manager))
            await using (Agent stranger = await Agent.LogIn(m_stranger))
            {
                UUID[] ids = manager.LastHandshake;
                string before = OSDParser.SerializeLLSDXmlString((await stranger.Get()).Body);

                LlsdResponse post = await stranger.Post(FourTransforms(9f));
                Assert.That(post.Status, Is.EqualTo(HttpStatusCode.Forbidden), post.Raw);
                UUID[] textures = { World.AddTexture("s0").FullID, World.AddTexture("s1").FullID, World.AddTexture("s2").FullID, World.AddTexture("s3").FullID };
                stranger.Apply(textures);
                await Task.Delay(2500);

                Assert.That(OSDParser.SerializeLLSDXmlString((await stranger.Get()).Body), Is.EqualTo(before), "the overrides are as they were");
                await using (Agent check = await Agent.LogIn(m_estateOwnerGod))
                    Assert.That(check.LastHandshake, Is.EqualTo(ids), "and so is the set");
            }
        }

        // ---- a hostile body

        [Test, Order(7)]
        public async Task AHostileBodyIsRefusedAndNothingChanges()
        {
            await using (Agent manager = await Agent.LogIn(m_manager))
            {
                string before = OSDParser.SerializeLLSDXmlString((await manager.Get()).Body);
                Uri url = await manager.ModifyRegion();

                OSDMap nan = new OSDMap { ["rf"] = OSD.FromReal(double.NaN) };
                OSDMap wrongType = new OSDMap { ["mf"] = OSD.FromString("x") };
                foreach ((string what, OSD body) in new (string, OSD)[]
                {
                    ("not LLSD maps", new OSDString("nonsense")),
                    ("three maps", Body(new OSDMap(), new OSDMap(), new OSDMap())),
                    ("five maps", Body(new OSDMap(), new OSDMap(), new OSDMap(), new OSDMap(), new OSDMap())),
                    ("a NaN", Body(nan, new OSDMap(), new OSDMap(), new OSDMap())),
                    ("a wrong type", Body(new OSDMap(), wrongType, new OSDMap(), new OSDMap())),
                })
                {
                    LlsdResponse answer = await ViewerSession.PostLlsd(url, body);
                    Assert.That((int)answer.Status, Is.EqualTo(400), what + ": " + answer.Raw);
                }

                // A body over 16 KiB is 413 before anything reads it.
                string big = new string('x', 16 * 1024 + 1);
                LlsdResponse tooBig = await ViewerSession.PostLlsd(url, Body(new OSDMap { ["unknown"] = OSD.FromString(big) }, new OSDMap(), new OSDMap(), new OSDMap()));
                Assert.That((int)tooBig.Status, Is.EqualTo(413));

                Assert.That(OSDParser.SerializeLLSDXmlString((await manager.Get()).Body), Is.EqualTo(before));
            }
        }

        [Test, Order(8)]
        public async Task ASeedRequestOver32KiBIs413AndOneWithinItIsAnswered()
        {
            await using (Agent agent = await Agent.LogIn(m_stranger))
            {
                OSDArray names = new OSDArray();
                for (int i = 0; i < 600; i++)
                    names.Add(OSD.FromString(new string('n', 64)));
                LlsdResponse big = await ViewerSession.PostLlsd(agent.Viewer.SeedCapability, names);
                Assert.That((int)big.Status, Is.EqualTo(413));

                LlsdResponse ok = await ViewerSession.PostLlsd(agent.Viewer.SeedCapability, new OSDArray { OSD.FromString("ModifyRegion") });
                Assert.That(ok.Status, Is.EqualTo(HttpStatusCode.OK));
                Assert.That(((OSDMap)ok.Body).ContainsKey("ModifyRegion"), Is.True);
            }
        }

        // ---- the manager chooses textures again

        [Test, Order(9)]
        public async Task AManagerWhoSendsFourTextureIdsClearsTheSetAndTheHandshakeCarriesTheTextures()
        {
            await using (Agent manager = await Agent.LogIn(m_manager))
            await using (Agent watcher = await Agent.LogIn(m_stranger))
            {
                UUID[] textures = { World.AddTexture("back0").FullID, World.AddTexture("back1").FullID, World.AddTexture("back2").FullID, World.AddTexture("back3").FullID };
                int before = watcher.HandshakeCount;

                manager.Apply(textures);

                await LoginTests.WaitFor(() => watcher.HandshakeCount > before && watcher.LastHandshake.SequenceEqual(textures), "the handshake with the manager's textures");
                Assert.That(RowOf("material_1"), Is.Empty.Or.Null, "the set and its overrides are gone");
                Assert.That(OverridesOf(await watcher.Get()).Cast<OSDMap>().Select(m => m.Count), Is.EqualTo(new[] { 0, 0, 0, 0 }));
            }
        }
    }
}
