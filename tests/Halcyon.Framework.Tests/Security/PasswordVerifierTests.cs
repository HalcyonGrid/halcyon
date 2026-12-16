using System;
using System.Security.Cryptography;
using System.Text;
using Halcyon.Security;
using NUnit.Framework;

namespace Halcyon.Framework.Tests.Security
{
    /// <summary>The decision of ADR 0021 points 5 and 6, on profiles built in memory: no database, no storage.</summary>
    [TestFixture]
    public class PasswordVerifierTests
    {
        private const string Password = "correct horse";

        private static string Md5(string text)
        {
            return Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
        }

        private static string AsViewerSends(string password)
        {
            return "$1$" + Md5(password);
        }

        private static Argon2Settings Cheap(bool allowLegacy = true, int memoryKib = 256, int iterations = 1)
        {
            return new Argon2Settings { MemoryKib = memoryKib, Iterations = iterations, Parallelism = 1, MaxConcurrent = 4, AllowLegacyHashes = allowLegacy };
        }

        private static PasswordVerifier Verifier(bool allowLegacy = true)
        {
            return new PasswordVerifier(new Argon2idHasher(Cheap(allowLegacy)));
        }

        /// <summary>The row a website registers: md5(md5(password) + ":" + salt), and the salt is empty.</summary>
        private static UserProfileData Legacy(string password = Password, string salt = "")
        {
            return new UserProfileData { FirstName = "Test", SurName = "User", Email = "test@example.org", PasswordHash = Md5(Md5(password) + ":" + salt), PasswordSalt = salt };
        }

        /// <summary>A row as the login code leaves it after an upgrade.</summary>
        private static UserProfileData Upgraded(PasswordVerifier verifier, string password = Password, string salt = "")
        {
            UserProfileData profile = Legacy(password, salt);
            verifier.HashNewPassword(password, out string phc, out string placeholder);
            profile.PasswordHash = placeholder;
            profile.PasswordMarker = placeholder;
            profile.PasswordHash2 = phc;
            profile.PasswordScheme = 1;
            return profile;
        }

        // ---- legacy rows ----

        [Test]
        public void ALegacyPasswordIsAcceptedAndAskedToUpgrade()
        {
            PasswordVerifier verifier = Verifier();
            UserProfileData profile = Legacy();
            string legacyHash = profile.PasswordHash;

            PasswordCheck check = verifier.Check(profile, AsViewerSends(Password));

            Assert.That(check.Outcome, Is.EqualTo(PasswordOutcome.Accepted));
            Assert.That(check.Action, Is.EqualTo(PasswordStorageAction.UpgradeLegacy));
            Assert.That(check.ExpectedLegacyHash, Is.EqualTo(legacyHash));
            Assert.That(check.Placeholder, Has.Length.EqualTo(32).And.Match("^[0-9a-f]{32}$"));
            Assert.That(check.Placeholder, Is.Not.EqualTo(legacyHash));
            Assert.That(check.NewPhc, Does.StartWith("$argon2id$v=19$"));
            Assert.That(verifier.Hasher.Verify(Md5(Password), check.NewPhc), Is.True, "the stored Argon2id is over md5(password)");
        }

        [Test]
        public void APlainTextPasswordIsAcceptedToo()
        {
            Assert.That(Verifier().Check(Legacy(), Password).Accepted, Is.True);
        }

        [Test]
        public void AWrongPasswordIsRejectedAndAsksForNothing()
        {
            PasswordCheck check = Verifier().Check(Legacy(), AsViewerSends("not the password"));

            Assert.That(check.Outcome, Is.EqualTo(PasswordOutcome.Rejected));
            Assert.That(check.Action, Is.EqualTo(PasswordStorageAction.None));
        }

        [Test]
        public void ASaltedLegacyRowUsesTheSalt()
        {
            UserProfileData profile = Legacy(salt: "abcdef0123456789abcdef0123456789");

            Assert.That(Verifier().Check(profile, AsViewerSends(Password)).Accepted, Is.True);
            Assert.That(Verifier().Check(profile, "something else").Accepted, Is.False);
        }

