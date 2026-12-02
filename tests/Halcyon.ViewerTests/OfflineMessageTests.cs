using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LibreMetaverse;
using LibreMetaverse.Packets;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// Offline messages end to end (brief 37 stage 3): a LibreMetaverse client per resident on a real grid, the regions' <c>OfflineMessageModule</c> talking to the built-in
    /// offline message service (two copies behind a round-robin proxy, over the one MySQL). The sender is told "saved", the row is in <c>offlines</c>, the recipient logs in and
    /// the message arrives unchanged, and the row is gone once the region has acknowledged it. A failed acknowledgement keeps the message.
    /// </summary>
    [TestFixture]
    public class OfflineMessageTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(45);
        private const string FaultRegion = "Offline Fault";
        private const string MainRegion = "Integration Test Region";

        private sealed class Mailbox
        {
            public readonly ConcurrentQueue<InstantMessage> Ims = new ConcurrentQueue<InstantMessage>();
            public string[] Texts(InstantMessageDialog dialog) { return Ims.Where(i => i.Dialog == dialog).Select(i => i.Message).ToArray(); }
            public string[] Plain { get { return Texts(InstantMessageDialog.MessageFromAgent); } }
        }

        private static async Task<ViewerSession> LogIn(ViewerAccount account, Mailbox box, string start = "last")
        {
            return await ViewerSession.LogIn(World, account, start, client => client.Self.IM += (s, e) => box.Ims.Enqueue(e.IM));
        }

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

        /// <summary>The text column of every row waiting for an agent, in the order the service numbered them (the order they were stored).</summary>
        private static string[] StoredTexts(UUID agent)
        {
            List<string> texts = new List<string>();
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("SELECT offlineMessage FROM offlines WHERE toAgentId = '" + agent + "' ORDER BY id", connection))
                using (MySqlDataReader reader = command.ExecuteReader())
                {
                    while (reader.Read())
                        texts.Add(reader.GetString(0));
                }
            }
            return texts.ToArray();
        }

        private static void Sql(string sql)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                    command.ExecuteNonQuery();
            }
        }

        private static long Rows(UUID agent)
        {
            return Number("SELECT COUNT(*) FROM offlines WHERE toAgentId = '" + agent + "'");
        }

        private static async Task<ViewerAccount> NewAccount(string who)
        {
            return await World.CreateAccount(who, "Offline" + Guid.NewGuid().ToString("N").Substring(0, 6));
        }

        /// <summary>
        /// A viewer asks for its offline messages itself when it logs in; LibreMetaverse's client does not (hypothesis H5), so a test asks as a viewer does, with the
        /// <c>RetrieveInstantMessages</c> packet the region handles, once it is in the world.
        /// </summary>
        private static void AskForOfflineMessages(ViewerSession session)
        {
            session.Client.Network.SendPacket(new RetrieveInstantMessagesPacket
            {
                AgentData = new RetrieveInstantMessagesPacket.AgentDataBlock { AgentID = session.Client.Self.AgentID, SessionID = session.Client.Self.SessionID },
            });
        }

        /// <summary>The sender is told, in the viewer, what became of each message.</summary>
        private static async Task SenderIsToldSaved(Mailbox senderBox, int count)
        {
            await Eventually(() => senderBox.Texts(InstantMessageDialog.MessageFromAgent).Count(t => t == "User is not logged in. Message saved.") >= count, "the sender to be told the message was saved");
        }

        [Test]
        public async Task AnAwkwardTextIsStoredAndArrivesUnchangedAndInTheOrderSentAndTheRowGoesAfterTheAcknowledgement()
        {
            // The region sends one sender's messages to one recipient one after the other (the grid lookup in the message transfer module, then the store: each starts when the previous one
            // has finished), and every store goes through a balancer that alternates between two copies of the service: unchained, a dozen messages are numbered out of order often enough to see. So the order is read where it is
            // decided, from the rows' ids, before the recipient ever logs in, and then again as the viewer receives them.
            ViewerAccount alice = await NewAccount("Alice"), bob = await NewAccount("Bob");
            Mailbox aliceBox = new Mailbox(), bobBox = new Mailbox();
            string awkward = "Cafe & Co <b>\"hi\"</b> &amp; \U0001F600";
            string[] sent = new[] { "the first, to warm the path", awkward }.Concat(Enumerable.Range(1, 11).Select(i => "message " + i.ToString("D2") + " after it")).ToArray();

            await using (ViewerSession a = await LogIn(alice, aliceBox))
            {
                // One message, then the "saved" answer, then the next: the order of the packets of a burst is the simulator's inbound order (bursts 25 ms apart were seen swapped by it, in
                // front of this feature, and that is not decided here), so the order under test is the one this feature owns, from the message a sender sent to the id the service gave it,
                // through the grid lookup, the chain of stores and two copies of the service behind a balancer. The unit tests of the module and of the transfer module cover the burst.
                for (int i = 0; i < sent.Length; i++)
                {
                    a.Client.Self.InstantMessage(bob.Id, sent[i]);
                    await SenderIsToldSaved(aliceBox, i + 1);
                    Assert.That(StoredTexts(bob.Id), Is.EqualTo(sent.Take(i + 1)), "after the answer for message " + i);
                }
                Assert.That(Rows(bob.Id), Is.EqualTo(sent.Length), "one row for each message, in offlines");
                Assert.That(StoredTexts(bob.Id), Is.EqualTo(sent), "stored in the order sent: the ids the service gave are in that order");
            }

            await using (ViewerSession b = await LogIn(bob, bobBox))
            {
                AskForOfflineMessages(b);   // the region waits for the root agent before it claims, so the request may come at once

                await Eventually(() => bobBox.Plain.Length >= sent.Length, "all the messages to arrive for the recipient");
                // Every message, unchanged (a bare &, <, quotes, &amp;, an emoji). Not the order: the region hands them over in id order (its unit tests), but the test viewer raises each
                // packet's event on its own thread, so the order it records is the viewer library's and not the region's.
                Assert.That(bobBox.Plain.Take(sent.Length).ToArray(), Is.EquivalentTo(sent), "all of them, unchanged");
                await Eventually(() => Rows(bob.Id) == 0, "the rows to be deleted once the region acknowledged them");
            }
        }

        [Test]
        public async Task AFriendshipOfferToAnOfflineResidentIsKeptAndArrivesAtLogin()
        {
            ViewerAccount alice = await NewAccount("Alice"), bob = await NewAccount("Bob");
            Mailbox aliceBox = new Mailbox(), bobBox = new Mailbox();

            await using (ViewerSession a = await LogIn(alice, aliceBox))
            {
                a.Client.Friends.OfferFriendship(bob.Id, "be my friend");
                await Eventually(() => Rows(bob.Id) == 1, "the offer to be stored");
                Assert.That(Number("SELECT dialogVal FROM offlines WHERE toAgentId = '" + bob.Id + "'"), Is.EqualTo((long)InstantMessageDialog.FriendshipOffered));
            }

            await using (ViewerSession b = await LogIn(bob, bobBox))
            {
                await Task.Delay(TimeSpan.FromSeconds(6));
                if (bobBox.Ims.IsEmpty)
                    AskForOfflineMessages(b);

                await Eventually(() => bobBox.Ims.Any(i => i.Dialog == InstantMessageDialog.FriendshipOffered), "the friendship offer to arrive");
                await Eventually(() => Rows(bob.Id) == 0, "the offer's row to be deleted after the acknowledgement");
            }
        }

        [Test]
        public async Task ATeleportLureToAnOfflineResidentIsNotStoredAndTheServiceRefusesOneEvenWhenItIsAskedDirectly()
        {
            // Two facts, each observed and neither able to pass for want of traffic. (1) The region's own list stops a lure before the service is called: the balancer in front of the
            // service saw the store of the message sent after the lure (so the route works and the region is calling) and no store of a lure. (2) The service refuses a lure itself:
            // the same call made straight to it, with the token, is answered "not_allowed" and writes nothing.
            ViewerAccount alice = await NewAccount("Alice"), bob = await NewAccount("Bob");
            RoundRobinProxy balancer = World.OfflineProxy;
            int seenBefore = balancer.Requests.Length;

            await using (ViewerSession a = await LogIn(alice, new Mailbox()))
            {
                a.Client.Self.SendTeleportLure(bob.Id, "come and see");
                a.Client.Self.InstantMessage(bob.Id, "a message after the lure");
                await Eventually(() => Rows(bob.Id) >= 1, "the message to be stored");
            }

            (string Path, string Body)[] stores = balancer.Requests.Skip(seenBefore).Where(r => r.Path == "/offline/v1/store" && r.Body != null && r.Body.Contains(bob.Id.ToString())).ToArray();
            Assert.That(stores.Select(r => System.Text.Json.JsonDocument.Parse(r.Body).RootElement.GetProperty("message").GetString()), Is.EqualTo(new[] { "a message after the lure" }),
                "the region stored the message and called the service for nothing else: the lure never left the region");
            Assert.That(Number("SELECT COUNT(*) FROM offlines WHERE toAgentId = '" + bob.Id + "' AND dialogVal IN (22, 23, 24, 25, 26)"), Is.EqualTo(0), "no lure row");
            Assert.That(Rows(bob.Id), Is.EqualTo(1), "only the message");

            string lure = System.Text.Json.JsonSerializer.Serialize(new
            {
                fromAgentId = alice.Id.ToString(), fromAgentName = "Alice", toAgentId = bob.Id.ToString(), dialog = (int)InstantMessageDialog.RequestTeleport, fromGroup = false,
                message = "come and see", imSessionId = Guid.NewGuid().ToString(), offline = 0, position = new { x = 1, y = 2, z = 3 }, binaryBucket = "", parentEstateId = 1,
                regionId = Guid.NewGuid().ToString(), timestamp = 1700000000,
            });
            using (System.Net.Http.HttpClient http = new System.Net.Http.HttpClient())
            using (System.Net.Http.HttpRequestMessage request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Post, World.OfflineServiceUrl + "/offline/v1/store"))
            {
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", ViewerWorld.OfflineToken);
                request.Content = new System.Net.Http.StringContent(lure, System.Text.Encoding.UTF8, "application/json");
                using (System.Net.Http.HttpResponseMessage reply = await http.SendAsync(request))
                {
                    string body = await reply.Content.ReadAsStringAsync();
                    Assert.That((int)reply.StatusCode, Is.EqualTo(200), body);
                    Assert.That(System.Text.Json.JsonDocument.Parse(body).RootElement.GetProperty("reason").GetString(), Is.EqualTo("not_allowed"), body);
                }
            }
            Assert.That(Rows(bob.Id), Is.EqualTo(1), "the service wrote nothing for the lure");
        }

        [Test]
        public async Task RowsTheToolkitWroteThatAreNotForAViewerAreNeverDeliveredAndAForgedAnswerIsDeletedUnseen()
        {
            // A dialog off the service's list is never handed out at all (the claim is an allow-list), so those rows stay until they expire. A "friendship accepted" that claims to be from
            // a group is on the list as a dialog but not as a combination: the service hands it out, the region refuses to deliver it and reports it delivered so that it is deleted.
            ViewerAccount alice = await NewAccount("Alice"), bob = await NewAccount("Bob");
            Mailbox bobBox = new Mailbox();
            string insert = "INSERT INTO offlines (fromAgentId, fromAgentName, toAgentId, dialogVal, fromGroupVal, offlineMessage, messageId, xPos, yPos, zPos, binaryBucket, parentEstateId, regionId, messageTimestamp, offlineVal) VALUES ";
            Action<int, string, string> toolkitRow = (dialog, fromGroup, text) =>
                Sql(insert + "('" + alice.Id + "', 'Alice Tester', '" + bob.Id + "', " + dialog + ", '" + fromGroup + "', '" + text + "', '" + Guid.NewGuid() + "', '1', '2', '3', '', 1, '" + Guid.NewGuid() + "', UNIX_TIMESTAMP(), 0)");
            toolkitRow((int)InstantMessageDialog.GroupInvitationAccept, "false", "accept");
            toolkitRow((int)InstantMessageDialog.SessionSend, "false", "session text");
            toolkitRow((int)InstantMessageDialog.FriendshipAccepted, "true", "forged answer");
            toolkitRow((int)InstantMessageDialog.MessageFromAgent, "false", "the real message");

            await using (ViewerSession b = await LogIn(bob, bobBox))
            {
                AskForOfflineMessages(b);

                await Eventually(() => bobBox.Plain.Length >= 1, "the real message to arrive");
                await Eventually(() => Rows(bob.Id) == 2, "the real message and the forged answer to be deleted");
                Assert.That(bobBox.Plain, Is.EqualTo(new[] { "the real message" }));
                Assert.That(bobBox.Ims.Select(i => i.Dialog).Where(d => d == InstantMessageDialog.FriendshipAccepted || d == InstantMessageDialog.GroupInvitationAccept || d == InstantMessageDialog.SessionSend),
                    Is.Empty, "nothing the policy does not store reached the viewer");
                Assert.That(Number("SELECT COUNT(*) FROM offlines WHERE toAgentId = '" + bob.Id + "' AND dialogVal IN (" + (int)InstantMessageDialog.GroupInvitationAccept + "," + (int)InstantMessageDialog.SessionSend + ")"),
                    Is.EqualTo(2), "rows that are never handed out wait for their expiry");
            }
        }

        [Test]
        public async Task ATheExpiredRowIsNeverDeliveredAndARowTheToolkitsPageWroteIsDeliveredOnceAndDeleted()
        {
            ViewerAccount alice = await NewAccount("Alice"), bob = await NewAccount("Bob");
            Mailbox aliceBox = new Mailbox(), bobBox = new Mailbox();

            await using (ViewerSession a = await LogIn(alice, aliceBox))
            {
                a.Client.Self.InstantMessage(bob.Id, "this one expires");
                await SenderIsToldSaved(aliceBox, 1);
            }
            Sql("UPDATE offlines SET expiresAt = UNIX_TIMESTAMP() - 5 WHERE toAgentId = '" + bob.Id + "'");

            // What the website toolkit's offline page inserts (its statement, with its quoting): the message has '<' written as '&lt;'.
            string id = Guid.NewGuid().ToString();
            Sql("Insert into offlines (fromAgentId, fromAgentName, toAgentId, dialogVal, fromGroupVal, offlineMessage, messageId, xPos, yPos, zPos, binaryBucket, parentEstateId, regionId, messageTimestamp, offlineVal) " +
                "Values ('" + alice.Id + "','Alice Tester','" + bob.Id + "',0,'false','from the page, with &lt;angle> brackets','" + id + "','128','128','23','',1,'" + Guid.NewGuid() + "',UNIX_TIMESTAMP(),0)");

            await using (ViewerSession b = await LogIn(bob, bobBox))
            {
                await Task.Delay(TimeSpan.FromSeconds(6));
                if (bobBox.Plain.Length == 0)
                    AskForOfflineMessages(b);

                await Eventually(() => bobBox.Plain.Length >= 1, "the page's message to arrive");
                await Task.Delay(TimeSpan.FromSeconds(3));
                Assert.That(bobBox.Plain, Is.EqualTo(new[] { "from the page, with <angle> brackets" }), "once, with its '<' restored, and never the expired one");
                await Eventually(() => Number("SELECT COUNT(*) FROM offlines WHERE toAgentId = '" + bob.Id + "' AND expiresAt IS NULL") == 0, "the page's row to be deleted after the acknowledgement");
                Assert.That(Rows(bob.Id), Is.EqualTo(1), "the expired row is left for the purge, not delivered and not deleted by a delivery");
            }
        }

        [Test]
        public async Task AFailedAcknowledgementKeepsTheMessageAndItIsDeliveredAgainAfterTheLeaseThenDeleted()
        {
            // A second region whose address for the service is a proxy that forwards the claim and answers 502 to the acknowledgement: the region hands the message to the viewer and
            // cannot say so. The row keeps its claim (lease 2 seconds in this world, and a lapsed lease still carries its claim id) and the one attempt the claim counted; a login at the
            // normal region claims it again after the lease, delivers it again (the honest repeat) and now the acknowledgement goes through and the row is deleted. Every wait is a poll
            // with a deadline on what happened, not a sleep.
            int refusedAcks = 0;
            using (RoundRobinProxy fault = new RoundRobinProxy(ChildProcess.FreeTcpPort(), World.OfflineServiceUrl))
            {
                fault.Refuse = path =>
                {
                    if (!path.EndsWith("/ack", StringComparison.Ordinal))
                        return null;
                    System.Threading.Interlocked.Increment(ref refusedAcks);
                    return 502;
                };
                ChildProcess second = await World.StartRegion(FaultRegion, 1002, config => config.Configs["Messaging"].Set("OfflineMessageService", fault.Url));

                ViewerAccount alice = await NewAccount("Alice"), bob = await NewAccount("Bob");
                Mailbox aliceBox = new Mailbox(), bobBox = new Mailbox(), bobAgain = new Mailbox();
                // A new account's first login cannot name a region (the login server has no record of it yet): log Bob in once and out, as the groups tests do.
                await using (await ViewerSession.LogIn(World, bob)) { }
                await using (ViewerSession a = await LogIn(alice, aliceBox))
                {
                    a.Client.Self.InstantMessage(bob.Id, "do not lose me");
                    await SenderIsToldSaved(aliceBox, 1);
                }

                string region = "\n" + string.Join("\n", second.Output().Split('\n').Where(l => l.Contains("OFFLINE") || l.Contains("ERROR") || l.Contains("WARN")));
                await using (ViewerSession b = await LogIn(bob, bobBox, "uri:" + FaultRegion + "&128&128&30"))
                {
                    AskForOfflineMessages(b);

                    await Eventually(() => bobBox.Plain.Length >= 1, "the message to arrive at the region whose acknowledgement fails");
                    await Eventually(() => System.Threading.Volatile.Read(ref refusedAcks) >= 1, "the acknowledgement to be refused by the proxy");
                    // Nothing else of this login touches the row once the acknowledgement was refused (it stops there), so what the database says now is what the failure left.
                    Assert.That(Rows(bob.Id), Is.EqualTo(1), "not acknowledged, so not deleted: the message is kept" + region + "\nproxy served " + string.Join(",", fault.Served));
                    Assert.That(Number("SELECT claimId IS NOT NULL FROM offlines WHERE toAgentId = '" + bob.Id + "'"), Is.EqualTo(1), "still carries the claim that was never acknowledged");
                    Assert.That(Number("SELECT attempts FROM offlines WHERE toAgentId = '" + bob.Id + "'"), Is.EqualTo(1), "the one hand-over the claim counted");
                }

                fault.Refuse = null;
                await Eventually(() => Number("SELECT COUNT(*) FROM offlines WHERE toAgentId = '" + bob.Id + "' AND claimUntil <= UNIX_TIMESTAMP()") == 1, "the lease of 2 seconds to lapse");

                await using (ViewerSession b = await LogIn(bob, bobAgain, "uri:" + MainRegion + "&128&128&30"))
                {
                    AskForOfflineMessages(b);

                    await Eventually(() => bobAgain.Plain.Length >= 1, "the message to arrive again");
                    Assert.That(bobAgain.Plain[0], Is.EqualTo("do not lose me"));
                    await Eventually(() => Rows(bob.Id) == 0, "the row to be deleted once the acknowledgement goes through");
                }
            }
        }
    }
}
