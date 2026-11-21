using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Halcyon.Framework;
using LibreMetaverse;
using LibreMetaverse.Packets;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// Extended (EEP) environments through a real simulator, as the viewers use them (handoff brief 16, docs/environment.md): the capabilities are offered, anyone reads a region's environment, a god of the
    /// grid (standing in for an estate manager: the region's permission test is the same for both) sets and resets a region's and a parcel's, another agent in the region is told, an unprivileged agent
    /// is refused and changes nothing, a new settings item is given the default of its kind, and a settings asset is uploaded, checked and applied. The region runs with grid gods allowed.
    /// </summary>
    [TestFixture]
    public class EnvironmentTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        private const string RegionName = "Environment Region";

        private ChildProcess m_region;
        private ViewerAccount m_god, m_plain, m_second, m_manager;
        private static readonly HttpClient s_http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };

        [OneTimeSetUp]
        public async Task StartTheRegionAndMakeTheAccounts()
        {
            m_region = await World.StartRegion(RegionName, TestGrid.UniqueRegionX(), config => config.Configs["Startup"].Set("allow_grid_gods", true));
            m_god = await World.CreateAccount();
            m_plain = await World.CreateAccount();
            m_second = await World.CreateAccount();
            m_manager = await World.CreateAccount();

            // An account's first login goes to the grid's default region whatever it asks for; every later one honours its start location.
            foreach (ViewerAccount account in new[] { m_god, m_plain, m_second, m_manager })
            {
                await using (await ViewerSession.LogIn(World, account))
                {
                }
            }
            await GodRezObjectTests.SetGodLevel(m_god, 200);

            // A real estate manager, with no god level: the god adds the account to the estate's managers, as the viewer's estate tools do.
            await using (Agent god = await Agent.LogIn(m_god))
            {
                god.Viewer.Client.Estate.AddEstateManager(m_manager.Id, false);
                await LoginTests.WaitFor(() => GodRezObjectTests.Scalar("SELECT COUNT(*) FROM estate_managers WHERE uuid = @a", m_manager) != "0", "the estate manager to be added");
            }

            // The test simulators leave the default asset sets out (loading them is slow), so the three defaults the region hands out are stored here, from the shipped files, with the
            // ids the shipped list gives them: what loading the asset set does.
            foreach (var section in System.Xml.Linq.XDocument.Load(Repo("bin", "assets", "EnvironmentAssetSet", "EnvironmentAssetSet.xml")).Descendants("Section"))
            {
                string Key(string name) { return section.Elements("Key").Single(k => (string)k.Attribute("Name") == name).Attribute("Value").Value; }
                World.Assets.AddAsset(new AssetBase
                {
                    FullID = new UUID(Key("assetID")), Name = Key("name"), Type = sbyte.Parse(Key("assetType")),
                    Data = File.ReadAllBytes(Repo("bin", "assets", "EnvironmentAssetSet", Key("fileName"))),
                }, AssetRequestInfo.InternalRequest());
            }
        }

        private static string Start { get { return "uri:" + RegionName + "&128&128&30"; } }

        private sealed class Agent : IAsyncDisposable
        {
            public ViewerSession Viewer;
            public int ParcelLocalId;
            public int RegionInfos;
            public int ParcelUpdates;
            public uint RegionFlags;     // from the latest RegionHandshake or RegionInfo
            public string EstateInfoFlags, EstateInfoSun;   // from the latest estateupdateinfo

            /// <param name="quiet">Stops the client library's appearance manager, which sends an appearance of its own (and asks the region for a baked-texture uploader to do it) a few seconds after a login: a test that counts one agent's uploaders must be the only one asking for them.</param>
            public static async Task<Agent> LogIn(ViewerAccount account, bool quiet = false)
            {
                Agent agent = new Agent();
                agent.Viewer = await ViewerSession.LogIn(World, account, Start, client =>
                {
                    if (quiet)
                        client.Appearance.Dispose();
                    client.Network.RegisterCallback(PacketType.RegionInfo, (s, e) =>
                    {
                        agent.RegionFlags = ((RegionInfoPacket)e.Packet).RegionInfo.RegionFlags;
                        System.Threading.Interlocked.Increment(ref agent.RegionInfos);
                    });
                    client.Network.RegisterCallback(PacketType.RegionHandshake, (s, e) => agent.RegionFlags = ((RegionHandshakePacket)e.Packet).RegionInfo.RegionFlags);
                    client.Network.RegisterCallback(PacketType.EstateOwnerMessage, (s, e) =>
                    {
                        EstateOwnerMessagePacket message = (EstateOwnerMessagePacket)e.Packet;
                        if (Utils.BytesToString(message.MethodData.Method).TrimEnd('\0') == "estateupdateinfo")
                        {
                            agent.EstateInfoFlags = Utils.BytesToString(message.ParamList[3].Parameter).TrimEnd('\0');
                            agent.EstateInfoSun = Utils.BytesToString(message.ParamList[4].Parameter).TrimEnd('\0');
                        }
                    });
                    client.Parcels.ParcelProperties += (s, e) =>
                    {
                        agent.ParcelLocalId = e.Parcel.LocalID;
                        System.Threading.Interlocked.Increment(ref agent.ParcelUpdates);
                    };
                });
                await LoginTests.WaitFor(() => agent.ParcelLocalId > 0, "the agent's parcel");
                return agent;
            }

            public async Task<Uri> Cap(string name, string query = "")
            {
                Uri cap = await Viewer.Capability(name);
                Assert.That(cap, Is.Not.Null, "The region did not offer " + name + "." + World.Logs(m_regionStatic));
                return query.Length == 0 ? cap : new Uri(cap + query);
            }

            public async Task<LlsdResponse> Get(string query = "") { return await ViewerSession.GetLlsd(await Cap("ExtEnvironment", query)); }

            public async Task<LlsdResponse> Put(OSDMap environment, string query = "")
            {
                return await ViewerSession.SendLlsd(HttpMethod.Put, await Cap("ExtEnvironment", query), new OSDMap { ["environment"] = environment });
            }

            public async Task<LlsdResponse> Delete(string query = "") { return await ViewerSession.SendLlsd(HttpMethod.Delete, await Cap("ExtEnvironment", query)); }

            public async ValueTask DisposeAsync() { await Viewer.DisposeAsync(); }
        }

        private static ChildProcess m_regionStatic;

        [SetUp]
        public void Remember() { m_regionStatic = m_region; }

        private static string Repo(params string[] parts)
        {
            return Path.Combine(new[] { HalcyonDatabase.RepositoryRoot }.Concat(parts).ToArray());
        }

        /// <summary>One of Halcyon's shipped default settings, as the LLSD a viewer would send.</summary>
        private static OSDMap Shipped(string file)
        {
            string text = File.ReadAllText(Repo("bin", "assets", "EnvironmentAssetSet", file));
            return (OSDMap)OSDParser.DeserializeLLSDNotation(text.Substring(text.IndexOf('\n') + 1));
        }

        private static OSDMap NamedDay(string name)
        {
            OSDMap day = Shipped("halcyon-day.llsd");
            day["name"] = OSD.FromString(name);
            return day;
        }

        private static OSDMap Environment(LlsdResponse response)
        {
            Assert.That(response.Status, Is.EqualTo(HttpStatusCode.OK), response.Raw);
            OSDMap body = (OSDMap)response.Body;
            Assert.That(body["success"].AsBoolean(), Is.True, response.Raw);
            return (OSDMap)body["environment"];
        }

        [Test]
        public async Task TheRegionOffersTheThreeCapabilities()
        {
            await using (Agent agent = await Agent.LogIn(m_plain))
            {
                IDictionary<string, Uri> offered = await agent.Viewer.Capabilities("ExtEnvironment", "UpdateSettingsAgentInventory", "UpdateSettingsTaskInventory", "EnvironmentSettings");
                Assert.That(offered.Keys, Is.SupersetOf(new[] { "ExtEnvironment", "UpdateSettingsAgentInventory", "UpdateSettingsTaskInventory" }));
                Assert.That(offered.Keys, Does.Contain("EnvironmentSettings"), "the legacy capability is still offered (brief 19 retires it)");
                Assert.That(new[] { offered["ExtEnvironment"], offered["UpdateSettingsAgentInventory"], offered["UpdateSettingsTaskInventory"] }.Select(u => u.ToString()).Distinct().Count(), Is.EqualTo(3),
                    "one secret URL each");
            }
        }

        [Test]
        public async Task AnyoneReadsTheRegionsEnvironmentAndItIsADayCycleAViewerCanUse()
        {
            await using (Agent agent = await Agent.LogIn(m_plain))
            {
                OSDMap env = Environment(await agent.Get());

                Assert.That(env["region_id"].AsUUID(), Is.Not.EqualTo(UUID.Zero));
                Assert.That(env["parcel_id"].AsInteger(), Is.EqualTo(-1));
                OSDMap day = (OSDMap)env["day_cycle"];
                Assert.That(day["type"].AsString(), Is.EqualTo("daycycle"), "a viewer in the OpenSim build does nothing with a region that has no day cycle");
                OSDArray tracks = (OSDArray)day["tracks"];
                Assert.That(((OSDArray)tracks[0]).Count, Is.GreaterThan(0), "water");
                Assert.That(((OSDArray)tracks[1]).Count, Is.GreaterThan(0), "sky");
                Assert.That(env["day_length"].AsInteger(), Is.InRange(14400, 604800));
                Assert.That(((OSDArray)env["track_altitudes"]).Count, Is.EqualTo(3));

                // And a client that is not Halcyon's own reads it too: the protocol library's environment manager.
                var read = await agent.Viewer.Client.Environment.GetRegionEnvironmentAsync();
                Assert.That(read, Is.Not.Null, "LibreMetaverse could not read the region's environment");
            }
        }

        [Test]
        public async Task AnUnprivilegedAgentIsRefusedForTheRegionAndForAParcelAndNothingChanges()
        {
            await using (Agent plain = await Agent.LogIn(m_plain))
            {
                int before = Environment(await plain.Get())["env_version"].AsInteger();

                LlsdResponse region = await plain.Put(new OSDMap { ["day_cycle"] = NamedDay("Not allowed") });
                Assert.That(region.Status, Is.EqualTo(HttpStatusCode.Forbidden), region.Raw);
                Assert.That(((OSDMap)region.Body)["success"].AsBoolean(), Is.False);
                Assert.That(region.Raw, Does.Not.Contain("Not allowed"), "nothing of the request comes back");

                LlsdResponse parcel = await plain.Put(new OSDMap { ["day_cycle"] = NamedDay("Not allowed") }, "?parcelid=" + plain.ParcelLocalId);
                Assert.That(parcel.Status, Is.EqualTo(HttpStatusCode.Forbidden), parcel.Raw);

                Assert.That((await plain.Delete()).Status, Is.EqualTo(HttpStatusCode.Forbidden));
                Assert.That((await plain.Delete("?parcelid=" + plain.ParcelLocalId)).Status, Is.EqualTo(HttpStatusCode.Forbidden));

                Assert.That(Environment(await plain.Get())["env_version"].AsInteger(), Is.EqualTo(before), "no refusal changed anything");
                Assert.That(Environment(await plain.Get("?parcelid=" + plain.ParcelLocalId)).ContainsKey("day_cycle"), Is.False, "and the parcel has none of its own");
            }
        }

        [Test]
        public async Task AParcelThatDoesNotExistIsNotFoundAndGarbageIsABadRequest()
        {
            await using (Agent plain = await Agent.LogIn(m_plain))
            {
                Assert.That((await plain.Get("?parcelid=99999")).Status, Is.EqualTo(HttpStatusCode.NotFound));
                Assert.That((await plain.Get("?parcelid=abc")).Status, Is.EqualTo(HttpStatusCode.BadRequest));
                Assert.That((await plain.Get("?trackno=x")).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            }
            await using (Agent god = await Agent.LogIn(m_god))
            {
                LlsdResponse garbage = await ViewerSession.SendLlsd(HttpMethod.Put, await god.Cap("ExtEnvironment"), new OSDMap { ["nothing"] = OSD.FromInteger(1) });
                Assert.That(garbage.Status, Is.EqualTo(HttpStatusCode.BadRequest), garbage.Raw);

                LlsdResponse invalid = await god.Put(new OSDMap { ["day_cycle"] = new OSDMap { ["type"] = OSD.FromString("daycycle") } });
                Assert.That(invalid.Status, Is.EqualTo(HttpStatusCode.BadRequest), invalid.Raw);
                Assert.That(((OSDMap)invalid.Body)["message"].AsString(), Is.Not.Empty, "the viewer shows the message");

                Assert.That((await god.Put(new OSDMap { ["day_length"] = OSD.FromInteger(60) })).Status, Is.EqualTo(HttpStatusCode.BadRequest), "a day shorter than four hours");
            }
        }

        [Test]
        public async Task AGodSetsTheRegionsEnvironmentAndAnotherAgentIsToldAndReadsItBack()
        {
            await using (Agent second = await Agent.LogIn(m_second))
            await using (Agent god = await Agent.LogIn(m_god))
            {
                OSDMap before = Environment(await second.Get());
                int versionBefore = before["env_version"].AsInteger();
                int infosBefore = second.RegionInfos;

                OSDMap changed = Environment(await god.Put(new OSDMap
                {
                    ["day_cycle"] = NamedDay("Golden hour"), ["day_length"] = OSD.FromInteger(21600), ["day_offset"] = OSD.FromInteger(3600),
                    ["track_altitudes"] = new OSDArray { OSD.FromReal(500), OSD.FromReal(1500), OSD.FromReal(2500) }, ["flags"] = OSD.FromInteger(0),
                }));
                Assert.That(changed["env_version"].AsInteger(), Is.GreaterThan(versionBefore));
                Assert.That(changed["day_names"].AsString(), Is.EqualTo("Golden hour"));

                // The region told everyone: a viewer that gets a RegionInfo asks for the region's environment again.
                await LoginTests.WaitFor(() => second.RegionInfos > infosBefore, "the other agent to be sent RegionInfo");

                OSDMap seen = Environment(await second.Get());
                Assert.That(seen["env_version"].AsInteger(), Is.EqualTo(changed["env_version"].AsInteger()));
                Assert.That(((OSDMap)seen["day_cycle"])["name"].AsString(), Is.EqualTo("Golden hour"));
                Assert.That(seen["day_length"].AsInteger(), Is.EqualTo(21600));
                Assert.That(seen["day_offset"].AsInteger(), Is.EqualTo(3600));
                Assert.That(((OSDArray)seen["track_altitudes"]).Select(a => a.AsReal()), Is.EqualTo(new[] { 500.0, 1500.0, 2500.0 }));
                Assert.That(seen["is_default"].AsBoolean(), Is.False);

                // Reset: the default day, its lengths and altitudes, and a version that still rises.
                OSDMap reset = Environment(await god.Delete());
                Assert.That(reset["is_default"].AsBoolean(), Is.True);
                Assert.That(reset["env_version"].AsInteger(), Is.GreaterThan(seen["env_version"].AsInteger()));
                Assert.That(((OSDMap)reset["day_cycle"])["name"].AsString(), Is.EqualTo("Halcyon Day"));
                Assert.That(reset["day_length"].AsInteger(), Is.EqualTo(14400));
            }
        }

        [Test]
        public async Task AParcelsEnvironmentOverridesTheRegionsAndAResetReturnsToIt()
        {
            await using (Agent second = await Agent.LogIn(m_second))
            await using (Agent god = await Agent.LogIn(m_god))
            {
                string query = "?parcelid=" + second.ParcelLocalId;
                OSDMap none = Environment(await second.Get(query));
                Assert.That(none["is_default"].AsBoolean(), Is.True);
                Assert.That(none.ContainsKey("day_cycle"), Is.False, "no environment of its own: the region's applies");
                Assert.That(none["env_version"].AsInteger(), Is.LessThanOrEqualTo(0), "unset");

                int updatesBefore = second.ParcelUpdates;
                OSDMap set = Environment(await god.Put(new OSDMap { ["day_cycle"] = NamedDay("Parcel day") }, query));
                Assert.That(set["parcel_id"].AsInteger(), Is.EqualTo(second.ParcelLocalId));
                Assert.That(set["is_default"].AsBoolean(), Is.False);
                Assert.That(set["env_version"].AsInteger(), Is.GreaterThan(0));

                // The agent on the parcel is sent its properties again, with the new version, and asks again.
                await LoginTests.WaitFor(() => second.ParcelUpdates > updatesBefore, "the agent on the parcel to be sent its parcel's properties");
                OSDMap seen = Environment(await second.Get(query));
                Assert.That(((OSDMap)seen["day_cycle"])["name"].AsString(), Is.EqualTo("Parcel day"));
                Assert.That(seen["env_version"].AsInteger(), Is.EqualTo(set["env_version"].AsInteger()));
                Assert.That(Environment(await second.Get()).ContainsKey("is_default"), Is.True);
                Assert.That(((OSDMap)Environment(await second.Get())["day_cycle"])["name"].AsString(), Is.Not.EqualTo("Parcel day"), "the region's environment is untouched");

                OSDMap reset = Environment(await god.Delete(query));
                Assert.That(reset["is_default"].AsBoolean(), Is.True);
                Assert.That(reset.ContainsKey("day_cycle"), Is.False);
                Assert.That(reset["env_version"].AsInteger(), Is.GreaterThan(set["env_version"].AsInteger()));
            }
        }

        /// <summary>The viewer's estate tools: ask for the estate's info, then send it back with the parcel-environment checkbox as given (<c>estatechangeinfo</c>: the name, the flags, the sun).</summary>
        private static async Task SetParcelEnvironmentsAllowed(Agent agent, bool allow, bool expectRegionInfo = true)
        {
            agent.EstateInfoFlags = null;
            agent.Viewer.Client.Estate.EstateOwnerMessage("getinfo", "");
            await LoginTests.WaitFor(() => agent.EstateInfoFlags != null, "the estate's info");

            uint flags = uint.Parse(agent.EstateInfoFlags);
            flags = allow ? flags | (1u << 9) : flags & ~(1u << 9);
            int infos = agent.RegionInfos;
            // As the viewer's LLEstateInfoModel::commitEstateInfoDataserver sends it: a method, an invoice, and null-terminated strings.
            byte[] Text(string text) { return Encoding.UTF8.GetBytes(text + "\0"); }
            agent.Viewer.Client.Network.SendPacket(new EstateOwnerMessagePacket
            {
                AgentData = new EstateOwnerMessagePacket.AgentDataBlock { AgentID = agent.Viewer.Client.Self.AgentID, SessionID = agent.Viewer.Client.Self.SessionID, TransactionID = UUID.Zero },
                MethodData = new EstateOwnerMessagePacket.MethodDataBlock { Method = Text("estatechangeinfo"), Invoice = UUID.Random() },
                ParamList = new[] { "Estate", flags.ToString(), agent.EstateInfoSun }.Select(p => new EstateOwnerMessagePacket.ParamListBlock { Parameter = Text(p) }).ToArray(),
            });
            if (expectRegionInfo)
                await LoginTests.WaitFor(() => agent.RegionInfos > infos, "the region to answer with RegionInfo");
            else
                await Task.Delay(500);
        }

        [Test]
        public async Task ARealEstateManagerSwitchesParcelEnvironmentsOffAndOnAndTheRegionAnnouncesTheFlagAndRefusesAndHidesWhileItIsOff()
        {
            await using (Agent manager = await Agent.LogIn(m_manager))
            await using (Agent second = await Agent.LogIn(m_second))
            await using (Agent god = await Agent.LogIn(m_god))
            {
                string query = "?parcelid=" + second.ParcelLocalId;
                try
                {
                    Assert.That(manager.RegionFlags & (1u << 9), Is.Not.EqualTo(0u), "the handshake announces REGION_FLAGS_ALLOW_ENVIRONMENT_OVERRIDE, which enables a parcel's Environment tab");

                    Environment(await manager.Put(new OSDMap { ["day_cycle"] = NamedDay("Manager's parcel day") }, query));
                    Assert.That(((OSDMap)Environment(await second.Get(query))["day_cycle"])["name"].AsString(), Is.EqualTo("Manager's parcel day"));

                    int infos = second.RegionInfos;
                    await SetParcelEnvironmentsAllowed(manager, false);
                    await LoginTests.WaitFor(() => second.RegionInfos > infos, "the other agent to be sent RegionInfo");
                    Assert.That(second.RegionFlags & (1u << 9), Is.EqualTo(0u), "RegionInfo no longer carries the flag");

                    LlsdResponse refused = await manager.Put(new OSDMap { ["day_cycle"] = NamedDay("Not now") }, query);
                    Assert.That(refused.Status, Is.EqualTo(HttpStatusCode.Forbidden), refused.Raw);
                    Assert.That(((OSDMap)refused.Body)["message"].AsString(), Does.Contain("parcel"));
                    Assert.That((await manager.Delete(query)).Status, Is.EqualTo(HttpStatusCode.Forbidden));
                    Assert.That(Environment(await second.Get(query)).ContainsKey("day_cycle"), Is.False, "the parcel's own environment is hidden while parcel environments are off");

                    Environment(await manager.Put(new OSDMap { ["day_cycle"] = NamedDay("Region day while off") }));   // the region's own is the manager's whatever the switch says
                    Assert.That((await god.Put(new OSDMap { ["day_cycle"] = NamedDay("A god's parcel day") }, query)).Status, Is.EqualTo(HttpStatusCode.OK), "a god is let through");

                    await SetParcelEnvironmentsAllowed(manager, true);
                    Assert.That(((OSDMap)Environment(await second.Get(query))["day_cycle"])["name"].AsString(), Is.EqualTo("A god's parcel day"), "switched back on, the parcel's environment is shown again");
                    Assert.That(manager.RegionFlags & (1u << 9), Is.Not.EqualTo(0u));
                    Environment(await manager.Delete(query));
                }
                finally
                {
                    await SetParcelEnvironmentsAllowed(manager, true, false);
                    Environment(await manager.Delete());
                    Environment(await god.Delete(query));
                }
            }
        }

        [Test]
        public async Task ARealEstateManagerWhoIsNotAGodChangesTheRegionsEnvironmentAndAnUnprivilegedAgentStillCannot()
        {
            await using (Agent manager = await Agent.LogIn(m_manager))
            await using (Agent plain = await Agent.LogIn(m_plain))
            {
                OSDMap changed = Environment(await manager.Put(new OSDMap { ["day_cycle"] = NamedDay("Manager's day") }));
                Assert.That(changed["day_names"].AsString(), Is.EqualTo("Manager's day"));
                Assert.That((await plain.Put(new OSDMap { ["day_cycle"] = NamedDay("Plain day") })).Status, Is.EqualTo(HttpStatusCode.Forbidden));
                Environment(await manager.Delete());
            }
        }

        [Test]
        public async Task ALegacyViewerIsAnsweredFromTheExtendedEnvironmentAndWhatItSavesIsSeenByAnExtendedViewer()
        {
            await using (Agent god = await Agent.LogIn(m_god))
            await using (Agent plain = await Agent.LogIn(m_plain))
            {
                try
                {
                    // An extended viewer (a god) sets the region's day: a legacy viewer is told that day, not a stale Windlight row.
                    OSDMap day = NamedDay("Seen by Windlight");
                    OSDArray groundTrack = (OSDArray)((OSDArray)day["tracks"])[1];
                    Environment(await god.Put(new OSDMap { ["day_cycle"] = day }));

                    LlsdResponse legacy = await ViewerSession.GetLlsd(await plain.Cap("EnvironmentSettings"));
                    Assert.That(legacy.Status, Is.EqualTo(HttpStatusCode.OK), legacy.Raw);
                    OSDArray message = (OSDArray)legacy.Body;
                    Assert.That(message.Count, Is.EqualTo(4), "the header, the day's keyframes, the skies and the water");
                    Assert.That(((OSDArray)message[1]).Count, Is.EqualTo(groundTrack.Count), "the ground-level sky track is the legacy day");
                    Assert.That(((OSDMap)message[2]).Count, Is.GreaterThan(0));

                    // A legacy viewer saves Windlight settings: the extended environment becomes their conversion, and the legacy answer is that day (the names it used).
                    OSD row = OSDParser.DeserializeLLSDXml(File.ReadAllText(Repo("tests", "Halcyon.Region.Tests", "Fixtures", "windlight-region-row.llsd.xml")));
                    LlsdResponse saved = await ViewerSession.PostLlsd(await god.Cap("EnvironmentSettings"), row);
                    Assert.That(((OSDMap)saved.Body)["success"].AsBoolean(), Is.True, saved.Raw);

                    OSDMap extended = Environment(await plain.Get());
                    Assert.That(((OSDMap)((OSDMap)extended["day_cycle"])["frames"]).Keys, Does.Contain("sky:Midday"), "an extended viewer sees what the legacy one saved");

                    OSDArray again = (OSDArray)(await ViewerSession.GetLlsd(await plain.Cap("EnvironmentSettings"))).Body;
                    Assert.That(((OSDMap)again[2]).Keys, Is.EquivalentTo(new[] { "Midnight", "Dusk", "Midday" }), "and the legacy answer is the same day back, in its own names");
                    Assert.That(((OSDArray)again[1]).Count, Is.EqualTo(4));
                }
                finally
                {
                    Environment(await god.Delete());
                }
            }
        }

        #region Settings items and assets

        private static byte[] Notation(OSD value)
        {
            return Encoding.UTF8.GetBytes("<? llsd/notation ?>\n" + OSDParser.SerializeLLSDNotation(value));
        }

        /// <summary>A settings item made as the viewer makes one: the UDP CreateInventoryItem, asset type 56, inventory type 25, the sub type in the wearable type, no transaction.</summary>
        private static async Task<(UUID Item, UUID Asset, uint Flags)> CreateSettingsItem(Agent agent, ViewerAccount account, byte subType, string name, UUID transaction = default)
        {
            UUID item = UUID.Zero, asset = UUID.Zero;
            uint flags = 0;
            string wanted = name;
            agent.Viewer.Client.Network.RegisterCallback(PacketType.UpdateCreateInventoryItem, (s, e) =>
            {
                foreach (var data in ((UpdateCreateInventoryItemPacket)e.Packet).InventoryData)
                {
                    if (Utils.BytesToString(data.Name).TrimEnd('\0') == wanted)
                    {
                        item = data.ItemID;
                        asset = data.AssetID;
                        flags = data.Flags;
                    }
                }
            });

            agent.Viewer.Client.Network.SendPacket(new CreateInventoryItemPacket
            {
                AgentData = new CreateInventoryItemPacket.AgentDataBlock { AgentID = agent.Viewer.Client.Self.AgentID, SessionID = agent.Viewer.Client.Self.SessionID },
                InventoryBlock = new CreateInventoryItemPacket.InventoryBlockBlock
                {
                    CallbackID = 1, FolderID = NotecardTestKit.FolderOfType(account, (FolderType)56), TransactionID = transaction, NextOwnerMask = (uint)PermissionMask.All,
                    Type = 56, InvType = 25, WearableType = subType, Name = Utils.StringToBytes(name), Description = Utils.StringToBytes("(No Description)"),
                },
            });

            await LoginTests.WaitFor(() => item != UUID.Zero, "the new settings item");
            return (item, asset, flags);
        }

        private static async Task<LlsdResponse> Upload(Agent agent, UUID item, byte[] bytes)
        {
            Uri cap = await agent.Cap("UpdateSettingsAgentInventory");
            LlsdResponse start = await ViewerSession.PostLlsd(cap, new OSDMap { ["item_id"] = OSD.FromUUID(item) });
            Assert.That(start.Status, Is.EqualTo(HttpStatusCode.OK), start.Raw);
            OSDMap offer = (OSDMap)start.Body;
            if (offer["state"].AsString() != "upload")
                return start;

            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, new Uri(offer["uploader"].AsString())))
            {
                request.Content = new ByteArrayContent(bytes);
                request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
                using (HttpResponseMessage response = await s_http.SendAsync(request))
                    return new LlsdResponse(response.StatusCode, response.Content.Headers.ContentType?.MediaType, await response.Content.ReadAsByteArrayAsync());
            }
        }

        [TestCase((byte)0, "sky")]
        [TestCase((byte)1, "water")]
        [TestCase((byte)2, "daycycle")]
        public async Task ANewSettingsItemIsGivenTheDefaultOfItsKind(byte subType, string type)
        {
            await using (Agent agent = await Agent.LogIn(m_plain))
            {
                var made = await CreateSettingsItem(agent, m_plain, subType, "New " + type);

                Assert.That(made.Flags & 0xff, Is.EqualTo((uint)subType), "the sub type is in the item's flags");
                Assert.That(made.Asset, Is.Not.EqualTo(UUID.Zero), "the viewer expects the simulator to have given the item an asset");
                AssetBase asset = World.Assets.GetAsset(made.Asset, AssetRequestInfo.InternalRequest());
                Assert.That(asset, Is.Not.Null, "the default is in the asset store");
                Assert.That(asset.Type, Is.EqualTo((sbyte)56));
                string text = Encoding.UTF8.GetString(asset.Data);
                Assert.That(text, Does.StartWith("<? llsd/notation ?>"));
                Assert.That(text, Does.Contain("'type':'" + type + "'"));

                // A viewer fetches it the way it fetches every asset: ViewerAsset with settings_id.
                string cap = (await agent.Viewer.Capability("ViewerAsset")).ToString().TrimEnd('/');
                using (HttpResponseMessage fetched = await s_http.GetAsync(cap + "/?settings_id=" + made.Asset))
                {
                    Assert.That(fetched.StatusCode, Is.EqualTo(HttpStatusCode.OK), World.Logs());
                    Assert.That(await fetched.Content.ReadAsByteArrayAsync(), Is.EqualTo(asset.Data));
                }
            }
        }

        /// <summary>Save As and "save new" in the viewer's settings editors make the item with a fresh, non-null transaction id (<c>LLSettingsVOBase::createInventoryItem</c> generates one) and then upload through the capability.</summary>
        [TestCase((byte)0, "sky")]
        [TestCase((byte)1, "water")]
        [TestCase((byte)2, "daycycle")]
        public async Task ANewSettingsItemWithATransactionIdIsGivenTheDefaultOfItsKindAndTheUploadThenReplacesIt(byte subType, string type)
        {
            await using (Agent agent = await Agent.LogIn(m_plain))
            {
                var made = await CreateSettingsItem(agent, m_plain, subType, "Saved as " + type, UUID.Random());

                Assert.That(made.Asset, Is.Not.EqualTo(UUID.Zero), "the viewer's callback fires only when the simulator answers with the item");
                Assert.That(made.Flags & 0xff, Is.EqualTo((uint)subType));
                AssetBase asset = World.Assets.GetAsset(made.Asset, AssetRequestInfo.InternalRequest());
                Assert.That(Encoding.UTF8.GetString(asset.Data), Does.Contain("'type':'" + type + "'"));

                OSDMap edited = type == "sky" ? Shipped("clear-day-sky.llsd") : type == "water" ? Shipped("calm-water.llsd") : Shipped("halcyon-day.llsd");
                edited["name"] = OSD.FromString("Saved as " + type);
                OSDMap result = (OSDMap)(await Upload(agent, made.Item, Notation(edited))).Body;
                Assert.That(result["state"].AsString(), Is.EqualTo("complete"));
            }
        }

        [Test]
        public async Task ASettingsAssetIsUploadedCheckedStoredAndTheItemNamesIt()
        {
            await using (Agent agent = await Agent.LogIn(m_plain))
            {
                var made = await CreateSettingsItem(agent, m_plain, 1, "My water");
                OSDMap water = Shipped("calm-water.llsd");
                water["name"] = OSD.FromString("My choppy water");
                water["blur_multiplier"] = OSD.FromReal(9);   // out of range: stored as the viewers clamp it

                LlsdResponse done = await Upload(agent, made.Item, Notation(water));
                Assert.That(done.Status, Is.EqualTo(HttpStatusCode.OK), done.Raw);
                OSDMap result = (OSDMap)done.Body;
                Assert.That(result["state"].AsString(), Is.EqualTo("complete"), done.Raw);
                Assert.That(result["new_inventory_item"].AsUUID(), Is.EqualTo(made.Item));
                UUID newAsset = result["new_asset"].AsUUID();
                Assert.That(newAsset, Is.Not.EqualTo(made.Asset));

                AssetBase stored = World.Assets.GetAsset(newAsset, AssetRequestInfo.InternalRequest());
                Assert.That(stored.Type, Is.EqualTo((sbyte)56));
                OSDMap back = (OSDMap)OSDParser.DeserializeLLSDNotation(Encoding.UTF8.GetString(stored.Data).Substring(Encoding.UTF8.GetString(stored.Data).IndexOf('\n') + 1));
                Assert.That(back["name"].AsString(), Is.EqualTo("My choppy water"));
                Assert.That(back["blur_multiplier"].AsReal(), Is.EqualTo(0.5), "stored as checked, not as sent");
                Assert.That(GodRezObjectTests.Scalar("SELECT assetID FROM inventoryitems WHERE inventoryID = @a", new ViewerAccount("x", "y", "z", made.Item)), Is.EqualTo(newAsset.ToString()), "the item names the new asset");
            }
        }

        private static async Task<string> AskForUploader(Agent agent, UUID item)
        {
            LlsdResponse start = await ViewerSession.PostLlsd(await agent.Cap("UpdateSettingsAgentInventory"), new OSDMap { ["item_id"] = OSD.FromUUID(item) });
            OSDMap offer = (OSDMap)start.Body;
            Assert.That(offer["state"].AsString(), Is.EqualTo("upload"), start.Raw);
            return offer["uploader"].AsString();
        }

        private static async Task<HttpStatusCode> SendTo(string uploader, byte[] bytes)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, new Uri(uploader)) { Content = new ByteArrayContent(bytes) })
            using (HttpResponseMessage response = await s_http.SendAsync(request))
                return response.StatusCode;
        }

        /// <summary>Sends a body the region refuses unread: the answer is 413, or the region closes the connection before the client has finished writing (both are a refusal).</summary>
        private static async Task<bool> IsRefusedAsTooLarge(HttpRequestMessage request)
        {
            try
            {
                using (HttpResponseMessage response = await s_http.SendAsync(request))
                    return response.StatusCode == HttpStatusCode.RequestEntityTooLarge;
            }
            catch (HttpRequestException)
            {
                return true;
            }
        }

        [Test]
        public async Task ABodyBiggerThanARequestMayBeIsRefusedWithoutBeingReadToTheEnd()
        {
            await using (Agent god = await Agent.LogIn(m_god))
            {
                byte[] huge = new byte[3 * 1024 * 1024];
                using (HttpRequestMessage put = new HttpRequestMessage(HttpMethod.Put, await god.Cap("ExtEnvironment")) { Content = new ByteArrayContent(huge) })
                    Assert.That(await IsRefusedAsTooLarge(put), Is.True, "the environment capability");

                var made = await CreateSettingsItem(god, m_god, 1, "Huge upload");
                string uploader = await AskForUploader(god, made.Item);
                using (HttpRequestMessage upload = new HttpRequestMessage(HttpMethod.Post, new Uri(uploader)) { Content = new ByteArrayContent(new byte[3 * 1024 * 1024]) })
                    Assert.That(await IsRefusedAsTooLarge(upload), Is.True, "the uploader");
                using (HttpRequestMessage ask = new HttpRequestMessage(HttpMethod.Post, await god.Cap("UpdateSettingsAgentInventory")) { Content = new ByteArrayContent(new byte[64 * 1024]) })
                    Assert.That(await IsRefusedAsTooLarge(ask), Is.True, "the request for an uploader");

                Assert.That(Environment(await god.Get()).ContainsKey("day_cycle"), Is.True, "and the region goes on answering");
            }
        }

        [Test]
        public async Task AnAgentHasAtMostThirtyTwoOutstandingUploadersAndTheyGoWhenItLogsOut()
        {
            string first, last;
            string[] all = new string[Halcyon.Framework.Communications.Capabilities.OneShotUploaders.DefaultMaxPendingPerAgent + 1];
            // The limit is on everything the agent has pending, whoever asked: the library's own baked-texture upload, a few seconds after a login, was asked for between two of the 33
            // and took the second uploader down as well (the test failed now and then in a long run, when the login took long enough for the two to meet).
            await using (Agent agent = await Agent.LogIn(m_plain, quiet: true))
            {
                var made = await CreateSettingsItem(agent, m_plain, 1, "Many uploads");
                for (int i = 0; i < all.Length; i++)
                    all[i] = await AskForUploader(agent, made.Item);
                first = all[0];
                last = all[^1];

                Assert.That(await SendTo(first, Notation(Shipped("calm-water.llsd"))), Is.EqualTo(HttpStatusCode.NotFound), "the request past the limit took down the first uploader");
                Assert.That(all.Distinct().Count(), Is.EqualTo(all.Length), "each a URL of its own");
                HttpStatusCode second = await SendTo(all[1], Notation(Shipped("calm-water.llsd")));
                Assert.That(second, Is.EqualTo(HttpStatusCode.OK), "the others are still there: the second of " + all.Length + " answered " + second);
                Assert.That(await SendTo(all[1], Notation(Shipped("calm-water.llsd"))), Is.EqualTo(HttpStatusCode.NotFound), "and one use each");
            }

            // The agent has logged out: the uploader it never used is gone with its capabilities (the region takes a moment to close the agent).
            HttpStatusCode afterLogout = HttpStatusCode.OK;
            for (int attempt = 0; attempt < 40 && afterLogout != HttpStatusCode.NotFound; attempt++)
            {
                afterLogout = await SendTo(last, Notation(Shipped("calm-water.llsd")));
                if (afterLogout != HttpStatusCode.NotFound)
                    await Task.Delay(500);
            }
            Assert.That(afterLogout, Is.EqualTo(HttpStatusCode.NotFound));
        }

        [Test]
        public async Task ASettingsUploadThatIsNotValidIsRefusedAndTheItemKeepsItsAsset()
        {
            await using (Agent agent = await Agent.LogIn(m_plain))
            {
                var made = await CreateSettingsItem(agent, m_plain, 0, "A sky");
                OSDMap wrongKind = Shipped("calm-water.llsd");   // a water for a sky item
                OSDMap noSun = Shipped("clear-day-sky.llsd");
                noSun.Remove("sun_rotation");

                foreach (var (bytes, why) in new[]
                {
                    (Encoding.UTF8.GetBytes("this is not llsd"), "garbage"),
                    (Encoding.UTF8.GetBytes(new string('[', 20000) + new string(']', 20000)), "a nesting bomb"),
                    (Notation(wrongKind), "a water in a sky's item"),
                    (Notation(noSun), "a sky with a required key missing"),
                    (Encoding.UTF8.GetBytes("<? LLSD/Binary ?>\n{}"), "binary"),
                })
                {
                    LlsdResponse refused = await Upload(agent, made.Item, bytes);
                    Assert.That(((OSDMap)refused.Body)["state"].AsString(), Is.EqualTo("error"), why + ": " + refused.Raw);
                }

                // Over the size limit the region does not read it at all (413 or a closed connection) and the item is as it was.
                string uploader = await AskForUploader(agent, made.Item);
                using (HttpRequestMessage over = new HttpRequestMessage(HttpMethod.Post, new Uri(uploader)) { Content = new ByteArrayContent(new byte[600 * 1024]) })
                    Assert.That(await IsRefusedAsTooLarge(over), Is.True, "a document over the size limit");

                Assert.That(GodRezObjectTests.Scalar("SELECT assetID FROM inventoryitems WHERE inventoryID = @a", new ViewerAccount("x", "y", "z", made.Item)), Is.EqualTo(made.Asset.ToString()),
                    "no refused upload changed the item");
            }
        }

        [Test]
        public async Task AnAgentCannotUploadToAnItemThatIsNotTheirsOrIsNotSettings()
        {
            await using (Agent owner = await Agent.LogIn(m_plain))
            await using (Agent other = await Agent.LogIn(m_second))
            {
                var made = await CreateSettingsItem(owner, m_plain, 1, "Owner's water");
                LlsdResponse theirs = await Upload(other, made.Item, Notation(Shipped("calm-water.llsd")));
                Assert.That(((OSDMap)theirs.Body)["state"].AsString(), Is.EqualTo("error"), "another agent's item");

                LlsdResponse nothing = await Upload(owner, UUID.Random(), Notation(Shipped("calm-water.llsd")));
                Assert.That(((OSDMap)nothing.Body)["state"].AsString(), Is.EqualTo("error"), "an item that does not exist");
            }
        }

        [Test]
        public async Task AGodAppliesASettingsAssetToTheWaterTrackAndAnUnprivilegedAgentCannot()
        {
            UUID asset;
            await using (Agent god = await Agent.LogIn(m_god))
            {
                var made = await CreateSettingsItem(god, m_god, 1, "Green water");
                OSDMap water = Shipped("calm-water.llsd");
                water["name"] = OSD.FromString("Green water");
                water["water_fog_color"] = new OSDArray { OSD.FromReal(0.1), OSD.FromReal(0.5), OSD.FromReal(0.2) };
                asset = ((OSDMap)(await Upload(god, made.Item, Notation(water))).Body)["new_asset"].AsUUID();
                Assert.That(asset, Is.Not.EqualTo(UUID.Zero));

                OSDMap applied = Environment(await god.Put(new OSDMap { ["day_asset"] = OSD.FromUUID(asset), ["day_name"] = OSD.FromString("Green water"), ["flags"] = OSD.FromInteger(0) }, "?trackno=0"));
                OSDMap day = (OSDMap)applied["day_cycle"];
                OSDMap frames = (OSDMap)day["frames"];
                OSDMap waterFrame = frames.Values.Cast<OSDMap>().Single(f => f["type"].AsString() == "water");
                Assert.That(((OSDArray)waterFrame["water_fog_color"])[1].AsReal(), Is.EqualTo(0.5), "the water track is the uploaded water");
                Assert.That(((OSDArray)((OSDArray)day["tracks"])[1]).Count, Is.EqualTo(4), "and the skies are as they were");

                Assert.That((await god.Put(new OSDMap { ["day_asset"] = OSD.FromUUID(asset) }, "?trackno=2")).Status, Is.EqualTo(HttpStatusCode.BadRequest), "a water on a sky track");
                Assert.That((await god.Put(new OSDMap { ["day_asset"] = OSD.FromUUID(UUID.Random()) })).Status, Is.EqualTo(HttpStatusCode.BadRequest), "an asset that is not there");
                Environment(await god.Delete());
            }

            await using (Agent plain = await Agent.LogIn(m_plain))
            {
                Assert.That((await plain.Put(new OSDMap { ["day_asset"] = OSD.FromUUID(asset) }, "?trackno=0")).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            }
        }

        #endregion
    }
}
