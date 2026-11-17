using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml.Linq;
using NUnit.Framework;
using static Halcyon.ContainerTests.Processes;

namespace Halcyon.ContainerTests
{
    /// <summary>
    /// The instant-message bridge with a real ejabberd (deploy/compose/compose.phone.yaml, brief 41 stage 1 item 5): the real XMPP server, the real bridge image, the real user server and
    /// MySQL of the Compose test grid. Only what a real server shows is tested here (the fake server of <c>ComponentStreamTests</c> covers the rest, fast): the invite API with the dedicated
    /// credential (and that it can call nothing else), an invite redeemed without a phone (the two iq stanzas of docs/in-world-messaging.md section 12.1), a scripted phone that receives an
    /// IM for a linked avatar and sends one to an avatar, the <c>access</c> rule that refuses phone-to-phone messages, a registration with no invite, the component's ping answered (H4)
    /// and what the bridge logs. The overlay runs on its own project name and ports (18200 range and 192xx), so it can run beside a developer's grid; stop a grid that holds 8000 to 8010 anyway.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class ImBridgeComposeTests
    {
        private static readonly TimeSpan UpTimeLimit = TimeSpan.FromMinutes(15);

        private const int XmppPort = 25222;
        private const int InvitePort = 25280;
        private const int PushTestPort = 25276;
        private const string Domain = "im.test";
        private const string Component = "avatars.im.test";
        private const string OfflineSecret = "halcyon-test-offline-hook-secret-0123456789";
        private const string BridgeToken = "halcyon-test-imbridge-token";

        private static readonly Guid Sender = Guid.Parse("c0ffee00-0000-4000-8000-0000000000a1");
        private static readonly Guid TestUser = Guid.Parse("5d8a2c10-0000-4000-8000-000000ac0001");

        private string m_composeFile;
        private string m_overlayFile;
        private string m_envFile;
        private string m_project;

        [OneTimeSetUp]
        public void BringUpTheGridTheServerAndTheBridge()
        {
            string compose = Path.Combine(RepositoryRoot(), "deploy", "compose");
            m_composeFile = Path.Combine(compose, "compose.yaml");
            m_overlayFile = Path.Combine(compose, "compose.phone.yaml");
            Assert.That(File.Exists(m_composeFile) && File.Exists(m_overlayFile), Is.True, "The compose files were not found under " + compose);

            m_project = "halcyon-ct-im-" + Guid.NewGuid().ToString("N").Substring(0, 8);

            // Ports the grid's own (8000, 8002, 8004, 8009, 9000, 9001) and the other overlays' do not use.
            StringBuilder env = new StringBuilder();
            env.AppendLine("HALCYON_LOGIN_PORT=18202");
            env.AppendLine("HALCYON_APERTURE_PORT=18200");
            env.AppendLine("HALCYON_INVENTORY_PORT=18204");
            env.AppendLine("HALCYON_PAGES_PORT=18209");
            env.AppendLine("HALCYON_REGION_A_PORT=19200");
            env.AppendLine("HALCYON_REGION_B_PORT=19201");
            env.AppendLine("HALCYON_XMPP_PORT=" + XmppPort);
            env.AppendLine("HALCYON_XMPP_INVITE_PORT=" + InvitePort);
            env.AppendLine("HALCYON_IMBRIDGE_PING_SECONDS=3");
            env.AppendLine("HALCYON_IMBRIDGE_PRESENCE_POLL_SECONDS=5");
            env.AppendLine("HALCYON_XMPP_PUSH_TEST_PORT=" + PushTestPort);
            string tag = Environment.GetEnvironmentVariable("HALCYON_TAG");
            if (!string.IsNullOrEmpty(tag))
                env.AppendLine("HALCYON_TAG=" + tag);
            m_envFile = Path.Combine(Path.GetTempPath(), m_project + ".env");
            File.WriteAllText(m_envFile, env.ToString());

            // Only what the bridge needs: MySQL and the schema, the shared store the user server's token store uses, the user server, the XMPP server, the cleanup sidecar and the bridge.
            ProcessResult up = Compose(UpTimeLimit, "up", "--wait", "--quiet-pull", "mysql", "db-init-core", "db-init-rdb", "valkey", "userserver", "offlinemessages", "ejabberd", "ejabberd-cleanup", "imbridge");
            Assert.That(up.ExitCode, Is.EqualTo(0),
                "docker compose up --wait failed (are the images built with `mise run images:build`, and are ports 25222, 25280, 18200 to 18209 and 19200 and 19201 free?)\n" + up.Output + "\n" + Logs());
        }

        [OneTimeTearDown]
        public void TakeDown()
        {
            if (m_project == null)
                return;

            Compose(TimeSpan.FromMinutes(3), "down", "--volumes", "--remove-orphans");
            try { File.Delete(m_envFile); } catch (IOException) { }
        }

        // ---- helpers ------------------------------------------------------------------------------------------------------------------------------

        private ProcessResult Compose(TimeSpan limit, params string[] arguments)
        {
            List<string> all = new List<string> { "compose", "--env-file", m_envFile, "-p", m_project, "-f", m_composeFile, "-f", m_overlayFile };
            all.AddRange(arguments);
            return Run(limit, "docker", all.ToArray());
        }

        private string Logs(string service = null)
        {
            ProcessResult logs = service == null
                ? Compose(TimeSpan.FromMinutes(1), "logs", "--no-color", "--tail", "80")
                : Compose(TimeSpan.FromMinutes(1), "logs", "--no-color", "--tail", "120", service);
            return "\n--- " + (service ?? "all services") + " ---\n" + Regex.Replace(logs.Output, "\u001b\\[[0-9;?]*[A-Za-z]", string.Empty);
        }

        private string ContainerOf(string service)
        {
            return Compose(TimeSpan.FromSeconds(30), "ps", "-a", "-q", service).Output.Trim();
        }

        /// <summary>curl inside the ejabberd container: the private listeners and the bridge's port are reached from inside the Compose network, as nothing outside should.</summary>
        private ProcessResult CurlInServer(params string[] curlArguments)
        {
            return Run(TimeSpan.FromMinutes(1), "docker", new[] { "exec", ContainerOf("ejabberd"), "curl", "-s", "-m", "20" }.Concat(curlArguments).ToArray());
        }

        private string Mysql(string sql)
        {
            ProcessResult result = Compose(TimeSpan.FromMinutes(1), "exec", "-T", "mysql", "mysql", "-uroot", "-phalcyon-test-root", "halcyon", "-N", "-B", "-e", sql);
            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            return Regex.Replace(result.Output, "mysql: \\[Warning\\].*\\n", string.Empty).Trim();
        }

        private string Invite(string user)
        {
            ProcessResult invite = CurlInServer("-u", "invites@" + Domain + ":halcyon-test-xmpp-invites-password", "-X", "POST", "http://127.0.0.1:5281/api/generate_invite_with_username",
                "-H", "Content-Type: application/json", "-d", "{\"username\":\"" + user + "\",\"host\":\"" + Domain + "\"}");
            using (JsonDocument json = JsonDocument.Parse(invite.Output))
            {
                string uri = json.RootElement.GetProperty("invite_uri").GetString();
                Match token = Regex.Match(uri, "preauth=([0-9a-z]+)");
                Assert.That(token.Success, Is.True, "no token in the invite: " + uri.Replace("preauth=", "preauth=<"));
                return token.Groups[1].Value;
            }
        }

        private static string SaveMessageBody(Guid from, string fromName, Guid to, string text)
        {
            return "<?xml version=\"1.0\" encoding=\"utf-8\"?><GridInstantMessage xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><fromAgentID>" + from + "</fromAgentID><fromAgentName>" + fromName
                + "</fromAgentName><toAgentID>" + to + "</toAgentID><dialog>0</dialog><fromGroup>false</fromGroup><message>" + System.Security.SecurityElement.Escape(text) + "</message><imSessionID>"
                + Guid.NewGuid() + "</imSessionID><offline>1</offline></GridInstantMessage>";
        }

        private TestPhone NewPhone()
        {
            return new TestPhone("127.0.0.1", XmppPort, Domain);
        }

        private static readonly string[] SharedAccounts = { "a-phone001", "a-phone002" };
        private bool m_accountsMade;

        /// <summary>Two linked phone accounts and the avatars they belong to, made once (in the first test that needs them).</summary>
        private void MakeAccounts()
        {
            if (m_accountsMade)
                return;

            // The invites are the real API's, redeemed without a phone.
            for (int i = 0; i < SharedAccounts.Length; i++)
            {
                using (TestPhone phone = NewPhone())
                    phone.RegisterWithInvite(Invite(SharedAccounts[i]), SharedAccounts[i], "phone-password-" + i);
            }

            // The links are inserted by hand (pairing is the next session). The linked avatar is an ordinary account the user server and the bridge both read; the second link is Test User's.
            Mysql("INSERT IGNORE INTO users (UUID, username, lastname, passwordHash, passwordSalt, created, lastLogin, email) VALUES ('" + Sender + "', 'Phone', 'Sender', 'x', '', 1, 1, 'phone@sender.test')");
            Mysql("INSERT INTO im_links (avatarId, account, state, createdAt, activatedAt, inviteExpiresAt) VALUES ('" + Sender + "', '" + SharedAccounts[0] + "', 1, UNIX_TIMESTAMP(), UNIX_TIMESTAMP(), 0)");
            Mysql("INSERT INTO im_links (avatarId, account, state, createdAt, activatedAt, inviteExpiresAt) VALUES ('" + TestUser + "', '" + SharedAccounts[1] + "', 1, UNIX_TIMESTAMP(), UNIX_TIMESTAMP(), 0)");
            m_accountsMade = true;
        }

        // ---- the tests ------------------------------------------------------------------------------------------------------------------------------

        [Test, Order(1)]
        public void TheServerTheCleanupSidecarAndTheBridgeAreHealthyAndTheBridgesHealthDoesNotLookAtTheServer()
        {
            ProcessResult ps = Compose(TimeSpan.FromSeconds(30), "ps", "-a", "--format", "{{.Service}} {{.Health}}");
            string[] lines = ps.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => Regex.Replace(l, "\u001b\\[[0-9;?]*[A-Za-z]", "").Trim()).ToArray();
            foreach (string name in new[] { "ejabberd", "imbridge", "userserver" })
                Assert.That(lines, Has.Some.EqualTo(name + " healthy"), ps.Output + "\n" + Logs(name));
            Assert.That(Logs("ejabberd-cleanup"), Does.Contain("delete_old_messages 14: done"), "the cleanup account may call its one command over the private API (H2)");

            // An outage of the server restarts nothing and turns nothing unhealthy (AGENTS.md rule 10): stop the server, the bridge stays healthy; start it again.
            Assert.That(Compose(TimeSpan.FromMinutes(2), "stop", "--timeout", "30", "ejabberd").ExitCode, Is.EqualTo(0));
            Thread.Sleep(TimeSpan.FromSeconds(8));
            ProcessResult health = Run(TimeSpan.FromSeconds(60), "docker", "exec", ContainerOf("imbridge"), "dotnet", "/app/Halcyon.ImBridge.dll", "--health-check");
            Assert.That(health.ExitCode, Is.EqualTo(0), "with the XMPP server down the bridge is still ready: " + health.Output + Logs("imbridge"));
            Assert.That(Compose(TimeSpan.FromMinutes(3), "up", "-d", "--wait", "ejabberd").ExitCode, Is.EqualTo(0), Logs("ejabberd"));
        }

