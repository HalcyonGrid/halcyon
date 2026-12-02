using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Halcyon.WireCompare.Compare;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// Tests of the tests (brief 51 stage B review): that each section classifies with the thresholds that are its own, that every threshold is in the guide's table, and two canaries that would trip on a comparer
    /// that printed what it must not (a path or a date, a number derived from the own avatar's positions).
    /// </summary>
    [TestFixture]
    public class SoundnessTests
    {
        // Each section is run on its own over a pair of signatures that reach every branch, and the thresholds that classified something are collected: a section that took another section's threshold (the rate of a
        // message for the speed of an avatar) is not a section that uses its own.

        /// <summary>A run that reaches every section: a login scenario, a stream with reliable packets, acknowledged and resent, requests and answers, own updates with a stall and a drift, a key held.</summary>
        private static Sig Rich(double rttMs, double extraGapMs)
        {
            Sig s = new Sig(scenario: "login-cold");
            s.Pkt(0, "out", "UseCircuitCode", 40, 1000, rel: true);
            s.Pkt(100, "in", "RegionHandshake", 300, 2000, rel: true);
            for (int i = 0; i < 100; i++)
            {
                double t = i * 50;
                bool reliable = i % 3 == 0;
                s.Pkt(t, "out", "AgentUpdate", 80, i, rel: reliable, shape: Sig.Field("AgentData", "ControlFlags", i < 50 ? 1 : 0));
                if (reliable)
                    s.Pkt(t + rttMs, "in", "PacketAck", 30, 3000 + i, acked: new long[] { i });
                if (i == 7)
                    s.Pkt(t + 25, "out", "AgentUpdate", 80, i, rel: true, res: true);
            }

            for (int i = 0; i < 100; i++)
                s.Own(i * 50 + 5 + (i >= 50 ? extraGapMs : 0), 0.15 * i + (i >= 50 ? 0.7 : 0), 0, 0, 3, 0, 0, seq: i);
            for (int i = 0; i < 4; i++)
            {
                s.Pkt(5000 + i * 100, "out", "ChatFromViewer", 60, 500 + i);
                s.Pkt(5000 + i * 100 + 80 + rttMs, "in", "ChatFromSimulator", 70, 600 + i);
            }

            for (int i = 0; i < 12; i++)
                s.Pkt(5600 + i * 5, "in", "ObjectProperties", 90, 700 + i);
            return s;
        }

        private static Dictionary<string, SortedSet<string>> Used(Sig a, Sig b)
        {
            LoadedRun la = SignatureLoader.Load(new StringReader(a.Text()), Vocabulary.Default);
            LoadedRun lb = SignatureLoader.Load(new StringReader(b.Text()), Vocabulary.Default);
            Assert.That(la.Refusal ?? lb.Refusal, Is.Null);
            CompareContext context = new CompareContext(la.Run, lb.Run, new ComparisonOptions());
            PhaseView View(RunData run)
            {
                return new PhaseView(run, new PhaseInfo { Name = "(run)", First = 0, End = run.Packets.Count, StartT = 0, EndT = run.LastT }, -1);
            }

            Dictionary<string, SortedSet<string>> used = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
            foreach (ReportSection section in Comparer.Sections)
            {
                SortedSet<string> names = new SortedSet<string>(StringComparer.Ordinal);
                Tolerance.Observer = n => names.Add(n);
                try
                {
                    section.Compare(View(la.Run), View(lb.Run), context);
                }
                finally
                {
                    Tolerance.Observer = null;
                }

                used[section.Name] = names;
            }

            return used;
        }

        [Test]
        public void Each_section_classifies_with_the_thresholds_that_are_its_own()
        {
            Dictionary<string, SortedSet<string>> used = Used(Rich(20, 0), Rich(40, 400));
            // The short-phase rule needs a phase of under a second: a second pair of signatures.
            Sig Short()
            {
                Sig s = new Sig();
                s.Stream("in", "ObjectProperties", 12, 10, 20, 60);
                return s;
            }

            foreach (KeyValuePair<string, SortedSet<string>> extra in Used(Short(), Short()))
                used[extra.Key].UnionWith(extra.Value);

            Assert.That(used["Messages"], Is.EqualTo(new[] { "EventCount", "MeanSize", "Rate", "ShortPhaseCount" }), "Messages");
            Assert.That(used["Sequence"], Is.EqualTo(new[] { "FirstSeen" }), "Sequence");
            Assert.That(used["Timing"], Is.EqualTo(new[] { "AckMedian", "AckTail", "Resends", "Response" }), "Timing");
            Assert.That(used["Own avatar"], Is.EqualTo(new[] { "CorrectionShareSmall", "CorrectionShareSnap", "Distance", "GlideShare", "IntervalMean", "IntervalTail", "Speed", "StallCount" }), "Own avatar");
            Assert.That(used["Input"], Is.EqualTo(new[] { "DropCount", "SpanCount" }), "Input");
            Assert.That(used["Reliability"], Is.EqualTo(new[] { "ReliableShare", "Resends" }), "Reliability");
            Assert.That(used["Shape"], Is.Empty, "Shape compares constants exactly");
        }

        [Test]
        public void A_tolerance_knows_the_name_of_the_threshold_it_is()
        {
            Assert.That(Thresholds.Rate.Name, Is.EqualTo("Rate"));
            Assert.That(Thresholds.Speed.Name, Is.EqualTo("Speed"));
            Assert.That(Thresholds.EventCount.Name, Is.EqualTo("EventCount"), "two thresholds with the same numbers are told apart by name");
            Assert.That(Thresholds.StallCount.Name, Is.EqualTo("StallCount"));
        }

        // Every threshold is in the table, and so in the guide (the guide's table is held equal to the table by CompareGuideTests).

        [Test]
        public void Every_public_threshold_of_the_code_is_a_row_of_the_table()
        {
            string[] inTable = Thresholds.Table.Select(t => t.Name).ToArray();
            string[] declared = typeof(Thresholds).GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => f.Name).ToArray();
            Assert.That(declared, Is.Not.Empty);
            foreach (string name in declared)
                Assert.That(inTable, Does.Contain(name), name + " is a threshold of the code and has no row (with its reason) in the table and in the guide");
            Assert.That(inTable.Distinct().Count(), Is.EqualTo(inTable.Length), "a row once");
            foreach (string name in inTable)
                Assert.That(declared, Does.Contain(name), "a row for a threshold the code does not have: " + name);
        }

        [Test]
        public void No_threshold_is_hidden_in_a_section_as_a_literal()
        {
            // The numbers that decide a verdict are Thresholds' and not private constants of the code that uses them.
            string dir = Path.Combine(Path.GetDirectoryName(ThisFile()), "..", "..", "tools", "Halcyon.WireCompare", "Compare");
            foreach (string file in new[] { "Sections.cs", "Analysis.cs", "ReportSection.cs", "Comparer.cs" })
            {
                string text = File.ReadAllText(Path.Combine(dir, file));
                Assert.That(Regex.IsMatch(text, @"private const (int|double|long) \w+ = "), Is.False, file + " holds a private numeric constant: it is a threshold, with a row in the table");
                Assert.That(text, Does.Not.Contain("1e-9"), file);
            }
        }

        private static string ThisFile([System.Runtime.CompilerServices.CallerFilePath] string path = "")
        {
            return path;
        }

        // Canaries.

        private static string TodayInManyFormats(DateTime now, out string[] formats)
        {
            formats = new[] { "yyyy-MM-dd", "yyyyMMdd", "yyyy/MM/dd", "dd/MM/yyyy", "MM/dd/yyyy", "d MMMM yyyy", "MMMM d, yyyy", "ddd MMM d", "yyyy-MM-ddTHH", "HH:mm:ss" }.Select(f => now.ToString(f, CultureInfo.InvariantCulture)).ToArray();
            return string.Join(" | ", formats);
        }

        [Test]
        public void No_path_name_or_date_of_the_machine_reaches_the_report_or_the_terminal()
        {
            string dir = Path.Combine(Path.GetTempPath(), "wire-canary-" + Guid.NewGuid().ToString("N"));
            string cwd = Path.Combine(dir, "cwd-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(cwd);
            string previous = Directory.GetCurrentDirectory();
            try
            {
                File.WriteAllText(Path.Combine(dir, "a.jsonl"), ComparerTests.Walk().Text());
                File.WriteAllText(Path.Combine(dir, "b.jsonl"), ComparerTests.Walk(agentSize: 120).Text());
                Directory.SetCurrentDirectory(cwd);
                StringWriter o = new StringWriter();
                StringWriter e = new StringWriter();
                int code = Program.Run(new[] { "compare", Path.Combine(dir, "a.jsonl"), Path.Combine(dir, "b.jsonl") }, o, e);
                Assert.That(code, Is.EqualTo(1), e.ToString());
                string said = o.ToString() + "\n" + e.ToString();

                string[] machine = new[]
                {
                    cwd, Path.GetFileName(cwd), dir, Path.GetFileName(dir), Path.GetTempPath().TrimEnd('/', '\\'), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.UserName, Environment.MachineName,
                    AppContext.BaseDirectory.TrimEnd('/', '\\'), "a.jsonl", "b.jsonl",
                };
                foreach (string secret in machine.Where(m => !string.IsNullOrEmpty(m) && m.Length > 2))
                    Assert.That(said, Does.Not.Contain(secret), "the report or the terminal holds: " + secret);

                TodayInManyFormats(DateTime.Now, out string[] formats);
                TodayInManyFormats(DateTime.UtcNow, out string[] utcFormats);
                foreach (string date in formats.Concat(utcFormats).Where(f => f.Length >= 8).Distinct())
                    Assert.That(said, Does.Not.Contain(date), "a date or time of the run: " + date);
                Assert.That(Regex.IsMatch(said, @"\b\d{4}-\d{2}-\d{2}\b"), Is.False, "no date at all, not even the signatures' own");
                Assert.That(Regex.IsMatch(said, @"\b\d{1,2}:\d{2}:\d{2}\b"), Is.False, "no time of day");
            }
            finally
            {
                Directory.SetCurrentDirectory(previous);
                Directory.Delete(dir, true);
            }
        }

        [Test]
        public void The_comparers_source_names_no_working_directory_environment_or_clock_and_the_command_opens_only_what_it_is_given()
        {
            string tools = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFile()), "..", "..", "tools", "Halcyon.WireCompare"));
            foreach (string file in Directory.GetFiles(Path.Combine(tools, "Compare"), "*.cs"))
            {
                string text = File.ReadAllText(file);
                foreach (string forbidden in new[] { "GetCurrentDirectory", "Environment.", "DateTime.Now", "DateTime.UtcNow", "DateTimeOffset", "AppContext", "Path.GetFullPath", "new FileStream", "new StreamReader(", "FileStream", "File.", "MachineName", "UserName", "GetFolderPath" })
                    Assert.That(text, Does.Not.Contain(forbidden), Path.GetFileName(file) + " must not use " + forbidden);
            }

            string program = File.ReadAllText(Path.Combine(tools, "Program.cs"));
            int start = program.IndexOf("private static int Compare(", StringComparison.Ordinal);
            int end = program.IndexOf("private static int Scenario(", StringComparison.Ordinal);
            Assert.That(start, Is.GreaterThan(0));
            Assert.That(end, Is.GreaterThan(start));
            string compare = program.Substring(start, end - start);
            foreach (string forbidden in new[] { "GetCurrentDirectory", "Environment.", "DateTime", "MachineName", "UserName", "GetFolderPath", "Process.Start" })
                Assert.That(compare, Does.Not.Contain(forbidden), "Program.Compare must not use " + forbidden);

            // The files it opens: the two named inputs (as streams the readers wrap), the partial file it creates (through CreatePrivate) and the rename of it.
            Assert.That(Regex.Matches(compare, @"new FileStream\(").Count, Is.EqualTo(2), "the two signatures and nothing else");
            Assert.That(Regex.Matches(compare, @"new FileStream\(a\.Positional\[[01]\], FileMode\.Open, FileAccess\.Read").Count, Is.EqualTo(2), "opened to read");
            Assert.That(Regex.Matches(compare, @"new StreamReader\(").Count, Is.EqualTo(2), "over the two signatures' streams");
            Assert.That(Regex.Matches(compare, @"new StreamReader\((fileA|fileB),").Count, Is.EqualTo(2), "a reader is made over a stream, never over a path");
            string[] calls = Regex.Matches(compare, @"\b(File|Directory|FileInfo|Path)\.\w+").Select(m => m.Value).Distinct().OrderBy(c => c, StringComparer.Ordinal).ToArray();
            Assert.That(calls, Is.EqualTo(new[] { "Directory.CreateDirectory", "File.Exists", "File.Move", "Path.GetDirectoryName", "Path.GetFullPath" }), "the file calls of the command");
            Assert.That(compare, Does.Contain("CreatePrivate(partial)"));
        }

        // The own avatar's positions never reach the report, and nothing computed from them that the report does not already say (a path, a correction).

        private static (Sig sig, double farthestHorizontal, double farthest3D, double maxX, double maxY, double maxZ) OutAndBack()
        {
            Sig s = new Sig();
            const int steps = 480;
            const double dt = 0.5;
            double[] step = { 3.655, 1.1, 0.37 };
            double[] velocity = { 7.31, 2.2, 0.74 };
            double farthestH = 0;
            double farthest3 = 0;
            double maxX = 0;
            double maxY = 0;
            double maxZ = 0;
            for (int i = 0; i < 2 * steps; i++)
            {
                int along = i < steps ? i : 2 * steps - i;
                double sign = i < steps ? 1 : -1;
                double x = step[0] * along;
                double y = step[1] * along;
                double z = step[2] * along;
                farthestH = Math.Max(farthestH, Math.Sqrt(x * x + y * y));
                farthest3 = Math.Max(farthest3, Math.Sqrt(x * x + y * y + z * z));
                maxX = Math.Max(maxX, x);
                maxY = Math.Max(maxY, y);
                maxZ = Math.Max(maxZ, z);
                s.Own(i * dt * 1000, x, y, z, sign * velocity[0], sign * velocity[1], sign * velocity[2], seq: i);
            }

            return (s, farthestH, farthest3, maxX, maxY, maxZ);
        }

        [Test]
        public void No_number_derived_from_how_far_the_avatar_went_from_where_it_began_reaches_the_report()
        {
            var (sig, h, d, x, y, z) = OutAndBack();
            CompareResult r = Cmp.Run(sig, sig);
            Assert.That(r.Report, Does.Contain("Own avatar"), "the movement was compared");
            Assert.That(h, Is.GreaterThan(1000));
            foreach (double value in new[] { h, d, x, y, z, h * 2, d * 2 - h, Math.Sqrt(h * h + z * z) }.Distinct())
            {
                string whole = Math.Floor(value).ToString("0", CultureInfo.InvariantCulture);
                Assert.That(Regex.IsMatch(r.Report, "(?<![0-9])" + whole + @"(\.|(?![0-9]))"), Is.False, "the report holds " + whole + ", the integer part of a number derived from the positions (" + value.ToString("R", CultureInfo.InvariantCulture) + ")");
            }
        }

        [Test]
        public void The_canary_would_trip_on_a_comparer_that_printed_the_furthest_distance()
        {
            // The canary is shown to see what it looks for: a report that did hold the furthest distance holds its integer part.
            var (_, h, _, _, _, _) = OutAndBack();
            string leaked = "furthest from the first position: " + h.ToString("0.00", CultureInfo.InvariantCulture) + " m";
            string whole = Math.Floor(h).ToString("0", CultureInfo.InvariantCulture);
            Assert.That(Regex.IsMatch(leaked, "(?<![0-9])" + whole + @"(\.|(?![0-9]))"), Is.True);
        }
    }
}
