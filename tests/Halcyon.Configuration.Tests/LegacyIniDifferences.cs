using NUnit.Framework;

namespace Halcyon.Configuration.Tests
{
    /// <summary>
    /// Every deliberate difference between <see cref="LegacyIniConfigSource"/> and nini-core that the characterization
    /// tests found, in one place. (The others are marked "Deliberate difference" in tests/Characterization.)
    /// </summary>
    [TestFixture]
    public class LegacyIniDifferences
    {
        [Test]
        public void NamesDifferingOnlyInCaseCollide_FirstKeyWins()
        {
            // Nini: two keys, "Port" and "port". Now one: the first wins, as the first of a duplicate always did.
            IConfig s = LegacyIniConfigSource.Parse("[S]\nPort = 1\nport = 2\n", null).Configs["S"];
            Assert.That(s.GetKeys(), Is.EqualTo(new[] { "Port" }));
            Assert.That(s.GetInt("port"), Is.EqualTo(1));
        }

        [Test]
        public void SectionsDifferingOnlyInCaseCollide_LaterReplacesTheEarlier()
        {
            IConfigSource source = LegacyIniConfigSource.Parse("[Startup]\na = 1\n[startup]\nb = 2\n", null);
            Assert.That(source.Configs.Count, Is.EqualTo(1));
            Assert.That(source.Configs["Startup"].GetKeys(), Is.EqualTo(new[] { "b" }));
        }

        [Test]
        public void ASyntaxErrorIsAConfigExceptionThatNamesTheFileAndLine()
        {
            ConfigException e = Assert.Throws<ConfigException>(() => LegacyIniConfigSource.Parse("[S]\nok = 1\nbroken\n", "Halcyon.ini"));
            Assert.That(e.Message, Does.Contain("Halcyon.ini").And.Contain("line 3"));
        }
    }
}
