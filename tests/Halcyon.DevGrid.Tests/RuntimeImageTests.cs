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

        /// <summary>
        /// The images are built for linux/amd64 and linux/arm64 (owner decision, 2026-11-18): the release build asks the bake file for
        /// both platforms, the bake file takes them from PLATFORMS (a local build has none: docker cannot --load a manifest list), and
        /// the Dockerfile publishes for the image's own platform on the build machine, so no emulation is needed to build either.
        /// </summary>
        [Test]
        public void TheImagesBuildForAmd64AndArm64()
        {
            string root = RepositoryRoot();
            string dockerfile = File.ReadAllText(Path.Combine(root, "deploy", "docker", "Dockerfile"));
            string bake = File.ReadAllText(Path.Combine(root, "deploy", "docker", "docker-bake.hcl"));
            string release = File.ReadAllText(Path.Combine(root, ".github", "workflows", "cd.yaml"));

            Assert.That(release, Does.Contain("PLATFORMS=\"linux/amd64,linux/arm64\""), "the release workflow builds both platforms");
            Assert.That(bake, Does.Contain("variable \"PLATFORMS\"").And.Contain("split(\",\", PLATFORMS)"), "the bake file takes the platforms from PLATFORMS");
            Assert.That(Regex.IsMatch(bake, @"variable ""PLATFORMS""\s*\{\s*default = """"\s*\}"), Is.True, "a local build has no platform list, so it can be loaded");

            Assert.That(dockerfile, Does.Contain("FROM --platform=$BUILDPLATFORM ${SDK_IMAGE} AS build"), "the build stage runs natively");
            Assert.That(dockerfile, Does.Contain("amd64) rid=linux-x64").And.Contain("arm64) rid=linux-arm64"));
            Assert.That(dockerfile, Does.Contain("-r \"${rid}\""), "every project is published for the platform's runtime identifier");
            Assert.That(dockerfile, Does.Not.Contain("-r linux-x64"), "no project is published for a fixed runtime identifier");
            Assert.That(Regex.Matches(dockerfile, @"^RUN ", RegexOptions.Multiline).Count, Is.EqualTo(2),
                "only the build stage runs anything (a RUN in a runtime stage would need emulation to build for the other platform)");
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
