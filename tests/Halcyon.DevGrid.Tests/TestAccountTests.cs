using System;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Halcyon.DevGrid.Tests
{
    /// <summary>
    /// The Test User of the Compose test grid and the developer grid has the password <c>password</c> (owner decision, 2026-11-18). It is a
    /// test account: the grids that make it are never reachable from outside, and a grid made by <c>grid init</c> has no such account.
    /// </summary>
    [TestFixture]
    public class TestAccountTests
    {
        [Test]
        public void TheComposeGridDefaultsTheTestUsersPasswordToPassword()
        {
            string compose = File.ReadAllText(Path.Combine(RepositoryRoot(), "deploy", "compose", "compose.yaml"));

            Assert.That(compose, Does.Contain("HALCYON_TEST_PASSWORD: ${HALCYON_TEST_PASSWORD:-password}"));
            Assert.That(Regex.Matches(compose, @"HALCYON_TEST_PASSWORD:-").Count, Is.EqualTo(1), "one place sets the default");
        }

        [Test]
        public void TheMiseTasksAnnounceTheSamePassword()
        {
            string mise = File.ReadAllText(Path.Combine(RepositoryRoot(), "mise.toml"));

            Assert.That(Regex.Matches(mise, @"\$\{HALCYON_TEST_PASSWORD:-password\}").Count, Is.EqualTo(3), "grid:up and grid:dev print it, and grid:dev:admin-login logs in with it");
            Assert.That(mise, Does.Not.Contain("halcyon-test-pass"));
        }

        [Test]
        public void NoDocumentNamesTheOldDefault()
        {
            string root = RepositoryRoot();
            foreach (string path in new[] { "deploy/compose/README.md", "docs/developing.md", "docs/viewer-validation.md", "docs/containers.md" })
                Assert.That(File.ReadAllText(Path.Combine(root, path)), Does.Not.Contain("halcyon-test-pass"), path);
        }

        [Test]
        public void TheDocumentsSayTheTestAccountIsNeverForAGridReachableFromOutside()
        {
            string root = RepositoryRoot();
            foreach (string path in new[] { "deploy/compose/README.md", "docs/developing.md", "docs/containers.md" })
                Assert.That(Regex.Replace(File.ReadAllText(Path.Combine(root, path)), @"\s+", " "),
                    Does.Contain("never be used on a grid that is reachable from outside"), path);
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
