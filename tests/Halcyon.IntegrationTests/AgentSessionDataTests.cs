using System;
using System.Reflection;
using Halcyon.Data;
using Halcyon.Data.MySQL;
using Halcyon.Data.SimpleDB;
using Halcyon.Framework;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The two statements the user server's held-session calls use (ADR 0048 point 6, A8 stage 4 review), against the real MySQL: a strict read of the agent's row that tells "no row" from "could not read", and the
    /// conditional update that ends a session only while it is still the agent's current one (<c>UPDATE agents SET agentOnline = 0, logoutTime = ? WHERE UUID = ? AND sessionID = ?</c>), which a new login's row survives.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class AgentSessionDataTests
    {
        private MySQLUserData m_users;

        [OneTimeSetUp]
        public void SetUp()
        {
            m_users = new MySQLUserData();
            m_users.Initialize(HalcyonDatabase.CoreConnectionString);
        }

        private UserAgentData NewSession(UUID agent, bool online = true)
        {
            UserAgentData row = new UserAgentData
            {
                ProfileID = agent,
                SessionID = UUID.Random(),
                SecureSessionID = UUID.Random(),
                AgentIP = "10.1.2.3",
                AgentPort = 9000,
                AgentOnline = online,
                LoginTime = 1700000000,
                LogoutTime = 0,
                Region = UUID.Random(),
                Handle = 1099511628032000UL,
                Position = new Vector3(1f, 2f, 3f),
                LookAt = new Vector3(0f, 1f, 0f),
            };
            m_users.AddNewUserAgent(row);
            return row;
        }

        private static (DateTime? Logout, long Rows) LoginHistory(UUID session)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("SELECT logout_time FROM LoginHistory WHERE session_id = @s", connection))
                {
                    command.Parameters.AddWithValue("@s", session.ToString());
                    using (MySqlDataReader reader = command.ExecuteReader())
                    {
                        if (!reader.Read())
                            return (null, 0);
                        return (reader.IsDBNull(0) ? (DateTime?)null : reader.GetDateTime(0), 1);
                    }
                }
            }
        }

        private static (Guid? LastRegion, DateTime? Logout) HistoryOf(UUID session)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("SELECT last_region, logout_time FROM LoginHistory WHERE session_id = @s", connection))
                {
                    command.Parameters.AddWithValue("@s", session.ToString());
                    using (MySqlDataReader reader = command.ExecuteReader())
                    {
                        Assert.That(reader.Read(), Is.True, "the session has a login history row");
                        return (reader.IsDBNull(0) ? (Guid?)null : reader.GetGuid(0), reader.IsDBNull(1) ? (DateTime?)null : reader.GetDateTime(1));
                    }
                }
            }
        }

        [Test]
        public void ARowThatExistsIsReadAndAMissingOneIsNullNotAnError()
        {
            UserAgentData row = NewSession(UUID.Random());

            UserAgentData read = m_users.ReadAgentByUUID(row.ProfileID);

            Assert.That(read, Is.Not.Null);
            Assert.That(read.SessionID, Is.EqualTo(row.SessionID));
            Assert.That(read.SecureSessionID, Is.EqualTo(row.SecureSessionID));
            Assert.That(read.AgentOnline, Is.True);
            Assert.That(m_users.ReadAgentByUUID(UUID.Random()), Is.Null, "no row is null");
        }

        [Test]
        public void AReadThatCannotBeMadeThrowsWhereTheOrdinaryReadSwallowsItAndReturnsNull()
        {
            // a data layer whose database goes away after it started: its connection factory now points at a port nobody listens on
            MySQLUserData broken = new MySQLUserData();
            broken.Initialize(HalcyonDatabase.CoreConnectionString);
            typeof(MySQLUserData).GetField("_connFactory", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(broken, new ConnectionFactory("MySQL", "Server=127.0.0.1;Port=1;Database=none;User ID=none;Password=none;Connection Timeout=2;"));
            UUID agent = UUID.Random();

            Assert.That(broken.GetAgentByUUID(agent), Is.Null, "the ordinary read is as it was: an error is logged and null comes back");
            Assert.That(() => broken.ReadAgentByUUID(agent), Throws.Exception, "the strict read is never taken for 'no row'");
            Assert.That(() => broken.EndAgentSession(agent, UUID.Random(), 1700000100), Throws.Exception, "a statement that could not run is not 'no row matched'");
        }

        [Test]
        public void TheCurrentSessionIsMarkedOfflineWithTheLogoutTimeAndNothingElseOfTheRowChanges()
        {
            UserAgentData row = NewSession(UUID.Random());

            Assert.That(m_users.EndAgentSession(row.ProfileID, row.SessionID, 1700000123), Is.True);

            UserAgentData read = m_users.ReadAgentByUUID(row.ProfileID);
            Assert.That(read.AgentOnline, Is.False);
            Assert.That(read.LogoutTime, Is.EqualTo(1700000123));
            Assert.That(read.SessionID, Is.EqualTo(row.SessionID));
            Assert.That(read.SecureSessionID, Is.EqualTo(row.SecureSessionID));
            Assert.That(read.AgentIP, Is.EqualTo("10.1.2.3"));
            Assert.That(read.AgentPort, Is.EqualTo(9000u));
            Assert.That(read.LoginTime, Is.EqualTo(1700000000));
            Assert.That(read.Region, Is.EqualTo(row.Region));
            Assert.That(read.Handle, Is.EqualTo(row.Handle));
            Assert.That(LoginHistory(row.SessionID).Logout, Is.Not.Null, "the login history records the logout, as AddUserAgent did");
        }

        [Test]
        public void ANewLoginsSessionIsNeverEndedByTheOldSessionsEnd()
        {
            UUID agent = UUID.Random();
            UserAgentData old = NewSession(agent);
            UserAgentData newer = NewSession(agent);   // the login replaced the row

            Assert.That(m_users.EndAgentSession(agent, old.SessionID, 1700000123), Is.False, "no row matched: the old session is not the current one");

            UserAgentData read = m_users.ReadAgentByUUID(agent);
            Assert.That(read.SessionID, Is.EqualTo(newer.SessionID));
            Assert.That(read.AgentOnline, Is.True, "the new session is still online");
            Assert.That(read.LogoutTime, Is.EqualTo(0));
        }

        [Test]
        public void AnAgentWithNoRowMatchesNothing()
        {
            Assert.That(m_users.EndAgentSession(UUID.Random(), UUID.Random(), 1700000123), Is.False);
        }

        [Test]
        public void EndingASessionThatIsAlreadyOfflineAtTheSameSecondStillMatches()
        {
            UserAgentData row = NewSession(UUID.Random());
            Assert.That(m_users.EndAgentSession(row.ProfileID, row.SessionID, 1700000123), Is.True);

            Assert.That(m_users.EndAgentSession(row.ProfileID, row.SessionID, 1700000123), Is.True, "a row that matched and had nothing to change is a match, not 'stale'");
        }

        // ---- the log-off from a region: the same statement, with where the agent was ----

        [Test]
        public void ALogOffWritesWhereTheAgentWasInTheSameStatementAndNothingElseOfTheRowChanges()
        {
            UserAgentData row = NewSession(UUID.Random());
            UUID region = UUID.Random();
            AgentLogoffPlace place = new AgentLogoffPlace { Region = region, Handle = 1099511629056000UL, Position = new Vector3(1.5f, -2.25f, 30.125f), LookAt = new Vector3(0f, -1f, 0.5f) };

            Assert.That(m_users.EndAgentSession(row.ProfileID, row.SessionID, 1700000200, place), Is.True);

            UserAgentData read = m_users.ReadAgentByUUID(row.ProfileID);
            Assert.That(read.AgentOnline, Is.False);
            Assert.That(read.LogoutTime, Is.EqualTo(1700000200));
            Assert.That(read.Region, Is.EqualTo(region));
            Assert.That(read.Handle, Is.EqualTo(1099511629056000UL));
            Assert.That(read.Position, Is.EqualTo(new Vector3(1.5f, -2.25f, 30.125f)));
            Assert.That(read.LookAt, Is.EqualTo(new Vector3(0f, -1f, 0.5f)));
            Assert.That(read.SessionID, Is.EqualTo(row.SessionID));
            Assert.That(read.SecureSessionID, Is.EqualTo(row.SecureSessionID));
            Assert.That(read.AgentIP, Is.EqualTo("10.1.2.3"));
            Assert.That(read.AgentPort, Is.EqualTo(9000u));
            Assert.That(read.LoginTime, Is.EqualTo(1700000000));
            (Guid? lastRegion, DateTime? logout) = HistoryOf(row.SessionID);
            Assert.That(lastRegion, Is.EqualTo(region.Guid), "the login history's last region is where the agent was");
            Assert.That(logout, Is.Not.Null);
        }

        [Test]
        public void APlaceWithNoRegionIdOrPositionKeepsTheStoredColumns()
        {
            UserAgentData row = NewSession(UUID.Random());
            AgentLogoffPlace place = new AgentLogoffPlace { Region = UUID.Zero, Handle = 1099511629056000UL };

            Assert.That(m_users.EndAgentSession(row.ProfileID, row.SessionID, 1700000200, place), Is.True);

            UserAgentData read = m_users.ReadAgentByUUID(row.ProfileID);
            Assert.That(read.AgentOnline, Is.False);
            Assert.That(read.Region, Is.EqualTo(row.Region), "a region that did not say its id leaves the stored one");
            Assert.That(read.Handle, Is.EqualTo(1099511629056000UL));
            Assert.That(read.Position, Is.EqualTo(row.Position));
            Assert.That(read.LookAt, Is.EqualTo(row.LookAt));
            Assert.That(HistoryOf(row.SessionID).LastRegion, Is.EqualTo(row.Region.Guid));
        }

        [Test]
        public void ALogOffOfAnOldSessionWithAPlaceChangesNothingOfTheNewSessionsRow()
        {
            UUID agent = UUID.Random();
            UserAgentData old = NewSession(agent);
            UserAgentData newer = NewSession(agent);
            AgentLogoffPlace place = new AgentLogoffPlace { Region = UUID.Random(), Handle = 5, Position = new Vector3(9f, 9f, 9f), LookAt = new Vector3(1f, 0f, 0f) };

            Assert.That(m_users.EndAgentSession(agent, old.SessionID, 1700000200, place), Is.False);

            UserAgentData read = m_users.ReadAgentByUUID(agent);
            Assert.That(read.SessionID, Is.EqualTo(newer.SessionID));
            Assert.That(read.AgentOnline, Is.True);
            Assert.That(read.LogoutTime, Is.EqualTo(0));
            Assert.That(read.Region, Is.EqualTo(newer.Region));
            Assert.That(read.Handle, Is.EqualTo(newer.Handle));
            Assert.That(read.Position, Is.EqualTo(newer.Position));
        }

        [Test]
        public void AStatementWithAPlaceThatCannotBeRunThrows()
        {
            MySQLUserData broken = new MySQLUserData();
            broken.Initialize(HalcyonDatabase.CoreConnectionString);
            typeof(MySQLUserData).GetField("_connFactory", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(broken, new ConnectionFactory("MySQL", "Server=127.0.0.1;Port=1;Database=none;User ID=none;Password=none;Connection Timeout=2;"));

            Assert.That(() => broken.EndAgentSession(UUID.Random(), UUID.Random(), 1700000100, new AgentLogoffPlace { Handle = 1 }), Throws.Exception);
        }
    }
}
