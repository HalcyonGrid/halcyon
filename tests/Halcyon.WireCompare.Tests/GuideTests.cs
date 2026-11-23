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

        private static string Root(params string[] parts)
        {
            return File.ReadAllText(Path.GetFullPath(Path.Combine(new[] { Path.GetDirectoryName(ThisFile()), "..", ".." }.Concat(parts).ToArray())));
        }

        [Test]
        public void The_guide_says_plainly_what_the_second_review_found_and_no_longer_says_what_it_disproved()
        {
            string guide = Guide();
            foreach (string said in new[]
            {
                "not location-anonymous", "--share-safe", "share_safe", "positions across circuits are not comparable", "ownorigin", "relative-per-circuit", "--no-date", "--time-resolution", "the comparer needs timing",
                "the lengths of other people's chat lines", "unverified", "viewer-a", "Before you share a signature", "compares only what both signatures hold", "Schema 3 (this one)",
                "(37 entries, and the seven object-entry numbers", "removed or renamed", "A field a release merely **adds**",
            })
                Assert.That(guide, Does.Contain(said), said);
            foreach (string wrong in new[]
            {
                "no id and no place", "Firestorm-private", "renames or adds a field", "45 entries", "about fifty", "is the **only** place a number is written as a value", "first own position of the run", "Halcyon sends them in the other order.",
            })
                Assert.That(guide, Does.Not.Contain(wrong), wrong);
            Assert.That(FieldPolicy.Allowlist.Count, Is.EqualTo(37), "the guide says 37");
            Assert.That(FieldPolicy.ObjectEntryNumbers.Count, Is.EqualTo(7), "the guide says seven");
        }

        [Test]
        public void The_agents_row_and_the_adr_say_the_same()
        {
            string agents = Root("AGENTS.md");
            Assert.That(agents, Does.Contain("not location-anonymous"));
            Assert.That(agents, Does.Contain("37 (message, block, field) pairs"));
            Assert.That(agents, Does.Contain("reduce --share-safe"));
            string adr = Root("docs", "adr", "0041-observing-viewer-region-traffic.md");
            Assert.That(adr, Does.Not.Contain("signature: none by construction"), "the table row says what is true, not only the note under point 2");
            Assert.That(adr, Does.Contain("not location-anonymous"));
            Assert.That(adr, Does.Contain("Second correction, 2026-11-22"));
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