        [Test]
        public void TheStoredHashIsNotACredentialForASaltedRow()
        {
            // The clause ADR 0021 point 6 removes: a viewer that sends the stored hash itself must not get in.
            UserProfileData profile = Legacy(salt: "abcdef0123456789abcdef0123456789");

            Assert.That(Verifier().Check(profile, "$1$" + profile.PasswordHash).Accepted, Is.False);
            Assert.That(Verifier().Check(profile, "$1$" + profile.PasswordHash.ToUpperInvariant()).Accepted, Is.False);
            Assert.That(Verifier().Check(profile, profile.PasswordHash).Accepted, Is.False, "as plain text it is md5 of the hash, which is nothing");
        }

        [Test]
        public void ASaltedRowDoesNotAcceptMd5OfThePasswordAsItsStoredValue()
        {
            // A row whose stored hash is the unsalted md5(password) but that has a salt: not the form the unsalted clause is for.
            UserProfileData profile = new UserProfileData { PasswordHash = Md5(Password), PasswordSalt = "s4lt", Email = "x@example.org" };

            Assert.That(Verifier().Check(profile, AsViewerSends(Password)).Accepted, Is.False);
            Assert.That(Verifier().Check(profile, Password).Accepted, Is.False);
        }

        [Test]
        public void AnUnsaltedLegacyRowVerifiesAndUpgrades()
        {
            // The oldest accounts: passwordHash = md5(password), no salt.
            UserProfileData profile = new UserProfileData { PasswordHash = Md5(Password), PasswordSalt = "", Email = "x@example.org" };

            PasswordCheck check = Verifier().Check(profile, AsViewerSends(Password));

            Assert.That(check.Accepted, Is.True);
            Assert.That(check.Action, Is.EqualTo(PasswordStorageAction.UpgradeLegacy));
            Assert.That(Verifier().Check(profile, AsViewerSends("wrong")).Accepted, Is.False);
        }

        [Test]
        public void AnUnsaltedRowStillAcceptsItsOwnHashUntilItUpgrades()
        {
            // KNOWN LIMIT, ADR 0021 point 6: with an empty salt the unsalted form cannot be told from the website's
            // md5(md5(password) + ":"), so the stored hash is a credential for such a row until its owner's next login upgrades it.
            // The website registers every account that way. Pinned so that a decision to drop the form (see docs/security.md) is a visible change.
            UserProfileData profile = Legacy();

            Assert.That(Verifier().Check(profile, "$1$" + profile.PasswordHash).Accepted, Is.True);
        }

        [Test]
        public void UpperCaseStoredHashStillMatches()
        {
            UserProfileData profile = Legacy();
            profile.PasswordHash = profile.PasswordHash.ToUpperInvariant();

            Assert.That(Verifier().Check(profile, AsViewerSends(Password)).Accepted, Is.True);
        }

        // ---- what a client sends ----

        [Test]
        public void TheViewerFormInUpperCaseHexIsAccepted()
        {
            Assert.That(Verifier().Check(Legacy(), "$1$" + Md5(Password).ToUpperInvariant()).Accepted, Is.True);
        }

        [TestCase("$1$")]
        [TestCase("$1$5f4dcc3b5aa765d61d8327deb882cf9")]
        [TestCase("$1$5f4dcc3b5aa765d61d8327deb882cf990")]
        [TestCase("$1$5f4dcc3b5aa765d61d8327deb882cf9z")]
        public void AMalformedViewerFormIsRejected(string supplied)
        {
            Assert.That(Verifier().Check(Legacy(), supplied).Outcome, Is.EqualTo(PasswordOutcome.Rejected));
        }

