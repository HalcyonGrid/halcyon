using System;
using System.Linq;
using Halcyon.Configuration;
using Halcyon.Data.MySQL;
using Halcyon.Grid.UserServer.Modules;
using NUnit.Framework;

namespace Halcyon.UserServer.Tests
{
    /// <summary>
    /// <c>[Terms]</c> as the user server reads it (ADR 0051 decisions 2 and 8, brief 123 item C2): off unless <c>require</c> is set; an unknown word stops the start-up and names the key, never the word; the version is
    /// 1 to 32 letters, digits, dot, dash and underscore; and the row <c>terms_version</c> of <c>gridsettings</c> is the second of the two settings that change while the grid runs (no row: the configuration).
    /// </summary>
    [TestFixture]
    public sealed class TermsSettingsTests
    {
        private static readonly TimeSpan Cache = TimeSpan.FromSeconds(5);

        private static IConfigSource Toml(string text)
        {
            return TomlConfigSource.Parse(text, "Halcyon.toml");
        }

        [Test]
        public void EverythingIsOffByDefault()
        {
            TermsSettings settings = TermsSettings.From(new ConfigSource());

            Assert.That(settings.Require, Is.Empty);
            Assert.That(settings.Version, Is.Null.Or.Empty);
            Assert.That(settings.LoginMessage, Is.Null.Or.Empty);
        }

        [Test]
        public void TheSectionIsRead()
        {
            TermsSettings settings = TermsSettings.From(Toml("[Terms]\nrequire = [\"login\", \"signup\"]\nversion = \"2026-12-09\"\nlogin_message = \"Please accept.\"\n"));

            Assert.That(settings.Require, Is.EqualTo(new[] { "signup", "login" }), "normalised, in the words' own order");
            Assert.That(settings.Version, Is.EqualTo("2026-12-09"));
            Assert.That(settings.LoginMessage, Is.EqualTo("Please accept."));
        }

        [Test]
        public void AVersionWithRequireEmptyIsFineAndAGridCanSetItBeforeTurningTheTermsOn()
        {
            TermsSettings settings = TermsSettings.From(Toml("[Terms]\nversion = \"v1\"\n"));

            Assert.That(settings.Require, Is.Empty);
            Assert.That(settings.Version, Is.EqualTo("v1"));
        }

        [Test]
        public void TheEnvironmentsCommaJoinedSpellingIsRead()
        {
            // HALCYON__TERMS__REQUIRE=signup,login arrives as one string.
            Assert.That(TermsSettings.From(Toml("[Terms]\nrequire = \"signup, login\"\n")).Require, Is.EqualTo(new[] { "signup", "login" }));
        }

        [TestCase("require = [\"everyone\"]", "[Terms] require", "everyone")]
        [TestCase("require = [\"signup\", \"sign-up\"]", "[Terms] require", "sign-up")]
        [TestCase("version = \"two words\"", "[Terms] version", "two words")]
        [TestCase("version = \"abcdefghijklmnopqrstuvwxyz0123456\"", "[Terms] version", "abcdefghijklmnopqrstuvwxyz0123456")]
        [TestCase("version = \"café\"", "[Terms] version", "café")]
        [TestCase("login_message = \"bad\\u0007bell\"", "[Terms] login_message", "bad")]
        public void AWordOrValueThatIsNotAcceptableStopsTheStartAndNamesTheKeyNeverTheValue(string line, string key, string value)
        {
            InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => TermsSettings.From(Toml("[Terms]\n" + line + "\n")));

            Assert.That(e.Message, Does.Contain(key));
            Assert.That(e.Message, Does.Not.Contain(value));
        }

