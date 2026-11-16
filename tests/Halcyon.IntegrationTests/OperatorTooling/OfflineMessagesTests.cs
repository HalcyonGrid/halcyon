using System;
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
    }
}
