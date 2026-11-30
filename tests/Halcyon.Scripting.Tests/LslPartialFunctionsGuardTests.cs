using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <b>The partial-function guard</b> (handoff brief 105 batch S1-11, <c>docs/lsl-coverage.md</c> "Shouts that remain"). A function that is in the tables but shouts "not implemented" (or "not yet
    /// supported") for a parameter it documents is a lie to a script author: the name compiles and the call does less than it says. The stage 0 guard finds the whole-function stubs; this one finds the shouts
    /// <i>inside</i> working functions as well, by the same kind of regex over <c>src/Halcyon.Scripting/LSLSystemAPI*.cs</c>: every site that calls <c>NotImplemented(...)</c> or shouts a line that says it is not
    /// implemented or not (yet) supported must be in the coverage page's table, one row per function with the number of sites, and every row must still be true. A future partial branch fails the build until it
    /// is either built or written down with a kind: <c>stub</c> (the whole function; the stage 0 guard holds its batch), <c>not-sl</c> (a name Second Life's current LSL does not have), <c>deprecated</c>
    /// (Second Life deprecates it and Halcyon keeps the name) or <c>delayed</c> (a documented parameter of a working Second Life function that waits for a named subsystem, with what unblocks it).
    /// </summary>
    [TestFixture]
    public class LslPartialFunctionsGuardTests
    {
        private const string FixturePath = "tests/Fixtures/lsl-second-life-names.tsv";
        private const string DocPath = "docs/lsl-coverage.md";
        private const string SectionHeading = "### Shouts that remain";

        private static readonly string[] Kinds = { "stub", "not-sl", "deprecated", "delayed" };

        // A shout that says a thing is missing: the engine's own NotImplemented(...) call, or a debug-channel line with the words.
        private static readonly Regex Shout = new Regex(
            @"NotImplemented\(\s*""|(?:LSLError|ScriptShoutError|ShoutError)\(\s*""[^""]*(?:not implemented|not yet supported|not supported yet)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex MethodStart = new Regex(
            @"^[ \t]*(?:public|private|internal|protected)(?:[ \t]+(?:static|virtual|override|sealed|unsafe))*[ \t]+[\w<>\[\]\.,\?]+[ \t]+(\w+)[ \t]*\(",
            RegexOptions.Compiled | RegexOptions.Multiline);

        private static readonly Regex BlockComment = new Regex(@"/\*.*?\*/", RegexOptions.Compiled | RegexOptions.Singleline);
        private static readonly Regex LineComment = new Regex(@"^[ \t]*//[^\r\n]*", RegexOptions.Compiled | RegexOptions.Multiline);

        private static readonly Regex Row = new Regex(@"^\|\s*`(?<name>\w+)`\s*\|\s*(?<sites>\d+)\s*\|\s*(?<kind>[\w-]+)\s*\|(?<rest>.*)\|\s*$", RegexOptions.Compiled);

        // A method whose whole body is one shout (the stage 0 guard's own stub finder).
        private static readonly Regex StubMethod = new Regex(
            @"public\s+[\w<>\.\[\]]+\s+(\w+)\s*\([^)]*\)\s*\{\s*(?://[^\r\n]*\s*)*NotImplemented\(""(\w+)[^""]*""\);\s*(?:return[^;]*;\s*)?\}",
            RegexOptions.Compiled);

        private static string RepositoryRoot()
        {
            DirectoryInfo dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Halcyon.slnx")))
                dir = dir.Parent;
            Assert.That(dir, Is.Not.Null, "Halcyon.slnx not found above the test directory");
            return dir.FullName;
        }

        /// <summary>The shout sites of the engine, by the method they are in: how many each.</summary>
        internal static Dictionary<string, int> ShoutSites()
        {
            Dictionary<string, int> sites = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (string file in Directory.GetFiles(Path.Combine(RepositoryRoot(), "src/Halcyon.Scripting"), "LSLSystemAPI*.cs"))
            {
                string text = File.ReadAllText(file);
                text = BlockComment.Replace(text, m => new string(' ', m.Length));   // same length: the positions stay
                text = LineComment.Replace(text, m => new string(' ', m.Length));
                List<Match> methods = MethodStart.Matches(text).Cast<Match>().ToList();
                foreach (Match shout in Shout.Matches(text))
                {
                    Match owner = methods.LastOrDefault(m => m.Index < shout.Index);
                    string name = owner == null ? "(outside any method of " + Path.GetFileName(file) + ")" : owner.Groups[1].Value;
                    if (name == "NotImplemented")
                        continue;   // the helper itself says it
                    sites[name] = (sites.TryGetValue(name, out int n) ? n : 0) + 1;
                }
            }
            return sites;
        }

        private static HashSet<string> WholeFunctionStubs()
        {
            HashSet<string> stubs = new HashSet<string>(StringComparer.Ordinal);
            foreach (string file in Directory.GetFiles(Path.Combine(RepositoryRoot(), "src/Halcyon.Scripting"), "LSLSystemAPI*.cs"))
            {
                foreach (Match m in StubMethod.Matches(File.ReadAllText(file)))
                {
                    if (m.Groups[1].Value == m.Groups[2].Value)
                        stubs.Add(m.Groups[1].Value);
                }
            }
            return stubs;
        }

        private sealed class Entry
        {
            public string Name;
            public int Sites;
            public string Kind;
            public string Rest;
        }

        private static List<Entry> CoverageEntries()
        {
            string[] page = File.ReadAllText(Path.Combine(RepositoryRoot(), DocPath)).Replace("\r\n", "\n").Split('\n');
            int start = Array.FindIndex(page, l => l.StartsWith(SectionHeading, StringComparison.Ordinal));
            Assert.That(start, Is.GreaterThanOrEqualTo(0), DocPath + " has no section '" + SectionHeading + "': every shout of the engine needs a row there");
            List<Entry> entries = new List<Entry>();
            for (int i = start + 1; i < page.Length && !page[i].StartsWith("#", StringComparison.Ordinal); i++)
            {
                Match m = Row.Match(page[i]);
                if (m.Success)
                    entries.Add(new Entry { Name = m.Groups["name"].Value, Sites = int.Parse(m.Groups["sites"].Value), Kind = m.Groups["kind"].Value, Rest = m.Groups["rest"].Value.Trim() });
            }
            return entries;
        }

        private static Dictionary<string, bool> SecondLifeFunctions()
        {
            Dictionary<string, bool> names = new Dictionary<string, bool>(StringComparer.Ordinal);   // name -> deprecated
            foreach (string line in File.ReadAllLines(Path.Combine(RepositoryRoot(), FixturePath)))
            {
                if (line.Length == 0 || line[0] != 'F')
                    continue;
                string[] f = line.Split('\t');
                names[f[1]] = f[2] == "D";
            }
            return names;
        }

        [Test]
        public void TheFinderSeesTheShoutsThatAreKnownToBeThere()
        {
            Dictionary<string, int> sites = ShoutSites();
            // Whole-function stubs, branches inside working functions, and the same words said as an error line: one of each is enough to know the regex still works.
            Assert.That(sites, Does.ContainKey("llSetDamage"), "a whole-function stub");
            Assert.That(sites, Does.ContainKey("iwMatchList"), "an error line that says it is not implemented");
            Assert.That(sites, Does.ContainKey("llRefreshPrimURL"), "an error line that says not yet supported");
            Assert.That(sites["iwMatchList"], Is.EqualTo(3), "each site counts");
            Assert.That(sites, Does.Not.ContainKey("NotImplemented"), "the helper that shouts is not a site");
            Assert.That(sites, Does.Not.ContainKey("llGetAgentInfo"), "a commented-out call is not a site");
        }

        [Test]
        public void EveryShoutOfTheEngineHasARowInTheCoveragePage()
        {
            Dictionary<string, int> sites = ShoutSites();
            Dictionary<string, Entry> entries = CoverageEntries().ToDictionary(e => e.Name);
            List<string> problems = new List<string>();
            foreach (KeyValuePair<string, int> site in sites.OrderBy(s => s.Key, StringComparer.Ordinal))
            {
                if (!entries.TryGetValue(site.Key, out Entry entry))
                    problems.Add(site.Key + " shouts that something is not implemented at " + site.Value + " place(s) and has no row in '" + SectionHeading + "' of " + DocPath);
                else if (entry.Sites != site.Value)
                    problems.Add(site.Key + " has " + site.Value + " shout site(s) and its row says " + entry.Sites + ": a new partial branch must be built or written down");
            }
            Assert.That(problems, Is.Empty, string.Join("\n", problems));
        }

        [Test]
        public void NoRowOfTheCoveragePageIsStale()
        {
            Dictionary<string, int> sites = ShoutSites();
            List<string> stale = CoverageEntries().Where(e => !sites.ContainsKey(e.Name)).Select(e => e.Name).ToList();
            Assert.That(stale, Is.Empty, "these rows name a function that no longer shouts: remove them: " + string.Join(", ", stale));
        }

        [Test]
        public void EveryRowSaysWhatKindOfShoutItIsAndTheKindIsTrue()
        {
            Dictionary<string, bool> secondLife = SecondLifeFunctions();
            HashSet<string> stubs = WholeFunctionStubs();
            List<string> problems = new List<string>();
            foreach (Entry e in CoverageEntries())
            {
                if (!Kinds.Contains(e.Kind))
                {
                    problems.Add(e.Name + ": kind '" + e.Kind + "' is none of " + string.Join(", ", Kinds));
                    continue;
                }
                bool inSecondLife = secondLife.TryGetValue(e.Name, out bool deprecated);
                switch (e.Kind)
                {
                    case "stub":
                        if (!stubs.Contains(e.Name))
                            problems.Add(e.Name + " is called a stub but its body is more than the shout");
                        break;
                    case "not-sl":
                        if (inSecondLife)
                            problems.Add(e.Name + " is called not-sl but Second Life's current LSL has it");
                        break;
                    case "deprecated":
                        if (!inSecondLife || !deprecated)
                            problems.Add(e.Name + " is called deprecated but Second Life's list does not mark it so");
                        break;
                    case "delayed":
                        if (!inSecondLife || deprecated)
                            problems.Add(e.Name + " is called delayed but is not a current Second Life function");
                        else if (stubs.Contains(e.Name))
                            problems.Add(e.Name + " is called delayed but is a whole-function stub (Planned in the stage 0 guard, or Delayed there)");
                        if (!Regex.IsMatch(e.Rest, @"\w{12,}"))
                            problems.Add(e.Name + " is delayed and its row says nothing about what unblocks it");
                        break;
                }
            }
            Assert.That(problems, Is.Empty, string.Join("\n", problems));
        }

        [Test]
        public void ARealSecondLifeFunctionIsNeverHalfDoneWithoutADelayedRow()
        {
            // The rule of batch S1-11: no shipped, current Second Life function shouts "not implemented" for a documented parameter unless the page says it is Delayed and what unblocks it.
            // Whole-function stubs are the stage 0 guard's (Planned there) and a deprecated name keeps the name as Second Life does.
            Dictionary<string, bool> secondLife = SecondLifeFunctions();
            HashSet<string> stubs = WholeFunctionStubs();
            Dictionary<string, Entry> entries = CoverageEntries().ToDictionary(e => e.Name);
            List<string> half = new List<string>();
            foreach (string name in ShoutSites().Keys)
            {
                if (secondLife.TryGetValue(name, out bool deprecated) && !deprecated && !stubs.Contains(name)
                    && !(entries.TryGetValue(name, out Entry e) && e.Kind == "delayed"))
                    half.Add(name);
            }
            Assert.That(half, Is.Empty, "a working Second Life function that still shouts: " + string.Join(", ", half));
        }
    }
}
