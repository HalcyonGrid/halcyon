using System;
using System.Threading.Tasks;
using LibreMetaverse;
using LibreMetaverse.Packets;
using LibreMetaverse.StructuredData;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// Where damage is on, through a real simulator (handoff brief 123 item B6 stage 2, ADR scripting/0010 point 2 and Amendment A3, docs/estate-capabilities.md): the estate window's "Allow Damage" checkbox,
    /// sent as Firestorm sends it in <c>DispatchRegionInfo</c>, is the region's own damage switch. Turning it on makes the region tell every agent the allow-damage region flag in <c>RegionInfo</c> and in
    /// the <c>RegionHandshake</c> of an agent who comes later, and is kept in the region database (<c>regioncombat</c>); turning it off clears the flag and the row's switch. The parcel's own damage flag
    /// is the parcel owner's and stays what it was: the region's switch does not rewrite parcels. An agent who is no manager changes nothing. The rule of what a hit does, the health message and death are
    /// in the region's unit tests: a test agent owns no parcel here and nothing out of the process can make a hit.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class DamageTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        private const string RegionName = "Damage Region";
        private const uint AllowDamageFlag = 0x1;

        private ChildProcess m_region;
        private ViewerAccount m_god, m_manager, m_plain;
        private string m_regionId;

        [OneTimeSetUp]
        public async Task StartTheRegionAndMakeTheAccounts()
        {
            m_region = await World.StartRegion(RegionName, TestGrid.UniqueRegionX(), config => config.Configs["Startup"].Set("allow_grid_gods", true));
            m_god = await World.CreateAccount();
            m_manager = await World.CreateAccount();
            m_plain = await World.CreateAccount();
            foreach (ViewerAccount account in new[] { m_god, m_manager, m_plain })
            {
                await using (await ViewerSession.LogIn(World, account))
                {
                }
            }
            await GodRezObjectTests.SetGodLevel(m_god, 200);
            await using (Agent god = await Agent.LogIn(m_god))
            {
                god.Viewer.Client.Estate.AddEstateManager(m_manager.Id, false);
                await LoginTests.WaitFor(() => GodRezObjectTests.Scalar("SELECT COUNT(*) FROM estate_managers WHERE uuid = @a", m_manager) != "0", "the estate manager to be added");
            }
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
            public int RegionInfos;
            public uint RegionFlags;     // from the latest RegionHandshake or RegionInfo
            public uint ParcelFlags;     // from the latest ParcelProperties
            public int ParcelUpdates;

            public static async Task<Agent> LogIn(ViewerAccount account)
            {
                Agent agent = new Agent();
                agent.Viewer = await ViewerSession.LogIn(World, account, Start, client =>
                {
                    client.Network.RegisterCallback(PacketType.RegionInfo, (s, e) =>
                    {
                        agent.RegionFlags = ((RegionInfoPacket)e.Packet).RegionInfo.RegionFlags;
                        System.Threading.Interlocked.Increment(ref agent.RegionInfos);
                    });
                    client.Network.RegisterCallback(PacketType.RegionHandshake, (s, e) => agent.RegionFlags = ((RegionHandshakePacket)e.Packet).RegionInfo.RegionFlags);
                    client.Parcels.ParcelProperties += (s, e) =>
                    {
                        agent.ParcelFlags = (uint)e.Parcel.Flags;
                        System.Threading.Interlocked.Increment(ref agent.ParcelUpdates);
                    };
                });
                await LoginTests.WaitFor(() => agent.ParcelUpdates > 0, "the agent's parcel");
                return agent;
            }

            /// <summary>What <c>LLPanelRegionGeneralInfo::sendUpdate</c> sends.</summary>
            public async Task<LlsdResponse> SetAllowDamage(bool allow)
            {
                Uri cap = await Viewer.Capability("DispatchRegionInfo");
                Assert.That(cap, Is.Not.Null, "The region did not offer DispatchRegionInfo.\n" + World.Logs());
                return await ViewerSession.PostLlsd(cap, new OSDMap
                {
                    ["block_terraform"] = OSD.FromBoolean(false),
                    ["block_fly"] = OSD.FromBoolean(false),
                    ["block_fly_over"] = OSD.FromBoolean(false),
                    ["allow_damage"] = OSD.FromBoolean(allow),
                    ["allow_land_resell"] = OSD.FromBoolean(true),
                    ["agent_limit"] = OSD.FromReal(40),
                    ["prim_bonus"] = OSD.FromReal(1.0),
                    ["sim_access"] = OSD.FromString("21"),
                    ["restrict_pushobject"] = OSD.FromBoolean(false),
                    ["allow_parcel_changes"] = OSD.FromBoolean(true),
                    ["block_parcel_search"] = OSD.FromBoolean(false),
                });
            }

            public async ValueTask DisposeAsync() { await Viewer.DisposeAsync(); }
        }

        private string CombatRow(string column)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.RegionConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("SELECT CAST(" + column + " AS CHAR) FROM regioncombat WHERE region_id = @r", connection))
                {
                    command.Parameters.AddWithValue("@r", m_regionId);
                    object value = command.ExecuteScalar();
                    return value == null ? null : Convert.ToString(value);
                }
            }
        }

        [Test, Order(1)]
        public async Task ARegionStartsWithDamageOffAndNoRow()
        {
            await using (Agent agent = await Agent.LogIn(m_plain))
            {
                Assert.That(agent.RegionFlags & AllowDamageFlag, Is.EqualTo(0u), "RegionHandshake: damage is off in a region nobody changed");
                Assert.That(agent.ParcelFlags & (uint)ParcelFlags.AllowDamage, Is.EqualTo(0u), "and the parcel's flag is off");
                Assert.That(CombatRow("entire_region_damage"), Is.Null.Or.EqualTo("0"));
            }
        }

        [Test, Order(2)]
        public async Task TheManagersCheckboxTellsEveryAgentTheFlagAndALaterAgentAndIsKept()
        {
            await using (Agent manager = await Agent.LogIn(m_manager))
            await using (Agent other = await Agent.LogIn(m_plain))
            {
                int infos = other.RegionInfos;
                try
                {
                    LlsdResponse on = await manager.SetAllowDamage(true);
                    Assert.That(on.Status, Is.EqualTo(System.Net.HttpStatusCode.OK), on.Raw);

                    await LoginTests.WaitFor(() => other.RegionInfos > infos, "the other agent to be sent RegionInfo");
                    Assert.That(other.RegionFlags & AllowDamageFlag, Is.EqualTo(AllowDamageFlag), "the region tells the flag: damage is on everywhere in it");
                    Assert.That(other.ParcelFlags & (uint)ParcelFlags.AllowDamage, Is.EqualTo(0u), "the parcel's own flag is the parcel owner's: the region's switch does not rewrite it");
                    Assert.That(CombatRow("entire_region_damage"), Is.EqualTo("1"), "kept in the region database");

                    await using (Agent later = await Agent.LogIn(m_god))
                        Assert.That(later.RegionFlags & AllowDamageFlag, Is.EqualTo(AllowDamageFlag), "RegionHandshake of an agent who comes after carries it too");

                    infos = other.RegionInfos;
                    LlsdResponse off = await manager.SetAllowDamage(false);
                    Assert.That(off.Status, Is.EqualTo(System.Net.HttpStatusCode.OK), off.Raw);
                    await LoginTests.WaitFor(() => other.RegionInfos > infos, "the other agent to be sent RegionInfo");
                    Assert.That(other.RegionFlags & AllowDamageFlag, Is.EqualTo(0u), "unticked: the flag goes");
                    Assert.That(CombatRow("entire_region_damage"), Is.EqualTo("0"));
                }
                finally
                {
                    await manager.SetAllowDamage(false);
                }
            }
        }

        [Test, Order(3)]
        public async Task AnAgentWhoIsNoManagerChangesNothing()
        {
            await using (Agent plain = await Agent.LogIn(m_plain))
            {
                LlsdResponse response = await plain.SetAllowDamage(true);

                Assert.That(response.Status, Is.EqualTo(System.Net.HttpStatusCode.Forbidden));
                Assert.That(CombatRow("entire_region_damage"), Is.Null.Or.EqualTo("0"));
            }
        }
    }
}
