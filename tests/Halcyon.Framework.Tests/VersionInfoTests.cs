using System;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The version scheme (handoff brief 65 R1): the product version is major.minor.patch with no revision, the major of the product is the
    /// interface version, and a build that is not a release says so in its informational version. The scripts' <c>sim_version</c>, the user agent
    /// of <c>llHTTPRequest</c>, the status replies and the metrics all read <see cref="VersionInfo.Version"/>, so the format is pinned here once.
    /// </summary>
    [TestFixture]
    public class VersionInfoTests
    {
        private static readonly Regex ThreeFields = new Regex(@"^\d+\.\d+\.\d+$");

        [Test]
        public void TheVersionIsMajorMinorPatchAndNothingElse()
        {
            Assert.That(VersionInfo.Version, Does.Match(ThreeFields), "a script's llGetEnv(\"sim_version\") used to carry a fourth field, the days since 2000-01-01");
        }

        [Test]
        public void TheVersionIsTheOneOfTheAssembly()
        {
            Version assembly = typeof(VersionInfo).Assembly.GetName().Version;

            Assert.That(VersionInfo.Version, Is.EqualTo(assembly.Major + "." + assembly.Minor + "." + assembly.Build));
            Assert.That(assembly.Revision, Is.EqualTo(0), "AssemblyVersion is $(VersionPrefix).0: nothing carries a date revision");
        }

        [Test]
        public void TheShortAndTheFullVersionNameTheProductAndTheVersionOnly()
        {
            Assert.That(VersionInfo.ShortVersion, Is.EqualTo("Halcyon " + VersionInfo.Version));
            Assert.That(VersionInfo.FullVersion, Is.EqualTo("Halcyon " + VersionInfo.Version), "the trailing R<revision> is gone");
        }

        [Test]
        public void ThereIsNoRevision()
        {
            Assert.That(typeof(VersionInfo).GetProperty("Revision", BindingFlags.Public | BindingFlags.Static), Is.Null);
        }

        /// <summary>
        /// The interface version is the product's major (10 for Halcyon 10.x): it changes with the major and with nothing else, so a region of
        /// another major is refused with the grid server's "interface version" message and never reaches a key check.
        /// </summary>
        [Test]
        public void TheInterfaceVersionIsTheMajorOfTheProduct()
        {
            Assert.That(VersionInfo.MajorInterfaceVersion, Is.EqualTo(10), "changes only with the product's major version");
            Assert.That(VersionInfo.MajorInterfaceVersion, Is.EqualTo(typeof(VersionInfo).Assembly.GetName().Version.Major));
        }

        /// <summary>A build that is not a release carries a prerelease (and, with a git checkout, the commit); the release workflow's build carries none.</summary>
        [Test]
        public void TheBuildVersionStartsWithTheVersionAndOnlyTheSuffixAndTheCommitFollow()
        {
            Assert.That(VersionInfo.BuildVersion, Does.StartWith(VersionInfo.Version));
            Assert.That(VersionInfo.BuildVersion, Does.Match(@"^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?(\+[0-9A-Za-z.-]+)?$"));
        }
    }
}