        [Test, Order(2)]
        public void TheBridgeIsConnectedAsTheComponentAndTheServersPingIsAnsweredToTheComponent()
        {
            // The stream's state is an operator route and a log line, never a health check; it is read from inside the network.
            DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
            string reply = String.Empty;
            while (DateTime.UtcNow < deadline)
            {
                reply = CurlInServer("-H", "Authorization: Bearer " + BridgeToken, "http://net:8011/im/v1/stream").Output;
                if (reply.Contains("\"connected\":true"))
                    break;
                Thread.Sleep(1000);
            }
            Assert.That(reply, Does.Contain("\"connected\":true"), Logs("imbridge") + Logs("ejabberd"));

            // H4: the ping to the server's own domain goes every 3 seconds in this grid; ten seconds of them, and the connection was never dropped for want of an answer.
            Thread.Sleep(TimeSpan.FromSeconds(10));
            string log = Logs("imbridge");
            Assert.That(log, Does.Not.Contain("did not answer a ping"), "ejabberd answers a component's ping to its own domain: " + log);
            Assert.That(CurlInServer("-H", "Authorization: Bearer " + BridgeToken, "http://net:8011/im/v1/stream").Output, Does.Contain("\"connected\":true"));
        }

        [Test, Order(3)]
        public void AnInviteIsMadeWithTheDedicatedCredentialAndThatCredentialCanCallNothingElse()
        {
            string basic = "invites@" + Domain + ":halcyon-test-xmpp-invites-password";
            ProcessResult invite = CurlInServer("-u", basic, "-X", "POST", "http://127.0.0.1:5281/api/generate_invite_with_username", "-H", "Content-Type: application/json", "-d", "{\"username\":\"a-probe0001\",\"host\":\"" + Domain + "\"}");
            Assert.That(invite.Output, Does.Contain("invite_uri").And.Contain("xmpp:a-probe0001@" + Domain + "?register;preauth="));

            foreach ((string command, string body) in new[] { ("unregister", "{\"user\":\"cleanup\",\"host\":\"" + Domain + "\"}"), ("registered_users", "{\"host\":\"" + Domain + "\"}"), ("delete_old_messages", "{\"days\":14}") })
            {
                ProcessResult forbidden = CurlInServer("-o", "/dev/null", "-w", "%{http_code}", "-u", basic, "-X", "POST", "http://127.0.0.1:5281/api/" + command, "-H", "Content-Type: application/json", "-d", body);
                Assert.That(forbidden.Output.Trim(), Is.EqualTo("403"), command + " with the invite credential");
            }

            ProcessResult publicListener = CurlInServer("-o", "/dev/null", "-w", "%{http_code}", "-u", basic, "-X", "POST", "http://127.0.0.1:5280/api/generate_invite_with_username",
                "-H", "Content-Type: application/json", "-d", "{\"username\":\"a-probe0002\",\"host\":\"" + Domain + "\"}");
            Assert.That(publicListener.Output.Trim(), Is.EqualTo("404"), "/api is not on the listener the world can reach");
        }

