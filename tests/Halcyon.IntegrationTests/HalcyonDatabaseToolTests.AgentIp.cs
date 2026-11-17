using System.Linq;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>Core upgrade 11 (handoff brief 35 stage 2): <c>agents.agentIP</c> holds an IPv6 address, from the dump and from the script.</summary>
    public partial class HalcyonDatabaseToolTests
    {
        private const string AgentRow =
            "INSERT INTO agents (UUID, sessionID, secureSessionID, agentIP, agentPort, agentOnline, loginTime, logoutTime, currentRegion, currentHandle, currentPos) VALUES " +
            "('11111111-1111-1111-1111-111111111111', '22222222-2222-2222-2222-222222222222', '33333333-3333-3333-3333-333333333333', '203.0.113.7', 9000, 0, 1, 2, " +
            "'44444444-4444-4444-4444-444444444444', 1, '<1,1,1>')";

        private void AssertAgentIpIs45(string schema)
        {
            Assert.That(Query("SELECT CONCAT(column_type, '|', character_set_name, '|', collation_name, '|', is_nullable) FROM information_schema.columns WHERE table_schema = '" + schema + "' AND table_name = 'agents' AND column_name = 'agentIP'"),
                Is.EqualTo(new[] { "varchar(45)|utf8mb3|utf8mb3_general_ci|NO" }), "wide enough for an IPv6 address, still an identifier column");
            Assert.That(Query("SELECT CONCAT(column_type, '|', character_set_name, '|', collation_name, '|', is_nullable) FROM information_schema.columns WHERE table_schema = '" + schema + "' AND table_name = 'LoginHistory' AND column_name = 'session_ip'"),
                Is.EqualTo(new[] { "varchar(45)|utf8mb3|utf8mb3_unicode_ci|NO" }), "the login history holds the same address (review F3), with the table's own collation");
        }

        [Test]
        public void AFreshDatabaseHasAWideAgentIpAndRecordsCoreUpgradeEleven()
        {
            Assert.That(RunTool(InitArguments("core", "tool_fresh_agentip")).ExitCode, Is.EqualTo(0));

            AssertAgentIpIs45("tool_fresh_agentip");
            Assert.That(Query("SELECT CONCAT(series, ' ', version, ' ', name) FROM tool_fresh_agentip.schema_version WHERE version = 11"), Is.EqualTo(new[] { "core 11 agent-ip-width" }));
            Assert.That(RunTool(UpgradeArguments("core", "tool_fresh_agentip")).Output, Does.Contain("up to date"));
        }

        [Test]
        public void TheUpgradeWidensAgentIpKeepsTheRowsAndIsSafeTwice()
        {
            string schema = "tool_agentip_upgrade";
            MakeAnOldDatabase(schema);
            Assert.That(Query("SELECT column_type FROM information_schema.columns WHERE table_schema = '" + schema + "' AND table_name = 'agents' AND column_name = 'agentIP'"), Is.EqualTo(new[] { "varchar(16)" }));
            Execute(AgentRow, schema);
            Assert.That(Query("SELECT column_type FROM information_schema.columns WHERE table_schema = '" + schema + "' AND table_name = 'LoginHistory' AND column_name = 'session_ip'"), Is.EqualTo(new[] { "varchar(16)" }));
            Execute("INSERT INTO LoginHistory (session_id, user_id, login_time, session_ip, last_region) VALUES ('22222222-2222-2222-2222-222222222222', '11111111-1111-1111-1111-111111111111', NOW(), '203.0.113.7', '44444444-4444-4444-4444-444444444444')", schema);

            var result = RunTool(UpgradeArguments("core", schema));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(result.Output, Does.Contain("Applied core upgrade 11: agent-ip-width"));
            AssertAgentIpIs45(schema);
            Assert.That(Query("SELECT agentIP FROM " + schema + ".agents"), Is.EqualTo(new[] { "203.0.113.7" }), "the row is as it was");
            Assert.That(Query("SELECT session_ip FROM " + schema + ".LoginHistory"), Is.EqualTo(new[] { "203.0.113.7" }), "and the history row");

            // An address of 45 characters now fits, with the strict mode of MySQL's default.
            string longest = "0000:0000:0000:0000:0000:ffff:255.255.255.255";
            Assert.That(longest.Length, Is.EqualTo(45));
            Execute("UPDATE agents SET agentIP = '" + longest + "'", schema);
            Execute("UPDATE LoginHistory SET session_ip = '" + longest + "'", schema);
            Assert.That(Query("SELECT session_ip FROM " + schema + ".LoginHistory"), Is.EqualTo(new[] { longest }));
            Assert.That(Query("SELECT agentIP FROM " + schema + ".agents"), Is.EqualTo(new[] { longest }));

            // By hand again (the tool records a script, so remove its record): nothing to do, and no data lost.
            Execute("DELETE FROM schema_version WHERE version = 11", schema);
            var again = RunTool(UpgradeArguments("core", schema));
            Assert.That(again.ExitCode, Is.EqualTo(0), again.Output);
            AssertAgentIpIs45(schema);
            Assert.That(Query("SELECT agentIP FROM " + schema + ".agents"), Is.EqualTo(new[] { longest }));
        }
    }
}
