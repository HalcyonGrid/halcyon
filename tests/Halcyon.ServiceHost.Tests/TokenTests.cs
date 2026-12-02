using System;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using Halcyon.Configuration;
using Halcyon.ServiceHost.Tests.Contract;
using NUnit.Framework;

namespace Halcyon.ServiceHost.Tests
{
    /// <summary>The region token (brief 37 stage 1 item 1d; decision 18).</summary>
    [TestFixture]
    public class TokenTests
    {
        [TestCase("")]
        [TestCase("   ")]
        [TestCase("abc12345")]
        [TestCase("exactly-16-chars")]
        [TestCase("exactly-23-characters")]
        public void ATokenThatIsEmptyOrShorterThanTwentyFourCharactersIsAProblemAtStartUp(string token)
        {
            TestSettings settings = new TestSettings { Token = token };

            string[] problems = settings.Problems().ToArray();

            Assert.That(problems, Has.Length.EqualTo(1));
            Assert.That(problems[0], Does.Contain("[TestService] token"));
            Assert.That(problems[0], Does.Contain("HALCYON__TESTSERVICE__TOKEN"), "it says where the secret belongs");
            if (token.Trim().Length > 0)
                Assert.That(problems[0], Does.Not.Contain(token), "the sentence never repeats the value");
        }

        [TestCase("exactly-24-characters-xy")]
        [TestCase("a-token-of-exactly-24-ch")]
        public void ATokenOfTwentyFourCharactersIsEnough(string token)
        {
            Assert.That(token.Length, Is.EqualTo(ServiceSettings.MinimumTokenLength));
            Assert.That(new TestSettings { Token = token }.Problems(), Is.Empty);
        }

        [Test]
        public void TheMinimumIsTwentyFourAndTheMaximumFiveHundredAndTwelve()
        {
            Assert.That(ServiceSettings.MinimumTokenLength, Is.EqualTo(24));
            Assert.That(new TestSettings { Token = new string('x', 8) + "-" + new string('y', 14) }.Problems().Single(), Does.Contain("shorter than 24"));
            Assert.That(new TestSettings { Token = string.Concat(Enumerable.Repeat("abcdefgh", 64)) }.Problems(), Is.Empty, "512 characters");
            Assert.That(new TestSettings { Token = string.Concat(Enumerable.Repeat("abcdefgh", 64)) + "i" }.Problems().Single(), Does.Contain("longer than 512"));
        }

        [TestCase("a token with spaces in it, long enough")]
        [TestCase("a-long-enough-token-1234567\n")]
        [TestCase("a-long-enough-token-1234567\r\n")]
        [TestCase("a-long-enough\ttoken-1234567890")]
        [TestCase("\na-long-enough-token-1234567890")]
        [TestCase("a-long-enough-token-\u00001234567")]
        [TestCase("a-long-enough- token-1234567890")]
        public void ATokenWithWhitespaceOrAControlCharacterIsAProblemThatNamesNoValue(string token)
        {
            string problem = new TestSettings { Token = token }.Problems().Single();

            Assert.That(problem, Does.Contain("[TestService] token").And.Contain("space or control character"));
            Assert.That(problem, Does.Not.Contain("long-enough"), "the sentence never repeats the value");
        }

