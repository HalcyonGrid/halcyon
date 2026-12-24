using System;
using NUnit.Framework;

namespace Halcyon.LslDefinitions.Tests
{
    /// <summary>The record of where the committed definitions come from.</summary>
    [TestFixture]
    public class UpstreamSourceTests
    {
        [Test]
        public void TheRepositoryTheFileTheCommitTheDateAndTheLicenceAreRead()
        {
            UpstreamSource source = UpstreamSource.Parse(SampleDefinitions.Source);

            Assert.That(source.Repository, Is.EqualTo("https://github.com/example/lsl-definitions"));
            Assert.That(source.File, Is.EqualTo("lsl_definitions.yaml"));
            Assert.That(source.Commit, Is.EqualTo("abc123"));
            Assert.That(source.Date, Is.EqualTo("2026-01-02"));
            Assert.That(source.Licence, Is.EqualTo("MIT, Copyright (c) 2025 Example"));
        }

        [TestCase("repository")]
        [TestCase("file")]
        [TestCase("commit")]
        [TestCase("date")]
        [TestCase("licence")]
        public void AMissingKeyIsRefused(string key)
        {
            string text = string.Join("\n", Array.FindAll(SampleDefinitions.Source.Split('\n'), l => !l.StartsWith(key + ":")));

            Assert.Throws<FormatException>(() => UpstreamSource.Parse(text));
        }

        [Test]
        public void ALineWithoutAColonIsRefused()
        {
            Assert.Throws<FormatException>(() => UpstreamSource.Parse(SampleDefinitions.Source + "nonsense\n"));
        }
    }
}