        [Test]
        public void UnicodePasswordsAreHashedAsUtf8()
        {
            string unicode = "pässwörd 密码 \U0001F600";

            Assert.That(Verifier().Check(Legacy(unicode), unicode).Accepted, Is.True);
            Assert.That(Verifier().Check(Legacy(unicode), AsViewerSends(unicode)).Accepted, Is.True);
            Assert.That(Verifier().Check(Legacy(unicode), "passwörd").Accepted, Is.False);
        }

        [Test]
        public void SpacesAroundAPasswordCount()
        {
            Assert.That(Verifier().Check(Legacy(" spaced "), " spaced ").Accepted, Is.True);
            Assert.That(Verifier().Check(Legacy(" spaced "), "spaced").Accepted, Is.False);
            Assert.That(Verifier().Check(Legacy("spaced"), " spaced").Accepted, Is.False);
            Assert.That(Verifier().Check(Legacy("spaced"), "spaced ").Accepted, Is.False);
        }

        [Test]
        public void TheEmptyPasswordIsAPasswordLikeAnyOther()
        {
            // Existing behaviour, pinned: an account made with an empty password verifies with one, and no other account does.
            Assert.That(Verifier().Check(Legacy(""), "").Accepted, Is.True);
            Assert.That(Verifier().Check(Legacy(Password), "").Accepted, Is.False);
            Assert.That(Verifier().Check(Legacy(Password), null).Accepted, Is.False);
        }

        // ---- blocked accounts ----

        [Test]
        public void NoPassIsBlockedWhateverIsSent()
        {
            UserProfileData profile = Legacy();
            profile.PasswordHash = "NoPass";

            Assert.That(Verifier().Check(profile, AsViewerSends(Password)).Outcome, Is.EqualTo(PasswordOutcome.Blocked));
            Assert.That(Verifier().Check(profile, "$1$NoPass").Outcome, Is.EqualTo(PasswordOutcome.Blocked));
            Assert.That(Verifier().Check(profile, "NoPass").Outcome, Is.EqualTo(PasswordOutcome.Blocked));
        }

        [Test]
        public void ASaltEqualToTheEmailBlocksEvenTheRightPassword()
        {
            UserProfileData profile = Legacy(salt: "test@example.org");
            profile.PasswordHash = Md5(Md5(Password) + ":test@example.org");   // as if the hash matched

            Assert.That(Verifier().Check(profile, AsViewerSends(Password)).Outcome, Is.EqualTo(PasswordOutcome.Blocked));
        }

        [Test]
        public void ASaltEqualToTheEmailBlocksAnUpgradedAccountToo()
        {
            PasswordVerifier verifier = Verifier();
            UserProfileData profile = Upgraded(verifier);
            Assert.That(verifier.Check(profile, Password).Accepted, Is.True);

            profile.PasswordSalt = profile.Email;   // the website's "Block Account"

            Assert.That(verifier.Check(profile, Password).Outcome, Is.EqualTo(PasswordOutcome.Blocked));

            profile.PasswordSalt = "";              // "Unblock"
            Assert.That(verifier.Check(profile, Password).Accepted, Is.True);
        }

        [Test]
        public void AnEmptySaltEqualToAnEmptyEmailIsNotBlocked()
        {
            UserProfileData profile = Legacy();
            profile.Email = "";
            Assert.That(Verifier().Check(profile, Password).Accepted, Is.True);

            profile.Email = null;
            Assert.That(Verifier().Check(profile, Password).Accepted, Is.True);
        }

        [Test]
        public void ABlockedAccountStillSpendsTheTimeOfACheck()
        {
            PasswordVerifier verifier = Verifier();
            UserProfileData profile = Legacy();
            profile.PasswordHash = "NoPass";
            long before = verifier.Hasher.Computations;

            verifier.Check(profile, Password);

            Assert.That(verifier.Hasher.Computations, Is.GreaterThan(before));
        }

        // ---- Argon2id rows ----

