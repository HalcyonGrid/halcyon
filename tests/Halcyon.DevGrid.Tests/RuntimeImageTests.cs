using System;
using System.IO;
using System.Linq;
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
        /// Three files name the .NET SDK: mise.toml (what a developer and CI install), global.json (what the dotnet host selects, and what
        /// Dependabot's NuGet updater installs: without it the updater cannot restore a net11.0 project) and the Dockerfile's SDK image
        /// (what the container build uses). They must name the same one; update them together (docs/containers.md).
        /// </summary>
        [Test]
        public void MiseGlobalJsonAndTheBuildImageNameTheSameSdk()
        {
            string root = RepositoryRoot();
            string mise = File.ReadAllText(Path.Combine(root, "mise.toml"));
            string globalJson = File.ReadAllText(Path.Combine(root, "global.json"));
            string dockerfile = File.ReadAllText(Path.Combine(root, "deploy", "docker", "Dockerfile"));

            Match fromMise = Regex.Match(mise, @"^dotnet = ""([^""]+)""", RegexOptions.Multiline);
            Match fromGlobalJson = Regex.Match(globalJson, @"""version""\s*:\s*""([^""]+)""");
            Match fromDockerfile = Regex.Match(dockerfile, @"^ARG SDK_IMAGE=mcr\.microsoft\.com/dotnet/sdk:([0-9.]+)-", RegexOptions.Multiline);

            Assert.That(fromMise.Success, Is.True, "No dotnet = \"...\" in mise.toml.");
            Assert.That(fromGlobalJson.Success, Is.True, "No sdk version in global.json.");
            Assert.That(fromDockerfile.Success, Is.True, "No ARG SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:<version>-... in deploy/docker/Dockerfile.");
            Assert.That(fromGlobalJson.Groups[1].Value, Is.EqualTo(fromMise.Groups[1].Value), "global.json and mise.toml name different SDKs; update both together.");
            Assert.That(fromDockerfile.Groups[1].Value, Is.EqualTo(fromMise.Groups[1].Value), "The Dockerfile's SDK image and mise.toml name different SDKs; update both together.");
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

        /// <summary>
        /// The instant-message bridge is experimental and shelved (brief 41), so it is not a release artifact (brief 65, R9): the
        /// default bake group (what the release workflow pushes) leaves it out, the target and its Dockerfile stage stay so it can be
        /// built by name, the "all" group (what test:containers builds, because the container tests run the bridge overlay) is the
        /// default plus the bridge, and the release archive does not publish it.
        /// </summary>
        [Test]
        public void TheImBridgeImageIsBuiltByNameAndIsNotInTheReleaseBuild()
        {
            string root = RepositoryRoot();
            string bake = File.ReadAllText(Path.Combine(root, "deploy", "docker", "docker-bake.hcl"));
            string dockerfile = File.ReadAllText(Path.Combine(root, "deploy", "docker", "Dockerfile"));
            string release = File.ReadAllText(Path.Combine(root, ".github", "workflows", "cd.yaml"));
            string mise = File.ReadAllText(Path.Combine(root, "mise.toml"));

            string[] defaultGroup = GroupTargets(bake, "default");
            string[] allGroup = GroupTargets(bake, "all");

            Assert.That(defaultGroup, Does.Not.Contain("halcyon-imbridge"), "the release build must not build or push the experimental bridge");
            Assert.That(defaultGroup, Does.Contain("halcyon-simulator").And.Contain("halcyon-offlinemessages").And.Contain("halcyon-tools"), "the group still holds the release images");
            Assert.That(Regex.IsMatch(bake, @"target ""halcyon-imbridge"" \{[^}]*target\s*=\s*""halcyon-imbridge"""), Is.True, "the bridge target stays, so it can be built by name");
            Assert.That(dockerfile, Does.Contain("FROM runtime AS halcyon-imbridge"), "the Dockerfile stage the target builds stays");
            Assert.That(allGroup, Is.EquivalentTo(defaultGroup.Concat(new[] { "halcyon-imbridge" })), "the all group is the release images and the bridge");

            Assert.That(release, Does.Not.Contain("Halcyon.ImBridge.csproj"), "the release archive does not carry the bridge");
            Assert.That(release, Does.Not.Contain("halcyon-imbridge"), "the release workflow does not name the bridge image");
            Assert.That(Regex.IsMatch(mise, @"\[tasks\.""test:containers""\][^\[]*images:build:all"), Is.True, "test:containers builds the bridge image the container tests use");
            Assert.That(mise, Does.Contain("bake -f deploy/docker/docker-bake.hcl halcyon-imbridge"), "a task builds the bridge by name");
        }

        /// <summary>
        /// The release carries the seed world (ADR 0047 point 6), so that the rolling-upgrade test can seed the previous grid with its own world: the Linux job builds it with the task that
        /// writes <c>artifacts/seed</c>, packs that folder as <c>halcyon-seed-&lt;version&gt;.tar.gz</c> (named like the other archives, so <c>SHA256SUMS</c> covers it) and attaches it to the draft release
        /// after the release exists.
        /// </summary>
        [Test]
        public void TheReleaseAttachesTheSeedArchives()
        {
            string root = RepositoryRoot();
            string release = File.ReadAllText(Path.Combine(root, ".github", "workflows", "cd.yaml"));
            string mise = File.ReadAllText(Path.Combine(root, "mise.toml"));

            int attach = release.IndexOf("- name: Attach to draft release", StringComparison.Ordinal);
            int seed = release.IndexOf("- name: Seed archives", StringComparison.Ordinal);
            Assert.That(seed, Is.GreaterThan(attach).And.GreaterThan(0), "the seed step comes after the step that makes sure the draft release exists");

            int checksums = release.IndexOf("\n  checksums:", StringComparison.Ordinal);
            string step = release.Substring(seed, checksums - seed);
            Assert.That(step, Does.Contain("if: runner.os == 'Linux'"), "built once, on the Linux runner");
            Assert.That(step, Does.Contain("mise run seed:build"));
            Assert.That(step, Does.Contain("tar czf \"halcyon-seed-${HALCYON_VERSION}.tar.gz\" -C artifacts seed"), "the folder the task writes, named like the other archives");
            Assert.That(step, Does.Contain("gh release upload \"$GITHUB_REF_NAME\" \"halcyon-seed-${HALCYON_VERSION}.tar.gz\""));
            Assert.That(mise, Does.Contain("--output artifacts/seed"), "seed:build still writes the folder the release step packs");
            Assert.That(release, Does.Contain("--pattern 'halcyon-*'"), "the checksums job downloads everything named halcyon-*, the seed archive included");
        }

        private static string[] GroupTargets(string bake, string group)
        {
            Match m = Regex.Match(bake, "group \"" + group + "\" \\{\\s*targets\\s*=\\s*\\[([^\\]]*)\\]");
            Assert.That(m.Success, Is.True, "no group \"" + group + "\" in docker-bake.hcl");
            return Regex.Matches(m.Groups[1].Value, "\"([^\"]+)\"").Select(x => x.Groups[1].Value).ToArray();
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
