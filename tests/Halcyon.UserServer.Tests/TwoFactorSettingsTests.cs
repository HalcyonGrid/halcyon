using System;
using System.Collections;
using System.IO;
using System.Linq;
using Halcyon.Configuration;
using Halcyon.Grid.UserServer.Modules;
using Halcyon.Security;
using NUnit.Framework;

namespace Halcyon.UserServer.Tests
{
    /// <summary>
    /// <c>[TwoFactor]</c> as the user server reads it (ADR 0051 decisions 2 and 12, brief 123 item C5 stage 1): off unless <c>enabled</c>; with it on, the secret key (<c>secret_key_file</c>, or the environment's
    /// <c>HALCYON__TWOFACTOR__SECRET_KEY</c>; never a settings file) is 64 hexadecimal characters and is required, so that the user server does not start without it; <c>secret_key_previous_file</c> lets the key be changed;
    /// <c>remember_days</c> is 0 to 30. A problem stops the start and names the key, never what the file held.
    /// </summary>
    [TestFixture]
    public sealed class TwoFactorSettingsTests
    {
        private const string HexA = "000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f";
        private const string HexB = "ff0102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f";

        private static IConfigSource Toml(string text) => TomlConfigSource.Parse(text, "Halcyon.toml");

        private string m_directory;

        [SetUp]
        public void SetUp()
        {
            m_directory = Path.Combine(TestContext.CurrentContext.WorkDirectory, "two-factor-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_directory);
        }

        [TearDown]
        public void TearDown()
        {
            Directory.Delete(m_directory, true);
        }

        private string File(string name, string content)
        {
            string path = Path.Combine(m_directory, name);
            System.IO.File.WriteAllText(path, content);
            return path;
        }

        private static string Problem(string toml, Hashtable environment = null)
        {
            InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => TwoFactorSettings.From(Toml(toml), environment ?? new Hashtable()));
            return e.Message;
        }

        [Test]
        public void EverythingIsOffByDefaultAndNoKeyIsNeeded()
        {
            TwoFactorSettings settings = TwoFactorSettings.From(new ConfigSource(), new Hashtable());

            Assert.That(settings.Enabled, Is.False);
            Assert.That(settings.Keys, Is.Null);
            Assert.That(settings.RememberDays, Is.EqualTo(30));
        }

        [Test]
        public void ASwitchTurnedOffNeverReadsTheKeyEvenOneThatIsBad()
        {
            TwoFactorSettings settings = TwoFactorSettings.From(Toml("[TwoFactor]\nenabled = false\nsecret_key_file = '/no/such/file'\n"), new Hashtable());

            Assert.That(settings.Enabled, Is.False);
            Assert.That(settings.Keys, Is.Null);
        }

        [Test]
        public void EnabledWithAKeyFileOf64HexCharactersStartsAndTrailingNewlinesAreNotPartOfIt()
        {
            string file = File("key", HexA + "\n");

            TwoFactorSettings settings = TwoFactorSettings.From(Toml("[TwoFactor]\nenabled = true\nsecret_key_file = '" + file + "'\n"), new Hashtable());

            Assert.That(settings.Enabled, Is.True);
            Assert.That(settings.Keys.CurrentId, Is.EqualTo(new TwoFactorKeys(Convert.FromHexString(HexA)).CurrentId));
        }

        [Test]
        public void TheKeyMayComeFromTheEnvironment()
        {
            TwoFactorSettings settings = TwoFactorSettings.From(Toml("[TwoFactor]\nenabled = true\n"), new Hashtable { ["HALCYON__TWOFACTOR__SECRET_KEY"] = HexA });

            Assert.That(settings.Keys.CurrentId, Is.EqualTo(new TwoFactorKeys(Convert.FromHexString(HexA)).CurrentId));
        }

        [Test]
        public void EnabledWithNoKeyStopsTheStartAndNamesTheKeys()
        {
            string message = Problem("[TwoFactor]\nenabled = true\n");

            Assert.That(message, Does.Contain("[TwoFactor] secret_key_file"));
        }

        [TestCase("")]
        [TestCase("\n")]
        [TestCase("0123456789abcdef")]
        [TestCase("000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1")]
        [TestCase("000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1fa")]
        [TestCase("zz0102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f")]
        [TestCase("this is not hexadecimal and it is a long line of text for a key file xx")]
        public void AFileThatIsNot64HexCharactersStopsTheStartAndNamesTheKeyAndNeverItsContent(string content)
        {
            string file = File("badkey", content);

            string message = Problem("[TwoFactor]\nenabled = true\nsecret_key_file = '" + file + "'\n");

            Assert.That(message, Does.Contain("[TwoFactor] secret_key_file").And.Contain("64"));
            if (content.Trim().Length > 0)
                Assert.That(message, Does.Not.Contain(content.Trim()));
        }

