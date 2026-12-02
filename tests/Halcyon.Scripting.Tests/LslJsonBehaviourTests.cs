using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Halcyon.Configuration;
using Halcyon.Phlox.Types;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Region.Framework.Scenes;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// Replays Fixtures/lsl-json.txt and Fixtures/lsl-json-differences.txt against llJson2List,
    /// llJsonGetValue, llJsonValueType, llJsonSetValue and llList2Json. Together the two files are the
    /// recording of the old LitJson-based implementation over one corpus: the first holds the inputs on
    /// which the current implementation answers the same, the second those on which it deliberately
    /// answers differently, each with the old answer beside the new one (ADR scripting/0001 and its
    /// amendment of 2026-11-23). What Second Life answers is in LslJsonSecondLifeTests.
    /// Read the header of a file for the format.
    /// </summary>
    [TestFixture]
    public class LslJsonBehaviourTests
    {
        private LSLSystemAPI api;
        private Scene world;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            var configSource = new ConfigSource();
            configSource.AddConfig("Phlox");
            world = SceneHelper.CreateScene(9002, 1000, 1000);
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

        private static IEnumerable<TestCaseData> Cases(string fixture)
        {
            string root = RepositoryRoot();
            int number = 0;
            foreach (string line in File.ReadAllLines(Path.Combine(root, "tests/Halcyon.Scripting.Tests/Fixtures", fixture), Encoding.UTF8))
            {
                number++;
                if (line.Length == 0 || line[0] == '#')
                    continue;
                string name = line.Length > 110 ? line.Substring(0, 110) + "..." : line;
                yield return new TestCaseData(line).SetName(fixture + ":" + number + " " + name);
            }
        }

        public static IEnumerable<TestCaseData> RecordedBehaviour() => Cases("lsl-json.txt");

        public static IEnumerable<TestCaseData> DocumentedDifferences() => Cases("lsl-json-differences.txt");

        [TestCaseSource(nameof(RecordedBehaviour))]
        public void AnswersAsLitJsonDid(string line)
        {
            Replay(line);
        }

        // Where System.Text.Json (ADR scripting/0001) deliberately answers differently from LitJson; the old answer is in the file.
        [TestCaseSource(nameof(DocumentedDifferences))]
        public void AnswersDifferentlyFromLitJsonOnPurpose(string line)
        {
            Replay(line);
        }

        // LitJson recursed without limit; the reader here stops at 1000 levels, which is far more than a script writes
        // and a hostile document cannot push the stack past.
        [Test]
        public void NestingIsBoundedNotFatal()
        {
            string ok = new string('[', 900) + new string(']', 900);
            Assert.That(api.llJsonGetValue(ok, new LSLList()), Is.EqualTo(ok));

            foreach (int depth in new[] { 1001, 5000 })
            {
                string deep = new string('[', depth) + new string(']', depth);
                Assert.That(api.llJsonGetValue(deep, new LSLList()), Is.EqualTo(Halcyon.Scripting.Shared.ScriptBase.ScriptBaseClass.JSON_INVALID));
                Assert.That(api.llJsonSetValue(deep, new LSLList(new object[] { 0 }), "x"), Is.EqualTo(Halcyon.Scripting.Shared.ScriptBase.ScriptBaseClass.JSON_INVALID));
                // not JSON as far as llJson2List can tell, so it comes back as the text itself
                Assert.That(api.llJson2List(deep).Data, Is.EqualTo(new object[] { deep }));
            }
        }

        private void Replay(string line)
        {
            int arrow = LslJsonNotation.FindArrow(line);
            string call = line.Substring(0, arrow);
            string expected = line.Substring(arrow + 4);
            int note = expected.IndexOf("  # LitJson: ", StringComparison.Ordinal);
            if (note >= 0)
                expected = expected.Substring(0, note); // what LitJson returned, kept for the reader
            Assert.That(LslJsonNotation.Run(api, call), Is.EqualTo(expected), line);
        }
    }
}
