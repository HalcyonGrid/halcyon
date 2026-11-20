using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// Friendship offers and their capabilities through a real simulator (handoff brief 20 session B item 3, <c>docs/invitations.md</c>): <c>AcceptFriendship</c> (<c>POST {cap}?from={id}</c>) and
    /// <c>DeclineFriendship</c> (<c>DELETE {cap}?from={id}</c>) as the viewers call them for an offer that reached them offline. A friendship needs an offer on record that was made to the one who answers;
    /// it is answered once, never after it expires, and the UDP messages go through the same check, so a viewer that answers by either way is held to the same rule.
    /// </summary>
    [TestFixture]
    public class FriendshipCapabilityTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(45);

        private sealed class Mailbox
        {
            public readonly ConcurrentQueue<InstantMessage> Ims = new ConcurrentQueue<InstantMessage>();
            public bool Has(InstantMessageDialog dialog, UUID from) { return Ims.Any(i => i.Dialog == dialog && i.FromAgentID == from); }
        }

        private static async Task<ViewerSession> LogIn(ViewerAccount account, Mailbox box)
        {
            ViewerSession session = await ViewerSession.LogIn(World, account, "last", client => client.Self.IM += (s, e) => box.Ims.Enqueue(e.IM));
            session.Client.Appearance.Dispose();
            return session;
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

        private static long Offers(UUID to, UUID from)
        {
            return Number("SELECT COUNT(*) FROM friend_offers WHERE to_agent_id = '" + to + "' AND from_agent_id = '" + from + "'");
        }

        /// <summary>The friend permission bits one account has granted another, or -1 for no row.</summary>
        private static long Rights(UUID owner, UUID friend)
        {
            return Number("SELECT IFNULL((SELECT friendPerms FROM userfriends WHERE ownerID = '" + owner + "' AND friendID = '" + friend + "'), -1)");
        }

        private static long FriendRows(UUID a, UUID b)
        {
            return Number("SELECT COUNT(*) FROM userfriends WHERE (ownerID = '" + a + "' AND friendID = '" + b + "') OR (ownerID = '" + b + "' AND friendID = '" + a + "')");
        }

        private static async Task<ViewerAccount> NewAccount(string who)
        {
            return await World.CreateAccount(who, "Friend" + Guid.NewGuid().ToString("N").Substring(0, 6));
        }

        private static async Task<LlsdResponse> Accept(ViewerSession as_, UUID from)
        {
            Uri cap = await as_.Capability("AcceptFriendship");
            Assert.That(cap, Is.Not.Null, "The region did not offer AcceptFriendship.\n" + World.Logs());
            // As Firestorm's accept_friendship_coro does: the offering account and the invitee's own name in the query, an empty LLSD body.
            return await ViewerSession.PostLlsd(new Uri(cap + "?from=" + from + "&agent_name=\"" + Uri.EscapeDataString(as_.Client.Self.Name) + "\""), new OSDMap());
        }

        private static async Task<LlsdResponse> Decline(ViewerSession as_, UUID from)
        {
            Uri cap = await as_.Capability("DeclineFriendship");
            Assert.That(cap, Is.Not.Null, "The region did not offer DeclineFriendship.\n" + World.Logs());
            return await ViewerSession.SendLlsd(HttpMethod.Delete, new Uri(cap + "?from=" + from));
        }

        private static bool Success(LlsdResponse response)
        {
            Assert.That(response.Status, Is.EqualTo(HttpStatusCode.OK), response.Raw);
            return ((OSDMap)response.Body)["success"].AsBoolean();
        }

        /// <summary>Alice offers Bob her friendship, both logged in, and waits until it is on record and Bob has been shown it.</summary>
        private static async Task Offer(ViewerSession alice, Mailbox bobBox, ViewerSession bob)
        {
            alice.Client.Friends.OfferFriendship(bob.Account.Id, "be my friend");
            await Eventually(() => Offers(bob.Account.Id, alice.Account.Id) == 1, "the offer to be on record");
            await Eventually(() => bobBox.Has(InstantMessageDialog.FriendshipOffered, alice.Account.Id), "Bob to be shown the offer");
        }

        [Test]
        public async Task AnOfferToAnIdThatIsNoAccountIsNotRecordedAndAnOfferToARealAccountStillIs()
        {
            // Review of brief 20 session B finding 6b: a row for each random id is a place to keep ids, and a flood of offers to strangers is not a feature.
            UUID nobody = UUID.Random();
            Mailbox aliceBox = new Mailbox(), bobBox = new Mailbox();
            await using ViewerSession alice = await LogIn(await NewAccount("Alice"), aliceBox);
            await using ViewerSession bob = await LogIn(await NewAccount("Bob"), bobBox);

            alice.Client.Friends.OfferFriendship(nobody, "who are you");
            await Task.Delay(TimeSpan.FromSeconds(3));
            Assert.That(Number("SELECT COUNT(*) FROM friend_offers WHERE to_agent_id = '" + nobody + "'"), Is.EqualTo(0), "nothing is recorded for an id nobody holds");

            await Offer(alice, bobBox, bob);
            Assert.That(Offers(bob.Account.Id, alice.Account.Id), Is.EqualTo(1));
        }

        [Test]
        public async Task BothCapabilitiesAreOffered()
        {
            await using (ViewerSession agent = await LogIn(await NewAccount("Cap"), new Mailbox()))
            {
                System.Collections.Generic.IDictionary<string, Uri> offered = await agent.Capabilities("AcceptFriendship", "DeclineFriendship");
                Assert.That(offered.Keys, Is.SupersetOf(new[] { "AcceptFriendship", "DeclineFriendship" }));
            }
        }

        [Test]
        public async Task AnOfferIsAcceptedByTheCapabilityOnceAndBothSidesHaveTheDefaultRights()
        {
            ViewerAccount alice = await NewAccount("Alice"), bob = await NewAccount("Bob");
            Mailbox aliceBox = new Mailbox(), bobBox = new Mailbox();
            await using (ViewerSession a = await LogIn(alice, aliceBox))
            await using (ViewerSession b = await LogIn(bob, bobBox))
            {
                await Offer(a, bobBox, b);
                Assert.That(FriendRows(alice.Id, bob.Id), Is.EqualTo(0), "an offer is not a friendship");

                Assert.That(Success(await Accept(b, alice.Id)), Is.True);

                Assert.That(Rights(alice.Id, bob.Id), Is.EqualTo((long)FriendRights.CanSeeOnline), "Alice sees Bob's online status and nothing else");
                Assert.That(Rights(bob.Id, alice.Id), Is.EqualTo((long)FriendRights.CanSeeOnline), "and so does Bob see Alice's");
                Assert.That(Offers(bob.Id, alice.Id), Is.EqualTo(0), "the offer is gone");
                await Eventually(() => aliceBox.Has(InstantMessageDialog.FriendshipAccepted, bob.Id), "Alice to be told Bob accepted");

                // Replay: a second accept finds no offer and changes nothing.
                Assert.That(Success(await Accept(b, alice.Id)), Is.False, "answered once");
                Assert.That(FriendRows(alice.Id, bob.Id), Is.EqualTo(2));
            }
        }

        [Test]
        public async Task AnAcceptWithNoOfferMakesNoFriendshipAndAnotherAccountCannotAnswerSomebodyElsesOffer()
        {
            ViewerAccount alice = await NewAccount("Alice"), bob = await NewAccount("Bob"), mallory = await NewAccount("Mallory");
            Mailbox aliceBox = new Mailbox(), bobBox = new Mailbox(), malloryBox = new Mailbox();
            await using (ViewerSession a = await LogIn(alice, aliceBox))
            await using (ViewerSession b = await LogIn(bob, bobBox))
            await using (ViewerSession m = await LogIn(mallory, malloryBox))
            {
                await Offer(a, bobBox, b);

                Assert.That(Success(await Accept(m, alice.Id)), Is.False, "Mallory was not offered anything");
                Assert.That(Success(await Decline(m, alice.Id)), Is.False, "and cannot decline Bob's offer either");
                Assert.That(Success(await Accept(m, bob.Id)), Is.False, "nor accept on behalf of an account that offered her nothing");
                Assert.That(FriendRows(alice.Id, mallory.Id), Is.EqualTo(0));
                Assert.That(FriendRows(bob.Id, mallory.Id), Is.EqualTo(0));
                Assert.That(Offers(bob.Id, alice.Id), Is.EqualTo(1), "Bob's offer is untouched");

                Assert.That(Success(await Accept(b, alice.Id)), Is.True, "and Bob can still accept it");
            }
        }

        [Test]
        public async Task ADeclineByTheCapabilityEndsTheOfferTellsTheOffererAndAnAcceptAfterItFindsNothing()
        {
            ViewerAccount alice = await NewAccount("Alice"), bob = await NewAccount("Bob");
            Mailbox aliceBox = new Mailbox(), bobBox = new Mailbox();
            await using (ViewerSession a = await LogIn(alice, aliceBox))
            await using (ViewerSession b = await LogIn(bob, bobBox))
            {
                await Offer(a, bobBox, b);

                Assert.That(Success(await Decline(b, alice.Id)), Is.True);
                Assert.That(Offers(bob.Id, alice.Id), Is.EqualTo(0));
                await Eventually(() => aliceBox.Has(InstantMessageDialog.FriendshipDeclined, bob.Id), "Alice to be told Bob declined");

                Assert.That(Success(await Accept(b, alice.Id)), Is.False, "no accepting after a decline");
                Assert.That(Success(await Decline(b, alice.Id)), Is.False, "no declining twice");
                Assert.That(FriendRows(alice.Id, bob.Id), Is.EqualTo(0));
            }
        }

        [Test]
        public async Task AnOfferPastItsLifeCannotBeAccepted()
        {
            ViewerAccount alice = await NewAccount("Alice"), bob = await NewAccount("Bob");
            Mailbox bobBox = new Mailbox();
            await using (ViewerSession a = await LogIn(alice, new Mailbox()))
            await using (ViewerSession b = await LogIn(bob, bobBox))
            {
                await Offer(a, bobBox, b);
                Sql("UPDATE friend_offers SET offered_at = UNIX_TIMESTAMP() - 40 * 86400 WHERE to_agent_id = '" + bob.Id + "'");   // OfferTtlDays is 30

                Assert.That(Success(await Accept(b, alice.Id)), Is.False, "expired");
                Assert.That(FriendRows(alice.Id, bob.Id), Is.EqualTo(0));
            }
        }

        [Test]
        public async Task TheUdpMessagesAreHeldToTheSameRule()
        {
            // The UDP AcceptFriendship carried the offering account as its transaction id and nothing checked that an offer had been made: any agent could befriend any account. It now
            // needs the offer, as the capability does, and a viewer that answers by UDP still can.
            ViewerAccount alice = await NewAccount("Alice"), bob = await NewAccount("Bob"), mallory = await NewAccount("Mallory");
            Mailbox bobBox = new Mailbox();
            await using (ViewerSession a = await LogIn(alice, new Mailbox()))
            await using (ViewerSession b = await LogIn(bob, bobBox))
            await using (ViewerSession m = await LogIn(mallory, new Mailbox()))
            {
                m.Client.Friends.AcceptFriendship(alice.Id, alice.Id);   // as the viewer does: the transaction id is the offering account's id
                m.Client.Friends.AcceptFriendship(bob.Id, bob.Id);
                await Task.Delay(TimeSpan.FromSeconds(4));
                Assert.That(FriendRows(alice.Id, mallory.Id) + FriendRows(bob.Id, mallory.Id), Is.EqualTo(0), "no offer, no friendship");

                await Offer(a, bobBox, b);
                b.Client.Friends.AcceptFriendship(alice.Id, alice.Id);
                await Eventually(() => FriendRows(alice.Id, bob.Id) == 2, "the accept of a real offer, by UDP, to make the friendship");
                Assert.That(Offers(bob.Id, alice.Id), Is.EqualTo(0));
            }
        }

        [Test]
        public async Task ADeclineByUdpOfAnOfferThatWasNeverMadeTellsNobody()
        {
            ViewerAccount alice = await NewAccount("Alice"), mallory = await NewAccount("Mallory");
            Mailbox aliceBox = new Mailbox();
            await using (ViewerSession a = await LogIn(alice, aliceBox))
            await using (ViewerSession m = await LogIn(mallory, new Mailbox()))
            {
                m.Client.Friends.DeclineFriendship(alice.Id, alice.Id);
                await Task.Delay(TimeSpan.FromSeconds(4));
                Assert.That(aliceBox.Has(InstantMessageDialog.FriendshipDeclined, mallory.Id), Is.False, "a decline needs an offer: nobody is sent \"declined\" for one that was not made");
            }
        }

        [Test]
        public async Task AnAcceptOfAnOfferFromSomeoneAlreadyAFriendIsANoOpSuccess()
        {
            ViewerAccount alice = await NewAccount("Alice"), bob = await NewAccount("Bob");
            Mailbox bobBox = new Mailbox();
            await using (ViewerSession a = await LogIn(alice, new Mailbox()))
            await using (ViewerSession b = await LogIn(bob, bobBox))
            {
                await Offer(a, bobBox, b);
                Assert.That(Success(await Accept(b, alice.Id)), Is.True);

                a.Client.Friends.OfferFriendship(bob.Id, "again");
                await Eventually(() => Offers(bob.Id, alice.Id) == 1, "the second offer to be on record");
                Assert.That(Success(await Accept(b, alice.Id)), Is.True);
                Assert.That(FriendRows(alice.Id, bob.Id), Is.EqualTo(2), "still one friendship, two rows, nothing duplicated");
                Assert.That(Offers(bob.Id, alice.Id), Is.EqualTo(0));
            }
        }

        [Test]
        public async Task AnOfferToAnOfflineResidentIsOnRecordAndAcceptedAtTheNextLogin()
        {
            ViewerAccount alice = await NewAccount("Alice"), bob = await NewAccount("Bob");
            await using (ViewerSession a = await LogIn(alice, new Mailbox()))
            {
                a.Client.Friends.OfferFriendship(bob.Id, "while you were away");
                await Eventually(() => Offers(bob.Id, alice.Id) == 1, "the offer to be on record for the absent recipient");
            }

            await using (ViewerSession b = await LogIn(bob, new Mailbox()))
            {
                Assert.That(Success(await Accept(b, alice.Id)), Is.True);
                Assert.That(FriendRows(alice.Id, bob.Id), Is.EqualTo(2));
            }
        }

        [Test]
        public async Task AMalformedRequestIsRefusedAndAFloodIsRateLimited()
        {
            await using (ViewerSession b = await LogIn(await NewAccount("Flood"), new Mailbox()))
            {
                Uri cap = await b.Capability("AcceptFriendship");
                LlsdResponse bad = await ViewerSession.PostLlsd(new Uri(cap + "?from=not-an-id"), new OSDMap());
                Assert.That(bad.Status, Is.EqualTo(HttpStatusCode.BadRequest), bad.Raw);
                LlsdResponse none = await ViewerSession.PostLlsd(cap, new OSDMap());
                Assert.That(none.Status, Is.EqualTo(HttpStatusCode.BadRequest), none.Raw);

                HttpStatusCode last = HttpStatusCode.OK;
                for (int i = 0; i < 70 && last != (HttpStatusCode)429; i++)
                    last = (await ViewerSession.PostLlsd(new Uri(cap + "?from=" + UUID.Random()), new OSDMap())).Status;
                Assert.That(last, Is.EqualTo((HttpStatusCode)429), "more than RequestsPerMinute (60) in a minute is refused");
            }
        }
    }
}
