using System;
using Halcyon.Configuration;
using Halcyon.Framework;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// Handoff brief 64 stage a: the grid key is the grid's root secret, and the literal <c>null</c> was both its default and a value nothing refused. A process that is given
    /// no key, an empty one or <c>null</c> does not start, unless <c>allow_insecure_grid_key</c> says the operator means it, and then it says so once.
    /// </summary>
    [TestFixture]
    public class GridKeySettingsTests
    {
        private static IConfigSource Source(string network)
        {
            return TomlConfigSource.Parse("[Network]\n" + network, "test");
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("   ")]
        [TestCase("null")]
        [TestCase("NULL")]
        [TestCase(" Null ")]
        public void ADefaultKeyIsRecognised(string key)
        {
            Assert.That(GridKeySettings.IsDefault(key), Is.True);
        }

        [TestCase("12charKeyCod")]
        [TestCase("halcyon-test-grid-key")]
        [TestCase("nullable")]
        [TestCase("0123456789abcdef0123456789abcdef")]
        public void ARealKeyIsNotADefault(string key)
        {
            Assert.That(GridKeySettings.IsDefault(key), Is.False);
        }

        [Test]
        public void ARegionWithBothKeysSetStartsWithNothingSaid()
        {
            GridKeyCheck check = GridKeySettings.CheckRegion(Source("grid_send_key = \"abcdef0123456789\"\ngrid_recv_key = \"fedcba9876543210\"\n"));

            Assert.That(check.Problem, Is.Null);
            Assert.That(check.Warning, Is.Null);
        }

        [Test]
        public void ARegionWithNoKeysDoesNotStartAndTheMessageNamesTheSettingsAndTheFix()
        {
            GridKeyCheck check = GridKeySettings.CheckRegion(Source("http_listener_port = 9000\n"));

            Assert.That(check.Problem, Is.Not.Null);
            Assert.That(check.Problem, Does.Contain("[Network] grid_send_key"));
            Assert.That(check.Problem, Does.Contain("[Network] grid_recv_key"));
            Assert.That(check.Problem, Does.Contain("openssl rand -hex 32"));
            Assert.That(check.Problem, Does.Contain("halcyon-admin grid init"));
            Assert.That(check.Problem, Does.Contain("allow_insecure_grid_key"));
        }

        [Test]
        public void ARegionWithTheLiteralNullDoesNotStart()
        {
            GridKeyCheck check = GridKeySettings.CheckRegion(Source("grid_send_key = \"null\"\ngrid_recv_key = \"null\"\n"));

            Assert.That(check.Problem, Is.Not.Null);
            Assert.That(check.Problem, Does.Contain("grid_send_key"));
            Assert.That(check.Problem, Does.Contain("grid_recv_key"));
        }

        [Test]
        public void TheSendAndTheReceiveKeyAreCheckedSeparately()
        {
            GridKeyCheck onlySend = GridKeySettings.CheckRegion(Source("grid_send_key = \"abc123\"\ngrid_recv_key = \"null\"\n"));
            GridKeyCheck onlyRecv = GridKeySettings.CheckRegion(Source("grid_send_key = \"null\"\ngrid_recv_key = \"abc123\"\n"));

            Assert.That(onlySend.Problem, Does.Contain("grid_recv_key"));
            Assert.That(onlySend.Problem, Does.Not.Contain("grid_send_key"));
            Assert.That(onlyRecv.Problem, Does.Contain("grid_send_key"));
            Assert.That(onlyRecv.Problem, Does.Not.Contain("grid_recv_key"));
        }

        [Test]
        public void TheMessageNeverQuotesAKeyValue()
        {
            GridKeyCheck check = GridKeySettings.CheckRegion(Source("grid_send_key = \"S3cretSendValue\"\ngrid_recv_key = \"null\"\n"));

            Assert.That(check.Problem, Does.Not.Contain("S3cretSendValue"));
        }

        [Test]
        public void TheOptInLetsTheLiteralNullStartWithExactlyOneWarning()
        {
            GridKeyCheck check = GridKeySettings.CheckRegion(Source("allow_insecure_grid_key = true\ngrid_send_key = \"null\"\ngrid_recv_key = \"null\"\n"));

            Assert.That(check.Problem, Is.Null);
            Assert.That(check.Warning, Is.Not.Null);
            Assert.That(check.Warning, Does.Contain("allow_insecure_grid_key"));
            Assert.That(check.Warning, Does.Contain("log in as any avatar"));
        }

        [Test]
        public void TheOptInWithRealKeysSaysNothing()
        {
            GridKeyCheck check = GridKeySettings.CheckRegion(Source("allow_insecure_grid_key = true\ngrid_send_key = \"abcdef0123456789\"\ngrid_recv_key = \"fedcba9876543210\"\n"));

            Assert.That(check.Problem, Is.Null);
            Assert.That(check.Warning, Is.Null, "nothing is insecure, so nothing is warned");
        }

        [Test]
        public void TheOptInIsOffByDefaultAndOnlyTrueTurnsItOn()
        {
            Assert.That(GridKeySettings.CheckRegion(Source("allow_insecure_grid_key = false\ngrid_send_key = \"null\"\ngrid_recv_key = \"null\"\n")).Problem, Is.Not.Null);
            Assert.That(GridKeySettings.CheckRegion(Source("grid_send_key = \"null\"\ngrid_recv_key = \"null\"\n")).Problem, Is.Not.Null);
        }

        [Test]
        public void AKeyThatIsNotSetAtAllIsRefusedEvenWithTheOptIn()
        {
            // The opt-in is for a deliberate "null" (a throwaway grid): a key that was never written is a mistake, and an empty key would make the interregion header ":".
            GridKeyCheck check = GridKeySettings.CheckRegion(Source("allow_insecure_grid_key = true\ngrid_send_key = \"\"\ngrid_recv_key = \"null\"\n"));

            Assert.That(check.Problem, Does.Contain("grid_send_key"));
            Assert.That(check.Problem, Does.Contain("not set"));
        }

        [Test]
        public void AServerKeyListIsCheckedWithItsOwnNamesAndOptIn()
        {
            GridKeyCheck check = GridKeySettings.Check("GridServer_Config.xml", false, true,
                ("sim_send_key", "abc"), ("sim_recv_key", "null"), ("asset_send_key", "abc"), ("asset_recv_key", ""));

            Assert.That(check.Problem, Does.Contain("sim_recv_key"));
            Assert.That(check.Problem, Does.Contain("asset_recv_key"));
            Assert.That(check.Problem, Does.Not.Contain("sim_send_key"));
            Assert.That(check.Problem, Does.Contain("GridServer_Config.xml"));
            Assert.That(check.Problem, Does.Contain("allow_insecure_grid_key=\"true\""));
        }

        [Test]
        public void AnUnresolvedEnvironmentReferenceInAServerFileIsRefused()
        {
            // The XML files expand $NAME; when the variable is not set the file's own text stays, a public string.
            GridKeyCheck check = GridKeySettings.Check("UserServer_Config.xml", false, true, ("grid_send_key", "$HALCYON_GRID_KEY"), ("grid_recv_key", "abc"));

            Assert.That(check.Problem, Does.Contain("grid_send_key"));
            Assert.That(check.Problem, Does.Contain("environment variable"));
        }

        [Test]
        public void AnUnresolvedReferenceIsRefusedEvenWithTheOptIn()
        {
            GridKeyCheck check = GridKeySettings.Check("UserServer_Config.xml", true, true, ("grid_send_key", "$HALCYON_GRID_KEY"));

            Assert.That(check.Problem, Is.Not.Null);
        }

        private const string Long = "abcdef0123456789abcdef";

        [Test]
        public void ARegionKeyThatStartsWithADollarSignIsRefusedBecauseTheRegionExpandsNoReferences()
        {
            // The region's Halcyon.toml and its HALCYON__NETWORK__* overlay do no $NAME expansion (the XML files of the grid, user and messaging servers do), so "$HALCYON_GRID_KEY" would be sent as the key, as written:
            // a public string, whatever the operator meant.
            GridKeyCheck check = GridKeySettings.CheckRegion(Source("grid_send_key = \"$HALCYON_GRID_KEY\"\ngrid_recv_key = \"" + Long + "\"\n"));

            Assert.That(check.Problem, Is.Not.Null);
            Assert.That(check.Problem, Does.Contain("[Network] grid_send_key"));
            Assert.That(check.Problem, Does.Not.Contain("grid_recv_key"));
            Assert.That(check.Problem, Does.Contain("does not expand"));
            Assert.That(check.Problem, Does.Contain("HALCYON__NETWORK__"));
            Assert.That(check.Problem, Does.Not.Contain("HALCYON_GRID_KEY"), "the value is never quoted");
        }

        [Test]
        public void ADollarSignedRegionKeyIsRefusedEvenWithTheOptIn()
        {
            GridKeyCheck check = GridKeySettings.CheckRegion(Source("allow_insecure_grid_key = true\ngrid_send_key = \"$abc\"\ngrid_recv_key = \"" + Long + "\"\n"));

            Assert.That(check.Problem, Is.Not.Null);
        }

        [Test]
        public void ADollarSignInsideARegionKeyIsJustACharacter()
        {
            GridKeyCheck check = GridKeySettings.CheckRegion(Source("grid_send_key = \"abc$defghijklmnopq\"\ngrid_recv_key = \"abcdef$0123456789abc\"\n"));

            Assert.That(check.Problem, Is.Null);
        }

        [Test]
        public void AKeyUnderSixteenCharactersStartsWithOneWarningThatNeverQuotesIt()
        {
            GridKeyCheck check = GridKeySettings.CheckRegion(Source("grid_send_key = \"Sh0rtKey123\"\ngrid_recv_key = \"" + Long + "\"\n"));

            Assert.That(check.Problem, Is.Null, "short is a warning, not a refusal");
            Assert.That(check.Warning, Is.Not.Null);
            Assert.That(check.Warning, Does.Contain("[Network] grid_send_key"));
            Assert.That(check.Warning, Does.Not.Contain("grid_recv_key"));
            Assert.That(check.Warning, Does.Contain("16"));
            Assert.That(check.Warning, Does.Contain("openssl rand -hex 32"));
            Assert.That(check.Warning, Does.Not.Contain("Sh0rtKey123"));
        }

        [TestCase("abcdef012345678", true)]
        [TestCase("abcdef0123456789", false)]
        [TestCase("halcyon-test-grid-key", false)]
        public void TheShortKeyLimitIsSixteenCharacters(string key, bool warns)
        {
            GridKeyCheck check = GridKeySettings.CheckRegion(Source("grid_send_key = \"" + key + "\"\ngrid_recv_key = \"" + key + "\"\n"));

            Assert.That(check.Problem, Is.Null);
            Assert.That(check.Warning != null, Is.EqualTo(warns));
        }

        [Test]
        public void AServersShortKeyWarnsToo()
        {
            GridKeyCheck check = GridKeySettings.Check("UserServer_Config.xml", false, true, ("grid_send_key", "short"), ("grid_recv_key", Long));

            Assert.That(check.Problem, Is.Null);
            Assert.That(check.Warning, Does.Contain("grid_send_key"));
            Assert.That(check.Warning, Does.Not.Contain("\"short\""));
        }

        [Test]
        public void AShortKeyAndTheInsecureOptInOnADefaultKeySayBothInOneWarning()
        {
            GridKeyCheck check = GridKeySettings.Check("UserServer_Config.xml", true, true, ("grid_send_key", "short"), ("grid_recv_key", "null"));

            Assert.That(check.Problem, Is.Null);
            Assert.That(check.Warning, Does.Contain("grid_send_key"));
            Assert.That(check.Warning, Does.Contain("allow_insecure_grid_key"));
        }
    }
}
