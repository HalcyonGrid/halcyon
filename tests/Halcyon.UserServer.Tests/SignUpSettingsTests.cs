using System;
using System.Collections;
using System.IO;
using System.Linq;
using Halcyon.Configuration;
using Halcyon.Grid.UserServer.Modules;
using NUnit.Framework;

namespace Halcyon.UserServer.Tests
{
    /// <summary>
    /// <c>[SignUp]</c> and <c>[AccountService]</c> as the user server reads them (ADR 0051 decision 2, brief 123 item C1 stage 1): every switch is off unless set; an unknown word, or <c>"open"</c> with
    /// <c>"approval"</c>, stops the start-up and names the key; the secret comes from the environment or a file and never from the settings file, and a missing needed secret names the key and never a value.
    /// </summary>
    [TestFixture]
    public class SignUpSettingsTests
    {
        private static IConfigSource Toml(string text)
        {
            return TomlConfigSource.Parse(text, "Halcyon.toml");
        }

        [Test]
        public void EverySwitchIsOffByDefault()
        {
            SignUpSettings settings = SignUpSettings.From(new ConfigSource());

            Assert.That(settings.Modes, Is.Empty);
        }

        [Test]
        public void TheThrottlesOfSignUpHaveTheDefaultsOfTheDecision()
        {
            SignUpSettings settings = SignUpSettings.From(new ConfigSource());

            Assert.That((settings.PostsPerAddressPerHour, settings.AccountsPerAddressPerDay, settings.AccountsPerHour), Is.EqualTo((20, 3, 30)));
        }

        [Test]
        public void TheThrottlesAreSettings()
        {
            SignUpSettings settings = SignUpSettings.From(Toml("[SignUp]\nposts_per_address_hour = 5\naccounts_per_address_day = 1\naccounts_per_hour = 100\n"));

            Assert.That((settings.PostsPerAddressPerHour, settings.AccountsPerAddressPerDay, settings.AccountsPerHour), Is.EqualTo((5, 1, 100)));
        }

        [TestCase("posts_per_address_hour = 0")]
        [TestCase("posts_per_address_hour = -1")]
        [TestCase("accounts_per_address_day = 0")]
        [TestCase("accounts_per_hour = 1000001")]
        public void AThrottleOutOfRangeStopsTheStartAndNamesTheKey(string line)
        {
            InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => SignUpSettings.From(Toml("[SignUp]\n" + line + "\n")));

            Assert.That(e.Message, Does.Contain("[SignUp] " + line.Substring(0, line.IndexOf(' '))));
        }

        [Test]
        public void TheInviteSettingsHaveTheDefaultsOfTheDecision()
        {
            SignUpSettings settings = SignUpSettings.From(new ConfigSource());

            Assert.That((settings.WrongCodesPerAddressPerHour, settings.ResidentInvites, settings.ResidentInviteMinAccountDays, settings.InviteHistoryDays), Is.EqualTo((10, 0, 30, 90)));
        }

        [Test]
        public void TheInviteSettingsAreSettings()
        {
            SignUpSettings settings = SignUpSettings.From(Toml("[SignUp]\nwrong_codes_per_address_hour = 3\nresident_invites = 5\nresident_invite_min_account_days = 0\ninvite_history_days = 365\n"));

            Assert.That((settings.WrongCodesPerAddressPerHour, settings.ResidentInvites, settings.ResidentInviteMinAccountDays, settings.InviteHistoryDays), Is.EqualTo((3, 5, 0, 365)));
        }

        [Test]
        public void TheApprovalSettingsHaveTheDefaultsOfTheDecision()
        {
            SignUpSettings settings = SignUpSettings.From(new ConfigSource());

            Assert.That((settings.ApplicationDays, settings.ApplicationsPendingMax, settings.ApplicationsPerAddressPerDay, settings.AskNote), Is.EqualTo((14, 500, 3, true)));
        }

        [Test]
        public void TheGridWideApplicationLimitIsAnHourlySettingWithADefaultOf30()
        {
            Assert.That(SignUpSettings.From(new ConfigSource()).ApplicationsPerHour, Is.EqualTo(30));
            Assert.That(SignUpSettings.From(Toml("[SignUp]\napplications_per_hour = 7\n")).ApplicationsPerHour, Is.EqualTo(7));
        }