        [Test]
        public void ALoginMessageIsBoundedAtTwoThousandCharacters()
        {
            Assert.DoesNotThrow(() => TermsSettings.From(Toml("[Terms]\nlogin_message = \"" + new string('x', 2000) + "\"\n")));
            InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => TermsSettings.From(Toml("[Terms]\nlogin_message = \"" + new string('x', 2001) + "\"\n")));
            Assert.That(e.Message, Does.Contain("[Terms] login_message"));
        }

        // The row

        [Test]
        public void NoRowIsTheConfiguredVersionAndARowReplacesItAndTheCopyThatWroteSeesItAtOnce()
        {
            FakeGridSettings table = new FakeGridSettings();
            ManualTimeProvider time = new ManualTimeProvider();
            TermsVersionSetting copy = new TermsVersionSetting(table, "v1", Cache, time);
            Assert.That(copy.Current, Is.EqualTo("v1"));

            copy.Set("2027-02-01");

            Assert.That(table.Row("terms_version"), Is.EqualTo("2027-02-01"));
            Assert.That(copy.Current, Is.EqualTo("2027-02-01"));
        }

        [Test]
        public void WithNothingConfiguredAndNoRowThereIsNoVersion()
        {
            Assert.That(new TermsVersionSetting(new FakeGridSettings(), null, Cache, new ManualTimeProvider()).Current, Is.Null);
            Assert.That(new TermsVersionSetting(new FakeGridSettings(), "", Cache, new ManualTimeProvider()).Current, Is.Null);
        }

        [Test]
        public void TheOtherCopySeesAChangeWithinTheCacheAndNotBefore()
        {
            FakeGridSettings table = new FakeGridSettings();
            ManualTimeProvider time = new ManualTimeProvider();
            TermsVersionSetting a = new TermsVersionSetting(table, "v1", Cache, time);
            TermsVersionSetting b = new TermsVersionSetting(table, "v1", Cache, time);
            Assert.That(b.Current, Is.EqualTo("v1"));

            a.Set("v2");

            Assert.That(b.Current, Is.EqualTo("v1"), "inside the cache B has what it read");
            time.Advance(Cache + TimeSpan.FromMilliseconds(1));
            Assert.That(b.Current, Is.EqualTo("v2"));
        }

        [TestCase("")]
        [TestCase("two words")]
        [TestCase("abcdefghijklmnopqrstuvwxyz0123456")]
        [TestCase("a/b")]
        public void AWriteOutsideTheRuleIsRefusedAndStoresNothing(string version)
        {
            FakeGridSettings table = new FakeGridSettings();
            TermsVersionSetting copy = new TermsVersionSetting(table, "v1", Cache, new ManualTimeProvider());

            Assert.Throws<ArgumentException>(() => copy.Set(version));

            Assert.That(table.Row("terms_version"), Is.Null);
            Assert.That(table.Writes, Is.Empty);
            Assert.That(copy.Current, Is.EqualTo("v1"));
        }

        [Test]
        public void ARowSomeoneWroteByHandOutsideTheRuleIsIgnoredAndTheLogNeverQuotesIt()
        {
            using LogCapture log = new LogCapture();
            FakeGridSettings table = new FakeGridSettings();
            TermsVersionSetting copy = new TermsVersionSetting(table, "v1", Cache, new ManualTimeProvider());
            table.Plant("terms_version", "typed by hand with spaces");

            Assert.That(copy.Current, Is.EqualTo("v1"), "the configured version applies: an unreadable label is no label");
            Assert.That(String.Join("\n", log.Lines), Does.Not.Contain("typed by hand"));
            Assert.That(String.Join("\n", log.Lines), Does.Contain("terms_version"));
        }

        [Test]
        public void ADatabaseThatCannotAnswerKeepsTheLastVersionInForce()
        {
            FakeGridSettings table = new FakeGridSettings();
            ManualTimeProvider time = new ManualTimeProvider();
            TermsVersionSetting copy = new TermsVersionSetting(table, "v1", Cache, time);
            copy.Set("v2");
            time.Advance(Cache + TimeSpan.FromSeconds(1));
            table.FailWith = new InvalidOperationException("down");

            Assert.That(copy.Current, Is.EqualTo("v2"), "the last value read stays in force: the terms are not forgotten while MySQL is away");
        }

        [Test]
        public void TheRowHasItsOwnKnownName()
        {
            Assert.That(GridSettingNames.TermsVersion, Is.EqualTo("terms_version"));
            Assert.That(GridSettingNames.IsKnown("terms_version"), Is.True);
        }
    }
}
