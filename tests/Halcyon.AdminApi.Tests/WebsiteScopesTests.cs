using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Jobs;
using Halcyon.AdminApi.Operations;
using Halcyon.AdminApi.Tokens;
using Halcyon.Security;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// The two scopes a website's account jobs use, the scopes that are granted one by one, the rate class of the password check and the docs that say so (ADR 0052 point 3):
    /// <c>users:authenticate</c> is in no template, <c>grid:read</c> is in <c>administrator</c> and not in <c>observer</c>.
    /// </summary>
    [TestFixture]
    public sealed class WebsiteScopesTests
    {
        private const string Authenticate = "users:authenticate";
        private const string GridRead = "grid:read";

        [TestCase(Authenticate)]
        [TestCase(GridRead)]
        public void ANewScopeIsKnownAndAServiceTokenAndAnAccountMayHoldIt(string scope)
        {
            Assert.That(AdminScopes.IsKnown(scope), Is.True);
            Assert.That(AdminScopes.All, Does.Contain(scope));
            Assert.That(AdminScopes.Grantable, Does.Contain(scope), "a website's token must be able to carry it");
            Assert.That(AdminScopes.AccountGrantable, Does.Contain(scope));
            Assert.That(AdminScopes.CanBeHeld(scope), Is.True);
            Assert.That(AdminScopes.LooksLikeAScope(scope), Is.True);
        }

        [Test]
        public void TheScopesGrantedOneByOneAreExactlyTheOneName()
        {
            Assert.That(AdminScopes.GrantedOneByOne, Is.EqualTo(new[] { Authenticate }));
            Assert.That(AdminScopes.IsGrantedOneByOne(Authenticate), Is.True);
            Assert.That(AdminScopes.IsGrantedOneByOne(GridRead), Is.False);
            Assert.That(AdminScopes.IsGrantedOneByOne(AdminScopes.UsersWrite), Is.False);
            Assert.That(AdminScopes.IsGrantedOneByOne(null), Is.False);
            Assert.That(AdminScopes.AccountGrantable, Is.SupersetOf(AdminScopes.GrantedOneByOne), "a scope granted one by one is one an account may hold");
        }

        [Test]
        public void AdministratorIsEveryScopeAnAccountMayHoldLessTheScopesGrantedOneByOne()
        {
            RoleTemplate administrator = AdminScopes.BuiltIn(AdminScopes.AdministratorName);

            Assert.That(administrator.Scopes, Is.EquivalentTo(AdminScopes.AccountGrantable.Where(s => !AdminScopes.GrantedOneByOne.Contains(s))),
                "the rule: every account-grantable scope, less the list; a scope added later is in the template unless it is on the list");
            Assert.That(administrator.Scopes, Does.Not.Contain(Authenticate));
            Assert.That(administrator.Scopes, Does.Contain(GridRead));
            Assert.That(AdminScopes.Administrator, Is.EquivalentTo(administrator.Scopes));
            Assert.That(Scopes.Administrator, Is.EquivalentTo(administrator.Scopes), "the routes' copy says the same");
        }

        [Test]
        public void ApplyingAdministratorNeverGrantsAScopeGrantedOneByOneAndNeedsNeitherToApply()
        {
            RoleTemplate administrator = AdminScopes.BuiltIn(AdminScopes.AdministratorName);

            Assert.That(AdminScopes.PlanApply(Array.Empty<string>(), administrator).ToGrant, Does.Not.Contain(Authenticate));
            Assert.That(AdminScopes.PlanApply(new[] { Authenticate }, administrator).AlreadyHeld, Does.Not.Contain(Authenticate), "it is not on the list, so it is not 'already held' either");
            Assert.That(AdminScopes.EscalationByApplying(AdminScopes.Administrator, administrator), Is.Empty, "a holder of the template's scopes may apply it, whether or not they hold users:authenticate");
        }

        [Test]
        public void ACustomTemplateThatListsAScopeGrantedOneByOneSkipsItAndReportsItWhateverTheAccountHolds()
        {
            RoleTemplate custom = new RoleTemplate("sneaky", "x", new[] { AdminScopes.AuthLogin, Authenticate, AdminScopes.RegionsRead }, false);

            ApplyPlan fresh = AdminScopes.PlanApply(Array.Empty<string>(), custom);
            ApplyPlan holder = AdminScopes.PlanApply(new[] { Authenticate }, custom);

            Assert.That(fresh.ToGrant, Is.EqualTo(new[] { AdminScopes.AuthLogin, AdminScopes.RegionsRead }));
            Assert.That(fresh.Skipped, Is.EqualTo(new[] { Authenticate }));
            Assert.That(holder.Skipped, Is.EqualTo(new[] { Authenticate }), "skipped, not 'already held', and not granted again");
            Assert.That(holder.AlreadyHeld, Does.Not.Contain(Authenticate));
        }

        [Test]
        public void ObserverHasNeitherNewScope()
        {
            Assert.That(AdminScopes.Observer, Does.Not.Contain(GridRead));
            Assert.That(AdminScopes.Observer, Does.Not.Contain(Authenticate));
        }

        [Test]
        public void TheTakeoverRuleStillNeedsEveryScopeAnAccountHoldsIncludingOneGrantedOneByOne()
        {
            // An administrator (without users:authenticate) cannot manage the website's account that holds it: the rule is unchanged and counts the new scope.
            string[] administrator = AdminScopes.Administrator.ToArray();
            string[] website = { AdminScopes.AuthLogin, AdminScopes.TokensAdmin, Authenticate };

            Assert.That(AdminScopes.EscalationByTakingOver(administrator, website), Is.EqualTo(new[] { Authenticate }));
            Assert.That(AdminScopes.EscalationByTakingOver(administrator.Concat(new[] { Authenticate }), website), Is.Empty);
        }

        [Test]
        public void AScopeGrantedOneByOneHasNoLastHolderGuard()
        {
            Assert.That(AdminScopes.HasLastHolderGuard(Authenticate), Is.False);
            Assert.That(AdminScopes.HasLastHolderGuard(GridRead), Is.True);
            Assert.That(AdminScopes.HasLastHolderGuard(AdminScopes.AccessWrite), Is.True);
            Assert.That(AdminScopes.HasLastHolderGuard("scopes:from-the-future"), Is.False, "a name no account may hold has no holder to protect");
            Assert.That(AdminScopes.HasLastHolderGuard(null), Is.False);
        }

        [Test]
        public void TheDocsScopeTableAndTheAdministratorRowSayWhatTheCodeSays()
        {
            string docs = File.ReadAllText(Path.Combine(RepositoryRoot(), "docs", "admin-api.md"));

            string administrator = docs.Split('\n').First(l => l.StartsWith("| `administrator` |", StringComparison.Ordinal));
            string[] listed = Regex.Matches(administrator.Substring("| `administrator` |".Length), "`([a-z]+:[a-z]+)`").Select(m => m.Groups[1].Value).ToArray();
            Assert.That(listed, Is.EquivalentTo(AdminScopes.Administrator), "docs/admin-api.md's administrator row is the template");
            Assert.That(listed, Does.Not.Contain(Authenticate));

            string observer = docs.Split('\n').First(l => l.StartsWith("| `observer` |", StringComparison.Ordinal));
            Assert.That(Regex.Matches(observer, "`([a-z]+:[a-z]+)`").Select(m => m.Groups[1].Value), Is.EquivalentTo(AdminScopes.Observer));

            Assert.That(docs, Does.Contain("`" + Authenticate + "`").And.Contain("`" + GridRead + "`"));
            Assert.That(docs, Does.Contain("granted one by one"), "the docs name the rule");
        }

        // ---- the rate class of the password check ----

        [Test]
        public void TheAuthenticateRateClassHasItsOwnSettingWithADefaultOf120()
        {
            AdminApiSettings settings = new AdminApiSettings();
            Assert.That(settings.RateLimitAuthenticatePerMinute, Is.EqualTo(120));
            Assert.That(AdminApiSettings.DefaultRateLimitAuthenticatePerMinute, Is.EqualTo(120));
            Assert.That(settings.Problems().Where(p => p.Contains("rate_limit")), Is.Empty);

            settings.RateLimitAuthenticatePerMinute = 0;
            Assert.That(settings.Problems().Any(p => p.Contains("rate_limit_authenticate")), Is.False, "0 is no limit");
            settings.RateLimitAuthenticatePerMinute = AdminApiSettings.MaxRateLimitPerMinute;
            Assert.That(settings.Problems().Any(p => p.Contains("rate_limit_authenticate")), Is.False, "100000 is the most");
            settings.RateLimitAuthenticatePerMinute = AdminApiSettings.MaxRateLimitPerMinute + 1;
            Assert.That(settings.Problems().Count(p => p.Contains("rate_limit_authenticate_per_minute")), Is.EqualTo(1));
            settings.RateLimitAuthenticatePerMinute = -1;
            Assert.That(settings.Problems().Count(p => p.Contains("rate_limit_authenticate_per_minute")), Is.EqualTo(1));
        }

        [Test]
        public void TheAuthenticateSettingIsReadFromTheConfiguration()
        {
            Halcyon.Configuration.TomlConfigSource source = Halcyon.Configuration.TomlConfigSource.Parse("[AdminApi]\nrate_limit_authenticate_per_minute = 33\n", "test.toml");

            AdminApiSettings settings = AdminApiSettings.FromConfig(source, new System.Collections.Hashtable());

            Assert.That(settings.RateLimitAuthenticatePerMinute, Is.EqualTo(33));
            Assert.That(settings.RateLimitReadPerMinute, Is.EqualTo(300), "the other classes are untouched");
        }

        [Test]
        public void TheOperationsPathReadsTheLimitOfTheAuthenticateClassFromItsOwnSetting()
        {
            AdminApiSettings settings = new AdminApiSettings
            {
                RateLimitReadPerMinute = 1,
                RateLimitWritePerMinute = 2,
                RateLimitDestructivePerMinute = 3,
                RateLimitAnnouncePerMinute = 4,
                RateLimitAuthenticatePerMinute = 5,
            };
            using MemoryTokenStore store = new MemoryTokenStore();
            AdminOperations ops = new AdminOperations(settings, store, new MemoryIdempotencyStore(), new JobStore("0a1b2c3d", TimeProvider.System, TimeSpan.FromMinutes(60)));

            Assert.That(new[] { RateClass.Read, RateClass.Write, RateClass.Destructive, RateClass.Announce, RateClass.Authenticate }.Select(ops.LimitOf), Is.EqualTo(new[] { 1, 2, 3, 4, 5 }));
        }

        [Test]
        public void TheConfigurationDocsHaveTheRowAndTheSampleHoldsNoRateLimitKey()
        {
            string docs = File.ReadAllText(Path.Combine(RepositoryRoot(), "docs", "configuration.md"));
            string row = docs.Split('\n').FirstOrDefault(l => l.StartsWith("| `rate_limit_authenticate_per_minute` |", StringComparison.Ordinal));

            Assert.That(row, Is.Not.Null, "docs/configuration.md has a row for the setting");
            Assert.That(row, Does.Contain("`120`").And.Contain("100000"));

            // The sample lists none of the other rate limits, so it lists no new one.
            Assert.That(File.ReadAllText(Path.Combine(RepositoryRoot(), "bin", "Halcyon.sample.toml")), Does.Not.Contain("rate_limit_"));
        }

        private static string RepositoryRoot()
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Halcyon.slnx")))
                dir = Path.GetDirectoryName(dir);
            return dir ?? throw new InvalidOperationException("The repository root was not found.");
        }
    }
}
