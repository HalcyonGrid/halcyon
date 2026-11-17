using System;
using System.Collections.Generic;
using MySqlConnector;
using NUnit.Framework;
using OpenSim.Data.MySQL;

namespace Halcyon.IntegrationTests
{
    /// <summary>The user data layer's reads and writes of the <c>gridsettings</c> rows (brief 35 stage 4), against the real MySQL the integration tests share.</summary>
    [TestFixture]
    [Category("Integration")]
    public class MySQLGridSettingsTests
    {
        private MySQLGridSettings m_settings;

        [SetUp]
        public void CleanTheRows()
        {
            m_settings = new MySQLGridSettings(HalcyonDatabase.CoreConnectionString);
            Sql("DELETE FROM gridsettings");
        }

        [TearDown]
        public void LeaveNoRows()
        {
            Sql("DELETE FROM gridsettings");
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

        private static string Scalar(string sql)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                    return Convert.ToString(command.ExecuteScalar());
            }
        }

        [Test]
        public void NoRowsIsAnEmptyAnswerNotAnError()
        {
            Assert.That(m_settings.Get(GridSettingNames.LoginLevel, GridSettingNames.LoginMotd), Is.Empty);
        }

        [Test]
        public void TwoRowsAreWrittenInOneStatementAndReadBackTogether()
        {
            m_settings.Set(new Dictionary<string, string> { { GridSettingNames.LoginLevel, "100" }, { GridSettingNames.LoginMotd, "Closed for maintenance" } });

            IReadOnlyDictionary<string, string> read = m_settings.Get(GridSettingNames.LoginLevel, GridSettingNames.LoginMotd);

            Assert.That(read, Has.Count.EqualTo(2));
            Assert.That(read[GridSettingNames.LoginLevel], Is.EqualTo("100"));
            Assert.That(read[GridSettingNames.LoginMotd], Is.EqualTo("Closed for maintenance"));
        }

        [Test]
        public void AWriteReplacesTheRowAndLeavesTheOtherAlone()
        {
            m_settings.Set(new Dictionary<string, string> { { GridSettingNames.LoginLevel, "100" }, { GridSettingNames.LoginMotd, "first" } });

            m_settings.Set(new Dictionary<string, string> { { GridSettingNames.LoginLevel, "0" } });

            IReadOnlyDictionary<string, string> read = m_settings.Get(GridSettingNames.LoginLevel, GridSettingNames.LoginMotd);
            Assert.That(read[GridSettingNames.LoginLevel], Is.EqualTo("0"));
            Assert.That(read[GridSettingNames.LoginMotd], Is.EqualTo("first"));
            Assert.That(Scalar("SELECT COUNT(*) FROM gridsettings"), Is.EqualTo("2"), "one row for each name, however many writes");
        }

        [Test]
        public void TheUpdateTimeIsTheDatabasesClock()
        {
            m_settings.Set(new Dictionary<string, string> { { GridSettingNames.LoginLevel, "100" } });

            long updated = long.Parse(Scalar("SELECT updated FROM gridsettings WHERE name = 'login_level'"));
            long now = long.Parse(Scalar("SELECT UNIX_TIMESTAMP()"));

            Assert.That(now - updated, Is.InRange(0, 5), "every copy reads one clock");
        }

        [Test]
        public void ATextWithEverythingInItRoundTripsAndAnEmptyOneIsStored()
        {
            string text = "Ünïcode ✓ 😀 \"quotes\" 'single' \\ backslash ; semicolon -- not a comment";
            m_settings.Set(new Dictionary<string, string> { { GridSettingNames.LoginMotd, text } });
            Assert.That(m_settings.Get(GridSettingNames.LoginMotd)[GridSettingNames.LoginMotd], Is.EqualTo(text), "four-byte characters survive: the column is utf8mb4");

            m_settings.Set(new Dictionary<string, string> { { GridSettingNames.LoginMotd, "" } });
            Assert.That(m_settings.Get(GridSettingNames.LoginMotd)[GridSettingNames.LoginMotd], Is.EqualTo(""));
        }

