using System;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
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
        [TestCase("exactly-15-char")]
        public void ATokenThatIsEmptyOrShorterThanSixteenCharactersIsAProblemAtStartUp(string token)
        {
            TestSettings settings = new TestSettings { Token = token };

            string[] problems = settings.Problems().ToArray();

            Assert.That(problems, Has.Length.EqualTo(1));
            Assert.That(problems[0], Does.Contain("[TestService] token"));
            Assert.That(problems[0], Does.Contain("HALCYON__TESTSERVICE__TOKEN"), "it says where the secret belongs");
            if (token.Trim().Length > 0)
                Assert.That(problems[0], Does.Not.Contain(token), "the sentence never repeats the value");
        }

        [Test]
        public void ATokenOfSixteenCharactersIsEnough()
        {
            Assert.That(new TestSettings { Token = "exactly-16-chars" }.Problems(), Is.Empty);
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
