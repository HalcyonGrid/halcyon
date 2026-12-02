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

        // The phrases that say a thing is missing. Compared with every string literal of a shout call joined together (so "a: " + "not implemented" and "not impl" + "emented" are read as one), and with
        // each string literal anywhere in the engine (so a message held in a variable and shouted later is found where it is written).
        private static readonly Regex Phrase = new Regex(@"not\s+implemented|not\s+yet\s+supported|not\s+supported\s+yet", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex ShoutCall = new Regex(@"\b(?<name>NotImplemented|LSLError|ScriptShoutError|ShoutError)\s*\(", RegexOptions.Compiled);

        private static readonly Regex MethodStart = new Regex(
            @"^[ \t]*(?:public|private|internal|protected)(?:[ \t]+(?:static|virtual|override|sealed|unsafe))*[ \t]+[\w<>\[\]\.,\?]+[ \t]+(\w+)[ \t]*\(",
            RegexOptions.Compiled | RegexOptions.Multiline);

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

        /// <summary>The text with every comment blanked (same length, so positions stay) and string literals left alone: a scan that knows a quote from a slash.</summary>
        internal static string BlankComments(string text)
        {
            char[] c = text.ToCharArray();
            int i = 0;
            while (i < c.Length)
            {
                if (c[i] == '/' && i + 1 < c.Length && c[i + 1] == '/')
                {
                    while (i < c.Length && c[i] != '\n' && c[i] != '\r') c[i++] = ' ';
                }
                else if (c[i] == '/' && i + 1 < c.Length && c[i + 1] == '*')
                {
                    c[i++] = ' '; c[i++] = ' ';
                    while (i < c.Length && !(c[i] == '*' && i + 1 < c.Length && c[i + 1] == '/'))
                    {
                        if (c[i] != '\n' && c[i] != '\r') c[i] = ' ';
                        i++;
                    }
                    if (i < c.Length) { c[i++] = ' '; if (i < c.Length) c[i++] = ' '; }
                }
                else if (c[i] == '"' || c[i] == '\'')
                    i = SkipLiteral(c, i);
                else
                    i++;
            }
            return new string(c);
        }

        /// <summary>The index just past the string or character literal that starts at <paramref name="start"/> (a regular, verbatim, interpolated or character literal).</summary>
        private static int SkipLiteral(char[] c, int start)
        {
            char quote = c[start];
            bool verbatim = quote == '"' && start > 0 && (c[start - 1] == '@' || (start > 1 && c[start - 1] == '$' && c[start - 2] == '@') || (start > 1 && c[start - 1] == '@' && c[start - 2] == '$'));
            int i = start + 1;
            while (i < c.Length)
            {
                if (verbatim)
                {
                    if (c[i] == '"') { if (i + 1 < c.Length && c[i + 1] == '"') { i += 2; continue; } return i + 1; }
                }
                else
                {
                    if (c[i] == '\\') { i += 2; continue; }
                    if (c[i] == quote) return i + 1;
                    if (c[i] == '\n') return i;   // an unterminated literal: do not run on
                }
                i++;
            }
            return i;
        }

        /// <summary>The string literals in text[from, to), contents only (an escaped quote stays as written).</summary>
        private static List<string> LiteralsIn(string text, int from, int to)
        {
            char[] c = text.ToCharArray();
            List<string> literals = new List<string>();
            int i = from;
            while (i < to)
            {
                if (c[i] == '"')
                {
                    int end = SkipLiteral(c, i);
                    literals.Add(text.Substring(i + 1, Math.Max(0, Math.Min(end, to) - i - 2)));
                    i = end;
                }
                else if (c[i] == '\'')
                    i = SkipLiteral(c, i);
                else
                    i++;
            }
            return literals;
        }

        /// <summary>The index of the ')' that closes the call whose '(' is just before <paramref name="from"/>, or the end of the text.</summary>
        private static int CallEnd(string text, int from)
        {
            char[] c = text.ToCharArray();
            int depth = 1;
            int i = from;
            while (i < c.Length)
            {
                if (c[i] == '"' || c[i] == '\'') { i = SkipLiteral(c, i); continue; }
                if (c[i] == '(') depth++;
                else if (c[i] == ')' && --depth == 0) return i;
                i++;
            }
            return c.Length;
        }

        /// <summary>
        /// The shout sites of one source text, by the method they are in: how many each. A site is a call of <c>NotImplemented</c> (whatever its argument), a call of <c>LSLError</c>, <c>ScriptShoutError</c> or
        /// <c>ShoutError</c> whose string literals, joined, say a thing is not implemented or not (yet) supported, or any other string literal that says so (a message held in a variable). What it cannot see: a message
        /// built at run time from text held in another class, or read from data.
        /// </summary>
        internal static Dictionary<string, int> ShoutSitesIn(string source, string label)
        {
            string text = BlankComments(source);
            List<Match> methods = MethodStart.Matches(text).Cast<Match>().ToList();
            List<(int Index, int End)> counted = new List<(int, int)>();
            List<int> sites = new List<int>();

            foreach (Match call in ShoutCall.Matches(text))
            {
                if (call.Index >= 5 && text.Substring(call.Index - 5, 5) == "void ")
                    continue;   // the declaration of the helper, not a call
                int argsStart = call.Index + call.Length;
                int end = CallEnd(text, argsStart);
                bool says = call.Groups["name"].Value == "NotImplemented" || Phrase.IsMatch(string.Concat(LiteralsIn(text, argsStart, end)));
                if (says)
                {
                    sites.Add(call.Index);
                    counted.Add((call.Index, end));
                }
            }

            // a literal that says it anywhere else (a message in a variable, shouted later)
            char[] chars = text.ToCharArray();
            for (int i = 0; i < chars.Length;)
            {
                if (chars[i] == '"')
                {
                    int end = SkipLiteral(chars, i);
                    string literal = text.Substring(i + 1, Math.Max(0, end - i - 2));
                    if (Phrase.IsMatch(literal) && !counted.Any(c => i >= c.Index && i < c.End))
                        sites.Add(i);
                    i = end;
                }
                else if (chars[i] == '\'')
                    i = SkipLiteral(chars, i);
                else
                    i++;
            }

            Dictionary<string, int> bySite = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (int site in sites)
            {
                Match owner = methods.LastOrDefault(m => m.Index < site);
                string name = owner == null ? "(outside any method of " + label + ")" : owner.Groups[1].Value;
                if (name == "NotImplemented")
                    continue;   // the helper itself says it
                bySite[name] = (bySite.TryGetValue(name, out int n) ? n : 0) + 1;
            }
            return bySite;
        }

        /// <summary>The shout sites of the engine, by the method they are in: how many each.</summary>
        internal static Dictionary<string, int> ShoutSites()
        {
            Dictionary<string, int> sites = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (string file in Directory.GetFiles(Path.Combine(RepositoryRoot(), "src/Halcyon.Scripting"), "LSLSystemAPI*.cs"))
            {
                foreach (KeyValuePair<string, int> site in ShoutSitesIn(File.ReadAllText(file), Path.GetFileName(file)))
                    sites[site.Key] = (sites.TryGetValue(site.Key, out int n) ? n : 0) + site.Value;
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

        // ---------------------------------------------------------------- the finder itself, on synthetic source (the review's mutations)

        private static Dictionary<string, int> Sites(string body)
        {
            return ShoutSitesIn("namespace N { class C {\n public void llX()\n {\n" + body + "\n }\n } }", "synthetic");
        }

        [TestCase("NotImplemented(\"llX\");")]
        [TestCase("NotImplemented(name);")]
        [TestCase("NotImplemented(\"llX: \" + variable);")]
        [TestCase("NotImplemented(Name(1, 2));")]
        [TestCase("ScriptShoutError(\"llX: not implemented\");")]
        [TestCase("ScriptShoutError(\"llX: \" + \"not implemented\");")]
        [TestCase("ScriptShoutError(\"llX: not impl\" + \"emented\");")]
        [TestCase("ScriptShoutError(\"llX: Not  Implemented\");")]
        [TestCase("LSLError(string.Format(\"{0}: is not yet supported\", n));")]
        [TestCase("LSLError($\"{n} is not supported yet\");")]
        [TestCase("LSLError(@\"verbatim \"\"quoted\"\" not implemented\");")]
        [TestCase("ShoutError(cond ? \"fine\" : \"not implemented\");")]
        [TestCase("string msg = \"this is not implemented\";\n ScriptShoutError(msg);")]
        [TestCase("ScriptShoutError(\"a\" + (x ? \"b\" : \"c\") + \" not yet supported\");")]
        public void TheFinderSeesAShoutHoweverItIsWritten(string body)
        {
            Assert.That(Sites(body), Is.EqualTo(new Dictionary<string, int> { { "llX", 1 } }), body);
        }

        [TestCase("ScriptShoutError(\"the notecard could not be found\");")]
        [TestCase("ScriptShoutError(\"llX: \" + reason);")]
        [TestCase("LSLError(\"not allowed\");")]
        [TestCase("string note = \"nothing to see\";")]
        [TestCase("// NotImplemented(\"llX\");")]
        [TestCase("/* ScriptShoutError(\"not implemented\"); */")]
        [TestCase("int a = 1; // NotImplemented(name);")]
        [TestCase("string url = \"http://example.org/not-implemented\";")]
        public void TheFinderLeavesAlonePlainShoutsAndComments(string body)
        {
            Assert.That(Sites(body), Is.Empty, body);
        }

        [Test]
        public void ASiteIsCountedOnceWhereverItsPartsAre()
        {
            Assert.That(Sites("ScriptShoutError(\"x not implemented \" + \"and not yet supported\");"), Is.EqualTo(new Dictionary<string, int> { { "llX", 1 } }), "one call, however many words");
            Assert.That(Sites("NotImplemented(\"a not implemented\");"), Is.EqualTo(new Dictionary<string, int> { { "llX", 1 } }), "a literal inside a counted call is not a second site");
            Assert.That(Sites("NotImplemented(\"a\");\n NotImplemented(b);\n ScriptShoutError(\"c not implemented\");"), Is.EqualTo(new Dictionary<string, int> { { "llX", 3 } }));
        }

        [Test]
        public void TheHelperThatShoutsIsNotASiteAndItsDeclarationIsNotACall()
        {
            string source = "class C {\n internal void NotImplemented(string command)\n {\n if (x) throw new E(\"Command not implemented: \" + command);\n else ScriptShoutError(\"Command not implemented: \" + command);\n }\n"
                + " public void llY() { NotImplemented(\"llY\"); }\n}";
            Assert.That(ShoutSitesIn(source, "synthetic"), Is.EqualTo(new Dictionary<string, int> { { "llY", 1 } }));
        }

        [Test]
        public void TheSitesAreAttributedToTheMethodTheyAreIn()
        {
            string source = "class C {\n public int llA() { NotImplemented(\"llA\"); return 0; }\n private void Helper(int a)\n {\n ScriptShoutError(\"not implemented\");\n }\n public void llB() { }\n}";
            Assert.That(ShoutSitesIn(source, "synthetic"), Is.EqualTo(new Dictionary<string, int> { { "llA", 1 }, { "Helper", 1 } }));
        }
    }
}
