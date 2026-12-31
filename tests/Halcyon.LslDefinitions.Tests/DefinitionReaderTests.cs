using System;
using System.Linq;
using NUnit.Framework;

namespace Halcyon.LslDefinitions.Tests
{
    /// <summary>What the reader takes from the definitions file: the three sections, in the file's order, with the marks and the arguments; everything else is ignored.</summary>
    [TestFixture]
    public class DefinitionReaderTests
    {
        private static LslDefinitionSet Sample()
        {
            return DefinitionReader.Parse(SampleDefinitions.Yaml);
        }

        [Test]
        public void FunctionsConstantsAndEventsAreReadInTheFilesOrder()
        {
            LslDefinitionSet set = Sample();

            Assert.That(set.Functions.Select(f => f.Name), Is.EqualTo(new[] { "llSecond", "llFirst", "llOld", "llSecret" }));
            Assert.That(set.Constants.Select(c => c.Name), Is.EqualTo(new[] { "ZED", "ALPHA", "NULLISH", "ESCAPED", "HIDDEN", "OLD", "OLDER", "NOTOLD", "ANGLE" }));
            Assert.That(set.Events.Select(e => e.Name), Is.EqualTo(new[] { "state_entry", "touch_start" }));
        }

        [Test]
        public void AFunctionHasItsReturnTypeAndItsArgumentsInOrderWithTheLslTypeNotTheSluaOne()
        {
            LslFunction second = Sample().Functions.Single(f => f.Name == "llSecond");

            Assert.That(second.Return, Is.EqualTo("key"));
            Assert.That(second.Arguments.Select(a => a.Name + ":" + a.Type), Is.EqualTo(new[] { "a:integer", "b:rotation" }));
        }

        [Test]
        public void ADeprecatedMarkIsTrueOrAMappingAndFalseOrAbsentIsNot()
        {
            LslDefinitionSet set = Sample();

            Assert.That(set.Constants.Where(c => c.Deprecated).Select(c => c.Name), Is.EqualTo(new[] { "OLD", "OLDER" }), "a mapping naming the replacement, and true");
            Assert.That(set.Functions.Where(f => f.Deprecated).Select(f => f.Name), Is.EqualTo(new[] { "llOld" }), "slua-deprecated is not deprecated");
        }

        [Test]
        public void APrivateMarkIsRead()
        {
            LslDefinitionSet set = Sample();

            Assert.That(set.Functions.Where(f => f.Private).Select(f => f.Name), Is.EqualTo(new[] { "llSecret" }));
            Assert.That(set.Constants.Where(c => c.Private).Select(c => c.Name), Is.EqualTo(new[] { "HIDDEN" }));
        }

        [Test]
        public void AConstantKeepsItsTypeAndTheValueTextTheFileGives()
        {
            LslDefinitionSet set = Sample();

            Assert.That(set.Constants.Single(c => c.Name == "ZED").Value, Is.EqualTo("0x2"));
            Assert.That(set.Constants.Single(c => c.Name == "ALPHA").Value, Is.EqualTo("0.5"));
            Assert.That(set.Constants.Single(c => c.Name == "ESCAPED").Value, Is.EqualTo("\\u{FDD2}"), "an escape in a single-quoted string is not interpreted");
            Assert.That(set.Constants.Single(c => c.Name == "ANGLE").Value, Is.EqualTo("<1.0, 2.0, 3.0>"));
        }

        [Test]
        public void AnEventHasItsArguments()
        {
            LslDefinitionSet set = Sample();

            Assert.That(set.Events.Single(e => e.Name == "state_entry").Arguments, Is.Empty);
            Assert.That(set.Events.Single(e => e.Name == "touch_start").Arguments.Select(a => a.Type + " " + a.Name), Is.EqualTo(new[] { "integer num_detected" }));
        }

