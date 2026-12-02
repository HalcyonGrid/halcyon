using System.IO;
using System.Text.RegularExpressions;
using Halcyon.Simulator.Tests.Metrics;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// Handoff brief 64 stage a, review of the start-up gate: the check of each process's grid keys (<c>ServerGridKeyTests</c>, <c>GridKeySettingsTests</c>) means nothing if the process never calls it, and a call
    /// that ends in <c>Environment.Exit</c> cannot be driven from a test (it would end the test host). So this holds each process's start-up source to the call: the line that refuses to start on a failed check
    /// must be there, must exit non-zero, and must come before the first thing the process does with the keys (open a port, read the database, register with a neighbour). Deleting the line fails the test.
    /// </summary>
    [TestFixture]
    public class GridKeyStartupGateGuardTests
    {
        private static string Source(params string[] relative)
        {
            string[] parts = new string[relative.Length + 1];
            parts[0] = MetricsCatalog.RepositoryRoot();
            relative.CopyTo(parts, 1);
            return File.ReadAllText(Path.Combine(parts));
        }

        private static void AssertGateBefore(string source, string gate, string firstUse, string process)
        {
            Regex pattern = new Regex(@"^[ \t]*if \(!" + gate + @"\)\s*\r?\n[ \t]*Environment\.Exit\(1\);", RegexOptions.Multiline | RegexOptions.CultureInvariant);
            Match match = pattern.Match(source);

            Assert.That(match.Success, Is.True, process + " must refuse to start (Environment.Exit(1)) when its grid-key check fails");

            int use = source.IndexOf(firstUse, System.StringComparison.Ordinal);
            Assert.That(use, Is.GreaterThan(0), process + ": the anchor '" + firstUse + "' moved; update this guard with it");
            Assert.That(match.Index, Is.LessThan(use), process + ": the gate must come before '" + firstUse + "'");
        }

        [Test]
        public void TheRegionRefusesToStartOnAFailedKeyCheckBeforeItReadsAnythingElse()
        {
            AssertGateBefore(Source("src", "Halcyon", "HalcyonBase.cs"), @"m_configLoader\.CheckGridKeys\(m_config\.Source\)", "ReadExtraConfigSettings();", "the region");
        }

        [Test]
        public void TheGridServerRefusesToStartOnAFailedKeyCheckBeforeItOpensTheDatabase()
        {
            AssertGateBefore(Source("src", "Halcyon.GridServer", "GridServerBase.cs"), @"GridKeySettings\.Enforce\(m_log, m_config\.CheckGridKeys\(\)\)", "new Halcyon.Data.MySQL.RegistrationSetting(", "the grid server");
        }

        [Test]
        public void TheUserServerRefusesToStartOnAFailedKeyCheckBeforeItOpensItsPort()
        {
            AssertGateBefore(Source("src", "Halcyon.UserServer", "Main.cs"), @"GridKeySettings\.Enforce\(m_log, Cfg\.CheckGridKeys\(\)\)", "new BaseHttpServer(Cfg.HttpPort", "the user server");
        }

        [Test]
        public void TheMessagingServerRefusesToStartOnAFailedKeyCheckBeforeItOpensItsDatabase()
        {
            AssertGateBefore(Source("src", "Halcyon.MessagingServer", "Main.cs"), @"GridKeySettings\.Enforce\(m_log, Cfg\.CheckGridKeys\(\)\)", "m_userDataBaseService.AddPlugin(", "the messaging server");
        }
    }
}
