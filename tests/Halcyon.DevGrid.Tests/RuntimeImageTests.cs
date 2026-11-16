using System;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Halcyon.DevGrid.Tests
{
    /// <summary>
    /// The developer grid runs your build output on the runtime image the Halcyon images are built on (decision 11 of ADR 0028):
    /// the two files that name it must name the same one, digest included, or the developer grid would test on a different base.
    /// </summary>
    [TestFixture]
    public class RuntimeImageTests
    {
        [Test]
        public void TheDeveloperOverlayRunsOnTheImagesRuntimeBase()
        {
            string root = RepositoryRoot();
            string dockerfile = File.ReadAllText(Path.Combine(root, "deploy", "docker", "Dockerfile"));
            string overlay = File.ReadAllText(Path.Combine(root, "deploy", "compose", "compose.dev.yaml"));

            Match fromDockerfile = Regex.Match(dockerfile, @"^ARG RUNTIME_IMAGE=(\S+)$", RegexOptions.Multiline);
            Match fromOverlay = Regex.Match(overlay, @"\$\{HALCYON_RUNTIME_IMAGE:-(\S+?)\}");

            Assert.That(fromDockerfile.Success, Is.True, "No ARG RUNTIME_IMAGE in deploy/docker/Dockerfile.");
            Assert.That(fromOverlay.Success, Is.True, "No ${HALCYON_RUNTIME_IMAGE:-...} in deploy/compose/compose.dev.yaml.");
            Assert.That(fromOverlay.Groups[1].Value, Is.EqualTo(fromDockerfile.Groups[1].Value),
                "compose.dev.yaml and the Dockerfile name different runtime images; update both together.");
            Assert.That(fromDockerfile.Groups[1].Value, Does.Contain("@sha256:"), "The runtime image is pinned by digest.");
        }

        private static string RepositoryRoot()
        {
            for (DirectoryInfo directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "Halcyon.slnx")))
                    return directory.FullName;
            }

            throw new InvalidOperationException("Halcyon.slnx not found above " + AppContext.BaseDirectory);
        }
    }
}
