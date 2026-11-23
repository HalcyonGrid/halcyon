using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Halcyon.WireCompare.Signature;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>The guide (docs/wire-comparison.md) lists the denylist with the reason for each entry, as the brief requires; this holds that list to the code's, so neither can change alone.</summary>
    [TestFixture]
    public class GuideTests
    {
        private static string Guide([CallerFilePath] string thisFile = "")
        {
            return File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile), "..", "..", "docs", "wire-comparison.md")));
        }

        [Test]
        public void The_guides_denylist_table_is_the_codes_denylist_with_its_reasons()
        {
            string[] lines = Guide().Split('\n');
            int header = System.Array.FindIndex(lines, l => l.TrimEnd() == "| Field name | Why |");
            Assert.That(header, Is.GreaterThanOrEqualTo(0), "the guide has the denylist table");
            Dictionary<string, string> documented = new Dictionary<string, string>();
            for (int i = header + 2; i < lines.Length && lines[i].StartsWith("| `", System.StringComparison.Ordinal); i++)
            {
                string[] cells = lines[i].Split('|', System.StringSplitOptions.TrimEntries);
                documented[cells[1].Trim('`')] = cells[2];
            }

            Dictionary<string, string> coded = FieldPolicy.Denylist.ToDictionary(d => d.Name, d => d.Reason);
            Assert.That(documented.Keys, Is.EquivalentTo(coded.Keys));
            foreach (var pair in coded)
                Assert.That(documented[pair.Key], Is.EqualTo(pair.Value), pair.Key);
        }

        private static Dictionary<string, string> Table(string header)
        {
            string[] lines = Guide().Split('\n');
            int at = System.Array.FindIndex(lines, l => l.TrimEnd() == header);
            Assert.That(at, Is.GreaterThanOrEqualTo(0), "the guide has the table headed " + header);
            Dictionary<string, string> rows = new Dictionary<string, string>();
            for (int i = at + 2; i < lines.Length && lines[i].StartsWith("| `", System.StringComparison.Ordinal); i++)
            {
                string[] cells = lines[i].Split('|', System.StringSplitOptions.TrimEntries);
                rows[cells[1].Trim('`')] = cells[2];
            }

            return rows;
        }

        [Test]
        public void The_guides_allowlist_table_is_the_codes_allowlist_with_its_reasons()
        {
            Dictionary<string, string> documented = Table("| Number written as a value | Why it is safe, and what it is compared for |");
            Dictionary<string, string> coded = FieldPolicy.Allowlist.ToDictionary(a => a.Key, a => a.Why);
            Assert.That(documented.Keys, Is.EquivalentTo(coded.Keys));
            foreach (var pair in coded)
                Assert.That(documented[pair.Key], Is.EqualTo(pair.Value), pair.Key);
        }

        [Test]
        public void The_guides_object_entry_table_is_the_codes()
        {
            Dictionary<string, string> documented = Table("| Object entry number | Why |");
            Dictionary<string, string> coded = FieldPolicy.ObjectEntryNumbers.ToDictionary(a => a.Key, a => a.Why);
            Assert.That(documented.Keys, Is.EquivalentTo(coded.Keys));
            foreach (var pair in coded)
                Assert.That(documented[pair.Key], Is.EqualTo(pair.Value), pair.Key);
        }

        [Test]
        public void The_guide_says_what_a_signature_still_reveals_and_makes_no_claim_it_cannot_keep()
        {
            string guide = Guide();
            foreach (string said in new[] { "AgentGroupDataUpdate", "OnlineNotification", "InventoryDescendents", "CoarseLocationUpdate", "inferred", "event queue", "relative", "default-deny", "live credential" })
                Assert.That(guide, Does.Contain(said), said);
            foreach (string claim in new[] { "by construction", "keeps none of", "holds no secret" })
                Assert.That(guide, Does.Not.Contain(claim), claim);
            Assert.That(File.ReadAllText(System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(ThisFile()), "..", "..", "AGENTS.md"))), Does.Not.Contain("holds no secret by construction"));
        }

        private static string ThisFile([CallerFilePath] string thisFile = "")
        {
            return thisFile;
        }

        [Test]
        public void The_guide_names_the_suffix_rules_and_the_marker_channel()
        {
            string guide = Guide();
            foreach (DeniedField rule in FieldPolicy.DenyRules)
                Assert.That(guide, Does.Contain(rule.Name.TrimStart('*')), rule.Name);
            Assert.That(guide, Does.Contain("channel 7041"));
            Assert.That(guide, Does.Contain("mark <name>"));
        }

        [Test]
        public void Every_denylist_entry_has_a_reason()
        {
            Assert.That(FieldPolicy.Denylist.Select(d => d.Reason), Has.All.Not.Empty);
            Assert.That(FieldPolicy.Denylist.Select(d => d.Name), Is.Unique);
        }
    }
}
