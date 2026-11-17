using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Halcyon.ImBridge;
using Halcyon.ImBridge.Data;
using Halcyon.ImBridge.Grid;
using Halcyon.ImBridge.Messaging;
using Halcyon.ImBridge.Offline;
using Halcyon.ImBridge.Tests;
using Halcyon.ImBridge.Xmpp;
using NUnit.Framework;
using static Halcyon.IntegrationTests.OfflineTestSupport;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The pairing state machine and the sweeps against the real schema and the real <c>mutelist</c> and <c>users</c> rows (brief 41 stage 1 items 6 and 7): every change is one conditional
    /// statement, so two copies racing on one database make one row, one invite and one activation; the pending sweep and the blocked-account sweep; and a phone's message refused by a
    /// real mute row and by an account that becomes blocked within the 60-second bound. The same rules over a fake database are in <c>PairingTests</c> and <c>LinkSweeperTests</c>.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class ImPairingDatabaseTests
    {
        private const string Domain = "example.test";
        private const string Component = "avatars.example.test";

        [OneTimeSetUp]
        public void CleanTable()
        {
            Sql("DELETE FROM im_links");
        }

        private static ImStore Store()
        {
            return new ImStore(HalcyonDatabase.CoreConnectionString);
        }

        private static Guid NewAvatar(string first = "Im", string hash = "h", string salt = "", string email = "a@b.test")
        {
            Guid id = Guid.NewGuid();
            Sql("INSERT INTO users (UUID, username, lastname, passwordHash, passwordSalt, created, lastLogin, email) VALUES ('" + id + "', '" + first + "', '" + id.ToString().Substring(0, 8)
                + "', '" + hash + "', '" + salt + "', 1, 1, '" + email + "')");
            return id;
        }

        private static string NewAccount()
        {
            return "a-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        }

        private static string Row(Guid avatar, string column)
        {
            return Text("SELECT IFNULL(" + column + ", 'null') FROM im_links WHERE avatarId = '" + avatar + "'");
        }

        private static CancellationToken None { get { return CancellationToken.None; } }

        // ---- the table's own state machine ----------------------------------------------------------------------------------------------

        [Test]
        public async Task ANewPendingRowHasTheDatabasesClockAndTheInviteWindowAndASecondOneForTheSameAvatarOrAccountIsRefused()
        {
            Guid avatar = Guid.NewGuid();
            string account = NewAccount();
            long before = Number("SELECT UNIX_TIMESTAMP()");

            PendingResult created = await Store().TryCreatePendingAsync(avatar, account, 600, None);

            Assert.That(created.Outcome, Is.EqualTo(PendingOutcome.Created));
            Assert.That(Row(avatar, "state"), Is.EqualTo("0"));
            Assert.That(Row(avatar, "account"), Is.EqualTo(account));
            Assert.That(long.Parse(Row(avatar, "createdAt")), Is.InRange(before, before + 5));
            Assert.That(long.Parse(Row(avatar, "inviteExpiresAt")), Is.InRange(before + 600, before + 605));
            Assert.That(Row(avatar, "activatedAt"), Is.EqualTo("null"));

            PendingResult again = await Store().TryCreatePendingAsync(avatar, NewAccount(), 600, None);
            Assert.That(again.Outcome, Is.EqualTo(PendingOutcome.AvatarHasLink));
            Assert.That(again.Existing.Account, Is.EqualTo(account), "the row that is there, untouched");
            Assert.That(again.Existing.State, Is.EqualTo(LinkState.Pending));

            PendingResult taken = await Store().TryCreatePendingAsync(Guid.NewGuid(), account.ToUpperInvariant(), 600, None);
            Assert.That(taken.Outcome, Is.EqualTo(PendingOutcome.AccountTaken), "another avatar's account, whatever the case");
            Assert.That(taken.Existing, Is.Null);
        }

        [Test]
        public async Task AnActiveAndARevokedRowAreNeverReplacedButAnExpiredPendingOneIs()
        {
            Guid active = Guid.NewGuid(), revoked = Guid.NewGuid(), expired = Guid.NewGuid(), stillOpen = Guid.NewGuid();
            Sql("INSERT INTO im_links (avatarId, account, state, createdAt, inviteExpiresAt) VALUES ('" + active + "', '" + NewAccount() + "', 1, 1, 0)");
            Sql("INSERT INTO im_links (avatarId, account, state, createdAt, inviteExpiresAt) VALUES ('" + revoked + "', '" + NewAccount() + "', 2, 1, 0)");
            string expiredAccount = NewAccount();
            Sql("INSERT INTO im_links (avatarId, account, state, createdAt, inviteExpiresAt) VALUES ('" + expired + "', '" + expiredAccount + "', 0, 1, UNIX_TIMESTAMP() - 1)");
            Sql("INSERT INTO im_links (avatarId, account, state, createdAt, inviteExpiresAt) VALUES ('" + stillOpen + "', '" + NewAccount() + "', 0, 1, UNIX_TIMESTAMP() + 100)");

            Assert.That((await Store().TryCreatePendingAsync(active, NewAccount(), 600, None)).Existing.State, Is.EqualTo(LinkState.Active));
            Assert.That((await Store().TryCreatePendingAsync(revoked, NewAccount(), 600, None)).Existing.State, Is.EqualTo(LinkState.Revoked));
            Assert.That((await Store().TryCreatePendingAsync(stillOpen, NewAccount(), 600, None)).Outcome, Is.EqualTo(PendingOutcome.AvatarHasLink));

            string replacement = NewAccount();
            Assert.That((await Store().TryCreatePendingAsync(expired, replacement, 600, None)).Outcome, Is.EqualTo(PendingOutcome.Created));
            Assert.That(Row(expired, "account"), Is.EqualTo(replacement));
            Assert.That(Number("SELECT COUNT(*) FROM im_links WHERE account = '" + expiredAccount + "'"), Is.EqualTo(0), "the old name is free");
        }

        [Test]
        public async Task SixteenCreatesAtOnceFromTwoCopiesForOneAvatarMakeOneRow()
        {
            Guid avatar = Guid.NewGuid();
            ImStore copyA = Store(), copyB = Store();

            PendingResult[] results = await Task.WhenAll(Enumerable.Range(0, 16).Select(i => Task.Run(() => (i % 2 == 0 ? copyA : copyB).TryCreatePendingAsync(avatar, NewAccount(), 600, None))));

            Assert.That(results.Count(r => r.Outcome == PendingOutcome.Created), Is.EqualTo(1));
            Assert.That(results.Count(r => r.Outcome == PendingOutcome.AvatarHasLink), Is.EqualTo(15));
            Assert.That(Number("SELECT COUNT(*) FROM im_links WHERE avatarId = '" + avatar + "'"), Is.EqualTo(1));
        }

        [Test]
        public async Task ReplacingThePendingAccountNeedsThePendingRowTheOldNameAndAFreeNewOne()
        {
            Guid avatar = Guid.NewGuid(), other = Guid.NewGuid();
            string first = NewAccount(), second = NewAccount(), taken = NewAccount();
            await Store().TryCreatePendingAsync(avatar, first, 600, None);
            await Store().TryCreatePendingAsync(other, taken, 600, None);

            Assert.That(await Store().ReplacePendingAccountAsync(avatar, "a-wrong000", second, None), Is.False, "not the account that is there");
            Assert.That(await Store().ReplacePendingAccountAsync(avatar, first, taken, None), Is.False, "the new name is another row's: false, not an exception");
            Assert.That(Row(avatar, "account"), Is.EqualTo(first));
            Assert.That(await Store().ReplacePendingAccountAsync(avatar, first, second, None), Is.True);
            Assert.That(Row(avatar, "account"), Is.EqualTo(second));

            Sql("UPDATE im_links SET state = 1 WHERE avatarId = '" + avatar + "'");
            Assert.That(await Store().ReplacePendingAccountAsync(avatar, second, NewAccount(), None), Is.False, "an active row keeps its account");
        }

        [Test]
        public async Task DeletingAPendingRowNeverDeletesAnActiveOrRevokedOne()
        {
            Guid pending = Guid.NewGuid(), active = Guid.NewGuid();
            string pendingAccount = NewAccount(), activeAccount = NewAccount();
            await Store().TryCreatePendingAsync(pending, pendingAccount, 600, None);
            Sql("INSERT INTO im_links (avatarId, account, state, createdAt, inviteExpiresAt) VALUES ('" + active + "', '" + activeAccount + "', 1, 1, 0)");

            Assert.That(await Store().DeletePendingAsync(active, activeAccount, None), Is.False);
            Assert.That(await Store().DeletePendingAsync(pending, "a-wrong000", None), Is.False);
            Assert.That(await Store().DeletePendingAsync(pending, pendingAccount, None), Is.True);
            Assert.That(Number("SELECT COUNT(*) FROM im_links WHERE avatarId IN ('" + pending + "', '" + active + "')"), Is.EqualTo(1));
        }

        [Test]
        public async Task ActivationIsForExactlyTheAccountWithinTheGraceAndHappensOnce()
        {
            Guid avatar = Guid.NewGuid(), late = Guid.NewGuid(), edge = Guid.NewGuid(), revoked = Guid.NewGuid();
            string account = NewAccount(), lateAccount = NewAccount(), edgeAccount = NewAccount(), revokedAccount = NewAccount();
            await Store().TryCreatePendingAsync(avatar, account, 600, None);
            Sql("INSERT INTO im_links (avatarId, account, state, createdAt, inviteExpiresAt) VALUES ('" + late + "', '" + lateAccount + "', 0, 1, UNIX_TIMESTAMP() - 121)");
            Sql("INSERT INTO im_links (avatarId, account, state, createdAt, inviteExpiresAt) VALUES ('" + edge + "', '" + edgeAccount + "', 0, 1, UNIX_TIMESTAMP() - 100)");
            Sql("INSERT INTO im_links (avatarId, account, state, createdAt, inviteExpiresAt) VALUES ('" + revoked + "', '" + revokedAccount + "', 2, 1, 0)");
            long before = Number("SELECT UNIX_TIMESTAMP()");

            Assert.That(await Store().ActivateAsync("a-other000", None), Is.False, "no such account");
            Assert.That(await Store().ActivateAsync(lateAccount, None), Is.False, "more than the grace after the invite ran out");
            Assert.That(await Store().ActivateAsync(revokedAccount, None), Is.False, "a revoked row is never revived");
            Assert.That(await Store().ActivateAsync(edgeAccount, None), Is.True, "inside the grace");
            Assert.That(await Store().ActivateAsync(account, None), Is.True);
            Assert.That(await Store().ActivateAsync(account, None), Is.False, "once");

            Assert.That(Row(avatar, "state"), Is.EqualTo("1"));
            Assert.That(long.Parse(Row(avatar, "activatedAt")), Is.InRange(before, before + 5));
            Assert.That(Row(avatar, "inviteExpiresAt"), Is.EqualTo("0"));
            Assert.That(Row(late, "state"), Is.EqualTo("0"));
            Assert.That(Row(revoked, "state"), Is.EqualTo("2"));
        }

        [Test]
        public async Task EightActivationsAtOnceFromTwoCopiesDoItOnce()
        {
            Guid avatar = Guid.NewGuid();
            string account = NewAccount();
            await Store().TryCreatePendingAsync(avatar, account, 600, None);
            ImStore copyA = Store(), copyB = Store();

            bool[] results = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(() => (i % 2 == 0 ? copyA : copyB).ActivateAsync(account, None))));

            Assert.That(results.Count(r => r), Is.EqualTo(1));
        }

        [Test]
        public async Task UnlinkRemovesAPendingOrActiveRowOfThatAvatarAndAccountAndNeverARevokedOne()
        {
            Guid pending = Guid.NewGuid(), active = Guid.NewGuid(), revoked = Guid.NewGuid();
            string pendingAccount = NewAccount(), activeAccount = NewAccount(), revokedAccount = NewAccount();
            await Store().TryCreatePendingAsync(pending, pendingAccount, 600, None);
            Sql("INSERT INTO im_links (avatarId, account, state, createdAt, inviteExpiresAt) VALUES ('" + active + "', '" + activeAccount + "', 1, 1, 0)");
            Sql("INSERT INTO im_links (avatarId, account, state, createdAt, inviteExpiresAt) VALUES ('" + revoked + "', '" + revokedAccount + "', 2, 1, 0)");

            Assert.That(await Store().UnlinkAsync(active, "a-wrong000", None), Is.False, "the account must be the one the caller read");
            Assert.That(await Store().UnlinkAsync(active, activeAccount, None), Is.True);
            Assert.That(await Store().UnlinkAsync(pending, pendingAccount, None), Is.True);
            Assert.That(await Store().UnlinkAsync(revoked, revokedAccount, None), Is.False);
            Assert.That(await Store().UnlinkAsync(active, activeAccount, None), Is.False, "already gone");
            Assert.That(Number("SELECT COUNT(*) FROM im_links WHERE avatarId IN ('" + pending + "', '" + active + "', '" + revoked + "')"), Is.EqualTo(1));
        }

        [Test]
        public async Task RevokingKeepsTheRowAndItsAccountNameAndIsTrueOnlyForTheCallThatChangedIt()
        {
            Guid active = Guid.NewGuid(), pending = Guid.NewGuid();
            string activeAccount = NewAccount();
            Sql("INSERT INTO im_links (avatarId, account, state, createdAt, inviteExpiresAt) VALUES ('" + active + "', '" + activeAccount + "', 1, 1, 0)");
            await Store().TryCreatePendingAsync(pending, NewAccount(), 600, None);

            Assert.That(await Store().RevokeAsync(active, None), Is.True);
            Assert.That(await Store().RevokeAsync(active, None), Is.False, "already revoked");
            Assert.That(await Store().RevokeAsync(pending, None), Is.True);
            Assert.That(await Store().RevokeAsync(Guid.NewGuid(), None), Is.False);
            Assert.That(Row(active, "state"), Is.EqualTo("2"));
            Assert.That(Row(pending, "state"), Is.EqualTo("2"));
            Assert.That(Row(pending, "inviteExpiresAt"), Is.EqualTo("0"));
            Assert.That((await Store().TryCreatePendingAsync(Guid.NewGuid(), activeAccount, 600, None)).Outcome, Is.EqualTo(PendingOutcome.AccountTaken), "the name is not reused");
        }

        [Test]
        public async Task TheSweepDeletesPendingRowsMoreThanTwoMinutesPastTheirInviteAndOnlyThoseOnceAndFromTwoCopies()
        {
            Sql("DELETE FROM im_links");
            Guid old1 = Guid.NewGuid(), old2 = Guid.NewGuid(), young = Guid.NewGuid(), activeOld = Guid.NewGuid(), revokedOld = Guid.NewGuid();
            Sql("INSERT INTO im_links (avatarId, account, state, createdAt, inviteExpiresAt) VALUES ('" + old1 + "', '" + NewAccount() + "', 0, 1, UNIX_TIMESTAMP() - 121)");
            Sql("INSERT INTO im_links (avatarId, account, state, createdAt, inviteExpiresAt) VALUES ('" + old2 + "', '" + NewAccount() + "', 0, 1, 5)");
            Sql("INSERT INTO im_links (avatarId, account, state, createdAt, inviteExpiresAt) VALUES ('" + young + "', '" + NewAccount() + "', 0, 1, UNIX_TIMESTAMP() - 60)");
            Sql("INSERT INTO im_links (avatarId, account, state, createdAt, inviteExpiresAt) VALUES ('" + activeOld + "', '" + NewAccount() + "', 1, 1, 5)");
            Sql("INSERT INTO im_links (avatarId, account, state, createdAt, inviteExpiresAt) VALUES ('" + revokedOld + "', '" + NewAccount() + "', 2, 1, 5)");

            int[] deleted = await Task.WhenAll(Store().SweepExpiredPendingAsync(None), Store().SweepExpiredPendingAsync(None));

            Assert.That(deleted.Sum(), Is.EqualTo(2), "each expired row is deleted by exactly one of the copies");
            Assert.That(Number("SELECT COUNT(*) FROM im_links"), Is.EqualTo(3));
            Assert.That(await Store().SweepExpiredPendingAsync(None), Is.EqualTo(0), "idempotent");
        }

        [Test]
        public async Task TheListIsInAvatarIdOrderAPageAtATimeWithOneExtraRowAndAStateFilter()
        {
            Sql("DELETE FROM im_links");
            Guid[] ids = Enumerable.Range(1, 5).Select(i => Guid.Parse("00000000-0000-0000-0000-00000000000" + i)).ToArray();
            for (int i = 0; i < ids.Length; i++)
                Sql("INSERT INTO im_links (avatarId, account, state, createdAt, inviteExpiresAt) VALUES ('" + ids[i] + "', '" + NewAccount() + "', " + (i == 4 ? 2 : 1) + ", 1, 0)");

            IReadOnlyList<ImLink> page = await Store().ListLinksAsync(null, 1, 2, None);
            Assert.That(page.Select(l => l.AvatarId), Is.EqualTo(ids.Skip(1).Take(2)));
            Assert.That((await Store().ListLinksAsync(null, 0, 10, None)).Select(l => l.AvatarId), Is.EqualTo(ids));
            Assert.That((await Store().ListLinksAsync(LinkState.Revoked, 0, 10, None)).Select(l => l.AvatarId), Is.EqualTo(new[] { ids[4] }));

            Assert.That(await Store().ListActiveAvatarsAsync(Guid.Empty, 2, None), Is.EqualTo(ids.Take(2)));
            Assert.That(await Store().ListActiveAvatarsAsync(ids[1], 10, None), Is.EqualTo(new[] { ids[2], ids[3] }), "after the cursor, never the revoked one");
        }

        [Test]
        public async Task AnAccountThatOnlyFoldsToALinksUnderTheColumnsCollationIsNotThatLink()
        {
            string account = "a-abc" + Guid.NewGuid().ToString("N").Substring(0, 5);
            Guid avatar = Guid.NewGuid();
            Sql("INSERT INTO im_links (avatarId, account, state, createdAt, activatedAt, inviteExpiresAt) VALUES ('" + avatar + "', '" + account + "', 1, 1, 1, 0)");
            string folded = account.Replace("a-abc", "a-\u00e1bc");

            Assert.That(Number("SELECT COUNT(*) FROM im_links WHERE account = '" + folded + "'"), Is.EqualTo(1), "the column's collation does fold it (the premise)");
            Assert.That(await Store().GetLinkByAccountAsync(folded, None), Is.Null, "the bridge compares the account exactly, so a look-alike of the invited account is no one's");
            Assert.That((await Store().GetLinkByAccountAsync(account, None)).AvatarId, Is.EqualTo(avatar));
        }

        // ---- the sweeps on real accounts -----------------------------------------------------------------------------------------------------

        [Test]
        public async Task AnActiveLinkOfABlockedAccountIsRevokedByTheSweepUsingTheGridsOwnRuleAndAnOrdinaryOrMissingOneBehavesAsSaid()
        {
            Sql("DELETE FROM im_links");
            Guid fine = NewAvatar(), noPass = NewAvatar(hash: "NoPass"), saltIsEmail = NewAvatar(salt: "a@b.test"), gone = Guid.NewGuid();
            foreach (Guid avatar in new[] { fine, noPass, saltIsEmail, gone })
                Sql("INSERT INTO im_links (avatarId, account, state, createdAt, inviteExpiresAt) VALUES ('" + avatar + "', '" + NewAccount() + "', 1, 1, 0)");

            (int deleted, int revoked) = await new LinkSweeper(Store()).RunOnceAsync(None);

            Assert.That((deleted, revoked), Is.EqualTo((0, 3)));
            Assert.That(Row(fine, "state"), Is.EqualTo("1"));
            Assert.That(Row(noPass, "state"), Is.EqualTo("2"));
            Assert.That(Row(saltIsEmail, "state"), Is.EqualTo("2"));
            Assert.That(Row(gone, "state"), Is.EqualTo("2"), "an account that no longer exists");
            Assert.That(await new LinkSweeper(Store()).RunOnceAsync(None), Is.EqualTo((0, 0)), "idempotent");
        }

        // ---- the messenger over the real mutelist, users and im_links -------------------------------------------------------------------------------

        private sealed class World : IDisposable
        {
            public FakeGrid Grid = new FakeGrid();
            public GridClient Client;
            public ManualTimeProvider Clock = new ManualTimeProvider();
            public List<XElement> Sent = new List<XElement>();
            public FakeInviteApi Api = new FakeInviteApi();
            public FakeRegion Region;
            public BridgeMessenger Messenger;
            public Guid Sender, Recipient, Service;
            public string Account = NewAccount();
            public ImBridgeSettings Settings;

            public World(Guid? sender = null)
            {
                Client = new GridClient(Grid.Url, Grid.Url, TimeSpan.FromSeconds(3), TimeSpan.FromMilliseconds(500));
                Region = Grid.AddRegion(5);
                Sender = sender ?? NewAvatar();
                Recipient = NewAvatar();
                Service = NewAvatar();
                Grid.AddUser("Im", Sender.ToString().Substring(0, 8), Sender);
                Grid.AddUser("Im", Recipient.ToString().Substring(0, 8), Recipient);
                Grid.AddUser("Phone", "Relay", Service);
                Grid.Agents[Sender] = (true, 5);
                Grid.Agents[Recipient] = (true, 5);
                Grid.Agents[Service] = (false, 0);
                Api.Answer = name => (HttpStatusCode.OK, "{\"invite_uri\":\"xmpp:" + name + "@" + Domain + "?register;preauth=tok\",\"landing_page\":\"http://phone.example.test/i/tok\"}");
                Settings = new ImBridgeSettings
                {
                    XmppDomain = Domain, XmppComponentDomain = Component, ServiceAvatarId = Service.ToString(),
                    XmppAdminApiUrl = "http://ejabberd:5281", XmppAdminUser = "invites@" + Domain, XmppAdminPassword = "pa55word-of-the-invite-account",
                };
                Messenger = NewCopy();
            }

            /// <summary>Another copy of the bridge: its own queues and caches, the same database, grid and invite API.</summary>
            public BridgeMessenger NewCopy()
            {
                return new BridgeMessenger(Settings, Store(), Client, stanza =>
                {
                    lock (Sent)
                        Sent.Add(stanza);
                    return Task.FromResult(true);
                }, Clock, null, new InviteClient(Settings, Api), null);
            }

            public async Task FromPhone(string body, string contactLocal)
            {
                XNamespace ns = Stanzas.Component;
                await Messenger.HandleStanzaAsync(new XElement(ns + "message", new XAttribute("from", Account + "@" + Domain + "/phone"), new XAttribute("to", contactLocal + "@" + Component), new XAttribute("type", "chat"),
                    new XElement(ns + "body", body)));
                await Messenger.WhenIdleAsync();
            }

            public string[] Delivered { get { return Region.Messages.Where(m => (string)m["to_agent_id"] == Recipient.ToString()).Select(m => (string)m["message"]).ToArray(); } }

            public string LastNotice { get { lock (Sent) return Sent.LastOrDefault()?.Element("body")?.Value; } }

            public void Dispose()
            {
                Client.Dispose();
                Grid.Dispose();
            }
        }

        [Test]
        public async Task ARecipientsRealMuteRowStopsAPhonesMessageAndTheyAreToldOnlyNotDeliveredAndRemovingItLetsTheNextOneThrough()
        {
            using (World world = new World())
            {
                Sql("INSERT INTO im_links (avatarId, account, state, createdAt, activatedAt, inviteExpiresAt) VALUES ('" + world.Sender + "', '" + world.Account + "', 1, 1, 1, 0)");
                string contact = Text("SELECT username FROM users WHERE UUID = '" + world.Recipient + "'").ToLowerInvariant() + "." + Text("SELECT lastname FROM users WHERE UUID = '" + world.Recipient + "'").ToLowerInvariant();
                Sql("INSERT INTO mutelist (AgentID, MuteID, MuteType, MuteName, MuteFlags) VALUES ('" + world.Recipient + "', '" + world.Sender + "', 1, 'Im Sender', 0)");

                await world.FromPhone("are you there?", contact);

                Assert.That(world.Delivered, Is.Empty);
                Assert.That(world.LastNotice, Is.Null, "no reply at all, as the region does for a muted sender");

                Sql("DELETE FROM mutelist WHERE AgentID = '" + world.Recipient + "' AND MuteID = '" + world.Sender + "'");
                await world.FromPhone("hello", contact);

                Assert.That(world.Delivered, Is.EqualTo(new[] { "hello" }));
            }
        }

        [Test]
        public async Task AnAccountThatBecomesBlockedIsRefusedOnceTheSixtySecondCacheExpiresAndTheSweepRevokesItsLink()
        {
            using (World world = new World())
            {
                Sql("INSERT INTO im_links (avatarId, account, state, createdAt, activatedAt, inviteExpiresAt) VALUES ('" + world.Sender + "', '" + world.Account + "', 1, 1, 1, 0)");
                string contact = (Text("SELECT username FROM users WHERE UUID = '" + world.Recipient + "'") + "." + Text("SELECT lastname FROM users WHERE UUID = '" + world.Recipient + "'")).ToLowerInvariant();
                await world.FromPhone("one", contact);
                Assert.That(world.Delivered, Is.EqualTo(new[] { "one" }));

                Sql("UPDATE users SET passwordSalt = email WHERE UUID = '" + world.Sender + "'");
                world.Clock.Advance(TimeSpan.FromSeconds(30));
                await world.FromPhone("two", contact);
                Assert.That(world.Delivered, Is.EqualTo(new[] { "one", "two" }), "inside the bound the cached state still says fine");

                world.Clock.Advance(TimeSpan.FromSeconds(31));
                await world.FromPhone("three", contact);
                Assert.That(world.Delivered, Is.EqualTo(new[] { "one", "two" }), "after 60 seconds the block is seen");
                Assert.That(world.LastNotice, Is.EqualTo("This account cannot send messages."));

                (int _, int revoked) = await new LinkSweeper(Store()).RunOnceAsync(None);
                Assert.That(revoked, Is.GreaterThanOrEqualTo(1));
                Assert.That(Row(world.Sender, "state"), Is.EqualTo("2"));

                await world.FromPhone("four", contact);
                Assert.That(world.Delivered, Is.EqualTo(new[] { "one", "two" }), "a revoked link is ignored altogether");
            }
        }

        [Test]
        public async Task TwoCopiesOfTheBridgeOnOneDatabaseGivenPhoneAtOnceMakeOneRowAndOneInvite()
        {
            using (World world = new World())
            {
                BridgeMessenger second = world.NewCopy();
                world.Api.Answer = name =>
                {
                    Thread.Sleep(100);
                    return (HttpStatusCode.OK, "{\"invite_uri\":\"xmpp:" + name + "@" + Domain + "?register;preauth=tok\",\"landing_page\":\"http://phone.example.test/i/tok\"}");
                };
                SavedIm command = new SavedIm(world.Sender, "Im Sender", world.Service, 0, false, "phone", Guid.NewGuid());

                bool[] taken = await Task.WhenAll(Task.Run(() => world.Messenger.TryAcceptCommand(command, "10.0.0.1")), Task.Run(() => second.TryAcceptCommand(command, "10.0.0.2")));
                await world.Messenger.WhenIdleAsync();
                await second.WhenIdleAsync();

                Assert.That(taken, Is.EqualTo(new[] { true, true }));
                Assert.That(Number("SELECT COUNT(*) FROM im_links WHERE avatarId = '" + world.Sender + "'"), Is.EqualTo(1));
                Assert.That(world.Api.Calls, Has.Count.EqualTo(1), "one invite, whichever copy won");
                string[] replies = world.Region.Messages.Select(m => (string)m["message"]).ToArray();
                Assert.That(replies.Count(r => r.Contains("http://phone.example.test/i/tok")), Is.EqualTo(1), "one link");
                Assert.That(replies.Count(r => r.Contains("less than ten minutes ago")), Is.EqualTo(1), "and the other copy's answer");
            }
        }

        [Test]
        public async Task APendingLinkIsActivatedByTheExactAccountThroughTheRealTableAndNotByAnother()
        {
            using (World world = new World())
            {
                world.Messenger.TryAcceptCommand(new SavedIm(world.Sender, "Im Sender", world.Service, 0, false, "phone", Guid.NewGuid()), "10.0.0.1");
                await world.Messenger.WhenIdleAsync();
                string invited = Text("SELECT account FROM im_links WHERE avatarId = '" + world.Sender + "'");

                world.Account = "a-intruder";
                await world.FromPhone("hi", world.Service + "");
                Assert.That(Row(world.Sender, "state"), Is.EqualTo("0"));

                world.Account = invited.ToUpperInvariant();
                await world.FromPhone("hi", world.Service + "");
                Assert.That(Row(world.Sender, "state"), Is.EqualTo("1"));
                Assert.That(Row(world.Sender, "activatedAt"), Is.Not.EqualTo("null"));
            }
        }
    }
}
