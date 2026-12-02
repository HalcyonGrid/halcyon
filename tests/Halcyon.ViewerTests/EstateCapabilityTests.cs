using System;
using Halcyon.Framework;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using LibreMetaverse;
using LibreMetaverse.Packets;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// The estate tools' capabilities through a real simulator (handoff brief 20 session C item 6, docs/estate-capabilities.md): <c>EstateAccess</c>, <c>EstateChangeInfo</c> and <c>DispatchRegionInfo</c> are
    /// offered, an estate manager reads the access lists and changes the estate's and the region's settings as Firestorm's estate tools send them (the old <c>getinfo</c> message and the <c>RegionInfo</c> the region
    /// sends see the change: both ways agree), an agent who is no manager is refused and changes nothing, a body that is too large or is not LLSD is refused, and a flood of reads is cut at 429.
    /// </summary>
    [TestFixture]
    public class EstateCapabilityTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        private const string RegionName = "Estate Caps Region";

        private ChildProcess m_region;
        private ViewerAccount m_god, m_plain, m_manager, m_other;

        [OneTimeSetUp]
        public async Task StartTheRegionAndMakeTheAccounts()
        {
            m_region = await World.StartRegion(RegionName, TestGrid.UniqueRegionX(), config => config.Configs["Startup"].Set("allow_grid_gods", true));
            m_god = await World.CreateAccount();
            m_plain = await World.CreateAccount();
            m_manager = await World.CreateAccount();
            m_other = await World.CreateAccount();

            // An account's first login goes to the grid's default region whatever it asks for; every later one honours its start location.
            foreach (ViewerAccount account in new[] { m_god, m_plain, m_manager, m_other })
            {
                await using (await ViewerSession.LogIn(World, account))
                {
                }
            }
            await GodRezObjectTests.SetGodLevel(m_god, 200);

            // A real estate manager with no god level, added by the god as the estate tools do.
            await using (Agent god = await Agent.LogIn(m_god))
            {
                god.Viewer.Client.Estate.AddEstateManager(m_manager.Id, false);
                await LoginTests.WaitFor(() => GodRezObjectTests.Scalar("SELECT COUNT(*) FROM estate_managers WHERE uuid = @a", m_manager) != "0", "the estate manager to be added");
            }
        }

        private static string Start { get { return "uri:" + RegionName + "&128&128&30"; } }

        private sealed class Agent : IAsyncDisposable
        {
            public ViewerSession Viewer;
            public int RegionInfos;
            public RegionInfoPacket.RegionInfoBlock LastRegionInfo;
            public string EstateInfoFlags, EstateInfoSun;

            public static async Task<Agent> LogIn(ViewerAccount account)
            {
                Agent agent = new Agent();
                agent.Viewer = await ViewerSession.LogIn(World, account, Start, client =>
                {
                    client.Network.RegisterCallback(PacketType.RegionInfo, (s, e) =>
                    {
                        agent.LastRegionInfo = ((RegionInfoPacket)e.Packet).RegionInfo;
                        System.Threading.Interlocked.Increment(ref agent.RegionInfos);
                    });
                    client.Network.RegisterCallback(PacketType.EstateOwnerMessage, (s, e) =>
                    {
                        EstateOwnerMessagePacket message = (EstateOwnerMessagePacket)e.Packet;
                        if (Utils.BytesToString(message.MethodData.Method).TrimEnd('\0') == "estateupdateinfo")
                        {
                            agent.EstateInfoFlags = Utils.BytesToString(message.ParamList[3].Parameter).TrimEnd('\0');
                            agent.EstateInfoSun = Utils.BytesToString(message.ParamList[4].Parameter).TrimEnd('\0');
                        }
                    });
                });
                return agent;
            }

            public async Task<Uri> Cap(string name)
            {
                Uri cap = await Viewer.Capability(name);
                Assert.That(cap, Is.Not.Null, "The region did not offer " + name + ".\n" + World.Logs());
                return cap;
            }

            public async Task<LlsdResponse> Access() { return await ViewerSession.GetLlsd(await Cap("EstateAccess")); }

            public async Task<LlsdResponse> ChangeInfo(OSD body) { return await ViewerSession.PostLlsd(await Cap("EstateChangeInfo"), body); }

            public async Task<LlsdResponse> RegionInfo(OSD body) { return await ViewerSession.PostLlsd(await Cap("DispatchRegionInfo"), body); }

            /// <summary>The old way the estate tools read the estate's flags: the <c>getinfo</c> message and the <c>estateupdateinfo</c> it is answered with.</summary>
            public async Task<uint> EstateFlags()
            {
                EstateInfoFlags = null;
                Viewer.Client.Estate.EstateOwnerMessage("getinfo", "");
                await LoginTests.WaitFor(() => EstateInfoFlags != null, "the estate's info");
                return uint.Parse(EstateInfoFlags);
            }

            public async ValueTask DisposeAsync() { await Viewer.DisposeAsync(); }
        }

        /// <summary>What <c>LLEstateInfoModel::commitEstateInfoCapsCoro</c> sends.</summary>
        private static OSDMap EstateBody(bool voice, bool fixedSun, double sunHour = 0)
        {
            return new OSDMap
            {
                ["estate_name"] = OSD.FromString("Estate"),
                ["sun_hour"] = OSD.FromReal(sunHour),
                ["is_sun_fixed"] = OSD.FromBoolean(fixedSun),
                ["is_externally_visible"] = OSD.FromBoolean(true),
                ["allow_direct_teleport"] = OSD.FromBoolean(false),
                ["deny_anonymous"] = OSD.FromBoolean(false),
                ["deny_age_unverified"] = OSD.FromBoolean(false),
                ["block_bots"] = OSD.FromBoolean(false),
                ["allow_voice_chat"] = OSD.FromBoolean(voice),
                ["override_public_access"] = OSD.FromBoolean(false),
                ["override_environment"] = OSD.FromBoolean(true),
                ["invoice"] = OSD.FromUUID(UUID.Random()),
            };
        }

        /// <summary>What <c>LLPanelRegionGeneralInfo::sendUpdate</c> sends (the access combo's value is a string in the viewer's XUI).</summary>
        private static OSDMap RegionBody(bool blockFly, int agentLimit, int simAccess = 21)
        {
            return new OSDMap
            {
                ["block_terraform"] = OSD.FromBoolean(false),
                ["block_fly"] = OSD.FromBoolean(blockFly),
                ["block_fly_over"] = OSD.FromBoolean(false),
                ["allow_damage"] = OSD.FromBoolean(false),
                ["allow_land_resell"] = OSD.FromBoolean(true),
                ["agent_limit"] = OSD.FromReal(agentLimit),
                ["prim_bonus"] = OSD.FromReal(1.0),
                ["sim_access"] = OSD.FromString(simAccess.ToString()),
                ["restrict_pushobject"] = OSD.FromBoolean(false),
                ["allow_parcel_changes"] = OSD.FromBoolean(true),
                ["block_parcel_search"] = OSD.FromBoolean(false),
            };
        }

        [Test]
        public async Task TheThreeCapabilitiesAreOfferedToEveryone()
        {
            await using (Agent agent = await Agent.LogIn(m_plain))
            {
                System.Collections.Generic.IDictionary<string, Uri> offered = await agent.Viewer.Capabilities("EstateAccess", "EstateChangeInfo", "DispatchRegionInfo");
                Assert.That(offered.Keys, Is.SupersetOf(new[] { "EstateAccess", "EstateChangeInfo", "DispatchRegionInfo" }));
            }
        }

        [Test]
        public async Task AnAgentWhoIsNoManagerIsRefusedAndChangesNothing()
        {
            await using (Agent god = await Agent.LogIn(m_god))
            await using (Agent plain = await Agent.LogIn(m_plain))
            {
                uint before = await god.EstateFlags();

                LlsdResponse access = await plain.Access();
                Assert.That(access.Status, Is.EqualTo(HttpStatusCode.Forbidden), access.Raw);
                Assert.That(access.Raw, Does.Not.Contain("AllowedAgents"));
                Assert.That((await plain.ChangeInfo(EstateBody(voice: true, fixedSun: true))).Status, Is.EqualTo(HttpStatusCode.Forbidden));
                Assert.That((await plain.RegionInfo(RegionBody(blockFly: true, agentLimit: 3))).Status, Is.EqualTo(HttpStatusCode.Forbidden));

                Assert.That(await god.EstateFlags(), Is.EqualTo(before), "the estate is as it was");
            }
        }

        [Test]
        public async Task AManagerReadsTheAccessListsTheMessagesHaveSet()
        {
            UUID banned = UUID.Random(), allowedAgent = UUID.Random(), allowedGroup = UUID.Random();
            await using (Agent god = await Agent.LogIn(m_god))
            await using (Agent manager = await Agent.LogIn(m_manager))
            {
                try
                {
                    god.Viewer.Client.Estate.BanUser(banned, false);
                    god.Viewer.Client.Estate.AddAllowedUser(allowedAgent, false);
                    god.Viewer.Client.Estate.AddAllowedGroup(allowedGroup, false);

                    OSDMap body = null;
                    await LoginTests.WaitFor(() =>
                    {
                        LlsdResponse response = manager.Access().GetAwaiter().GetResult();
                        Assert.That(response.Status, Is.EqualTo(HttpStatusCode.OK), response.Raw);
                        body = (OSDMap)response.Body;
                        return ((OSDArray)body["BannedAgents"]).Any(r => ((OSDMap)r)["id"].AsUUID() == banned)
                            && ((OSDArray)body["AllowedAgents"]).Any(r => ((OSDMap)r)["id"].AsUUID() == allowedAgent)
                            && ((OSDArray)body["AllowedGroups"]).Any(r => ((OSDMap)r)["id"].AsUUID() == allowedGroup);
                    }, "the lists the messages set");

                    Assert.That(((OSDArray)body["Managers"]).Any(r => ((OSDMap)r)["agent_id"].AsUUID() == m_manager.Id), Is.True, "the manager is on the manager list");
                    OSDMap ban = ((OSDArray)body["BannedAgents"]).Cast<OSDMap>().Single(r => r["id"].AsUUID() == banned);
                    Assert.That(ban["ban_date"].AsString(), Does.StartWith("0"), "the date the viewer reads as not known");
                    Assert.That(ban.ContainsKey("banning_id") && ban.ContainsKey("last_login_date"), Is.True, "the keys LLPanelEstateAccess::requestEstateGetAccessCoro reads");
                }
                finally
                {
                    god.Viewer.Client.Estate.UnbanUser(banned, false);
                    god.Viewer.Client.Estate.RemoveAllowedUser(allowedAgent, false);
                    god.Viewer.Client.Estate.RemoveAllowedGroup(allowedGroup, false);
                }
            }
        }

        [Test]
        public async Task AManagersEstateChangeIsSeenThroughTheOldMessageAndAnAgentGetsTheEstateInfoBack()
        {
            await using (Agent manager = await Agent.LogIn(m_manager))
            {
                uint before = await manager.EstateFlags();
                const uint voice = 0x10000000, sunFixed = 0x10;
                try
                {
                    manager.EstateInfoFlags = null;
                    LlsdResponse response = await manager.ChangeInfo(EstateBody(voice: true, fixedSun: true, sunHour: 9.5));
                    Assert.That(response.Status, Is.EqualTo(HttpStatusCode.OK), response.Raw);
                    await LoginTests.WaitFor(() => manager.EstateInfoFlags != null, "the estate's info, sent as the message sends it after a change");

                    uint flags = await manager.EstateFlags();
                    Assert.That(flags & voice, Is.EqualTo(voice));
                    Assert.That(flags & sunFixed, Is.EqualTo(sunFixed));
                    Assert.That(manager.EstateInfoSun, Is.Not.EqualTo("0"), "a sun hour was given: not the global time");
                }
                finally
                {
                    await manager.ChangeInfo(EstateBody(voice: (before & voice) != 0, fixedSun: (before & sunFixed) != 0, sunHour: 0));
                }
                Assert.That((await manager.EstateFlags()) & (voice | sunFixed), Is.EqualTo(before & (voice | sunFixed)), "put back");
            }
        }

        [Test]
        public async Task AManagersRegionChangeIsSentToEveryAgentInTheRegionAsRegionInfo()
        {
            await using (Agent manager = await Agent.LogIn(m_manager))
            await using (Agent other = await Agent.LogIn(m_other))
            {
                int infos = other.RegionInfos;
                try
                {
                    LlsdResponse response = await manager.RegionInfo(RegionBody(blockFly: true, agentLimit: 27, simAccess: 42));
                    Assert.That(response.Status, Is.EqualTo(HttpStatusCode.OK), response.Raw);

                    await LoginTests.WaitFor(() => other.RegionInfos > infos, "the other agent to be sent RegionInfo");
                    Assert.That(other.LastRegionInfo.MaxAgents, Is.EqualTo((byte)27));
                    Assert.That(other.LastRegionInfo.SimAccess, Is.EqualTo((byte)42), "Adult");
                    Assert.That(((RegionFlags)other.LastRegionInfo.RegionFlags & RegionFlags.NoFly), Is.EqualTo(RegionFlags.NoFly));
                }
                finally
                {
                    await manager.RegionInfo(RegionBody(blockFly: false, agentLimit: 40, simAccess: 21));
                }
            }
        }

        [Test]
        public async Task ABodyThatIsTooLargeOrIsNotLlsdIsRefusedAndChangesNothing()
        {
            await using (Agent manager = await Agent.LogIn(m_manager))
            {
                uint before = await manager.EstateFlags();

                Uri cap = await manager.Cap("EstateChangeInfo");
                OSDMap big = EstateBody(voice: true, fixedSun: true);
                big["estate_name"] = OSD.FromString(new string('x', 10 * 1024));
                Assert.That((await ViewerSession.PostLlsd(cap, big)).Status, Is.EqualTo(HttpStatusCode.RequestEntityTooLarge));

                using (HttpClient http = new HttpClient())
                using (HttpResponseMessage response = await http.PostAsync(cap, new StringContent("this is not llsd <<<", Encoding.UTF8, "application/llsd+xml")))
                    Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));

                Assert.That((await manager.RegionInfo(new OSDArray())).Status, Is.EqualTo(HttpStatusCode.BadRequest));
                Assert.That((await manager.RegionInfo(new OSDMap { ["agent_limit"] = OSD.FromString("many") })).Status, Is.EqualTo(HttpStatusCode.BadRequest));

                Assert.That(await manager.EstateFlags(), Is.EqualTo(before));
            }
        }

        // ---- AttachmentResources and LandResources (handoff brief 20 session C item 6): what Halcyon knows, and no number it does not

        [Test]
        public async Task AnAgentWithNoAttachmentsReadsAnEmptyListAndNoSummary()
        {
            await using (Agent plain = await Agent.LogIn(m_plain))
            {
                LlsdResponse response = await ViewerSession.GetLlsd(await plain.Cap("AttachmentResources"));

                Assert.That(response.Status, Is.EqualTo(HttpStatusCode.OK), response.Raw);
                OSDMap body = (OSDMap)response.Body;
                Assert.That(((OSDArray)body["attachments"]).Count, Is.EqualTo(0));
                Assert.That(body.ContainsKey("summary"), Is.False, "no number is made up");
            }
        }

        private static OSDMap NewScript(UUID primId)
        {
            return new OSDMap
            {
                ["object_id"] = OSD.FromUUID(primId),
                ["inventory_type"] = OSD.FromInteger((int)InventoryType.LSL),
                ["asset_type"] = OSD.FromInteger((int)AssetType.LSLText),
                ["sub_type"] = OSD.FromInteger(0),
                ["name"] = OSD.FromString("Counter"),
                ["description"] = OSD.FromString("(No Description)"),
                ["permissions"] = new OSDMap { ["base"] = OSD.FromInteger(0x7FFFFFFF), ["owner"] = OSD.FromInteger(0x7FFFFFFF), ["everyone"] = OSD.FromInteger(0), ["group"] = OSD.FromInteger(0), ["next_owner"] = OSD.FromInteger(0x2000 | 0x8000) },
                ["params"] = new OSDMap { ["enabled"] = OSD.FromBoolean(true), ["vm"] = OSD.FromString("mono") },
            };
        }

        [Test]
        public async Task ASeeingGodListsTheScriptedObjectsOfAParcelInTheThreeStepsTheViewerTakes()
        {
            await using (Agent god = await Agent.LogIn(m_god))
            await using (Agent plain = await Agent.LogIn(m_plain))
            {
                await Task.Delay(3000);
                Primitive box = await TaskInventoryTests.RezBox(god.Viewer, m_god);
                LlsdResponse created = await god.Viewer.PostCapability("CreateTaskInventoryItem", NewScript(box.ID));
                Assert.That(created.Status, Is.EqualTo(HttpStatusCode.OK), created.Raw);

                // The id the viewer is given for a parcel it was told about by location (RemoteParcelRequest answers with it): the region and the point.
                Vector3 at = god.Viewer.Client.Self.SimPosition;
                UUID parcel = Util.BuildFakeParcelID(god.Viewer.Client.Network.CurrentSim.Handle, (uint)at.X, (uint)at.Y);

                LlsdResponse urls = await god.Viewer.PostCapability("LandResources", new OSDMap { ["parcel_id"] = OSD.FromUUID(parcel) });
                Assert.That(urls.Status, Is.EqualTo(HttpStatusCode.OK), urls.Raw);
                Uri summary = new Uri(((OSDMap)urls.Body)["ScriptResourceSummary"].AsString());
                Uri details = new Uri(((OSDMap)urls.Body)["ScriptResourceDetails"].AsString());

                LlsdResponse summaryResponse = await ViewerSession.GetLlsd(summary);
                Assert.That(summaryResponse.Status, Is.EqualTo(HttpStatusCode.OK), summaryResponse.Raw);
                Assert.That(((OSDMap)summaryResponse.Body).ContainsKey("summary"), Is.False, "no budget or count is made up");

                OSDMap listed = null;
                await LoginTests.WaitFor(() =>
                {
                    LlsdResponse response = ViewerSession.GetLlsd(details).GetAwaiter().GetResult();
                    Assert.That(response.Status, Is.EqualTo(HttpStatusCode.OK), response.Raw);
                    OSDMap entry = (OSDMap)((OSDArray)((OSDMap)response.Body)["parcels"]).Single();
                    listed = ((OSDArray)entry["objects"]).Cast<OSDMap>().FirstOrDefault(o => o["id"].AsUUID() == box.ID);
                    return listed != null;
                }, "the parcel's land count to include the scripted box");
                Assert.That(listed["owner_id"].AsUUID(), Is.EqualTo(m_god.Id));
                Assert.That(((OSDArray)listed["location"]).Count, Is.EqualTo(3));
                Assert.That(((OSDMap)listed["resources"]).ContainsKey("memory"), Is.False, "no memory number is made up");

                // Someone who may not list the parcel's objects is refused at the first step, by the test the message ParcelObjectOwnersRequest uses: with the answer for a parcel that is not there.
                LlsdResponse refused = await plain.Viewer.PostCapability("LandResources", new OSDMap { ["parcel_id"] = OSD.FromUUID(parcel) });
                Assert.That(refused.Status, Is.EqualTo(HttpStatusCode.NotFound), refused.Raw);

                // A crafted fake parcel id with a point outside the region is the same 404 (it was a 500 and a warning in the log), for the stranger (a crafted id from the god is the same).
                UUID outside = Util.BuildFakeParcelID(god.Viewer.Client.Network.CurrentSim.Handle, 300, 5);
                Assert.That((await plain.Viewer.PostCapability("LandResources", new OSDMap { ["parcel_id"] = OSD.FromUUID(outside) })).Status, Is.EqualTo(HttpStatusCode.NotFound));
            }
        }

        [Test]
        public async Task AFloodOfReadsIsCutAtTooManyRequests()
        {
            // An agent of its own (the count is the agent's, and is taken before the permission is asked): its first thirty are refused for another reason, the rest because there are too many.
            await using (Agent agent = await Agent.LogIn(m_other))
            {
                Uri cap = await agent.Cap("EstateAccess");
                int tooMany = 0;
                for (int i = 0; i < 60; i++)
                    if ((await ViewerSession.GetLlsd(cap)).Status == (HttpStatusCode)429)
                        tooMany++;

                Assert.That(tooMany, Is.GreaterThanOrEqualTo(25), "30 reads a minute: the rest are refused");
            }
        }
    }
}
