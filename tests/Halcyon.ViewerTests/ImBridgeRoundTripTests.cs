using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Halcyon.ContainerTests;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// The instant-message bridge against a real region (brief 41 stage 2 item 4): headless viewers (LibreMetaverse clients) log in to a real region whose <c>OfflineMessageURL</c> is the
    /// bridge (through a round-robin proxy that stands for a balancer in front of <b>two</b> bridge processes, both connected to the one ejabberd container as the same component), the
    /// offline message service behind the bridge is the world's own (the <c>service</c> upstream: two copies over the same MySQL), and a scripted phone logs in to ejabberd. In order: the
    /// pairing (a viewer IMs the service avatar <c>phone</c>, the reply IM carries the link, the invite is redeemed without a phone, the link goes active, the viewer is told); an IM from an
    /// online viewer to the linked, offline avatar arrives on the phone; the phone's answer arrives at the viewer from the linked avatar's id and name; the phone's message to an avatar who is
    /// not online is stored and arrives at that avatar's next login; the failover (a clean stop, a kill, a restart of one bridge while the phone sends: how many messages did not arrive);
    /// and <c>unlink</c>. The silent network cut is its own test, marked Slow and skippable. Nothing else in this assembly needs Docker for a XMPP server: the container is this fixture's.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    [Category("Integration")]
    public class ImBridgeRoundTripTests
    {
        private const string Domain = "im.test";
        private const string Component = "avatars.im.test";
        private const string EjabberdImage = "ghcr.io/processone/ejabberd@sha256:ec5cf7bc85627fd9bde47309a34600d6c16895e9808807ec9ff57426f2508115";
        private const string ComponentSecret = "viewer-test-xmpp-component-secret";
        private const string InvitesPassword = "viewer-test-xmpp-invites-password";
        private const string OfflineSecret = "viewer-test-offline-hook-secret-0123456789";
        private const string BridgeToken = "viewer-test-imbridge-token-0123456789";
        private const string RegionName = "Phone Bridge";
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(45);

        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        private sealed class Mailbox
        {
            public readonly ConcurrentQueue<InstantMessage> Ims = new ConcurrentQueue<InstantMessage>();
            public IEnumerable<InstantMessage> Plain { get { return Ims.Where(i => i.Dialog == InstantMessageDialog.MessageFromAgent); } }
        }

        private IContainer m_xmpp;
        private int m_clientPort, m_componentPort, m_apiPort, m_invitePort;
        private ViewerAccount m_service, m_alice, m_bob, m_carol;
        private readonly ChildProcess[] m_bridges = new ChildProcess[2];
        private readonly int[] m_bridgePorts = new int[2];
        private readonly string[] m_bridgeDirectories = new string[2];
        private RoundRobinProxy m_proxy;
        private string m_phoneAccount;
        private TestPhone m_phone;

        // ---- set-up ----------------------------------------------------------------------------------------------------------------------------------------

        [OneTimeSetUp]
        public async Task StartTheServerTheBridgesAndTheRegion()
        {
            string config = Path.Combine(HalcyonDatabase.RepositoryRoot, "deploy", "compose", "config", "ejabberd", "ejabberd.yml");
            m_xmpp = new ContainerBuilder(EjabberdImage)
                .WithResourceMapping(File.ReadAllBytes(config), "/opt/ejabberd/conf/ejabberd.yml")
                .WithEnvironment("EJABBERD_MACRO_ADMIN", "admin@" + Domain)
                .WithEnvironment("EJABBERD_MACRO_COMPONENT_SECRET", ComponentSecret)
                .WithEnvironment("REGISTER_ADMIN_PASSWORD", "viewer-test-xmpp-admin-password")
                .WithEnvironment("CTL_ON_CREATE", "register invites " + Domain + " " + InvitesPassword + " ; register cleanup " + Domain + " viewer-test-cleanup-password")
                .WithCreateParameterModifier(p => p.HostConfig.Sysctls = new Dictionary<string, string> { { "net.ipv4.tcp_retries2", "5" } })
                .WithPortBinding(5222, true)
                .WithPortBinding(5275, true)
                .WithPortBinding(5280, true)
                .WithPortBinding(5281, true)
                .WithLabel("halcyon.integration-tests", "ejabberd")
                .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Start accepting TCP connections at 0.0.0.0:5222"))
                .Build();
            using (CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5)))
                await m_xmpp.StartAsync(timeout.Token);
            m_clientPort = m_xmpp.GetMappedPublicPort(5222);
            m_componentPort = m_xmpp.GetMappedPublicPort(5275);
            m_invitePort = m_xmpp.GetMappedPublicPort(5280);
            m_apiPort = m_xmpp.GetMappedPublicPort(5281);
            await WaitForTheInviteApi();

            m_service = await World.CreateAccount("Phone", "Service" + Guid.NewGuid().ToString("N").Substring(0, 5));
            m_alice = await World.CreateAccount("Alice" + Guid.NewGuid().ToString("N").Substring(0, 5), "Tester");
            m_bob = await World.CreateAccount("Bob" + Guid.NewGuid().ToString("N").Substring(0, 5), "Tester");
            m_carol = await World.CreateAccount("Carol" + Guid.NewGuid().ToString("N").Substring(0, 5), "Tester");

            for (int i = 0; i < 2; i++)
                await StartBridge(i);
            m_proxy = new RoundRobinProxy(ChildProcess.FreeTcpPort(), m_bridgePorts.Select(p => "http://127.0.0.1:" + p).ToArray());

            // A region of its own whose offline module speaks the bridge's legacy protocol (a region cannot use both the service and the URL), reached through the proxy.
            await World.StartRegion(RegionName, 1003, simulator =>
            {
                var messaging = simulator.Configs["Messaging"];
                messaging.Set("OfflineMessageService", string.Empty);
                messaging.Set("OfflineMessageURL", m_proxy.Url + "/offline-hook/" + OfflineSecret);
            });

            // Each resident has logged in once, so the login server can name a region for them.
            foreach (ViewerAccount account in new[] { m_alice, m_bob, m_carol })
            {
                await using (await ViewerSession.LogIn(World, account, "uri:" + RegionName + "&128&128&30")) { }
            }
        }

        [OneTimeTearDown]
        public void StopEverything()
        {
            m_phone?.Dispose();
            m_proxy?.Dispose();
            foreach (ChildProcess bridge in m_bridges)
                bridge?.Dispose();
            foreach (string directory in m_bridgeDirectories)
            {
                if (directory != null && Directory.Exists(directory))
                {
                    try { Directory.Delete(directory, true); } catch (IOException) { }
                }
            }

            m_xmpp?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        private async Task WaitForTheInviteApi()
        {
            using (HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) })
            {
                http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("invites@" + Domain + ":" + InvitesPassword)));
                DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(90);
                while (DateTime.UtcNow < deadline)
                {
                    try
                    {
                        using (HttpResponseMessage response = await http.PostAsync("http://127.0.0.1:" + m_apiPort + "/api/generate_invite_with_username",
                            new StringContent("{\"username\":\"a-probe0000\",\"host\":\"" + Domain + "\"}", Encoding.UTF8, "application/json")))
                        {
                            if (response.IsSuccessStatusCode)
                                return;
                        }
                    }
                    catch (HttpRequestException)
                    {
                    }

                    await Task.Delay(500);
                }
            }

            Assert.Fail("The XMPP server's invite API never answered.");
        }

        private async Task StartBridge(int index)
        {
            if (m_bridgePorts[index] == 0)
                m_bridgePorts[index] = ChildProcess.FreeTcpPort();
            if (m_bridgeDirectories[index] == null)
            {
                m_bridgeDirectories[index] = Path.Combine(Path.GetTempPath(), "imbridge-viewer-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(m_bridgeDirectories[index]);
            }

            string file = Path.Combine(m_bridgeDirectories[index], "imbridge.toml");
            File.WriteAllText(file, "[ImBridge]\nlisten_address = \"127.0.0.1\"\nport = " + m_bridgePorts[index] + "\n");
            Dictionary<string, string> environment = new Dictionary<string, string>
            {
                { "HALCYON__IMBRIDGE__TOKEN", BridgeToken },
                { "HALCYON__IMBRIDGE__BEHIND_TLS_PROXY", "true" },
                { "HALCYON__IMBRIDGE__CORE_CONNECTION_STRING", HalcyonDatabase.CoreConnectionString },
                { "HALCYON__IMBRIDGE__OFFLINE_SECRET", OfflineSecret },
                { "HALCYON__IMBRIDGE__OFFLINE_UPSTREAM", "service" },
                { "HALCYON__IMBRIDGE__OFFLINE_UPSTREAM_URL", World.OfflineServiceUrl },
                { "HALCYON__IMBRIDGE__OFFLINE_UPSTREAM_TOKEN", ViewerWorld.OfflineToken },
                { "HALCYON__IMBRIDGE__SERVICE_AVATAR_ID", m_service.Id.ToString() },
                { "HALCYON__IMBRIDGE__XMPP_DOMAIN", Domain },
                { "HALCYON__IMBRIDGE__XMPP_SERVER_HOST", "127.0.0.1" },
                { "HALCYON__IMBRIDGE__XMPP_COMPONENT_PORT", m_componentPort.ToString() },
                { "HALCYON__IMBRIDGE__XMPP_COMPONENT_SECRET", ComponentSecret },
                { "HALCYON__IMBRIDGE__XMPP_ADMIN_API_URL", "http://127.0.0.1:" + m_apiPort },
                { "HALCYON__IMBRIDGE__XMPP_ADMIN_USER", "invites@" + Domain },
                { "HALCYON__IMBRIDGE__XMPP_ADMIN_PASSWORD", InvitesPassword },
                { "HALCYON__IMBRIDGE__USER_SERVER_URL", World.LoginUri.TrimEnd('/') },
                { "HALCYON__IMBRIDGE__GRID_SERVER_URL", World.GridServerUrl.TrimEnd('/') },
                // The ping is off (the default): with two copies the server routes its answer to one of them at random, so each would drop healthy connections (measured: docs/in-world-messaging.md 12.4).
                { "HALCYON__IMBRIDGE__PRESENCE_POLL_SECONDS", "5" },
                // The limits are for abuse, not for this test: a burst of a hundred messages is the point of the failover run.
                { "HALCYON__IMBRIDGE__RATE_PER_MINUTE", "10000" },
                { "HALCYON__IMBRIDGE__RATE_PER_DAY", "1000000" },
                { "HALCYON__IMBRIDGE__NEW_RECIPIENTS_PER_HOUR", "10000" },
                { "HALCYON__IMBRIDGE__PHONE_COMMANDS_PER_HOUR", "1000" },
                { "HALCYON__IMBRIDGE__COMMAND_RATE_PER_MINUTE", "10000" },
                { "HALCYON__IMBRIDGE__INBOUND_RATE_PER_PAIR_PER_MINUTE", "10000" },
                { "HALCYON__IMBRIDGE__INBOUND_RATE_PER_RECIPIENT_PER_MINUTE", "100000" },
                { "HALCYON__IMBRIDGE__PAIRING_FLOOD_PER_HOUR", "1000" },
            };
            m_bridges[index] = new ChildProcess("Halcyon.ImBridge", "Halcyon.ImBridge", m_bridgeDirectories[index], new[] { "-config=" + file }, environment);
            await m_bridges[index].WaitForReady(m_bridgePorts[index], TimeSpan.FromSeconds(60));
            await WaitUntilConnected(index);
        }

        private async Task WaitUntilConnected(int index)
        {
            using (HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) })
            {
                http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", BridgeToken);
                DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(45);
                while (DateTime.UtcNow < deadline)
                {
                    try
                    {
                        if ((await http.GetStringAsync("http://127.0.0.1:" + m_bridgePorts[index] + "/im/v1/stream")).Contains("\"connected\":true"))
                            return;
                    }
                    catch (HttpRequestException)
                    {
                    }

                    await Task.Delay(300);
                }
            }

            Assert.Fail("Bridge " + index + " never connected its stream.\n" + m_bridges[index].OutputTail());
        }

        // ---- helpers ---------------------------------------------------------------------------------------------------------------------------------------

        private static async Task<ViewerSession> LogIn(ViewerAccount account, Mailbox box)
        {
            return await ViewerSession.LogIn(World, account, "uri:" + RegionName + "&128&128&30", client => client.Self.IM += (s, e) => box.Ims.Enqueue(e.IM));
        }

        private static async Task Eventually(Func<bool> done, string what, TimeSpan? within = null)
        {
            DateTime deadline = DateTime.UtcNow + (within ?? Patience);
            while (!done())
            {
                Assert.That(DateTime.UtcNow, Is.LessThan(deadline), "Gave up waiting for " + what + "\n" + World.Logs());
                await Task.Delay(200);
            }
        }

        private const string RegionsOwnNotice = "User is not logged in. Message saved.";

        /// <summary>The service avatar's own replies: its IMs to the viewer other than the region's offline module's line, which also comes from the recipient's id (H11).</summary>
        private IEnumerable<InstantMessage> FromService(Mailbox box)
        {
            return box.Plain.Where(i => i.FromAgentID == m_service.Id && i.Message != RegionsOwnNotice);
        }

        private static string Text(string sql)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                {
                    object value = command.ExecuteScalar();
                    return value == null || value is DBNull ? null : Convert.ToString(value);
                }
            }
        }

        /// <summary>
        /// Waits until the grid says the avatar is not online (<c>agents.agentOnline</c>): a viewer that has just logged out is still online for a moment, and an IM sent in that moment is the region's
        /// to deliver to a viewer that is leaving, not the bridge's. Returns how long it took (a number for docs/in-world-messaging.md section 10).
        /// </summary>
        private async Task<TimeSpan> WaitUntilOffline(ViewerAccount account, TimeSpan? within = null)
        {
            DateTime started = DateTime.UtcNow;
            DateTime deadline = started + (within ?? TimeSpan.FromSeconds(60));
            while (Text("SELECT agentOnline FROM agents WHERE UUID = '" + account.Id + "'") == "1")
            {
                Assert.That(DateTime.UtcNow, Is.LessThan(deadline), "the grid still says " + account + " is online");
                await Task.Delay(200);
            }

            return DateTime.UtcNow - started;
        }

        private static string ContactOf(ViewerAccount account)
        {
            return (account.First + "." + account.Last).ToLowerInvariant() + "@" + Component;
        }

        private static void AskForOfflineMessages(ViewerSession session)
        {
            session.Client.Network.SendPacket(new LibreMetaverse.Packets.RetrieveInstantMessagesPacket
            {
                AgentData = new LibreMetaverse.Packets.RetrieveInstantMessagesPacket.AgentDataBlock { AgentID = session.Client.Self.AgentID, SessionID = session.Client.Self.SessionID },
            });
        }

        private TestPhone NewPhone()
        {
            return new TestPhone("127.0.0.1", m_clientPort, Domain);
        }

        private string Logs()
        {
            return m_bridges[0]?.OutputTail() + "\n" + m_bridges[1]?.OutputTail();
        }

        // ---- the round trip --------------------------------------------------------------------------------------------------------------------------------

        [Test, Order(1)]
        public async Task APairingIsDoneInTheViewerAndTheInviteIsRedeemedWithoutAPhoneAndTheLinkGoesActive()
        {
            Mailbox box = new Mailbox();
            await using (ViewerSession b = await LogIn(m_bob, box))
            {
                b.Client.Self.InstantMessage(m_service.Id, "phone");

                await Eventually(() => FromService(box).Any(), "the service avatar's reply IM with the link");
                InstantMessage reply = FromService(box).First();
                TestContext.Out.WriteLine("VIEWER-SEES-ALONGSIDE-THE-REPLY: " + string.Join(" || ", box.Plain.Where(i => i.Message == RegionsOwnNotice).Select(i => i.FromAgentName + ": " + i.Message)));
                Match token = Regex.Match(reply.Message, "(?:invites/|preauth=)([0-9a-z]+)");
                Assert.That(token.Success, Is.True, "no link in the reply IM: " + Regex.Replace(reply.Message, "[0-9a-z]{16,}", "<token>"));

                m_phoneAccount = Text("SELECT account FROM im_links WHERE avatarId = '" + m_bob.Id + "'");
                Assert.That(m_phoneAccount, Does.StartWith("a-"));
                Assert.That(Text("SELECT state FROM im_links WHERE avatarId = '" + m_bob.Id + "'"), Is.EqualTo("0"), "pending until the phone speaks");

                using (TestPhone redeem = NewPhone())
                    redeem.RegisterWithInvite(token.Groups[1].Value, m_phoneAccount, "viewer-phone-password");

                m_phone = NewPhone();
                m_phone.LogIn(m_phoneAccount, "viewer-phone-password");
                m_phone.SendChat(m_service.Id + "@" + Component, "hello");

                await Eventually(() => Text("SELECT state FROM im_links WHERE avatarId = '" + m_bob.Id + "'") == "1", "the link to go active at the phone's first message\n" + Logs());
                Assert.That(TestPhone.BodyOf(m_phone.WaitForChat(TimeSpan.FromSeconds(20))), Is.Not.Null.And.Not.Empty, "the phone is told in its chat\n" + Logs());
                await Eventually(() => FromService(box).Count() >= 2, "the viewer to be told in-world that the link is active");
            }
        }

        [Test, Order(2)]
        public async Task AnImFromAnOnlineViewerToTheLinkedOfflineAvatarArrivesOnThePhoneAndTheAnswerArrivesAtTheViewerFromTheLinkedAvatar()
        {
            TimeSpan loggedOut = await WaitUntilOffline(m_bob);
            TestContext.Out.WriteLine("H10 a viewer that logged out cleanly: the grid said offline after " + loggedOut.TotalSeconds.ToString("F1") + " s");
            Mailbox aliceBox = new Mailbox();
            await using (ViewerSession a = await LogIn(m_alice, aliceBox))
            {
                a.Client.Self.InstantMessage(m_bob.Id, "are you there? secret-body-one");

                XElement received = m_phone.WaitForChat(TimeSpan.FromSeconds(30));
                Assert.That(received, Is.Not.Null, "the phone received nothing\n" + Logs());
                Assert.That(TestPhone.BodyOf(received), Is.EqualTo("are you there? secret-body-one"));
                Assert.That((string)received.Attribute("from"), Is.EqualTo(ContactOf(m_alice)), "from the sender's contact address");

                m_phone.SendChat(ContactOf(m_alice), "yes, from my phone");
                await Eventually(() => aliceBox.Plain.Any(i => i.Message == "yes, from my phone"), "the answer to arrive at the viewer");
                InstantMessage answer = aliceBox.Plain.First(i => i.Message == "yes, from my phone");
                Assert.That(answer.FromAgentID, Is.EqualTo(m_bob.Id), "from the linked avatar's id");
                Assert.That(answer.FromAgentName, Is.EqualTo(m_bob.First + " " + m_bob.Last), "and name");
            }

            // The viewer wins and the phone gets a copy: the message was also stored for the avatar, so Bob's viewer shows it at the next login (the double delivery the brief names).
            Mailbox bobBox = new Mailbox();
            await using (ViewerSession b = await LogIn(m_bob, bobBox))
            {
                AskForOfflineMessages(b);
                await Eventually(() => bobBox.Plain.Any(i => i.Message == "are you there? secret-body-one"), "the stored copy to reach the avatar at login");
            }
        }

        [Test, Order(3)]
        public async Task APhonesMessageToAnAvatarWhoIsNotOnlineIsStoredAndArrivesAtThatAvatarsNextLogin()
        {
            await WaitUntilOffline(m_bob);
            await WaitUntilOffline(m_carol);
            m_phone.SendChat(ContactOf(m_carol), "see you at the party, Carol");
            XElement notice = m_phone.WaitForChat(TimeSpan.FromSeconds(30));
            Assert.That(TestPhone.BodyOf(notice), Does.StartWith("Stored for "), "the phone is told it was stored\n" + Logs());

            Mailbox carolBox = new Mailbox();
            await using (ViewerSession c = await LogIn(m_carol, carolBox))
            {
                AskForOfflineMessages(c);
                await Eventually(() => carolBox.Plain.Any(i => i.Message == "see you at the party, Carol"), "the stored message at Carol's login");
                InstantMessage im = carolBox.Plain.First(i => i.Message == "see you at the party, Carol");
                Assert.That(im.FromAgentID, Is.EqualTo(m_bob.Id));
                Assert.That(im.FromAgentName, Is.EqualTo(m_bob.First + " " + m_bob.Last));
            }
        }

        [Test, Order(4)]
        public async Task TwoBridgesAreConnectedAsOneComponentAndAMessageEachWayWorksWhicheverOneTheServerPicks()
        {
            foreach (int i in new[] { 0, 1 })
                await WaitUntilConnected(i);

            Mailbox aliceBox = new Mailbox();
            await using (ViewerSession a = await LogIn(m_alice, aliceBox))
            {
                for (int n = 0; n < 12; n++)
                    m_phone.SendChat(ContactOf(m_alice), "spread " + n);
                await Eventually(() => aliceBox.Plain.Count(i => i.Message.StartsWith("spread ")) >= 12, "twelve messages from the phone to arrive");

                for (int n = 0; n < 6; n++)
                    a.Client.Self.InstantMessage(m_bob.Id, "back " + n);
                int got = 0;
                while (got < 6 && m_phone.WaitForChat(TimeSpan.FromSeconds(20)) != null)
                    got++;
                Assert.That(got, Is.EqualTo(6), "six messages to the phone");
            }

            string firstLog = m_bridges[0].Output(), secondLog = m_bridges[1].Output();
            Assert.That(m_proxy.Served.Min(), Is.GreaterThan(0), "the regions' calls reached both bridges: " + string.Join(",", m_proxy.Served));
            TestContext.Out.WriteLine("BRIDGE-LOG-LINES " + firstLog.Split('\n').Length + " " + secondLog.Split('\n').Length);
        }

        /// <summary>How many of <paramref name="count"/> messages from the phone to Alice arrived at her viewer while <paramref name="during"/> ran at the midpoint.</summary>
        private async Task<(int Sent, int Received)> SendThroughAFailure(string tag, int count, Func<Task> during)
        {
            Mailbox box = new Mailbox();
            await using (ViewerSession a = await LogIn(m_alice, box))
            {
                Task failure = null;
                for (int n = 0; n < count; n++)
                {
                    m_phone.SendChat(ContactOf(m_alice), tag + " " + n);
                    if (n == count / 3)
                        failure = Task.Run(during);
                    await Task.Delay(50);
                }

                if (failure != null)
                    await failure;
                // How many were lost is the measurement, so waiting for the last one is a poll with a deadline and not an assertion.
                DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
                while (box.Plain.Select(i => i.Message).Where(m => m.StartsWith(tag + " ")).Distinct().Count() < count && DateTime.UtcNow < deadline)
                    await Task.Delay(200);

                return (count, box.Plain.Select(i => i.Message).Where(m => m.StartsWith(tag + " ")).Distinct().Count());
            }
        }

        [Test, Order(5)]
        public async Task AnInstanceStoppedCleanlyLosesNothingAKilledOneOnlyWhatItHeldInFlightAndARestartedOneIsBackInTheRotation()
        {
            // A clean stop: SIGTERM, the drain, </stream:stream>.
            var clean = await SendThroughAFailure("clean", 60, async () =>
            {
                m_bridges[0].Signal(ChildProcess.SigTerm);
                m_bridges[0].WaitForExit(TimeSpan.FromSeconds(60));
                await Task.CompletedTask;
            });
            TestContext.Out.WriteLine("FAILOVER clean stop: sent " + clean.Sent + " received " + clean.Received + " lost " + (clean.Sent - clean.Received));

            await StartBridge(0);   // restarted: back in the rotation

            // A kill: no goodbye.
            var killed = await SendThroughAFailure("killed", 60, async () =>
            {
                m_bridges[1].Dispose();
                await Task.CompletedTask;
            });
            TestContext.Out.WriteLine("FAILOVER kill: sent " + killed.Sent + " received " + killed.Received + " lost " + (killed.Sent - killed.Received));

            m_bridges[1] = null;
            await StartBridge(1);

            Assert.That(clean.Received, Is.EqualTo(clean.Sent), "a clean stop loses nothing");
            // A kill has no goodbye: what the process had read from the socket and not yet handled is gone (the spike counted stanzas the server sent; this counts what the process was holding). The
            // number is the measurement and is written to the output and the docs; the bound here is that it stays a small part of what was sent.
            Assert.That(killed.Sent - killed.Received, Is.LessThanOrEqualTo(killed.Sent / 10), "a killed process loses only what it was holding in flight");

            var again = await SendThroughAFailure("restarted", 30, () => Task.CompletedTask);
            Assert.That(again.Received, Is.EqualTo(again.Sent), "both back in the rotation");
        }

        [Test, Order(6)]
        public async Task H10AViewerThatVanishesWithoutLoggingOutIsHowLongOnlineInTheAgentsTable()
        {
            // Presence for friends reads agents.agentOnline, which a viewer that crashed leaves at 1 until the region gives up on its circuit (issue 100). This measures that, as a number for
            // docs/in-world-messaging.md section 10: the circuit is closed on the viewer's side with no logout and no CloseCircuit packet, and the row is read until it says offline.
            await WaitUntilOffline(m_carol);
            Mailbox box = new Mailbox();
            ViewerSession c = await LogIn(m_carol, box);
            Assert.That(Text("SELECT agentOnline FROM agents WHERE UUID = '" + m_carol.Id + "'"), Is.EqualTo("1"));

            DateTime vanished = DateTime.UtcNow;
            c.Client.Network.CurrentSim.Disconnect(false);
            DateTime deadline = vanished + TimeSpan.FromMinutes(6);
            while (Text("SELECT agentOnline FROM agents WHERE UUID = '" + m_carol.Id + "'") == "1" && DateTime.UtcNow < deadline)
                await Task.Delay(1000);
            double seconds = (DateTime.UtcNow - vanished).TotalSeconds;
            string state = Text("SELECT agentOnline FROM agents WHERE UUID = '" + m_carol.Id + "'");
            TestContext.Out.WriteLine("H10 a viewer that vanished with no logout: the grid said " + (state == "1" ? "STILL ONLINE after " : "offline after ") + seconds.ToString("F0") + " s");
            try { await c.DisposeAsync(); } catch (Exception) { }
            Assert.That(state, Is.EqualTo("0"), "the row went offline within six minutes (" + seconds.ToString("F0") + " s)");
        }

        [Test, Order(9)]
        public async Task UnlinkRemovesTheLinkAndTheViewerAndThePhoneAreToldAndAnImForThatAvatarIsNoLongerSentToThePhone()
        {
            Mailbox box = new Mailbox();
            await using (ViewerSession b = await LogIn(m_bob, box))
            {
                b.Client.Self.InstantMessage(m_service.Id, "unlink");
                await Eventually(() => FromService(box).Any(), "the reply to unlink");
                await Eventually(() => Text("SELECT COUNT(*) FROM im_links WHERE avatarId = '" + m_bob.Id + "'") == "0", "the link to be removed");
                Assert.That(m_phone.WaitForChat(TimeSpan.FromSeconds(20)), Is.Not.Null, "the phone is told the chat is no longer linked");
            }

            // Bob is offline again and no longer linked: an IM for him goes nowhere near the phone.
            Mailbox aliceBox = new Mailbox();
            await using (ViewerSession a = await LogIn(m_alice, aliceBox))
            {
                a.Client.Self.InstantMessage(m_bob.Id, "after the unlink");
                await Task.Delay(TimeSpan.FromSeconds(5));
                Assert.That(m_phone.ReadUntil(e => e.Name.LocalName == "message" && TestPhone.BodyOf(e) == "after the unlink", TimeSpan.FromSeconds(3)), Is.Null);
            }
        }
    }
}
