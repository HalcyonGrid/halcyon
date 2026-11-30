using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The economy part of core upgrade 21 (handoff brief 117 stage 4, in place in the unreleased script, AGENTS.md rule 16): <c>economy_transaction.id</c> and <c>timeOccurred</c> become BIGINT, the totals
    /// trigger becomes an upsert, every account that has transactions gets a balance row, and the tool reports (and does not change) a cached total that differs from the sum of the transactions.
    /// Written and compiled, not run by the worker: the controller runs them with the owner's go (MySQL in a container).
    /// </summary>
    public partial class HalcyonDatabaseToolTests
    {
        private const string Sam = "11111111-aaaa-4aaa-8aaa-000000000001";      // two credits, a correct row (made by the old trigger)
        private const string Bea = "11111111-aaaa-4aaa-8aaa-000000000002";      // transactions from before the trigger: no row
        private const string Cy = "11111111-aaaa-4aaa-8aaa-000000000003";       // the same, one credit
        private const string Dot = "11111111-aaaa-4aaa-8aaa-000000000004";      // a row that disagrees with its transactions (999 against 100)
        private const string Eve = "11111111-aaaa-4aaa-8aaa-000000000005";      // a row with a total and no transactions at all
        private const string Fay = "11111111-aaaa-4aaa-8aaa-000000000006";      // an empty row and no transactions: agrees
        private const string Mint = "00000000-0000-0000-0000-000000000000";

        /// <summary>The trigger as the dump had it before core upgrade 21: count, then insert the sum or add.</summary>
        private const string OldTotalsTrigger =
            "CREATE TRIGGER upd_total_on_new_trans AFTER INSERT ON economy_transaction FOR EACH ROW BEGIN " +
            "IF (SELECT COUNT(*) FROM economy_totals WHERE user_id = NEW.destAvatarId) = 0 THEN " +
            "INSERT IGNORE INTO economy_totals SELECT NEW.destAvatarId, SUM(transactionAmount) FROM economy_transaction WHERE destAvatarID = NEW.destAvatarId; " +
            "ELSE UPDATE economy_totals SET total = total + NEW.transactionAmount WHERE user_id = NEW.destAvatarId; END IF; END";

        /// <summary>The economy part of core upgrade 21 undone: 32-bit id and time, and the trigger that counts and then inserts or adds.</summary>
        private void UndoCoreUpgrade21Economy(string schema)
        {
            Execute("DROP TRIGGER IF EXISTS upd_total_on_new_trans", schema);
            Execute("ALTER TABLE economy_transaction MODIFY COLUMN id int(11) NOT NULL AUTO_INCREMENT, MODIFY COLUMN timeOccurred int(11) NOT NULL", schema);
            Execute(OldTotalsTrigger, schema);
        }

        private void Credit(string schema, string source, string dest, long amount, long time, string description = "seed")
        {
            Execute("INSERT INTO economy_transaction (sourceAvatarID, destAvatarID, transactionAmount, transactionType, transactionDescription, timeOccurred) VALUES ('" +
                source + "', '" + dest + "', " + amount + ", 5001, '" + description + "', " + time + ")", schema);
        }

        private string Total(string schema, string account)
        {
            List<string> rows = Query("SELECT CAST(total AS CHAR) FROM " + schema + ".economy_totals WHERE user_id = '" + account + "'");
            return rows.Count == 0 ? "none" : rows.Single();
        }

        /// <summary>An old-shaped economy: some accounts with a correct row, some without any, one wrong, one with a total and no transactions.</summary>
        private void SeedAnOldEconomy(string schema)
        {
            Credit(schema, Mint, Sam, 100, 1700000001);
            Credit(schema, Mint, Sam, 50, 1700000002);                       // the old trigger: row 150
            Execute("DROP TRIGGER upd_total_on_new_trans", schema);          // as the rows of a grid from before the totals existed
            Credit(schema, Mint, Bea, 200, 1700000003);
            Credit(schema, Bea, Mint, 50, 1700000004);                       // Bea paid the mint 50: the credit to the mint ...
            Credit(schema, Mint, Bea, -50, 1700000004);                      // ... and the debit row, whose destination is the payer: Bea's sum is 150
            Credit(schema, Mint, Cy, 7, 1700000005);
            Credit(schema, Mint, Dot, 60, 1700000006);
            Credit(schema, Mint, Dot, 40, 1700000007);
            Execute(OldTotalsTrigger, schema);
            Execute("INSERT INTO economy_totals (user_id, total) VALUES ('" + Dot + "', 999), ('" + Eve + "', 5), ('" + Fay + "', 0)", schema);
        }

        [Test]
        public void AFreshDatabaseHasWideEconomyColumnsAndTheUpsertTrigger()
        {
            string schema = "tool_econ_fresh";
            Assert.That(RunTool(InitArguments("core", schema)).ExitCode, Is.EqualTo(0));

            Assert.That(Query("SELECT CONCAT(column_name, ' ', data_type) FROM information_schema.columns WHERE table_schema = '" + schema + "' AND table_name = 'economy_transaction' AND column_name IN ('id', 'timeOccurred') ORDER BY column_name"),
                Is.EqualTo(new[] { "id bigint", "timeOccurred bigint" }));
            Assert.That(Query("SELECT action_statement FROM information_schema.triggers WHERE trigger_schema = '" + schema + "' AND trigger_name = 'upd_total_on_new_trans'").Single(),
                Does.Contain("ON DUPLICATE KEY UPDATE").And.Not.Contain("COUNT"));
            Assert.That(Query("SELECT CONCAT(series, ' ', version) FROM " + schema + ".schema_version WHERE series = 'core' AND version = 21"), Is.EqualTo(new[] { "core 21" }), "recorded: a new database is not upgraded again");
        }

        [Test]
        public void TheWideColumnsHoldAnIdAndATimeAboveTheLimitsOf32BitsAndATotalAbove2To31()
        {
            string schema = "tool_econ_wide";
            Assert.That(RunTool(InitArguments("core", schema)).ExitCode, Is.EqualTo(0));
            string account = "22222222-bbbb-4bbb-8bbb-000000000001";

            Execute("ALTER TABLE economy_transaction AUTO_INCREMENT = 3000000000", schema);
            Credit(schema, Mint, account, int.MaxValue, 5000000000L);     // year 2128, and the second below
            Credit(schema, Mint, account, int.MaxValue, 5000000001L);

            Assert.That(Query("SELECT CAST(id AS CHAR) FROM " + schema + ".economy_transaction WHERE destAvatarID = '" + account + "' ORDER BY id"), Is.EqualTo(new[] { "3000000000", "3000000001" }), "an id past 2^31 and past 2^32 - 1 is not 4294967295");
            Assert.That(Query("SELECT CAST(timeOccurred AS CHAR) FROM " + schema + ".economy_transaction WHERE destAvatarID = '" + account + "' ORDER BY id"), Is.EqualTo(new[] { "5000000000", "5000000001" }), "a time after 2038 round-trips");
            Assert.That(Total(schema, account), Is.EqualTo("4294967294"), "a balance above 2^31 - 1 is kept in full");

            // and the rest of the id space: the last 64-bit id
            Execute("ALTER TABLE economy_transaction AUTO_INCREMENT = 9000000000000000000", schema);
            Credit(schema, Mint, account, 1, 1);
            Assert.That(Query("SELECT CAST(MAX(id) AS CHAR) FROM " + schema + ".economy_transaction"), Is.EqualTo(new[] { "9000000000000000000" }));
        }

        [Test]
        public void TheFirstCreditToAnAccountMakesItsRowAndTheNextAddsWithTheUpsertTrigger()
        {
            string schema = "tool_econ_upsert";
            Assert.That(RunTool(InitArguments("core", schema)).ExitCode, Is.EqualTo(0));
            string account = "33333333-cccc-4ccc-8ccc-000000000001";
            Assert.That(Total(schema, account), Is.EqualTo("none"));

            Credit(schema, Mint, account, 10, 1700000000);
            Assert.That(Total(schema, account), Is.EqualTo("10"));
            Credit(schema, Mint, account, 15, 1700000001);
            Credit(schema, account, Mint, -5, 1700000002);      // a debit row is a row whose destination is the other account: this one is the mint's
            Assert.That(Total(schema, account), Is.EqualTo("25"));
            Assert.That(Total(schema, Mint), Is.EqualTo("-5"), "the mint's own row is made by its first credit, here a negative one");
        }

        [Test]
        public void TwoFirstCreditsToTheSameNewAccountAtTheSameMomentAreBothCounted()
        {
            // Defect D5 (the old trigger counted the rows and then inserted a sum: two first credits could both see none, and one of them was lost from the cached total).
            string schema = "tool_econ_race";
            Assert.That(RunTool(InitArguments("core", schema)).ExitCode, Is.EqualTo(0));
            const int accounts = 12;
            const int writers = 8;

            for (int round = 0; round < accounts; round++)
            {
                string account = "44444444-dddd-4ddd-8ddd-0000000000" + round.ToString("D2");
                using (Barrier start = new Barrier(writers))
                {
                    Task[] tasks = Enumerable.Range(0, writers).Select(i => Task.Run(() =>
                    {
                        start.SignalAndWait();
                        InsertCreditRetryingADeadlock(schema, account, 10 + i, 1700000000 + i);
                    })).ToArray();
                    Task.WaitAll(tasks);
                }

                long expected = Enumerable.Range(0, writers).Sum(i => 10L + i);
                Assert.That(Total(schema, account), Is.EqualTo(expected.ToString()), "every credit is in the cached total, round " + round);
                Assert.That(Query("SELECT CAST(SUM(transactionAmount) AS CHAR) FROM " + schema + ".economy_transaction WHERE destAvatarID = '" + account + "'"), Is.EqualTo(new[] { expected.ToString() }));
            }
        }

        private void InsertCreditRetryingADeadlock(string schema, string account, int amount, long time)
        {
            string connectionString = string.Format("Server={0};Port={1};User ID=root;Password=halcyon-tool;Pooling=False;Database={2};", m_container.Hostname, Port, schema);
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    using (MySqlConnection connection = new MySqlConnection(connectionString))
                    {
                        connection.Open();
                        using (MySqlCommand command = new MySqlCommand("INSERT INTO economy_transaction (sourceAvatarID, destAvatarID, transactionAmount, transactionType, transactionDescription, timeOccurred) VALUES ('" +
                            Mint + "', '" + account + "', " + amount + ", 5001, 'race', " + time + ")", connection))
                            command.ExecuteNonQuery();
                    }
                    return;
                }
                catch (MySqlException e) when (e.ErrorCode == MySqlErrorCode.LockDeadlock && attempt < 3)
                {
                    // the statement was rolled back whole, so it is safe to send again (a writer outside Halcyon's code would do the same)
                }
            }
        }

        [Test]
        public void TheUpgradeBackFillsEveryAccountWithTransactionsLeavesExistingRowsAndReportsTheMismatches()
        {
            string schema = "tool_econ_backfill";
            MakeAnOldDatabase(schema);
            SeedAnOldEconomy(schema);
            Assert.That(new[] { Sam, Bea, Cy, Dot, Eve, Fay }.Select(a => Total(schema, a)), Is.EqualTo(new[] { "150", "none", "none", "999", "5", "0" }), "before: Bea and Cy have no row, Dot's is wrong, Eve's has no transactions");

            var result = RunTool(UpgradeArguments("core", schema));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(result.Output, Does.Contain("Applied core upgrade 21"));
            Assert.That(Total(schema, Sam), Is.EqualTo("150"), "a correct row is untouched");
            Assert.That(Total(schema, Bea), Is.EqualTo("150"), "an account with transactions and no row has the sum (200 - 50)");
            Assert.That(Total(schema, Cy), Is.EqualTo("7"));
            Assert.That(Total(schema, Dot), Is.EqualTo("999"), "a row that disagrees is left alone: the operator decides");
            Assert.That(Total(schema, Eve), Is.EqualTo("5"), "so is a total with no transactions behind it");
            Assert.That(Total(schema, Fay), Is.EqualTo("0"));
            Assert.That(Total(schema, Mint), Is.EqualTo("50"), "the account Bea paid has a row too");

            Assert.That(result.Output, Does.Contain(Dot).And.Contain("999").And.Contain("100"), "the report names the account with its cached total and the sum");
            Assert.That(result.Output, Does.Contain(Eve));
            Assert.That(result.Output, Does.Not.Contain(Sam).And.Not.Contain(Bea).And.Not.Contain(Cy).And.Not.Contain(Fay), "an agreeing account is not listed");
            Assert.That(result.Output, Does.Contain("were not changed"), "and it says nothing was changed");
        }

        [Test]
        public void TheUpgradeKeepsEveryTransactionRowAndItsIdAndTheNextIdContinues()
        {
            string schema = "tool_econ_ids";
            MakeAnOldDatabase(schema);
            Credit(schema, Mint, Sam, 100, 1700000001, "first \U0001F600");
            Credit(schema, Mint, Sam, 50, 2147483647, "the last 32-bit second");
            List<string> before = Query("SELECT CONCAT(id, '|', sourceAvatarID, '|', destAvatarID, '|', transactionAmount, '|', transactionType, '|', transactionDescription, '|', timeOccurred) FROM " + schema + ".economy_transaction ORDER BY id");
            Assert.That(before, Has.Count.EqualTo(2));

            Assert.That(RunTool(UpgradeArguments("core", schema)).ExitCode, Is.EqualTo(0));

            Assert.That(Query("SELECT CONCAT(id, '|', sourceAvatarID, '|', destAvatarID, '|', transactionAmount, '|', transactionType, '|', transactionDescription, '|', timeOccurred) FROM " + schema + ".economy_transaction ORDER BY id"), Is.EqualTo(before), "the rows are as they were");
            Credit(schema, Mint, Sam, 1, 2147483648L, "the first second past 2038");
            Assert.That(Query("SELECT CAST(MAX(id) AS CHAR) FROM " + schema + ".economy_transaction"), Is.EqualTo(new[] { "3" }), "the next id continues the count");
            Assert.That(Total(schema, Sam), Is.EqualTo("151"));
            Assert.That(Query("SELECT CONCAT(column_name, ' ', data_type) FROM information_schema.columns WHERE table_schema = '" + schema + "' AND table_name = 'economy_transaction' AND column_name IN ('id', 'timeOccurred') ORDER BY column_name"),
                Is.EqualTo(new[] { "id bigint", "timeOccurred bigint" }));
        }

        [Test]
        public void AnEmptyEconomyUpgradesCleanlyAndTheReportSaysEverythingAgrees()
        {
            string schema = "tool_econ_empty";
            MakeAnOldDatabase(schema);

            var result = RunTool(UpgradeArguments("core", schema));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(Query("SELECT CAST(COUNT(*) AS CHAR) FROM " + schema + ".economy_totals"), Is.EqualTo(new[] { "0" }));
            Assert.That(result.Output, Does.Contain("Economy check").And.Contain("agrees"), "the check ran and found nothing to report");
        }

        [Test]
        public void RunningTheScriptAgainChangesNothingAndStillReportsTheSameMismatches()
        {
            string schema = "tool_econ_twice";
            MakeAnOldDatabase(schema);
            SeedAnOldEconomy(schema);
            Assert.That(RunTool(UpgradeArguments("core", schema)).ExitCode, Is.EqualTo(0));
            string[] first = new[] { Sam, Bea, Cy, Dot, Eve, Fay }.Select(a => Total(schema, a)).ToArray();

            Execute("DELETE FROM schema_version WHERE series = 'core' AND version = 21", schema);
            var again = RunTool(UpgradeArguments("core", schema));

            Assert.That(again.ExitCode, Is.EqualTo(0), again.Output);
            Assert.That(new[] { Sam, Bea, Cy, Dot, Eve, Fay }.Select(a => Total(schema, a)), Is.EqualTo(first), "no total moved: INSERT IGNORE");
            Assert.That(again.Output, Does.Contain(Dot).And.Contain(Eve));
            Assert.That(Query("SELECT CONCAT(column_name, ' ', data_type) FROM information_schema.columns WHERE table_schema = '" + schema + "' AND table_name = 'economy_transaction' AND column_name IN ('id', 'timeOccurred') ORDER BY column_name"),
                Is.EqualTo(new[] { "id bigint", "timeOccurred bigint" }));
        }

        [Test]
        public void TheUpgradedTriggerAddsToTheRowsTheBackFillMade()
        {
            string schema = "tool_econ_after";
            MakeAnOldDatabase(schema);
            SeedAnOldEconomy(schema);
            Assert.That(RunTool(UpgradeArguments("core", schema)).ExitCode, Is.EqualTo(0));

            Credit(schema, Mint, Bea, 25, 1700000100);       // an account the back-fill made
            Credit(schema, Mint, Fay, 3, 1700000101);        // an account that had an empty row
            string newcomer = "55555555-eeee-4eee-8eee-000000000001";
            Credit(schema, Mint, newcomer, 9, 1700000102);   // and one that had nothing

            Assert.That(new[] { Bea, Fay, newcomer }.Select(a => Total(schema, a)), Is.EqualTo(new[] { "175", "3", "9" }));
        }
    }
}
