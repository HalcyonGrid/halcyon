using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.AdminApi.Auth;
using Halcyon.Security;
using NUnit.Framework;
using Halcyon.Data.MySQL;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// The no-escalation rule of ADR 0036 point 4 in the framework (<see cref="AdminScopes.Escalates"/> and its four uses), the spelling of scope
    /// and template names, and what a login does with a database that has no grants table.
    /// </summary>
    [TestFixture]
    public class AdminAccessRulesTests
    {
        private static readonly string[] s_callerHolds = { Scopes.AccessWrite, Scopes.RegionsRead, Scopes.UsersRead };

        [Test]
        public void EscalatesNamesTheScopesTheCallerLacksInOrderAndComparesExactly()
        {
            Assert.That(AdminScopes.Escalates(s_callerHolds, new[] { Scopes.UsersRead, Scopes.RegionsRead }), Is.Empty);
            Assert.That(AdminScopes.Escalates(s_callerHolds, new[] { Scopes.TokensAdmin, Scopes.RegionsRead, Scopes.DiagnosticsRead, Scopes.TokensAdmin }),
                Is.EqualTo(new[] { Scopes.DiagnosticsRead, Scopes.TokensAdmin }), "sorted, each once");
            Assert.That(AdminScopes.Escalates(s_callerHolds, new[] { "REGIONS:READ", "regions:read " }), Is.EqualTo(new[] { "REGIONS:READ", "regions:read " }), "no case or space folding");
            Assert.That(AdminScopes.Escalates(null, new[] { Scopes.RegionsRead }), Is.EqualTo(new[] { Scopes.RegionsRead }), "a caller with nothing escalates by everything");
            Assert.That(AdminScopes.Escalates(s_callerHolds, null), Is.Empty);
        }

        [Test]
        public void ApplyingNeedsEveryScopeOfTheTemplateNotOnlyTheOnesTheAccountLacks()
        {
            RoleTemplate template = new RoleTemplate("mixed", "", new[] { Scopes.AuthLogin, Scopes.RegionsRead, Scopes.TokensAdmin }, false);

            // The caller holds regions:read and tokens:admin but not auth:login: the target may already hold auth:login (ToGrant would not list it),
            // and the request is refused all the same.
            Assert.That(AdminScopes.EscalationByApplying(new[] { Scopes.RegionsRead, Scopes.TokensAdmin }, template), Is.EqualTo(new[] { Scopes.AuthLogin }));
            Assert.That(AdminScopes.PlanApply(new[] { Scopes.AuthLogin }, template).ToGrant, Does.Not.Contain(Scopes.AuthLogin), "the premise: it is not among the scopes to grant");
            Assert.That(AdminScopes.EscalationByApplying(Scopes.AccountGrantable, template), Is.Empty);
            Assert.That(AdminScopes.EscalationByApplying(new[] { Scopes.AccessWrite }, Scopes.BuiltInTemplates.Single(t => t.Name == "administrator")),
                Is.EquivalentTo(Scopes.Administrator.Where(s => s != Scopes.AccessWrite)), "applying administrator to oneself needs everything it lists");
            RoleTemplate stale = new RoleTemplate("stale", "", new[] { "scopes:from-the-future" }, false);
            Assert.That(AdminScopes.EscalationByApplying(s_callerHolds, stale), Is.Empty, "a scope the template will skip is never granted, so it is not asked of the caller (second amendment)");
            RoleTemplate mixed2 = new RoleTemplate("mixed2", "", new[] { "scopes:from-the-future", Scopes.TokensAdmin, "console:legacy" }, false);
            Assert.That(AdminScopes.EscalationByApplying(new[] { Scopes.RegionsRead }, mixed2), Is.EqualTo(new[] { Scopes.TokensAdmin }), "the rest is still checked");
        }

        [Test]
        public void EditingATemplateNeedsEveryScopeOfTheOldListAndTheNewOneAndDeletingNeedsTheOldList()
        {
            string[] oldList = { Scopes.RegionsRead, Scopes.TokensAdmin, "scopes:from-the-future" };
            string[] newList = { Scopes.RegionsRead, Scopes.UsersWrite };

            Assert.That(AdminScopes.EscalationByEditingTemplate(new[] { Scopes.RegionsRead }, oldList, newList), Is.EqualTo(new[] { Scopes.TokensAdmin, Scopes.UsersWrite }), "both lists, a name no account may hold left out");
            Assert.That(AdminScopes.EscalationByEditingTemplate(new[] { Scopes.RegionsRead, Scopes.TokensAdmin }, oldList, newList), Is.EqualTo(new[] { Scopes.UsersWrite }), "holding the old list is not enough");
            Assert.That(AdminScopes.EscalationByEditingTemplate(new[] { Scopes.RegionsRead, Scopes.UsersWrite }, oldList, newList), Is.EqualTo(new[] { Scopes.TokensAdmin }), "nor is holding the new one");
            Assert.That(AdminScopes.EscalationByEditingTemplate(new[] { Scopes.RegionsRead, Scopes.UsersWrite }, null, newList), Is.Empty, "a new template needs only its own list");
            Assert.That(AdminScopes.EscalationByDeletingTemplate(new[] { Scopes.RegionsRead }, oldList), Is.EqualTo(new[] { Scopes.TokensAdmin }));
            Assert.That(AdminScopes.EscalationByDeletingTemplate(new[] { Scopes.RegionsRead, Scopes.TokensAdmin }, oldList), Is.Empty);
        }

        [Test]
        public void GrantingAndRemovingOneScopeNeedTheCallerToHoldIt()
        {
            Assert.That(AdminScopes.EscalationByGranting(s_callerHolds, Scopes.RegionsRead), Is.Empty);
            Assert.That(AdminScopes.EscalationByGranting(s_callerHolds, Scopes.RegionsWrite), Is.EqualTo(new[] { Scopes.RegionsWrite }));
            Assert.That(AdminScopes.EscalationByRemoving(s_callerHolds, Scopes.UsersRead), Is.Empty);
            Assert.That(AdminScopes.EscalationByRemoving(s_callerHolds, Scopes.ProcessControl), Is.EqualTo(new[] { Scopes.ProcessControl }));
        }

        [Test]
        public void RemovingAllIsRefusedWholeWhenTheTargetHoldsAScopeTheCallerLacks()
        {
            Assert.That(AdminScopes.EscalationByRemovingAll(s_callerHolds, new[] { Scopes.RegionsRead, Scopes.UsersRead }), Is.Empty);
            Assert.That(AdminScopes.EscalationByRemovingAll(s_callerHolds, new[] { Scopes.RegionsRead, Scopes.UsersRead, Scopes.ProcessControl }), Is.EqualTo(new[] { Scopes.ProcessControl }));
            Assert.That(AdminScopes.EscalationByRemovingAll(s_callerHolds, Array.Empty<string>()), Is.Empty, "an account that holds nothing: nothing to refuse");
        }

        [TestCase("auth:login", true)]
        [TestCase("auth:login\n", false)]
        [TestCase("auth:login ", false)]
        [TestCase("Auth:login", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        public void OnlyExactlyAScopesCharactersIsSafeToLog(string text, bool safe)
        {
            // $ matches before a trailing newline; \z does not, so a name cannot carry a line break into the log.
            Assert.That(AdminScopes.LooksLikeAScope(text), Is.EqualTo(safe));
        }

        [TestCase("ops", true)]
        [TestCase("ops\n", false)]
        [TestCase("ops ", false)]
        [TestCase("observer\n", false)]
        public void ATemplateNameHasNoTrailingNewline(string name, bool valid)
        {
            Assert.That(AdminScopes.HasTemplateNameShape(name), Is.EqualTo(valid));
            Assert.That(AdminScopes.IsValidCustomTemplateName(name), Is.EqualTo(valid));
        }

        [Test]
        public void WithNoCoreConnectionOneWarningIsLoggedAndNobodyHoldsAnything()
        {
            using LogCapture log = new LogCapture();

            Func<Guid, IReadOnlyList<string>> grants = AdminApiHosting.GrantsFrom((string)null);

            Assert.That(grants, Is.Null, "no source: AdminAccounts then grants nobody anything");
            Assert.That(log.Lines.Count(l => l.Contains("no core database connection") && l.Contains("every admin API login is refused")), Is.EqualTo(1));
        }

        private sealed class GoneTableException : Exception
        {
        }

        [Test]
        public void AMissingGrantsTableIsAnOperatorVisibleErrorAndEveryLoginIsRefusedTheOrdinaryWay()
        {
            AdminApiHosting.ResetMissingTableLog();
            using LogCapture log = new LogCapture();
            Func<Guid, IReadOnlyList<string>> grants = AdminApiHosting.GrantsFrom(_ => throw new GoneTableException(), e => e is GoneTableException);

            Assert.That(grants(Guid.NewGuid()), Is.Empty, "nothing is granted, so the login is refused like any other");
            Assert.That(grants(Guid.NewGuid()), Is.Empty);
            Assert.That(log.Lines.Where(l => l.Contains("core upgrade 7 has not been run")).Count(), Is.EqualTo(1), "told once, not on every login");
            Assert.That(log.Lines, Has.Some.Contains("hc-database --upgrade --type core"));

            Func<Guid, IReadOnlyList<string>> other = AdminApiHosting.GrantsFrom(_ => throw new InvalidOperationException("the database is away"), e => e is GoneTableException);
            Assert.That(() => other(Guid.NewGuid()), Throws.InstanceOf<InvalidOperationException>(), "any other failure is not swallowed");
        }

        [Test]
        public async System.Threading.Tasks.Task ALoginAgainstAMissingGrantsTableIsTheSame401AsAnyRefusal()
        {
            using AuthFixture auth = new AuthFixture();
            Func<Guid, IReadOnlyList<string>> grants = AdminApiHosting.GrantsFrom(_ => throw new GoneTableException(), e => e is GoneTableException);
            AdminAccounts accounts = new AdminAccounts(
                (first, last) => auth.Admin, id => auth.Admin, (profile, password) => TestAccounts.Verifier.Check(profile, password).Outcome, () => { }, _ => null, grants);
            AdminLogin login = new AdminLogin(accounts, new AdminApiSettings { Enabled = true, Listen = "127.0.0.1:0" }) { FailureFloor = TimeSpan.Zero, Limits = AuthFixture.NoSlowing(100, 1000) };

            AdminLogin.Outcome outcome = await login.LoginAsync("Grid Owner", AuthFixture.Password, System.Net.IPAddress.Loopback, auth.Store);

            Assert.That(outcome.Issued, Is.Null);
            Assert.That(outcome.Throttled || outcome.Busy || outcome.Raced, Is.False, "a plain refusal: the route answers 401 invalid_credentials");
        }
    }
}
