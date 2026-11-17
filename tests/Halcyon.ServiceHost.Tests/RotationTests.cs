using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using Halcyon.Configuration;
using Halcyon.ServiceHost.Tests.Contract;
using log4net.Core;
using NUnit.Framework;

namespace Halcyon.ServiceHost.Tests
{
    /// <summary>
    /// Rotating the region token without a gap (docs/service-host.md, "Rotating the token"): the new token is the main one, the old one is the
    /// previous one and both are accepted until the previous one is removed. The sources are the main token's two: the environment, or a file
    /// a mounted secret provides.
    /// </summary>
    [TestFixture]
    public class RotationTests
    {
        private const string NewToken = "the-new-token-0123456789abcdef";
        private const string OldToken = "the-old-token-0123456789abcdef";

        private string m_directory;

        [SetUp]
        public void MakeADirectory()
        {
            m_directory = Path.Combine(Path.GetTempPath(), "halcyon-rotation-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_directory);
        }

        [TearDown]
        public void RemoveIt()
        {
            Directory.Delete(m_directory, true);
        }

        private string WriteSecret(string name, string content)
        {
            string path = Path.Combine(m_directory, name);
            File.WriteAllText(path, content);
            return path;
        }

        private static TestSettings Read(params (string Key, string Value)[] values)
        {
            ConfigSource source = new ConfigSource();
            IConfig config = source.AddConfig(TestSettings.SectionName);
            foreach ((string key, string value) in values)
                config.Set(key, value);

            TestSettings settings = new TestSettings { Token = String.Empty };
            settings.ReadFrom(source);
            return settings;
        }

        // The wire

        [Test]
        public async Task EitherTokenIsLetThroughAndAThirdOneGetsTheIdenticalRefusal()
        {
            using (ServiceApp app = TestService.Start(adjust: settings => { settings.Token = NewToken; settings.PreviousToken = OldToken; }))
                await TokenContract.Assert(TestService.BaseUrl(app) + "/test/ok", NewToken, previousToken: OldToken);
        }

        [Test]
        public async Task WithNoPreviousTokenTheOldOneIsRefused()
        {
            using (ServiceApp app = TestService.Start(adjust: settings => settings.Token = NewToken))
            using (HttpClient client = new HttpClient(new SocketsHttpHandler { UseProxy = false }))
            {
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", OldToken);
                using (HttpResponseMessage response = await client.GetAsync(TestService.BaseUrl(app) + "/test/ok"))
                    Assert.That((int)response.StatusCode, Is.EqualTo(401));
            }
        }

        [Test]
        public async Task NeitherTokenIsEverInTheLogAndTheStartUpSaysARotationIsOpen()
        {
            using (LogCapture log = new LogCapture())
            using (ServiceApp app = TestService.Start(adjust: settings => { settings.Token = NewToken; settings.PreviousToken = OldToken; }))
            using (HttpClient client = new HttpClient(new SocketsHttpHandler { UseProxy = false }))
            {
                foreach (string token in new[] { NewToken, OldToken, "a-third-token-that-someone-sent" })
                {
                    using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, TestService.BaseUrl(app) + "/test/ok"))
                    {
                        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                        (await client.SendAsync(request)).Dispose();
                    }
                }

                string text = log.Text();
                Assert.That(log.Lines(Level.Warn).Any(w => w.Contains("previous token") && w.Contains("rotation")), Is.True, "an open rotation is said at start-up: " + text);
                Assert.That(text, Does.Not.Contain(NewToken));
                Assert.That(text, Does.Not.Contain(OldToken));
                Assert.That(text, Does.Not.Contain("a-third-token"));
            }
        }

        // The settings

        [Test]
        public void ThePreviousTokenIsReadFromTheEnvironmentKeyOrFromAFileAndTheTrailingNewlineIsStripped()
        {
            Assert.That(Read(("token", NewToken), ("token_previous", OldToken)).PreviousToken, Is.EqualTo(OldToken));

            string file = WriteSecret("previous", OldToken + "\n");
            Assert.That(Read(("token", NewToken), ("token_previous_file", file)).PreviousToken, Is.EqualTo(OldToken));

            string windows = WriteSecret("previous-crlf", OldToken + "\r\n");
            Assert.That(Read(("token", NewToken), ("token_previous_file", windows)).PreviousToken, Is.EqualTo(OldToken));

            Assert.That(Read(("token", NewToken)).PreviousToken, Is.Empty, "no rotation unless asked for");
        }

        [Test]
        public void TheMainTokenIsReadFromAFileToo()
        {
            string file = WriteSecret("token", NewToken + "\n");

            TestSettings settings = Read(("token_file", file));

            Assert.That(settings.Token, Is.EqualTo(NewToken));
            Assert.That(settings.Problems(), Is.Empty);
        }

