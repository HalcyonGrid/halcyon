using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.GridInit;
using NUnit.Framework;

namespace Halcyon.GridInit.Tests
{
    [TestFixture]
    public class SecretsTests
    {
        [Test]
        public void AGeneratedSecretIs43CharactersOfUrlSafeBase64FromTheGeneratorGiven()
        {
            int asked = 0;
            SecretGenerator generator = new SecretGenerator(n => { asked = n; return Enumerable.Range(0, n).Select(i => (byte)(255 - i)).ToArray(); });

            string secret = generator.Next();

            Assert.That(asked, Is.EqualTo(32), "256 bits");
            Assert.That(secret, Has.Length.EqualTo(43));
            Assert.That(secret, Does.Match("^[A-Za-z0-9_-]{43}$"));
        }

        [Test]
        public void TheDefaultGeneratorIsNotRepeatableAndPassesTheServicesTokenBar()
        {
            SecretGenerator generator = new SecretGenerator();
            HashSet<string> seen = new HashSet<string>();
            for (int i = 0; i < 200; i++)
            {
                string s = generator.Next();
                Assert.That(seen.Add(s), Is.True);
                Assert.That(s.Length, Is.GreaterThanOrEqualTo(24));
                Assert.That(s.Distinct().Count(), Is.GreaterThan(1));
                Assert.That(GridAnswers.IsSafeSecret(s), Is.True);
            }
        }

        [Test]
        public void EveryNeededSecretIsGeneratedExceptTheOnesTheOperatorGives()
        {
            GridAnswers a = Answers.Make();
            List<string> problems = new List<string>();

            SecretSet set = SecretSet.Resolve(a, new Dictionary<string, string>(), new SecretGenerator(), problems);

            Assert.That(problems, Is.Empty);
            Assert.That(set.Generated, Is.EquivalentTo(new[] { SecretNames.GridKey, SecretNames.DatabasePassword, SecretNames.ApertureToken, SecretNames.InventoryToken, SecretNames.OfflineToken, SecretNames.PagesToken, SecretNames.AccountServiceToken, SecretNames.TwoFactorKey }));
            Assert.That(set.Supplied, Is.EquivalentTo(new[] { SecretNames.WhipPassword }));
            Assert.That(set.All.Values.Distinct().Count(), Is.EqualTo(set.All.Count), "no two secrets are alike");
        }

        [Test]
        public void TheTwoFactorKeyIs32RandomBytesAs64HexadecimalCharactersFromTheGeneratorsOwnRandom()
        {
            byte[] bytes = Enumerable.Range(10, 32).Select(i => (byte)i).ToArray();
            GridAnswers a = Answers.Make();
            List<string> problems = new List<string>();

            SecretSet set = SecretSet.Resolve(a, new Dictionary<string, string>(), new SecretGenerator(_ => bytes), problems);

            Assert.That(problems, Is.Empty);
            Assert.That(set[SecretNames.TwoFactorKey], Is.EqualTo(Convert.ToHexStringLower(bytes)), "what the user server's [TwoFactor] secret key reads: 64 hexadecimal characters");
            Assert.That(GridAnswers.IsSafeSecret(set[SecretNames.TwoFactorKey]), Is.True);
            Assert.That(new SecretGenerator().NextHexKey(), Has.Length.EqualTo(64).And.Matches("^[0-9a-f]{64}$"));
        }

        [Test]
        public void AnExistingTwoFactorKeyIsNeverChangedByARun()
        {
            string key = new string('a', 64);
            GridAnswers a = Answers.Make();
            List<string> problems = new List<string>();

            SecretSet set = SecretSet.Resolve(a, new Dictionary<string, string> { [SecretNames.TwoFactorKey] = key }, new SecretGenerator(), problems);

            Assert.That(set[SecretNames.TwoFactorKey], Is.EqualTo(key), "a key that sealed rows is not made again: those rows would be unreadable");
            Assert.That(set.Kept, Does.Contain(SecretNames.TwoFactorKey));
        }

        [Test]
        public void ExistingSecretsAreKeptAndNewOnesAreAdded()
        {
            GridAnswers a = Answers.Make(("emit", "compose"), ("shared-store", "compose"));
            Dictionary<string, string> stored = new Dictionary<string, string> { [SecretNames.GridKey] = "kept-grid-key-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", [SecretNames.WhipPassword] = "whip-password-1" };
            List<string> problems = new List<string>();

            SecretSet set = SecretSet.Resolve(a, stored, new SecretGenerator(), problems);

            Assert.That(problems, Is.Empty);
            Assert.That(set[SecretNames.GridKey], Is.EqualTo("kept-grid-key-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"));
            Assert.That(set.Kept, Is.EquivalentTo(new[] { SecretNames.GridKey, SecretNames.WhipPassword }));
            Assert.That(set.Generated, Does.Contain(SecretNames.SharedStorePassword));
            Assert.That(set.Generated, Does.Not.Contain(SecretNames.GridKey));
        }

