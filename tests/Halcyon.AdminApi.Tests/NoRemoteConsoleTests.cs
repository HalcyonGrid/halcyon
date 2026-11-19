using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using Halcyon.AdminApi.Auth;
using Halcyon.Configuration;
using Halcyon.Security;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// There is no remote console (ADR 0019 Amendment 2, ADR 0037 decision 14, handoff brief 43 stage 5): no route, no scope, no setting, no code. Every operator task has a typed route (or is
    /// deleted), and the local console is the developer's tool at a terminal. These are the tests of absence; the same absence on each real process (a request for the old paths is <c>404</c>)
    /// is <c>AdminApiNoConsoleTests</c> in the integration tests.
    /// </summary>
    [TestFixture]
    public sealed class NoRemoteConsoleTests
    {
        private static readonly string[] RemovedScopes = { "console:execute", "console:read" };

        [Test]
        public void NeitherConsoleScopeExistsAnywhere()
        {
            foreach (string removed in RemovedScopes)
            {
                Assert.That(AdminScopes.All, Does.Not.Contain(removed));
                Assert.That(AdminScopes.Grantable, Does.Not.Contain(removed));
                Assert.That(AdminScopes.AccountGrantable, Does.Not.Contain(removed));
                Assert.That(Scopes.All, Does.Not.Contain(removed));
                Assert.That(AdminScopes.IsKnown(removed), Is.False, removed);
                Assert.That(Scopes.IsKnown(removed), Is.False, removed);
                Assert.That(AdminScopes.CanBeHeld(removed), Is.False, removed + ": no account may be granted it");
                Assert.That(AdminScopes.Removed, Does.Contain(removed), removed + " is the name a stored token or template is cleaned of");
            }

            Assert.That(AdminScopes.Removed, Is.EquivalentTo(RemovedScopes), "only these two were removed");
            Assert.That(AdminScopes.Administrator, Has.None.StartsWith("console:"));
            Assert.That(AdminScopes.Observer, Has.None.StartsWith("console:"));
            foreach (RoleTemplate template in AdminScopes.BuiltInTemplates)
            {
                Assert.That(template.Scopes, Has.None.StartsWith("console:"), template.Name);
                Assert.That(template.Description, Does.Not.Contain("console"), template.Name + ": nothing to leave out any more");
            }

            // Not as a constant of either class either (the names a route could still ask for).
            foreach (Type type in new[] { typeof(AdminScopes), typeof(Scopes) })
            {
                string[] constants = type.GetFields(BindingFlags.Public | BindingFlags.Static)
                    .Where(f => f.FieldType == typeof(string) && f.IsLiteral)
                    .Select(f => (string)f.GetRawConstantValue())
                    .ToArray();
                Assert.That(constants, Has.None.StartsWith("console:"), type.Name);
                Assert.That(type.GetField("ConsoleExecute"), Is.Null, type.Name);
                Assert.That(type.GetField("ConsoleRead"), Is.Null, type.Name);
            }
        }

        [Test]
        public void TheConsoleRoutesAndTheCodeBehindThemAreGone()
        {
            Assembly library = typeof(AdminApiServer).Assembly;
            Assert.That(library.GetTypes().Where(t => (t.Namespace ?? String.Empty).Contains("Consoles")), Is.Empty, "the Consoles folder is deleted");
            Assert.That(library.GetTypes().Where(t => t.Name.StartsWith("Console", StringComparison.Ordinal)), Is.Empty);
            Assert.That(typeof(AdminApiSettings).GetProperty("ConsolePassthrough"), Is.Null, "the setting is gone, not defaulted");
        }

        private static AdminApiSettings Read(string toml)
        {
            return AdminApiSettings.FromConfig(TomlConfigSource.Parse(toml, "test.toml"), new Hashtable());
        }

        [Test]
        public void AConfigurationThatStillSetsThePassthroughIsNotAnErrorAndChangesNothing()
        {
            // The one start-up warning is ObsoleteSettings' (see the simulator's ObsoleteSettingsTests); the API itself neither refuses it nor reads it.
            AdminApiSettings with = Read("[AdminApi]\nenabled = true\nconsole_passthrough = true\n");
            AdminApiSettings without = Read("[AdminApi]\nenabled = true\n");

            Assert.That(with.Problems().Where(p => p.Contains("console")), Is.Empty);
            Assert.That(with.Problems().ToArray(), Is.EqualTo(without.Problems().ToArray()));
        }
    }
}
