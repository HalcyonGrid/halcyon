using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Halcyon.Configuration;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;
using InWorldz.Testing;
using LibreMetaverse;
using NUnit.Framework;
using OpenSim.Region.Framework.Scenes;

using MCompilerFrontend = Halcyon.Phlox.Glue.CompilerFrontend;

namespace InWorldz.Phlox.Engine.Tests
{
    /// <summary>
    /// Replays Fixtures/lsl-parity.txt: small return values on which Halcyon differed from Second Life, found as
    /// HalcyonGrid/halcyon issues #64 (hex floats in string casts) and #113 (<c>llList2ListStrided</c> when start equals end,
    /// which is every one-element list with start 0 and end -1). Each line is a case of the Second Life harness's `parity`
    /// suite (handoff sl-checks) with the answer Halcyon is expected to give; the last column says how well that answer is
    /// known: only <c>Measured</c> is Second Life's own, until the check has been run the others are the wiki's, C99's or an
    /// issue's.
    /// </summary>
    [TestFixture]
    public class LslParityTests
    {
        private LSLSystemAPI api;
        private Scene world;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            var configSource = new ConfigSource();
            configSource.AddConfig("InWorldz.Phlox");
            world = SceneHelper.CreateScene(9003, 1000, 1000);
            api = new LSLSystemAPI(new MockScriptEngine(world, configSource), null, 0, UUID.Zero);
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

        public static IEnumerable<TestCaseData> Cases()
        {
            string path = Path.Combine(RepositoryRoot(), "tests/Halcyon.Scripting.Tests/Fixtures/lsl-parity.txt");
            foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
            {
                if (line.Length == 0 || line[0] == '#')
                    continue;
                string[] columns = line.Split('\t');
                string id = columns[0].Split('|')[0];
                yield return new TestCaseData(columns[0], columns[1], columns[2]).SetName("Parity " + id);
            }
        }

        [TestCaseSource(nameof(Cases))]
        public void AnswersAsTheFixtureSays(string caseLine, string expected, string level)
        {
            string[] tokens = caseLine.Split('|');
            string operation = tokens[1];

            List<object> scalars = new List<object>();
            List<object> list = new List<object>();
            bool inList = false;
            foreach (string token in tokens.Skip(2))
            {
                if (token == "[") inList = true;
                else if (token == "]") inList = false;
                else (inList ? list : scalars).Add(Decode(token));
            }

            object[] want = expected.Length == 0 ? new object[0] : expected.Split('|').Select(Decode).ToArray();
            string message = tokens[0] + " (" + level + ")";

            switch (operation)
            {
                case "(float)":
                    Assert.That(CastToFloat((string)scalars[0]), Is.EqualTo((float)want[0]), message);
                    break;
                case "llList2ListStrided":
                    LSLList got = api.llList2ListStrided(new LSLList(list), (int)scalars[0], (int)scalars[1], (int)scalars[2]);
                    Assert.That(got.Data, Is.EqualTo(want), message);
                    break;
                default:
                    Assert.Fail("the fixture has an operation this test does not know: " + operation);
                    break;
            }
        }

        private static object Decode(string token)
        {
            string value = token.Substring(2);
            switch (token[0])
            {
                case 's': return Uri.UnescapeDataString(value);
                case 'i': return int.Parse(value, CultureInfo.InvariantCulture);
                case 'f': return float.Parse(value, CultureInfo.InvariantCulture);
                default: throw new FormatException(token);
            }
        }

        // (float)s, as a script does it: compiled and run by the VM, so the cast instruction is what answers.
        private static float CastToFloat(string text)
        {
            string source = "string s = \"" + text + "\"; float r = (float)s; default { state_entry() { } }";
            var listener = new ErrorCollector();
            CompiledScript script = new MCompilerFrontend(listener).Compile(source);
            Assert.That(script, Is.Not.Null, source + " " + string.Join("; ", listener.Errors));

            Interpreter interpreter = new Interpreter(script, null);
            while (interpreter.ScriptState.RunState == RuntimeState.Status.Running)
                interpreter.Tick();
            return (float)interpreter.ScriptState.Globals[1];
        }

        private sealed class ErrorCollector : ILSLListener
        {
            public readonly List<string> Errors = new List<string>();
            public void Info(string message) { }
            public void Error(string message) { Errors.Add(message); }
            public bool HasErrors() { return Errors.Count > 0; }
            public void CompilationFinished() { }
        }
    }
}
