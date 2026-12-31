using System.Linq;
using NUnit.Framework;

namespace Halcyon.LslDefinitions.Tests
{
    /// <summary>The name inventory: the header names the upstream repository, the commit, its date and the licence; the lines are the five columns the guard reads, public names only, in a fixed order.</summary>
    [TestFixture]
    public class NameFixtureWriterTests
    {
        private static string[] Lines()
        {
            string text = NameFixtureWriter.Render(DefinitionReader.Parse(SampleDefinitions.Yaml), UpstreamSource.Parse(SampleDefinitions.Source));
            return text.Split('\n');
        }

        private static string[] Data()
        {
            return Lines().Where(l => l.Length > 0 && l[0] != '#').ToArray();
        }

        [Test]
        public void TheHeaderNamesTheRepositoryTheCommitItsDateAndTheLicence()
        {
            string header = string.Join("\n", Lines().Where(l => l.StartsWith("#")));

            Assert.That(header, Does.Contain("https://github.com/example/lsl-definitions"));
            Assert.That(header, Does.Contain("abc123"));
            Assert.That(header, Does.Contain("2026-01-02"));
            Assert.That(header, Does.Contain("MIT, Copyright (c) 2025 Example"));
        }

        [Test]
        public void TheHeaderNamesNoLocalPath()
        {
            Assert.That(string.Join("\n", Lines()), Does.Not.Contain("../").And.Not.Contain("/home/"));
        }

        [Test]
        public void TheHeaderNamesTheGuardsThreeStatesAndNoOther()
        {
            string header = string.Join("\n", Lines().Where(l => l.StartsWith("#")));
            Assert.That(header, Does.Contain("implemented, delayed or excluded (deprecated)").And.Not.Contain("planned"));
        }

        [Test]
        public void FunctionsThenConstantsThenEventsEachByNameIgnoringCaseWithoutPrivateNames()
        {
            Assert.That(Data().Select(l => l.Split('\t')[0] + " " + l.Split('\t')[1]), Is.EqualTo(new[]
            {
                "F llFirst", "F llOld", "F llSecond",
                "C ALPHA", "C ANGLE", "C ESCAPED", "C NOTOLD", "C NULLISH", "C OLD", "C OLDER", "C ZED",
                "E state_entry", "E touch_start",
            }));
        }

        [Test]
        public void TheFunctionOrderIgnoresCaseSoALowerCaseLetterSortsAmongItsNeighbours()
        {
            LslDefinitionSet set = new LslDefinitionSet();
            foreach (string name in new[] { "llTop", "llsRGB2Linear", "llSqrt", "llStop" })
                set.Functions.Add(new LslFunction { Name = name, Return = "void" });

            string[] names = NameFixtureWriter.Render(set, UpstreamSource.Parse(SampleDefinitions.Source)).Split('\n').Where(l => l.StartsWith("F\t")).Select(l => l.Split('\t')[1]).ToArray();

            Assert.That(names, Is.EqualTo(new[] { "llSqrt", "llsRGB2Linear", "llStop", "llTop" }));
        }

        [Test]
        public void EveryLineHasFiveColumnsAndTheOneSource()
        {
            foreach (string line in Data())
            {
                string[] f = line.Split('\t');
                Assert.That(f.Length, Is.EqualTo(5), line);
                Assert.That(f[3], Is.EqualTo("defs"), line);
            }
        }

        [Test]
        public void ASignatureIsReturnNameAndTypedArgumentsOrNameAndTypedArgumentsForAnEvent()
        {
            string[] data = Data();

            Assert.That(data, Does.Contain("F\tllSecond\t-\tdefs\tkey llSecond(integer a, rotation b)"));
            Assert.That(data, Does.Contain("F\tllFirst\t-\tdefs\tvoid llFirst()"));
            Assert.That(data, Does.Contain("E\ttouch_start\t-\tdefs\ttouch_start(integer num_detected)"));
            Assert.That(data, Does.Contain("E\tstate_entry\t-\tdefs\tstate_entry()"));
        }

        [Test]
        public void ANumericConstantKeepsTheFilesValueTextAndAStringConstantHasNoValue()
        {
            string[] data = Data();

            Assert.That(data, Does.Contain("C\tZED\t-\tdefs\tinteger = 0x2"));
            Assert.That(data, Does.Contain("C\tALPHA\t-\tdefs\tfloat = 0.5"));
            Assert.That(data, Does.Contain("C\tANGLE\t-\tdefs\tvector = <1.0, 2.0, 3.0>"));
            Assert.That(data, Does.Contain("C\tNULLISH\t-\tdefs\tstring"));
            Assert.That(data, Does.Contain("C\tESCAPED\t-\tdefs\tstring"));
        }

        [Test]
        public void TheDeprecatedColumnIsDOrDash()
        {
            string[] data = Data();

            Assert.That(data, Does.Contain("F\tllOld\tD\tdefs\tfloat llOld()"));
            Assert.That(data, Does.Contain("C\tOLD\tD\tdefs\tinteger = -1"));
            Assert.That(data, Does.Contain("C\tNOTOLD\t-\tdefs\tinteger = 4"));
        }

        [Test]
        public void TheTextIsLfAndEndsWithANewline()
        {
            string text = NameFixtureWriter.Render(DefinitionReader.Parse(SampleDefinitions.Yaml), UpstreamSource.Parse(SampleDefinitions.Source));

            Assert.That(text, Does.Not.Contain("\r"));
            Assert.That(text, Does.EndWith("\n"));
        }
    }
}