        [Test]
        public void ASuppliedSecretThatDiffersFromTheFileIsAProblemAndTheFileWins()
        {
            GridAnswers a = Answers.Make();
            Dictionary<string, string> stored = new Dictionary<string, string> { [SecretNames.WhipPassword] = "the-stored-password" };
            List<string> problems = new List<string>();

            SecretSet set = SecretSet.Resolve(a, stored, new SecretGenerator(), problems);

            Assert.That(problems, Has.Count.EqualTo(1));
            Assert.That(problems[0], Does.Contain("never rewrites a secret").And.Contain("WHIP_PASSWORD"));
            Assert.That(problems[0], Does.Not.Contain("the-stored-password").And.Not.Contain("whip-password-1"));
            Assert.That(set[SecretNames.WhipPassword], Is.EqualTo("the-stored-password"));
        }

        [Test]
        public void ARequiredSecretThatIsNeitherGivenNorStoredIsAProblem()
        {
            GridAnswers a = GridAnswers.From(Answers.Good(), new SecretInputs());
            List<string> problems = new List<string>();

            SecretSet.Resolve(a, new Dictionary<string, string>(), new SecretGenerator(), problems);

            Assert.That(problems, Has.Count.EqualTo(1));
            Assert.That(problems[0], Does.Contain("asset server's password is required"));
        }

        [Test]
        public void ALimitedPasswordTheOperatorGivesIsUsedNotGenerated()
        {
            SecretInputs secrets = Answers.GoodSecrets();
            secrets.LimitedUserPassword = "chosen-password-1";
            GridAnswers a = GridAnswers.From(Answers.Good(), secrets);

            SecretSet set = SecretSet.Resolve(a, new Dictionary<string, string>(), new SecretGenerator(), new List<string>());

            Assert.That(set[SecretNames.DatabasePassword], Is.EqualTo("chosen-password-1"));
            Assert.That(set.Generated, Does.Not.Contain(SecretNames.DatabasePassword));
        }

        [Test]
        public void TheBridgeAddsItsSecretsAndTheComponentSecretIsGenerated()
        {
            AnswerSet answers = Answers.Good(("im-bridge", "true"), ("xmpp-domain", "im.example.org"), ("xmpp-server-host", "xmpp.internal"),
                ("xmpp-admin-api-url", "http://xmpp.internal:5281"), ("xmpp-admin-user", "invites@im.example.org"));
            GridAnswers a = GridAnswers.From(answers, new SecretInputs { WhipPassword = "whip-password-1", XmppAdminPassword = "xmpp-password-1" });

            SecretSet set = SecretSet.Resolve(a, new Dictionary<string, string>(), new SecretGenerator(), new List<string>());

            Assert.That(set.Generated, Does.Contain(SecretNames.XmppComponentSecret).And.Contain(SecretNames.ImBridgeToken).And.Contain(SecretNames.OfflineHookSecret));
            Assert.That(set.Supplied, Does.Contain(SecretNames.XmppAdminPassword));
        }

        [Test]
        public void AnEnvironmentFileRoundTripsAndRefusesWhatItCannotWriteSafely()
        {
            string text = EnvFile.Render("a header\nsecond line", new[]
            {
                new KeyValuePair<string, string>("A_B", "value"),
                new KeyValuePair<string, string>("CONN", "Server=db;Port=3306;User ID=halcyon;Password=abc-_;Pooling=True;"),
            });

            Dictionary<string, string> back = EnvFile.Parse(text);

            Assert.That(text, Does.StartWith("# a header\n# second line\n"));
            Assert.That(back["A_B"], Is.EqualTo("value"));
            Assert.That(back["CONN"], Is.EqualTo("Server=db;Port=3306;User ID=halcyon;Password=abc-_;Pooling=True;"));

            Assert.Throws<ArgumentException>(() => EnvFile.Render("h", new[] { new KeyValuePair<string, string>("X", "has $dollar") }));
            Assert.Throws<ArgumentException>(() => EnvFile.Render("h", new[] { new KeyValuePair<string, string>("X", "has \"quote\"") }));
            Assert.Throws<ArgumentException>(() => EnvFile.Render("h", new[] { new KeyValuePair<string, string>("X", "two\nlines") }));
            Assert.Throws<ArgumentException>(() => EnvFile.Render("h", new[] { new KeyValuePair<string, string>("1BAD", "v") }));
            Assert.Throws<ArgumentException>(() => EnvFile.Render("h", new[] { new KeyValuePair<string, string>("X", "") }));
        }
    }
}