        [Test]
        public void AnArgon2idRowIsVerifiedAgainstItsHashOnly()
        {
            PasswordVerifier verifier = Verifier();
            UserProfileData profile = Upgraded(verifier);

            PasswordCheck check = verifier.Check(profile, AsViewerSends(Password));

            Assert.That(check.Accepted, Is.True);
            Assert.That(check.Action, Is.EqualTo(PasswordStorageAction.None));
            Assert.That(verifier.Check(profile, "wrong").Accepted, Is.False);
        }

        [Test]
        public void TheLegacyHashNoLongerWorksOnAnUpgradedRow()
        {
            PasswordVerifier verifier = Verifier();
            UserProfileData profile = Upgraded(verifier);

            // The hash the website would have stored for this password, whatever was in the column before the upgrade.
            Assert.That(verifier.Check(profile, "$1$" + Md5(Md5(Password) + ":")).Accepted, Is.False);
        }

        [Test]
        public void ThePlaceholderThePhcStringAndTheSecretAreNotCredentials()
        {
            PasswordVerifier verifier = Verifier();
            UserProfileData profile = Upgraded(verifier);

            Assert.That(verifier.Check(profile, "$1$" + profile.PasswordHash).Accepted, Is.False, "the placeholder");
            Assert.That(verifier.Check(profile, profile.PasswordHash).Accepted, Is.False, "the placeholder as plain text");
            Assert.That(verifier.Check(profile, profile.PasswordHash2).Accepted, Is.False, "the Argon2id string");
            Assert.That(verifier.Check(profile, "$1$" + profile.PasswordHash2).Accepted, Is.False);
        }

        [Test]
        public void ARowWhosePasswordHashDiffersFromTheMarkerIsLegacyAgain()
        {
            // A website wrote a new hash after the upgrade (ConfirmReset): the Argon2id hash is stale and must not be consulted.
            PasswordVerifier verifier = Verifier();
            UserProfileData profile = Upgraded(verifier, "the old password");
            profile.PasswordHash = Md5(Md5("the new password") + ":");
            profile.PasswordSalt = "";

            PasswordCheck fresh = verifier.Check(profile, "the new password");
            PasswordCheck stale = verifier.Check(profile, "the old password");

            Assert.That(fresh.Accepted, Is.True);
            Assert.That(fresh.Action, Is.EqualTo(PasswordStorageAction.UpgradeLegacy), "and it upgrades again, discarding the stale hash");
            Assert.That(stale.Accepted, Is.False, "never two passwords valid");
        }

        [Test]
        public void AnArgon2idHashWithoutAMatchingMarkerIsNotUsed()
        {
            PasswordVerifier verifier = Verifier();
            UserProfileData profile = Upgraded(verifier);
            profile.PasswordMarker = null;

            Assert.That(verifier.Check(profile, Password).Accepted, Is.False);
        }

        [Test]
        public void AnUnknownSchemeIsRejected()
        {
            PasswordVerifier verifier = Verifier();
            UserProfileData profile = Upgraded(verifier);

            profile.PasswordScheme = 2;
            Assert.That(verifier.Check(profile, Password).Accepted, Is.False);

            profile.PasswordScheme = null;
            Assert.That(verifier.Check(profile, Password).Accepted, Is.False);
        }

        [Test]
        public void ADamagedArgon2idStringIsAFailedLogin()
        {
            PasswordVerifier verifier = Verifier();
            UserProfileData profile = Upgraded(verifier);
            profile.PasswordHash2 = "$argon2id$v=19$m=1,t=1,p=1$garbage$garbage";

            Assert.That(verifier.Check(profile, Password).Outcome, Is.EqualTo(PasswordOutcome.Rejected));
        }

