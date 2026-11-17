using System;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.ImBridge.Data;
using NUnit.Framework;
using static Halcyon.IntegrationTests.OfflineTestSupport;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The instant-message bridge's own MySQL access against the real schema (brief 41 stage 1 item 3; the tables are the base dump's, <c>im_links</c> from core upgrade 9): the link
    /// by account and by avatar, the recipient's mute list read the way the region reads it (<c>AgentID</c> is the recipient, <c>MuteID</c> the sender, by avatar id), an account's
    /// name words and the grid's own blocked-account rule (the website toolkit's two markers, decided by <c>PasswordVerifier.IsBlocked</c> and never by the bridge's own SQL), and
    /// the last-used time from the database's clock. Every test uses ids of its own: the database is shared.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class ImStoreTests
    {
        private static ImStore Store()
        {
            return new ImStore(HalcyonDatabase.CoreConnectionString);
        }

        private static string NewAvatar(string passwordHash = "h", string passwordSalt = "", string email = "a@b.test")
        {
            string id = Guid.NewGuid().ToString();
            Sql("INSERT INTO users (UUID, username, lastname, passwordHash, passwordSalt, created, lastLogin, email) VALUES ('" + id + "', 'Im', '" + id.Substring(0, 8) + "', '" + passwordHash + "', '" + passwordSalt + "', 1, 1, '" + email + "')");
            return id;
        }

        [Test]
        public async Task ALinkIsFoundByItsAccountAndByItsAvatarWithEveryColumnAndAnUnknownOneIsNull()
        {
            string avatar = NewAvatar();
            string account = "a-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            Sql("INSERT INTO im_links (avatarId, account, state, createdAt, activatedAt, inviteExpiresAt) VALUES ('" + avatar + "', '" + account + "', 1, 1700000000, 1700000100, 0)");

            ImLink byAccount = await Store().GetLinkByAccountAsync(account, CancellationToken.None);
            ImLink byAvatar = await Store().GetLinkByAvatarAsync(Guid.Parse(avatar), CancellationToken.None);

            Assert.That(byAccount, Is.EqualTo(byAvatar));
            Assert.That(byAccount.AvatarId, Is.EqualTo(Guid.Parse(avatar)));
            Assert.That(byAccount.Account, Is.EqualTo(account));
            Assert.That(byAccount.State, Is.EqualTo(LinkState.Active));
            Assert.That(byAccount.CreatedAt, Is.EqualTo(1700000000u));
            Assert.That(byAccount.ActivatedAt, Is.EqualTo(1700000100u));
            Assert.That(byAccount.LastUsedAt, Is.Null);

            Assert.That(await Store().GetLinkByAccountAsync("a-nobody00", CancellationToken.None), Is.Null);
            Assert.That(await Store().GetLinkByAvatarAsync(Guid.NewGuid(), CancellationToken.None), Is.Null);
        }

        [Test]
        public async Task TheAccountColumnIsCaseInsensitiveSoAHandleCannotBeSeenTwiceButTheBridgeAlwaysAsksInLowerCase()
        {
            string avatar = NewAvatar();
            string account = "a-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            Sql("INSERT INTO im_links (avatarId, account, state, createdAt, inviteExpiresAt) VALUES ('" + avatar + "', '" + account + "', 0, 1, 0)");

            Assert.That((await Store().GetLinkByAccountAsync(account, CancellationToken.None)).State, Is.EqualTo(LinkState.Pending));
            Assert.That(Assert.Throws<MySqlConnector.MySqlException>(() => Sql("INSERT INTO im_links (avatarId, account, state, createdAt, inviteExpiresAt) VALUES ('" + Guid.NewGuid() + "', '" + account.ToUpperInvariant() + "', 0, 1, 0)")).Number,
                Is.EqualTo(1062), "one phone account belongs to one avatar: the unique key, in the column's own collation");
            Assert.That(Assert.Throws<MySqlConnector.MySqlException>(() => Sql("INSERT INTO im_links (avatarId, account, state, createdAt, inviteExpiresAt) VALUES ('" + avatar + "', 'a-other000', 0, 1, 0)")).Number,
                Is.EqualTo(1062), "one row per avatar");
        }

        [Test]
        public async Task AMuteIsTheRecipientsOwnRowForTheSenderAndNotTheOtherWayRound()
        {
            string recipient = NewAvatar(), sender = NewAvatar();
            Sql("INSERT INTO mutelist (AgentID, MuteID, MuteType, MuteName, MuteFlags) VALUES ('" + recipient + "', '" + sender + "', 1, 'Im Sender', 0)");

            Assert.That(await Store().IsMutedAsync(Guid.Parse(recipient), Guid.Parse(sender), CancellationToken.None), Is.True, "the recipient muted the sender");
            Assert.That(await Store().IsMutedAsync(Guid.Parse(sender), Guid.Parse(recipient), CancellationToken.None), Is.False, "the sender muting the recipient is the region's own business");
            Assert.That(await Store().IsMutedAsync(Guid.Parse(recipient), Guid.NewGuid(), CancellationToken.None), Is.False);
        }

        [TestCase("h", "", "a@b.test", false, TestName = "an ordinary account")]
        [TestCase("NoPass", "", "a@b.test", true, TestName = "the toolkit's NoPass marker")]
        [TestCase("h", "a@b.test", "a@b.test", true, TestName = "a salt that equals the email")]
        [TestCase("h", "other", "a@b.test", false, TestName = "a salt that is not the email")]
        public async Task AnAccountsNameWordsAndTheGridsOwnBlockedRuleAreRead(string hash, string salt, string email, bool blocked)
        {
            string avatar = NewAvatar(hash, salt, email);

            AccountInfo account = await Store().GetAccountAsync(Guid.Parse(avatar), CancellationToken.None);

            Assert.That(account.Id, Is.EqualTo(Guid.Parse(avatar)));
            Assert.That(account.First, Is.EqualTo("Im"));
            Assert.That(account.Last, Is.EqualTo(avatar.Substring(0, 8)));
            Assert.That(account.Blocked, Is.EqualTo(blocked));
            Assert.That(await Store().GetAccountAsync(Guid.NewGuid(), CancellationToken.None), Is.Null);
        }

        [Test]
        public async Task LastUsedIsTheDatabasesClockAndOnlyAnActiveLinkIsTouched()
        {
            string active = NewAvatar(), pending = NewAvatar();
            Sql("INSERT INTO im_links (avatarId, account, state, createdAt, inviteExpiresAt) VALUES ('" + active + "', 'a-" + Guid.NewGuid().ToString("N").Substring(0, 8) + "', 1, 1, 0)");
            Sql("INSERT INTO im_links (avatarId, account, state, createdAt, inviteExpiresAt) VALUES ('" + pending + "', 'a-" + Guid.NewGuid().ToString("N").Substring(0, 8) + "', 0, 1, 0)");
            long before = Number("SELECT UNIX_TIMESTAMP()");

            await Store().TouchLastUsedAsync(Guid.Parse(active), CancellationToken.None);
            await Store().TouchLastUsedAsync(Guid.Parse(pending), CancellationToken.None);

            long touched = Number("SELECT lastUsedAt FROM im_links WHERE avatarId = '" + active + "'");
            Assert.That(touched, Is.InRange(before, before + 5));
            Assert.That(Text("SELECT IFNULL(lastUsedAt, 'null') FROM im_links WHERE avatarId = '" + pending + "'"), Is.EqualTo("null"));
        }
    }
}