        [Test, Order(4)]
        public void AnInviteIsRedeemedWithoutAPhoneAndARegistrationWithNoInviteIsRefused()
        {
            using (TestPhone refused = NewPhone())
                Assert.That(refused.TryRegisterWithoutInvite("a-nobody001", "whatever-password"), Is.EqualTo("error"), "in-band registration is closed except through an invite");

            MakeAccounts();   // redeems two invites and logs nothing in yet
            using (TestPhone phone = NewPhone())
                Assert.DoesNotThrow(() => phone.LogIn(SharedAccounts[0], "phone-password-0"), "the account the invite made accepts the password the redeemer chose");

            using (TestPhone twice = NewPhone())
                Assert.Throws<InvalidOperationException>(() => twice.RegisterWithInvite("a5o6ojfmbfq1h2cdb3buj5gg", "a-twice0001", "x-password"), "an unknown token is refused");
        }

        [Test, Order(5)]
        public void AnImForALinkedAvatarThatReachesSaveMessageIsAChatMessageOnThePhoneFromTheSendersContact()
        {
            MakeAccounts();
            using (TestPhone phone = NewPhone())
            {
                phone.LogIn(SharedAccounts[0], "phone-password-0");

                ProcessResult saved = CurlInServer("-X", "POST", "-H", "Content-Type: text/xml", "-d", SaveMessageBody(TestUser, "Test User", Sender, "are you there? secret-body-text-one"),
                    "http://net:8011/offline-hook/" + OfflineSecret + "/SaveMessage/");
                Assert.That(saved.Output, Does.Contain("<boolean>true</boolean>"), saved.Output + Logs("imbridge"));

                XElement chat = phone.WaitForChat();
                Assert.That(chat, Is.Not.Null, "the phone received nothing\n" + Logs("imbridge") + Logs("ejabberd"));
                Assert.That(TestPhone.BodyOf(chat), Is.EqualTo("are you there? secret-body-text-one"));
                Assert.That((string)chat.Attribute("from"), Does.StartWith("test.user@" + Component), "the sender's lowercase contact address");
                Assert.That((string)chat.Attribute("type"), Is.EqualTo("chat"));
            }

            // The bridge counted that IM in the grid's shared store, as its own Valkey user, which can touch nothing but its own keys (the overlay's ACL; review of session B, finding 1a).
            ProcessResult counted = Compose(TimeSpan.FromMinutes(1), "exec", "-T", "valkey", "valkey-cli", "-a", "halcyon-test-valkey", "--no-auth-warning", "--scan", "--pattern", "halcyon:imrate:*");
            Assert.That(counted.Output, Does.Contain("halcyon:imrate:"), "the rate counters are in the store\n" + Logs("imbridge"));
            ProcessResult denied = Compose(TimeSpan.FromMinutes(1), "exec", "-T", "valkey", "valkey-cli", "--user", "imbridge", "--pass", "halcyon-test-valkey-imbridge", "--no-auth-warning", "GET", "halcyon:token:anything");
            Assert.That(denied.Output, Does.Contain("NOPERM"), "the bridge's user cannot read the admin API's tokens");
            ProcessResult minted = Compose(TimeSpan.FromMinutes(1), "exec", "-T", "valkey", "valkey-cli", "--user", "imbridge", "--pass", "halcyon-test-valkey-imbridge", "--no-auth-warning", "SET", "halcyon:token:minted", "x");
            Assert.That(minted.Output, Does.Contain("NOPERM"), "and cannot mint one");

            // A stranger with the wrong secret is the host's 401, and nothing reaches any phone.
            ProcessResult wrong = CurlInServer("-o", "/dev/null", "-w", "%{http_code}", "-X", "POST", "-H", "Content-Type: text/xml", "-d", SaveMessageBody(TestUser, "Test User", Sender, "x"),
                "http://net:8011/offline-hook/not-the-secret-at-all-0123456789abcdef/SaveMessage/");
            Assert.That(wrong.Output.Trim(), Is.EqualTo("401"));
        }

