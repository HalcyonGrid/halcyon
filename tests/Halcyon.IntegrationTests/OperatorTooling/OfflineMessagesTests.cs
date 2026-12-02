using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.OfflineMessages;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.OperatorTooling
{
    /// <summary>
    /// The <c>offlines</c> table, which the website toolkit's offline page writes: it inserts the offline message's
    /// <c>binaryBucket</c> (base64 text) verbatim as a quoted string and reads the column back as text (brief 33).
    /// A canary: the column has to take a group notice's whole bucket, which the first release's varchar(45) did not.
    /// </summary>
    [TestFixture]
    public class OfflineMessagesTests
    {
        // A group notice's offline bucket: FF 00 00 00, the notice id, then the IM bucket (flag, type, group id, a space, a
        // 63-letter attachment name and a NUL): 103 bytes, 140 characters of base64.
        private static string GroupNoticeBucket()
        {
            byte[] bucket = new byte[103];
            bucket[0] = 0xFF;
            Guid.NewGuid().ToByteArray().CopyTo(bucket, 4);
            bucket[20] = 1;
            bucket[21] = 7;
            Guid.NewGuid().ToByteArray().CopyTo(bucket, 22);
            bucket[38] = (byte)' ';
            for (int i = 39; i < 102; i++)
                bucket[i] = (byte)('a' + (i % 26));
            return Convert.ToBase64String(bucket);
        }

        [Test]
        public void TheOfflinePageCanStoreAndReadBackAWholeGroupNoticeBucketAsText()
        {
            string id = Guid.NewGuid().ToString();
            string bucket = GroupNoticeBucket();
            Assert.That(bucket.Length, Is.EqualTo(140));

            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand insert = new MySqlCommand(
                    "INSERT INTO offlines (fromAgentId, fromAgentName, toAgentId, dialogVal, fromGroupVal, offlineMessage, messageId, xPos, yPos, zPos, binaryBucket, parentEstateId, regionId, messageTimestamp, offlineVal) " +
                    "VALUES ('" + id + "', 'Sender Name', '" + Guid.NewGuid() + "', 32, 'true', 'Subject|Body', '" + id + "', '128', '128', '23', '" + bucket + "', 1, '" + Guid.NewGuid() + "', 1700000000, 1)", connection))
                {
                    Assert.That(insert.ExecuteNonQuery(), Is.EqualTo(1));
                }

                using (MySqlCommand select = new MySqlCommand("SELECT binaryBucket FROM offlines WHERE fromAgentId = '" + id + "'", connection))
                {
                    Assert.That(select.ExecuteScalar(), Is.EqualTo(bucket));
                }

                new MySqlCommand("DELETE FROM offlines WHERE fromAgentId = '" + id + "'", connection).ExecuteNonQuery();
            }
        }

        // Brief 37 stage 2: the built-in service extends this table (core upgrade 6), and the page keeps working against it.

        /// <summary>
        /// The toolkit's own connection: MySQL's three-byte utf8 (hypothesis H2). MySqlConnector ignores a <c>CharSet=</c> in the connection string and always
        /// connects as utf8mb4, so the session is put back to what the toolkit's connector does, <c>SET NAMES utf8</c>.
        /// </summary>
        private static MySqlConnection OpenToolkitConnection(string sqlMode = null)
        {
            MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString + "ConnectionReset=true;Pooling=false;");
            connection.Open();
            using (MySqlCommand names = new MySqlCommand("SET NAMES utf8" + (sqlMode == null ? "" : ", sql_mode = '" + sqlMode + "'"), connection))
                names.ExecuteNonQuery();
            return connection;
        }

        private static string CreateAccount()
        {
            string id = Guid.NewGuid().ToString();
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand insert = new MySqlCommand("INSERT INTO users (UUID, username, lastname, passwordHash, passwordSalt, created, lastLogin) VALUES (@id, 'Offline', @last, 'h', '', 1, 1)", connection))
                {
                    insert.Parameters.AddWithValue("@id", id);
                    insert.Parameters.AddWithValue("@last", id.Substring(0, 8));
                    insert.ExecuteNonQuery();
                }
            }
            return id;
        }

        private static OfflineStore NewStore()
        {
            return new OfflineStore(new OfflineSettings { CoreConnectionString = HalcyonDatabase.CoreConnectionString, Token = "offline-canary-test-token-0123456789" });
        }

        private static long Scalar(MySqlConnection connection, string sql)
        {
            using (MySqlCommand command = new MySqlCommand(sql, connection))
                return Convert.ToInt64(command.ExecuteScalar());
        }

        [Test]
        public async Task TheToolkitsFourStatementsRunVerbatimAgainstTheUpgradedTableOverRowsBothWritersMade()
        {
            string agent = CreateAccount();
            ToolkitOfflineStatements.Message first = new ToolkitOfflineStatements.Message { ToAgentId = agent, Text = "first <b> and 'quotes' and a bare & sign", Dialog = 0 };
            ToolkitOfflineStatements.Message second = new ToolkitOfflineStatements.Message { ToAgentId = agent, Text = "second", Dialog = 4, X = "1.5", Y = "2.5", Z = "3.5" };

            string bucket = GroupNoticeBucket();
            second.BinaryBucket = bucket;
            using (MySqlConnection connection = OpenToolkitConnection())
            {
                // statement 1: the page's cap check, on an empty mailbox
                Assert.That(Scalar(connection, ToolkitOfflineStatements.Count(agent)), Is.EqualTo(0));

                // statement 2: its insert, naming fifteen columns, for two messages
                foreach (ToolkitOfflineStatements.Message message in new[] { first, second })
                {
                    using (MySqlCommand insert = new MySqlCommand(ToolkitOfflineStatements.Insert(message), connection))
                        Assert.That(insert.ExecuteNonQuery(), Is.EqualTo(1));
                }

                // a row the built-in service wrote, for the same mailbox
                StoreResult stored = await NewStore().StoreAsync(new OfflineMessage
                {
                    FromAgentId = Guid.NewGuid().ToString(), FromAgentName = "A Display Name That Is Longer Than The Thirty Six Characters A Legacy Name Allowed",
                    ToAgentId = agent, Dialog = 0, Message = "written by the service", ImSessionId = Guid.NewGuid().ToString(), Position = new MessagePosition { X = 9, Y = 8, Z = 7 },
                    BinaryBucket = "AAAA", ParentEstateId = 1, RegionId = Guid.NewGuid().ToString(), Timestamp = 1700000005,
                }, CancellationToken.None);
                Assert.That(stored.Stored, Is.True, stored.Reason);

                Assert.That(Scalar(connection, ToolkitOfflineStatements.Count(agent)), Is.EqualTo(3), "the count sees rows of both writers");

                // statement 3: its select, every column read by its name, no ORDER BY
                Dictionary<string, Dictionary<string, object>> rows = new Dictionary<string, Dictionary<string, object>>();
                using (MySqlCommand select = new MySqlCommand(ToolkitOfflineStatements.Select(agent), connection))
                using (MySqlDataReader reader = select.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        Dictionary<string, object> row = new Dictionary<string, object>();
                        foreach (string column in ToolkitOfflineStatements.Columns)
                            row[column] = reader[column];
                        rows[(string)row["offlineMessage"]] = row;
                    }
                }

                Assert.That(rows.Keys, Is.EquivalentTo(new[] { "first &lt;b> and 'quotes' and a bare & sign", "second", "written by the service" }));
                Assert.That(rows["second"]["dialogVal"], Is.EqualTo((byte)4));
                Assert.That(rows["second"]["binaryBucket"], Is.EqualTo(bucket));
                Assert.That(rows["second"]["xPos"], Is.EqualTo("1.5"));
                Assert.That(rows["written by the service"]["fromAgentName"].ToString(), Does.StartWith("A Display Name That Is Longer"), "the widened name column");
                Assert.That(rows["written by the service"]["messageTimestamp"], Is.EqualTo(1700000005u));

                // statement 4: its delete of every row of the agent
                using (MySqlCommand delete = new MySqlCommand(ToolkitOfflineStatements.Delete(agent), connection))
                    Assert.That(delete.ExecuteNonQuery(), Is.EqualTo(3), "it removes rows of both writers, claimed or not: the page ignores claims (docs/offline-messages)");
                Assert.That(Scalar(connection, ToolkitOfflineStatements.Count(agent)), Is.EqualTo(0));
            }
        }

        [Test]
        public async Task AnEmojiTheServiceStoredReadsBackOverTheToolkitsThreeByteConnectionWithoutAnError()
        {
            // H2: the toolkit's connection is utf8 (three bytes). It tolerates reading a utf8mb4 column: no error, and the page cannot show the emoji.
            string agent = CreateAccount();
            StoreResult stored = await NewStore().StoreAsync(new OfflineMessage
            {
                FromAgentId = Guid.NewGuid().ToString(), FromAgentName = "Sender", ToAgentId = agent, Dialog = 0, Message = "Hi \U0001F600 there",
                ImSessionId = Guid.NewGuid().ToString(), BinaryBucket = "", RegionId = Guid.NewGuid().ToString(), Timestamp = 1700000000,
            }, CancellationToken.None);
            Assert.That(stored.Stored, Is.True, stored.Reason);

            using (MySqlConnection connection = OpenToolkitConnection())
            {
                using (MySqlCommand select = new MySqlCommand(ToolkitOfflineStatements.Select(agent), connection))
                using (MySqlDataReader reader = select.ExecuteReader())
                {
                    Assert.That(reader.Read(), Is.True);
                    string text = reader["offlineMessage"].ToString();
                    Assert.That(text, Does.StartWith("Hi ").And.EndWith(" there"));
                    Assert.That(text, Does.Not.Contain("\U0001F600"), "the three-byte connection cannot carry it");
                }
            }
        }

        // The coexistence guide's two one-off statements (docs/offline-messages/toolkit-coexistence.md). The guide's text is asserted, so the test and the guide cannot drift; each
        // runs here with one more condition on the agent, because the database is shared with other fixtures.
        private const string ToServiceFormToPageForm = "UPDATE offlines SET offlineMessage = REPLACE(REPLACE(offlineMessage, '&', '&amp;'), '<', '&lt;') WHERE expiresAt IS NOT NULL";
        private const string CompatFormToServiceForm = "UPDATE offlines SET offlineMessage = REPLACE(offlineMessage, '&amp;', '&') WHERE expiresAt IS NULL";

        /// <summary>
        /// The page's reply, built the way the page builds it: the stored text joined into the XML as it is (docs/grid-features.md, "The toolkit's page"). Returns the text the
        /// region would read back from each message, or throws <see cref="System.Xml.XmlException"/> when the reply is not well-formed, which is the case in which the region drops
        /// the whole reply and the page has already deleted the agent's rows.
        /// </summary>
        private static List<string> ThePagesReplyRead(MySqlConnection connection, string agent)
        {
            System.Text.StringBuilder reply = new System.Text.StringBuilder("<ArrayOfGridInstantMessage>");
            using (MySqlCommand select = new MySqlCommand(ToolkitOfflineStatements.Select(agent), connection))
            using (MySqlDataReader rows = select.ExecuteReader())
            {
                while (rows.Read())
                    reply.Append("<GridInstantMessage><message>").Append(rows["offlineMessage"]).Append("</message></GridInstantMessage>");
            }
            reply.Append("</ArrayOfGridInstantMessage>");
            return System.Xml.Linq.XDocument.Parse(reply.ToString()).Descendants("message").Select(e => e.Value).ToList();
        }

        private static async Task StoreThroughTheService(string agent, string text)
        {
            StoreResult stored = await NewStore().StoreAsync(new OfflineMessage
            {
                FromAgentId = Guid.NewGuid().ToString(), FromAgentName = "Sender", ToAgentId = agent, Dialog = 0, Message = text,
                ImSessionId = Guid.NewGuid().ToString(), BinaryBucket = "", RegionId = Guid.NewGuid().ToString(), Timestamp = 1700000000,
            }, CancellationToken.None);
            Assert.That(stored.Stored, Is.True, stored.Reason);
        }

        private static string TheGuide()
        {
            return System.IO.File.ReadAllText(System.IO.Path.Combine(HalcyonDatabase.RepositoryRoot, "docs", "offline-messages", "toolkit-coexistence.md"));
        }

        [Test]
        public async Task AServiceRowWithAnAmpersandOrABracketMakesThePagesReplyUnreadableUntilTheGuidesStatementConvertsIt()
        {
            string agent = CreateAccount();
            string[] texts = { "plain", "Cafe & Co <b>\"hi\"</b> <3 &amp; &lt; end" };
            foreach (string text in texts)
                await StoreThroughTheService(agent, text);

            using (MySqlConnection connection = OpenToolkitConnection())
            {
                Assert.Throws<System.Xml.XmlException>(() => ThePagesReplyRead(connection, agent),
                    "the service stores the text as sent: the page joins it into its reply as it is, and the reply is not well-formed");

                Assert.That(TheGuide(), Does.Contain(ToServiceFormToPageForm), "the guide gives this statement");
                using (MySqlCommand convert = new MySqlCommand(ToServiceFormToPageForm + " AND toAgentId = '" + agent + "'", connection))
                    Assert.That(convert.ExecuteNonQuery(), Is.GreaterThanOrEqualTo(1), "MySQL reports found or changed rows depending on the connector's flags");

                Assert.That(ThePagesReplyRead(connection, agent), Is.EquivalentTo(texts), "after the conversion the page's reply is well-formed and every message reads back as it was sent");

                new MySqlCommand(ToolkitOfflineStatements.Delete(agent), connection).ExecuteNonQuery();
            }
        }

        [Test]
        public async Task ARowTheRegionPostedWithTheCompatSettingReadsAsTypedOnceTheGuidesStatementConvertsIt()
        {
            // OfflineMessageURLCompat = "toolkit" posts a bare & as &amp;; the page stores it (and < as &lt;). The service reads a page row as written, but for &lt;, so the guide converts once.
            string agent = CreateAccount();
            ToolkitOfflineStatements.Message posted = new ToolkitOfflineStatements.Message { ToAgentId = agent, Text = "Tom &amp; Jerry <3 &amp;amp; literal" };
            using (MySqlConnection connection = OpenToolkitConnection())
            {
                using (MySqlCommand insert = new MySqlCommand(ToolkitOfflineStatements.Insert(posted), connection))
                    Assert.That(insert.ExecuteNonQuery(), Is.EqualTo(1));
                Assert.That(ThePagesReplyRead(connection, agent), Is.EqualTo(new[] { "Tom & Jerry <3 &amp; literal" }), "the page's reply, as the region would read it");

                Assert.That(TheGuide(), Does.Contain(CompatFormToServiceForm), "the guide gives this statement");
                using (MySqlCommand convert = new MySqlCommand(CompatFormToServiceForm + " AND toAgentId = '" + agent + "'", connection))
                    Assert.That(convert.ExecuteNonQuery(), Is.EqualTo(1));

                // What the service now hands over for the row: the stored text with the page's &lt; undone and nothing else.
                string stored = Convert.ToString(new MySqlCommand("SELECT offlineMessage FROM offlines WHERE toAgentId = '" + agent + "'", connection).ExecuteScalar());
                Assert.That(Halcyon.OfflineMessages.OfflineRules.ReadStoredMessage(stored, writtenByTheToolkit: true), Is.EqualTo("Tom & Jerry <3 &amp; literal"));

                new MySqlCommand(ToolkitOfflineStatements.Delete(agent), connection).ExecuteNonQuery();
            }
        }

        [Test]
        public void TheToolkitsInsertIsStillRefusedForAnEmojiOnItsThreeByteConnectionAsBefore()
        {
            string agent = CreateAccount();

            using (MySqlConnection connection = OpenToolkitConnection("STRICT_ALL_TABLES"))
            {
                ToolkitOfflineStatements.Message message = new ToolkitOfflineStatements.Message { ToAgentId = agent, Text = "Hi \U0001F600" };
                using (MySqlCommand insert = new MySqlCommand(ToolkitOfflineStatements.Insert(message), connection))
                    Assert.Throws<MySqlException>(() => insert.ExecuteNonQuery(), "unchanged: the page's connection is the limit, not the table (brief 42)");
            }
        }
    }
}
