using System;
using System.Linq;
using Halcyon.InventoryServer;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The inventory service's membership source (brief 38 decision 9) against a real MySQL: the one query, the answer it gives for a member, a
    /// stranger, a member of another group and a removed member (at once: there is no cache), the failure it throws, the one table it needs, and
    /// the plan of the query (a point lookup on the primary key, so no index is added).
    /// </summary>
    [TestFixture]
    public class GroupMembershipTests
    {
        private static readonly string s_marker = Guid.NewGuid().ToString("N").Substring(0, 8);

        private static string Core { get { return HalcyonDatabase.CoreConnectionString; } }

        private static void Sql(string sql)
        {
            using (MySqlConnection connection = new MySqlConnection(Core))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                    command.ExecuteNonQuery();
            }
        }

        private static void Join(UUID group, UUID agent)
        {
            Sql("INSERT INTO osgroupmembership (GroupID, AgentID, SelectedRoleID, Contribution, ListInProfile, AcceptNotices) VALUES ('" + group + "', '" + agent + "', '" + UUID.Zero + "', 0, 1, 1)");
        }

        private static void Leave(UUID group, UUID agent)
        {
            Sql("DELETE FROM osgroupmembership WHERE GroupID = '" + group + "' AND AgentID = '" + agent + "'");
        }

        [Test]
        public void AMemberIsOneAndAStrangerAMemberOfAnotherGroupAndAnUnknownGroupAreNot()
        {
            GroupMembership membership = new GroupMembership(Core);
            UUID alice = UUID.Random(), bob = UUID.Random(), groupA = UUID.Random(), groupB = UUID.Random();
            Join(groupA, alice);
            Join(groupB, bob);

            Assert.That(membership.IsMember(alice, groupA), Is.True);
            Assert.That(membership.IsMember(bob, groupA), Is.False, "a member of another group");
            Assert.That(membership.IsMember(alice, groupB), Is.False, "a group the agent is not in");
            Assert.That(membership.IsMember(alice, UUID.Random()), Is.False, "a group that does not exist");
            Assert.That(membership.IsMember(UUID.Random(), groupA), Is.False, "an agent that does not exist");
        }

        [Test]
        public void ARemovedMemberIsRefusedAtOnceBecauseNothingIsCached()
        {
            GroupMembership membership = new GroupMembership(Core);
            UUID agent = UUID.Random(), group = UUID.Random();
            Join(group, agent);
            Assert.That(membership.IsMember(agent, group), Is.True);

            Leave(group, agent);

            Assert.That(membership.IsMember(agent, group), Is.False, "the very next call reads the table");

            Join(group, agent);
            Assert.That(membership.IsMember(agent, group), Is.True, "and a new member is accepted at once, too");
            Leave(group, agent);
        }

        [Test]
        public void TheNullGroupIsNeverAGroupAndCostsNoQuery()
        {
            // A string that cannot connect: a lookup would throw, so a false answer shows none was made.
            GroupMembership unreachable = new GroupMembership("Server=127.0.0.1;Port=1;Database=none;User ID=u;Password=p;Connection Timeout=1;");

            Assert.That(unreachable.IsMember(UUID.Random(), UUID.Zero), Is.False);
        }

        [Test]
        public void ADatabaseThatCannotBeReadThrowsAndNeverAnswersFalseOrTrue()
        {
            GroupMembership unreachable = new GroupMembership("Server=127.0.0.1;Port=1;Database=none;User ID=u;Password=p;Connection Timeout=1;");

            Assert.That(() => unreachable.IsMember(UUID.Random(), UUID.Random()), Throws.Exception.And.Not.InstanceOf<NotImplementedException>(),
                "the caller decides what 'cannot verify' means; the lookup does not guess");
        }

        [Test]
        public void AnAccountWithOnlySelectOnTheMembershipTableIsEnoughSoTheLookupReadsNothingElse()
        {
            string user = "gm" + Guid.NewGuid().ToString("N").Substring(0, 8);
            string schema = HalcyonDatabase.CoreDatabase;
            Sql("CREATE USER '" + user + "'@'%' IDENTIFIED BY 'member-test-pw'");
            try
            {
                Sql("GRANT SELECT ON `" + schema + "`.osgroupmembership TO '" + user + "'@'%'");
                string narrow = System.Text.RegularExpressions.Regex.Replace(System.Text.RegularExpressions.Regex.Replace(Core, "(?i)(User ID|Uid|User)=[^;]*", "User ID=" + user), "(?i)(Password|Pwd)=[^;]*", "Password=member-test-pw");
                UUID agent = UUID.Random(), group = UUID.Random();
                Join(group, agent);

                Assert.That(new GroupMembership(narrow).IsMember(agent, group), Is.True, "one table, SELECT only: no password, no other table");
                Assert.That(new GroupMembership(narrow).IsMember(UUID.Random(), group), Is.False);
            }
            finally
            {
                Sql("DROP USER IF EXISTS '" + user + "'@'%'");
            }
        }

        [Test]
        public void TheQueryIsAPointLookupOnThePrimaryKeySoNoIndexIsAdded()
        {
            // A few thousand rows, so the optimizer has a reason to choose.
            using (MySqlConnection connection = new MySqlConnection(Core))
            {
                connection.Open();
                foreach (string statement in new[]
                {
                    "SET SESSION cte_max_recursion_depth = 100000",
                    "INSERT INTO osgroupmembership (GroupID, AgentID, SelectedRoleID, Contribution, ListInProfile, AcceptNotices) WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 3000) SELECT UUID(), UUID(), '" + s_marker + "', 0, 1, 1 FROM n",
                    "ANALYZE TABLE osgroupmembership",
                })
                {
                    using (MySqlCommand command = new MySqlCommand(statement, connection))
                        command.ExecuteNonQuery();
                }
            }

            try
            {
                UUID agent = UUID.Random(), group = UUID.Random();
                Join(group, agent);   // the row exists, so the plan is a read of it and not "no matching row"
                using (MySqlConnection connection = new MySqlConnection(Core))
                {
                    connection.Open();
                    using (MySqlCommand explain = new MySqlCommand("EXPLAIN " + GroupMembership.Query.Replace("?g", "'" + group + "'").Replace("?a", "'" + agent + "'"), connection))
                    using (MySqlDataReader reader = explain.ExecuteReader())
                    {
                        Assert.That(reader.Read(), Is.True);
                        string plan = string.Join(", ", Enumerable.Range(0, reader.FieldCount).Select(i => reader.GetName(i) + "=" + (reader.IsDBNull(i) ? "NULL" : Convert.ToString(reader.GetValue(i)))));
                        TestContext.Out.WriteLine("EXPLAIN " + GroupMembership.Query + "\n  " + plan);
                        Assert.That(Convert.ToString(reader["type"]), Is.EqualTo("const"), plan);
                        Assert.That(Convert.ToString(reader["key"]), Is.EqualTo("PRIMARY"), plan);
                        Assert.That(Convert.ToString(reader["rows"]), Is.EqualTo("1"), plan);
                    }
                }
                Leave(group, agent);
            }
            finally
            {
                Sql("DELETE FROM osgroupmembership WHERE SelectedRoleID = '" + s_marker + "'");
            }
        }
    }
}