        [Test, Order(6)]
        public void APhonesMessageToAnAvatarReachesTheRealUserServerAndTheAnswerComesBackAsANotice()
        {
            MakeAccounts();
            using (TestPhone phone = NewPhone())
            {
                phone.LogIn(SharedAccounts[0], "phone-password-0");

                phone.SendChat("test.user@" + Component, "hello Test User? secret-body-text-two");
                XElement notice = phone.WaitForChat(TimeSpan.FromSeconds(20));
                Assert.That(notice, Is.Not.Null, "no answer: the user server did not trust the bridge, or the lookup failed\n" + Logs("imbridge") + Logs("userserver"));
                Assert.That(TestPhone.BodyOf(notice), Does.StartWith("Stored for Test User"), "found by name through the real user server (H8: its trust check lets the bridge in), not logged in, and stored through the offline service behind the bridge (it is also copied to Test User's own phone, which the next test finds waiting)");
                Assert.That((string)notice.Attribute("from"), Does.StartWith("test.user@" + Component));

                phone.SendChat("no.suchperson@" + Component, "hello?");
                Assert.That(TestPhone.BodyOf(phone.WaitForChat(TimeSpan.FromSeconds(20))), Is.EqualTo("There is no avatar with that name."));
            }
        }

        [Test, Order(7)]
        public void APhoneCannotMessageAnotherPhoneTheAccessRuleRefusesItAndTheBridgesOwnMessagesStillGetThrough()
        {
            MakeAccounts();
            using (TestPhone first = NewPhone())
            using (TestPhone second = NewPhone())
            {
                first.LogIn(SharedAccounts[0], "phone-password-0");
                second.LogIn(SharedAccounts[1], "phone-password-1");

                first.SendChat(SharedAccounts[1] + "@" + Domain, "this must not arrive: secret-body-text-three");
                XElement bounce = first.ReadUntil(e => e.Name.LocalName == "message" && (string)e.Attribute("type") == "error", TimeSpan.FromSeconds(10));
                Assert.That(bounce, Is.Not.Null, "the sender is told it was refused (policy-violation)\n" + Logs("ejabberd"));
                Assert.That(second.ReadUntil(e => e.Name.LocalName == "message" && (TestPhone.BodyOf(e) ?? "").Contains("this must not arrive"), TimeSpan.FromSeconds(3)), Is.Null, "the other phone received nothing of it");

                // The bridge's own message to the same phone is delivered: the access rule allows the component's domain (without it, mod_block_strangers refuses this too).
                ProcessResult saved = CurlInServer("-X", "POST", "-H", "Content-Type: text/xml", "-d", SaveMessageBody(Sender, "Phone Sender", TestUser, "from the bridge"), "http://net:8011/offline-hook/" + OfflineSecret + "/SaveMessage/");
                Assert.That(saved.Output, Does.Contain("<boolean>true</boolean>"));
                Assert.That(TestPhone.BodyOf(second.ReadUntil(e => e.Name.LocalName == "message" && TestPhone.BodyOf(e) == "from the bridge")), Is.EqualTo("from the bridge"), "after the earlier copy of the phone's message to Test User, which waited for this phone");
            }
        }

