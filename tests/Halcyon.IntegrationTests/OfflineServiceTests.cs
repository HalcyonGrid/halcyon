using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.OfflineMessages;
using Halcyon.ServiceHost.Tests.Contract;
using LibreMetaverse;
using log4net.Core;
using MySqlConnector;
using NUnit.Framework;
using static Halcyon.IntegrationTests.OfflineTestSupport;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The offline message service over the real MySQL: the service in process on a free port (the host), the grid's
    /// core database from the shared fixture, a unique agent id in every test (the database is shared). Every claim, acknowledgement and store goes
    /// over HTTP as a region sends it; SQL is used to arrange (an expired row, a lapsed lease) and to look (is the row still there).
    /// </summary>
    [TestFixture]
    public class OfflineServiceTests
    {
        private const string ToolkitInsert = "INSERT INTO offlines (fromAgentId, fromAgentName, toAgentId, dialogVal, fromGroupVal, offlineMessage, messageId, xPos, yPos, zPos, binaryBucket, parentEstateId, regionId, messageTimestamp, offlineVal) VALUES ";

        /// <summary>A row as the website toolkit's page writes it (no expiry), with whatever dialog and from-group text a test wants; ids are valid unless a test breaks them.</summary>
        private static void ToolkitRow(string agent, int dialog, string text, string name = "Toolkit Sender", string from = null, string fromGroup = "false", string bucket = "AAAA")
        {
            string id = Guid.NewGuid().ToString();
            Sql(ToolkitInsert + "('" + (from ?? Guid.NewGuid().ToString()) + "', '" + name + "', '" + agent + "', " + dialog + ", '" + fromGroup + "', '" + text + "', '" + id + "', '1', '2', '3', '" + bucket + "', 1, '" + id + "', UNIX_TIMESTAMP(), 0)");
        }

        // store, claim, acknowledge

        [Test]
        public async Task AMessageStoredIsClaimedWithEveryFieldAndSeveralComeBackInTheOrderStored()
        {
            using (Service service = new Service(null))
            {
                string agent = CreateAccount();
                List<JsonObject> sent = new List<JsonObject>();
                for (int i = 0; i < 3; i++)
                {
                    JsonObject message = Message(agent, "message " + i, name: "Sender " + i);
                    sent.Add(message);
                    JsonNode reply = await service.Store(message);
                    Assert.That(reply["stored"].GetValue<bool>(), Is.True, reply.ToJsonString());
                    Assert.That(reply["id"].GetValue<long>(), Is.GreaterThan(0));
                }

                JsonNode claim = await service.Claim(agent);

                Assert.That(Guid.TryParse(claim["claimId"].GetValue<string>(), out _), Is.True);
                JsonArray messages = claim["messages"].AsArray();
                Assert.That(messages.Select(m => m["message"].GetValue<string>()), Is.EqualTo(new[] { "message 0", "message 1", "message 2" }), "in the order stored");
                Assert.That(Service.Ids(claim), Is.Ordered.Ascending);
                for (int i = 0; i < 3; i++)
                {
                    foreach (string field in new[] { "fromAgentId", "fromAgentName", "toAgentId", "message", "imSessionId", "regionId", "binaryBucket" })
                        Assert.That(messages[i][field].GetValue<string>(), Is.EqualTo(sent[i][field].GetValue<string>()), field);
                    foreach (string field in new[] { "dialog", "offline", "parentEstateId", "timestamp" })
                        Assert.That(messages[i][field].GetValue<long>(), Is.EqualTo((long)sent[i][field].GetValue<int>()), field);
                    Assert.That(messages[i]["fromGroup"].GetValue<bool>(), Is.False);
                    Assert.That(messages[i]["position"]["x"].GetValue<double>(), Is.EqualTo(128.5));
                    Assert.That(messages[i]["position"]["y"].GetValue<double>(), Is.EqualTo(64.25));
                    Assert.That(messages[i]["position"]["z"].GetValue<double>(), Is.EqualTo(23.0));
                }
            }
        }

        [Test]
        public async Task AClaimDoesNotDeleteAndWhileTheLeaseHoldsAnotherClaimGetsNothing()
        {
            using (Service service = new Service(null))
            {
                string agent = CreateAccount();
                await service.Store(Message(agent));
                await service.Store(Message(agent));

                JsonNode first = await service.Claim(agent);

                Assert.That(Service.Ids(first), Has.Length.EqualTo(2));
                Assert.That(Rows(agent), Is.EqualTo(2), "a claim does not delete");
                Assert.That(Number("SELECT COUNT(*) FROM offlines WHERE toAgentId = '" + agent + "' AND claimId = '" + first["claimId"].GetValue<string>() + "' AND claimUntil > UNIX_TIMESTAMP()"), Is.EqualTo(2));
                Assert.That(Service.Ids(await service.Claim(agent)), Is.Empty, "the rows are leased to the first claim");
            }
        }

        [Test]
        public async Task AckDeletesExactlyTheDeliveredIdsOfThatClaim()
        {
            using (Service service = new Service(null))
            {
                string agent = CreateAccount();
                string other = CreateAccount();
                for (int i = 0; i < 3; i++)
                    await service.Store(Message(agent, "m" + i));
                await service.Store(Message(other, "not yours"));
                JsonNode claim = await service.Claim(agent);
                long[] ids = Service.Ids(claim);
                string claimId = claim["claimId"].GetValue<string>();

                // an acknowledgement for ids it was not given, with a claim id that is not its own, with another agent's id: nothing of these deletes
                JsonNode wrongClaim = await service.Ack(agent, Guid.NewGuid().ToString(), new[] { ids[0] });
                JsonNode wrongAgent = await service.Ack(other, claimId, new[] { ids[0] });
                Assert.That(wrongClaim["deleted"].GetValue<int>(), Is.EqualTo(0));
                Assert.That(wrongAgent["deleted"].GetValue<int>(), Is.EqualTo(0));
                Assert.That(Rows(agent), Is.EqualTo(3));

                JsonNode ack = await service.Ack(agent, claimId, new[] { ids[0], ids[1] });

                Assert.That(ack["deleted"].GetValue<int>(), Is.EqualTo(2));
                Assert.That(ack["released"].GetValue<int>(), Is.EqualTo(0));
                Assert.That(Number("SELECT id FROM offlines WHERE toAgentId = '" + agent + "'"), Is.EqualTo(ids[2]), "the third was not acknowledged");
                Assert.That(Rows(other), Is.EqualTo(1));
            }
        }

        [Test]
        public async Task AStaleAcknowledgementAfterAnotherRegionClaimedTheRowsDeletesNothingAndIsNotAnError()
        {
            using (Service service = new Service(null))
            {
                string agent = CreateAccount();
                await service.Store(Message(agent));
                await service.Store(Message(agent));
                JsonNode first = await service.Claim(agent);
                Sql("UPDATE offlines SET claimUntil = UNIX_TIMESTAMP() - 1 WHERE toAgentId = '" + agent + "'");   // the first region's lease lapses
                JsonNode second = await service.Claim(agent);
                Assert.That(Service.Ids(second), Is.EqualTo(Service.Ids(first)), "a lapsed lease is claimed again");
                Assert.That(second["claimId"].GetValue<string>(), Is.Not.EqualTo(first["claimId"].GetValue<string>()));

                JsonNode late = await service.Ack(agent, first["claimId"].GetValue<string>(), Service.Ids(first));

                Assert.That(late["deleted"].GetValue<int>(), Is.EqualTo(0), "the rows carry the second claim");
                Assert.That(Rows(agent), Is.EqualTo(2));
                Assert.That((await service.Ack(agent, second["claimId"].GetValue<string>(), Service.Ids(second)))["deleted"].GetValue<int>(), Is.EqualTo(2));
            }
        }

        [Test]
        public async Task AStaleFailedAcknowledgementReleasesNothingAndLeavesTheNewClaimsLeaseIntact()
        {
            // The mutation that removes "AND claimId = @claim" from the release passes every other test.
            using (Service service = new Service(null))
            {
                string agent = CreateAccount();
                long id = (await service.Store(Message(agent)))["id"].GetValue<long>();
                JsonNode first = await service.Claim(agent);
                Sql("UPDATE offlines SET claimUntil = UNIX_TIMESTAMP() - 1 WHERE id = " + id);
                JsonNode second = await service.Claim(agent);
                long attemptsBefore = Number("SELECT attempts FROM offlines WHERE id = " + id);

                JsonNode late = await service.Ack(agent, first["claimId"].GetValue<string>(), Array.Empty<long>(), new[] { id });

                Assert.That(late["released"].GetValue<int>(), Is.EqualTo(0), "the row carries the second claim");
                Assert.That(late["deleted"].GetValue<int>(), Is.EqualTo(0));
                Assert.That(Text("SELECT claimId FROM offlines WHERE id = " + id), Is.EqualTo(second["claimId"].GetValue<string>()), "the second claim's lease is intact");
                Assert.That(Number("SELECT attempts FROM offlines WHERE id = " + id), Is.EqualTo(attemptsBefore), "and no attempt was added");
            }
        }

        [Test]
        public async Task EveryClaimCountsAnAttemptSoARowNeverAcknowledgedStopsBeingClaimedAndStaysUntilItExpires()
        {
            // A lapsed lease used to cost no attempt, so a message that kills the region, or a region whose ack always fails, was
            // redelivered at every login for the message's whole life. An attempt is a hand-over: each claim counts one, a failed id adds none of its own.
            using (Service service = new Service(s => s.MaxAttempts = 3))
            {
                string agent = CreateAccount();
                long id = (await service.Store(Message(agent, "never acknowledged")))["id"].GetValue<long>();

                for (int handOver = 1; handOver <= 3; handOver++)
                {
                    JsonNode claim = await service.Claim(agent);
                    Assert.That(Service.Ids(claim), Is.EqualTo(new[] { id }), "hand-over " + handOver);
                    Assert.That(Number("SELECT attempts FROM offlines WHERE id = " + id), Is.EqualTo(handOver));
                    Sql("UPDATE offlines SET claimUntil = UNIX_TIMESTAMP() - 1 WHERE id = " + id);   // the lease lapses: the region died or its ack never came
                }

                Assert.That(Service.Ids(await service.Claim(agent)), Is.Empty, "three hand-overs and no acknowledgement: no fourth");
                Assert.That(Rows(agent), Is.EqualTo(1), "the row stays until it expires");
            }
        }

        [Test]
        public async Task ARowThatReachesMaxAttemptsIsLoggedOnceByIdAndCountedAsExhaustedInTheStats()
        {
            using (LogCapture log = new LogCapture())
            using (Service service = new Service(s => s.MaxAttempts = 2))
            {
                string agent = CreateAccount();
                long id = (await service.Store(Message(agent, "the private words of a resident")))["id"].GetValue<long>();
                long before = JsonNode.Parse((await service.Send(HttpMethod.Get, "/offline/v1/stats", null)).Body)["exhausted"].GetValue<long>();

                for (int i = 0; i < 4; i++)
                {
                    await service.Claim(agent);
                    Sql("UPDATE offlines SET claimUntil = UNIX_TIMESTAMP() - 1 WHERE id = " + id);
                }

                string text = log.Text();
                Assert.That(System.Text.RegularExpressions.Regex.Matches(text, "id " + id + " ").Count(m => true), Is.EqualTo(1), "once per row, not once per claim\n" + text);
                Assert.That(text, Does.Contain("max_attempts").And.Not.Contain("private words"));
                JsonNode stats = JsonNode.Parse((await service.Send(HttpMethod.Get, "/offline/v1/stats", null)).Body);
                Assert.That(stats["exhausted"].GetValue<long>(), Is.EqualTo(before + 1), "a row at max_attempts that no region holds is an operator's signal");
                Assert.That(stats["exhausted"].GetValue<long>(), Is.EqualTo(Number("SELECT COUNT(*) FROM offlines WHERE attempts >= 2 AND (claimId IS NULL OR claimUntil <= UNIX_TIMESTAMP()) AND COALESCE(expiresAt, messageTimestamp + 90 * 86400) > UNIX_TIMESTAMP()")));
            }
        }

        [Test]
        public async Task ClaimNeverHandsOutALureOrTypingEvenFromARowTheToolkitWroteAndLeavesTheRowAlone()
        {
            using (Service service = new Service(null))
            {
                string agent = CreateAccount();
                string insert = "INSERT INTO offlines (fromAgentId, fromAgentName, toAgentId, dialogVal, fromGroupVal, offlineMessage, messageId, xPos, yPos, zPos, binaryBucket, parentEstateId, regionId, messageTimestamp, offlineVal) VALUES ";
                foreach (InstantMessageDialog dialog in new[] { InstantMessageDialog.RequestTeleport, InstantMessageDialog.RequestLure, InstantMessageDialog.GodLikeRequestTeleport, InstantMessageDialog.StartTyping, InstantMessageDialog.StopTyping })
                {
                    string id = Guid.NewGuid().ToString();
                    Sql(insert + "('" + id + "', 'Lurer', '" + agent + "', " + (int)dialog + ", 'false', 'come and see', '" + id + "', '1', '2', '3', 'AAAA', 1, '" + id + "', UNIX_TIMESTAMP(), 0)");
                }
                await service.Store(Message(agent, "a real message"));

                JsonNode claim = await service.Claim(agent);

                Assert.That(claim["messages"].AsArray().Select(m => m["message"].GetValue<string>()), Is.EqualTo(new[] { "a real message" }));
                Assert.That(Rows(agent), Is.EqualTo(6), "the old rows wait for their expiry; nothing deletes them");
            }
        }


        [Test]
        public async Task ClaimIsAnAllowListSoADialogOffTheListIsNeverHandedOutWhoeverWroteTheRowAndTheRowStays()
        {
            using (Service service = new Service(null))
            {
                string agent = CreateAccount();
                foreach (InstantMessageDialog dialog in new[] { InstantMessageDialog.GroupInvitationAccept, InstantMessageDialog.SessionSend, InstantMessageDialog.GroupVote,
                    InstantMessageDialog.BusyAutoResponse, InstantMessageDialog.SessionGroupStart })
                    ToolkitRow(agent, (int)dialog, "not for a viewer");
                ToolkitRow(agent, 200, "a number that is no dialog");
                await service.Store(Message(agent, "a real message"));

                JsonNode claim = await service.Claim(agent);

                Assert.That(claim["messages"].AsArray().Select(m => m["message"].GetValue<string>()), Is.EqualTo(new[] { "a real message" }));
                Assert.That(Rows(agent), Is.EqualTo(7), "the rows wait for their expiry; nothing hands them out and nothing deletes them");
            }
        }

        [Test]
        public async Task ALegacyRowsNameIsCleanedLikeAStoredOneWithoutBidirectionalControls()
        {
            using (Service service = new Service(null))
            {
                string agent = CreateAccount();
                ToolkitRow(agent, 0, "hello", name: "\u202EAnn\u200F" + new string('x', 59));   // 64 characters, the width of the column: the controls are what is removed

                string name = (await service.Claim(agent))["messages"][0]["fromAgentName"].GetValue<string>();

                Assert.That(name.IndexOf('\u202E') < 0 && name.IndexOf('\u200F') < 0, Is.True, "no bidirectional control (compared by character: a culture-aware Contain ignores them)");
                Assert.That(name, Is.EqualTo("Ann" + new string('x', 59)));
            }
        }

        [Test]
        public async Task AMessageStoredBeforeTheNonCharacterRuleIsClaimedWithoutThemSoItCannotBreakAnAnswerForTheOthers()
        {
            // A row with U+FFFF in its text or its sender's name (written by the toolkit, or by the service before it removed them) would make the XML of ReadOfflineMsgs invalid for a whole login.
            using (Service service = new Service(null))
            {
                string agent = CreateAccount();
                ToolkitRow(agent, 0, "a￿b￾c﷐d", name: "Fr￿ed");

                JsonNode message = (await service.Claim(agent))["messages"][0];

                Assert.That(message["message"].GetValue<string>(), Is.EqualTo("abcd"));
                Assert.That(message["fromAgentName"].GetValue<string>(), Is.EqualTo("Fred"));
            }
        }

        [Test]
        public async Task AMailboxOfUnreadableRowsAtTheLowestIdsNeverStrandsTheReadableOnesBehindThem()
        {
            // 130 rows with a sender id that is not a UUID come first (the toolkit wrote them): more than one batch of 100. One claim must reach the good rows, and
            // the bad ones are spent at once (their attempts set to max_attempts), so the next claim is not spent on them again.
            using (LogCapture log = new LogCapture())
            using (Service service = new Service(s => s.MaxAttempts = 3))
            {
                string agent = CreateAccount();
                for (int i = 0; i < 130; i++)
                    Sql(ToolkitInsert + "('not-a-guid', 'Bad', '" + agent + "', 0, 'false', 'secret text of a bad row', '" + Guid.NewGuid() + "', '1', '2', '3', 'AAAA', 1, '" + Guid.NewGuid() + "', UNIX_TIMESTAMP(), 0)");
                await service.Store(Message(agent, "good one"));
                await service.Store(Message(agent, "good two", from: Guid.NewGuid().ToString()));

                JsonNode claim = await service.Claim(agent);

                Assert.That(claim["messages"].AsArray().Select(m => m["message"].GetValue<string>()), Is.EqualTo(new[] { "good one", "good two" }));
                Assert.That(Number("SELECT MIN(attempts) FROM offlines WHERE toAgentId = '" + agent + "' AND fromAgentId = 'not-a-guid'"), Is.EqualTo(3), "spent at once: nothing will make them readable");
                Assert.That(Number("SELECT COUNT(*) FROM offlines WHERE toAgentId = '" + agent + "' AND claimId IS NOT NULL AND fromAgentId = 'not-a-guid'"), Is.EqualTo(0), "released");
                Assert.That(log.Text(), Does.Not.Contain("secret text"));
                await service.Ack(agent, claim["claimId"].GetValue<string>(), Service.Ids(claim));
                Assert.That(Service.Ids(await service.Claim(agent)), Is.Empty);
                Assert.That(Rows(agent), Is.EqualTo(130), "the unreadable rows stay until they expire");
            }
        }

        [Test]
        public async Task AMailboxOfOnlyUnreadableRowsGivesAnEmptyClaimNotAnErrorAndNoRowIsLeasedOnAfterwards()
        {
            using (Service service = new Service(null))
            {
                string agent = CreateAccount();
                for (int i = 0; i < 120; i++)
                    Sql(ToolkitInsert + "('not-a-guid', 'Bad', '" + agent + "', 0, 'false', 'x', '" + Guid.NewGuid() + "', '1', '2', '3', 'AAAA', 1, '" + Guid.NewGuid() + "', UNIX_TIMESTAMP(), 0)");

                JsonNode claim = await service.Claim(agent);

                Assert.That(Service.Ids(claim), Is.Empty);
                Assert.That(Number("SELECT COUNT(*) FROM offlines WHERE toAgentId = '" + agent + "' AND claimId IS NOT NULL"), Is.EqualTo(0));
            }
        }

        [Test]
        public async Task AFailedInsertNeverDropsAMessageToMakeRoomForNothing()
        {
            string agent = CreateAccount();
            string trigger = "offline_refuses_" + Guid.NewGuid().ToString("N").Substring(0, 12);
            using (Service service = new Service(s => s.MaxPerAgent = 2))
            {
                await service.Store(Message(agent, "plain one"));
                await service.Store(Message(agent, "plain two"));
                Sql("CREATE TRIGGER " + trigger + " BEFORE INSERT ON offlines FOR EACH ROW BEGIN IF NEW.toAgentId = '" + agent + "' AND NEW.dialogVal = " + (int)InstantMessageDialog.GroupNotice + " THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'refused'; END IF; END");
                try
                {
                    var reply = await service.Post("/offline/v1/store", Message(agent, "Subject|Body", dialog: (int)InstantMessageDialog.GroupNotice, fromGroup: true));

                    Assert.That(reply.Status, Is.EqualTo(503));
                    Assert.That(Number("SELECT COUNT(*) FROM offlines WHERE toAgentId = '" + agent + "' AND dialogVal = 0"), Is.EqualTo(2), "the plain messages are still there: the removal rolled back with the insert");
                }
                finally
                {
                    Sql("DROP TRIGGER IF EXISTS " + trigger);
                }
            }
        }

        [Test]
        public async Task ASystemMessageAtTheCapDisplacesPlainMessagesFirstThenObjectMessagesAndNeverAnotherSystemMessage()
        {
            using (Service service = new Service(s => s.MaxPerAgent = 6))   // the system class may hold 3
            {
                string agent = CreateAccount();
                long obj1 = (await service.Store(Message(agent, "object one", dialog: (int)InstantMessageDialog.MessageFromObject)))["id"].GetValue<long>();
                long plain = (await service.Store(Message(agent, "plain")))["id"].GetValue<long>();
                long obj2 = (await service.Store(Message(agent, "object two", dialog: (int)InstantMessageDialog.MessageFromObject, from: Guid.NewGuid().ToString())))["id"].GetValue<long>();
                long obj3 = (await service.Store(Message(agent, "object three", dialog: (int)InstantMessageDialog.MessageFromObject, from: Guid.NewGuid().ToString())))["id"].GetValue<long>();
                await service.Store(Message(agent, "friend 0", dialog: (int)InstantMessageDialog.FriendshipOffered));
                await service.Store(Message(agent, "friend 1", dialog: (int)InstantMessageDialog.FriendshipOffered, from: Guid.NewGuid().ToString()));   // the box is full

                JsonNode first = await service.Store(Message(agent, "friend", dialog: (int)InstantMessageDialog.InventoryOffered));
                Assert.That(first["stored"].GetValue<bool>(), Is.True, first.ToJsonString());
                Assert.That(Number("SELECT COUNT(*) FROM offlines WHERE id = " + plain), Is.EqualTo(0), "the plain message went first, though it is not the oldest");
                Assert.That(Number("SELECT COUNT(*) FROM offlines WHERE id IN (" + obj1 + "," + obj2 + "," + obj3 + ")"), Is.EqualTo(3));

                // three system messages: the class is at its share, so a fourth is refused whatever is in the box
                JsonNode refused = await service.Store(Message(agent, "invitation", dialog: (int)InstantMessageDialog.GroupInvitation, fromGroup: true));
                Assert.That(refused["reason"].GetValue<string>(), Is.EqualTo("mailbox_full"));
                Assert.That(Number("SELECT COUNT(*) FROM offlines WHERE id IN (" + obj1 + "," + obj2 + "," + obj3 + ")"), Is.EqualTo(3), "a refused message removed nothing");
            }
        }

        [Test]
        public async Task AMessageFromAnObjectIsRefusedAtTheCapAndItNeverMakesRoom()
        {
            using (Service service = new Service(s => s.MaxPerAgent = 2))
            {
                string agent = CreateAccount();
                await service.Store(Message(agent, "plain one"));
                await service.Store(Message(agent, "plain two", from: Guid.NewGuid().ToString()));

                JsonNode refused = await service.Store(Message(agent, "a thing", dialog: (int)InstantMessageDialog.MessageFromObject, from: Guid.NewGuid().ToString()));

                Assert.That(refused["reason"].GetValue<string>(), Is.EqualTo("mailbox_full"));
                Assert.That(Number("SELECT COUNT(*) FROM offlines WHERE toAgentId = '" + agent + "' AND dialogVal = 0"), Is.EqualTo(2));
            }
        }

        [Test]
        public async Task APlainMessageAtTheCapTakesAPlainMessagesPlaceTheSameSendersOldestFirstAndOnlyThenAnObjectMessagesNeverASystemMessage()
        {
            using (Service service = new Service(s => s.MaxPerAgent = 4))
            {
                string agent = CreateAccount();
                string a = Guid.NewGuid().ToString(), b = Guid.NewGuid().ToString(), c = Guid.NewGuid().ToString();
                long b1 = (await service.Store(Message(agent, "b1", from: b)))["id"].GetValue<long>();
                long a1 = (await service.Store(Message(agent, "a1", from: a)))["id"].GetValue<long>();
                long c1 = (await service.Store(Message(agent, "c1", from: c)))["id"].GetValue<long>();
                long friend = (await service.Store(Message(agent, "friend", dialog: (int)InstantMessageDialog.FriendshipOffered)))["id"].GetValue<long>();

                JsonNode a2 = await service.Store(Message(agent, "a2", from: a));
                Assert.That(a2["stored"].GetValue<bool>(), Is.True, a2.ToJsonString());
                Assert.That(Number("SELECT COUNT(*) FROM offlines WHERE id = " + a1), Is.EqualTo(0), "the same sender's older message gave way, not b1, which is the oldest");
                Assert.That(Number("SELECT COUNT(*) FROM offlines WHERE id IN (" + b1 + "," + c1 + ")"), Is.EqualTo(2));

                JsonNode d1 = await service.Store(Message(agent, "d1", from: Guid.NewGuid().ToString()));
                Assert.That(d1["stored"].GetValue<bool>(), Is.True, "a stranger's plain message takes the oldest plain one's place");
                Assert.That(Number("SELECT COUNT(*) FROM offlines WHERE id = " + b1), Is.EqualTo(0));

                await service.Store(Message(agent, "d2", from: Guid.NewGuid().ToString()));
                await service.Store(Message(agent, "d3", from: Guid.NewGuid().ToString()));
                Assert.That(Number("SELECT COUNT(*) FROM offlines WHERE id = " + friend), Is.EqualTo(1), "a flood of plain messages never removes a system message");
                Assert.That(Rows(agent), Is.EqualTo(4));

                // with no plain message left an object message gives way
                string objects = CreateAccount();
                long o1 = (await service.Store(Message(objects, "o1", dialog: (int)InstantMessageDialog.MessageFromObject)))["id"].GetValue<long>();
                await service.Store(Message(objects, "o2", dialog: (int)InstantMessageDialog.MessageFromObject, from: Guid.NewGuid().ToString()));
                await service.Store(Message(objects, "o3", dialog: (int)InstantMessageDialog.MessageFromObject, from: Guid.NewGuid().ToString()));
                await service.Store(Message(objects, "o4", dialog: (int)InstantMessageDialog.MessageFromObject, from: Guid.NewGuid().ToString()));
                JsonNode plain = await service.Store(Message(objects, "finally a person"));
                Assert.That(plain["stored"].GetValue<bool>(), Is.True, plain.ToJsonString());
                Assert.That(Number("SELECT COUNT(*) FROM offlines WHERE id = " + o1), Is.EqualTo(0), "the oldest object message went");
            }
        }

        [Test]
        public async Task AFloodOfFriendOffersFromThrowawaySendersNeitherEmptiesAFullBoxOfRealMailNorFillsTheBox()
        {
            using (Service service = new Service(s => { s.MaxPerAgent = 10; s.MaxPerSenderPerHour = 1000; }))   // the system class may hold 5
            {
                string agent = CreateAccount();
                List<long> real = new List<long>();
                for (int i = 0; i < 10; i++)
                    real.Add((await service.Store(Message(agent, "real " + i, from: Guid.NewGuid().ToString())))["id"].GetValue<long>());

                int stored = 0, refused = 0;
                for (int i = 0; i < 25; i++)
                {
                    JsonNode reply = await service.Store(Message(agent, "be my friend", dialog: (int)InstantMessageDialog.FriendshipOffered, from: Guid.NewGuid().ToString()));
                    if (reply["stored"].GetValue<bool>())
                        stored++;
                    else
                    {
                        refused++;
                        Assert.That(reply["reason"].GetValue<string>(), Is.EqualTo("mailbox_full"));
                    }
                }

                Assert.That(stored, Is.EqualTo(5), "half the box and no more");
                Assert.That(refused, Is.EqualTo(20));
                Assert.That(Number("SELECT COUNT(*) FROM offlines WHERE id IN (" + string.Join(",", real) + ")"), Is.EqualTo(5), "at most half of the real mail was displaced, and the oldest went first");
                Assert.That(Number("SELECT COUNT(*) FROM offlines WHERE id IN (" + string.Join(",", real.Skip(5)) + ")"), Is.EqualTo(5));
                Assert.That(Rows(agent), Is.EqualTo(10));
            }
        }

        [Test]
        public async Task AFloodOfPlainMessagesFromThrowawaySendersNeverRemovesASystemMessage()
        {
            using (Service service = new Service(s => { s.MaxPerAgent = 6; s.MaxPerSenderPerHour = 1000; }))
            {
                string agent = CreateAccount();
                List<long> system = new List<long>();
                for (int i = 0; i < 3; i++)
                    system.Add((await service.Store(Message(agent, "offer " + i, dialog: (int)InstantMessageDialog.InventoryOffered, from: Guid.NewGuid().ToString())))["id"].GetValue<long>());

                for (int i = 0; i < 30; i++)
                    Assert.That((await service.Store(Message(agent, "spam " + i, from: Guid.NewGuid().ToString())))["stored"].GetValue<bool>(), Is.True, "a plain message rolls the plain ones over");

                Assert.That(Number("SELECT COUNT(*) FROM offlines WHERE id IN (" + string.Join(",", system) + ")"), Is.EqualTo(3));
                Assert.That(Rows(agent), Is.EqualTo(6));
            }
        }

        [Test]
        public async Task AFailedIdIsReleasedAtOnceAndCountsOneAttemptAndMaxAttemptsStopsFurtherClaims()
        {
            using (Service service = new Service(s => s.MaxAttempts = 2))
            {
                string agent = CreateAccount();
                JsonNode stored = await service.Store(Message(agent, "stubborn"));
                long id = stored["id"].GetValue<long>();

                JsonNode first = await service.Claim(agent);
                JsonNode ack = await service.Ack(agent, first["claimId"].GetValue<string>(), Array.Empty<long>(), new[] { id });
                Assert.That(ack["released"].GetValue<int>(), Is.EqualTo(1));
                Assert.That(ack["deleted"].GetValue<int>(), Is.EqualTo(0));
                Assert.That(Number("SELECT attempts FROM offlines WHERE id = " + id), Is.EqualTo(1));
                Assert.That(Text("SELECT claimId FROM offlines WHERE id = " + id), Is.Null, "released at once: no waiting for the lease");

                JsonNode second = await service.Claim(agent);
                Assert.That(Service.Ids(second), Is.EqualTo(new[] { id }));
                await service.Ack(agent, second["claimId"].GetValue<string>(), Array.Empty<long>(), new[] { id });
                Assert.That(Number("SELECT attempts FROM offlines WHERE id = " + id), Is.EqualTo(2));

                Assert.That(Service.Ids(await service.Claim(agent)), Is.Empty, "two attempts: no more claims");
                Assert.That(Rows(agent), Is.EqualTo(1), "the row stays until it expires");
            }
        }

        [Test]
        public async Task AnAcknowledgementThatNamesAnIdBothWaysDeletesItOnceAndReleasesNothing()
        {
            using (Service service = new Service(null))
            {
                string agent = CreateAccount();
                long id = (await service.Store(Message(agent)))["id"].GetValue<long>();
                JsonNode claim = await service.Claim(agent);

                JsonNode ack = await service.Ack(agent, claim["claimId"].GetValue<string>(), new[] { id }, new[] { id });

                Assert.That(ack["deleted"].GetValue<int>(), Is.EqualTo(1));
                Assert.That(ack["released"].GetValue<int>(), Is.EqualTo(0));
            }
        }

        [Test]
        public async Task AClaimGivesAtMostClaimBatchMessagesAndTheNextClaimTheRest()
        {
            using (Service service = new Service(s => s.ClaimBatch = 2))
            {
                string agent = CreateAccount();
                for (int i = 0; i < 5; i++)
                    await service.Store(Message(agent, "m" + i, from: Guid.NewGuid().ToString()));

                long[] a = Service.Ids(await service.Claim(agent));
                long[] b = Service.Ids(await service.Claim(agent));
                long[] c = Service.Ids(await service.Claim(agent));
                long[] d = Service.Ids(await service.Claim(agent));

                Assert.That(new[] { a.Length, b.Length, c.Length, d.Length }, Is.EqualTo(new[] { 2, 2, 1, 0 }));
                Assert.That(a.Concat(b).Concat(c), Is.Ordered.Ascending.And.Unique);
            }
        }

        [Test]
        public void TheClaimScansTheAgentIndexInIdOrderWithNoFilesortSoTwoCopiesLockRowsInTheSameOrder()
        {
            // H3: InnoDB's secondary index entries end with the primary key, so IDX_toAgentId is already in (toAgentId, id) order.
            Assert.That(OfflineStore.ClaimSql, Does.Contain("UPDATE offlines").And.Contain("ORDER BY id").And.Contain("LIMIT"));
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand explain = new MySqlCommand("EXPLAIN " + OfflineStore.ClaimSql, connection))
                {
                    explain.Parameters.AddWithValue("@agent", Guid.NewGuid().ToString());
                    explain.Parameters.AddWithValue("@claim", Guid.NewGuid().ToString());
                    explain.Parameters.AddWithValue("@lease", 120);
                    explain.Parameters.AddWithValue("@maxAttempts", 3);
                    explain.Parameters.AddWithValue("@systemTtl", 90 * 86400);
                    explain.Parameters.AddWithValue("@limit", 100);
                    using (MySqlDataReader reader = explain.ExecuteReader())
                    {
                        Assert.That(reader.Read(), Is.True);
                        Assert.That(reader["key"].ToString(), Is.EqualTo("IDX_toAgentId"));
                        Assert.That(reader["Extra"] is DBNull ? "" : reader["Extra"].ToString(), Does.Not.Contain("filesort"));
                    }
                }
            }
        }

        // expiry

        [Test]
        public async Task AnExpiredRowIsNeverReturnedWhetherOrNotTheJobHasPurgedIt()
        {
            using (Service service = new Service(null))
            {
                string agent = CreateAccount();
                long gone = (await service.Store(Message(agent, "expired")))["id"].GetValue<long>();
                await service.Store(Message(agent, "live"));
                Sql("UPDATE offlines SET expiresAt = UNIX_TIMESTAMP() - 1 WHERE id = " + gone);

                JsonNode claim = await service.Claim(agent);

                Assert.That(claim["messages"].AsArray().Select(m => m["message"].GetValue<string>()), Is.EqualTo(new[] { "live" }));
                Assert.That(Rows(agent), Is.EqualTo(2), "reads ignore it; the purge removes it");
            }
        }

        [Test]
        public async Task ExpiryIsSetWhenStoredFromTheClassOfTheMessageByTheDatabasesClock()
        {
            using (Service service = new Service(s => { s.TtlDays = 30; s.TtlDaysSystem = 90; s.TtlDaysObject = 7; }))
            {
                string agent = CreateAccount();
                long plain = (await service.Store(Message(agent, dialog: (int)InstantMessageDialog.MessageFromAgent)))["id"].GetValue<long>();
                long obj = (await service.Store(Message(agent, dialog: (int)InstantMessageDialog.MessageFromObject)))["id"].GetValue<long>();
                long friend = (await service.Store(Message(agent, dialog: (int)InstantMessageDialog.FriendshipOffered)))["id"].GetValue<long>();

                foreach ((long id, int days) in new[] { (plain, 30), (obj, 7), (friend, 90) })
                {
                    long remaining = Number("SELECT expiresAt - UNIX_TIMESTAMP() FROM offlines WHERE id = " + id);
                    Assert.That(remaining, Is.InRange(days * 86400L - 30, days * 86400L + 1), "ttl " + days + " days");
                }
            }
        }

        [Test]
        public async Task ARowTheToolkitWroteExpiresAtItsTimestampPlusTheSystemTimeToLiveAndItsLessThanSignsAreRestored()
        {
            using (Service service = new Service(s => s.TtlDaysSystem = 90))
            {
                string agent = CreateAccount();
                string old = Guid.NewGuid().ToString(), recent = Guid.NewGuid().ToString(), servicesOwn = Guid.NewGuid().ToString();
                string insert = "INSERT INTO offlines (fromAgentId, fromAgentName, toAgentId, dialogVal, fromGroupVal, offlineMessage, messageId, xPos, yPos, zPos, binaryBucket, parentEstateId, regionId, messageTimestamp, offlineVal) VALUES ";
                Sql(insert + "('" + old + "', 'Old', '" + agent + "', 0, 'false', 'too old', '" + old + "', '1', '2', '3', 'AAAA', 1, '" + old + "', UNIX_TIMESTAMP() - 91 * 86400, 0)");
                Sql(insert + "('" + recent + "', 'Recent', '" + agent + "', 0, 'false', 'a &lt;b> and &amp; more', '" + recent + "', '1.5', '2', '3', 'AAAA', 1, '" + recent + "', UNIX_TIMESTAMP() - 10 * 86400, 0)");
                await service.Store(Message(agent, "a &lt;literal> that the service stored", from: servicesOwn));

                JsonNode claim = await service.Claim(agent);

                string[] texts = claim["messages"].AsArray().Select(m => m["message"].GetValue<string>()).ToArray();
                Assert.That(texts, Is.EquivalentTo(new[] { "a <b> and &amp; more", "a &lt;literal> that the service stored" }),
                    "the toolkit's '&lt;' is turned back into '<' on its rows only; the 91-day-old row is expired");
                Assert.That(claim["messages"].AsArray().First(m => m["fromAgentId"].GetValue<string>() == recent)["position"]["x"].GetValue<double>(), Is.EqualTo(1.5));
            }
        }

        // limits

        [Test]
        public async Task TheMailboxCapRefusesWithMailboxFullAndCountsClaimedRows()
        {
            using (Service service = new Service(s => s.MaxPerAgent = 3))
            {
                string agent = CreateAccount();
                for (int i = 0; i < 3; i++)
                    Assert.That((await service.Store(Message(agent)))["stored"].GetValue<bool>(), Is.True);
                await service.Claim(agent);

                JsonNode refused = await service.Store(Message(agent));

                Assert.That(refused["stored"].GetValue<bool>(), Is.False);
                Assert.That(refused["reason"].GetValue<string>(), Is.EqualTo("mailbox_full"), "claimed rows count");
                Assert.That(Rows(agent), Is.EqualTo(3));
            }
        }

        [Test]
        public async Task OneSenderMayLeaveOnlyAFewMessagesForOneRecipientAndAnotherSenderIsNotAffected()
        {
            using (Service service = new Service(s => s.MaxPerSenderPerAgent = 2))
            {
                string agent = CreateAccount();
                string sender = Guid.NewGuid().ToString();
                await service.Store(Message(agent, from: sender));
                await service.Store(Message(agent, from: sender));

                JsonNode third = await service.Store(Message(agent, from: sender));
                JsonNode other = await service.Store(Message(agent, from: Guid.NewGuid().ToString()));

                Assert.That(third["stored"].GetValue<bool>(), Is.False);
                Assert.That(third["reason"].GetValue<string>(), Is.EqualTo("rate_limited"));
                Assert.That(other["stored"].GetValue<bool>(), Is.True);
            }
        }

        /// <summary>What a region says itself, "your object was returned", has the empty id for a sender in every region of the grid: the hour of one sender does not hold it, and the share of one mailbox does.</summary>
        [Test]
        public async Task TheRegionsOwnMessagesShareNoHourlyRateAndKeepToOneSendersShareOfAMailbox()
        {
            using (Service service = new Service(s => { s.MaxPerSenderPerHour = 2; s.MaxPerSenderPerAgent = 3; }))
            {
                string grid = Guid.Empty.ToString();
                for (int i = 0; i < 6; i++)
                    Assert.That((await service.Store(Message(CreateAccount(), from: grid, dialog: (int)InstantMessageDialog.MessageFromObject)))["stored"].GetValue<bool>(), Is.True, "owner " + i);

                string agent = CreateAccount();
                for (int i = 0; i < 3; i++)
                    Assert.That((await service.Store(Message(agent, from: grid, dialog: (int)InstantMessageDialog.MessageFromObject)))["stored"].GetValue<bool>(), Is.True, "return " + i);
                Assert.That((await service.Store(Message(agent, from: grid, dialog: (int)InstantMessageDialog.MessageFromObject)))["reason"].GetValue<string>(), Is.EqualTo("rate_limited"));
                Assert.That(Rows(agent), Is.EqualTo(3));
            }
        }

        [Test]
        public async Task TheHourlyRateOfASenderCountsEveryAttemptAndSurvivesDelivery()
        {
            using (Service service = new Service(s => { s.MaxPerSenderPerHour = 3; s.MaxPerAgent = 1; s.MaxPerSenderPerAgent = 50; }))
            {
                string sender = Guid.NewGuid().ToString();
                string a = CreateAccount(), b = CreateAccount(), c = CreateAccount();

                JsonNode one = await service.Store(Message(a, from: sender));
                JsonNode refusedFull = await service.Store(Message(a, from: sender, dialog: (int)InstantMessageDialog.MessageFromObject));     // refused (mailbox_full: an object's message never makes room) and still counted
                JsonNode two = await service.Store(Message(b, from: sender));
                JsonNode limited = await service.Store(Message(c, from: sender));

                Assert.That(one["stored"].GetValue<bool>(), Is.True);
                Assert.That(refusedFull["reason"].GetValue<string>(), Is.EqualTo("mailbox_full"));
                Assert.That(two["stored"].GetValue<bool>(), Is.True);
                Assert.That(limited["stored"].GetValue<bool>(), Is.False);
                Assert.That(limited["reason"].GetValue<string>(), Is.EqualTo("rate_limited"), "the third attempt of the hour");
                Assert.That(Number("SELECT SUM(attempts) FROM offlinesenderrate WHERE fromAgentId = '" + sender + "'"), Is.EqualTo(4));

                // delivered and deleted: the rows are gone, the count is not (a count of rows would have forgotten the sender)
                JsonNode claim = await service.Claim(a);
                await service.Ack(a, claim["claimId"].GetValue<string>(), Service.Ids(claim));
                Assert.That(Rows(a), Is.EqualTo(0));
                Assert.That((await service.Store(Message(a, from: sender)))["reason"].GetValue<string>(), Is.EqualTo("rate_limited"));
            }
        }

        [TestCase(InstantMessageDialog.MessageFromAgent, false, true)]
        [TestCase(InstantMessageDialog.MessageFromObject, false, true)]
        [TestCase(InstantMessageDialog.FriendshipOffered, false, true)]
        [TestCase(InstantMessageDialog.FriendshipAccepted, false, true)]
        [TestCase(InstantMessageDialog.FriendshipDeclined, false, true)]
        [TestCase(InstantMessageDialog.InventoryOffered, false, true)]
        [TestCase(InstantMessageDialog.InventoryAccepted, false, true)]
        [TestCase(InstantMessageDialog.InventoryDeclined, false, true)]
        [TestCase(InstantMessageDialog.TaskInventoryOffered, false, true)]
        [TestCase(InstantMessageDialog.GroupInvitation, true, true)]
        [TestCase(InstantMessageDialog.GroupNotice, true, true)]
        [TestCase(InstantMessageDialog.StartTyping, false, false)]
        [TestCase(InstantMessageDialog.StopTyping, false, false)]
        [TestCase(InstantMessageDialog.RequestTeleport, false, false)]
        [TestCase(InstantMessageDialog.RequestLure, false, false)]
        [TestCase(InstantMessageDialog.MessageFromAgent, true, false)]   // group chat
        public async Task OnlyTheDialogsOnTheListAreStored(InstantMessageDialog dialog, bool fromGroup, bool stored)
        {
            using (Service service = new Service(null))
            {
                string agent = CreateAccount();

                JsonNode reply = await service.Store(Message(agent, dialog: (int)dialog, fromGroup: fromGroup));

                Assert.That(reply["stored"].GetValue<bool>(), Is.EqualTo(stored), reply.ToJsonString());
                if (!stored)
                    Assert.That(reply["reason"].GetValue<string>(), Is.EqualTo("not_allowed"));
                Assert.That(Rows(agent), Is.EqualTo(stored ? 1 : 0));
            }
        }

        [Test]
        public async Task SizeLimitsAreInUtf8BytesAndOverTheLimitIsTooLarge()
        {
            using (Service service = new Service(s => { s.MaxMessageBytes = 2048; s.MaxBucketBytes = 100; }))
            {
                string agent = CreateAccount();

                Assert.That((await service.Store(Message(agent, new string('a', 2048))))["stored"].GetValue<bool>(), Is.True, "exactly the limit");
                JsonNode tooLong = await service.Store(Message(agent, new string('a', 2049), from: Guid.NewGuid().ToString()));
                JsonNode emoji = await service.Store(Message(agent, string.Concat(Enumerable.Repeat("\U0001F600", 513)), from: Guid.NewGuid().ToString()));   // 1,026 characters, 2,052 bytes
                JsonNode bucket = await service.Store(Message(agent, bucket: Convert.ToBase64String(new byte[101]), from: Guid.NewGuid().ToString()));
                JsonNode bucketOk = await service.Store(Message(agent, bucket: Convert.ToBase64String(new byte[100]), from: Guid.NewGuid().ToString()));

                Assert.That(new[] { tooLong, emoji, bucket }.Select(r => r["reason"]?.GetValue<string>()), Is.All.EqualTo("too_large"));
                Assert.That(bucketOk["stored"].GetValue<bool>(), Is.True);
            }
        }

        [Test]
        public async Task ARecipientThatIsNotAnAccountIsRefusedAndNoRowIsWritten()
        {
            using (Service service = new Service(null))
            {
                string nobody = Guid.NewGuid().ToString();

                JsonNode reply = await service.Store(Message(nobody));

                Assert.That(reply["stored"].GetValue<bool>(), Is.False);
                Assert.That(reply["reason"].GetValue<string>(), Is.EqualTo("unknown_recipient"));
                Assert.That(Rows(nobody), Is.EqualTo(0));
            }
        }

        [Test]
        public async Task AGroupNoticeAtTheCapMakesRoomByDroppingTheOldestUnclaimedPlainMessageAndOnlyThenRefuses()
        {
            using (Service service = new Service(s => s.MaxPerAgent = 2))
            {
                string agent = CreateAccount();
                long oldest = (await service.Store(Message(agent, "plain one")))["id"].GetValue<long>();
                await service.Store(Message(agent, "plain two"));

                JsonNode notice = await service.Store(Message(agent, "Subject|Body", dialog: (int)InstantMessageDialog.GroupNotice, fromGroup: true));

                Assert.That(notice["stored"].GetValue<bool>(), Is.True, notice.ToJsonString());
                Assert.That(Number("SELECT COUNT(*) FROM offlines WHERE id = " + oldest), Is.EqualTo(0), "the oldest plain message made room");
                Assert.That(Rows(agent), Is.EqualTo(2));

                // a plain message at the cap takes the other plain message's place (it is only the system class that is held to half of the box)
                Assert.That((await service.Store(Message(agent, "plain three", from: Guid.NewGuid().ToString())))["stored"].GetValue<bool>(), Is.True);
                Assert.That(Number("SELECT COUNT(*) FROM offlines WHERE toAgentId = '" + agent + "' AND dialogVal = " + (int)InstantMessageDialog.GroupNotice), Is.EqualTo(1), "the notice is still there");
            }
        }

        [Test]
        public async Task AGroupNoticeDoesNotDropAClaimedMessageOrASystemMessage()
        {
            using (Service service = new Service(s => s.MaxPerAgent = 2))
            {
                string claimed = CreateAccount();
                await service.Store(Message(claimed, "plain one"));
                await service.Store(Message(claimed, "plain two"));
                await service.Claim(claimed);
                JsonNode refusedClaimed = await service.Store(Message(claimed, "N", dialog: (int)InstantMessageDialog.GroupNotice, fromGroup: true));
                Assert.That(refusedClaimed["reason"].GetValue<string>(), Is.EqualTo("mailbox_full"), "a message handed to a region is not taken back");

                string system = CreateAccount();
                ToolkitRow(system, (int)InstantMessageDialog.InventoryOffered, "an offer the page kept");
                ToolkitRow(system, (int)InstantMessageDialog.FriendshipOffered, "a friend offer the page kept");
                JsonNode refusedSystem = await service.Store(Message(system, "N", dialog: (int)InstantMessageDialog.GroupNotice, fromGroup: true));
                Assert.That(refusedSystem["reason"].GetValue<string>(), Is.EqualTo("mailbox_full"), "only a plain message or one from an object gives way");
                Assert.That(Rows(system), Is.EqualTo(2));
            }
        }

        // escaping

        private const string Awkward = "A & B <b> \"q\" 'a' &amp; &lt; \r\n second line\ttab \U0001F600 café 中";

        [Test]
        public async Task EveryCharacterClassRoundTripsAndOnlyTheControlCharacterGoes()
        {
            using (Service service = new Service(null))
            {
                string agent = CreateAccount();
                await service.Store(Message(agent, Awkward + "\u0007", name: "Na\u0007me & <Co> \U0001F600"));

                JsonNode claim = await service.Claim(agent);

                JsonNode message = claim["messages"][0];
                Assert.That(message["message"].GetValue<string>(), Is.EqualTo(Awkward), "the BEL is removed, everything else is as sent: no escaping, no trimming");
                Assert.That(message["fromAgentName"].GetValue<string>(), Is.EqualTo("Name & <Co> \U0001F600"));
            }
        }

        [Test]
        public async Task AnEscapedLoneSurrogateInTheRequestIsReplacedAndTheMessageIsStillStored()
        {
            using (Service service = new Service(null))
            {
                string agent = CreateAccount();
                string body = Message(agent, "XYZ").ToJsonString().Replace("XYZ", "a\\ud800b\\udc00c\\ud83d\\ude00d");

                var reply = await service.Send(HttpMethod.Post, "/offline/v1/store", body);

                Assert.That(reply.Status, Is.EqualTo(200), reply.Body);
                Assert.That((await service.Claim(agent))["messages"][0]["message"].GetValue<string>(), Is.EqualTo("a�b�c\U0001F600d"));
            }
        }

        [Test]
        public async Task OneUnreadableRowNeverFailsTheOthersAndIsSpentAtOnceAndNamedInTheLogByItsId()
        {
            using (LogCapture log = new LogCapture())
            using (Service service = new Service(s => s.MaxAttempts = 3))
            {
                string agent = CreateAccount();
                await service.Store(Message(agent, "good one"));
                string insert = "INSERT INTO offlines (fromAgentId, fromAgentName, toAgentId, dialogVal, fromGroupVal, offlineMessage, messageId, xPos, yPos, zPos, binaryBucket, parentEstateId, regionId, messageTimestamp, offlineVal) VALUES ";
                Sql(insert + "('not-a-guid', 'Bad Sender', '" + agent + "', 0, 'false', 'secret text of a bad row', '" + Guid.NewGuid() + "', '1', '2', '3', 'AAAA', 1, '" + Guid.NewGuid() + "', UNIX_TIMESTAMP(), 0)");
                Sql(insert + "('" + Guid.NewGuid() + "', 'Bad Bucket', '" + agent + "', 0, 'false', 'another secret text', '" + Guid.NewGuid() + "', '1', '2', '3', '***not base64***', 1, '" + Guid.NewGuid() + "', UNIX_TIMESTAMP(), 0)");
                await service.Store(Message(agent, "good two", from: Guid.NewGuid().ToString()));
                long[] bad = new[] { "'not-a-guid'", "'Bad Bucket'" }.Select(n => Number("SELECT id FROM offlines WHERE toAgentId = '" + agent + "' AND (fromAgentId = " + n + " OR fromAgentName = " + n + ")")).ToArray();

                JsonNode claim = await service.Claim(agent);

                Assert.That(claim["messages"].AsArray().Select(m => m["message"].GetValue<string>()), Is.EqualTo(new[] { "good one", "good two" }));
                string text = log.Text();
                foreach (long id in bad)
                    Assert.That(text, Does.Contain("id " + id), "the unreadable row is named by its id");
                Assert.That(text, Does.Not.Contain("secret text").And.Not.Contain("another secret").And.Not.Contain("Bad Sender").And.Not.Contain("not-a-guid"));
                Assert.That(Number("SELECT MIN(attempts) FROM offlines WHERE id IN (" + string.Join(",", bad) + ")"), Is.EqualTo(3), "spent at once: nothing will make a row readable, and it must not take a claim's place again");
                Assert.That(Number("SELECT COUNT(*) FROM offlines WHERE id IN (" + string.Join(",", bad) + ") AND claimId IS NOT NULL"), Is.EqualTo(0), "released");
            }
        }

        // refusals of the request

        [TestCase("{}")]
        [TestCase("not json")]
        [TestCase("[1,2]")]
        [TestCase("{\"agentId\":\"not a guid\"}")]
        [TestCase("{\"agentId\":null}")]
        public async Task AMalformedClaimIsAFixed400(string body)
        {
            using (Service service = new Service(null))
            {
                var reply = await service.Send(HttpMethod.Post, "/offline/v1/claim", body);

                Assert.That(reply.Status, Is.EqualTo(400));
                Assert.That(reply.Body, Is.EqualTo("{\"error\":\"bad_request\"}"));
            }
        }

        [Test]
        public async Task AMalformedStoreIsAFixed400AndNothingIsWritten()
        {
            using (Service service = new Service(null))
            {
                string agent = CreateAccount();
                JsonObject noMessage = Message(agent);
                noMessage.Remove("message");
                JsonObject badGuid = Message(agent);
                badGuid["fromAgentId"] = "not a guid";
                JsonObject badDialog = Message(agent);
                badDialog["dialog"] = 300;
                JsonObject badBucket = Message(agent, bucket: "***not base64***");
                JsonObject badType = Message(agent);
                badType["position"] = "here";

                foreach (JsonObject body in new[] { noMessage, badGuid, badDialog, badBucket, badType })
                {
                    var reply = await service.Post("/offline/v1/store", body);
                    Assert.That(reply.Status, Is.EqualTo(400), body.ToJsonString());
                    Assert.That(reply.Body, Is.EqualTo("{\"error\":\"bad_request\"}"));
                }
                Assert.That((await service.Send(HttpMethod.Post, "/offline/v1/store", "{\"fromAgentId\":")).Status, Is.EqualTo(400));
                Assert.That(Rows(agent), Is.EqualTo(0));
            }
        }

        [Test]
        public async Task AnAcknowledgementThatNamesTooManyIdsOrNoClaimIsA400()
        {
            using (Service service = new Service(s => s.ClaimBatch = 5))
            {
                string agent = CreateAccount();

                var tooMany = await service.Post("/offline/v1/ack", new JsonObject
                {
                    ["agentId"] = agent, ["claimId"] = Guid.NewGuid().ToString(),
                    ["delivered"] = new JsonArray(Enumerable.Range(1, 6).Select(i => (JsonNode)JsonValue.Create(i)).ToArray()), ["failed"] = new JsonArray(),
                });
                var noClaim = await service.Post("/offline/v1/ack", new JsonObject { ["agentId"] = agent, ["delivered"] = new JsonArray(), ["failed"] = new JsonArray() });

                Assert.That(tooMany.Status, Is.EqualTo(400), "a claim hands out at most claim_batch ids: an acknowledgement names no more");
                Assert.That(noClaim.Status, Is.EqualTo(400));
            }
        }

        [Test]
        public async Task ABodyOverTheLimitIs413BeforeAnythingReadsIt()
        {
            using (Service service = new Service(null))
            {
                string agent = CreateAccount();
                var reply = await service.Send(HttpMethod.Post, "/offline/v1/store", Message(agent, new string('a', 200 * 1024)).ToJsonString());

                Assert.That(reply.Status, Is.EqualTo(413));
                Assert.That(Rows(agent), Is.EqualTo(0));
            }
        }

        [Test]
        public async Task TheRoutesTakeOnlyTheirMethodAndTheToken()
        {
            using (Service service = new Service(null))
            {
                Assert.That((await service.Send(HttpMethod.Get, "/offline/v1/claim", null)).Status, Is.EqualTo(405));
                Assert.That((await service.Send(HttpMethod.Get, "/offline/v1/store", null)).Status, Is.EqualTo(405));
                Assert.That((await service.Send(HttpMethod.Post, "/offline/v1/stats", "{}")).Status, Is.EqualTo(405));
                foreach (string path in new[] { "/offline/v1/store", "/offline/v1/claim", "/offline/v1/ack" })
                {
                    var none = await service.Send(HttpMethod.Post, path, "{}", token: null);
                    var wrong = await service.Send(HttpMethod.Post, path, "{}", token: "a-wrong-token-a-wrong-token-1");
                    Assert.That(none.Status, Is.EqualTo(401), path);
                    Assert.That(wrong.Body, Is.EqualTo(none.Body), path);
                }
            }
        }

        // the operator's counts

        [Test]
        public async Task TheStatsCountStoredClaimedAndExpiredRowsForTheOperator()
        {
            using (Service service = new Service(s => s.TtlDaysSystem = 90))
            {
                string agent = CreateAccount();
                long expired = (await service.Store(Message(agent, "x")))["id"].GetValue<long>();
                await service.Store(Message(agent, "y", from: Guid.NewGuid().ToString()));
                await service.Store(Message(agent, "z", from: Guid.NewGuid().ToString()));
                Sql("UPDATE offlines SET expiresAt = UNIX_TIMESTAMP() - 5 WHERE id = " + expired);
                await service.Claim(agent);

                var reply = await service.Send(HttpMethod.Get, "/offline/v1/stats", null);

                Assert.That(reply.Status, Is.EqualTo(200));
                JsonNode stats = JsonNode.Parse(reply.Body);
                Assert.That(stats["stored"].GetValue<long>(), Is.EqualTo(Number("SELECT COUNT(*) FROM offlines")), "stored is every row the service holds, expired ones until they are purged");
                Assert.That(stats["claimed"].GetValue<long>(), Is.EqualTo(Number("SELECT COUNT(*) FROM offlines WHERE claimId IS NOT NULL AND claimUntil > UNIX_TIMESTAMP()")));
                Assert.That(stats["expired"].GetValue<long>(),
                    Is.EqualTo(Number("SELECT COUNT(*) FROM offlines WHERE COALESCE(expiresAt, messageTimestamp + 90 * 86400) <= UNIX_TIMESTAMP()")));
                Assert.That(stats["claimed"].GetValue<long>(), Is.GreaterThanOrEqualTo(2));
                Assert.That(stats["expired"].GetValue<long>(), Is.GreaterThanOrEqualTo(1));
            }
        }

        // the wire format: golden shapes

        [Test]
        public async Task EveryCallsReplyIsTheGoldenShape()
        {
            using (Service service = new Service(s => s.MaxPerAgent = 1))
            {
                string agent = CreateAccount();

                var stored = await service.Post("/offline/v1/store", Message(agent, dialog: (int)InstantMessageDialog.MessageFromAgent));
                var refused = await service.Post("/offline/v1/store", Message(agent, from: Guid.NewGuid().ToString(), dialog: (int)InstantMessageDialog.MessageFromObject));   // an object's message at the cap is refused
                var claim = await service.Post("/offline/v1/claim", new JsonObject { ["agentId"] = agent });
                JsonNode claimed = JsonNode.Parse(claim.Body);
                var ack = await service.Post("/offline/v1/ack", new JsonObject
                {
                    ["agentId"] = agent, ["claimId"] = claimed["claimId"].GetValue<string>(),
                    ["delivered"] = new JsonArray(JsonValue.Create(Service.Ids(claimed)[0])), ["failed"] = new JsonArray(),
                });
                var stats = await service.Send(HttpMethod.Get, "/offline/v1/stats", null);
                var bad = await service.Send(HttpMethod.Post, "/offline/v1/claim", "{}");

                GoldenJson.Assert(stored.Body, "store");
                GoldenJson.Assert(refused.Body, "store-refused");
                GoldenJson.Assert(claim.Body, "claim");
                GoldenJson.Assert(ack.Body, "ack");
                GoldenJson.Assert(stats.Body, "stats");
                GoldenJson.Assert(bad.Body, "error");
            }
        }

        // secrets in logs

        [Test]
        public async Task AFailedStoreIsAFixed503AndTheLogNamesTheAgentAndTheTypeButNoSqlNoConnectionStringAndNoText()
        {
            string agent = CreateAccount();
            string trigger = "offline_refuses_" + Guid.NewGuid().ToString("N").Substring(0, 12);
            Sql("CREATE TRIGGER " + trigger + " BEFORE INSERT ON offlines FOR EACH ROW BEGIN IF NEW.toAgentId = '" + agent + "' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'the trigger refuses this insert'; END IF; END");
            try
            {
                using (LogCapture log = new LogCapture())
                using (Service service = new Service(null))
                {
                    var reply = await service.Post("/offline/v1/store", Message(agent, "the private words of a resident"));

                    Assert.That(reply.Status, Is.EqualTo(503));
                    Assert.That(reply.Body, Is.EqualTo("{\"error\":\"store_unavailable\"}"));
                    string text = log.Text();
                    Assert.That(text, Does.Contain(agent).And.Contain("MySqlException"));
                    Assert.That(text, Does.Not.Contain("INSERT").And.Not.Contain("the private words").And.Not.Contain("halcyon-test").And.Not.Contain("Password")
                        .And.Not.Contain(new MySqlConnectionStringBuilder(HalcyonDatabase.CoreConnectionString).Server).And.Not.Contain(Token).And.Not.Contain("trigger refuses"));
                    Assert.That(reply.Body, Does.Not.Contain("INSERT").And.Not.Contain("trigger"));
                }
            }
            finally
            {
                Sql("DROP TRIGGER IF EXISTS " + trigger);
            }
        }

        // the purge

        private static void InsertExpired(string agent, int count)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                new MySqlCommand("SET SESSION cte_max_recursion_depth = 100000", connection).ExecuteNonQuery();
                using (MySqlCommand insert = new MySqlCommand(
                    "INSERT INTO offlines (fromAgentId, fromAgentName, toAgentId, dialogVal, fromGroupVal, offlineMessage, messageId, xPos, yPos, zPos, binaryBucket, parentEstateId, regionId, messageTimestamp, offlineVal, expiresAt) " +
                    "WITH RECURSIVE n AS (SELECT 1 AS i UNION ALL SELECT i + 1 FROM n WHERE i < " + count + ") " +
                    "SELECT UUID(), 'Bulk', '" + agent + "', 0, 'false', 'expired', UUID(), '1', '2', '3', 'AAAA', 1, UUID(), 1700000000, 0, UNIX_TIMESTAMP() - 10 FROM n", connection))
                    insert.ExecuteNonQuery();
            }
        }

        [Test]
        public async Task ThePurgeRemovesExpiredRowsAndOldRateCountersAndLeavesLiveOnes()
        {
            string agent = CreateAccount();
            InsertExpired(agent, 1200);
            using (Service service = new Service(x => x.MaxPerAgent = 100000))
            {
                await service.Store(Message(agent, "live"));
                string oldSender = Guid.NewGuid().ToString(), currentSender = Guid.NewGuid().ToString();
                Sql("INSERT INTO offlinesenderrate (fromAgentId, hourBucket, attempts) VALUES ('" + oldSender + "', UNIX_TIMESTAMP() DIV 3600 - 3, 5), ('" + currentSender + "', UNIX_TIMESTAMP() DIV 3600, 5)");
                Assert.That(Rows(agent), Is.EqualTo(1201));

                int removed = await new OfflineStore(service.Settings).PurgeAsync(CancellationToken.None);

                Assert.That(removed, Is.GreaterThanOrEqualTo(1200));
                Assert.That(Rows(agent), Is.EqualTo(1), "the live row survives");
                Assert.That(Number("SELECT COUNT(*) FROM offlinesenderrate WHERE fromAgentId = '" + oldSender + "'"), Is.EqualTo(0), "a rate counter older than two hours is purged");
                Assert.That(Number("SELECT COUNT(*) FROM offlinesenderrate WHERE fromAgentId = '" + currentSender + "'"), Is.EqualTo(1));
            }
        }

        [Test]
        public async Task ThePurgeAlsoRemovesAToolkitRowPastItsTimestampPlusTheSystemTimeToLive()
        {
            string agent = CreateAccount();
            string old = Guid.NewGuid().ToString(), fresh = Guid.NewGuid().ToString();
            string insert = "INSERT INTO offlines (fromAgentId, fromAgentName, toAgentId, dialogVal, fromGroupVal, offlineMessage, messageId, xPos, yPos, zPos, binaryBucket, parentEstateId, regionId, messageTimestamp, offlineVal) VALUES ";
            Sql(insert + "('" + old + "', 'Old', '" + agent + "', 0, 'false', 'old', '" + old + "', '1', '2', '3', 'AAAA', 1, '" + old + "', UNIX_TIMESTAMP() - 100 * 86400, 0)");
            Sql(insert + "('" + fresh + "', 'Fresh', '" + agent + "', 0, 'false', 'fresh', '" + fresh + "', '1', '2', '3', 'AAAA', 1, '" + fresh + "', UNIX_TIMESTAMP() - 5 * 86400, 0)");

            await new OfflineStore(new OfflineSettings { CoreConnectionString = HalcyonDatabase.CoreConnectionString, TtlDaysSystem = 90 }).PurgeAsync(CancellationToken.None);

            Assert.That(Text("SELECT GROUP_CONCAT(fromAgentName) FROM offlines WHERE toAgentId = '" + agent + "'"), Is.EqualTo("Fresh"));
        }

        [Test]
        public async Task TwoPurgesAtOnceRemoveEverythingWithoutAnErrorAndLeaveALiveRow()
        {
            string agent = CreateAccount();
            InsertExpired(agent, 5000);
            using (Service service = new Service(x => x.MaxPerAgent = 100000))
            {
                await service.Store(Message(agent, "live"));
                OfflineStore a = new OfflineStore(service.Settings), b = new OfflineStore(service.Settings);

                int[] removed = await Task.WhenAll(a.PurgeAsync(CancellationToken.None), b.PurgeAsync(CancellationToken.None));

                Assert.That(removed.Sum(), Is.GreaterThanOrEqualTo(5000), "each row is removed by one of them");
                Assert.That(Rows(agent), Is.EqualTo(1));
            }
        }
    }
}
