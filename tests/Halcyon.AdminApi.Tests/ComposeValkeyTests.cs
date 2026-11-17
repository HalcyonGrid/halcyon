using System;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// The Compose grid's Valkey (review of brief 10 stage 4, F6): the admin API's tokens live there, so anyone who can write to it
    /// can make an administrator token. It asks for a throwaway password set through the environment like the other test-grid
    /// secrets, is not published, and the files say it is for a test grid only. The files are read; no Docker is needed.
    /// </summary>
    [TestFixture]
    public class ComposeValkeyTests
    {
        private static string Read(params string[] path)
        {
            DirectoryInfo directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Halcyon.slnx")))
                directory = directory.Parent;
            Assert.That(directory, Is.Not.Null);
            string file = Path.Combine(directory.FullName, Path.Combine(path));
            Assert.That(File.Exists(file), Is.True, "Missing: " + file);
            return File.ReadAllText(file);
        }

        /// <summary>The text of one service: from its two-space key to the next key at that indentation.</summary>
        private static string Service(string compose, string name)
        {
            Match start = Regex.Match(compose, "^  " + Regex.Escape(name) + ":\\s*$", RegexOptions.Multiline);
            Assert.That(start.Success, Is.True, "No service '" + name + "'.");
            Match next = Regex.Match(compose.Substring(start.Index + start.Length), "^  \\S[^\\n]*:\\s*$", RegexOptions.Multiline);
            return next.Success ? compose.Substring(start.Index, start.Length + next.Index) : compose.Substring(start.Index);
        }

        private const string Variable = "${HALCYON_VALKEY_PASSWORD:-halcyon-test-valkey}";

        [Test]
        public void ValkeyAsksForAThrowawayPasswordFromTheEnvironmentAndKeepsItsOtherSettings()
        {
            string compose = Read("deploy", "compose", "compose.yaml");
            string valkey = Service(compose, "valkey");

            Assert.That(valkey, Does.Contain("\"--requirepass\", \"" + Variable + "\""), "a password, set through the environment");
            Assert.That(valkey, Does.Contain("\"--protected-mode\", \"yes\""));
            Assert.That(valkey, Does.Contain("\"--maxmemory-policy\", \"noeviction\""));
            Assert.That(valkey, Does.Contain("\"--appendonly\", \"yes\""));
            Assert.That(valkey, Does.Contain("REDISCLI_AUTH: " + Variable), "the healthcheck authenticates without a password on its command line");
            Assert.That(compose, Does.Contain("FOR A TEST GRID ONLY: the password is the throwaway").And.Contain("A real deployment sets its own password"),
                "the file says it, in the comment above the service");
        }

        [Test]
        public void ValkeyIsNotPublishedByTheTestGridAndTheDeveloperGridPublishesItOnLoopbackOnly()
        {
            Assert.That(Service(Read("deploy", "compose", "compose.yaml"), "valkey"), Does.Not.Contain("ports:"), "reachable only on the Compose network");

            string overlay = Service(Read("deploy", "compose", "compose.dev.yaml"), "valkey");
            Assert.That(overlay, Does.Contain("\"127.0.0.1:${HALCYON_DEV_VALKEY_PORT:-6379}:6379\""));
            Assert.That(overlay, Does.Not.Contain("0.0.0.0"));
        }

        [Test]
        public void TheAdminApiCarriesThePasswordInItsConnectionInTheGridAndInTheDeveloperOverlay()
        {
            string compose = Read("deploy", "compose", "compose.yaml");
            string overlay = Read("deploy", "compose", "compose.dev.yaml");

            Assert.That(compose, Does.Contain("HALCYON__ADMINAPI__RESP_CONNECTION: valkey:6379,password=" + Variable));
            Assert.That(overlay, Does.Contain("HALCYON__ADMINAPI__RESP_CONNECTION: 127.0.0.1:${HALCYON_DEV_VALKEY_PORT:-6379},password=" + Variable));
            Assert.That(Regex.Matches(compose, "HALCYON__ADMINAPI__RESP_CONNECTION: valkey:6379\\s*$", RegexOptions.Multiline), Is.Empty, "no connection without the password is left");
        }

        [Test]
        public void TheReadmeSaysTheValkeyIsForATestGridOnly()
        {
            string readme = Read("deploy", "compose", "README.md");

            Assert.That(readme, Does.Contain("The Valkey here is for a test grid only"));
            Assert.That(readme, Does.Contain("HALCYON_VALKEY_PASSWORD").And.Contain("throwaway"));
            Assert.That(readme, Does.Contain("A real deployment sets its own password").And.Contain("`noeviction`"));
        }
    }
}