        [Test, Order(8)]
        public void PushIsEnabledByAPhoneAndTheServerHandsAFakePushServiceANotificationWithNoSenderAndNoText()
        {
            MakeAccounts();
            using (TestComponent push = new TestComponent("127.0.0.1", PushTestPort, "push.im.test", "halcyon-test-fake-push-secret"))
            {
                using (TestPhone phone = NewPhone())
                {
                    phone.LogIn(SharedAccounts[0], "phone-password-0");
                    phone.EnableStreamManagement();
                    Assert.That(phone.EnablePush("push.im.test", "test-node-0001"), Is.EqualTo("result"), "XEP-0357 enable is accepted\n" + Logs("ejabberd"));
                }   // the phone goes away without a goodbye: the app is closed, the server keeps its session for resumption

                // A message for the phone's avatar reaches the bridge; the bridge sends it to the phone's account, which is not connected.
                ProcessResult saved = CurlInServer("-X", "POST", "-H", "Content-Type: text/xml", "-d", SaveMessageBody(TestUser, "Test User", Sender, "private text secret-body-text-push"),
                    "http://net:8011/offline-hook/" + OfflineSecret + "/SaveMessage/");
                Assert.That(saved.Output, Does.Contain("<boolean>true</boolean>"), saved.Output + Logs("imbridge"));

                XElement notification = push.WaitFor(e => e.Name.LocalName == "iq" && e.Descendants().Any(d => d.Name.LocalName == "notification"), TimeSpan.FromSeconds(20));
                Assert.That(notification, Is.Not.Null, "the fake push service was told nothing\n" + string.Join("\n", push.Received) + "\n" + string.Join("\n", Run(TimeSpan.FromSeconds(30), "docker", "logs", ContainerOf("ejabberd")).Output.Split('\n').Where(l => Regex.IsMatch(l, "(?i)push|notif|a-phone001|pending|mgmt|offline")).TakeLast(40)));

                string text = notification.ToString(SaveOptions.DisableFormatting);
                TestContext.Out.WriteLine("PUSH " + text);
                Assert.That(text, Does.Contain("test-node-0001"), "the node the app named");
                string[] fields = notification.Descendants().Where(d => d.Name.LocalName == "field").Select(d => (string)d.Attribute("var")).ToArray();
                Assert.That(fields, Is.EquivalentTo(new[] { "FORM_TYPE", "last-message-body" }), "the summary form holds exactly the form type and the fixed text (measured against ejabberd 26.09)");
                Assert.That(fields, Does.Not.Contain("last-message-sender"), "include_sender: false");
                Assert.That(notification.Descendants().Where(d => d.Name.LocalName == "field" && (string)d.Attribute("var") == "last-message-body").Select(d => d.Value).SingleOrDefault(), Is.EqualTo("New message"),
                    "include_body is a fixed text, never the message");
                Assert.That(text, Does.Not.Contain("secret-body-text-push"), "the text is not in the push");
                Assert.That(text, Does.Not.Contain("test.user"), "nor is the sender's contact address");
                Assert.That(text, Does.Not.Contain("Test User"));
            }
        }

