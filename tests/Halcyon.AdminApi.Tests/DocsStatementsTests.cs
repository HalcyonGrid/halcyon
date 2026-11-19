using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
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

        /// <summary>
        /// Review 4 of brief 43 stage 5: stale text still advertised the removed console routes and the inventory archives (configuration.md, architecture.md,
        /// scaling.md, grid-features.md, the sample configuration). Every document, sample configuration and Compose file is scanned for the removed routes, the
        /// "console routes" phrase and the removed commands, except the files whose job is to explain the removal.
        /// </summary>
        [Test]
        public void NoDocumentOrSampleConfigurationAdvertisesTheRemovedConsoleRoutesOrCommands()
        {
            string root = RepositoryRoot();
            var forbidden = new Regex(
                @"/v1/console|console routes?\b|console stream|InventoryArchiver|\bIAR\b|\b(save|load) (iar|xml2?)\b|export save(-all)?\b|trust reload|terrain effect|show queues|show modules|clear assets|trace script|Add-InventoryHost|modules load|show threads|edit scale|passthrough to the console|console passthrough|no typed routes yet",
                RegexOptions.Compiled);

            // The files that explain the removal, and why they may name what was removed.
            var explainsTheRemoval = new Dictionary<string, string>
            {
                ["AGENTS.md"] = "the operating brief's admin API entry says what was removed",
                ["docs/admin-api.md"] = "\"There is no remote console\" names the routes and commands that are gone",
                ["docs/admin-operations.md"] = "the audit of every console command and the record of what stage 5 removed",
                ["docs/upgrading.md"] = "the operator's upgrade note for the removal",
                ["docs/compatibility.md"] = "the list of breaking changes",
                ["docs/issue-triage.md"] = "the triage verdicts (restoring IAR is a won't do)",
            };

            // The table rows that record the removal in files that must otherwise be clean (the line starts with the prefix).
            var removalRows = new Dictionary<string, string[]>
            {
                ["docs/configuration.md"] = new[] { "| `console_passthrough` |", "| `[AdminApi] console_passthrough` |" },
                ["docs/database.md"] = new[] { "| `core` 15, `remove-console-scopes` |" },
            };

            var files = new List<string>();
            files.AddRange(Directory.EnumerateFiles(Path.Combine(root, "docs"), "*.md", SearchOption.AllDirectories));
            files.AddRange(new[] { "README.md", "AGENTS.md" }.Select(f => Path.Combine(root, f)));
            files.AddRange(Directory.EnumerateFiles(Path.Combine(root, "bin"), "*.toml"));
            files.AddRange(Directory.EnumerateFiles(Path.Combine(root, "deploy"), "*", SearchOption.AllDirectories)
                .Where(f => f.EndsWith(".yaml") || f.EndsWith(".yml") || f.EndsWith(".toml") || f.EndsWith(".md") || f.EndsWith(".txt") || f.EndsWith(".env")));

            var hits = new List<string>();
            foreach (string file in files)
            {
                string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (relative.Contains("/adr/"))
                    continue; // an ADR is the record of a decision, and the removal's own records name what went
                if (explainsTheRemoval.ContainsKey(relative))
                    continue;

                string[] allowedRows = removalRows.TryGetValue(relative, out string[] rows) ? rows : new string[0];
                string[] lines = File.ReadAllLines(file);
                for (int i = 0; i < lines.Length; i++)
                {
                    if (allowedRows.Any(prefix => lines[i].StartsWith(prefix, StringComparison.Ordinal)))
                        continue;
                    Match m = forbidden.Match(lines[i]);
                    if (m.Success)
                        hits.Add(relative + ":" + (i + 1) + " " + m.Value);
                }
            }

            Assert.That(hits, Is.Empty, "text that still advertises a removed console route or command: reword it to the typed routes or to the truth, or, if the file explains the removal, add it to the allow-list with the reason");
        }

        private static string RepositoryRoot()
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Halcyon.slnx")))
                dir = Path.GetDirectoryName(dir);
            return dir ?? throw new InvalidOperationException("no repository root");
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