        [Test]
        public void TheApprovalSettingsAreSettings()
        {
            SignUpSettings settings = SignUpSettings.From(Toml("[SignUp]\napplication_days = 30\napplications_pending_max = 50\napplications_per_address_day = 1\nask_note = false\n"));

            Assert.That((settings.ApplicationDays, settings.ApplicationsPendingMax, settings.ApplicationsPerAddressPerDay, settings.AskNote), Is.EqualTo((30, 50, 1, false)));
        }

        [TestCase("application_days = 0")]
        [TestCase("application_days = 3651")]
        [TestCase("applications_pending_max = 0")]
        [TestCase("applications_pending_max = 1000001")]
        [TestCase("applications_per_address_day = 0")]
        [TestCase("applications_per_hour = 0")]
        [TestCase("applications_per_hour = 1000001")]
        public void AnApprovalSettingOutOfRangeStopsTheStartAndNamesTheKey(string line)
        {
            InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => SignUpSettings.From(Toml("[SignUp]\n" + line + "\n")));

            Assert.That(e.Message, Does.Contain("[SignUp] " + line.Substring(0, line.IndexOf(' '))));
        }

        [TestCase("wrong_codes_per_address_hour = 0")]
        [TestCase("wrong_codes_per_address_hour = 1000001")]
        [TestCase("resident_invites = -1")]
        [TestCase("resident_invites = 1001")]
        [TestCase("resident_invite_min_account_days = -1")]
        [TestCase("resident_invite_min_account_days = 3651")]
        [TestCase("invite_history_days = 0")]
        [TestCase("invite_history_days = 3651")]
        public void AnInviteSettingOutOfRangeStopsTheStartAndNamesTheKey(string line)
        {
            InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => SignUpSettings.From(Toml("[SignUp]\n" + line + "\n")));

            Assert.That(e.Message, Does.Contain("[SignUp] " + line.Substring(0, line.IndexOf(' '))));
        }

        [TestCase("modes = [\"invite\"]", new[] { "invite" })]
        [TestCase("modes = [\"approval\", \"invite\"]", new[] { "invite", "approval" })]
        [TestCase("modes = [\"open\", \"invite\", \"open\"]", new[] { "invite", "open" })]
        [TestCase("modes = [\"Invite\"]", new[] { "invite" })]
        [TestCase("modes = []", new string[0])]
        [TestCase("modes = \"invite, open\"", new[] { "invite", "open" })]
        public void TheModesAreAListOfWordsInTheirOwnOrderWithNoDuplicates(string line, string[] expected)
        {
            Assert.That(SignUpSettings.From(Toml("[SignUp]\n" + line + "\n")).Modes, Is.EqualTo(expected));
        }

        [Test]
        public void TheEnvironmentSetsTheModesToo()
        {
            IConfigSource source = new ConfigSource();
            source.Merge(new EnvironmentConfigSource(new Hashtable { ["HALCYON__SIGNUP__MODES"] = "invite,approval" }));

            Assert.That(SignUpSettings.From(source).Modes, Is.EqualTo(new[] { "invite", "approval" }));
        }

        [TestCase("modes = [\"invte\"]")]
        [TestCase("modes = [\"invite\", \"anyone\"]")]
        [TestCase("modes = [\"open\", \"approval\"]")]
        [TestCase("modes = [\"approval\", \"invite\", \"open\"]")]
        public void AnUnknownWordOrOpenWithApprovalStopsTheStartAndNamesTheKey(string line)
        {
            InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => SignUpSettings.From(Toml("[SignUp]\n" + line + "\n")));

            Assert.That(e.Message, Does.Contain("[SignUp] modes"));
        }

        // The channel's secret

        private static string Problem(string toml, Hashtable environment)
        {
            InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => AccountServiceSettings.From(Toml(toml), environment));
            return e.Message;
        }

        [Test]
        public void WithNoSecretTheChannelIsOffAndThatIsNotAnError()
        {
            AccountServiceSettings settings = AccountServiceSettings.From(new ConfigSource(), new Hashtable());

            Assert.That(settings.Token, Is.Empty);
            Assert.That(settings.Enabled, Is.False);
        }

        [Test]
        public void TheTokenAndThePreviousOneComeFromTheEnvironment()
        {
            AccountServiceSettings settings = AccountServiceSettings.From(new ConfigSource(), new Hashtable
            {
                ["HALCYON__ACCOUNTSERVICE__TOKEN"] = "the-account-service-token-0123456789",
                ["HALCYON__ACCOUNTSERVICE__TOKEN_PREVIOUS"] = "the-previous-account-service-token-01234",
            });

            Assert.That(settings.Enabled, Is.True);
            Assert.That(settings.Token, Is.EqualTo("the-account-service-token-0123456789"));
            Assert.That(settings.PreviousToken, Is.EqualTo("the-previous-account-service-token-01234"));
        }

        [Test]
        public void TheTokenMayComeFromAFileAndATrailingNewlineIsNotPartOfIt()
        {
            string file = Path.Combine(TestContext.CurrentContext.WorkDirectory, "account-service-token-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(file, "the-account-service-token-0123456789\n");
            try
            {
                AccountServiceSettings settings = AccountServiceSettings.From(Toml("[AccountService]\ntoken_file = '" + file + "'\n"), new Hashtable());

                Assert.That(settings.Token, Is.EqualTo("the-account-service-token-0123456789"));
            }
            finally
            {
                File.Delete(file);
            }
        }

        [Test]
        public void ATokenInTheSettingsFileIsRefusedAndTheMessageNamesTheKeyAndNotTheValue()
        {
            string message = Problem("[AccountService]\ntoken = \"a-secret-in-the-file-0123456789abcdef\"\n", new Hashtable());

            Assert.That(message, Does.Contain("[AccountService] token"));
            Assert.That(message, Does.Not.Contain("a-secret-in-the-file"));
        }

        [Test]
        public void ANamedFileThatCannotBeReadOrIsEmptyStopsTheStartAndNamesTheKey()
        {
            string missing = Problem("[AccountService]\ntoken_file = '/no/such/account-service-token'\n", new Hashtable());
            Assert.That(missing, Does.Contain("[AccountService] token_file"));

            string empty = Path.Combine(TestContext.CurrentContext.WorkDirectory, "account-service-empty-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(empty, "\n");
            try
            {
                Assert.That(Problem("[AccountService]\ntoken_file = '" + empty + "'\n", new Hashtable()), Does.Contain("[AccountService] token_file"));
            }
            finally
            {
                File.Delete(empty);
            }
        }

        [Test]
        public void TheTokenAndItsFileTogetherAndAPreviousTokenEqualToTheTokenAreRefused()
        {
            Hashtable both = new Hashtable { ["HALCYON__ACCOUNTSERVICE__TOKEN"] = "the-account-service-token-0123456789" };
            string file = Path.Combine(TestContext.CurrentContext.WorkDirectory, "account-service-both-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(file, "another-token-0123456789-abcdefgh");
            try
            {
                Assert.That(Problem("[AccountService]\ntoken_file = '" + file + "'\n", both), Does.Contain("[AccountService] token"));
            }
            finally
            {
                File.Delete(file);
            }

            Hashtable same = new Hashtable
            {
                ["HALCYON__ACCOUNTSERVICE__TOKEN"] = "the-account-service-token-0123456789",
                ["HALCYON__ACCOUNTSERVICE__TOKEN_PREVIOUS"] = "the-account-service-token-0123456789",
            };
            Assert.That(Problem(String.Empty, same), Does.Contain("[AccountService] token_previous"));
        }

        [Test]
        public void ATokenTooShortToBeASecretIsRefusedWithoutQuotingIt()
        {
            string message = Problem(String.Empty, new Hashtable { ["HALCYON__ACCOUNTSERVICE__TOKEN"] = "short" });

            Assert.That(message, Does.Contain("[AccountService] token"));
            Assert.That(message, Does.Not.Contain("short\""));
        }
    }
}
