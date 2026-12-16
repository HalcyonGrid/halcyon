using System;
using Halcyon.Configuration;
using Halcyon.Grid.UserServer.Modules;
using NUnit.Framework;

namespace Halcyon.UserServer.Tests.WebSession
{
    /// <summary>
    /// <c>[WebSession]</c> as the user server reads it (ADR 0051 decisions 2 and 10, brief 123 item C4 stage 1): the switch is off, plain http is not allowed, a sign-in token lives 120 seconds and a session 12 hours; a value
    /// that is not a switch or is out of range stops the start-up and names the key, never what was typed.
    /// </summary>
    [TestFixture]
    public sealed class WebSessionSettingsTests
    {
        private static IConfigSource Toml(string text)
        {
            return TomlConfigSource.Parse(text, "Halcyon.toml");
        }

        [Test]
        public void EverythingIsOffOrTheDecisionsDefaultWhenNothingIsSet()
        {
            WebSessionSettings settings = WebSessionSettings.From(new ConfigSource());

            Assert.That((settings.Enabled, settings.AllowPlainHttp, settings.SignInTokenSeconds, settings.MaxHours), Is.EqualTo((false, false, 120, 12)));
            Assert.That(settings.SignInPage, Is.False, "the sign-in page is off until the operator says so");
        }

        [Test]
        public void TheSignInPageSwitchIsReadAndANonSwitchStopsTheStartNamingTheKey()
        {
            Assert.That(WebSessionSettings.From(Toml("[WebSession]\nenabled = true\nsign_in_page = true\n")).SignInPage, Is.True);
            Assert.That(WebSessionSettings.From(Toml("[WebSession]\nsign_in_page = false\n")).SignInPage, Is.False);
            InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => WebSessionSettings.From(Toml("[WebSession]\nsign_in_page = \"maybe\"\n")));
            Assert.That(e.Message, Does.Contain("[WebSession] sign_in_page").And.Not.Contain("maybe"));
        }

        [Test]
        public void TheKeysAreRead()
        {
            WebSessionSettings settings = WebSessionSettings.From(Toml("[WebSession]\nenabled = true\nallow_plain_http = true\nsignin_token_seconds = 60\nmax_hours = 24\n"));

            Assert.That((settings.Enabled, settings.AllowPlainHttp, settings.SignInTokenSeconds, settings.MaxHours), Is.EqualTo((true, true, 60, 24)));
        }

        [TestCase("enabled = \"maybe\"", "enabled")]
        [TestCase("allow_plain_http = 7", "allow_plain_http")]
        [TestCase("signin_token_seconds = 9", "signin_token_seconds")]
        [TestCase("signin_token_seconds = 601", "signin_token_seconds")]
        [TestCase("max_hours = 0", "max_hours")]
        [TestCase("max_hours = 169", "max_hours")]
        public void AValueThatIsNotAcceptableStopsTheStartAndNamesTheKeyAndNotTheValue(string line, string key)
        {
            InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => WebSessionSettings.From(Toml("[WebSession]\n" + line + "\n")));

            Assert.That(e.Message, Does.Contain("[WebSession] " + key));
            Assert.That(e.Message, Does.Not.Contain("maybe"));
        }

        [Test]
        public void TheEnvironmentsSpellingIsRead()
        {
            ConfigSource source = new ConfigSource();
            IConfig config = source.AddConfig("WebSession");
            config.Set("enabled", "true");
            config.Set("max_hours", "6");

            WebSessionSettings settings = WebSessionSettings.From(source);

            Assert.That((settings.Enabled, settings.MaxHours), Is.EqualTo((true, 6)));
        }
    }
}