        [Test]
        public void ARelativeFileIsRelativeToTheConfigurationDirectory()
        {
            string name = "halcyon-rotation-" + Guid.NewGuid().ToString("N") + ".secret";
            string path = Path.Combine(OpenSim.Framework.Util.configDir(), name);
            try
            {
                File.WriteAllText(path, NewToken + "\n");
                Assert.That(Read(("token_file", name)).Token, Is.EqualTo(NewToken));
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Test]
        public void ATokenAndAFileForTheSameSecretAreAProblemThatNamesBothKeys()
        {
            string file = WriteSecret("token", NewToken);

            string problem = Read(("token", NewToken), ("token_file", file)).Problems().Single();

            Assert.That(problem, Does.Contain("token").And.Contain("token_file").And.Contain("set one"));
            Assert.That(problem, Does.Not.Contain(NewToken));
        }

        [Test]
        public void AFileThatCannotBeReadIsAProblemThatNamesItAndNeverRepeatsAnything()
        {
            string missing = Path.Combine(m_directory, "not-there");

            string[] problems = Read(("token", NewToken), ("token_previous_file", missing)).Problems().ToArray();

            Assert.That(problems, Has.Length.EqualTo(1));
            Assert.That(problems[0], Does.Contain("token_previous_file").And.Contain(missing));
        }

        [TestCase("")]
        [TestCase("\n")]
        [TestCase("\r\n\r\n")]
        public void AnEmptyPreviousTokenFileIsAProblemAndNotSilentlyNoRotation(string content)
        {
            string file = WriteSecret("previous-empty", content);

            string[] problems = Read(("token", NewToken), ("token_previous_file", file)).Problems().ToArray();

            Assert.That(problems, Has.Length.EqualTo(1), "the operator believes a rotation is open; regions on the old token would get 401");
            Assert.That(problems[0], Does.Contain("token_previous_file").And.Contain(file).And.Contain("empty"));
        }

        [TestCase("")]
        [TestCase("\n")]
        public void AnEmptyTokenFileIsAProblemThatSaysTheFileIsEmpty(string content)
        {
            string file = WriteSecret("token-empty", content);

            string text = String.Join("\n", Read(("token_file", file)).Problems());

            Assert.That(text, Does.Contain("token_file").And.Contain(file).And.Contain("empty"));
        }

        [Test]
        public void AFileOverTheSizeBoundIsAProblemAndIsNotReadWhole()
        {
            // Ten megabytes: far more than a token, read in full by ReadAllText before anything said it was too long.
            string file = Path.Combine(m_directory, "big-secret");
            File.WriteAllBytes(file, new byte[10 * 1024 * 1024]);

            string[] problems = Read(("token", NewToken), ("token_previous_file", file)).Problems().ToArray();

            Assert.That(problems, Has.Length.EqualTo(1));
            Assert.That(problems[0], Does.Contain("token_previous_file").And.Contain(file).And.Contain(ServiceSettings.MaximumSecretFileBytes + " bytes"));
        }

        [Test]
        public void ADeviceThatNeverEndsCannotExhaustMemory()
        {
            if (!OperatingSystem.IsLinux() || !File.Exists("/dev/zero"))
                Assert.Ignore("needs /dev/zero");

            Stopwatch took = Stopwatch.StartNew();
            string[] problems = Read(("token_file", "/dev/zero")).Problems().ToArray();

            Assert.That(String.Join("\n", problems), Does.Contain("token_file").And.Contain(ServiceSettings.MaximumSecretFileBytes + " bytes"));
            Assert.That(took.Elapsed, Is.LessThan(TimeSpan.FromSeconds(5)));
        }

        [Test]
        public void ATokenFileJustUnderTheBoundIsStillRead()
        {
            string file = WriteSecret("token-at-bound", String.Concat(Enumerable.Range(0, ServiceSettings.MaximumTokenLength).Select(i => (char)('a' + i % 26))) + "\n");

            Assert.That(Read(("token_file", file)).Problems(), Is.Empty);
        }

        [Test]
        public void ThePreviousTokenMustBeAsGoodAsTheMainOneAndDifferentFromIt()
        {
            string[] tooShort = Read(("token", NewToken), ("token_previous", "short")).Problems().ToArray();
            Assert.That(tooShort.Single(), Does.Contain("token_previous"));

            string same = Read(("token", NewToken), ("token_previous", NewToken)).Problems().Single();
            Assert.That(same, Does.Contain("token_previous").And.Contain("same"));
            Assert.That(same, Does.Not.Contain(NewToken));
        }

        [Test]
        public void ThereIsNoRotationWithoutAMainToken()
        {
            string[] problems = Read(("token_previous", OldToken)).Problems().ToArray();

            Assert.That(problems.Any(p => p.Contains("token is not set")), Is.True);
            Assert.That(string.Join("\n", problems), Does.Not.Contain(OldToken));
        }
    }
}