        [Test]
        public void ParametersBelowTheConfiguredOnesAskForARehash()
        {
            PasswordVerifier low = new PasswordVerifier(new Argon2idHasher(Cheap(memoryKib: 256, iterations: 1)));
            UserProfileData profile = Upgraded(low);
            PasswordVerifier high = new PasswordVerifier(new Argon2idHasher(Cheap(memoryKib: 512, iterations: 2)));

            PasswordCheck check = high.Check(profile, Password);

            Assert.That(check.Accepted, Is.True);
            Assert.That(check.Action, Is.EqualTo(PasswordStorageAction.Rehash));
            Assert.That(check.ExpectedPhc, Is.EqualTo(profile.PasswordHash2));
            Assert.That(check.NewPhc, Does.StartWith("$argon2id$v=19$m=512,t=2,p=1$"));
            Assert.That(high.Hasher.Verify(Md5(Password), check.NewPhc), Is.True);
        }

        [Test]
        public void ParametersAtOrAboveTheConfiguredOnesAskForNothing()
        {
            PasswordVerifier high = new PasswordVerifier(new Argon2idHasher(Cheap(memoryKib: 512, iterations: 2)));
            UserProfileData profile = Upgraded(high);

            Assert.That(Verifier().Check(profile, Password).Action, Is.EqualTo(PasswordStorageAction.None));
            Assert.That(high.Check(profile, Password).Action, Is.EqualTo(PasswordStorageAction.None));
        }

        // ---- legacy_password_hashes = deny ----

        [Test]
        public void DenyRefusesALegacyRowWhoseOwnerKnowsThePassword()
        {
            PasswordCheck check = Verifier(allowLegacy: false).Check(Legacy(), AsViewerSends(Password));

            Assert.That(check.Outcome, Is.EqualTo(PasswordOutcome.LegacyDenied));
            Assert.That(check.Action, Is.EqualTo(PasswordStorageAction.None));
        }

        [Test]
        public void DenyCostsARightPasswordTheSameOneComputationAsAWrongOne()
        {
            PasswordVerifier verifier = Verifier(allowLegacy: false);
            verifier.CheckUnknownAccount();    // makes the dummy hash

            long before = verifier.Hasher.Computations;
            Assert.That(verifier.Check(Legacy(), AsViewerSends(Password)).Outcome, Is.EqualTo(PasswordOutcome.LegacyDenied));
            long right = verifier.Hasher.Computations - before;
            before = verifier.Hasher.Computations;
            Assert.That(verifier.Check(Legacy(), "wrong").Outcome, Is.EqualTo(PasswordOutcome.Rejected));
            long wrong = verifier.Hasher.Computations - before;

            Assert.That((right, wrong), Is.EqualTo((1L, 1L)), "a visitor who times the answer cannot tell the right password of a legacy account from a wrong one (review L7 of item C6)");
        }

        [Test]
        public void DenyGivesAWrongPasswordTheOrdinaryAnswerSoNothingIsRevealed()
        {
            Assert.That(Verifier(allowLegacy: false).Check(Legacy(), "wrong").Outcome, Is.EqualTo(PasswordOutcome.Rejected));
        }

        [Test]
        public void DenyDoesNotAffectAnUpgradedAccount()
        {
            PasswordVerifier verifier = Verifier(allowLegacy: false);

            Assert.That(verifier.Check(Upgraded(verifier), Password).Accepted, Is.True);
        }

        // ---- unknown accounts, null input ----

        [Test]
        public void AnUnknownAccountRunsTheDummyHash()
        {
            PasswordVerifier verifier = Verifier();

            verifier.CheckUnknownAccount();
            long first = verifier.Hasher.Computations;
            PasswordCheck check = verifier.CheckUnknownAccount();

            Assert.That(check.Outcome, Is.EqualTo(PasswordOutcome.Rejected));
            Assert.That(verifier.Hasher.Computations - first, Is.EqualTo(1), "one Argon2id computation, as a real verification costs");
        }

