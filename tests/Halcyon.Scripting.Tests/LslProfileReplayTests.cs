using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Halcyon.Configuration;
using Halcyon.Phlox.Glue;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;

using MCompilerFrontend = Halcyon.Phlox.Glue.CompilerFrontend;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// Replays Fixtures/lsl-profile.txt: the nine cases of the Second Life harness's <c>profile</c> suite (llScriptProfiler and
    /// llGetSPMaxMemory), as Second Life answered them on 2026-11-19 (every answer <c>Measured</c>). The cases are
    /// order-dependent, so they run in the fixture's order in one script, written as the suite is, through the real VM and
    /// <see cref="LSLSystemAPI"/>. Only the rule is compared, as the request said: yes or no, never a byte count (Mono's are not
    /// Phlox's); Second Life's raw numbers are in the fixture's fourth column for reading. A line with a sixth column is a
    /// known difference: the fifth is the answer Halcyon gives today, the sixth why; a normal test holds it and an Explicit one
    /// expects Second Life's. The decision on each is the owner's.
    /// </summary>
    [TestFixture]
    public class LslProfileReplayTests
    {
        private Scene world;
        private MockScriptEngine engine;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            var configSource = new ConfigSource();
            configSource.AddConfig("Phlox");
            world = SceneHelper.CreateScene(9205, 1000, 1000);
            engine = new MockScriptEngine(world, configSource);
        }

        [OneTimeTearDown]
        public void OneTimeTearDown()
        {
            SceneHelper.TearDownScene(world);
        }

        private static string RepositoryRoot()
        {
            DirectoryInfo dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Halcyon.slnx")))
                dir = dir.Parent;
            Assert.That(dir, Is.Not.Null);
            return dir.FullName;
        }

        private static List<string[]> Rows()
        {
            string path = Path.Combine(RepositoryRoot(), "tests/Halcyon.Scripting.Tests/Fixtures/lsl-profile.txt");
            return File.ReadAllLines(path, Encoding.UTF8)
                .Where(l => l.Length > 0 && l[0] != '#')
                .Select(l => l.Split('\t'))
                .ToList();
        }

        private static string Id(string caseLine) => caseLine.Split('|')[0];

        public static IEnumerable<TestCaseData> Cases()
        {
            foreach (string[] c in Rows().Where(r => r.Length < 6))
                yield return new TestCaseData(Id(c[0]), c[1]).SetName("Profile " + Id(c[0]));
        }

        public static IEnumerable<TestCaseData> KnownDifferences()
        {
            foreach (string[] c in Rows().Where(r => r.Length >= 6))
                yield return new TestCaseData(Id(c[0]), c[4]).SetName("Profile " + Id(c[0]) + " Halcyon today");
        }

        public static IEnumerable<TestCaseData> KnownDifferencesAsSecondLifeAnswers()
        {
            foreach (string[] c in Rows().Where(r => r.Length >= 6))
                yield return new TestCaseData(Id(c[0]), c[1], c[5]).SetName("Profile " + Id(c[0]) + " as Second Life");
        }

        [TestCaseSource(nameof(Cases))]
        [TestCaseSource(nameof(KnownDifferences))]
        public void AnswersAsTheFixtureSays(string id, string expected)
        {
            Assert.That(Answers()[id], Is.EqualTo(expected), id);
        }

        // Second Life's own answer to the cases above that Halcyon answers differently today. Explicit: it fails until the owner's
        // decision changes Halcyon, so it is run on purpose to list the differences.
        [Explicit("known differences from Second Life, pending the owner's decision; run to list them")]
        [TestCaseSource(nameof(KnownDifferencesAsSecondLifeAnswers))]
        public void AnswersAsSecondLifeDoes(string id, string expected, string why)
        {
            Assert.That(Answers()[id], Is.EqualTo(expected), id + ": " + why);
        }

        // The harness's four operations as the suite writes them (suites/profile.lsl, version profile 1), reduced to what is
        // compared: i:1 or i:0. The suite's state, gPeakBefore, lives in the script as it does there.
        private const string Suite = @"
string gOut;
integer gPeakBefore;
integer gRestartNow;

string t(integer x) { return ""i:"" + (string)x; }

list grow(integer n)
{
    list l;
    integer i;
    for (i = 0; i < n; ++i) l += [i];
    return l;
}

// [started > 0, grew by the allocation, did not grow after PROFILE_NONE, still > 0 after PROFILE_NONE]
string sequence(integer n)
{
    llScriptProfiler(PROFILE_SCRIPT_MEMORY);
    integer a = llGetSPMaxMemory();
    list x = grow(n);
    integer b = llGetSPMaxMemory();
    llScriptProfiler(PROFILE_NONE);
    list y = grow(n * 2);
    integer c = llGetSPMaxMemory();
    gPeakBefore = c;
    return t(a > 0) + ""|"" + t(b > a) + ""|"" + t(c == b) + ""|"" + t(c > 0);
}

