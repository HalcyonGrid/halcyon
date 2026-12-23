using System;
using System.Globalization;
using Halcyon.Data.MySQL;
using Halcyon.IntegrationTests.OperatorTooling;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The grid's counts (ADR 0052 point 6) over the real core database: agents online, accounts but the soft-deleted, and the viewer logins of the last day, week and month from <c>LoginHistory</c>,
    /// whose <c>login_time</c> is the user server's local time. The database holds what other tests wrote, so each test reads the counts, adds rows and compares the difference.
    /// </summary>
    [TestFixture]
    public sealed class GridCountsStoreTests
    {
        private const string Zero = "00000000-0000-0000-0000-000000000000";

        private static MySQLGridCounts Open()
        {
            return new MySQLGridCounts(HalcyonDatabase.CoreConnectionString);
        }

        private static void Sql(string sql, params (string Name, object Value)[] parameters)
        {
            using MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString);
            connection.Open();
            using MySqlCommand command = new MySqlCommand(sql, connection);
            foreach ((string name, object value) in parameters)
                command.Parameters.AddWithValue(name, value);
            command.ExecuteNonQuery();
        }

        private static UUID NewAccount()
        {
            string last = WebsiteAccountTests.UniqueSurname();
            return WebsiteAccountTests.RegisterLikeTheWebsite("Cnt", last, "pw-" + last, "cnt-" + last + "@example.org");
        }

        private static void SetOnline(UUID id, bool online)
        {
            Sql("UPDATE agents SET agentOnline = @online WHERE UUID = @id", ("@online", online ? 1 : 0), ("@id", id.ToString()));
        }

        private static void Login(UUID id, TimeSpan ago)
        {
            Sql("INSERT INTO LoginHistory (session_id, user_id, login_time, logout_time, session_ip, last_region) VALUES (@session, @user, @time, NULL, '127.0.0.1', @zero)",
                ("@session", Guid.NewGuid().ToString()), ("@user", id.ToString()), ("@time", DateTime.Now - ago), ("@zero", Zero));
        }

        [Test]
        public void OnlineIsTheAgentsMarkedOnlineAndAccountsAreEveryOneButASoftDeletedOne()
        {
            MySQLGridCounts counts = Open();
            GridCounts before = counts.Read();
            Assert.That(before, Is.Not.Null);

            UUID a = NewAccount();
            UUID b = NewAccount();
            UUID blocked = NewAccount();
            UUID deleted = NewAccount();
            SetOnline(a, true);
            SetOnline(b, true);
            Sql("UPDATE users SET passwordSalt = email WHERE UUID = @id", ("@id", blocked.ToString()));
            Sql("UPDATE users SET email = @email WHERE UUID = @id", ("@email", "deleted+" + deleted.Guid.ToString("N") + "@deleted.invalid"), ("@id", deleted.ToString()));

            GridCounts after = counts.Read();

            Assert.That(after.Online - before.Online, Is.EqualTo(2), "two agents with agentOnline = 1; the others are offline");
            Assert.That(after.Accounts - before.Accounts, Is.EqualTo(3), "four new accounts, one of them soft-deleted; a blocked account counts");
        }

        [Test]
        public void AnAccountWhoseEmailIsOnlyLikeTheDeletedFormIsNotDeleted()
        {
            MySQLGridCounts counts = Open();
            GridCounts before = counts.Read();
            UUID other = NewAccount();
            UUID notDeleted = NewAccount();
            // The form is exact: this account's address names another account's id.
            Sql("UPDATE users SET email = @email WHERE UUID = @id", ("@email", "deleted+" + other.Guid.ToString("N") + "@deleted.invalid"), ("@id", notDeleted.ToString()));

            GridCounts after = counts.Read();

            Assert.That(after.Accounts - before.Accounts, Is.EqualTo(2));
        }

        [Test]
        public void LoginsAreCountedPerWindowWithDistinctResidentsFromTheLocalTimeTheWriterStores()
        {
            MySQLGridCounts counts = Open();
            GridCounts before = counts.Read();

            UUID a = NewAccount();
            UUID b = NewAccount();
            UUID c = NewAccount();
            UUID d = NewAccount();
            Login(a, TimeSpan.FromHours(1));
            Login(a, TimeSpan.FromHours(23));      // inside the day, a second login of the same resident
            Login(a, TimeSpan.FromHours(25));      // outside the day, inside the week
            Login(b, TimeSpan.FromDays(3));        // the week
            Login(c, TimeSpan.FromDays(20));       // the month
            Login(d, TimeSpan.FromDays(31));       // outside every window

            GridCounts after = counts.Read();

            Assert.That((after.Day.Logins - before.Day.Logins, after.Day.Residents - before.Day.Residents), Is.EqualTo((2, 1)), "two logins by one resident in the last 24 hours");
            Assert.That((after.Week.Logins - before.Week.Logins, after.Week.Residents - before.Week.Residents), Is.EqualTo((4, 2)), "the day, the 25 hours ago and b");
            Assert.That((after.Month.Logins - before.Month.Logins, after.Month.Residents - before.Month.Residents), Is.EqualTo((5, 3)), "and c; d is past 30 days");
        }

        [Test]
        public void ADistinctResidentIsCountedOncePerWindowEvenWhenOthersAlreadyHaveLoginsThere()
        {
            MySQLGridCounts counts = Open();
            UUID a = NewAccount();
            Login(a, TimeSpan.FromHours(2));
            GridCounts middle = counts.Read();

            Login(a, TimeSpan.FromHours(3));

            GridCounts after = counts.Read();
            Assert.That(after.Day.Logins - middle.Day.Logins, Is.EqualTo(1));
            Assert.That(after.Day.Residents - middle.Day.Residents, Is.EqualTo(0), "the same resident again adds a login and no resident");
        }

        [Test]
        public void AsOfIsWhenTheFiguresWereReadInUtcAndWholeSeconds()
        {
            DateTime now = DateTime.UtcNow;

            GridCounts counts = Open().Read();

            Assert.That(counts.AsOf.Kind, Is.EqualTo(DateTimeKind.Utc));
            Assert.That(counts.AsOf, Is.EqualTo(now).Within(TimeSpan.FromSeconds(30)));
            Assert.That(counts.AsOf.Ticks % TimeSpan.TicksPerSecond, Is.EqualTo(0));
        }

        [Test]
        public void ADatabaseThatCannotBeReadGivesNothingAndNoMessageEscapes()
        {
            MySQLGridCounts counts = new MySQLGridCounts("Server=127.0.0.1;Port=1;Database=none;Uid=none;Pwd=a-secret-password;ConnectionTimeout=1");

            Assert.That(counts.Read(), Is.Null);
        }

        [Test]
        public void TheWindowsFollowTheClockTheCountsWereGiven()
        {
            // A clock a day and a half ahead: a login 25 hours ago is then 49 hours old (out of the day and the week's first day) and one two hours ago is 38 hours old.
            UUID a = NewAccount();
            Login(a, TimeSpan.FromHours(2));
            MySQLGridCounts now = Open();
            MySQLGridCounts ahead = new MySQLGridCounts(HalcyonDatabase.CoreConnectionString, new Ahead(TimeSpan.FromHours(36)));

            GridCounts today = now.Read();
            GridCounts later = ahead.Read();

            Assert.That(later.Day.Logins, Is.LessThan(today.Day.Logins), "the login of two hours ago is out of the last 24 hours, as seen 36 hours later");
            Assert.That(later.Week.Logins, Is.GreaterThanOrEqualTo(1));
            Assert.That((later.AsOf - today.AsOf).TotalHours, Is.EqualTo(36).Within(0.1));
        }

        private sealed class Ahead : TimeProvider
        {
            private readonly TimeSpan m_by;

            public Ahead(TimeSpan by)
            {
                m_by = by;
            }

            public override DateTimeOffset GetUtcNow()
            {
                return DateTimeOffset.UtcNow + m_by;
            }
        }
    }
}
