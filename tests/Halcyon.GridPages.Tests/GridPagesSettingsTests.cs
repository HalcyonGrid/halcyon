using System;
using System.Linq;
using Halcyon.Configuration;
using Halcyon.ServiceHost.Tests.Contract;
using NUnit.Framework;

namespace Halcyon.GridPages.Tests
{
    /// <summary>What <c>gridpages.toml</c> and <c>HALCYON__GRIDPAGES__KEY</c> say (brief 39 stage 1 item 1).</summary>
    [TestFixture]
    public class GridPagesSettingsTests
    {
        private const string Token = "grid-pages-settings-test-token";

        private static GridPagesSettings Read(string toml)
        {
            return GridPagesSettings.FromConfig(TomlConfigSource.Parse("[GridPages]\n" + toml, "test"));
        }

        [Test]
        public void TheDefaultsAreWhatTheDocumentationSays()
        {
            GridPagesSettings settings = GridPagesSettings.FromConfig(TomlConfigSource.Parse("[GridPages]\n", "test"));

            Assert.That(settings.Port, Is.EqualTo(8009));
            Assert.That(settings.CacheSeconds, Is.EqualTo(10));
            Assert.That(settings.StatusCacheSeconds, Is.EqualTo(10));
            Assert.That(settings.ShowCounts, Is.True);
            Assert.That(settings.PublicUrl, Is.Empty);
            Assert.That(settings.StatusServices, Is.Empty);
            Assert.That(settings.StatusServiceProblems, Is.Empty);
            Assert.That(settings.CoreConnectionString, Is.Empty);
            Assert.That(settings.ContentDir.Replace('\\', '/'), Does.EndWith("/pages"), "the default is the pages folder of the configuration directory");
        }

        [Test]
        public void EveryKeyIsRead()
        {
            GridPagesSettings settings = Read(
                "public_url = \"http://pages.example:8009/\"\ngrid_name = \"Test Grid\"\ncontact = \"ops@example.org\"\nlogin_url = \"http://login.example:8002\"\n" +
                "content_dir = \"/srv/pages\"\ncache_seconds = 30\nstatus_cache_seconds = 5\nshow_counts = false\n");

            Assert.That(settings.PublicUrl, Is.EqualTo("http://pages.example:8009"));
            Assert.That(settings.GridName, Is.EqualTo("Test Grid"));
            Assert.That(settings.Contact, Is.EqualTo("ops@example.org"));
            Assert.That(settings.LoginUrl, Is.EqualTo("http://login.example:8002"));
            Assert.That(settings.ContentDir, Is.EqualTo("/srv/pages"));
            Assert.That(settings.CacheSeconds, Is.EqualTo(30));
            Assert.That(settings.StatusCacheSeconds, Is.EqualTo(5));
            Assert.That(settings.ShowCounts, Is.False);
        }

        [Test]
        public void TheGridNameFallsBackToTheGridInfoName()
        {
            GridPagesSettings settings = GridPagesSettings.FromConfig(TomlConfigSource.Parse("[GridInfo]\ngridname = \"From Info\"\n[GridPages]\n", "test"));

            Assert.That(settings.GridName, Is.EqualTo("From Info"));
        }

        [Test]
        public void AListOfServicesIsATomlArrayOrTextWithCommas()
        {
            GridPagesSettings array = Read("status_services = [\"user=http://127.0.0.1:8002/health/ready\", \"grid=http://127.0.0.1:8001/health/ready\"]\n");
            GridPagesSettings text = Read("status_services = \"user=http://127.0.0.1:8002/health/ready,grid=http://127.0.0.1:8001/health/ready\"\n");

            foreach (GridPagesSettings settings in new[] { array, text })
            {
                Assert.That(settings.StatusServices.Select(s => s.Name), Is.EqualTo(new[] { "user", "grid" }));
                Assert.That(settings.StatusServices[0].HealthUrl, Is.EqualTo("http://127.0.0.1:8002/health/ready"));
                Assert.That(settings.StatusServiceProblems, Is.Empty);
            }
        }

