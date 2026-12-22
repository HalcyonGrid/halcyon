using System.Collections.Generic;
using System.Linq;
using Halcyon.GridInit;
using NUnit.Framework;

namespace Halcyon.GridInit.Tests
{
    [TestFixture]
    public class AnswersTests
    {
        [Test]
        public void TheDefaultsPlusTheRequiredAnswersAreUsable()
        {
            GridAnswers a = Answers.Make();

            Assert.That(a.Problems, Is.Empty);
            Assert.That(a.CoreSchema, Is.EqualTo("halcyon"));
            Assert.That(a.RdbSchema, Is.EqualTo("halcyon_rdb"));
            Assert.That(a.AdminFirstName, Is.EqualTo("Grid"));
            Assert.That(a.AdminLastName, Is.EqualTo("Owner"));
            Assert.That(a.RegionCount, Is.EqualTo(1));
            Assert.That(a.RegionName(0), Is.EqualTo("halcyon Region 1"));
            Assert.That(a.EmitCompose || a.EmitSystemd, Is.False, "no deployment unless one is asked for");
        }

        [TestCase("admin-name", null, "--admin-name is required")]
        [TestCase("whip-host", null, "--whip-host is required")]
        [TestCase("admin-name", "OnlyOne", "--admin-name must be")]
        [TestCase("admin-name", "A:B C", "--admin-name must be")]
        [TestCase("schema", "bad name", "--schema must be")]
        [TestCase("schema", "halcyon_rdb", "must differ")]
        [TestCase("limited-user", "x'; DROP USER 'root", "--limited-user must be")]
        [TestCase("limited-user", "root", "must not be the database administrator")]
        [TestCase("limited-user-host", "%' OR '1", "--limited-user-host must be")]
        [TestCase("database-host", "host name", "--database-host must be")]
        [TestCase("database-port", "0", "--database-port must be")]
        [TestCase("database-port", "70000", "--database-port must be")]
        [TestCase("regions", "0", "--regions must be")]
        [TestCase("regions", "65", "--regions must be")]
        [TestCase("region-base-port", "8002", "a port the grid's own processes use")]
        [TestCase("region-base-port", "80", "--region-base-port must be")]
        [TestCase("website-url", "ftp://example.org", "--website-url must be")]
        [TestCase("website-url", "https://user:pw@example.org", "--website-url must be")]
        [TestCase("emit", "helm", "--emit helm is not built")]
        [TestCase("emit", "docker", "--emit takes")]
        [TestCase("shared-store", "compose", "--shared-store compose adds a service")]
        [TestCase("emit", "compose", "--image-tag is required with --emit compose")]
        [TestCase("shared-store", "not a store", "--shared-store is none")]
        [TestCase("metrics", "compose", "--metrics compose adds services")]
        [TestCase("metrics", "ftp://x", "--metrics is none")]
        [TestCase("image-tag", "bad tag", "--image-tag must be")]
        [TestCase("output", "/srv/my grid", "--output must be a path of letters")]
        [TestCase("output", "/srv/grid$(id)", "--output must be a path of letters")]
        [TestCase("output", "/srv/grid;rm -rf /", "--output must be a path of letters")]
        [TestCase("output", "/srv/100%grid", "--output must be a path of letters")]
        [TestCase("output", "/srv/gr\"id", "--output must be a path of letters")]
        [TestCase("output", "/srv/gr'id", "--output must be a path of letters")]
        [TestCase("output", "/srv/gr\nid", "--output must be a path of letters")]
        [TestCase("install-dir", "relative/dir", "--install-dir must be")]
        public void AWrongAnswerIsNamedAndNothingIsAssumed(string option, string value, string problem)
        {
            AnswerSet set = value == null ? Answers.Without(option) : Answers.Good((option, value));

            GridAnswers a = GridAnswers.From(set, Answers.GoodSecrets());

            Assert.That(a.Problems, Has.Some.Contains(problem), string.Join("\n", a.Problems));
        }

        [Test]
        public void RegionsThatRunPastThePortRangeAreRefused()
        {
            GridAnswers a = Answers.Make(("region-base-port", "65535"), ("regions", "2"));

            Assert.That(a.Problems, Has.Some.Contains("run past port 65535"));
        }