        [Test, Order(9)]
        public void AFriendIsShownToAPhoneThatSubscribesAndTheBridgeTellsItWhenTheFriendLogsOut()
        {
            MakeAccounts();
            // The linked avatar (Phone Sender) and Test User are friends both ways, each granting the other the right to see them online; Test User is logged in according to the agents table.
            Mysql("INSERT IGNORE INTO userfriends (ownerID, friendID, friendPerms, datetimestamp) VALUES ('" + Sender + "', '" + TestUser + "', 1, 1), ('" + TestUser + "', '" + Sender + "', 1, 1)");
            Mysql("DELETE FROM agents WHERE UUID = '" + TestUser + "'");
            Mysql("INSERT INTO agents (UUID, sessionID, secureSessionID, agentIP, agentPort, agentOnline, loginTime, logoutTime, currentRegion, currentHandle, currentPos) VALUES ('" + TestUser + "', UUID(), UUID(), '127.0.0.1', 9000, 1, 1, 0, '00000000-0000-0000-0000-000000000000', 0, '<1,1,1>')");

            using (TestPhone phone = NewPhone())
            {
                phone.LogIn(SharedAccounts[0], "phone-password-0");

                // A friend of a linked avatar who is online: the poll may tell this phone before it asked. Whether the server delivers presence from a contact the phone never subscribed to is a fact to
                // record, not to assert: it is written to the test output and in docs/in-world-messaging.md.
                XElement unsolicited = phone.ReadUntil(e => e.Name.LocalName == "presence" && ((string)e.Attribute("from") ?? "").StartsWith("test.user@"), TimeSpan.FromSeconds(12));
                TestContext.Out.WriteLine("UNSOLICITED-PRESENCE-DELIVERED " + (unsolicited != null));

                phone.SendPresence("test.user@" + Component, "subscribe");
                XElement subscribed = phone.ReadUntil(e => e.Name.LocalName == "presence" && (string)e.Attribute("type") == "subscribed" && ((string)e.Attribute("from") ?? "").StartsWith("test.user@"), TimeSpan.FromSeconds(20));
                Assert.That(subscribed, Is.Not.Null, "the bridge answered the subscribe\n" + Logs("imbridge") + Logs("ejabberd"));
                XElement available = phone.ReadUntil(e => e.Name.LocalName == "presence" && (string)e.Attribute("type") == null && ((string)e.Attribute("from") ?? "").StartsWith("test.user@"), TimeSpan.FromSeconds(20));
                Assert.That(available, Is.Not.Null, "and the friend's presence: online\n" + Logs("imbridge"));

                // A contact that is not a friend gets no answer at all.
                phone.SendPresence("no.suchperson@" + Component, "subscribe");

                // The friend logs out: the poll (5 seconds here) tells the phone.
                Mysql("UPDATE agents SET agentOnline = 0 WHERE UUID = '" + TestUser + "'");
                XElement gone = phone.ReadUntil(e => e.Name.LocalName == "presence" && (string)e.Attribute("type") == "unavailable" && ((string)e.Attribute("from") ?? "").StartsWith("test.user@"), TimeSpan.FromSeconds(30));
                Assert.That(gone, Is.Not.Null, "the phone was told the friend is offline\n" + Logs("imbridge"));
                Assert.That(phone.Unclaimed.Where(e => ((string)e.Attribute("from") ?? "").StartsWith("no.suchperson@")), Is.Empty, "a contact that is not a friend gets no presence and no error");
            }
        }

