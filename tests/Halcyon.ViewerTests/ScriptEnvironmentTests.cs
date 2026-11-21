using System;
using System.Linq;
using System.Threading.Tasks;
using LibreMetaverse;
using LibreMetaverse.Packets;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// <c>llSetEnvironment</c> through a real simulator (handoff brief 16, docs/environment.md "llSetEnvironment"): a script owned by a real estate manager (no god level) changes the region's sky, a
    /// second viewer is sent <c>RegionInfo</c> and then reads the changed day cycle through <c>ExtEnvironment</c>, a script of a stranger is refused and nobody is told, and a script that loops is
    /// throttled and the second viewer is told once, not once for each call. The harness cannot draw; what a viewer shows is the owner's check (viewer-validation.md, "Brief 16: llSetEnvironment").
    /// </summary>
    [TestFixture]
    public class ScriptEnvironmentTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        private const string RegionName = "Script Environment Region";

        private ChildProcess m_region;
        private ViewerAccount m_god, m_manager, m_stranger, m_observer;
        private static int s_channel = 32000;

        private const string Script =
            "default\n{\n" +
            "    state_entry()\n    {\n        llListen(CHANNEL, \"\", NULL_KEY, \"\");\n        llSay(0, \"ready\");\n    }\n" +
            "    listen(integer channel, string name, key id, string message)\n    {\n" +
            "        if (message == \"set\") llSay(0, \"set:\" + (string)llSetEnvironment(<-1, -1, -1>, [SKY_GAMMA, 7.5]));\n" +
            "        else if (message == \"clear\") llSay(0, \"clear:\" + (string)llSetEnvironment(<-1, -1, -1>, []));\n" +
            "        else if (message == \"get\") llSay(0, \"gamma:\" + llList2String(llGetEnvironment(<-1, -1, 0>, [SKY_GAMMA]), 0));\n" +
            "        else if (message == \"flood\")\n        {\n" +
            "            integer i; integer ok; integer throttled;\n" +
            "            for (i = 0; i < 300; ++i)\n            {\n" +
            "                integer r = llSetEnvironment(<-1, -1, -1>, [SKY_GAMMA, 1.0 + (i % 19)]);\n" +
            "                if (r == ENV_OK) ++ok; else if (r == ENV_THROTTLE) ++throttled;\n            }\n" +
            "            llSay(0, \"flood:\" + (string)ok + \":\" + (string)throttled);\n        }\n" +
            "    }\n}\n";

        [OneTimeSetUp]
        public async Task StartTheRegionAndMakeTheAccounts()
        {
            m_region = await World.StartRegion(RegionName, TestGrid.UniqueRegionX(), config => config.Configs["Startup"].Set("allow_grid_gods", true));
            m_god = await World.CreateAccount();
            m_manager = await World.CreateAccount();
            m_stranger = await World.CreateAccount();
            m_observer = await World.CreateAccount();

            // An account's first login goes to the grid's default region whatever it asks for; every later one honours its start location.
            foreach (ViewerAccount account in new[] { m_god, m_manager, m_stranger, m_observer })
            {
                await using (await ViewerSession.LogIn(World, account))
                {
                }
            }
            await GodRezObjectTests.SetGodLevel(m_god, 200);

            // A real estate manager with no god level: the god adds the account to the estate's managers, as the viewer's estate tools do.
            await using (GodRezObjectTests.Visitor god = await GodRezObjectTests.Visitor.Enter(m_god, RegionName))
            {
                god.Viewer.Client.Estate.AddEstateManager(m_manager.Id, false);
                await LoginTests.WaitFor(() => GodRezObjectTests.Scalar("SELECT COUNT(*) FROM estate_managers WHERE uuid = @a", m_manager) != "0", "the estate manager to be added");
            }
        }

        /// <summary>A second viewer: the number of <c>RegionInfo</c> messages it has been sent, and the region's environment as it reads it.</summary>
        private sealed class Observer : IAsyncDisposable
        {
            public ViewerSession Viewer;
            public int RegionInfos;

            public static async Task<Observer> Enter(ViewerAccount account)
            {
                Observer observer = new Observer();
                observer.Viewer = await ViewerSession.LogIn(World, account, "uri:" + RegionName + "&128&128&30", client =>
                {
                    client.Network.RegisterCallback(PacketType.RegionInfo, (s, e) => System.Threading.Interlocked.Increment(ref observer.RegionInfos));
                });
                await Task.Delay(3000);
                return observer;
            }

            /// <summary>The <c>environment</c> of an <c>ExtEnvironment</c> read, as a viewer asks for it after a <c>RegionInfo</c>.</summary>
            public async Task<OSDMap> Read()
            {
                LlsdResponse response = await ViewerSession.GetLlsd(await Viewer.Capability("ExtEnvironment"));
                Assert.That(response.Status, Is.EqualTo(System.Net.HttpStatusCode.OK), response.Raw);
                return (OSDMap)((OSDMap)response.Body)["environment"];
            }

            public async ValueTask DisposeAsync() { await Viewer.DisposeAsync(); }
        }

        /// <summary>The gamma of every keyframe of the ground-level sky track of a day cycle the region sent.</summary>
        private static double[] Gammas(OSDMap environment)
        {
            OSDMap day = (OSDMap)environment["day_cycle"];
            OSDMap frames = (OSDMap)day["frames"];
            return ((OSDArray)((OSDArray)day["tracks"])[1]).Select(key => ((OSDMap)frames[((OSDMap)key)["key_name"].AsString()])["gamma"].AsReal()).ToArray();
        }

        private static async Task<GodRezObjectTests.Visitor> ObjectOwnedBy(ViewerAccount account, int channel)
        {
            GodRezObjectTests.Visitor visitor = await GodRezObjectTests.Visitor.Enter(account, RegionName);
            await GodRezObjectTests.InstallScript(visitor, Script.Replace("CHANNEL", channel.ToString()));
            return visitor;
        }

        [Test]
        public async Task AnEstateManagersScriptChangesTheRegionAndASecondViewerIsToldAndReadsTheChange()
        {
            int channel = System.Threading.Interlocked.Increment(ref s_channel);
            await using Observer observer = await Observer.Enter(m_observer);
            await using GodRezObjectTests.Visitor owner = await ObjectOwnedBy(m_manager, channel);
            OSDMap before = await observer.Read();
            Assert.That(Gammas(before), Is.All.Not.EqualTo(7.5));
            int infos = observer.RegionInfos;

            await owner.Say("set", channel);
            await LoginTests.WaitFor(() => owner.HeardStartingWith("set:") != null, "the script to answer");
            Assert.That(owner.HeardStartingWith("set:"), Is.EqualTo("set:1"), "ENV_OK");

            await LoginTests.WaitFor(() => observer.RegionInfos > infos, "the other viewer to be sent RegionInfo");
            OSDMap after = await observer.Read();
            Assert.That(Gammas(after), Is.All.EqualTo(7.5), "what a viewer reads after RegionInfo is the layered day");
            Assert.That(after["env_version"].AsInteger(), Is.GreaterThan(before["env_version"].AsInteger()), "the version rose, so a viewer asks again");

            await owner.Say("get", channel);
            await LoginTests.WaitFor(() => owner.HeardStartingWith("gamma:") != null, "the script to read the environment back");
            Assert.That(owner.HeardStartingWith("gamma:"), Does.StartWith("gamma:7.5"));

            infos = observer.RegionInfos;
            await owner.Say("clear", channel);
            await LoginTests.WaitFor(() => owner.HeardStartingWith("clear:") != null, "the script to answer");
            Assert.That(owner.HeardStartingWith("clear:"), Is.EqualTo("clear:1"));
            await LoginTests.WaitFor(() => observer.RegionInfos > infos, "the other viewer to be sent RegionInfo");
            Assert.That(Gammas(await observer.Read()), Is.All.Not.EqualTo(7.5), "the empty list took the change off");
        }

        [Test]
        public async Task AStrangersScriptIsRefusedNobodyIsToldAndNothingChanges()
        {
            int channel = System.Threading.Interlocked.Increment(ref s_channel);
            await using Observer observer = await Observer.Enter(m_observer);
            await using GodRezObjectTests.Visitor owner = await ObjectOwnedBy(m_stranger, channel);
            OSDMap before = await observer.Read();
            int infos = observer.RegionInfos;

            await owner.Say("set", channel);
            await LoginTests.WaitFor(() => owner.HeardStartingWith("set:") != null, "the script to answer");
            Assert.That(owner.HeardStartingWith("set:"), Is.EqualTo("set:-9"), "ENV_NO_PERMISSIONS: the owner is no estate manager");

            await Task.Delay(3000);
            Assert.That(observer.RegionInfos, Is.EqualTo(infos), "nobody was told");
            OSDMap after = await observer.Read();
            Assert.That(after["env_version"].AsInteger(), Is.EqualTo(before["env_version"].AsInteger()));
            Assert.That(Gammas(after), Is.All.Not.EqualTo(7.5));
        }

        [Test]
        public async Task AScriptThatLoopsIsThrottledAndTheSecondViewerIsToldOnceNotOnceForEachCall()
        {
            int channel = System.Threading.Interlocked.Increment(ref s_channel);
            await using Observer observer = await Observer.Enter(m_observer);
            await using GodRezObjectTests.Visitor owner = await ObjectOwnedBy(m_manager, channel);
            int infos = observer.RegionInfos;

            await owner.Say("flood", channel);
            await LoginTests.WaitFor(() => owner.HeardStartingWith("flood:") != null, "the loop to finish");
            string[] counts = owner.HeardStartingWith("flood:").Split(':');
            int ok = int.Parse(counts[1]), throttled = int.Parse(counts[2]);

            Assert.That(ok + throttled, Is.EqualTo(300), "every call was answered with ENV_OK or ENV_THROTTLE, and the script ran to the end");
            Assert.That(ok, Is.InRange(5, 30), "the burst of one script, and a little more as the loop took time");
            await Task.Delay(4000);
            int told = observer.RegionInfos - infos;
            Assert.That(told, Is.InRange(1, 4), "RegionInfo once at the start and once for the rest: not once for each of " + ok + " accepted calls");

            // What the second viewer reads is what the script last set.
            await owner.Say("get", channel);
            await LoginTests.WaitFor(() => owner.HeardStartingWith("gamma:") != null, "the script to read the environment back");
            double scripts = double.Parse(owner.HeardStartingWith("gamma:").Substring("gamma:".Length), System.Globalization.CultureInfo.InvariantCulture);
            Assert.That(Gammas(await observer.Read()), Is.All.EqualTo(scripts).Within(0.001));
        }
    }
}
