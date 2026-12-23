using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Halcyon.IntegrationTests.OperatorTooling;
using Halcyon.Security;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;
using Halcyon.Data.MySQL;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The admin API's grants and role templates in the core database (core upgrade 7, ADR 0036), through
    /// <see cref="MySQLAdminAccess"/>: what the login reads, what <c>hc-database</c> writes, and what the routes build on.
    /// </summary>
    [TestFixture]
    public class AdminAccessStorageTests
    {
        private static readonly Guid Operator = Guid.NewGuid();

        private static MySQLAdminAccess Open()
        {
            return AdminAccessSupport.Open();
        }

        private static Guid NewAccount()
        {
            string last = WebsiteAccountTests.UniqueSurname();
            return WebsiteAccountTests.RegisterLikeTheWebsite("Acc", last, "pw-" + last, "acc-" + last + "@example.org").Guid;
        }

        private static void Sql(string sql, params (string Name, object Value)[] parameters)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                {
                    foreach ((string name, object value) in parameters)
                        command.Parameters.AddWithValue(name, value);
                    command.ExecuteNonQuery();
                }
            }
        }

        [Test]
        public void AGrantIsStoredWithItsGrantorAndTemplateAndIsIdempotent()
        {
            Guid account = NewAccount();
            MySQLAdminAccess access = Open();

            (IReadOnlyList<string> granted, IReadOnlyList<string> held) = access.Grant(account, new[] { "regions:read", "users:read" }, Operator, "observer");
            (IReadOnlyList<string> again, IReadOnlyList<string> heldAgain) = access.Grant(account, new[] { "regions:read", "tokens:admin" }, Guid.Empty, null);

            Assert.That(granted, Is.EqualTo(new[] { "regions:read", "users:read" }));
            Assert.That(held, Is.Empty);
            Assert.That(again, Is.EqualTo(new[] { "tokens:admin" }));
            Assert.That(heldAgain, Is.EqualTo(new[] { "regions:read" }), "already held: said so, and the first grant's grantor and template are kept");
            IReadOnlyList<ScopeGrant> grants = access.GrantsOf(account);
            Assert.That(grants.Select(g => g.Scope), Is.EqualTo(new[] { "regions:read", "tokens:admin", "users:read" }), "by scope");
            ScopeGrant first = grants.Single(g => g.Scope == "regions:read");
            Assert.That(first.GrantedBy, Is.EqualTo(Operator));
            Assert.That(first.Via, Is.EqualTo("observer"));
            Assert.That(first.GrantedUtc, Is.EqualTo(DateTime.UtcNow).Within(TimeSpan.FromMinutes(5)));
            Assert.That(grants.Single(g => g.Scope == "tokens:admin").Via, Is.Null, "granted on its own");
        }

        [Test]
        public void AnAccountNeverGrantedAnythingHoldsNothing()
        {
            Assert.That(Open().GrantsOf(Guid.NewGuid()), Is.Empty);
        }

        [Test]
        public void RemovingOneScopeAndRemovingAllLeaveTheRest()
        {
            Guid account = NewAccount();
            MySQLAdminAccess access = Open();
            access.Grant(account, AdminScopes.AccountGrantable, Operator, null);

            Assert.That(access.Remove(account, "grid:write"), Is.True);
            Assert.That(access.Remove(account, "grid:write"), Is.False, "not held any more");
            Assert.That(access.GrantsOf(account).Select(g => g.Scope), Does.Not.Contain("grid:write").And.Contain("auth:login"));

            IReadOnlyList<string> removed = access.RemoveAll(account);
            Assert.That(removed, Has.Count.EqualTo(AdminScopes.AccountGrantable.Count - 1));
            Assert.That(access.GrantsOf(account), Is.Empty);
        }

        [Test]
        public void AStrayGrantRowOfARemovedConsoleScopeCanBeRemovedOnItsOwnAndStillCannotBeGranted()
        {
            // Core upgrade 15 deleted the console scopes' grants, but a copy of the old code still running during a rolling upgrade can write one afterwards. Such a row
            // grants nothing, yet it must be clearable one at a time (the removal paths used to refuse the name as "not a scope"). Granting it stays refused.
            Guid account = NewAccount();
            MySQLAdminAccess access = Open();
            access.Grant(account, new[] { AdminScopes.AuthLogin, AdminScopes.RegionsRead }, Operator, null);
            foreach (string removed in AdminScopes.Removed)
                Sql("INSERT INTO adminapi_account_scopes (userId, scope, granted, grantedBy) VALUES (@u, @s, UTC_TIMESTAMP(), @by)", ("@u", account.ToString()), ("@s", removed), ("@by", Operator.ToString()));

            Assert.That(access.Remove(account, "console:execute"), Is.True, "the stray row is removed by name");
            Assert.That(access.Remove(account, "console:execute"), Is.False, "and is not there any more");
            GuardedRemoval guarded = access.RemoveGuarded(account, new[] { "console:read" });
            Assert.That(guarded.LastHolderOf, Is.Null, "a removed scope has no last holder to protect");
            Assert.That(guarded.Removed, Is.EqualTo(new[] { "console:read" }));
            Assert.That(access.GrantsOf(account).Select(g => g.Scope), Is.EqualTo(new[] { AdminScopes.AuthLogin, AdminScopes.RegionsRead }), "nothing else changed");

            Assert.That(() => access.Grant(account, new[] { "console:execute" }, Operator, null), Throws.InstanceOf<ArgumentException>(), "a removed scope is still never granted");
            Assert.That(() => access.Remove(account, "Console:Execute"), Throws.InstanceOf<ArgumentException>(), "the name is matched exactly, as for any scope");
            Assert.That(() => access.RemoveGuarded(account, new[] { "console:execute " }), Throws.InstanceOf<ArgumentException>());
        }

        [Test]
        public void ARemoveGuardedThatNamesAStrayRowAndARealScopeRemovesBothAndStillGuardsTheRealOne()
        {
            Guid only = NewAccount();
            MySQLAdminAccess access = Open();
            Sql("DELETE FROM adminapi_account_scopes WHERE scope = @scope", ("@scope", AdminScopes.RegionsWrite));
            access.Grant(only, new[] { AdminScopes.AuthLogin, AdminScopes.RegionsWrite }, Operator, null);
            Sql("INSERT INTO adminapi_account_scopes (userId, scope, granted, grantedBy) VALUES (@u, 'console:execute', UTC_TIMESTAMP(), @by)", ("@u", only.ToString()), ("@by", Operator.ToString()));

            GuardedRemoval refused = access.RemoveGuarded(only, new[] { "console:execute", AdminScopes.RegionsWrite });
            Assert.That(refused.LastHolderOf, Is.EqualTo(AdminScopes.RegionsWrite), "the real scope's guard still fires");
            Assert.That(refused.Removed, Is.Empty, "all or none: the stray row stays too");
            Assert.That(access.GrantsOf(only).Select(g => g.Scope), Does.Contain("console:execute"));

            Assert.That(access.RemoveGuarded(only, new[] { "console:execute" }).Removed, Is.EqualTo(new[] { "console:execute" }));
            Assert.That(access.GrantsOf(only).Select(g => g.Scope), Is.EqualTo(new[] { AdminScopes.AuthLogin, AdminScopes.RegionsWrite }));
        }

        [Test]
        public void ARemovalThatWouldLeaveAScopeWithNoHolderIsRefusedAndRemovesNothing()
        {
            Guid only = NewAccount();
            Guid other = NewAccount();
            MySQLAdminAccess access = Open();
            // A scope nobody else holds in this database: removing the last holder of it must be refused, naming it.
            string scope = AdminScopes.AccessWrite;
            Sql("DELETE FROM adminapi_account_scopes WHERE scope = @scope", ("@scope", scope));
            access.Grant(only, new[] { scope, "regions:read", AdminScopes.AuthLogin }, Operator, null);   // a holder is an account that can log in (second amendment)

            GuardedRemoval refused = access.RemoveGuarded(only, new[] { "regions:read", scope });

            Assert.That(refused.LastHolderOf, Is.EqualTo(scope));
            Assert.That(refused.Removed, Is.Empty);
            Assert.That(access.GrantsOf(only).Select(g => g.Scope), Is.EqualTo(new[] { scope, AdminScopes.AuthLogin, "regions:read" }), "whole request refused: nothing changed (by scope)");

            access.Grant(other, new[] { scope, AdminScopes.AuthLogin }, Operator, null);
            GuardedRemoval allowed = access.RemoveGuarded(only, new[] { "regions:read", scope });

            Assert.That(allowed.LastHolderOf, Is.Null);
            Assert.That(allowed.Removed, Is.EquivalentTo(new[] { "regions:read", scope }));
            Assert.That(access.CountHolders(scope), Is.EqualTo(1));
            Assert.That(access.RemoveGuarded(other, new[] { scope }).LastHolderOf, Is.EqualTo(scope), "the last one cannot go");
        }

        [Test]
        public void AScopeGrantedOneByOneIsRemovedFromItsLastHolderWhateverElseTheRequestHolds()
        {
            const string scope = "users:authenticate";
            Guid only = NewAccount();
            MySQLAdminAccess access = Open();
            Sql("DELETE FROM adminapi_account_scopes WHERE scope = @scope", ("@scope", scope));
            access.Grant(only, new[] { scope, AdminScopes.AuthLogin }, Operator, null);
            Assert.That(access.CountHolders(scope), Is.EqualTo(1), "the premise: one holder that counts");

            GuardedRemoval removed = access.RemoveGuarded(only, new[] { scope });

            Assert.That(removed.LastHolderOf, Is.Null, "no last_holder for a scope granted one by one");
            Assert.That(removed.Removed, Is.EqualTo(new[] { scope }));
            Assert.That(access.GrantsOf(only).Select(g => g.Scope), Is.EqualTo(new[] { AdminScopes.AuthLogin }));
        }

        [Test]
        public void RemovingLoginStopsAnAccountCountingForEveryScopeButTheOneGrantedOneByOneIsNotChecked()
        {
            const string scope = "users:authenticate";
            Guid only = NewAccount();
            Guid other = NewAccount();
            MySQLAdminAccess access = Open();
            Sql("DELETE FROM adminapi_account_scopes WHERE scope = @scope", ("@scope", scope));
            Sql("DELETE FROM adminapi_account_scopes WHERE scope = @scope", ("@scope", AdminScopes.RegionsWrite));
            access.Grant(other, new[] { AdminScopes.AuthLogin }, Operator, null);
            access.Grant(only, new[] { scope, AdminScopes.AuthLogin }, Operator, null);

            // Without auth:login the account stops counting as a holder of what else it holds: the scope granted one by one is not checked.
            GuardedRemoval removed = access.RemoveGuarded(only, new[] { AdminScopes.AuthLogin });
            Assert.That(removed.LastHolderOf, Is.Null);
            Assert.That(removed.Removed, Is.EqualTo(new[] { AdminScopes.AuthLogin }));

            // A scope that is guarded still refuses, and by its own name.
            access.Grant(only, new[] { AdminScopes.AuthLogin, AdminScopes.RegionsWrite }, Operator, null);
            Assert.That(access.RemoveGuarded(only, new[] { AdminScopes.AuthLogin }).LastHolderOf, Is.EqualTo(AdminScopes.RegionsWrite));
        }

        [TestCase("REGIONS:READ")]
        [TestCase("regions:read ")]
        [TestCase(" regions:read")]
        [TestCase("regions:read\n")]
        [TestCase("regions:rea")]
        [TestCase("")]
        public void AScopeThatIsNotExactlyAScopeNameIsRefusedEverywhereAndNothingChanges(string spelled)
        {
            // The scope column's collation ignores case and trailing spaces, so a loose spelling would remove (or find a holder for) the exact name:
            // every write refuses anything that is not exactly a scope an account may hold.
            Guid only = NewAccount();
            MySQLAdminAccess access = Open();
            string scope = AdminScopes.RegionsRead;
            Sql("DELETE FROM adminapi_account_scopes WHERE scope = @scope", ("@scope", scope));
            access.Grant(only, new[] { scope, AdminScopes.AuthLogin }, Operator, null);

            Assert.That(() => access.RemoveGuarded(only, new[] { spelled }), Throws.InstanceOf<ArgumentException>());
            Assert.That(() => access.Remove(only, spelled), Throws.InstanceOf<ArgumentException>());
            Assert.That(() => access.Grant(only, new[] { spelled }, Operator, null), Throws.InstanceOf<ArgumentException>());

            Assert.That(access.GrantsOf(only).Select(g => g.Scope), Is.EqualTo(new[] { AdminScopes.AuthLogin, scope }), "unchanged");
            Assert.That(access.RemoveGuarded(only, new[] { scope }).LastHolderOf, Is.EqualTo(scope), "the guard still fires for the exact name");
        }

        [Test]
        public void TheGuardCountsHoldersOfTheExactStoredNameNotOfAStrayRowThatDiffersByCase()
        {
            Guid only = NewAccount();
            Guid stray = NewAccount();
            MySQLAdminAccess access = Open();
            Sql("DELETE FROM adminapi_account_scopes WHERE scope = @scope", ("@scope", AdminScopes.AuthLogin));
            access.Grant(only, new[] { AdminScopes.AuthLogin }, Operator, null);
            Sql("INSERT INTO adminapi_account_scopes (userId, scope, granted, grantedBy) VALUES (@u, 'AUTH:LOGIN', UTC_TIMESTAMP(), @by)", ("@u", stray.ToString()), ("@by", Operator.ToString()));

            Assert.That(access.CountHolders(AdminScopes.AuthLogin), Is.EqualTo(1), "a row spelled in capitals is not a holder of auth:login");
            Assert.That(access.RemoveGuarded(only, new[] { AdminScopes.AuthLogin }).LastHolderOf, Is.EqualTo(AdminScopes.AuthLogin), "so the last real holder cannot go");
            Assert.That(access.GrantsOf(only).Select(g => g.Scope), Is.EqualTo(new[] { AdminScopes.AuthLogin }));
            Sql("DELETE FROM adminapi_account_scopes WHERE userId = @u", ("@u", stray.ToString()));
        }

        [Test]
        public void AGrantForAnAccountThatDoesNotExistOrWithATooLongLabelStoresNothingAndIsNotReportedAsHeld()
        {
            Guid ghost = Guid.NewGuid();
            Guid real = NewAccount();
            MySQLAdminAccess access = Open();

            Assert.That(() => access.Grant(ghost, new[] { AdminScopes.UsersRead }, Operator, null), Throws.InstanceOf<InvalidOperationException>(), "no dangling row for a missing account");
            Assert.That(access.GrantsOf(ghost), Is.Empty);
            Assert.That(() => access.Grant(real, new[] { AdminScopes.UsersRead }, Operator, new string('x', 33)), Throws.InstanceOf<ArgumentException>(), "via is 32 characters at most");
            Assert.That(access.GrantsOf(real), Is.Empty, "refused before the insert, so not truncated and not counted as already held");
        }

        [Test]
        public void ABlockedOrMissingAccountIsNotAHolder()
        {
            Guid blocked = NewAccount();
            Guid hardBlocked = NewAccount();
            Guid live = NewAccount();
            Guid gone = Guid.NewGuid();
            MySQLAdminAccess access = Open();
            string scope = AdminScopes.UsersWrite;
            Sql("DELETE FROM adminapi_account_scopes WHERE scope = @scope", ("@scope", scope));
            foreach (Guid holder in new[] { blocked, hardBlocked, live })
                access.Grant(holder, new[] { scope, AdminScopes.AuthLogin }, Operator, null);
            Sql("INSERT INTO adminapi_account_scopes (userId, scope, granted, grantedBy) VALUES (@u, @scope, UTC_TIMESTAMP(), @by)",
                ("@u", gone.ToString()), ("@scope", scope), ("@by", Operator.ToString()));   // an account that was deleted since: Grant would refuse it

            Sql("UPDATE users SET passwordSalt = email WHERE UUID = @id", ("@id", blocked.ToString()));      // the website's block
            Sql("UPDATE users SET passwordHash = 'NoPass' WHERE UUID = @id", ("@id", hardBlocked.ToString()));   // its other marker

            Assert.That(access.CountHolders(scope), Is.EqualTo(1), "only the live account counts");
            IReadOnlyList<ScopeHolder> holders = access.HoldersOf(scope, 0, 10);
            Assert.That(holders.Single(h => h.UserId == live).Counts, Is.True);
            Assert.That(holders.Where(h => h.UserId != live).Select(h => h.Counts), Is.All.False);

            Assert.That(access.RemoveGuarded(live, new[] { scope }).LastHolderOf, Is.EqualTo(scope), "blocking the others left this one the last holder");
            Assert.That(access.RemoveGuarded(blocked, new[] { scope }).Removed, Is.EqualTo(new[] { scope }), "a blocked account's scope can go: it holds nothing that counts");
        }

        [Test]
        public void AnAccountThatCannotLogInIsNotAHolderBecauseItCannotUseTheScope()
        {
            // ADR 0036, second amendment: a holder exists, is not blocked and holds auth:login.
            Guid withLogin = NewAccount();
            Guid withoutLogin = NewAccount();
            MySQLAdminAccess access = Open();
            string scope = AdminScopes.RegionsWrite;
            Sql("DELETE FROM adminapi_account_scopes WHERE scope = @scope", ("@scope", scope));
            access.Grant(withLogin, new[] { scope, AdminScopes.AuthLogin }, Operator, null);
            access.Grant(withoutLogin, new[] { scope }, Operator, null);

            Assert.That(access.CountHolders(scope), Is.EqualTo(1));
            Assert.That(access.HoldersOf(scope, 0, 10).Single(h => h.UserId == withoutLogin).Counts, Is.False, "it holds the row, and cannot log in");
            Assert.That(access.RemoveGuarded(withLogin, new[] { scope }).LastHolderOf, Is.EqualTo(scope), "the one that can log in is the last holder");
            Assert.That(access.RemoveGuarded(withoutLogin, new[] { scope }).Removed, Is.EqualTo(new[] { scope }), "one that counts for nothing can go");

            access.Grant(withoutLogin, new[] { scope, AdminScopes.AuthLogin }, Operator, null);
            Assert.That(access.CountHolders(scope), Is.EqualTo(2));
            Assert.That(access.RemoveGuarded(withLogin, new[] { scope }).LastHolderOf, Is.Null, "now there is another");
        }

        [Test]
        public void RemovingAuthLoginOfTheOnlyAccountThatCanUseAScopeIsRefusedNamingThatScope()
        {
            Guid usable = NewAccount();
            Guid cannotLogIn = NewAccount();
            Guid reserve = NewAccount();
            MySQLAdminAccess access = Open();
            string scope = AdminScopes.UsersWrite;
            Sql("DELETE FROM adminapi_account_scopes WHERE scope = @scope", ("@scope", scope));
            access.Grant(reserve, new[] { AdminScopes.AuthLogin }, Operator, null);   // someone else can log in, so auth:login itself is not the last
            access.Grant(usable, new[] { scope, AdminScopes.AuthLogin }, Operator, null);
            access.Grant(cannotLogIn, new[] { scope }, Operator, null);

            GuardedRemoval refused = access.RemoveGuarded(usable, new[] { AdminScopes.AuthLogin });

            Assert.That(refused.LastHolderOf, Is.EqualTo(scope), "without auth:login the account stops being a holder of everything else it holds");
            Assert.That(access.GrantsOf(usable).Select(g => g.Scope), Is.EqualTo(new[] { AdminScopes.AuthLogin, scope }), "nothing was removed");
        }

        [Test]
        public void ARemovalOfSeveralScopesWhereOnlyALaterOneIsLastHeldIsAllOrNone()
        {
            Guid target = NewAccount();
            Guid reserve = NewAccount();
            MySQLAdminAccess access = Open();
            string[] scopes = { AdminScopes.AuthLogin, AdminScopes.RegionsRead, AdminScopes.TokensAdmin, AdminScopes.UsersRead };
            Sql("DELETE FROM adminapi_account_scopes WHERE scope = @scope", ("@scope", AdminScopes.TokensAdmin));
            access.Grant(reserve, new[] { AdminScopes.AuthLogin, AdminScopes.RegionsRead, AdminScopes.UsersRead }, Operator, null);   // everything but tokens:admin has another holder
            access.Grant(target, scopes, Operator, null);

            GuardedRemoval refused = access.RemoveGuarded(target, scopes);

            Assert.That(refused.LastHolderOf, Is.EqualTo(AdminScopes.TokensAdmin));
            Assert.That(refused.Removed, Is.Empty);
            Assert.That(access.GrantsOf(target).Select(g => g.Scope), Is.EqualTo(scopes.OrderBy(sc => sc, StringComparer.Ordinal)), "the earlier scopes were not removed: the deletes are all or none");
        }

        [Test]
        public void TheHolderQueriesUseTheScopeIndexAndStillMatchTheExactSpellingOnly()
        {
            // The plain comparison lets the index on scope serve the lookup; the binary one beside it keeps only the exact spelling.
            Guid account = NewAccount();
            Guid stray = NewAccount();
            MySQLAdminAccess access = Open();
            Sql("DELETE FROM adminapi_account_scopes WHERE scope = @scope", ("@scope", AdminScopes.UsersRead));
            access.Grant(account, new[] { AdminScopes.UsersRead, AdminScopes.AuthLogin }, Operator, null);
            Sql("INSERT INTO adminapi_account_scopes (userId, scope, granted, grantedBy) VALUES (@u, 'USERS:READ', UTC_TIMESTAMP(), @by)", ("@u", stray.ToString()), ("@by", Operator.ToString()));
            try
            {
                Assert.That(access.HoldersOf(AdminScopes.UsersRead, 0, 10).Select(h => h.UserId), Is.EqualTo(new[] { account }), "the stray row in capitals is not a holder");
                Assert.That(Explain("SELECT userId FROM adminapi_account_scopes WHERE scope = 'users:read' AND BINARY scope = BINARY 'users:read' ORDER BY userId"),
                    Does.Contain("IDX_scope").Or.Contain("PRIMARY"), "the holder query is not a scan that ignores the index");
            }
            finally
            {
                Sql("DELETE FROM adminapi_account_scopes WHERE userId = @u", ("@u", stray.ToString()));
            }
        }

        private static string Explain(string sql)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("EXPLAIN " + sql, connection))
                using (MySqlDataReader reader = command.ExecuteReader())
                {
                    List<string> keys = new List<string>();
                    while (reader.Read())
                        keys.Add(Convert.ToString(reader["possible_keys"]) + "|" + Convert.ToString(reader["key"]));
                    return string.Join(";", keys);
                }
            }
        }

        [Test]
        public async Task TwoRemovalsAtOnceCannotBothPassTheLastHolderCheck()
        {
            // The check is made with the holders' rows locked: two requests that each see the other holder still there cannot both remove.
            for (int round = 0; round < 8; round++)
            {
                Guid a = NewAccount();
                Guid b = NewAccount();
                MySQLAdminAccess access = Open();
                string scope = AdminScopes.RegionsWrite;
                Sql("DELETE FROM adminapi_account_scopes WHERE scope = @scope", ("@scope", scope));
                access.Grant(a, new[] { scope, AdminScopes.AuthLogin }, Operator, null);
                access.Grant(b, new[] { scope, AdminScopes.AuthLogin }, Operator, null);

                using System.Threading.Barrier start = new System.Threading.Barrier(2);
                Task<GuardedRemoval> first = Task.Run(() => { start.SignalAndWait(); return Open().RemoveGuarded(a, new[] { scope }); });
                Task<GuardedRemoval> second = Task.Run(() => { start.SignalAndWait(); return Open().RemoveGuarded(b, new[] { scope }); });
                GuardedRemoval[] results = await Task.WhenAll(first, second);

                Assert.That(results.Count(r => r.LastHolderOf == null), Is.EqualTo(1), "round " + round + ": exactly one removal went through");
                Assert.That(results.Count(r => r.LastHolderOf == scope), Is.EqualTo(1), "round " + round + ": the other was refused");
                Assert.That(access.CountHolders(scope), Is.EqualTo(1), "round " + round + ": a holder is left");
            }
        }

        [Test]
        public void ACustomTemplateIsAListThatIsCopiedAndEditingOrDeletingItChangesNoAccount()
        {
            Guid account = NewAccount();
            MySQLAdminAccess access = Open();
            string name = "tpl-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            access.PutTemplate(name, "watches regions \U0001F440", new[] { "auth:login", "regions:read" });

            RoleTemplate resolved = access.Resolve(name);
            Assert.That(resolved.BuiltIn, Is.False);
            Assert.That(resolved.Scopes, Is.EqualTo(new[] { "auth:login", "regions:read" }));
            StoredRoleTemplate stored = access.Template(name);
            Assert.That(stored.Description, Is.EqualTo("watches regions \U0001F440"), "a four-byte character survives: utf8mb4");

            ApplyPlan plan = AdminScopes.PlanApply(access.GrantsOf(account).Select(g => g.Scope), resolved);
            access.Grant(account, plan.ToGrant, Operator, resolved.Name);
            string[] before = access.GrantsOf(account).Select(g => g.Scope + "|" + g.Via).ToArray();

            access.PutTemplate(name, "now grants more", new[] { "auth:login", "regions:read", "tokens:admin", "scopes:from-the-future" });
            Assert.That(access.GrantsOf(account).Select(g => g.Scope + "|" + g.Via), Is.EqualTo(before), "editing a template changes no account");
            Assert.That(access.Template(name).CreatedUtc, Is.EqualTo(stored.CreatedUtc), "creation time is kept");
            Assert.That(AdminScopes.PlanApply(access.GrantsOf(account).Select(g => g.Scope), access.Resolve(name)).Skipped, Is.EqualTo(new[] { "scopes:from-the-future" }),
                "a stored template that names a scope the code does not know keeps it in the row and skips it when applied");

            Assert.That(access.DeleteTemplate(name), Is.True);
            Assert.That(access.DeleteTemplate(name), Is.False);
            Assert.That(access.Template(name), Is.Null);
            Assert.That(access.Resolve(name), Is.Null);
            Assert.That(access.GrantsOf(account).Select(g => g.Scope + "|" + g.Via), Is.EqualTo(before), "deleting a template changes no account");
            Assert.That(access.Templates().Any(t => t.Name == name), Is.False);
        }

        [Test]
        public void ABuiltInTemplateIsTheCodesAndCannotBeShadowedByARow()
        {
            MySQLAdminAccess access = Open();
            Sql("INSERT INTO adminapi_role_templates (name, description, created, updated) VALUES ('observer', 'a planted row', UTC_TIMESTAMP(), UTC_TIMESTAMP()) ON DUPLICATE KEY UPDATE description = 'a planted row'");
            Sql("DELETE FROM adminapi_role_template_scopes WHERE template = 'observer'");
            Sql("INSERT INTO adminapi_role_template_scopes (template, scope) VALUES ('observer', 'tokens:admin')");
            try
            {
                RoleTemplate resolved = access.Resolve("observer");

                Assert.That(resolved.BuiltIn, Is.True, "a row cannot replace a built-in template");
                Assert.That(resolved.Scopes, Is.EqualTo(AdminScopes.Observer));
                Assert.That(access.Resolve("not a template name!"), Is.Null);
            }
            finally
            {
                Sql("DELETE FROM adminapi_role_templates WHERE name = 'observer'");
                Sql("DELETE FROM adminapi_role_template_scopes WHERE template = 'observer'");
            }
        }

        [Test]
        public void ACustomTemplateThatStillNamesTheRemovedConsoleScopesIsReadWithoutThemAndTheNamesAreLoggedOnce()
        {
            // The remote console and its two scopes are gone. Core upgrade 15 deletes the template rows that name them; a row that is there anyway (written by hand, or
            // by a copy of the old code that was still running) is read back without those two names, the rest of the template is kept, and the process says so once per name.
            string name = "t-" + Guid.NewGuid().ToString("N").Substring(0, 10);
            Sql("INSERT INTO adminapi_role_templates (name, description, created, updated) VALUES (@n, 'was ops', UTC_TIMESTAMP(), UTC_TIMESTAMP())", ("@n", name));
            foreach (string scope in new[] { "regions:read", "console:execute", "console:read" })
                Sql("INSERT INTO adminapi_role_template_scopes (template, scope) VALUES (@n, @s)", ("@n", name), ("@s", scope));

            log4net.Appender.MemoryAppender memory = new log4net.Appender.MemoryAppender();
            log4net.Repository.Hierarchy.Hierarchy repository = (log4net.Repository.Hierarchy.Hierarchy)log4net.LogManager.GetRepository(typeof(MySQLAdminAccess).Assembly);
            log4net.Core.Level before = repository.Root.Level;
            repository.Root.AddAppender(memory);
            repository.Root.Level = log4net.Core.Level.All;
            repository.Configured = true;
            try
            {
                MySQLAdminAccess.ForgetNamedRemovedScopes();
                MySQLAdminAccess access = Open();

                Assert.That(access.Template(name).Scopes, Is.EqualTo(new[] { "regions:read" }), "one template, by name");
                Assert.That(access.Templates().Single(t => t.Name == name).Scopes, Is.EqualTo(new[] { "regions:read" }), "the list");
                RoleTemplate resolved = access.Resolve(name);
                Assert.That(resolved.Scopes, Is.EqualTo(new[] { "regions:read" }));
                ApplyPlan plan = AdminScopes.PlanApply(Array.Empty<string>(), resolved);
                Assert.That(plan.ToGrant, Is.EqualTo(new[] { "regions:read" }), "applying it grants the rest and nothing else");
                Assert.That(plan.Skipped, Is.Empty, "the dropped names are gone, not skipped and reported on every apply");

                string[] lines = memory.GetEvents().Select(e => e.RenderedMessage).ToArray();
                Assert.That(lines.Count(l => l.Contains("console:execute") && l.Contains("removed")), Is.EqualTo(1), "named once, not on every read");
                Assert.That(lines.Count(l => l.Contains("console:read") && l.Contains("removed")), Is.EqualTo(1));
            }
            finally
            {
                repository.Root.RemoveAppender(memory);
                repository.Root.Level = before;
                Sql("DELETE FROM adminapi_role_template_scopes WHERE template = @n", ("@n", name));
                Sql("DELETE FROM adminapi_role_templates WHERE name = @n", ("@n", name));
            }
        }

        [Test]
        public void ADatabaseWithoutTheGrantsTableIsLoggedLoudlyAndGrantsNothingInsteadOfFailing()
        {
            // Core upgrade 7 not run: the login's source of grants says so in the log and answers "nothing granted" (the ordinary 401), not an exception.
            string schema = "halcyon_nogrants_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            Sql("CREATE DATABASE `" + schema + "`");
            log4net.Appender.MemoryAppender memory = new log4net.Appender.MemoryAppender();
            log4net.Repository.Hierarchy.Hierarchy repository = (log4net.Repository.Hierarchy.Hierarchy)log4net.LogManager.GetRepository(typeof(Halcyon.AdminApi.AdminApiServer).Assembly);
            log4net.Core.Level before = repository.Root.Level;
            repository.Root.AddAppender(memory);
            repository.Root.Level = log4net.Core.Level.All;
            repository.Configured = true;
            try
            {
                Halcyon.AdminApi.Auth.AdminApiHosting.ResetMissingTableLogForTests();
                Func<Guid, IReadOnlyList<string>> grants = Halcyon.AdminApi.Auth.AdminApiHosting.GrantsFrom(HalcyonDatabase.ServerConnectionString + "Database=" + schema + ";");

                Assert.That(grants(Guid.NewGuid()), Is.Empty);
                Assert.That(grants(Guid.NewGuid()), Is.Empty);
                string[] errors = memory.GetEvents().Where(e => e.Level == log4net.Core.Level.Error).Select(e => e.RenderedMessage).ToArray();
                Assert.That(errors, Has.Length.EqualTo(1), "once, not on every login");
                Assert.That(errors[0], Does.Contain("core upgrade 7 has not been run").And.Contain("hc-database --upgrade --type core"));
            }
            finally
            {
                repository.Root.RemoveAppender(memory);
                repository.Root.Level = before;
                Sql("DROP DATABASE `" + schema + "`");
            }
        }

        [Test]
        public void TheAccessTablesAreUtf8mb4AndTheGrantColumnsAreTheOnesTheCodeReads()
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(
                    "SELECT table_name, GROUP_CONCAT(column_name ORDER BY ordinal_position), MIN(collation_name), MAX(collation_name) FROM information_schema.columns " +
                    "WHERE table_schema = DATABASE() AND table_name LIKE 'adminapi\\_%' AND character_set_name IS NOT NULL GROUP BY table_name ORDER BY table_name", connection))
                using (MySqlDataReader reader = command.ExecuteReader())
                {
                    Dictionary<string, string> columns = new Dictionary<string, string>();
                    while (reader.Read())
                    {
                        columns[reader.GetString(0)] = reader.GetString(1);
                        if (reader.GetString(0) != "adminapi_pending_revocations")
                            Assert.That(new[] { reader.GetString(2), reader.GetString(3) }, Is.All.EqualTo("utf8mb4_unicode_520_ci"), reader.GetString(0));
                    }

                    Assert.That(columns["adminapi_account_scopes"], Is.EqualTo("userId,scope,grantedBy,via"));
                    Assert.That(columns["adminapi_role_templates"], Is.EqualTo("name,description"));
                    Assert.That(columns["adminapi_role_template_scopes"], Is.EqualTo("template,scope"));
                }
            }
        }
    }
}
