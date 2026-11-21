using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Halcyon.Database;
using MySqlConnector;
using NUnit.Framework;
using Halcyon.Data.SimpleDB;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// An emoji in every column that holds a resident's text, through ISimpleDB (the connection the user server, the grid server, the
    /// inventory service and the simulator's modules use) in loose and in strict sql_mode (brief 42). Until resident text was utf8mb4
    /// the session said utf8 and a value was cut at the first emoji. The columns are copied one at a time into a scratch table with
    /// the column's own type and character set, so another column's NOT NULL does not get in the way of a strict insert.
    /// </summary>
    [TestFixture]
    public class EmojiRoundTripTests
    {
        private const string Fish = "a \U0001F600 b \U0001F41F";

        private static string Long()
        {
            StringBuilder text = new StringBuilder();
            for (int i = 0; i < 750; i++)
                text.Append("\U0001F600\U0001F41F".Substring(i % 2 * 2, 2));
            return text.ToString();
        }

        public static IEnumerable<TestCaseData> TextColumns()
        {
            // The columns of a person's text, and since core upgrade 19 (brief 62) the columns of the names a person reads: account and region names are utf8mb4 too.
            foreach (TextColumn column in TextColumnFile.Text().Concat(TextColumnFile.Names()))
                yield return new TestCaseData(column.Schema, column.Table, column.Column).SetName("Emoji_" + column.Schema + "_" + column.Table + "_" + column.Column);
        }

        private static ISimpleDB Open(string schema)
        {
            string connectionString = schema == "core" ? HalcyonDatabase.CoreConnectionString : HalcyonDatabase.RegionConnectionString;
            return new ConnectionFactory("MySQL", connectionString).GetConnection();
        }

        /// <summary>Makes zz_x with one column that has the real column's type, character set and collation, and returns the column's type.</summary>
        private static string MakeScratchTable(ISimpleDB db, string database, string table, string column, string scratch)
        {
            Dictionary<string, string> info = db.QueryWithResults(
                "SELECT COLUMN_TYPE AS t, CHARACTER_SET_NAME AS cs, COLLATION_NAME AS co FROM information_schema.columns WHERE table_schema = ?db AND table_name = ?t AND column_name = ?c",
                new Dictionary<string, object> { { "?db", database }, { "?t", table }, { "?c", column } }).Single();
            db.QueryNoResults("DROP TABLE IF EXISTS `" + scratch + "`");
            db.QueryNoResults("CREATE TABLE `" + scratch + "` (v " + info["t"] + " CHARACTER SET " + info["cs"] + " COLLATE " + info["co"] + " NULL)");
            return info["t"];
        }

        private static string RoundTrip(ISimpleDB db, string scratch, string value)
        {
            db.QueryNoResults("DELETE FROM `" + scratch + "`");
            db.QueryNoResults("INSERT INTO `" + scratch + "` (v) VALUES (?v)", new Dictionary<string, object> { { "?v", value } });
            return db.QueryWithResults("SELECT v FROM `" + scratch + "`").Single()["v"];
        }

        [TestCaseSource(nameof(TextColumns))]
        public void AnEmojiInAResidentsTextIsKeptWholeInLooseAndStrictMode(string schema, string table, string column)
        {
            string database = schema == "core" ? HalcyonDatabase.CoreDatabase : HalcyonDatabase.RegionDatabase;
            string scratch = "zz_emoji_" + Guid.NewGuid().ToString("N").Substring(0, 8);

            using (ISimpleDB db = Open(schema))
            {
                try
                {
                    string type = MakeScratchTable(db, database, table, column, scratch);

                    db.QueryNoResults("SET SESSION sql_mode = ''");
                    Assert.That(RoundTrip(db, scratch, Fish), Is.EqualTo(Fish), "loose mode");
                    db.QueryNoResults("SET SESSION sql_mode = 'STRICT_TRANS_TABLES'");
                    Assert.That(RoundTrip(db, scratch, Fish), Is.EqualTo(Fish), "strict mode");

                    if (type == "text")
                    {
                        string longText = Long();
                        Assert.That(RoundTrip(db, scratch, longText), Is.EqualTo(longText), "3,000 bytes of emoji in a text column");
                    }
                }
                finally
                {
                    db.QueryNoResults("DROP TABLE IF EXISTS `" + scratch + "`");
                }
            }
        }

        [Test]
        public void ANewRegionOnAnUnconvertedDatabaseNeverCutsALooseWriteAtTheEmojiAndAStrictOneIsRefused()
        {
            // Decision 12(b): the new software against the frozen three-byte schema. A value is stored with a question mark in
            // place of each emoji (loose) or refused with error 1366 (strict); the old software cut it at the first emoji.
            string frozen = FrozenSchemas.Create(SchemaKind.Core);
            try
            {
                using (ISimpleDB db = new ConnectionFactory("MySQL", FrozenSchemas.ConnectionString(frozen)).GetConnection())
                {
                    string scratch = "zz_frozen_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                    MakeScratchTable(db, frozen, "inventoryitems", "inventoryName", scratch);
                    Assert.That(db.QueryWithResults("SELECT CHARACTER_SET_NAME AS cs FROM information_schema.columns WHERE table_schema = ?db AND table_name = ?t",
                        new Dictionary<string, object> { { "?db", frozen }, { "?t", scratch } }).Single()["cs"], Is.EqualTo("utf8mb3"), "the premise: a three-byte column");

                    db.QueryNoResults("SET SESSION sql_mode = ''");
                    Assert.That(RoundTrip(db, scratch, Fish), Is.EqualTo("a ? b ?"), "loose: a question mark for each emoji, nothing after the first is lost");

                    db.QueryNoResults("SET SESSION sql_mode = 'STRICT_TRANS_TABLES'");
                    MySqlException refused = Assert.Throws<MySqlException>(() => RoundTrip(db, scratch, Fish));
                    Assert.That(refused.Number, Is.EqualTo(1366), "strict: Incorrect string value");
                }
            }
            finally
            {
                FrozenSchemas.Drop(frozen);
            }
        }

        [Test]
        public void TheSessionSaysUtf8mb4WithTheColumnsCollationAndKeepsSayingSoAfterAReconnect()
        {
            using (ISimpleDB db = Open("core"))
            {
                Assert.That(SessionSettings(db), Is.EqualTo("utf8mb4|utf8mb4|utf8mb4|utf8mb4_unicode_520_ci"));

                // CheckConnection re-opens a connection that was lost: kill this session from another one, then use it.
                string id = db.QueryWithResults("SELECT CONNECTION_ID() AS id").Single()["id"];
                using (ISimpleDB other = Open("core"))
                    other.QueryNoResults("KILL " + id);

                Assert.That(SessionSettings(db), Is.EqualTo("utf8mb4|utf8mb4|utf8mb4|utf8mb4_unicode_520_ci"), "after the reconnect");
            }
        }

        private static string SessionSettings(ISimpleDB db)
        {
            Dictionary<string, string> row = db.QueryWithResults(
                "SELECT @@character_set_client AS a, @@character_set_connection AS b, @@character_set_results AS c, @@collation_connection AS d").Single();
            return row["a"] + "|" + row["b"] + "|" + row["c"] + "|" + row["d"];
        }
    }
}
