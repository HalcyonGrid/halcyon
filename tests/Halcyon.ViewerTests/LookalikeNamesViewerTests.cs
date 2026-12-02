using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// Account names that are Unicode, and the names that look like each other (handoff brief 62, part B), through a real grid and the headless viewer: a viewer logs in with a first and last name in another
    /// script (the XML-RPC login carries them as UTF-8), is known to the region, to chat, to instant messages and to LSL by that name, a decomposed spelling logs in to the account stored composed and a
    /// look-alike spelling does not, the console refuses a look-alike of an account's name, and a viewer's attempt to make a group named like another is refused with one neutral message. Firestorm's login field
    /// only types ASCII (<c>docs/unicode.md</c>), which is the viewer's limit: the protocol and the server carry any name.
    /// </summary>
    [TestFixture]
    public class LookalikeNamesViewerTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        private static string Hex()
        {
            return Guid.NewGuid().ToString("N").Substring(0, 6);
        }

        private GodRezObjectTests.Visitor m_ivan;
        private GodRezObjectTests.Visitor m_jose;
        private string m_ivanFirst, m_ivanLast, m_joseFirst, m_joseLast;
        private readonly List<(string From, string Message)> m_chat = new List<(string, string)>();
        private readonly List<InstantMessage> m_instantMessages = new List<InstantMessage>();

        [OneTimeSetUp]
        public async Task TwoViewersWithNamesInOtherScripts()
        {
            m_ivanFirst = "Иван" + Hex();
            m_ivanLast = "Петров";
            m_joseFirst = "José" + Hex();
            m_joseLast = "田中";
            ViewerAccount ivan = await World.CreateAccount(m_ivanFirst, m_ivanLast);
            ViewerAccount jose = await World.CreateAccount(m_joseFirst, m_joseLast);
            m_ivan = await GodRezObjectTests.Visitor.Enter(ivan, null);
            m_jose = await GodRezObjectTests.Visitor.Enter(jose, null);
            m_jose.Viewer.Client.Self.ChatFromSimulator += (s, e) => { lock (m_chat) m_chat.Add((e.FromName, e.Message)); };
            m_jose.Viewer.Client.Self.IM += (s, e) => { lock (m_instantMessages) m_instantMessages.Add(e.IM); };
        }

        [OneTimeTearDown]
        public async Task LogOut()
        {
            await m_ivan.DisposeAsync();
            await m_jose.DisposeAsync();
        }

        private static async Task<bool> Poll(Func<bool> condition, int seconds)
        {
            DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(seconds);
            while (DateTime.UtcNow < deadline)
            {
                if (condition())
                    return true;
                await Task.Delay(100);
            }

            return condition();
        }

        [Test]
        public void TheLoginProtocolCarriedTheNameAndTheViewerKnowsItselfByIt()
        {
            Assert.That(m_ivan.Viewer.Client.Self.FirstName, Is.EqualTo(m_ivanFirst));
            Assert.That(m_ivan.Viewer.Client.Self.LastName, Is.EqualTo(m_ivanLast));
            Assert.That(m_jose.Viewer.Client.Self.LastName, Is.EqualTo(m_joseLast), "a CJK last name");
            Assert.That(m_ivan.Viewer.RawLoginResponse, Does.Contain(m_ivanFirst), "the login answer names the account as it is stored, in UTF-8");
        }

        [Test]
        public async Task ChatAndInstantMessagesCarryTheSendersNameInItsOwnScript()
        {
            string said = "hello from " + Hex();
            m_ivan.Viewer.Client.Self.Chat(said, 0, ChatType.Normal);
            Assert.That(await Poll(() => { lock (m_chat) return m_chat.Any(c => c.Message == said); }, 15), Is.True, "the other viewer heard it");
            string from;
            lock (m_chat)
                from = m_chat.First(c => c.Message == said).From;
            Assert.That(from, Is.EqualTo(m_ivanFirst + " " + m_ivanLast), "the name a chat line carries is the legacy name: first and last, as stored");

            string im = "instant " + Hex();
            m_ivan.Viewer.Client.Self.InstantMessage(m_jose.Account.Id, im);
            Assert.That(await Poll(() => { lock (m_instantMessages) return m_instantMessages.Any(m => m.Message == im); }, 15), Is.True, "the other viewer got the instant message");
            lock (m_instantMessages)
                Assert.That(m_instantMessages.First(m => m.Message == im).FromAgentName, Is.EqualTo(m_ivanFirst + " " + m_ivanLast));
        }

        [Test]
        public async Task AScriptSeesTheOwnersNameInEveryFormTheNameFunctionsGive()
        {
            string script = "default\n{\n    state_entry()\n    {\n        llSay(0, \"ready\");\n        key o = llGetOwner();\n"
                + "        llSay(0, \"key2name:\" + llKey2Name(o));\n        llSay(0, \"username:\" + llGetUsername(o));\n    }\n}\n";
            await GodRezObjectTests.InstallScript(m_ivan, script);

            string legacy = m_ivanFirst + " " + m_ivanLast;
            Assert.That(await Poll(() => m_ivan.HasHeard("key2name:" + legacy), 20), Is.True, "llKey2Name gives first and last as stored: " + string.Join(" | ", m_ivan.Heard.Take(10)));
            Assert.That(await Poll(() => m_ivan.HeardStartingWith("username:") != null, 20), Is.True);
            Assert.That(m_ivan.HeardStartingWith("username:"), Is.EqualTo("username:" + (m_ivanFirst + "." + m_ivanLast).ToLowerInvariant()), "llGetUsername is lower case first.last in any script");
        }

        [Test]
        public async Task ADecomposedSpellingLogsInToTheAccountStoredComposedAndALookalikeDoesNot()
        {
            string suffix = "a" + Hex();
            string composed = "José" + suffix;
            ViewerAccount account = await World.CreateAccount(composed, "García");

            string decomposed = await ViewerSession.RawLogin(World, new ViewerAccount("Jose\u0301" + suffix, "Garci\u0301a", account.Password, account.Id));
            Assert.That(decomposed, Does.Contain("seed_capability"), "the NFD spelling of the same name is the same account: " + decomposed);

            // Nobody is left logged in by a raw login that went through: log the account out by logging in properly and out again.
            await using (await ViewerSession.LogIn(World, account))
            {
            }

            int at = suffix.IndexOf('a');
            string lookalikeFirst = "José" + suffix.Substring(0, at) + "а" + suffix.Substring(at + 1);   // Cyrillic small a
            string lookalike = await ViewerSession.RawLogin(World, new ViewerAccount(lookalikeFirst, "García", account.Password, account.Id));
            Assert.That(lookalike, Does.Contain("<name>login</name>").And.Contain("false"), "a look-alike never reaches the account, though it has the password: " + lookalike);
            Assert.That(lookalike, Does.Not.Contain("seed_capability"));

            string digit = await ViewerSession.RawLogin(World, new ViewerAccount("J0sé" + suffix, "García", account.Password, account.Id));
            Assert.That(digit, Does.Contain("false"), "nor does a digit for a letter");
        }

        [Test]
        public async Task TheConsoleRefusesAnAccountWhoseNameLooksLikeAnotherAndSaysNothingMore()
        {
            string suffix = Hex();
            await World.CreateAccount("Zed" + suffix, "Smith");
            string lookalike = "Zеd" + suffix;   // Cyrillic small ie

            World.UserServer.WriteLine("create user " + lookalike + " Smith some-password 1000 1000 z@example.com");

            Assert.That(await Poll(() => World.UserServer.OutputTail().Contains("looks like another account's name", StringComparison.Ordinal), 30), Is.True, World.UserServer.OutputTail());
            Assert.That(Count("SELECT COUNT(*) FROM users WHERE username = @f", ("@f", lookalike)), Is.EqualTo(0), "nothing was created");
            Assert.That(World.UserServer.OutputTail(), Does.Not.Contain("Zed" + suffix + " Smith looks"), "the line names no account");
        }

        private static long Count(string sql, params (string Name, object Value)[] parameters)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                {
                    foreach ((string name, object value) in parameters)
                        command.Parameters.AddWithValue(name, value);
                    return Convert.ToInt64(command.ExecuteScalar());
                }
            }
        }

        [Test]
        public async Task AGroupNamedLikeAnotherGroupIsRefusedWithOneNeutralMessageAndAReservedNameToo()
        {
            await using (GroupTestKit.Resident founder = await GroupTestKit.NewResident("Founder", false))
            {
                string suffix = Hex();
                await GroupTestKit.CreateGroup(founder, "Plrates " + suffix);
                founder.Created.Clear();

                foreach (string name in new[] { "P1rates " + suffix, "Рlrates " + suffix, "Halcyon Helpers " + suffix, "HALCYØN " + suffix })
                {
                    founder.Client.Groups.RequestCreateGroup(new Group { Name = name, Charter = "x", ShowInList = true, OpenEnrollment = false, MembershipFee = 0 });
                    GroupCreatedReplyEventArgs reply = await GroupTestKit.Eventually(() => founder.Created.TryDequeue(out GroupCreatedReplyEventArgs e) ? e : null, "the reply to " + name);
                    Assert.That(reply.Success, Is.False, name);
                    Assert.That(reply.Message, Is.EqualTo("That group name cannot be used."), "one message for a look-alike and a reserved name");
                }

                // The same name in another case is the old exact check's, with the message it always had.
                founder.Client.Groups.RequestCreateGroup(new Group { Name = "PLRATES " + suffix, Charter = "x", ShowInList = true, OpenEnrollment = false, MembershipFee = 0 });
                GroupCreatedReplyEventArgs sameName = await GroupTestKit.Eventually(() => founder.Created.TryDequeue(out GroupCreatedReplyEventArgs e) ? e : null, "the reply to the same name");
                Assert.That(sameName.Success, Is.False);
                Assert.That(sameName.Message, Is.EqualTo("A group with the same name already exists."));

                Assert.That(Count("SELECT COUNT(*) FROM osgroup WHERE Name LIKE @n", ("@n", "%" + suffix)), Is.EqualTo(1), "only the first group exists");
            }
        }
    }
}
