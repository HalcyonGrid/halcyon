using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Security;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>Core upgrade 7 and the <c>--access-*</c> commands (ADR 0036), on a server with MySQL's default sql_mode.</summary>
    public partial class HalcyonDatabaseToolTests
    {
        /// <summary>What core upgrade 7 grants to a god-level-250 account: the first ten scopes, console:execute and console:read among them. Core upgrade 15 then deletes those two (ADR 0037 decision 14), so a whole upgrade leaves eight.</summary>
        private const string FirstScopeList = "auth:login,console:execute,console:read,regions:read,regions:write,tokens:admin,users:read,users:write,access:read,access:write";

        private static readonly string[] s_upgradeScopes = FirstScopeList.Split(',').Where(s => !s.StartsWith("console:", StringComparison.Ordinal)).OrderBy(s => s, StringComparer.Ordinal).ToArray();

        private void AddUser(string schema, string id, string first, string last, int godLevel, string salt = "")
        {
            Execute("INSERT INTO users (UUID, username, lastname, passwordHash, passwordSalt, created, lastLogin, godLevel, email) " +
                    "VALUES ('" + id + "', '" + first + "', '" + last + "', '481d54e75f53379df619b4576030a101', '" + salt + "', 1, 1, " + godLevel + ", '" + first.ToLowerInvariant() + "@example.org')", schema);
        }

        private string[] AccessArguments(string schema, params string[] command)
        {
            return command.Concat(new[] { "--host=" + m_container.Hostname, "--port=" + Port, "--schema=" + schema, "--user=root", "--password=halcyon-tool" }).ToArray();
        }

        private List<string> Grants(string schema, string userId)
        {
            return Query("SELECT CONCAT(scope, '|', IFNULL(via, '-'), '|', grantedBy) FROM " + schema + ".adminapi_account_scopes WHERE userId = '" + userId + "' ORDER BY scope");
        }

        [Test]
        public void TheUpgradeGrantsTheFullListToGodLevel250AndAboveAndNothingElseAndIsSafeTwice()
        {
            string schema = "tool_access_upgrade";
            MakeAnOldDatabase(schema);
            // A database made like the website's: the owner registered with god level 250 by a direct write, and no grant exists anywhere.
            const string nil = "00000000-0000-0000-0000-000000000000";
            AddUser(schema, "aaaaaaaa-0000-0000-0000-000000000250", "Owner", "TwoFifty", 250);
            AddUser(schema, "aaaaaaaa-0000-0000-0000-000000000255", "Top", "God", 255);
            AddUser(schema, "aaaaaaaa-0000-0000-0000-000000000249", "Near", "Miss", 249);
            AddUser(schema, "aaaaaaaa-0000-0000-0000-000000000000", "Plain", "Resident", 0);

            var result = RunTool(UpgradeArguments("core", schema));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(result.Output, Does.Contain("Applied core upgrade 7: adminapi-access-by-granted-scopes"));
            Assert.That(result.Output, Does.Contain("Applied core upgrade 15: remove-console-scopes"), "the same run takes the console scopes away again");
            string[] expected250 = s_upgradeScopes.Select(s => s + "|administrator|" + nil).ToArray();
            Assert.That(Grants(schema, "aaaaaaaa-0000-0000-0000-000000000250"), Is.EqualTo(expected250), "every scope that exists now, auth:login included, granted by nobody via administrator (the two console scopes upgrade 7 granted are gone)");
            Assert.That(Grants(schema, "aaaaaaaa-0000-0000-0000-000000000255"), Is.EqualTo(expected250));
            Assert.That(Grants(schema, "aaaaaaaa-0000-0000-0000-000000000249"), Is.Empty, "a lowered band gets nothing: the script cannot know the setting");
            Assert.That(Grants(schema, "aaaaaaaa-0000-0000-0000-000000000000"), Is.Empty);
            Assert.That(Query("SELECT CAST(COUNT(*) AS CHAR) FROM " + schema + ".adminapi_account_scopes"), Is.EqualTo(new[] { (2 * s_upgradeScopes.Length).ToString() }));

            // Run by hand again (the tool records a script, so remove its record; 15 with 7, or 7 would grant the console scopes back): nothing is granted twice and the rows are unchanged.
            Execute("DELETE FROM schema_version WHERE version IN (7, 15)", schema);
            Assert.That(RunTool(UpgradeArguments("core", schema)).ExitCode, Is.EqualTo(0));
            Assert.That(Query("SELECT CAST(COUNT(*) AS CHAR) FROM " + schema + ".adminapi_account_scopes"), Is.EqualTo(new[] { (2 * s_upgradeScopes.Length).ToString() }), "safe twice");
            Assert.That(Query("SELECT CAST(COUNT(*) AS CHAR) FROM " + schema + ".adminapi_role_templates"), Is.EqualTo(new[] { "0" }));
        }

        [Test]
        public void AFreshDatabaseHasTheAccessTablesEmptyAndRecordsCoreUpgradeSeven()
        {
            Assert.That(RunTool(InitArguments("core", "tool_fresh_access")).ExitCode, Is.EqualTo(0));

            Assert.That(Query("SELECT CAST(COUNT(*) AS CHAR) FROM tool_fresh_access.adminapi_account_scopes"), Is.EqualTo(new[] { "0" }), "a fresh grid has no grant: apply a template on the server");
            Assert.That(Query("SELECT CONCAT(series, ' ', version, ' ', name) FROM tool_fresh_access.schema_version WHERE version = 7"), Is.EqualTo(new[] { "core 7 adminapi-access-by-granted-scopes" }));
            Assert.That(RunTool(UpgradeArguments("core", "tool_fresh_access")).Output, Does.Contain("up to date"));
        }

        [Test]
        public void ApplyingAGrantingAndShowingAnAccountWorkAndRepeatSafely()
        {
            string schema = "tool_access_apply";
            Assert.That(RunTool(InitArguments("core", schema)).ExitCode, Is.EqualTo(0));
            const string id = "bbbbbbbb-0000-0000-0000-000000000001";
            AddUser(schema, id, "Site", "Operator", 0);

            var applied = RunTool(AccessArguments(schema, "--access-apply", "administrator", "--account", "Site Operator"));
            int count = AdminScopes.Administrator.Count;
            Assert.That(applied.ExitCode, Is.EqualTo(0), applied.Output);
            Assert.That(applied.Output, Does.Contain(count + " granted, 0 already held").And.Contain(id).And.Contain("op access.grant target " + id + " scope auth:login via administrator outcome granted"));
            Assert.That(applied.Output, Does.Not.Contain("Operator").And.Not.Contain("halcyon-tool"), "neither the name nor the database password is echoed");
            Assert.That(Grants(schema, id).Select(g => g.Split('|')[0]), Is.EquivalentTo(AdminScopes.Administrator), "administrator: every scope an account may hold, and no console scope (there is none)");

            var again = RunTool(AccessArguments(schema, "--access-apply", "administrator", "--account", "Site Operator"));
            Assert.That(again.Output, Does.Contain("0 granted, " + count + " already held"));

            // The remote console's two scopes are not scopes any more: the tool refuses them like any other name, and nothing is written.
            foreach (string removed in AdminScopes.Removed)
            {
                var refused = RunTool(AccessArguments(schema, "--access-grant", removed, "--account", "Site Operator"));
                Assert.That(refused.ExitCode, Is.EqualTo(1), refused.Output);
                Assert.That(refused.Output, Does.Contain("not a scope an account may hold"));
            }

            Assert.That(Grants(schema, id).Select(g => g.Split('|')[0]), Is.EquivalentTo(AdminScopes.Administrator), "nothing was granted");
            var grant = RunTool(AccessArguments(schema, "--access-remove", "grid:write", "--account", "Site Operator"));
            Assert.That(grant.ExitCode, Is.EqualTo(0), grant.Output);
            grant = RunTool(AccessArguments(schema, "--access-grant", "grid:write", "--account", "Site Operator"));
            Assert.That(grant.ExitCode, Is.EqualTo(0), grant.Output);
            Assert.That(grant.Output, Does.Contain("Granted grid:write"));
            Assert.That(RunTool(AccessArguments(schema, "--access-grant", "grid:write", "--account", "Site Operator")).Output, Does.Contain("already holds"));

            var show = RunTool(AccessArguments(schema, "--access-show", "--account", "Site Operator"));
            Assert.That(show.ExitCode, Is.EqualTo(0), show.Output);
            Assert.That(show.Output, Does.Contain("holds " + count + " scope(s) and can log in").And.Contain("process:control").And.Contain("via administrator"));

            var holders = RunTool(AccessArguments(schema, "--access-holders", "process:control"));
            Assert.That(holders.Output, Does.Contain("1 account(s) hold process:control").And.Contain(id));
        }

        [Test]
        public void AnAccessCommandThatCannotBeRightIsRefusedAndChangesNothing()
        {
            string schema = "tool_access_refuse";
            Assert.That(RunTool(InitArguments("core", schema)).ExitCode, Is.EqualTo(0));
            const string id = "bbbbbbbb-0000-0000-0000-000000000002";
            AddUser(schema, id, "Careful", "Person", 0);

            Assert.That(RunTool(AccessArguments(schema, "--access-grant", "region:self", "--account", "Careful Person")).ExitCode, Is.EqualTo(1), "region:self is never held by an account");
            Assert.That(RunTool(AccessArguments(schema, "--access-grant", "nonsense", "--account", "Careful Person")).ExitCode, Is.EqualTo(1));
            Assert.That(RunTool(AccessArguments(schema, "--access-apply", "no-such-template", "--account", "Careful Person")).ExitCode, Is.EqualTo(1));
            Assert.That(RunTool(AccessArguments(schema, "--access-apply", "observer", "--account", "Nobody Here")).Output, Does.Contain("no account with that name"));
            Assert.That(RunTool(AccessArguments(schema, "--access-apply", "observer", "--account", "OneWord")).ExitCode, Is.EqualTo(1));
            Assert.That(RunTool(AccessArguments(schema, "--access-apply", "observer")).ExitCode, Is.EqualTo(1), "an account is needed");
            Assert.That(RunTool(AccessArguments(schema, "--access-apply", "observer", "--access-show", "--account", "Careful Person")).ExitCode, Is.EqualTo(1), "one command at a time");
            Assert.That(RunTool(new[] { "--access-show", "--account", "Careful Person" }).ExitCode, Is.EqualTo(1), "a host and a user are needed");
            Assert.That(Grants(schema, id), Is.Empty);
        }

        [Test]
        public void AnAccountNameWithAFourByteCharacterIsJustNotFoundAndNeverReachesTheServer()
        {
            string schema = "tool_access_emoji";
            Assert.That(RunTool(InitArguments("core", schema)).ExitCode, Is.EqualTo(0));

            var result = RunTool(AccessArguments(schema, "--access-show", "--account", "Smile \U0001F600"));

            Assert.That(result.ExitCode, Is.EqualTo(1));
            Assert.That(result.Output, Does.Contain("There is no account with that name").And.Not.Contain("refused").And.Not.Contain("collation").And.Not.Contain("1267"));
        }

        [Test]
        public void AStrayGrantRowOfARemovedConsoleScopeIsRemovedByNameAndStillRefusedForGranting()
        {
            // A copy of the old code still running during a rolling upgrade can write a console grant after core upgrade 15 deleted them. It grants nothing, and
            // --access-remove names it one at a time; --access-grant still refuses it.
            string schema = "tool_access_stray";
            Assert.That(RunTool(InitArguments("core", schema)).ExitCode, Is.EqualTo(0));
            const string id = "bbbbbbbb-0000-0000-0000-000000000007";
            AddUser(schema, id, "Stray", "Row", 0);
            Assert.That(RunTool(AccessArguments(schema, "--access-apply", "observer", "--account", "Stray Row")).ExitCode, Is.EqualTo(0));
            string[] before = Grants(schema, id).ToArray();
            Execute("INSERT INTO adminapi_account_scopes (userId, scope, granted, grantedBy) VALUES ('" + id + "', 'console:execute', UTC_TIMESTAMP(), '00000000-0000-0000-0000-000000000000')", schema);
            Assert.That(Grants(schema, id), Has.Count.EqualTo(before.Length + 1));

            var refused = RunTool(AccessArguments(schema, "--access-grant", "console:execute", "--account", "Stray Row"));
            Assert.That(refused.ExitCode, Is.EqualTo(1), refused.Output);
            Assert.That(refused.Output, Does.Contain("not a scope an account may hold"));

            var loose = RunTool(AccessArguments(schema, "--access-remove", "CONSOLE:EXECUTE", "--account", "Stray Row"));
            Assert.That(loose.ExitCode, Is.EqualTo(1), "a loose spelling is not the name: " + loose.Output);

            var removed = RunTool(AccessArguments(schema, "--access-remove", "console:execute", "--account", "Stray Row"));
            Assert.That(removed.ExitCode, Is.EqualTo(0), removed.Output);
            Assert.That(removed.Output, Does.Contain("Removed 1 scope(s)"));
            Assert.That(Grants(schema, id), Is.EqualTo(before), "that row only; the observer's scopes stay");
        }

        [Test]
        public void TheFifteenthUpgradeKeepsTheRestOfAMixedTemplateAndLeavesItsHeaderRowAndAnEmptyOneToo()
        {
            // The migration deletes scope rows only (it is applied on this branch and is not changed): a custom template that names a console scope beside a real one keeps the real one, and a
            // template that named only console scopes is left as a header with no scopes (harmless: it applies nothing). The read-back drops the names too (AdminAccessStorageTests).
            string schema = "tool_access_mixed";
            Assert.That(RunTool(InitArguments("core", schema)).ExitCode, Is.EqualTo(0));
            Execute("INSERT INTO adminapi_role_templates (name, description, created, updated) VALUES ('mixed', 'ops', UTC_TIMESTAMP(), UTC_TIMESTAMP()), ('consoleonly', 'old', UTC_TIMESTAMP(), UTC_TIMESTAMP())", schema);
            Execute("INSERT INTO adminapi_role_template_scopes (template, scope) VALUES ('mixed', 'regions:read'), ('mixed', 'console:execute'), ('mixed', 'console:read'), ('consoleonly', 'console:execute')", schema);
            Execute("DELETE FROM schema_version WHERE version = 15", schema);

            var result = RunTool(UpgradeArguments("core", schema));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(result.Output, Does.Contain("Applied core upgrade 15: remove-console-scopes"));
            Assert.That(Query("SELECT CONCAT(template, '|', scope) FROM " + schema + ".adminapi_role_template_scopes ORDER BY template, scope"), Is.EqualTo(new[] { "mixed|regions:read" }), "the real scope stays, every console row goes");
            Assert.That(Query("SELECT name FROM " + schema + ".adminapi_role_templates ORDER BY name"), Is.EqualTo(new[] { "consoleonly", "mixed" }), "the header rows stay, the empty one included");
        }

        [Test]
        public void ALooselySpelledScopeIsRefusedByTheToolAndNothingIsRemovedOrRevoked()
        {
            string schema = "tool_access_loose";
            Assert.That(RunTool(InitArguments("core", schema)).ExitCode, Is.EqualTo(0));
            const string id = "bbbbbbbb-0000-0000-0000-000000000006";
            AddUser(schema, id, "Loose", "Typist", 0);
            Assert.That(RunTool(AccessArguments(schema, "--access-apply", "observer", "--account", "Loose Typist")).ExitCode, Is.EqualTo(0));

            foreach (string spelled in new[] { "AUTH:LOGIN", "auth:login ", "regions:rea" })
            {
                var result = RunTool(AccessArguments(schema, "--access-remove", spelled, "--account", "Loose Typist"));
                Assert.That(result.ExitCode, Is.EqualTo(1), result.Output);
                Assert.That(result.Output, Does.Contain("not a scope an account may hold, spelled exactly"));
            }

            Assert.That(Grants(schema, id).Select(g => g.Split('|')[0]), Is.EqualTo(AdminScopes.Observer.OrderBy(s => s, StringComparer.Ordinal).ToArray()));
            Assert.That(Query("SELECT CAST(COUNT(*) AS CHAR) FROM " + schema + ".adminapi_pending_revocations"), Is.EqualTo(new[] { "0" }), "nothing was removed, so nothing was revoked");
        }

        [Test]
        public void ACustomTemplateIsAppliedFromItsRows()
        {
            string schema = "tool_access_custom";
            Assert.That(RunTool(InitArguments("core", schema)).ExitCode, Is.EqualTo(0));
            const string id = "bbbbbbbb-0000-0000-0000-000000000003";
            AddUser(schema, id, "Custom", "Person", 0);
            Execute("INSERT INTO adminapi_role_templates (name, description, created, updated) VALUES ('region-watch', 'x', UTC_TIMESTAMP(), UTC_TIMESTAMP())", schema);
            Execute("INSERT INTO adminapi_role_template_scopes (template, scope) VALUES ('region-watch', 'auth:login'), ('region-watch', 'regions:read'), ('region-watch', 'gone:scope')", schema);

            var result = RunTool(AccessArguments(schema, "--access-apply", "region-watch", "--account", "Custom Person"));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(result.Output, Does.Contain("2 granted").And.Contain("1 skipped").And.Contain("gone:scope via region-watch outcome skipped"));
            Assert.That(Grants(schema, id).Select(g => g.Split('|')[0]), Is.EqualTo(new[] { "auth:login", "regions:read" }));
        }

        [Test]
        public void ACustomTemplateThatListsAScopeGrantedOneByOneIsAppliedWithoutItAndSaysItWasSkipped()
        {
            string schema = "tool_access_skip_one_by_one";
            Assert.That(RunTool(InitArguments("core", schema)).ExitCode, Is.EqualTo(0));
            const string id = "bbbbbbbb-0000-0000-0000-000000000009";
            AddUser(schema, id, "Direct", "Write", 0);
            // Only a direct database write can put it there: the route refuses such a template.
            Execute("INSERT INTO adminapi_role_templates (name, description, created, updated) VALUES ('sneaky', 'x', UTC_TIMESTAMP(), UTC_TIMESTAMP())", schema);
            Execute("INSERT INTO adminapi_role_template_scopes (template, scope) VALUES ('sneaky', 'auth:login'), ('sneaky', 'regions:read'), ('sneaky', 'users:authenticate')", schema);

            var result = RunTool(AccessArguments(schema, "--access-apply", "sneaky", "--account", "Direct Write"));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(result.Output, Does.Contain("2 granted").And.Contain("1 skipped"));
            Assert.That(result.Output, Does.Contain("users:authenticate via sneaky outcome skipped").And.Contain("granted one by one"));
            Assert.That(Grants(schema, id).Select(g => g.Split('|')[0]), Is.EqualTo(new[] { "auth:login", "regions:read" }), "the scope was not granted");
        }

        [Test]
        public void ARemovalRecordsTheRevocationWarnsOfALastHolderAndGrantingBackRestores()
        {
            string schema = "tool_access_remove";
            Assert.That(RunTool(InitArguments("core", schema)).ExitCode, Is.EqualTo(0));
            const string id = "bbbbbbbb-0000-0000-0000-000000000004";
            AddUser(schema, id, "Only", "Holder", 0);
            Assert.That(RunTool(AccessArguments(schema, "--access-apply", "observer", "--account", "Only Holder")).ExitCode, Is.EqualTo(0));

            var removed = RunTool(AccessArguments(schema, "--access-remove", "auth:login", "--account", "Only Holder"));

            Assert.That(removed.ExitCode, Is.EqualTo(0), removed.Output);
            Assert.That(removed.Output, Does.Contain("Warning: account " + id + " was the last holder of auth:login").And.Contain("Recorded the revocation").And.Contain("scope auth:login via - outcome removed"));
            Assert.That(Grants(schema, id).Select(g => g.Split('|')[0]), Is.EqualTo(AdminScopes.Observer.Where(s => s != AdminScopes.AuthLogin).OrderBy(s => s, StringComparer.Ordinal).ToArray()), "the prepared set is left");
            Assert.That(Query("SELECT CONCAT(userId, ' ', IF(notBefore > UNIX_TIMESTAMP() * 1000 - 60000, 'recent', 'old')) FROM " + schema + ".adminapi_pending_revocations"),
                Is.EqualTo(new[] { id + " recent" }), "a running API process collects this and revokes the account's tokens");

            Assert.That(RunTool(AccessArguments(schema, "--access-grant", "auth:login", "--account", "Only Holder")).ExitCode, Is.EqualTo(0));
            Assert.That(Grants(schema, id).Select(g => g.Split('|')[0]), Is.EqualTo(AdminScopes.Observer.OrderBy(s => s, StringComparer.Ordinal).ToArray()), "exactly what it had");

            var all = RunTool(AccessArguments(schema, "--access-remove", "all", "--account", "Only Holder"));
            Assert.That(all.Output, Does.Contain("Removed " + AdminScopes.Observer.Count + " scope(s)"));
            Assert.That(Grants(schema, id), Is.Empty);
            Assert.That(RunTool(AccessArguments(schema, "--access-remove", "all", "--account", "Only Holder")).Output, Does.Contain("holds nothing to remove"));
        }

        [Test]
        public void TheScopeGrantedOneByOneIsNotInAdministratorIsGrantedOnPurposeAndItsLastHolderIsRemovedWithNoWarning()
        {
            string schema = "tool_access_one_by_one";
            Assert.That(RunTool(InitArguments("core", schema)).ExitCode, Is.EqualTo(0));
            const string id = "bbbbbbbb-0000-0000-0000-000000000007";
            AddUser(schema, id, "Web", "Site", 0);

            var applied = RunTool(AccessArguments(schema, "--access-apply", "administrator", "--account", "Web Site"));
            Assert.That(applied.ExitCode, Is.EqualTo(0), applied.Output);
            Assert.That(Grants(schema, id).Select(g => g.Split('|')[0]), Does.Not.Contain("users:authenticate"), "the template never grants it");
            Assert.That(Grants(schema, id).Select(g => g.Split('|')[0]), Does.Contain("grid:read"));

            var granted = RunTool(AccessArguments(schema, "--access-grant", "users:authenticate", "--account", "Web Site"));
            Assert.That(granted.ExitCode, Is.EqualTo(0), granted.Output);
            Assert.That(Grants(schema, id).Select(g => g.Split('|')[0]), Does.Contain("users:authenticate"));

            var removed = RunTool(AccessArguments(schema, "--access-remove", "users:authenticate", "--account", "Web Site"));
            Assert.That(removed.ExitCode, Is.EqualTo(0), removed.Output);
            Assert.That(removed.Output, Does.Not.Contain("last holder"), "no last_holder for a scope granted one by one: nothing is left behind that the API cannot grant again by an operator");
            Assert.That(Grants(schema, id).Select(g => g.Split('|')[0]), Does.Not.Contain("users:authenticate"));
        }

        [Test]
        public void AnAccessCommandOnADatabaseThatHasNotHadTheUpgradeSaysToRunIt()
        {
            string schema = "tool_access_old";
            MakeAnOldDatabase(schema);
            AddUser(schema, "bbbbbbbb-0000-0000-0000-000000000005", "Early", "Bird", 0);

            var result = RunTool(AccessArguments(schema, "--access-show", "--account", "Early Bird"));

            Assert.That(result.ExitCode, Is.EqualTo(1));
            Assert.That(result.Output, Does.Contain("--upgrade --type core"));
        }
    }
}
