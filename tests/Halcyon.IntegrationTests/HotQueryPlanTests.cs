using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Halcyon.Data.SimpleDB;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The queries that run on every login and every region start keep their index when the session says utf8mb4 and the text
    /// columns of the same tables are utf8mb4 (brief 42, H6): an identifier column compared with a constant is still an index lookup,
    /// because the constant is converted, not the column. The tables get a few thousand rows so the optimizer has a reason to
    /// choose. (osgroupmembership by AgentID and land by RegionUUID have no index of their own, before or after: not listed.)
    /// </summary>
    [TestFixture]
    public class HotQueryPlanTests
    {
        private const string Zero = "00000000-0000-0000-0000-000000000000";
        private static readonly string s_marker = "plan" + Guid.NewGuid().ToString("N").Substring(0, 8);

        [OneTimeSetUp]
        public void FillTheTables()
        {
            using (ISimpleDB core = new ConnectionFactory("MySQL", HalcyonDatabase.CoreConnectionString).GetConnection())
            {
                core.QueryNoResults("SET SESSION cte_max_recursion_depth = 100000");
                Fill(core, "users", "(UUID, username, lastname)", "UUID(), CONCAT('" + s_marker + "', i), CONCAT('Last', i)");
                Fill(core, "inventoryitems", "(inventoryID, avatarID, parentFolderID, inventoryName)", "UUID(), UUID(), UUID(), CONCAT('" + s_marker + "', i)");
                Fill(core, "inventoryfolders", "(folderID, agentID, parentFolderID, folderName)", "UUID(), UUID(), UUID(), CONCAT('" + s_marker + "', i)");
                Fill(core, "economy_transaction", "(destAvatarID, sourceAvatarID, transactionDescription)", "UUID(), UUID(), CONCAT('" + s_marker + "', i)");
                Fill(core, "offlines", "(toAgentId, fromAgentName, offlineMessage)", "UUID(), '" + s_marker + "', CONCAT('m', i)");
            }
            using (ISimpleDB region = new ConnectionFactory("MySQL", HalcyonDatabase.RegionConnectionString).GetConnection())
            {
                region.QueryNoResults("SET SESSION cte_max_recursion_depth = 100000");
                Fill(region, "prims", "(UUID, RegionUUID, SceneGroupID, Name)", "UUID(), '" + Zero + "', UUID(), CONCAT('" + s_marker + "', i)");
            }
        }

        private static void Fill(ISimpleDB db, string table, string columns, string select)
        {
            db.QueryNoResults("INSERT INTO `" + table + "` " + columns + " WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 3000) SELECT " + select + " FROM n");
            db.QueryNoResults("ANALYZE TABLE `" + table + "`");
        }

        [OneTimeTearDown]
        public void EmptyThem()
        {
            using (ISimpleDB core = new ConnectionFactory("MySQL", HalcyonDatabase.CoreConnectionString).GetConnection())
            {
                core.QueryNoResults("DELETE FROM users WHERE username LIKE '" + s_marker + "%'");
                core.QueryNoResults("DELETE FROM inventoryitems WHERE inventoryName LIKE '" + s_marker + "%'");
                core.QueryNoResults("DELETE FROM inventoryfolders WHERE folderName LIKE '" + s_marker + "%'");
                // the trigger made a totals row for each of the 3000 credited accounts (and the transfer's lock reads a row by its key): remove those first
                core.QueryNoResults("DELETE FROM economy_totals WHERE user_id IN (SELECT destAvatarID FROM economy_transaction WHERE transactionDescription LIKE '" + s_marker + "%')");
                core.QueryNoResults("DELETE FROM economy_transaction WHERE transactionDescription LIKE '" + s_marker + "%'");
                core.QueryNoResults("DELETE FROM offlines WHERE fromAgentName = '" + s_marker + "'");
            }
            using (ISimpleDB region = new ConnectionFactory("MySQL", HalcyonDatabase.RegionConnectionString).GetConnection())
                region.QueryNoResults("DELETE FROM prims WHERE Name LIKE '" + s_marker + "%'");
        }

        public static IEnumerable<TestCaseData> Queries()
        {
            yield return new TestCaseData("core", "SELECT UUID FROM users WHERE username = '" + s_marker + "1' AND lastname = 'Last1'").SetName("Plan_users_by_name");
            yield return new TestCaseData("core", "SELECT username FROM users WHERE UUID = '" + Zero + "'").SetName("Plan_users_by_UUID");
            yield return new TestCaseData("core", "SELECT inventoryName FROM inventoryitems WHERE parentFolderID = '" + Zero + "'").SetName("Plan_inventoryitems_by_parentFolderID");
            yield return new TestCaseData("core", "SELECT inventoryName FROM inventoryitems WHERE avatarID = '" + Zero + "'").SetName("Plan_inventoryitems_by_avatarID");
            yield return new TestCaseData("core", "SELECT folderName FROM inventoryfolders WHERE agentID = '" + Zero + "'").SetName("Plan_inventoryfolders_by_agentID");
            yield return new TestCaseData("core", "SELECT transactionDescription FROM economy_transaction WHERE destAvatarID = '" + Zero + "'").SetName("Plan_economy_transaction_by_destAvatarID");
            // brief 117 stage 4: the statements of a transfer. The balance lock reads one row by its key (with the session's text type), the check "enough money" locks nothing else.
            yield return new TestCaseData("core", "SELECT total FROM economy_totals WHERE user_id = '" + Zero + "' FOR UPDATE").SetName("Plan_economy_totals_lock_by_user_id");
            yield return new TestCaseData("core", "SELECT total FROM economy_totals WHERE user_id = '" + Zero + "'").SetName("Plan_economy_totals_read_by_user_id");
            yield return new TestCaseData("core", "SELECT COUNT(*) FROM users WHERE UUID IN ('" + Zero + "', '" + Zero + "')").SetName("Plan_users_both_parties_of_a_transfer");
            yield return new TestCaseData("core", "SELECT offlineMessage FROM offlines WHERE toAgentId = '" + Zero + "'").SetName("Plan_offlines_by_toAgentId");
            yield return new TestCaseData("rdb", "SELECT Name FROM prims WHERE RegionUUID = '" + Zero + "' LIMIT 10").SetName("Plan_prims_by_RegionUUID");
        }

        [TestCaseSource(nameof(Queries))]
        public void AnIdentifierLookupStillUsesItsIndexOnAUtf8mb4Session(string schema, string query)
        {
            string connectionString = schema == "core" ? HalcyonDatabase.CoreConnectionString : HalcyonDatabase.RegionConnectionString;
            using (ISimpleDB db = new ConnectionFactory("MySQL", connectionString).GetConnection())
            {
                Dictionary<string, string> plan = db.QueryWithResults("EXPLAIN " + query).First();

                // A lookup that finds no row at all has no table to read ("no matching row in const row"): the key is still named.
                string used = plan.ContainsKey("key") ? plan["key"] : null;
                bool noRow = plan.ContainsKey("Extra") && plan["Extra"] != null && plan["Extra"].Contains("no matching row");
                Assert.That(noRow || !string.IsNullOrEmpty(used), Is.True, "no index used: " + string.Join(", ", plan.Select(p => p.Key + "=" + p.Value)));
                Assert.That(plan.ContainsKey("type") ? plan["type"] : "none", Is.Not.EqualTo("ALL"));
            }
        }
    }
}
