using System;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Halcyon.DevGrid.Tests
{
    /// <summary>Your own settings for the developer grid's regions (docs/developing.md, "Your own settings"): one optional file under run/, read by every region.</summary>
    [TestFixture]
    public class LocalSettingsTests
    {
        private static string Overlay()
        {
            for (DirectoryInfo directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "Halcyon.slnx")))
                    return File.ReadAllText(Path.Combine(directory.FullName, "deploy", "compose", "compose.dev.yaml"));
            }

            throw new InvalidOperationException("Halcyon.slnx not found above " + AppContext.BaseDirectory);
        }

        [Test]
        public void EveryRegionReadsTheRegionsSettingsFile()
        {
            MatchCollection regions = Regex.Matches(Overlay(), @"^  (region-[a-z0-9-]+):\n(.*)$", RegexOptions.Multiline);
            Assert.That(regions, Has.Count.GreaterThan(2));
            foreach (Match region in regions)
                Assert.That(region.Groups[2].Value.Trim(), Is.EqualTo("<<: *dev-region"), region.Groups[1].Value);
        }

        [Test]
        public void TheRegionsSettingsFileIsOptional()
        {
            Assert.That(Overlay(), Does.Match(@"x-dev-region: &dev-region\n  <<: \*dev-service\n  env_file:\n    - path: \S+/regions\.local\.env\n      required: false\n"));
        }
    }
}