        [TestCase("noequals")]
        [TestCase("=http://127.0.0.1:8002/health/ready")]
        [TestCase("user=")]
        [TestCase("user=ftp://127.0.0.1/health/ready")]
        [TestCase("user=not a url")]
        [TestCase("user=http://name:password@127.0.0.1/health/ready")]
        [TestCase("bad name=http://127.0.0.1:8002/health/ready")]
        public void ABadServiceEntryIsSkippedWithOneLineThatNamesTheKeyAndNeverTheEntry(string entry)
        {
            GridPagesSettings settings = Read("status_services = [\"good=http://127.0.0.1:8001/health/ready\", \"" + entry + "\"]\n");

            Assert.That(settings.StatusServices.Select(s => s.Name), Is.EqualTo(new[] { "good" }), "the rest still start");
            Assert.That(settings.StatusServiceProblems, Has.Count.EqualTo(1));
            Assert.That(settings.StatusServiceProblems[0], Does.StartWith("[GridPages] status_services entry 2"));
            Assert.That(settings.StatusServiceProblems[0], Does.Not.Contain("password"));
            Assert.That(settings.Problems(), Does.Not.Contain(settings.StatusServiceProblems[0]), "a bad entry does not stop the process");
        }

        [Test]
        public void ADuplicateNameIsSkippedToo()
        {
            GridPagesSettings settings = Read("status_services = [\"a=http://127.0.0.1:1/health/ready\", \"a=http://127.0.0.1:2/health/ready\"]\n");

            Assert.That(settings.StatusServices, Has.Count.EqualTo(1));
            Assert.That(settings.StatusServiceProblems, Has.Count.EqualTo(1));
        }

        [Test]
        public void AnUnreadableContentFolderIsNotAStartUpProblem()
        {
            GridPagesSettings settings = Read("content_dir = \"/this/folder/does/not/exist\"\n");
            settings.Token = Token;

            Assert.That(settings.Problems(), Is.Empty, "the pages fall back to the built-in ones and the log says so");
        }

        [Test]
        public void AValidSetOfSettingsHasNoProblem()
        {
            GridPagesSettings settings = Read("public_url = \"http://pages.example:8009\"\n");
            settings.Token = Token;

            Assert.That(settings.Problems(), Is.Empty);
        }

        [TestCase("public_url = \"ftp://pages.example\"")]
        [TestCase("public_url = \"http://user:topsecret@pages.example\"")]
        [TestCase("public_url = \"http://pages.example/?a=1&b=2\"")]
        public void AnInvalidPublicUrlStopsStartUpNamingTheKeyAndNotTheValue(string line)
        {
            GridPagesSettings settings = Read(line + "\n");
            settings.Token = Token;

            string[] problems = settings.Problems().ToArray();

            Assert.That(problems, Has.Length.EqualTo(1));
            Assert.That(problems[0], Does.Contain("[GridPages] public_url"));
            Assert.That(problems[0], Does.Not.Contain("topsecret"));
        }

        [TestCase("cache_seconds = -1", "cache_seconds")]
        [TestCase("cache_seconds = 100000", "cache_seconds")]
        [TestCase("status_cache_seconds = 0", "status_cache_seconds")]
        [TestCase("status_cache_seconds = 100000", "status_cache_seconds")]
        public void ANumberOutOfRangeIsAProblemThatNamesTheKey(string line, string key)
        {
            GridPagesSettings settings = Read(line + "\n");
            settings.Token = Token;

            Assert.That(settings.Problems().Single(), Does.Contain("[GridPages] " + key));
        }

        [Test]
        public void AMistypedNumberIsAStartUpProblemNotADefault()
        {
            GridPagesSettings settings = Read("cache_seconds = \"abc\"\n");
            settings.Token = Token;

            Assert.That(settings.Problems().Single(), Does.Contain("[GridPages] cache_seconds"));
        }

        [Test]
        public void TheLoginUrlMustBeAnHttpAddress()
        {
            GridPagesSettings settings = Read("login_url = \"javascript:alert(1)\"\n");
            settings.Token = Token;

            Assert.That(settings.Problems().Single(), Does.Contain("[GridPages] login_url"));
        }

        [Test]
        public void TheConnectionStringIsASecretTheFileMayNotHold()
        {
            Assert.That(GridPagesService.Definition.SecretKeys, Does.Contain("core_connection_string"));
        }

        [Test]
        public void ReadingTheKeysNeverNeedsADatabaseOrAToken()
        {
            using (LogCapture log = new LogCapture())
            {
                GridPagesSettings settings = Read("show_counts = true\n");
                Assert.That(settings.CoreConnectionString, Is.Empty);
                Assert.That(log.Text(), Is.Empty);
            }
        }
    }
}