        [Test]
        public void ALongMessageFitsAndNamesOtherThanTheKnownOnesAreRefused()
        {
            string longest = new string('é', 2048);
            m_settings.Set(new Dictionary<string, string> { { GridSettingNames.LoginMotd, longest } });
            Assert.That(m_settings.Get(GridSettingNames.LoginMotd)[GridSettingNames.LoginMotd], Is.EqualTo(longest));

            Assert.Throws<ArgumentException>(() => m_settings.Set(new Dictionary<string, string> { { "anything_else", "x" } }));
            Assert.Throws<ArgumentException>(() => m_settings.Get("anything_else"));
            Assert.Throws<ArgumentException>(() => m_settings.Set(new Dictionary<string, string>()));
            Assert.Throws<ArgumentException>(() => m_settings.Set(new Dictionary<string, string> { { GridSettingNames.LoginMotd, null } }));
        }

        [TestCase("LOGIN_LEVEL")]
        [TestCase("Login_Level")]
        [TestCase("login_level ")]
        [TestCase("LOGIN_LEVEL   ")]
        public void ARowWrittenByHandWithAnotherCaseOrTrailingSpacesIsTheSameSettingBecauseTheColumnsCollationSaysSo(string name)
        {
            // The column is utf8mb4_unicode_520_ci with PAD SPACE: the query matches such a row, so the answer must be keyed by the name that was asked for. Keyed by the stored
            // name it was lost, the level read as "no row", and a closed grid stayed open.
            Sql("INSERT INTO gridsettings (name, value, updated) VALUES ('" + name + "', '100', UNIX_TIMESTAMP())");

            IReadOnlyDictionary<string, string> read = m_settings.Get(GridSettingNames.LoginLevel, GridSettingNames.LoginMotd);

            Assert.That(read, Has.Count.EqualTo(1));
            Assert.That(read[GridSettingNames.LoginLevel], Is.EqualTo("100"));
        }

        [Test]
        public void AWriteReplacesTheMisCasedRowAndDoesNotMakeASecond()
        {
            Sql("INSERT INTO gridsettings (name, value, updated) VALUES ('LOGIN_LEVEL', '100', UNIX_TIMESTAMP())");

            m_settings.Set(new Dictionary<string, string> { { GridSettingNames.LoginLevel, "0" } });

            Assert.That(Scalar("SELECT COUNT(*) FROM gridsettings"), Is.EqualTo("1"));
            Assert.That(m_settings.Get(GridSettingNames.LoginLevel)[GridSettingNames.LoginLevel], Is.EqualTo("0"));
        }

        [Test]
        public void ADatabaseWithoutTheTableIsTheMissingTableExceptionAndNotAnAnswer()
        {
            // A database nobody has upgraded: made on the shared server, with no tables.
            string schema = "gridsettings_missing_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            MySqlConnectionStringBuilder server = new MySqlConnectionStringBuilder(HalcyonDatabase.ServerConnectionString);
            using (MySqlConnection connection = new MySqlConnection(server.ConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("CREATE DATABASE `" + schema + "`", connection))
                    command.ExecuteNonQuery();
                try
                {
                    server.Database = schema;
                    MySQLGridSettings bare = new MySQLGridSettings(server.ConnectionString);

                    Assert.Throws<GridSettingsTableMissingException>(() => bare.Get(GridSettingNames.LoginLevel));
                    Assert.Throws<GridSettingsTableMissingException>(() => bare.Set(new Dictionary<string, string> { { GridSettingNames.LoginLevel, "1" } }));
                }
                finally
                {
                    using (MySqlCommand command = new MySqlCommand("DROP DATABASE `" + schema + "`", connection))
                        command.ExecuteNonQuery();
                }
            }
        }
    }
}