        [Test]
        public void TooltipsAreReadForFunctionsConstantsEventsAndTheirArguments()
        {
            LslDefinitionSet set = Sample();

            Assert.That(set.Functions.Single(f => f.Name == "llSecond").Tooltip, Is.EqualTo("Second."));
            Assert.That(set.Functions.Single(f => f.Name == "llSecond").Arguments.Select(a => a.Tooltip), Is.EqualTo(new[] { "A.", "B." }));
            Assert.That(set.Constants.Single(c => c.Name == "ZED").Tooltip, Is.EqualTo("Last by name."));
            Assert.That(set.Constants.Single(c => c.Name == "NULLISH").Tooltip, Is.Null, "no tooltip in the file");
            Assert.That(set.Events.Single(e => e.Name == "touch_start").Tooltip, Is.EqualTo("Touched."));
            Assert.That(set.Events.Single(e => e.Name == "touch_start").Arguments.Single().Tooltip, Is.EqualTo("How many."));
        }

        [Test]
        public void ATooltipIsTheTextYamlGivesWithTheEndsTrimmedAndAnEmptyOneIsNone()
        {
            LslDefinitionSet set = DefinitionReader.Parse("functions:\n  llA:\n    return: void\n    tooltip: First line\n      second line.\n  llB:\n    return: void\n    tooltip: ''\n  llC:\n    return: void\n    tooltip: |\n      One.\n      Two.\nconstants: {}\nevents: {}\n");

            Assert.That(set.Functions.Single(f => f.Name == "llA").Tooltip, Is.EqualTo("First line second line."), "a plain scalar is folded by YAML");
            Assert.That(set.Functions.Single(f => f.Name == "llB").Tooltip, Is.Null);
            Assert.That(set.Functions.Single(f => f.Name == "llC").Tooltip, Is.EqualTo("One.\nTwo."), "a literal block keeps its line breaks; only the trailing one is trimmed");
        }

        [Test]
        public void AnArgumentWhoseNameIsNotTextIsRefused()
        {
            Assert.Throws<FormatException>(() => DefinitionReader.Parse("functions:\n  llA:\n    return: void\n    arguments:\n    - [x]:\n        type: integer\nconstants: {}\nevents: {}\n"));
        }

        [Test]
        public void APrivateEventIsReadAndLeftOutOfBothOutputs()
        {
            string yaml = "functions: {}\nconstants: {}\nevents:\n  secret_event:\n    private: true\n    tooltip: Hidden.\n  touch:\n    tooltip: Touched.\n";
            LslDefinitionSet set = DefinitionReader.Parse(yaml);
            UpstreamSource source = UpstreamSource.Parse(SampleDefinitions.Source);

            Assert.That(set.Events.Single(e => e.Name == "secret_event").Private, Is.True);
            Assert.That(NameFixtureWriter.Render(set, source), Does.Not.Contain("secret_event").And.Contain("touch"));
            Assert.That(SecondLifeTextWriter.Render(set, source), Does.Not.Contain("secret_event").And.Contain("touch"));
        }

        [TestCase("constants:\n  A:\n    type: integer\nevents: {}\n", "functions")]
        [TestCase("functions: {}\nevents: {}\n", "constants")]
        [TestCase("functions: {}\nconstants: {}\n", "events")]
        public void AFileWithoutASectionIsRefused(string yaml, string missing)
        {
            FormatException e = Assert.Throws<FormatException>(() => DefinitionReader.Parse(yaml));

            Assert.That(e.Message, Does.Contain(missing));
        }

        [Test]
        public void AFunctionWithoutAReturnTypeIsRefused()
        {
            Assert.Throws<FormatException>(() => DefinitionReader.Parse("functions:\n  llA:\n    arguments: []\nconstants: {}\nevents: {}\n"));
        }

        [Test]
        public void ARootThatIsNotAMappingIsRefused()
        {
            Assert.Throws<FormatException>(() => DefinitionReader.Parse("- a\n- b\n"));
        }
    }
}
