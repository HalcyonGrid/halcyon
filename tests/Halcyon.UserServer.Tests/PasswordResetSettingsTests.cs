using System;
using Halcyon.Configuration;
using Halcyon.Grid.UserServer.Modules;
using NUnit.Framework;

namespace Halcyon.UserServer.Tests
{
    /// <summary>
    /// <c>[PasswordReset]</c> as the user server reads it (ADR 0051 decisions 2 and 9, brief 123 item C3 stage 1): off unless <c>channels</c> holds <c>operator_code</c>; an unknown word stops the start-up and names the key,
    /// never the word; the lifetime of a code is 1 to 168 hours (24 by default); the two limits of wrong tries are whole numbers of one or more (10 an hour each by default).
    /// </summary>
    [TestFixture]
    public sealed class PasswordResetSettingsTests
    {
        private static IConfigSource Toml(string text)
        {
            return TomlConfigSource.Parse(text, "Halcyon.toml");
        }

        [Test]
        public void EverythingIsOffByDefault()
        {
            PasswordResetSettings settings = PasswordResetSettings.From(new ConfigSource());

            Assert.That(settings.Channels, Is.Empty);
            Assert.That(settings.Enabled, Is.False);
            Assert.That(settings.CodeHours, Is.EqualTo(24));
            Assert.That(settings.AttemptsPerAddressPerHour, Is.EqualTo(10));
            Assert.That(settings.AttemptsPerAccountPerHour, Is.EqualTo(10));
        }

        [Test]
        public void TheSectionIsRead()
        {
            PasswordResetSettings settings = PasswordResetSettings.From(Toml("[PasswordReset]\nchannels = [\"operator_code\"]\ncode_hours = 48\nattempts_per_address_hour = 5\nattempts_per_account_hour = 7\n"));

            Assert.That(settings.Channels, Is.EqualTo(new[] { "operator_code" }));
            Assert.That(settings.Enabled, Is.True);
            Assert.That(settings.CodeHours, Is.EqualTo(48));
            Assert.That(settings.AttemptsPerAddressPerHour, Is.EqualTo(5));
            Assert.That(settings.AttemptsPerAccountPerHour, Is.EqualTo(7));
        }

        [Test]
        public void TheEnvironmentsCommaJoinedSpellingIsReadAndAWordTwiceIsOnce()
        {
            // HALCYON__PASSWORDRESET__CHANNELS=operator_code arrives as one string.
            Assert.That(PasswordResetSettings.From(Toml("[PasswordReset]\nchannels = \"operator_code\"\n")).Channels, Is.EqualTo(new[] { "operator_code" }));
            Assert.That(PasswordResetSettings.From(Toml("[PasswordReset]\nchannels = [\"operator_code\", \"operator_code\"]\n")).Channels, Is.EqualTo(new[] { "operator_code" }));
        }

        [TestCase("channels = [\"email\"]", "[PasswordReset] channels", "email")]
        [TestCase("channels = [\"operator_code\", \"sms\"]", "[PasswordReset] channels", "sms")]
        [TestCase("channels = [\"operator-code\"]", "[PasswordReset] channels", "operator-code")]
        [TestCase("code_hours = 0", "[PasswordReset] code_hours", "0")]
        [TestCase("code_hours = 169", "[PasswordReset] code_hours", "169")]
        [TestCase("attempts_per_address_hour = 0", "[PasswordReset] attempts_per_address_hour", "0")]
        [TestCase("attempts_per_account_hour = 0", "[PasswordReset] attempts_per_account_hour", "0")]
        [TestCase("attempts_per_account_hour = 1000001", "[PasswordReset] attempts_per_account_hour", "1000001")]
        public void AWordOrValueThatIsNotAcceptableStopsTheStartAndNamesTheKeyNeverTheValue(string line, string key, string value)
        {
            InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => PasswordResetSettings.From(Toml("[PasswordReset]\n" + line + "\n")));

            Assert.That(e.Message, Does.Contain(key));
            Assert.That(e.Message, Does.Not.Contain("\"" + value + "\""));
            if (key.EndsWith("channels", StringComparison.Ordinal))
                Assert.That(e.Message, Does.Not.Contain(value));
        }

        [Test]
        public void ALifetimeOfOneAndOfAWeekAreTheEdges()
        {
            Assert.That(PasswordResetSettings.From(Toml("[PasswordReset]\ncode_hours = 1\n")).CodeHours, Is.EqualTo(1));
            Assert.That(PasswordResetSettings.From(Toml("[PasswordReset]\ncode_hours = 168\n")).CodeHours, Is.EqualTo(168));
        }

        [Test]
        public void ACodeLifetimeWithNoChannelIsFineTheFeatureIsStillOff()
        {
            PasswordResetSettings settings = PasswordResetSettings.From(Toml("[PasswordReset]\ncode_hours = 12\n"));

            Assert.That(settings.Enabled, Is.False);
            Assert.That(settings.CodeHours, Is.EqualTo(12));
        }
    }
}
