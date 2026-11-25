using System;
using System.Linq;
using Halcyon.Database;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// A dump made on a Windows server carries lower-case table names; on this server (lower_case_table_names 0) they are other tables than the base schema's.
    /// The upgrade names them and prints the statement that fixes it before it applies anything.
    /// </summary>
    public partial class HalcyonDatabaseToolTests
    {
        private long CountColumns(string schema, string table, string column)
        {
            return long.Parse(Query("SELECT CAST(COUNT(*) AS CHAR) FROM information_schema.columns WHERE table_schema = '" + schema + "' AND table_name = '" + table + "' AND column_name = '" + column + "'")[0]);
        }

        private long CountTablesOf(string schema)
        {
            return long.Parse(Query("SELECT CAST(COUNT(*) AS CHAR) FROM information_schema.tables WHERE table_schema = '" + schema + "'")[0]);
        }

        [Test]
        public void ATableUnderAnotherLetterCaseStopsTheUpgradeBeforeAnythingIsAppliedAndPrintsTheStatementThatFixesIt()
        {
            string schema = "tool_case_twins";
            MakeAnOldDatabase(schema);
            Execute("RENAME TABLE LoginHistory TO loginhistory, RdbHosts TO rdbhosts", schema);
            Assert.That(Query("SELECT CAST(@@lower_case_table_names AS CHAR)")[0], Is.EqualTo("0"), "the test needs a case-sensitive server");
            long tables = CountTablesOf(schema);
            Assert.That(CountColumns(schema, "users", "passwordHash2"), Is.EqualTo(0), "the old database is pending");

            var stopped = RunTool(UpgradeArguments("core", schema));

            Assert.That(stopped.ExitCode, Is.Not.EqualTo(0), stopped.Output);
            Assert.That(stopped.Output, Does.Contain("found 'loginhistory', expected 'LoginHistory'").And.Contain("found 'rdbhosts', expected 'RdbHosts'"));
            Assert.That(stopped.Output, Does.Contain("lower_case_table_names").And.Contain("its value is 0"));
            Assert.That(stopped.Output, Does.Not.Contain("Applied "), "no script ran");
            Assert.That(CountColumns(schema, "users", "passwordHash2"), Is.EqualTo(0), "nothing was applied");
            Assert.That(CountTablesOf(schema), Is.EqualTo(tables), "nothing was created");
            Assert.That(Query("SELECT table_name FROM information_schema.tables WHERE table_schema = '" + schema + "' AND table_name IN ('loginhistory', 'rdbhosts')").Count, Is.EqualTo(2), "nothing was renamed");

            // The statement it prints, as printed, fixes it.
            string statement = stopped.Output.Replace("\r", string.Empty).Split('\n').Select(l => l.Trim()).Single(l => l.StartsWith("RENAME TABLE ", StringComparison.Ordinal));
            Execute(statement);

            var done = RunTool(UpgradeArguments("core", schema));

            Assert.That(done.ExitCode, Is.EqualTo(0), done.Output);
            Assert.That(CountColumns(schema, "users", "passwordHash2"), Is.EqualTo(1));
        }

        [Test]
        public void ARegionDatabaseTableUnderAnotherLetterCaseIsFoundToo()
        {
            string schema = "tool_case_twins_rdb";
            Assert.That(RunTool(InitArguments("rdb", schema)).ExitCode, Is.EqualTo(0));
            Execute("RENAME TABLE primshapes TO PrimShapes", schema);

            var stopped = RunTool(UpgradeArguments("rdb", schema));

            Assert.That(stopped.ExitCode, Is.Not.EqualTo(0), stopped.Output);
            Assert.That(stopped.Output, Does.Contain("found 'PrimShapes', expected 'primshapes'"));
        }

        [Test]
        public void ADatabaseWithTheBaseSchemasNamesIsUpgradedAsBefore()
        {
            string schema = "tool_case_twins_none";
            MakeAnOldDatabase(schema);

            var result = RunTool(UpgradeArguments("core", schema));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(result.Output, Does.Not.Contain("letter case"));
        }
    }
}
