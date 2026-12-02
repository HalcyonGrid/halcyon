using System.Collections;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Halcyon.Configuration;
using Halcyon.Framework.Communications.Services;
using Halcyon.Simulator.Tests.Metrics;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The files the Compose test grid and the developer grid read to come up with their accounts and their name (handoff brief 59): the user server's start-up command
    /// file makes Test User and Test Friend (at fixed UUIDs, with the one password variable) and then the data they share, and the configuration the user server and the regions
    /// read names the grid for the viewer.
    /// </summary>
    [TestFixture]
    public class TestGridDataFilesTests
    {
        private static string Config(string relative)
        {
            return Path.Combine(MetricsCatalog.RepositoryRoot(), "deploy", "compose", "config", relative);
        }

        [Test]
        public void TheStartUpFileMakesTheTwoAccountsBeforeTheDataTheyShareAndUsesOnePasswordVariable()
        {
            string[] lines = File.ReadAllLines(Config("userserver-startup-commands.txt")).Where(l => l.Trim().Length > 0).ToArray();

            Assert.That(lines, Has.Length.EqualTo(3));
            Match user = Regex.Match(lines[0], @"^ensure user Test User \$\{HALCYON_TEST_PASSWORD\} 1000 1000 \S+ (5d8a2c10-0000-4000-8000-000000ac0001)$");
            Match friend = Regex.Match(lines[1], @"^ensure user Test Friend \$\{HALCYON_TEST_PASSWORD\} 1000 1000 \S+ (5d8a2c10-0000-4000-8000-000000ac0002)$");
            Assert.That(user.Success, Is.True, lines[0]);
            Assert.That(friend.Success, Is.True, lines[1]);
            Assert.That(user.Groups[1].Value, Is.EqualTo(Halcyon.Data.TestGridData.TestUserId.ToString()), "the id the command checks");
            Assert.That(friend.Groups[1].Value, Is.EqualTo(Halcyon.Data.TestGridData.TestFriendId.ToString()), "the id the command checks");
            Assert.That(lines[2], Is.EqualTo("ensure test-data Test User Test Friend"), "after both accounts, naming them");
            Assert.That(string.Join("\n", lines.Skip(2)), Does.Not.Contain("HALCYON_TEST_PASSWORD"), "no secret outside the account lines");
        }

        [Test]
        public void TheTestGridsConfigurationNamesTheGridForTheViewerThroughGetGridInfo()
        {
            ConfigSource source = TomlConfigSource.Parse(File.ReadAllText(Config(Path.Combine("simulator", "Halcyon.toml"))), "Halcyon.toml");
            Hashtable data = (Hashtable)new GridInfoService(source).XmlRpcGridInfoMethod(null, null).Value;

            Assert.That(data["gridname"], Is.EqualTo("Halcyon Test Grid"));
            Assert.That(data["gridnick"], Is.EqualTo("halcyon-test"));
        }
    }
}