        [Test, Order(10)]
        public void AnOfflineImForAnAvatarWithNoPhoneIsStoredInTheOfflineServiceBehindTheBridgeAndClaimedAtLogin()
        {
            // The overlay empties the regions' own offline service address, so without the bridge's upstream nothing would store this (review fix 3).
            Guid nobody = Guid.Parse("5d8a2c10-0000-4000-8000-000000ac0099");
            Mysql("INSERT IGNORE INTO users (UUID, username, lastname, passwordHash, passwordSalt, created, lastLogin, email) VALUES ('" + nobody + "', 'No', 'Phone', 'x', '', 1, 1, 'no@phone.test')");
            Mysql("DELETE FROM offlines WHERE toAgentId = '" + nobody + "'");

            ProcessResult saved = CurlInServer("-X", "POST", "-H", "Content-Type: text/xml", "-d", SaveMessageBody(Sender, "Phone Sender", nobody, "for someone with no phone secret-body-text-store"),
                "http://net:8011/offline-hook/" + OfflineSecret + "/SaveMessage/");
            Assert.That(saved.Output, Does.Contain("<boolean>true</boolean>"), "stored by the service behind the bridge\n" + saved.Output + Logs("imbridge"));
            Assert.That(Mysql("SELECT COUNT(*) FROM offlines WHERE toAgentId = '" + nobody + "'"), Is.EqualTo("1"));

            ProcessResult claimed = CurlInServer("-X", "POST", "-H", "Content-Type: text/xml", "-d", "<UUID><Guid>" + nobody + "</Guid></UUID>", "http://net:8011/offline-hook/" + OfflineSecret + "/RetrieveMessages/");
            Assert.That(claimed.Output, Does.Contain("for someone with no phone secret-body-text-store"), claimed.Output + Logs("imbridge"));
            DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
            while (Mysql("SELECT COUNT(*) FROM offlines WHERE toAgentId = '" + nobody + "'") != "0" && DateTime.UtcNow < deadline)
                Thread.Sleep(500);
            Assert.That(Mysql("SELECT COUNT(*) FROM offlines WHERE toAgentId = '" + nobody + "'"), Is.EqualTo("0"), "deleted by the acknowledgement after the reply");
        }

        [Test, Order(11)]
        public void TheBridgeLogHoldsNoBodyNoNameNoSecretAndNoInviteAndAStopIsClean()
        {
            string log = Logs("imbridge");
            foreach (string forbidden in new[] { "secret-body-text", "Test User", "Phone Sender", OfflineSecret, "a-phone001", "a-phone002", "halcyon-test-xmpp-component-secret", "halcyon-test-xmpp-invites-password", "halcyon-test-db", "preauth" })
                Assert.That(log, Does.Not.Contain(forbidden), "the bridge's log must not hold: " + forbidden);

            ProcessResult stopped = Compose(TimeSpan.FromMinutes(2), "stop", "--timeout", "30", "imbridge");
            Assert.That(stopped.ExitCode, Is.EqualTo(0));
            Assert.That(Run(TimeSpan.FromSeconds(30), "docker", "inspect", "--format", "{{.State.ExitCode}}", ContainerOf("imbridge")).Output.Trim(), Is.EqualTo("0"), "exit 0 after a SIGTERM and its drain");
        }
    }
}
