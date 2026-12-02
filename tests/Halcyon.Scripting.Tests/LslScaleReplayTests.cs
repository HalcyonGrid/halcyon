using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Halcyon.Configuration;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// Replays Fixtures/lsl-scale.txt: the 43 cases of the Second Life harness's <c>scale</c> suite (llGetMaxScaleFactor,
    /// llGetMinScaleFactor, llScaleByFactor), as Second Life answered them on 2026-11-19 (every answer <c>Measured</c>), against
    /// <see cref="LSLSystemAPI"/> on the same linkset: three cubes, sizes 1, 2 and 0.5 m, the children at (3,0,0) and (0,4,1)
    /// from the root. The scene's non-physical prim maximum is set to Second Life's 64 m. A line with a fourth column is a known
    /// difference (the answer Halcyon gives today, and in the fifth column why): the case is pinned by a normal test that holds
    /// Halcyon's present answer, and an Explicit one expects Second Life's. The decision on each is the owner's.
    /// </summary>
    [TestFixture]
    public class LslScaleReplayTests
    {
        private Scene world;
        private MockScriptEngine engine;

        [SetUp]
        public void Setup()
        {
            var configSource = new ConfigSource();
            configSource.AddConfig("Phlox");
            world = SceneHelper.CreateScene(9204, 1000, 1000);
            world.m_maxNonphys = 64f;      // Second Life's prim maximum (the wiki), set explicitly
            engine = new MockScriptEngine(world, configSource);
        }

        [TearDown]
        public void Teardown()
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

        private static IEnumerable<string[]> Rows()
        {
            string path = Path.Combine(RepositoryRoot(), "tests/Halcyon.Scripting.Tests/Fixtures/lsl-scale.txt");
            foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
            {
                if (line.Length == 0 || line[0] == '#')
                    continue;
                yield return line.Split('\t');
            }
        }

        private static string Id(string caseLine) => caseLine.Split('|')[0];

        public static IEnumerable<TestCaseData> Cases()
        {
            foreach (string[] c in Rows().Where(r => r.Length < 4))
                yield return new TestCaseData(c[0], c[1]).SetName("Scale " + Id(c[0]));
        }

        public static IEnumerable<TestCaseData> KnownDifferences()
        {
            foreach (string[] c in Rows().Where(r => r.Length >= 4))
                yield return new TestCaseData(c[0], c[3]).SetName("Scale " + Id(c[0]) + " Halcyon today");
        }

        public static IEnumerable<TestCaseData> KnownDifferencesAsSecondLifeAnswers()
        {
            foreach (string[] c in Rows().Where(r => r.Length >= 4))
                yield return new TestCaseData(c[0], c[1], c[4]).SetName("Scale " + Id(c[0]) + " as Second Life");
        }

        [TestCaseSource(nameof(Cases))]
        [TestCaseSource(nameof(KnownDifferences))]
        public void AnswersAsTheFixtureSays(string caseLine, string expected)
        {
            Assert.That(Answer(caseLine), Is.EqualTo(Tokens(expected)).Using<string>(SameToken), Id(caseLine));
        }

        // Second Life's own answer to the cases above that Halcyon answers differently today. Explicit: it fails until the owner's
        // decision changes Halcyon, so it is run on purpose to list the differences.
        [Explicit("known differences from Second Life, pending the owner's decision; run to list them")]
        [TestCaseSource(nameof(KnownDifferencesAsSecondLifeAnswers))]
        public void AnswersAsSecondLifeDoes(string caseLine, string expected, string why)
        {
            Assert.That(Answer(caseLine), Is.EqualTo(Tokens(expected)).Using<string>(SameToken), Id(caseLine) + ": " + why);
        }

        private static string[] Tokens(string answer) => answer.Length == 0 ? new string[0] : answer.Split('|');

        // i:<n> exactly; f:<x> and v:<x,y,z> to the digits Second Life prints (6 and 5 decimals)
        private static bool SameToken(string a, string b)
        {
            if (a[0] != b[0])
                return false;
            if (a[0] == 'i')
                return a == b;
            float[] x = a.Substring(2).Split(',').Select(s => float.Parse(s, CultureInfo.InvariantCulture)).ToArray();
            float[] y = b.Substring(2).Split(',').Select(s => float.Parse(s, CultureInfo.InvariantCulture)).ToArray();
            return x.Length == y.Length && x.Zip(y, (p, q) => Math.Abs(p - q) <= 2e-5f * (1f + Math.Abs(q))).All(ok => ok);
        }

        private SceneObjectPart Part(string name, uint localId, Vector3 size, Vector3 offset)
        {
            SceneObjectPart part = SceneUtil.RandomSOP(name, localId);
            part.Scale = size;
            part.OffsetPosition = offset;
            return part;
        }

        private static string V(Vector3 v)
        {
            return string.Format(CultureInfo.InvariantCulture, "v:{0:F5},{1:F5},{2:F5}", v.X, v.Y, v.Z);
        }

        // What Halcyon answers to a case, as the harness's tokens.
        private IList<string> Answer(string caseLine)
        {
            string[] tokens = caseLine.Split('|');
            string operation = tokens[1];
            float factor = tokens.Length > 2 ? float.Parse(tokens[2].Substring(2), CultureInfo.InvariantCulture) : 0f;

            var root = Part("root", 1, new Vector3(1, 1, 1), Vector3.Zero);
            var a = Part("a", 2, new Vector3(2, 2, 2), new Vector3(3, 0, 0));
            var b = Part("b", 3, new Vector3(0.5f, 0.5f, 0.5f), new Vector3(0, 4, 1));
            var group = new SceneObjectGroup(root);
            group.AddPart(a);
            group.AddPart(b);
            var api = new LSLSystemAPI(engine, root, 0, UUID.Zero);

            switch (operation)
            {
                case "llGetMaxScaleFactor":
                    return new[] { "f:" + api.llGetMaxScaleFactor().ToString("F6", CultureInfo.InvariantCulture) };
                case "llGetMinScaleFactor":
                    return new[] { "f:" + api.llGetMinScaleFactor().ToString("F6", CultureInfo.InvariantCulture) };
                case "llScaleByFactor":
                    return new[] { "i:" + api.llScaleByFactor(factor) };
                case "llScaleByFactor+scales":
                    int ok = api.llScaleByFactor(factor);
                    return new[] { "i:" + ok, V(root.Scale), V(a.Scale), V(a.OffsetPosition), V(b.Scale), V(b.OffsetPosition) };
                default:
                    Assert.Fail("the fixture has an operation this test does not know: " + operation);
                    return null;
            }
        }
    }
}
