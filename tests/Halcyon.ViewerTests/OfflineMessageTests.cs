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
    /// the message arrives unchanged and in order, and the row is gone once the region has acknowledged it. A failed acknowledgement keeps the message.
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
            ViewerAccount alice = await NewAccount("Alice"), bob = await NewAccount("Bob");
            Mailbox aliceBox = new Mailbox(), bobBox = new Mailbox();
            string awkward = "Cafe & Co <b>\"hi\"</b> &amp; \U0001F600";
            const string second = "second, after it";

            await using (ViewerSession a = await LogIn(alice, aliceBox))
            {
                a.Client.Self.InstantMessage(bob.Id, awkward);
                a.Client.Self.InstantMessage(bob.Id, second);
                await SenderIsToldSaved(aliceBox, 2);
                Assert.That(Rows(bob.Id), Is.EqualTo(2), "one row for each message, in offlines");
            }

            await using (ViewerSession b = await LogIn(bob, bobBox))
            {
                await Task.Delay(TimeSpan.FromSeconds(6));
                if (bobBox.Plain.Length == 0)
                    AskForOfflineMessages(b);

                await Eventually(() => bobBox.Plain.Length >= 2, "both messages to arrive for the recipient");
                Assert.That(bobBox.Plain.Take(2).ToArray(), Is.EqualTo(new[] { awkward, second }), "unchanged (a bare &, <, quotes, &amp;, an emoji) and in the order sent");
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
        public async Task ATeleportLureToAnOfflineResidentIsNotStored()
        {
            ViewerAccount alice = await NewAccount("Alice"), bob = await NewAccount("Bob");

            await using (ViewerSession a = await LogIn(alice, new Mailbox()))
            {
                a.Client.Self.SendTeleportLure(bob.Id, "come and see");
                a.Client.Self.InstantMessage(bob.Id, "a message after the lure");   // proves the path works: this one is stored, the lure is not
                await Eventually(() => Rows(bob.Id) >= 1, "the message to be stored");
                await Task.Delay(TimeSpan.FromSeconds(3));
            }

            Assert.That(Number("SELECT COUNT(*) FROM offlines WHERE toAgentId = '" + bob.Id + "' AND dialogVal IN (22, 23, 24, 25, 26)"), Is.EqualTo(0), "no lure row");
            Assert.That(Rows(bob.Id), Is.EqualTo(1), "only the message");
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
            // A second region whose address for the service is a proxy that forwards the claim and answers 502 to the acknowledgement: the region hands the message to
            // the viewer and cannot say so. The row keeps its claim (lease 2 seconds in this world); a login at the normal region claims it again, delivers it again (the
            // honest repeat) and now the acknowledgement goes through and the row is deleted.
            using (RoundRobinProxy fault = new RoundRobinProxy(ChildProcess.FreeTcpPort(), World.OfflineServiceUrl))
            {
                fault.Refuse = path => path.EndsWith("/ack", StringComparison.Ordinal) ? 502 : (int?)null;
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

                await using (ViewerSession b = await LogIn(bob, bobBox, "uri:" + FaultRegion + "&128&128&30"))
                {
                    await Task.Delay(TimeSpan.FromSeconds(6));
                    if (bobBox.Plain.Length == 0)
                        AskForOfflineMessages(b);

                    await Eventually(() => bobBox.Plain.Length >= 1, "the message to arrive at the region whose acknowledgement fails");
                    await Task.Delay(TimeSpan.FromSeconds(3));
                    Assert.That(Rows(bob.Id), Is.EqualTo(1), "not acknowledged, so not deleted: the message is kept\n"
                        + string.Join("\n", second.Output().Split('\n').Where(l => l.Contains("OFFLINE") || l.Contains("ERROR") || l.Contains("regist") || l.Contains("WARN"))) + "\nproxy served " + string.Join(",", fault.Served) + " in region " + b.Client.Network.CurrentSim.Name);
                }

                fault.Refuse = null;
                await Task.Delay(TimeSpan.FromSeconds(3));   // the lease of 2 seconds lapses

                await using (ViewerSession b = await LogIn(bob, bobAgain, "uri:" + MainRegion + "&128&128&30"))
                {
                    await Task.Delay(TimeSpan.FromSeconds(6));
                    if (bobAgain.Plain.Length == 0)
                        AskForOfflineMessages(b);

                    await Eventually(() => bobAgain.Plain.Length >= 1, "the message to arrive again");
                    Assert.That(bobAgain.Plain[0], Is.EqualTo("do not lose me"));
                    await Eventually(() => Rows(bob.Id) == 0, "the row to be deleted once the acknowledgement goes through");
                }
            }
        }
    }
}