        [Test]
        public void EveryFailedCheckCostsOneArgon2idComputation()
        {
            // So the time of a failed login does not say whether the name exists or which state the account is in.
            PasswordVerifier verifier = Verifier();
            UserProfileData legacy = Legacy();
            UserProfileData upgraded = Upgraded(verifier);
            verifier.CheckUnknownAccount();    // makes the dummy hash

            void Costs(string what, UserProfileData profile, string supplied)
            {
                long before = verifier.Hasher.Computations;
                Assert.That(verifier.Check(profile, supplied).Accepted, Is.False, what);
                Assert.That(verifier.Hasher.Computations - before, Is.EqualTo(1), what);
            }

            Costs("wrong password, legacy account", legacy, "wrong");
            Costs("wrong password, upgraded account", upgraded, "wrong");
            Costs("malformed viewer form, legacy account", legacy, "$1$zz");
            Costs("malformed viewer form, upgraded account", upgraded, "$1$zz");
        }

        [Test]
        public void IsBlockedIsTheTwoWebsiteMarkers()
        {
            UserProfileData profile = Legacy();
            Assert.That(PasswordVerifier.IsBlocked(profile), Is.False);
            profile.PasswordSalt = profile.Email;
            Assert.That(PasswordVerifier.IsBlocked(profile), Is.True);
            profile.PasswordSalt = profile.Email.ToUpperInvariant();
            Assert.That(PasswordVerifier.IsBlocked(profile), Is.False, "compared exactly, as the stats query does");
            profile.PasswordSalt = "";
            profile.PasswordHash = "NoPass";
            Assert.That(PasswordVerifier.IsBlocked(profile), Is.True);
        }

        [Test]
        public void ANullProfileOrHashIsRejected()
        {
            Assert.That(Verifier().Check(null, Password).Accepted, Is.False);
            Assert.That(Verifier().Check(new UserProfileData(), Password).Accepted, Is.False);
        }

        [Test]
        public void ThePlaceholderIsRandomHex()
        {
            string a = PasswordVerifier.NewPlaceholder();
            string b = PasswordVerifier.NewPlaceholder();

            Assert.That(a, Has.Length.EqualTo(32).And.Match("^[0-9a-f]{32}$"));
            Assert.That(a, Is.Not.EqualTo(b));
        }

        [Test]
        public void SettingsReadFromTheSecuritySection()
        {
            Halcyon.Configuration.IConfigSource source = new Halcyon.Configuration.ConfigSource();
            Halcyon.Configuration.IConfig section = source.AddConfig("Security");
            section.Set("argon2_memory_kib", 4096);
            section.Set("argon2_iterations", 3);
            section.Set("argon2_parallelism", 2);
            section.Set("argon2_max_concurrent", 3);
            section.Set("legacy_password_hashes", "deny");

            Argon2Settings settings = Argon2Settings.From(source.Configs["Security"]);

            Assert.That(settings.MemoryKib, Is.EqualTo(4096));
            Assert.That(settings.Iterations, Is.EqualTo(3));
            Assert.That(settings.Parallelism, Is.EqualTo(2));
            Assert.That(settings.MaxConcurrent, Is.EqualTo(3));
            Assert.That(settings.AllowLegacyHashes, Is.False);
        }

        [Test]
        public void MissingSettingsAreTheDefaultsAndBadOnesAreRefused()
        {
            Argon2Settings defaults = Argon2Settings.From(null);
            Assert.That(defaults.MemoryKib, Is.EqualTo(19456));
            Assert.That(defaults.Iterations, Is.EqualTo(2));
            Assert.That(defaults.Parallelism, Is.EqualTo(1));
            Assert.That(defaults.AllowLegacyHashes, Is.True);
            Assert.That(defaults.MaxConcurrent, Is.EqualTo(Environment.ProcessorCount));

            Halcyon.Configuration.IConfigSource source = new Halcyon.Configuration.ConfigSource();
            source.AddConfig("Security").Set("legacy_password_hashes", "maybe");
            Assert.Throws<ArgumentException>(() => Argon2Settings.From(source.Configs["Security"]));
        }
    }
}