        [Test]
        public void TheLimitedAccountsHostIsThisMachineWhenEverythingIsAndAnyHostOtherwiseAndAnExplicitOneWins()
        {
            Assert.That(Answers.Make().LimitedUserHost, Is.EqualTo("127.0.0.1"), "database, services and processes all on this machine");
            Assert.That(Answers.Make(("database-host", "db.example.org")).LimitedUserHost, Is.EqualTo("%"));
            Assert.That(Answers.Make(("services-database-host", "db.internal")).LimitedUserHost, Is.EqualTo("%"), "the Compose path: containers connect from the Docker network");
            Assert.That(Answers.Make(("services-address", "10.0.0.5")).LimitedUserHost, Is.EqualTo("%"));
            Assert.That(Answers.Make(("limited-user-host", "10.0.0.%")).LimitedUserHost, Is.EqualTo("10.0.0.%"));
        }

        [Test]
        public void ThisBuildIsNotAReleaseSoItHasNoDefaultImageTagAndTheComposeProjectNeedsOne()
        {
            Assert.That(GridAnswers.IsReleaseBuild, Is.False, "only the release workflow sets -p:HalcyonRelease=true");
            Assert.That(GridAnswers.DefaultImageTag, Is.Null);
            Assert.That(Answers.Make(("emit", "systemd")).Problems, Is.Empty, "units have no image");
            Assert.That(Answers.Make(("emit", "compose"), ("image-tag", "1.2.3")).Problems.Where(p => p.Contains("image-tag")), Is.Empty);
        }

        [Test]
        public void HelmIsRefusedAndSaysWhatItWaitsFor()
        {
            GridAnswers a = Answers.Make(("emit", "helm"));

            Assert.That(a.Problems, Has.Some.Contains("needs a Helm chart"));
            Assert.That(a.EmitCompose, Is.False);
        }

        [Test]
        public void ComposeAndSystemdMayBeAskedForTogether()
        {
            GridAnswers a = Answers.Make(("emit", "compose,systemd"), ("image-tag", "1.0.0"), ("shared-store", "compose"), ("metrics", "compose"));

            Assert.That(a.Problems, Is.Empty);
            Assert.That(a.EmitCompose && a.EmitSystemd, Is.True);
            Assert.That(a.SharedStore, Is.EqualTo(SharedStoreKind.Compose));
            Assert.That(a.Metrics, Is.EqualTo(MetricsKind.Compose));
        }

        [Test]
        public void AnExternalStoreAndAnExternalReceiverAreAddresses()
        {
            GridAnswers a = Answers.Make(("shared-store", "valkey.internal:6379"), ("metrics", "http://otel.internal:4318"));

            Assert.That(a.Problems, Is.Empty);
            Assert.That(a.SharedStore, Is.EqualTo(SharedStoreKind.External));
            Assert.That(a.SharedStoreAddress, Is.EqualTo("valkey.internal:6379"));
            Assert.That(a.MetricsEndpoint, Is.EqualTo("http://otel.internal:4318"));
        }

        [Test]
        public void TheBridgeNeedsItsXmppAnswersAndSaysWhichIsMissing()
        {
            GridAnswers none = Answers.Make(("im-bridge", "true"));
            Assert.That(none.Problems, Has.Some.Contains("--xmpp-domain"));
            Assert.That(none.Problems, Has.Some.Contains("--xmpp-server-host"));
            Assert.That(none.Problems, Has.Some.Contains("--xmpp-admin-api-url"));
            Assert.That(none.Problems, Has.Some.Contains("--xmpp-admin-user"));

            AnswerSet set = Answers.Good(("im-bridge", "true"), ("xmpp-domain", "im.example.org"), ("xmpp-server-host", "xmpp.internal"),
                ("xmpp-admin-api-url", "http://xmpp.internal:5281"), ("xmpp-admin-user", "invites@im.example.org"));
            GridAnswers ok = GridAnswers.From(set, new SecretInputs { WhipPassword = "whip-password-1", XmppAdminPassword = "xmpp-password-1" });
            Assert.That(ok.Problems, Is.Empty, string.Join("\n", ok.Problems));
            Assert.That(ok.ImBridge, Is.True);
        }

