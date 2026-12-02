using System;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// Decision 12 of brief 42: convert the database first, with the grid stopped, then start the new software. These tests assert
    /// what an OLD region (its connection says utf8; a raw session with SET NAMES utf8 stands for it) does against a CONVERTED
    /// database, including the one path that loses data, so the documentation (docs/database.md, "Upgrading, and what happens
    /// when software and database do not match") says what is true. They document the failure; they do not hide it. The new
    /// software against an unconverted database is EmojiRoundTripTests.ANewRegionOnAnUnconvertedDatabase...; the toolkit's sessions
    /// are ToolkitStatementsOnConvertedTablesTests.
    /// </summary>
    [TestFixture]
    public class RollingUpgradeTests
    {
        private const string Emoji = "x\U0001F600y";

        private static MySqlConnection Open(string names, string sqlMode)
        {
            MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString);
            connection.Open();
            Run(connection, names);
            Run(connection, "SET SESSION sql_mode = '" + sqlMode + "'");
            return connection;
        }

        private static void Run(MySqlConnection connection, string sql, params (string Name, object Value)[] parameters)
        {
            using (MySqlCommand command = new MySqlCommand(sql, connection))
            {
                foreach (var parameter in parameters)
                    command.Parameters.AddWithValue(parameter.Name, parameter.Value);
                command.ExecuteNonQuery();
            }
        }

        private static string Scalar(MySqlConnection connection, string sql, params (string Name, object Value)[] parameters)
        {
            using (MySqlCommand command = new MySqlCommand(sql, connection))
            {
                foreach (var parameter in parameters)
                    command.Parameters.AddWithValue(parameter.Name, parameter.Value);
                return Convert.ToString(command.ExecuteScalar());
            }
        }

        private const string Old = "SET NAMES utf8";
        private const string New = "SET NAMES utf8mb4 COLLATE utf8mb4_unicode_520_ci";

        [Test]
        public void AnOldRegionReadsAndWritesTextThatFitsThreeBytesAsBefore()
        {
            string id = Guid.NewGuid().ToString();
            string text = "café straße Ж";
            using (MySqlConnection old = Open(Old, ""))
            {
                Run(old, "INSERT INTO usernotes (useruuid, targetuuid, notes) VALUES (@u, @u, @n)", ("@u", id), ("@n", text));
                try
                {
                    Assert.That(Scalar(old, "SELECT notes FROM usernotes WHERE useruuid = @u", ("@u", id)), Is.EqualTo(text));
                    Run(old, "UPDATE usernotes SET notes = @n WHERE useruuid = @u", ("@u", id), ("@n", text + "!"));
                    Assert.That(Scalar(old, "SELECT notes FROM usernotes WHERE useruuid = @u", ("@u", id)), Is.EqualTo(text + "!"));
                }
                finally
                {
                    Run(old, "DELETE FROM usernotes WHERE useruuid = @u", ("@u", id));
                }
            }
        }

        [Test]
        public void AnOldRegionReadsAnEmojiAsAQuestionMarkAndWritesTheQuestionMarkBackOverItWhenItSavesTheRow()
        {
            // The one path that loses data (loose sql_mode, which is what the grids run): only a row that already holds an emoji.
            string id = Guid.NewGuid().ToString();
            using (MySqlConnection current = Open(New, ""))
            using (MySqlConnection old = Open(Old, ""))
            {
                Run(current, "INSERT INTO usernotes (useruuid, targetuuid, notes) VALUES (@u, @u, @n)", ("@u", id), ("@n", Emoji));
                try
                {
                    string read = Scalar(old, "SELECT notes FROM usernotes WHERE useruuid = @u", ("@u", id));
                    Assert.That(read, Is.EqualTo("x?y"), "the old region sees a question mark, without an error");

                    // a rename or a description edit: it saves the row with what it read
                    Run(old, "UPDATE usernotes SET notes = @n WHERE useruuid = @u", ("@u", id), ("@n", read));

                    Assert.That(Scalar(current, "SELECT notes FROM usernotes WHERE useruuid = @u", ("@u", id)), Is.EqualTo("x?y"), "the emoji is gone");
                }
                finally
                {
                    Run(current, "DELETE FROM usernotes WHERE useruuid = @u", ("@u", id));
                }
            }
        }

        [Test]
        public void AnEmojiAnOldRegionIsSentIsStoredAsFourQuestionMarksInALooseSqlMode()
        {
            // Not cut at the emoji, as against a three-byte column: four question marks, one for each byte, silently.
            string id = Guid.NewGuid().ToString();
            using (MySqlConnection old = Open(Old, ""))
            {
                Run(old, "INSERT INTO usernotes (useruuid, targetuuid, notes) VALUES (@u, @u, @n)", ("@u", id), ("@n", Emoji));
                try
                {
                    Assert.That(Scalar(old, "SELECT notes FROM usernotes WHERE useruuid = @u", ("@u", id)), Is.EqualTo("x????y"));
                }
                finally
                {
                    Run(old, "DELETE FROM usernotes WHERE useruuid = @u", ("@u", id));
                }
            }
        }

        [Test]
        public void AnEmojiAnOldRegionIsSentIsRefusedWithError1366InAStrictSqlMode()
        {
            string id = Guid.NewGuid().ToString();
            using (MySqlConnection old = Open(Old, "STRICT_TRANS_TABLES"))
            {
                MySqlException refused = Assert.Throws<MySqlException>(() =>
                    Run(old, "INSERT INTO usernotes (useruuid, targetuuid, notes) VALUES (@u, @u, @n)", ("@u", id), ("@n", Emoji)));

                Assert.That(refused.Number, Is.EqualTo(1366));
            }
        }
    }
}