// [the new peak is not below the old one]
string restart()
{
    llScriptProfiler(PROFILE_SCRIPT_MEMORY);
    integer now = llGetSPMaxMemory();
    llScriptProfiler(PROFILE_NONE);
    gRestartNow = now;
    return t(now >= gPeakBefore);
}

// [the peak grew after llScriptProfiler(n)]
string flag(integer n)
{
    llScriptProfiler(PROFILE_NONE);
    llScriptProfiler(n);
    integer a2 = llGetSPMaxMemory();
    list z = grow(60);
    integer b2 = llGetSPMaxMemory();
    llScriptProfiler(PROFILE_NONE);
    return t(b2 > a2);
}

default
{
    state_entry()
    {
@CASES@
    }
}";

        // What each llGetSPMaxMemory case asks, as a yes/no: the case ids say where in the order each one stands.
        private static string PeakQuestion(string id)
        {
            switch (id)
            {
                case "prof-before": return "t(llGetSPMaxMemory() == 0)";                       // zero before any profiling
                case "prof-after-none": return "t(llGetSPMaxMemory() == gPeakBefore && gPeakBefore > 0)"; // kept after the sequence
                // kept after the restart's PROFILE_NONE: not zero, not below what the restart read. (Second Life's answer is equal to it
                // to the byte; Phlox counts the script's own bookkeeping between the read and the stop, so the rule is "not below".)
                case "prof-after-restart": return "t(llGetSPMaxMemory() >= gRestartNow && gRestartNow > 0)";
                default: throw new InvalidOperationException("no question for " + id);
            }
        }

        private static string Call(string caseLine)
        {
            string[] tokens = caseLine.Split('|');
            string id = tokens[0];
            switch (tokens[1])
            {
                case "llGetSPMaxMemory": return PeakQuestion(id);
                case "sequence": return "sequence(" + tokens[2].Substring(2) + ")";
                case "restart": return "restart()";
                case "flag": return "flag(" + tokens[2].Substring(2) + ")";
                default: throw new InvalidOperationException("the fixture has an operation this test does not know: " + tokens[1]);
            }
        }

        private sealed class Errors : ILSLListener
        {
            public readonly List<string> Messages = new List<string>();
            public void Info(string message) { }
            public void Error(string message) { Messages.Add(message); }
            public bool HasErrors() { return Messages.Count > 0; }
            public void CompilationFinished() { }
        }

        private Dictionary<string, string> cache;

        // Runs every case, in the fixture's order, in one script, and returns each case's answer.
        private Dictionary<string, string> Answers()
        {
            if (cache != null)
                return cache;

            List<string[]> rows = Rows();
            string body = string.Concat(rows.Select(r => "        gOut += \"" + Id(r[0]) + "=\" + " + Call(r[0]) + " + \";\";\n"));
            string source = Suite.Replace("@CASES@", body);

            var errors = new Errors();
            CompiledScript script = new MCompilerFrontend(errors).Compile(source);
            Assert.That(script, Is.Not.Null, string.Join("; ", errors.Messages));

            var sop = SceneUtil.RandomSOP("Root", 1);
            new SceneObjectGroup(sop);
            var api = new LSLSystemAPI(engine, sop, 0, UUID.Zero);
            var shim = new SyscallShim(call => { });
            shim.SystemAPI = api;
            var interpreter = new Interpreter(script, shim);
            shim.Interpreter = interpreter;
            api.Script = interpreter;

            while (interpreter.ScriptState.RunState == RuntimeState.Status.Running)
                interpreter.Tick();   // the global initialisers
            EventInfo entry = interpreter.Script.FindEvent(interpreter.ScriptState.LSLState, (int)SupportedEventList.Events.STATE_ENTRY);
            interpreter.ScriptState.DoEvent(entry, new PostedEvent { EventType = SupportedEventList.Events.STATE_ENTRY, Args = new object[0] }, new object[0]);
            int guard = 0;
            while (interpreter.ScriptState.RunState == RuntimeState.Status.Running)
            {
                interpreter.Tick();
                Assert.That(++guard, Is.LessThan(2000000), "the script did not finish");
            }

            string all = (string)interpreter.ScriptState.Globals[0];
            cache = all.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Split(new[] { '=' }, 2))
                .ToDictionary(p => p[0], p => p[1]);
            return cache;
        }
    }
}
