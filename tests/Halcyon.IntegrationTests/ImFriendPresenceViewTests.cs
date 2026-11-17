using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.ImBridge.Data;
using NUnit.Framework;
using static Halcyon.IntegrationTests.OfflineTestSupport;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The view <c>im_friend_presence</c> (core upgrade 12, brief 41 stage 2 item 2) against the real schema: a row is a friendship that both directions of <c>userfriends</c> hold, with the friend's
    /// name words, and <c>online</c> is 1 only when the friend is logged in (<c>agents.agentOnline</c>) and has granted the resident the right to see them online (bit 1 of the friend's
    /// <c>friendPerms</c> towards the resident, <c>FriendRights.CanSeeOnline</c>). The bridge's database account reads the view and no base table that holds sessions or the friend graph. The
    /// bridge's two reads over it (<c>GetOnlineFriendsOfLinkedAsync</c>, <c>GetFriendAsync</c>) are run against the same rows.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class ImFriendPresenceViewTests
    {
        private static CancellationToken None { get { return CancellationToken.None; } }

        private static Guid NewUser(string first, string last = null)
        {
            Guid id = Guid.NewGuid();
            Sql("INSERT INTO users (UUID, username, lastname, passwordHash, passwordSalt, created, lastLogin) VALUES ('" + id + "', '" + first + "', '" + (last ?? id.ToString().Substring(0, 8)) + "', 'h', '', 1, 1)");
            return id;
        }

        private static void Friends(Guid owner, Guid friend, int friendPerms)
        {
            Sql("INSERT INTO userfriends (ownerID, friendID, friendPerms, datetimestamp) VALUES ('" + owner + "', '" + friend + "', " + friendPerms + ", 1)");
        }

        private static void Online(Guid agent, bool online)
        {
            Sql("INSERT INTO agents (UUID, sessionID, secureSessionID, agentIP, agentPort, agentOnline, loginTime, logoutTime, currentRegion, currentHandle, currentPos) VALUES ('" + agent + "', '" + Guid.NewGuid()
                + "', '" + Guid.NewGuid() + "', '127.0.0.1', 9000, " + (online ? 1 : 0) + ", 1, 0, '" + Guid.Empty + "', 0, '<1,1,1>')");
        }

        private static void Link(Guid avatar, int state = 1)
        {
            Sql("INSERT INTO im_links (avatarId, account, state, createdAt, activatedAt, inviteExpiresAt) VALUES ('" + avatar + "', 'a-" + Guid.NewGuid().ToString("N").Substring(0, 8) + "', " + state + ", UNIX_TIMESTAMP(), UNIX_TIMESTAMP(), 0)");
        }

        private static (string Friend, string First, string Online)[] ViewOf(Guid owner)
        {
            using (MySqlConnector.MySqlConnection connection = new MySqlConnector.MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlConnector.MySqlCommand command = connection.CreateCommand())
                {
                    command.CommandText = "SELECT friendId, username, online FROM im_friend_presence WHERE ownerId = '" + owner + "' ORDER BY friendId";
                    List<(string, string, string)> rows = new List<(string, string, string)>();
                    using (MySqlConnector.MySqlDataReader reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                            rows.Add((Convert.ToString(reader.GetValue(0)), reader.GetString(1), Convert.ToString(reader.GetValue(2))));
                    }

                    return rows.ToArray();
                }
            }
        }

        [Test]
        public void AFriendIsShownOnlineOnlyWhenLoggedInAndTheRightToSeeThemWasGrantedAndOnlyForAFriendshipBothDirectionsHold()
        {
            Guid a = NewUser("Resident"), online = NewUser("Visible"), hidden = NewUser("Hidden"), offline = NewUser("Away"), noAgentRow = NewUser("Never"), oneSided = NewUser("Offer"), allRights = NewUser("Rights");
            foreach (Guid friend in new[] { online, hidden, offline, noAgentRow, allRights })
                Friends(a, friend, 7);   // what the resident gave the friend: irrelevant to what the resident may see
            Friends(a, oneSided, 1);     // an offer that was never completed: there is no opposite row

            Friends(online, a, 1);       // the friend granted the resident CanSeeOnline (bit 1) ...
            Online(online, true);
            Friends(hidden, a, 0);       // ... or did not
            Online(hidden, true);
            Friends(offline, a, 1);
            Online(offline, false);
            Friends(noAgentRow, a, 1);   // never logged in: no row in agents
            Friends(allRights, a, 7);    // other bits set as well: the bit test, not equality
            Online(allRights, true);

            var rows = ViewOf(a).ToDictionary(r => Guid.Parse(r.Friend));

            Assert.That(rows.Keys, Is.EquivalentTo(new[] { online, hidden, offline, noAgentRow, allRights }), "one-sided friendships are not shown");
            Assert.That(rows[online].Online, Is.EqualTo("1"));
            Assert.That(rows[hidden].Online, Is.EqualTo("0"), "logged in, but did not grant the right: never online here");
            Assert.That(rows[offline].Online, Is.EqualTo("0"));
            Assert.That(rows[noAgentRow].Online, Is.EqualTo("0"), "no agents row is offline");
            Assert.That(rows[allRights].Online, Is.EqualTo("1"));
            Assert.That(rows[online].First, Is.EqualTo("Visible"), "the friend's own name words, from users");
        }

        [Test]
        public void TheViewHasExactlyTheFiveColumnsTheDocsNameAndNothingOfASessionOrAnAddress()
        {
            Assert.That(Query("SELECT GROUP_CONCAT(column_name ORDER BY ordinal_position) FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'im_friend_presence'"),
                Is.EqualTo("ownerId,friendId,username,lastname,online"));
        }

        private static string Query(string sql)
        {
            return Text(sql);
        }

        [Test]
        public void AnAccountWithOnlySelectOnTheViewReadsItAndIsRefusedTheTablesThatHoldSessionsAndTheFriendGraph()
        {
            string user = "imf" + Guid.NewGuid().ToString("N").Substring(0, 8);
            string schema = Text("SELECT DATABASE()");
            Sql("CREATE USER '" + user + "'@'%' IDENTIFIED BY 'view-test-pw'");
            try
            {
                Sql("GRANT SELECT ON `" + schema + "`.im_friend_presence TO '" + user + "'@'%'");
                Sql("GRANT SELECT, INSERT, UPDATE, DELETE ON `" + schema + "`.im_links TO '" + user + "'@'%'");
                Guid a = NewUser("Resident"), b = NewUser("Friend");
                Friends(a, b, 1);
                Friends(b, a, 1);
                Online(b, true);
                string narrow = System.Text.RegularExpressions.Regex.Replace(System.Text.RegularExpressions.Regex.Replace(HalcyonDatabase.CoreConnectionString, "(?i)(User ID|Uid|User)=[^;]*", "User ID=" + user), "(?i)(Password|Pwd)=[^;]*", "Password=view-test-pw");

                using (MySqlConnector.MySqlConnection db = new MySqlConnector.MySqlConnection(narrow))
                {
                    db.Open();
                    using (MySqlConnector.MySqlCommand view = db.CreateCommand())
                    {
                        view.CommandText = "SELECT online FROM im_friend_presence WHERE ownerId = '" + a + "' AND friendId = '" + b + "'";
                        Assert.That(Convert.ToInt64(view.ExecuteScalar()), Is.EqualTo(1), "the view's definer reads the base tables on the narrow account's behalf");
                    }

                    foreach (string table in new[] { "agents", "userfriends", "users" })
                    {
                        using (MySqlConnector.MySqlCommand denied = db.CreateCommand())
                        {
                            denied.CommandText = "SELECT * FROM " + table + " LIMIT 1";
                            MySqlConnector.MySqlException e = Assert.Throws<MySqlConnector.MySqlException>(() => denied.ExecuteScalar(), table);
                            Assert.That(e.ErrorCode, Is.EqualTo(MySqlConnector.MySqlErrorCode.TableAccessDenied), table);
                        }
                    }
                }
            }
            finally
            {
                Sql("DROP USER IF EXISTS '" + user + "'@'%'");
            }
        }

        // ---- the bridge's two reads ---------------------------------------------------------------------------------------------------------------------

        [Test]
        public async Task TheOnlineFriendsOfLinkedResidentsAreReadInPagesInIdOrderAndOnlyForActiveLinks()
        {
            ImStore store = new ImStore(HalcyonDatabase.CoreConnectionString);
            Guid active = NewUser("Active"), pending = NewUser("Pending"), revoked = NewUser("Revoked"), unlinked = NewUser("Unlinked");
            Guid f1 = NewUser("Fone"), f2 = NewUser("Ftwo"), f3 = NewUser("Fthree"), away = NewUser("Faway");
            foreach (Guid resident in new[] { active, pending, revoked, unlinked })
            {
                foreach (Guid friend in new[] { f1, f2, f3, away })
                {
                    Friends(resident, friend, 1);
                }
            }

            // Each friend is made once for all four residents below: the opposite rows, and agents rows (one per friend: the table's key is the agent).
            foreach (Guid friend in new[] { f1, f2, f3, away })
            {
                foreach (Guid resident in new[] { active, pending, revoked, unlinked })
                    Friends(friend, resident, 1);
                Online(friend, friend != away);
            }

            Link(active, 1);
            Link(pending, 0);
            Link(revoked, 2);

            List<OnlineFriend> all = new List<OnlineFriend>();
            Guid? afterAvatar = null, afterFriend = null;
            int pages = 0;
            while (true)
            {
                IReadOnlyList<OnlineFriend> page = await store.GetOnlineFriendsOfLinkedAsync(afterAvatar, afterFriend, 2, None);
                pages++;
                Assert.That(pages, Is.LessThan(1000), "the cursor moves");
                if (page.Count == 0)
                    break;
                all.AddRange(page);
                afterAvatar = page.Last().Avatar;
                afterFriend = page.Last().Friend;
            }

            OnlineFriend[] mine = all.Where(f => f.Avatar == active || f.Avatar == pending || f.Avatar == revoked || f.Avatar == unlinked).ToArray();
            Assert.That(mine.Select(f => f.Avatar).Distinct(), Is.EqualTo(new[] { active }), "only the active link's friends");
            Assert.That(mine.Select(f => f.Friend).OrderBy(g => g.ToString("D"), StringComparer.Ordinal), Is.EqualTo(new[] { f1, f2, f3 }.OrderBy(g => g.ToString("D"), StringComparer.Ordinal)), "the three who are online; Faway is not");
            Assert.That(mine.Select(f => f.Friend.ToString("D")), Is.Ordered.Using<string>(StringComparer.Ordinal), "in id order, so a cursor works");
            Assert.That(mine.Select(f => f.First), Is.All.StartWith("F"));
            Assert.That(all.Select(f => (f.Avatar, f.Friend)).Distinct().Count(), Is.EqualTo(all.Count), "no row twice across pages");
        }

        [Test]
        public void ThePollQueryReadsTheFriendsTableByItsIndexNotByAScanOfItEveryPass()
        {
            // Enough rows for the optimizer to have a reason to choose: 3000 friendships among 3000 users, one linked resident with a few friends.
            string marker = "plan" + Guid.NewGuid().ToString("N").Substring(0, 6);
            try
            {
                Sql("SET SESSION cte_max_recursion_depth = 100000; INSERT INTO users (UUID, username, lastname, passwordHash, passwordSalt, created, lastLogin) WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 3000) SELECT UUID(), CONCAT('" + marker + "', i), 'X', 'h', '', 1, 1 FROM n");
                Sql("SET SESSION cte_max_recursion_depth = 100000; INSERT INTO userfriends (ownerID, friendID, friendPerms, datetimestamp) WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 3000) SELECT UUID(), UUID(), 1, 7777 FROM n");
                Sql("ANALYZE TABLE users, userfriends, agents, im_links");
                Guid resident = NewUser("Resident");
                Link(resident, 1);

                using (MySqlConnector.MySqlConnection connection = new MySqlConnector.MySqlConnection(HalcyonDatabase.CoreConnectionString))
                {
                    connection.Open();
                    using (MySqlConnector.MySqlCommand command = connection.CreateCommand())
                    {
                        command.CommandText = "EXPLAIN SELECT l.avatarId, l.account, p.friendId, p.username, p.lastname FROM im_links AS l JOIN im_account_state AS a ON a.UUID = CONVERT(l.avatarId USING utf8mb3) AND a.blocked = 0 JOIN im_friend_presence AS p ON p.ownerId = CONVERT(l.avatarId USING utf8mb3) WHERE l.state = 1 AND p.online = 1 ORDER BY l.avatarId, p.friendId LIMIT 1000";
                        List<string> rows = new List<string>();
                        using (MySqlConnector.MySqlDataReader reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                                rows.Add(Convert.ToString(reader["table"]) + ":" + Convert.ToString(reader["type"]) + ":" + Convert.ToString(reader["key"]));
                        }

                        string text = string.Join(" | ", rows);
                        TestContext.Out.WriteLine("PLAN " + text);
                        Assert.That(rows.Where(r => r.StartsWith("a:")).Single(), Does.Not.Contain(":ALL:"), "the first friendship row is found by the owner id, not by scanning userfriends: " + text);
                        Assert.That(rows.Where(r => r.StartsWith("b:")).Single(), Does.Not.Contain(":ALL:"), "and so is the opposite row: " + text);
                    }
                }

            }
            finally
            {
                Sql("DELETE FROM userfriends WHERE datetimestamp = 7777");
                Sql("DELETE FROM users WHERE username LIKE '" + marker + "%'");
            }
        }

        [Test]
        public async Task TheLinkOfABlockedAccountIsNotPolledSoItsPhoneIsNotToldWhoIsOnline()
        {
            ImStore store = new ImStore(HalcyonDatabase.CoreConnectionString);
            Guid blocked = NewUser("Blocked"), fine = NewUser("Fine"), friend = NewUser("Friend");
            Sql("UPDATE users SET passwordHash = 'NoPass' WHERE UUID = '" + blocked + "'");
            foreach (Guid resident in new[] { blocked, fine })
            {
                Friends(resident, friend, 1);
                Link(resident, 1);
            }

            Friends(friend, blocked, 1);
            Friends(friend, fine, 1);
            Online(friend, true);

            IReadOnlyList<OnlineFriend> rows = await store.GetOnlineFriendsOfLinkedAsync(null, null, 5000, None);

            Assert.That(rows.Where(r => r.Friend == friend).Select(r => r.Avatar), Is.EqualTo(new[] { fine }), "the blocked account's link is skipped, as it is in the message path");
        }

        [Test]
        public async Task AFullReadAlsoReturnsTheFriendsWhoAreOfflineOrHidTheirStatusWithTheirStateSoTheFirstPassAfterAStartCanSayWhatIsTrue()
        {
            ImStore store = new ImStore(HalcyonDatabase.CoreConnectionString);
            Guid resident = NewUser("Resident"), online = NewUser("On"), away = NewUser("Away"), hides = NewUser("Hides");
            foreach (Guid friend in new[] { online, away, hides })
                Friends(resident, friend, 1);
            Friends(online, resident, 1);
            Online(online, true);
            Friends(away, resident, 1);
            Online(away, false);
            Friends(hides, resident, 0);
            Online(hides, true);
            Link(resident, 1);

            var onlyOnline = (await store.GetOnlineFriendsOfLinkedAsync(null, null, 5000, None)).Where(r => r.Avatar == resident).ToArray();
            var everyone = (await store.GetOnlineFriendsOfLinkedAsync(null, null, 5000, None, onlineOnly: false)).Where(r => r.Avatar == resident).ToDictionary(r => r.Friend);

            Assert.That(onlyOnline.Select(r => r.Friend), Is.EqualTo(new[] { online }));
            Assert.That(everyone.Keys, Is.EquivalentTo(new[] { online, away, hides }));
            Assert.That(everyone[online].Online, Is.True);
            Assert.That(everyone[away].Online, Is.False);
            Assert.That(everyone[hides].Online, Is.False, "logged in but did not grant the right: offline here");
        }

        [Test]
        public async Task OneFriendshipIsReadByTheTwoAvatarsAsTheViewShowsItAndANonFriendIsNull()
        {
            ImStore store = new ImStore(HalcyonDatabase.CoreConnectionString);
            Guid a = NewUser("Resident"), b = NewUser("Friend"), hidden = NewUser("Hides"), stranger = NewUser("Stranger");
            Friends(a, b, 1);
            Friends(b, a, 1);
            Online(b, true);
            Friends(a, hidden, 1);
            Friends(hidden, a, 0);
            Online(hidden, true);

            FriendState visible = await store.GetFriendAsync(a, b, None);
            FriendState notShared = await store.GetFriendAsync(a, hidden, None);

            Assert.That(visible, Is.Not.Null);
            Assert.That(visible.Online, Is.True);
            Assert.That(visible.First, Is.EqualTo("Friend"));
            Assert.That(notShared.Online, Is.False, "a friend who hid their status is a friend and is never online");
            Assert.That(await store.GetFriendAsync(a, stranger, None), Is.Null);
            Assert.That(await store.GetFriendAsync(a, Guid.NewGuid(), None), Is.Null);
        }
    }
}
