using System.IO;
using System.Linq;
using Halcyon.GridInit;
using NUnit.Framework;

namespace Halcyon.GridInit.Tests
{
    /// <summary>
    /// A Compose project made with <c>--im-bridge</c> names <c>ghcr.io/halcyongrid/halcyon-imbridge:&lt;tag&gt;</c>, an image no release publishes (handoff brief 65 R9: the bridge is experimental and built from source).
    /// grid init says so, with the command that builds it, and goes on: a warning, never a refusal.
    /// </summary>
    [TestFixture]
    public class ImBridgeImageWarningTests
    {
        private string m_dir;

        [SetUp]
        public void SetUp()
        {
            m_dir = Path.Combine(Path.GetTempPath(), "halcyon-gridinit-bridge-" + Path.GetRandomFileName());
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(m_dir))
                Directory.Delete(m_dir, true);
        }

        private static GridAnswers Make(params (string Name, string Value)[] changes) => GridPlanTests.WithEverything(changes);

        [Test]
        public void TheBridgeOnTheDefaultRegistryWarnsThatItsImageIsNotPublishedAndSaysHowToBuildAndTagIt()
        {
            string warning = GridInitRunner.ImBridgeImageWarning(Make(("emit", "compose"), ("image-tag", "10.0.0")));

            Assert.That(warning, Is.Not.Null);
            Assert.That(warning, Does.Contain("ghcr.io/halcyongrid/halcyon-imbridge:10.0.0").And.Contain("not published"));
            Assert.That(warning, Does.Contain("docker buildx bake -f deploy/docker/docker-bake.hcl halcyon-imbridge"), "the command of docs/in-world-messaging.md");
            Assert.That(warning, Does.Contain("REGISTRY=ghcr.io/halcyongrid").And.Contain("VERSION=10.0.0"), "tagged as the project names it");
            Assert.That(warning, Does.Contain("--image-registry"));
        }

        [Test]
        public void AnotherRegistryOrNoBridgeOrNoComposeNeedsNoWarning()
        {
            Assert.That(GridInitRunner.ImBridgeImageWarning(Make(("emit", "compose"), ("image-registry", "registry.example.org/mine"))), Is.Null, "the operator names where their own image is");
            Assert.That(GridInitRunner.ImBridgeImageWarning(Make(("emit", "compose"), ("im-bridge", null))), Is.Null, "no bridge");
            Assert.That(GridInitRunner.ImBridgeImageWarning(Make(("emit", "systemd"), ("shared-store", "none"), ("metrics", "none"))), Is.Null, "systemd runs a published program, not an image");
        }

        [Test]
        [Platform(Exclude = "Win", Reason = LinuxOnly.GridInit)]
        public void ARunPrintsTheWarningAndStillSucceeds()
        {
            StringWriter output = new StringWriter();
            GridAnswers a = Make(("emit", "compose"), ("image-tag", "10.0.0"), ("output", m_dir + "/grid"), ("dry-run", "true"));

            GridInitResult result = GridInitRunner.Run(a, new GridInitEnvironment { Out = output, Error = new StringWriter(), DefaultOutfitGiven = true });

            Assert.That(result.ExitCode, Is.EqualTo(0), "a warning, not a refusal: " + output + result.Report);
            Assert.That(result.Report.Warnings.Any(w => w.Contains("halcyon-imbridge:10.0.0") && w.Contains("not published")), Is.True);
            Assert.That(output.ToString(), Does.Contain("Warnings").And.Contain("docker buildx bake -f deploy/docker/docker-bake.hcl halcyon-imbridge"));
        }
    }
}
