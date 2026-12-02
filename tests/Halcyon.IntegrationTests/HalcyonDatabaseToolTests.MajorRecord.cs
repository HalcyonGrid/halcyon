using System;
using System.Collections.Generic;
using System.Linq;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// ADR 0047 points 2 and 8 (handoff brief 65 R3): <c>--init</c> and <c>--upgrade</c> record the tool's product major as a <c>major</c> row of <c>schema_version</c>; <c>--upgrade</c>
    /// refuses a database whose recorded major is above its own and changes nothing; a database with the table and no such row is 10's; and an upgrade does not queue behind a long
    /// transaction (a short <c>lock_wait_timeout</c>).
    /// </summary>
    public partial class HalcyonDatabaseToolTests
    {
        private List<string> MajorRows(string schema)
        {
            return Query("SELECT CONCAT(version, ' ', name) FROM " + schema + ".schema_version WHERE series = 'major' ORDER BY version");
        }

        [TestCase("core", "tool_major_init_core")]
        [TestCase("rdb", "tool_major_init_rdb")]
        [TestCase("both", "tool_major_init_both")]
        public void InitRecordsTheProductMajorOnce(string type, string schema)
        {
            var result = RunTool(InitArguments(type, schema));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(MajorRows(schema), Is.EqualTo(new[] { Halcyon.VersionInfo.MajorInterfaceVersion + " " + Halcyon.VersionInfo.ShortVersion }), "one row: the major, and the tool's version as its name");
        }

        [Test]
        public void UpgradeOfADatabaseWithNoMajorRowRecordsTensAndAppliesWhatIsMissing()
        {
            // A database made before the row existed: it has schema_version and no major row, which counts as 10's.
            string schema = "tool_major_missing";
            Assert.That(RunTool(InitArguments("core", schema)).ExitCode, Is.EqualTo(0));
            Execute("DELETE FROM schema_version WHERE series = 'major'", schema);
            Execute("DELETE FROM schema_version WHERE series = 'core' AND version = 21", schema);
            Execute("DELETE FROM reserved_name_patterns WHERE pattern = 'admin.*'", schema);
            Assert.That(MajorRows(schema), Is.Empty);

            var result = RunTool(UpgradeArguments("core", schema));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(result.Output, Does.Contain("Applied core upgrade 21"));
            Assert.That(MajorRows(schema), Is.EqualTo(new[] { Halcyon.VersionInfo.MajorInterfaceVersion + " " + Halcyon.VersionInfo.ShortVersion }));
        }

        [Test]
        public void UpgradeOfADatabaseOfTheSameMajorIsUpToDateAndKeepsItsFirstMajorRow()
        {
            string schema = "tool_major_same";
            Assert.That(RunTool(InitArguments("core", schema)).ExitCode, Is.EqualTo(0));
            Execute("UPDATE schema_version SET name = 'recorded by the first tool' WHERE series = 'major'", schema);

            var result = RunTool(UpgradeArguments("core", schema));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(result.Output, Does.Contain("up to date"));
            Assert.That(MajorRows(schema), Is.EqualTo(new[] { Halcyon.VersionInfo.MajorInterfaceVersion + " recorded by the first tool" }));
        }

        [Test]
        public void UpgradeRefusesADatabaseOfAHigherMajorAndChangesNothing()
        {
            string schema = "tool_major_higher";
            Assert.That(RunTool(InitArguments("core", schema)).ExitCode, Is.EqualTo(0));

            // An 11 database: its tool recorded 11. Core upgrade 20 is made to look not applied, so that a tool that did not refuse would apply it.
            int higher = Halcyon.VersionInfo.MajorInterfaceVersion + 1;
            Execute("INSERT INTO schema_version (series, version, name, applied) VALUES ('major', " + higher + ", 'Halcyon " + higher + ".0.0', UTC_TIMESTAMP())", schema);
            Execute("DELETE FROM schema_version WHERE series = 'core' AND version = 20", schema);
            Execute("DROP TABLE name_skeletons", schema);
            List<string> rowsBefore = Query("SELECT CONCAT(series, ' ', version) FROM " + schema + ".schema_version ORDER BY series, version");

            var result = RunTool(UpgradeArguments("core", schema));

            Assert.That(result.ExitCode, Is.EqualTo(1), result.Output);
            Assert.That(result.Output, Does.Contain("Halcyon " + higher).And.Contain("newer major"));
            Assert.That(Query("SELECT table_name FROM information_schema.tables WHERE table_schema = '" + schema + "' AND table_name = 'name_skeletons'"), Is.Empty, "no script ran");
            Assert.That(Query("SELECT CONCAT(series, ' ', version) FROM " + schema + ".schema_version ORDER BY series, version"), Is.EqualTo(rowsBefore), "and nothing was recorded");
        }

        [Test]
        public void UpgradeRefusesAHigherMajorForTheRegionSeriesToo()
        {
            string schema = "tool_major_higher_rdb";
            Assert.That(RunTool(InitArguments("rdb", schema)).ExitCode, Is.EqualTo(0));
            Execute("INSERT INTO schema_version (series, version, name, applied) VALUES ('major', 99, 'Halcyon 99.0.0', UTC_TIMESTAMP())", schema);

            var result = RunTool(UpgradeArguments("rdb", schema));

            Assert.That(result.ExitCode, Is.EqualTo(1), result.Output);
            Assert.That(result.Output, Does.Contain("Halcyon 99").And.Contain("newer major"));
        }

        [Test]
        public void AnUpgradeThatCannotTakeItsLockGivesUpInsteadOfQueueingTheGridBehindIt()
        {
            // A long transaction has `users` open (its metadata lock is held until it ends); core upgrade 1 wants to ALTER it. Without a short lock_wait_timeout the ALTER waits for
            // the transaction (MySQL's default is a year) and every other statement on `users` queues behind the ALTER: a live grid stops. With it the tool gives up and says so.
            string schema = "tool_major_lockwait";
            MakeAnOldDatabase(schema);

            string connectionString = string.Format("Server={0};Port={1};User ID=root;Password=halcyon-tool;Pooling=False;Database={2};", m_container.Hostname, Port, schema);
            using (MySqlConnection holder = new MySqlConnection(connectionString))
            {
                holder.Open();
                using (MySqlTransaction transaction = holder.BeginTransaction())
                {
                    using (MySqlCommand read = new MySqlCommand("SELECT COUNT(*) FROM users", holder, transaction))
                        read.ExecuteScalar();

                    System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
                    var result = RunTool(UpgradeArguments("core", schema));
                    clock.Stop();

                    Assert.That(result.ExitCode, Is.EqualTo(1), result.Output);
                    Assert.That(result.Output, Does.Contain("Upgrade core 1 failed").And.Contain("not recorded").And.Contain("run the upgrade again"));
                    Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromSeconds(60)), "it gave up after about lock_wait_timeout, not after the transaction");
                    Assert.That(Query("SELECT CONCAT(series, ' ', version) FROM " + schema + ".schema_version WHERE series <> 'major'"), Is.Empty, "nothing was recorded for the script that failed");
                    Assert.That(MajorRows(schema), Is.Empty, "and the major is recorded only by an upgrade that finished");

                    transaction.Rollback();
                }
            }

            var again = RunTool(UpgradeArguments("core", schema));

            Assert.That(again.ExitCode, Is.EqualTo(0), again.Output);
            Assert.That(again.Output, Does.Contain("Applied core upgrade 1"));
        }
    }
}