        [TestCase("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
        [TestCase("0000000000000000000000000000")]
        [TestCase("????????????????????????????????")]
        public void ATokenThatIsOneCharacterRepeatedIsAProblem(string token)
        {
            string problem = new TestSettings { Token = token }.Problems().Single();

            Assert.That(problem, Does.Contain("[TestService] token").And.Contain("one character repeated"));
        }

        [TestCase("abababababababababababababab")]
        [TestCase("aaaaaaaaaaaaaaaaaaaaaaaaaaaaab")]
        public void ATokenThatMerelyLooksPoorIsNotRefusedForThat(string token)
        {
            Assert.That(new TestSettings { Token = token }.Problems(), Is.Empty);
        }

        [Test]
        public void ThePreviousTokenIsHeldToTheSameBar()
        {
            string problem = new TestSettings { Token = "a-good-token-of-enough-length", PreviousToken = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa" }.Problems().Single();

            Assert.That(problem, Does.Contain("token_previous").And.Contain("one character repeated"));
        }

        // The test grid's published throwaway token

        private const string ComposeToken = "halcyon-test-offline-token";

        [Test]
        public void TheComposeThrowawayTokenPassesTheBarOnItsOwnAndIsNotRecognisedByTheLibrary()
        {
            Assert.That(new TestSettings { Token = ComposeToken }.Problems(), Is.Empty, "26 characters, not repeated");

            // No throwaway secret is written into the library: the setting says a grid has one, nothing in the code knows which.
            string[] literals = typeof(ServiceSettings).Assembly.GetTypes()
                .SelectMany(t => t.GetFields(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
                .Where(f => f.IsLiteral && f.FieldType == typeof(string))
                .Select(f => (string)f.GetRawConstantValue())
                .ToArray();
            Assert.That(literals, Has.None.Contain("halcyon-test"));
        }

        [Test]
        public void AllowTestTokenLetsAShortOrRepeatedTokenStartButNeverOneWithWhitespaceAndItWarnsEveryStart()
        {
            Assert.That(new TestSettings { Token = "short" }.Problems().Single(), Does.Contain("shorter than 24"));
            Assert.That(new TestSettings { Token = "short", AllowTestToken = true }.Problems(), Is.Empty);
            Assert.That(new TestSettings { Token = "aaaaaaaaaaaaaaaaaaaaaaaaaaaa", AllowTestToken = true }.Problems(), Is.Empty);
            Assert.That(new TestSettings { Token = "has a space", AllowTestToken = true }.Problems().Single(), Does.Contain("space or control character"));
            Assert.That(new TestSettings { Token = "", AllowTestToken = true }.Problems().Single(), Does.Contain("token is not set"));

            using (LogCapture log = new LogCapture())
            using (TestService.Start(adjust: settings => { settings.Token = ComposeToken; settings.AllowTestToken = true; }))
            {
                string[] warnings = log.Lines(log4net.Core.Level.Warn).Where(w => w.Contains("test token")).ToArray();

                Assert.That(warnings, Has.Length.EqualTo(1), log.Text());
                Assert.That(warnings[0], Does.Contain("allow_test_token").And.Contain("real grid"));
                Assert.That(log.Text(), Does.Not.Contain(ComposeToken));
            }
        }

        [Test]
        public void WithoutAllowTestTokenThereIsNoTestTokenWarning()
        {
            using (LogCapture log = new LogCapture())
            using (TestService.Start())
                Assert.That(log.Text(), Does.Not.Contain("test token"));
        }

        [Test]
        public void AllowTestTokenIsReadStrictlyFromItsKey()
        {
            ConfigSource source = new ConfigSource();
            IConfig config = source.AddConfig(TestSettings.SectionName);
            config.Set("allow_test_token", "true");
            TestSettings on = new TestSettings();
            on.ReadFrom(source);
            Assert.That(on.AllowTestToken, Is.True);

            config.Set("allow_test_token", "yes please");
            TestSettings typo = new TestSettings();
            typo.ReadFrom(source);
            Assert.That(typo.Problems().Single(), Does.Contain("allow_test_token").And.Contain("true or false"));
            Assert.That(new TestSettings().AllowTestToken, Is.False, "off unless asked for");
        }

        [Test]
        public async Task TheThreeRefusalsAreByteIdenticalAndTheRightTokenIsLetThrough()
        {
            using (ServiceApp app = TestService.Start())
                await TokenContract.Assert(TestService.BaseUrl(app) + "/test/ok", TestSettings.GoodToken);
        }

        [Test]
        public async Task OnlyTheHealthEndpointsAreOpenAndAPathThatDoesNotExistIsRefusedBeforeItIsLookedUp()
        {
            using (ServiceApp app = TestService.Start())
            using (HttpClient client = new HttpClient(new SocketsHttpHandler { UseProxy = false }))
            {
                using (HttpResponseMessage open = await client.GetAsync(TestService.BaseUrl(app) + "/health/live"))
                    Assert.That((int)open.StatusCode, Is.EqualTo(200));

                // 401, not 404: an unauthenticated caller learns nothing about which routes exist.
                using (HttpResponseMessage missing = await client.GetAsync(TestService.BaseUrl(app) + "/nothing/here"))
                    Assert.That((int)missing.StatusCode, Is.EqualTo(401));
                using (HttpResponseMessage wrongMethod = await client.DeleteAsync(TestService.BaseUrl(app) + "/test/ok"))
                    Assert.That((int)wrongMethod.StatusCode, Is.EqualTo(401));

                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestSettings.GoodToken);
                using (HttpResponseMessage missing = await client.GetAsync(TestService.BaseUrl(app) + "/nothing/here"))
                    Assert.That((int)missing.StatusCode, Is.EqualTo(404));

                // The token in the URL is not a token.
                client.DefaultRequestHeaders.Authorization = null;
                using (HttpResponseMessage inUrl = await client.GetAsync(TestService.BaseUrl(app) + "/test/ok?token=" + TestSettings.GoodToken))
                    Assert.That((int)inUrl.StatusCode, Is.EqualTo(401));
            }
        }

        [Test]
        public async Task EveryPathButTheThreeHealthPathsGetsTheOneRefusalHoweverItIsWrittenAndWhateverTheMethod()
        {
            using (ServiceApp app = TestService.Start())
                await PathContract.AssertEverythingButTheHealthPathsIsRefusedIdentically(TestService.BaseUrl(app), "/test/ok");
        }

        [Test]
        public async Task TheTokenAppearsNowhereInTheLogAfterAGoodABadAndAFailingCall()
        {
            const string badToken = "a-wrong-token-that-someone-sent";

            using (LogCapture log = new LogCapture())
            using (ServiceApp app = TestService.Start())
            using (HttpClient client = new HttpClient(new SocketsHttpHandler { UseProxy = false }))
            {
                string url = TestService.BaseUrl(app);

                using (HttpRequestMessage good = new HttpRequestMessage(HttpMethod.Get, url + "/test/ok"))
                {
                    good.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestSettings.GoodToken);
                    (await client.SendAsync(good)).Dispose();
                }

                using (HttpRequestMessage bad = new HttpRequestMessage(HttpMethod.Get, url + "/test/ok"))
                {
                    bad.Headers.Authorization = new AuthenticationHeaderValue("Bearer", badToken);
                    using (HttpResponseMessage refused = await client.SendAsync(bad))
                        Assert.That((int)refused.StatusCode, Is.EqualTo(401));
                }

                using (HttpRequestMessage failing = new HttpRequestMessage(HttpMethod.Get, url + "/test/items/1"))
                {
                    failing.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestSettings.GoodToken);
                    using (HttpResponseMessage failed = await client.SendAsync(failing))
                        Assert.That((int)failed.StatusCode, Is.EqualTo(500));
                }

                string text = log.Text();
                Assert.That(text, Does.Contain("refused"), "the refusal is logged, or an operator never learns a region has the wrong token");
                Assert.That(text, Does.Contain("/test/items/{id}"), "the failing route was logged (the check is not vacuous)");
                Assert.That(text, Does.Not.Contain(TestSettings.GoodToken));
                Assert.That(text, Does.Not.Contain(badToken));
                Assert.That(text, Does.Not.Contain("Bearer"));
            }
        }

        // The helper

        [TestCase("Bearer test-service-token-0123456789", true)]
        [TestCase("bearer test-service-token-0123456789", true)]
        [TestCase("BEARER test-service-token-0123456789", true)]
        [TestCase("Bearer test-service-token-012345678", false)]
        [TestCase("Bearer test-service-token-01234567890", false)]
        [TestCase("Bearer x", false)]
        [TestCase("Bearer", false)]
        [TestCase("Bearer ", false)]
        [TestCase("test-service-token-0123456789", false)]
        [TestCase("Basic test-service-token-0123456789", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        public void TheHelperAcceptsExactlyTheBearerToken(string header, bool expected)
        {
            Assert.That(TokenGuard.Matches(TestSettings.GoodToken, header), Is.EqualTo(expected));
        }

        [Test]
        public void TheHelperNeverComparesTheSecretItselfSoLengthIsNotShortCircuited()
        {
            // Both sides are reduced to a digest of the same size before they are compared, whatever they were.
            foreach (string value in new[] { "", "a", TestSettings.GoodToken, new string('z', 10000) })
                Assert.That(TokenGuard.Digest(value), Has.Length.EqualTo(32), "length " + value.Length);

            Assert.That(TokenGuard.Digest(TestSettings.GoodToken), Is.EqualTo(TokenGuard.Digest(TestSettings.GoodToken)));
            Assert.That(TokenGuard.Digest(TestSettings.GoodToken), Is.Not.EqualTo(TokenGuard.Digest(TestSettings.GoodToken + "x")));

            // A token that is the start of the right one, and one the right one starts with, are both wrong.
            Assert.That(TokenGuard.Matches(TestSettings.GoodToken, "Bearer " + TestSettings.GoodToken.Substring(0, 10)), Is.False);
            Assert.That(TokenGuard.Matches(TestSettings.GoodToken, "Bearer " + TestSettings.GoodToken + TestSettings.GoodToken), Is.False);
        }
    }
}
