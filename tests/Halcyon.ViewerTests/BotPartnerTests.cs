using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// The bot partner of the seed world's walk field (brief 58, stage 1), run for real: the script that ships in <c>deploy/compose/seed/scripts/bot-partner.lsl</c>, unchanged but for a line that says it is
    /// ready, is put in a prim of a headless viewer's avatar, and the avatar says its commands on channel 7018. The partner is a bot: the viewer is told of it as of any avatar, so the test watches it
    /// arrive, walk (at the walker, through the walker), stand and go.
    /// </summary>
    [TestFixture]
    public class BotPartnerTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        private static readonly HttpClient s_http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };

        private const int Channel = 7018;

        private static string SeedScript()
        {
            DirectoryInfo directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Halcyon.slnx")))
                directory = directory.Parent;
            Assert.That(directory, Is.Not.Null, "Halcyon.slnx not found above " + AppContext.BaseDirectory);

            string script = File.ReadAllText(Path.Combine(directory.FullName, "deploy", "compose", "seed", "scripts", "bot-partner.lsl"));
            string start = "Clean(\"Bot partner starting\");";
            Assert.That(script, Does.Contain(start));
            return script.Replace(start, start + "\n        llSay(0, \"ready\");");
        }

        /// <summary>
        /// The partner the script makes, as the viewer is told of it: the avatars named "Pair ..." (the script's FIRST name) in the sim. Not every avatar but the viewer's own: the region is shared by the
        /// whole assembly's fixtures, and an avatar an earlier fixture left behind (the bots of <c>BotOutfitFromPrimTests</c> are not removed when their owner leaves, and a viewer that has logged out
        /// is told of for a moment more) is no partner. Counting those failed these tests in a full run (an earlier fixture's two bots made "no partner yet" false at once, and "the partner to leave"
        /// time out after the partner had gone) and passed them alone.
        /// </summary>
        private static Avatar[] Others(GodRezObjectTests.Visitor visitor)
        {
            Simulator sim = visitor.Viewer.Client.Network.CurrentSim;
            return sim.ObjectsAvatars.Values.Where(a => a.ID != visitor.Viewer.Client.Self.AgentID && a.FirstName == "Pair").ToArray();
        }

        private static float Distance(GodRezObjectTests.Visitor visitor, Avatar other)
        {
            Vector3 mine = visitor.Viewer.Client.Self.SimPosition;
            return Vector2.Distance(new Vector2(mine.X, mine.Y), new Vector2(other.Position.X, other.Position.Y));
        }

        private static async Task Command(GodRezObjectTests.Visitor visitor, string command)
        {
            visitor.Viewer.Client.Self.Chat(command, Channel, ChatType.Normal);
            await Task.CompletedTask;
        }

        private static async Task<Avatar> WaitForThePartner(GodRezObjectTests.Visitor visitor)
        {
            await LoginTests.WaitFor(() => visitor.HeardStartingWith("Pair Partner is here") != null, "the partner to be made", 60);
            Avatar partner = null;
            await LoginTests.WaitFor(() => (partner = Others(visitor).FirstOrDefault()) != null, "the partner to reach the viewer");
            return partner;
        }

        private static async Task<Primitive> InstallPartnerScript(GodRezObjectTests.Visitor visitor)
        {
            return await GodRezObjectTests.InstallScript(visitor, SeedScript());
        }

        [Test]
        public async Task TheBotPartnerIsMadeWalksAtTheWalkerStandsAndIsRemovedOnCommandOnlyOneAtATime()
        {
            ViewerAccount owner = await World.CreateAccount();
            await using (GodRezObjectTests.Visitor visitor = await GodRezObjectTests.Visitor.Enter(owner, null))
            {
                await InstallPartnerScript(visitor);
                Assert.That(Others(visitor), Is.Empty, "no partner yet");

                // make: one partner, and a second make says so.
                await Command(visitor, "make");
                Avatar partner = await WaitForThePartner(visitor);
                float first = Distance(visitor, partner);
                TestContext.Out.WriteLine("the partner arrived {0:0.0} m from the walker", first);
                Assert.That(visitor.HeardStartingWith("Pair Partner is here"), Does.Contain("wearing my owner's appearance"));

                await Command(visitor, "make");
                await LoginTests.WaitFor(() => visitor.HeardStartingWith("The partner is already here") != null, "the refusal of a second partner");
                await Task.Delay(1500);
                Assert.That(Others(visitor), Has.Length.EqualTo(1), "only one at a time");

                // walk at me: it comes to the walker (and stops against them: within a couple of metres).
                await Command(visitor, "walk at me");
                await LoginTests.WaitFor(() => visitor.HeardStartingWith("The partner walks at you") != null, "the reply to walk at me");
                await LoginTests.WaitFor(() => Distance(visitor, Others(visitor).First()) < 2.5f, "the partner to reach the walker", 40);
                TestContext.Out.WriteLine("the partner walked to {0:0.00} m from the walker", Distance(visitor, Others(visitor).First()));

                // stand: it stops, and does not move for a few seconds.
                await Command(visitor, "walk through");
                await LoginTests.WaitFor(() => visitor.HeardStartingWith("The partner walks from one side") != null, "the reply to walk through");
                await Task.Delay(1500);
                await Command(visitor, "stand");
                await LoginTests.WaitFor(() => visitor.HeardStartingWith("The partner stands still") != null, "the reply to stand");
                await Task.Delay(2000);
                Vector3 stood = Others(visitor).First().Position;
                await Task.Delay(3000);
                Assert.That(Vector3.Distance(stood, Others(visitor).First().Position), Is.LessThan(0.3f), "it stands where it was stopped");

                // remove: it goes from the viewer's world.
                await Command(visitor, "remove");
                await LoginTests.WaitFor(() => visitor.HeardStartingWith("The partner is removed.") != null, "the reply to remove");
                await LoginTests.WaitFor(() => Others(visitor).Length == 0, "the partner to leave", 30);

                // and with none there, the other commands say so.
                await Command(visitor, "stand");
                await LoginTests.WaitFor(() => visitor.HeardStartingWith("There is no partner") != null, "the reply with no partner");
            }
        }

        [Test]
        public async Task TheBotPartnerWalksThroughTheWalkerAndFollowsThemOnFoot()
        {
            ViewerAccount owner = await World.CreateAccount();
            await using (GodRezObjectTests.Visitor visitor = await GodRezObjectTests.Visitor.Enter(owner, null))
            {
                await InstallPartnerScript(visitor);
                await Command(visitor, "make");
                await WaitForThePartner(visitor);

                // walk through: it is put 4 m to one side of the walker and walks towards the other; the walker is in the way.
                await Command(visitor, "walk through");
                await LoginTests.WaitFor(() => visitor.HeardStartingWith("The partner walks from one side") != null, "the reply to walk through");
                float nearest = float.MaxValue;
                for (int i = 0; i < 80; i++)
                {
                    Avatar partner = Others(visitor).FirstOrDefault();
                    if (partner != null)
                        nearest = Math.Min(nearest, Distance(visitor, partner));
                    await Task.Delay(250);
                }
                TestContext.Out.WriteLine("walk through: the nearest the partner came to the walker: {0:0.00} m", nearest);
                Assert.That(nearest, Is.LessThan(2.0f), "it walked at the walker");

                // follow me: on foot.
                await Command(visitor, "follow me");
                await LoginTests.WaitFor(() => visitor.HeardStartingWith("The partner follows you on foot") != null, "the reply to follow me");

                await Command(visitor, "no such command");
                await LoginTests.WaitFor(() => visitor.HeardStartingWith("Say /7018 make") != null, "the usage line");

                await Command(visitor, "remove");
                await LoginTests.WaitFor(() => Others(visitor).Length == 0, "the partner to leave", 30);
            }
        }

        [Test]
        public async Task TheBotPartnerIsRemovedByItselfAfterTheIdleTimeAndByASaveOfTheScriptThatResetsItLeavingNothingBehind()
        {
            ViewerAccount owner = await World.CreateAccount();
            await using (GodRezObjectTests.Visitor visitor = await GodRezObjectTests.Visitor.Enter(owner, null))
            {
                Primitive box = await InstallPartnerScript(visitor);
                Simulator sim = visitor.Viewer.Client.Network.CurrentSim;

                // The object's description, a number of seconds, stands in for the 10 minutes.
                visitor.Viewer.Client.Objects.SetDescription(sim, box.LocalID, "15");
                await Task.Delay(1500);

                await Command(visitor, "make");
                await WaitForThePartner(visitor);
                await LoginTests.WaitFor(() => visitor.HeardStartingWith("The partner is removed: no command for 15 seconds") != null, "the partner to go by itself", 60);
                await LoginTests.WaitFor(() => Others(visitor).Length == 0, "the partner to leave the viewer's world (first wait: the idle removal)", 30);
                TestContext.Out.WriteLine("progress: the first partner left");

                // A partner, then the script saved again (a reset): the new run removes what the old one left.
                visitor.Viewer.Client.Objects.SetDescription(sim, box.LocalID, "");
                await Task.Delay(1500);
                await Command(visitor, "make");
                await LoginTests.WaitFor(() => Others(visitor).Length == 1, "a partner to be made (second wait)", 60);
                TestContext.Out.WriteLine("progress: the second partner arrived");

                Uri contentsCapability = await visitor.Viewer.Capability("RequestTaskInventory");
                LlsdResponse contents = await ViewerSession.GetLlsd(new Uri(contentsCapability + "?task_id=" + box.ID));
                UUID scriptItem = ((OSDArray)((OSDMap)contents.Body)["contents"]).Cast<OSDMap>().Single(item => item["name"].AsString() == "Rezzer")["item_id"].AsUUID();
                LlsdResponse uploader = await visitor.Viewer.PostCapability("UpdateScriptTask", new OSDMap
                {
                    ["item_id"] = OSD.FromUUID(scriptItem),
                    ["task_id"] = OSD.FromUUID(box.ID),
                    ["is_script_running"] = OSD.FromInteger(1),
                    ["target"] = OSD.FromString("mono"),
                });
                Assert.That(uploader.Status, Is.EqualTo(System.Net.HttpStatusCode.OK), uploader.Raw);
                using (HttpResponseMessage response = await s_http.PostAsync(new Uri(((OSDMap)uploader.Body)["uploader"].AsString()),
                    new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(SeedScript()))))
                {
                    Assert.That(await response.Content.ReadAsStringAsync(), Does.Not.Contain("errors"));
                }

                await LoginTests.WaitFor(() => visitor.HeardStartingWith("Bot partner starting: 1 partner left from before is removed.") != null, "the new run to remove the partner left from before", 60);
                await LoginTests.WaitFor(() => Others(visitor).Length == 0, "the partner to leave (last wait: after the reset)", 30);
            }
        }
    }
}