        [TestCase("a@b")]
        [TestCase("a/b")]
        [TestCase("a:b")]
        [TestCase("a%40b")]
        [TestCase("a?b")]
        [TestCase("a#b")]
        public void AWhipPasswordThatWouldBreakTheUrlIsRefusedAndNeverQuoted(string password)
        {
            SecretInputs secrets = Answers.GoodSecrets();
            secrets.WhipPassword = password;

            GridAnswers a = GridAnswers.From(Answers.Good(), secrets);

            Assert.That(a.Problems, Has.Some.Contains("whip:// URL"));
            Assert.That(string.Join("\n", a.Problems), Does.Not.Contain(password));
        }

        [Test]
        public void ASecretWithACharacterThatCannotBeWrittenSafelyIsRefusedWithoutSayingIt()
        {
            SecretInputs secrets = Answers.GoodSecrets();
            secrets.WhipPassword = "has space and $dollar";
            secrets.LimitedUserPassword = "quote'inside";

            GridAnswers a = GridAnswers.From(Answers.Good(), secrets);

            Assert.That(a.Problems, Has.Some.Contains("asset server's password"));
            Assert.That(a.Problems, Has.Some.Contains("limited account's password"));
            Assert.That(string.Join("\n", a.Problems), Does.Not.Contain("dollar").And.Not.Contain("quote'inside"));
        }

        [Test]
        public void TheLaterSourceWins_FlagsOverEnvironmentOverFileOverDefaults()
        {
            AnswerSet set = AnswerSet.WithDefaults();
            Assert.That(set.LayFile("grid-nick = \"fromfile\"\ngrid-name = \"File Grid\"\nregions = 3\n", "answers.toml"), Is.Empty);
            set.LayEnvironment(name => name == "HALCYON_INIT_GRID_NICK" ? "fromenv" : name == "HALCYON_INIT_REGIONS" ? "4" : null);
            set.Set("regions", "5");

            Assert.That(set.Value("grid-name"), Is.EqualTo("File Grid"));
            Assert.That(set.Value("grid-nick"), Is.EqualTo("fromenv"));
            Assert.That(set.Value("regions"), Is.EqualTo("5"));
            Assert.That(set.Value("schema"), Is.EqualTo("halcyon"));
        }

        [TestCase("whip-password = \"x\"")]
        [TestCase("admin_password = \"x\"")]
        [TestCase("database-admin-password = \"x\"")]
        [TestCase("some-token = \"x\"")]
        [TestCase("xmpp-secret = \"x\"")]
        public void ASecretInAnAnswersFileIsRefusedAndNeverEchoed(string line)
        {
            AnswerSet set = AnswerSet.WithDefaults();
            IReadOnlyList<string> problems = set.LayFile(line.Replace("\"x\"", "\"hunter2-hunter2\""), "answers.toml");

            Assert.That(problems, Has.Count.EqualTo(1));
            Assert.That(problems[0], Does.Contain("a secret does not belong in an answers file"));
            Assert.That(problems[0], Does.Not.Contain("hunter2"));
        }

        [Test]
        public void AnUnknownKeyOrAnOptionTheFileMayNotSetIsAProblemThatDoesNotEchoTheLine()
        {
            AnswerSet set = AnswerSet.WithDefaults();
            IReadOnlyList<string> problems = set.LayFile("no-such-option = 1\nanswers = \"other.toml\"\nforce = true\nthis is not a line\n", "answers.toml");

            Assert.That(problems, Has.Count.EqualTo(4));
            Assert.That(problems[3], Does.Contain("line 4 is not key = value").And.Not.Contain("this is not"));
        }

        [Test]
        public void EverySecretInputIsNamedByEnvironmentAndFileAndNoOptionTakesOne()
        {
            foreach (string secret in AnswerOptions.SecretInputNames)
            {
                Assert.That(AnswerOptions.VariableOf(secret), Does.StartWith("HALCYON_INIT_").And.EndWith("_PASSWORD"));
                Assert.That(AnswerOptions.Find(secret), Is.Null, secret + " must not be an option that takes a value on the command line");
            }
            Assert.That(AnswerOptions.All.Select(o => o.Name), Has.None.Contains("password"));
        }
    }
}