        [Test]
        public void AKeyFileThatCannotBeReadStopsTheStartAndNamesTheKey()
        {
            Assert.That(Problem("[TwoFactor]\nenabled = true\nsecret_key_file = '/no/such/two-factor.key'\n"), Does.Contain("[TwoFactor] secret_key_file"));
        }

        [Test]
        public void AKeyInTheSettingsFileIsRefusedAndTheMessageNamesTheKeyAndNotTheValue()
        {
            string message = Problem("[TwoFactor]\nenabled = true\nsecret_key = \"" + HexA + "\"\n");

            Assert.That(message, Does.Contain("[TwoFactor] secret_key"));
            Assert.That(message, Does.Not.Contain(HexA));
        }

        [Test]
        public void TheKeyAndItsFileTogetherAreRefused()
        {
            string file = File("both", HexB);

            Assert.That(Problem("[TwoFactor]\nenabled = true\nsecret_key_file = '" + file + "'\n", new Hashtable { ["HALCYON__TWOFACTOR__SECRET_KEY"] = HexA }), Does.Contain("[TwoFactor] secret_key"));
        }

        [Test]
        public void TheEnvironmentsKeyThatIsNot64HexCharactersIsRefusedWithoutQuotingIt()
        {
            string message = Problem("[TwoFactor]\nenabled = true\n", new Hashtable { ["HALCYON__TWOFACTOR__SECRET_KEY"] = "not-a-key-but-a-sentence-that-must-not-be-echoed" });

            Assert.That(message, Does.Contain("[TwoFactor] secret_key"));
            Assert.That(message, Does.Not.Contain("not-a-key"));
        }

        [Test]
        public void ThePreviousKeyFileJoinsTheKeyRingAndAPreviousKeyEqualToTheKeyIsRefused()
        {
            string current = File("current", HexA);
            string previous = File("previous", HexB);

            TwoFactorSettings settings = TwoFactorSettings.From(Toml("[TwoFactor]\nenabled = true\nsecret_key_file = '" + current + "'\nsecret_key_previous_file = '" + previous + "'\n"), new Hashtable());

            SealedSecret old = new TwoFactorKeys(Convert.FromHexString(HexB)).Seal(Guid.NewGuid(), new byte[20]);
            Assert.That(settings.Keys.IsCurrent(old.KeyId), Is.False);
            Assert.That(settings.Keys.CurrentId, Is.EqualTo(new TwoFactorKeys(Convert.FromHexString(HexA)).CurrentId));

            string same = File("same", HexA);
            Assert.That(Problem("[TwoFactor]\nenabled = true\nsecret_key_file = '" + current + "'\nsecret_key_previous_file = '" + same + "'\n"), Does.Contain("[TwoFactor] secret_key_previous"));
        }

        [Test]
        public void APreviousKeyWithNoCurrentKeyIsRefused()
        {
            string previous = File("previous", HexB);

            Assert.That(Problem("[TwoFactor]\nenabled = true\nsecret_key_previous_file = '" + previous + "'\n"), Does.Contain("[TwoFactor] secret_key"));
        }

        [TestCase("0", 0)]
        [TestCase("7", 7)]
        [TestCase("30", 30)]
        public void RememberDaysIs0To30(string text, int expected)
        {
            TwoFactorSettings settings = TwoFactorSettings.From(Toml("[TwoFactor]\nremember_days = " + text + "\n"), new Hashtable());

            Assert.That(settings.RememberDays, Is.EqualTo(expected));
        }

        [TestCase("-1")]
        [TestCase("31")]
        [TestCase("\"many\"")]
        public void RememberDaysOutsideThatStopsTheStartAndNamesTheKey(string text)
        {
            Assert.That(Problem("[TwoFactor]\nremember_days = " + text + "\n"), Does.Contain("[TwoFactor] remember_days"));
        }

        [TestCase("\"yes\"")]
        [TestCase("\"maybe\"")]
        public void AnEnabledThatIsNotTrueOrFalseStopsTheStartAndNamesTheKey(string text)
        {
            Assert.That(Problem("[TwoFactor]\nenabled = " + text + "\n"), Does.Contain("[TwoFactor] enabled"));
        }
    }
}
