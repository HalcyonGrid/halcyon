using System;
using System.IO;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// Review fix 9 of brief 43 stage 1: what the documents must say plainly (the review found them silent or wrong). A statement that matters to an operator's risk is held by a test
    /// so that a later edit cannot lose it.
    /// </summary>
    [TestFixture]
    public sealed class DocsStatementsTests
    {
        private static string Read(params string[] path)
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Halcyon.slnx")))
                dir = Path.GetDirectoryName(dir);
            return File.ReadAllText(Path.Combine(new[] { dir ?? throw new InvalidOperationException("no repository root") }.Concat2(path)));
        }

        [Test]
        public void TheDocsSayThereIsNoRemoteConsoleAndWhyAndWhatRemains()
        {
            string docs = Read("docs", "admin-api.md");

            Assert.That(docs, Does.Contain("## There is no remote console"));
            Assert.That(docs, Does.Contain("no `POST /v1/console/commands`, no `GET /v1/console/stream`").And.Contain("equivalent to every scope"), "and why");
            Assert.That(docs, Does.Contain("The local console stays"), "the developer's tool at a terminal");
            Assert.That(docs, Does.Not.Contain("console_passthrough"), "the setting is gone from the API's own page");
            Assert.That(docs, Does.Not.Contain("| `console:execute` |").And.Not.Contain("| `console:read` |"), "neither scope is in the scope table");
            Assert.That(Read("docs", "configuration.md"), Does.Contain("console_passthrough").And.Contain("removed"), "the configuration page says the setting is removed");
        }

        [Test]
        public void TheDocsSayWhoCanListAgentsAndWhatIsNotRateLimitedAndWhatAnEstateRestartDoes()
        {
            string docs = Read("docs", "admin-api.md");

            Assert.That(docs, Does.Contain("`observer`").And.Contain("every agent of every running region"), "the observer role can list agents: live presence data");
            Assert.That(docs, Does.Contain("child agents and bots included"));
            Assert.That(docs, Does.Contain("audited but not counted against the rate limits"), "refused confirms and replays are audited, not rate-limited");
            Assert.That(docs, Does.Contain("restart region").And.Contain("the whole process and every region in it"), "an estate manager's restart still restarts the process");
            Assert.That(docs, Does.Contain("a guard against a slip, not a secret"), "confirm is not a secret");
        }

        [Test]
        public void TheAuditOfTheCommandsSaysTheDecisionIsAcceptedNotProposed()
        {
            string audit = Read("docs", "admin-operations.md");

            Assert.That(audit, Does.Not.Contain("(Proposed"), "ADR 0037 is Accepted");
            Assert.That(audit, Does.Contain("Accepted by the owner"));
            Assert.That(Read("docs", "adr", "0037-typed-operations-in-the-admin-api.md"), Does.Contain("Status: Accepted"));
        }
    }

    internal static class PathExtensions
    {
        public static string[] Concat2(this string[] first, string[] rest)
        {
            string[] all = new string[first.Length + rest.Length];
            first.CopyTo(all, 0);
            rest.CopyTo(all, first.Length);
            return all;
        }
    }
}
