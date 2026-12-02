using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using NUnit.Framework.Interfaces;

[assembly: Halcyon.IntegrationTests.Viewer.TestTimings]

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// The timing report of a viewer test run (brief 60): when <c>HALCYON_TEST_TIMINGS=1</c> is set, the end of the run prints one line per
    /// fixture (its tests, its set-up and tear-down seconds, its test bodies' seconds) and the ten slowest tests, to
    /// <c>HALCYON_TEST_TIMINGS_FILE</c> (default <c>viewer-test-timings.txt</c> in the test run's work directory) and to the console. Without the
    /// variable the action does nothing. The shard runner (<c>eng/viewer-shards.py</c>) sets both and reads the files back for its weights.
    /// <para>
    /// A fixture's "set-up" is the gap between the end of the previous test and the start of its own first test, which holds the previous fixture's
    /// tear-down and its own set-up fixture and one-time set-up (a region started, a seed built). The gap before the very first test is the
    /// host's and the world's start and is printed on its own line.
    /// </para>
    /// </summary>
    [AttributeUsage(AttributeTargets.Assembly)]
    public sealed class TestTimingsAttribute : Attribute, ITestAction
    {
        private static readonly object s_lock = new object();
        private static readonly bool s_enabled = Environment.GetEnvironmentVariable("HALCYON_TEST_TIMINGS") == "1";
        private static readonly List<Entry> s_entries = new List<Entry>();
        private static readonly Dictionary<string, DateTime> s_starts = new Dictionary<string, DateTime>();

        public ActionTargets Targets
        {
            get { return ActionTargets.Suite | ActionTargets.Test; }
        }

        public void BeforeTest(ITest test)
        {
            if (!s_enabled || test.IsSuite)
                return;

            lock (s_lock)
                s_starts[test.Id] = DateTime.UtcNow;
        }

        public void AfterTest(ITest test)
        {
            if (!s_enabled)
                return;

            DateTime end = DateTime.UtcNow;

            if (test.IsSuite)
            {
                if (test.TestType == "Assembly")
                    Write(Report());

                return;
            }

            lock (s_lock)
            {
                DateTime start;
                if (s_starts.TryGetValue(test.Id, out start))
                    s_entries.Add(new Entry(test.ClassName ?? "?", test.FullName, start, end));
            }
        }

        private static string Report()
        {
            Entry[] entries;
            lock (s_lock)
                entries = s_entries.OrderBy(e => e.Start).ToArray();

            StringBuilder text = new StringBuilder();
            if (entries.Length == 0)
                return "Viewer test timings: no test ran.\n";

            DateTime hostStart = Process.GetCurrentProcess().StartTime.ToUniversalTime();
            text.Append("Before the first test (host and world start): ").Append(Seconds((entries[0].Start - hostStart).TotalSeconds)).Append(" s\n");
            text.Append("Fixture timings in seconds: tests, set-up and tear-down gap before the first test, test bodies\n");

            DateTime previousEnd = entries[0].Start;
            List<string> order = new List<string>();
            Dictionary<string, double[]> perFixture = new Dictionary<string, double[]>();
            foreach (Entry entry in entries)
            {
                string fixture = entry.Fixture.Substring(entry.Fixture.LastIndexOf('.') + 1);
                double[] row;
                if (!perFixture.TryGetValue(fixture, out row))
                {
                    row = new double[3];
                    perFixture[fixture] = row;
                    order.Add(fixture);
                    row[1] = Math.Max(0, (entry.Start - previousEnd).TotalSeconds);
                }

                row[0] += 1;
                row[2] += (entry.End - entry.Start).TotalSeconds;
                if (entry.End > previousEnd)
                    previousEnd = entry.End;
            }

            foreach (string fixture in order.OrderByDescending(f => perFixture[f][1] + perFixture[f][2]))
            {
                double[] row = perFixture[fixture];
                text.Append("  ").Append(fixture.PadRight(44)).Append(' ').Append(row[0].ToString("0", CultureInfo.InvariantCulture).PadLeft(4))
                    .Append(' ').Append(Seconds(row[1]).PadLeft(8)).Append(' ').Append(Seconds(row[2]).PadLeft(8)).Append('\n');
            }

            text.Append("Slowest ten tests, seconds:\n");
            foreach (Entry entry in entries.OrderByDescending(e => e.Seconds).Take(10))
                text.Append("  ").Append(Seconds(entry.Seconds).PadLeft(8)).Append("  ").Append(entry.TestName).Append('\n');

            return text.ToString();
        }

        private static void Write(string text)
        {
            string path = Environment.GetEnvironmentVariable("HALCYON_TEST_TIMINGS_FILE");
            if (String.IsNullOrEmpty(path))
                path = Path.Combine(TestContext.CurrentContext.WorkDirectory, "viewer-test-timings.txt");

            try
            {
                File.WriteAllText(path, text);
            }
            catch (IOException)
            {
                // The console copy below is still there.
            }

            Console.Error.Write(text);
        }

        private static string Seconds(double value)
        {
            return value.ToString("0.0", CultureInfo.InvariantCulture);
        }

        private sealed class Entry
        {
            public Entry(string fixture, string testName, DateTime start, DateTime end)
            {
                Fixture = fixture;
                TestName = testName;
                Start = start;
                End = end;
            }

            public string Fixture { get; private set; }
            public string TestName { get; private set; }
            public DateTime Start { get; private set; }
            public DateTime End { get; private set; }
            public double Seconds { get { return (End - Start).TotalSeconds; } }
        }
    }
}
