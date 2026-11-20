using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using MySqlConnector;
using NUnit.Framework;
using static Halcyon.IntegrationTests.Viewer.GroupTestKit;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// <c>ReadOfflineMsgs</c> through a real simulator and the built-in offline message service (handoff brief 20 session B item 4, <c>docs/offline-messages/viewer-capability.md</c>): the viewer
    /// reads the messages stored while it was away in one answer (<c>GET {cap}</c> → <c>{ messages }</c>, Firestorm <c>requestOfflineMessagesCoro</c>), the service deletes them only after the answer
    /// was written, a friendship offer and a group invitation arrive without a transaction id so that the viewer answers them by <c>AcceptFriendship</c> and <c>AcceptGroupInvite</c>, the messages
    /// that need a module (a group notice) are handed over as before, and one agent reads only its own.
    /// </summary>
    [TestFixture]
    public class ReadOfflineMessagesCapabilityTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(45);

        private static async Task Eventually(Func<bool> done, string what)
        {
            DateTime deadline = DateTime.UtcNow + Patience;
            while (!done())
            {
                Assert.That(DateTime.UtcNow, Is.LessThan(deadline), "Gave up waiting for " + what + "\n" + World.Logs());
                await Task.Delay(200);
            }
        }

        private static long Number(string sql)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                    return Convert.ToInt64(command.ExecuteScalar());
            }
        }

        private static long Rows(UUID agent) { return Number("SELECT COUNT(*) FROM offlines WHERE toAgentId = '" + agent + "'"); }

        private static async Task<ViewerAccount> NewAccount(string who)
        {
            return await World.CreateAccount(who, "Read" + Guid.NewGuid().ToString("N").Substring(0, 6));
        }

        /// <summary>Logs the account in and out, and returns when the simulator has taken the avatar out of its scene (a message sent before that is delivered to a closing client and lost).</summary>
        private static async Task LogInAndOut(ViewerAccount account)
        {
            await using (await ViewerSession.LogIn(World, account)) { }
            System.Text.RegularExpressions.Regex line = new System.Text.RegularExpressions.Regex(@"\d\d:\d\d:\d\d(?: [A-Z]+)? +- \[EVENTQUEUE\]: Deregister caps for client " + account.Id + " in region .*");
            await Eventually(() => World.Simulator.HasLine(line), "the simulator to take " + account.Id + " out of the scene");
        }

        private static async Task<LlsdResponse> Read(ViewerSession as_)
        {
            Uri cap = await as_.Capability("ReadOfflineMsgs");
            Assert.That(cap, Is.Not.Null, "The region did not offer ReadOfflineMsgs.\n" + World.Logs());
            return await ViewerSession.GetLlsd(cap);
        }

        private static OSDMap[] Messages(LlsdResponse response)
        {
            Assert.That(response.Status, Is.EqualTo(HttpStatusCode.OK), response.Raw);
            return ((OSDArray)((OSDMap)response.Body)["messages"]).Cast<OSDMap>().ToArray();
        }

        [Test]
        public async Task TheCapabilityIsOfferedWithTheBuiltInService()
        {
            await using ViewerSession agent = await ViewerSession.LogIn(World, await NewAccount("Cap"));
            Assert.That(await agent.Capability("ReadOfflineMsgs"), Is.Not.Null);
        }

        [Test]
        public async Task AMessageStoredForAnAbsentResidentIsReadInOneAnswerUnchangedAndDeletedOnceItWasWritten()
        {
            ViewerAccount alice = await NewAccount("Alice"), bob = await NewAccount("Bob");
            await LogInAndOut(bob);
            string text = "A & B <b> \"q\" 'a' &amp; &lt; \n \U0001F600";   // a carriage return would come back as a line feed: LLSD is XML, and an XML parser (the viewer's too) reads a CR LF as one line feed

            await using (ViewerSession a = await ViewerSession.LogIn(World, alice))
            {
                a.Client.Self.InstantMessage(bob.Id, text);
                await Eventually(() => Rows(bob.Id) == 1, "the message to be stored");
            }

            await using (ViewerSession b = await ViewerSession.LogIn(World, bob))
            {
                OSDMap[] messages = Messages(await Read(b));

                OSDMap m = messages.Single();
                Assert.That(m["message"].AsString(), Is.EqualTo(text), "the text, whole");
                Assert.That(m["from_agent_id"].AsUUID(), Is.EqualTo(alice.Id));
                Assert.That(m["to_agent_id"].AsUUID(), Is.EqualTo(bob.Id));
                Assert.That(m["dialog"].AsInteger(), Is.EqualTo((int)InstantMessageDialog.MessageFromAgent));
                Assert.That(m["offline"].AsInteger(), Is.EqualTo(1));
                await Eventually(() => Rows(bob.Id) == 0, "the row to be deleted once the answer was written");

                Assert.That(Messages(await Read(b)), Is.Empty, "read once: the second read has nothing");
            }
        }

        [Test]
        public async Task AFriendshipOfferIsReadWithNoTransactionIdAndAnsweredByTheCapability()
        {
            ViewerAccount alice = await NewAccount("Alice"), bob = await NewAccount("Bob");
            await LogInAndOut(bob);
            await using (ViewerSession a = await ViewerSession.LogIn(World, alice))
            {
                a.Client.Friends.OfferFriendship(bob.Id, "while you were away");
                await Eventually(() => Rows(bob.Id) == 1, "the offer to be stored");
            }

            await using (ViewerSession b = await ViewerSession.LogIn(World, bob))
            {
                OSDMap offer = Messages(await Read(b)).Single();
                Assert.That(offer["dialog"].AsInteger(), Is.EqualTo((int)InstantMessageDialog.FriendshipOffered));
                Assert.That(offer["from_agent_id"].AsUUID(), Is.EqualTo(alice.Id));
                Assert.That(offer.ContainsKey("transaction-id"), Is.False, "the viewer answers an offer that has none by AcceptFriendship");

                Uri accept = await b.Capability("AcceptFriendship");
                LlsdResponse answer = await ViewerSession.PostLlsd(new Uri(accept + "?from=" + offer["from_agent_id"].AsUUID()), new OSDMap());
                Assert.That(((OSDMap)answer.Body)["success"].AsBoolean(), Is.True, answer.Raw);
                Assert.That(Number("SELECT COUNT(*) FROM userfriends WHERE (ownerID = '" + alice.Id + "' AND friendID = '" + bob.Id + "') OR (ownerID = '" + bob.Id + "' AND friendID = '" + alice.Id + "')"), Is.EqualTo(2));
            }
        }

        [Test]
        public async Task AGroupInvitationIsReadWithNoTransactionIdAndAnsweredByTheCapability()
        {
            await using Resident alice = await GroupTestKit.NewResident("Alice", false);
            UUID group = await CreateGroup(alice);
            ViewerAccount dave = await NewAccount("Dave");
            await LogInAndOut(dave);
            alice.Client.Groups.Invite(group, new List<UUID> { UUID.Zero }, dave.Id);
            await Eventually(() => Number("SELECT COUNT(*) FROM offlines WHERE toAgentId = '" + dave.Id + "' AND dialogVal = 3") == 1, "the invitation to be stored");

            await using (ViewerSession d = await ViewerSession.LogIn(World, dave))
            {
                OSDMap invitation = Messages(await Read(d)).Single();
                Assert.That(invitation["dialog"].AsInteger(), Is.EqualTo((int)InstantMessageDialog.GroupInvitation));
                Assert.That(invitation["from_group"].AsInteger(), Is.EqualTo(1));
                Assert.That(invitation["from_agent_id"].AsUUID(), Is.EqualTo(group), "the group is the sender: the viewer takes the group's id from it");
                Assert.That(invitation.ContainsKey("transaction-id"), Is.False);
                Assert.That(invitation["binary_bucket"].AsBinary(), Has.Length.EqualTo(20), "the fee and the role, as the viewer reads them");

                Uri accept = await d.Capability("AcceptGroupInvite");
                LlsdResponse answer = await ViewerSession.PostLlsd(accept, new OSDMap { ["group"] = OSD.FromUUID(invitation["from_agent_id"].AsUUID()) });
                Assert.That(((OSDMap)answer.Body)["success"].AsBoolean(), Is.True, answer.Raw);
                Assert.That(Count("SELECT COUNT(*) FROM osgroupmembership WHERE GroupID = @g AND AgentID = @a", group, dave.Id), Is.EqualTo(1));
            }
        }

        [Test]
        public async Task AGroupNoticeIsNotInTheAnswerButIsHandedToTheViewerAsBeforeAndTheRowGoes()
        {
            // A notice is rebuilt from the group's own records and its item is held for the member: the group module delivers it, as it does with the UDP request.
            await using Resident alice = await GroupTestKit.NewResident("Alice", false);
            UUID group = await CreateGroup(alice);
            ViewerAccount dave = await NewAccount("Dave");
            await LogInAndOut(dave);
            Sql("INSERT INTO osgroupmembership (GroupID, AgentID, Contribution, ListInProfile, AcceptNotices, SelectedRoleID) VALUES (@g, @a, 0, 1, 1, @r)", ("@g", group.ToString()), ("@a", dave.Id.ToString()), ("@r", UUID.Zero.ToString()));
            Sql("INSERT INTO osgrouprolemembership (GroupID, RoleID, AgentID) VALUES (@g, @r, @a)", ("@g", group.ToString()), ("@r", UUID.Zero.ToString()), ("@a", dave.Id.ToString()));
            alice.Client.Groups.SendGroupNotice(group, new GroupNotice { Subject = "While you were away", Message = "A notice" });
            await Eventually(() => Number("SELECT COUNT(*) FROM offlines WHERE toAgentId = '" + dave.Id + "' AND dialogVal = 32") == 1, "the notice to be stored");

            ConcurrentQueue<InstantMessage> ims = new ConcurrentQueue<InstantMessage>();
            await using (ViewerSession d = await ViewerSession.LogIn(World, dave, "last", client => client.Self.IM += (s, e) => ims.Enqueue(e.IM)))
            {
                Assert.That(Messages(await Read(d)), Is.Empty, "not in the answer");
                await Eventually(() => ims.Any(i => i.Dialog == InstantMessageDialog.GroupNotice), "the notice to reach the viewer as an instant message");
                await Eventually(() => Rows(dave.Id) == 0, "the notice's row to be deleted");
            }
        }

        [Test]
        public async Task OneAgentReadsOnlyItsOwnMessages()
        {
            ViewerAccount alice = await NewAccount("Alice"), bob = await NewAccount("Bob"), mallory = await NewAccount("Mallory");
            await LogInAndOut(bob);
            await using (ViewerSession a = await ViewerSession.LogIn(World, alice))
            {
                a.Client.Self.InstantMessage(bob.Id, "for Bob only");
                await Eventually(() => Rows(bob.Id) == 1, "the message to be stored");
            }

            await using (ViewerSession m = await ViewerSession.LogIn(World, mallory))
            {
                Assert.That(Messages(await Read(m)), Is.Empty, "Mallory reads Mallory's mailbox, which is empty");
                Assert.That(Rows(bob.Id), Is.EqualTo(1), "and Bob's message is where it was");
            }

            await using (ViewerSession b = await ViewerSession.LogIn(World, bob))
                Assert.That(Messages(await Read(b)).Single()["message"].AsString(), Is.EqualTo("for Bob only"));
        }

        [Test]
        public async Task AFloodOfReadsIsRateLimited()
        {
            await using ViewerSession agent = await ViewerSession.LogIn(World, await NewAccount("Flood"));
            Uri cap = await agent.Capability("ReadOfflineMsgs");

            HttpStatusCode last = HttpStatusCode.OK;
            for (int i = 0; i < 12 && last != (HttpStatusCode)429; i++)
                last = (await ViewerSession.GetLlsd(cap)).Status;
            Assert.That(last, Is.EqualTo((HttpStatusCode)429), "more than 6 reads a minute are refused");
        }

        private static void Sql(string sql, params (string Name, object Value)[] parameters)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                {
                    foreach ((string name, object value) in parameters)
                        command.Parameters.AddWithValue(name, value);
                    command.ExecuteNonQuery();
                }
            }
        }
    }
}
