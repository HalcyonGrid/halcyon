using System;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The website toolkit's connection says nothing about a character set (its connection strings have none and its data layer
    /// is an older MySql.Data), so it talks in whatever the server offers: three-byte utf8, latin1, or the server's default utf8mb4.
    /// These run the statements the canaries already hold (users, offlines, economy_transaction with its trigger, inventoryfolders,
    /// events) through each kind of session against the columns that became utf8mb4 (brief 42): accented text comes back identical
    /// to the session that wrote it, nothing throws, and an emoji written by another session is read as a question mark by a session
    /// that cannot say it. The statements are not the canaries (those stay unchanged and run on the default session): this is the
    /// regression net for the sessions the canaries do not use.
    /// </summary>
    [TestFixture]
    public class ToolkitStatementsOnConvertedTablesTests
    {
        private const string Accents = "café straße Ж";
        private const string Emoji = "x\U0001F600y";

        private static readonly string[] s_sessions =
        {
            "SET NAMES utf8",
            "SET NAMES latin1",
            "SET NAMES utf8mb4",
        };

        private static MySqlConnection Open(string session)
        {
            MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString);
            connection.Open();
            Run(connection, session, null);
            return connection;
        }

        private static void Run(MySqlConnection connection, string sql, params (string Name, object Value)[] parameters)
        {
            using (MySqlCommand command = new MySqlCommand(sql, connection))
            {
                foreach (var parameter in parameters ?? new (string, object)[0])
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

        [TestCaseSource(nameof(s_sessions))]
        public void TheRegistrationInsertKeepsAccentedProfileTextForTheSessionThatWroteIt(string session)
        {
            string id = Guid.NewGuid().ToString();
            using (MySqlConnection connection = Open(session))
            {
                Run(connection,
                    "INSERT INTO users (UUID,username,lastname,passwordHash,passwordSalt,created,lastLogin,profileAboutText,profileFirstText) VALUES (@id,'Toolkit',@last,'h','',1,1,@about,@first)",
                    ("@id", id), ("@last", "T" + id.Substring(0, 8)), ("@about", Accents), ("@first", Accents));
                try
                {
                    Assert.That(Scalar(connection, "SELECT profileAboutText FROM users WHERE UUID = @id", ("@id", id)), Is.EqualTo(Accents));
                    Assert.That(Scalar(connection, "SELECT profileFirstText FROM users WHERE UUID = @id", ("@id", id)), Is.EqualTo(Accents));
                }
                finally
                {
                    Run(connection, "DELETE FROM users WHERE UUID = @id", ("@id", id));
                }
            }
        }

        [TestCaseSource(nameof(s_sessions))]
        public void TheOfflinePageInsertKeepsAccentedTextForTheSessionThatWroteIt(string session)
        {
            string id = Guid.NewGuid().ToString();
            using (MySqlConnection connection = Open(session))
            {
                Run(connection,
                    "INSERT INTO offlines (fromAgentId, fromAgentName, toAgentId, dialogVal, fromGroupVal, offlineMessage, messageId, xPos, yPos, zPos, binaryBucket, parentEstateId, regionId, messageTimestamp, offlineVal) " +
                    "VALUES (@id, @name, @to, 32, 'true', @message, @id, '1', '2', '3', 'AAAA', 1, @region, 1700000000, 1)",
                    ("@id", id), ("@name", Accents), ("@to", Guid.NewGuid().ToString()), ("@message", "Subject|" + Accents), ("@region", Guid.NewGuid().ToString()));
                try
                {
                    Assert.That(Scalar(connection, "SELECT fromAgentName FROM offlines WHERE fromAgentId = @id", ("@id", id)), Is.EqualTo(Accents));
                    Assert.That(Scalar(connection, "SELECT offlineMessage FROM offlines WHERE fromAgentId = @id", ("@id", id)), Is.EqualTo("Subject|" + Accents));
                }
                finally
                {
                    Run(connection, "DELETE FROM offlines WHERE fromAgentId = @id", ("@id", id));
                }
            }
        }

        [TestCaseSource(nameof(s_sessions))]
        public void ThePaymentInsertKeepsAccentedTextAndTheTriggerStillRuns(string session)
        {
            string avatar = Guid.NewGuid().ToString();
            using (MySqlConnection connection = Open(session))
            {
                Run(connection,
                    "INSERT INTO economy_transaction (sourceAvatarID,destAvatarID,transactionAmount,transactionType,transactionDescription,timeOccurred) " +
                    "VALUES ('00000000-0000-0000-0000-000000000000',@a,250,5001,@d,UNIX_TIMESTAMP(NOW()))",
                    ("@a", avatar), ("@d", "Buy$ " + Accents));
                try
                {
                    Assert.That(Scalar(connection, "SELECT transactionDescription FROM economy_transaction WHERE destAvatarID = @a", ("@a", avatar)), Is.EqualTo("Buy$ " + Accents));
                    Assert.That(Scalar(connection, "SELECT total FROM economy_totals WHERE user_id = @a", ("@a", avatar)), Is.EqualTo("250"), "the trigger ran");
                }
                finally
                {
                    Run(connection, "DELETE FROM economy_transaction WHERE destAvatarID = @a", ("@a", avatar));
                    Run(connection, "DELETE FROM economy_totals WHERE user_id = @a", ("@a", avatar));
                }
            }
        }

        [TestCaseSource(nameof(s_sessions))]
        public void TheStartingFolderInsertKeepsAccentedNamesForTheSessionThatWroteIt(string session)
        {
            string folder = Guid.NewGuid().ToString();
            using (MySqlConnection connection = Open(session))
            {
                Run(connection, "INSERT INTO inventoryfolders (folderName,type,version,folderID,agentID,parentFolderID) VALUES (@n,8,13,@f,@a,'00000000-0000-0000-0000-000000000000')",
                    ("@n", Accents), ("@f", folder), ("@a", Guid.NewGuid().ToString()));
                try
                {
                    Assert.That(Scalar(connection, "SELECT folderName FROM inventoryfolders WHERE folderID = @f", ("@f", folder)), Is.EqualTo(Accents));
                }
                finally
                {
                    Run(connection, "DELETE FROM inventoryfolders WHERE folderID = @f", ("@f", folder));
                }
            }
        }

        [TestCaseSource(nameof(s_sessions))]
        public void TheEventInsertKeepsAccentedTextForTheSessionThatWroteIt(string session)
        {
            int eventId = 2000000000 + Math.Abs(Guid.NewGuid().GetHashCode() % 100000000);
            using (MySqlConnection connection = Open(session))
            {
                Run(connection,
                    "INSERT INTO events (owneruuid,name,eventid,creatoruuid,category,description,dateUTC,duration,covercharge,coveramount,simname,globalPos,eventflags,mature) " +
                    "VALUES (@o,@n,@e,@o,0,@d,1700000000,60,0,0,'Sim','<1,2,3>',0,'false')",
                    ("@o", Guid.NewGuid().ToString()), ("@n", Accents), ("@e", eventId), ("@d", Accents));
                try
                {
                    Assert.That(Scalar(connection, "SELECT name FROM events WHERE eventid = @e", ("@e", eventId)), Is.EqualTo(Accents));
                    Assert.That(Scalar(connection, "SELECT description FROM events WHERE eventid = @e", ("@e", eventId)), Is.EqualTo(Accents));
                }
                finally
                {
                    Run(connection, "DELETE FROM events WHERE eventid = @e", ("@e", eventId));
                }
            }
        }

        [TestCase("SET NAMES utf8")]
        [TestCase("SET NAMES latin1")]
        public void AnEmojiStoredByTheSimulatorIsReadAsAQuestionMarkByASessionThatCannotSayItAndNothingThrows(string session)
        {
            string id = Guid.NewGuid().ToString();
            using (MySqlConnection writer = Open("SET NAMES utf8mb4 COLLATE utf8mb4_unicode_520_ci"))
            {
                Run(writer, "INSERT INTO usernotes (useruuid, targetuuid, notes) VALUES (@u, @t, @n)", ("@u", id), ("@t", id), ("@n", Emoji));
                try
                {
                    Assert.That(Scalar(writer, "SELECT notes FROM usernotes WHERE useruuid = @u", ("@u", id)), Is.EqualTo(Emoji), "the premise: the column holds the emoji");

                    using (MySqlConnection toolkit = Open(session))
                        Assert.That(Scalar(toolkit, "SELECT notes FROM usernotes WHERE useruuid = @u", ("@u", id)), Is.EqualTo("x?y"));
                }
                finally
                {
                    Run(writer, "DELETE FROM usernotes WHERE useruuid = @u", ("@u", id));
                }
            }
        }

        [Test]
        public void AnEmojiTheToolkitsThreeByteSessionSendsIsNotAnError()
        {
            // Decision 12(c): what it stores for it is its own business (the bytes are not a three-byte sequence); the write does not
            // fail and the text around it is kept.
            string id = Guid.NewGuid().ToString();
            using (MySqlConnection toolkit = Open("SET NAMES utf8"))
            {
                Run(toolkit, "INSERT INTO usernotes (useruuid, targetuuid, notes) VALUES (@u, @t, @n)", ("@u", id), ("@t", id), ("@n", Emoji));
                try
                {
                    string stored = Scalar(toolkit, "SELECT notes FROM usernotes WHERE useruuid = @u", ("@u", id));
                    Assert.That(stored, Is.EqualTo("x????y"), "an emoji a utf8-labelled session sends is stored as four question marks (the same mechanism as an old region)");
                }
                finally
                {
                    Run(toolkit, "DELETE FROM usernotes WHERE useruuid = @u", ("@u", id));
                }
            }
        }
    }
}
