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
