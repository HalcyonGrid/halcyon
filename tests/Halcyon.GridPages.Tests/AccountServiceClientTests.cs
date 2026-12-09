using System;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.GridPages.Tests
{
    /// <summary>
    /// The grid pages' client of the account service (ADR 0051 decision 1.3): one pooled <c>HttpClient</c>, the secret in <c>Authorization: Bearer</c>, a 3 second timeout, no retry of a <c>POST</c>, a class and
    /// never a cause. Every way of not getting an answer is the same to a page: sign-up is closed.
    /// </summary>
    [TestFixture]
    public class AccountServiceClientTests
    {
        private FakeAccountService m_service;

        [SetUp]
        public void Start()
        {
            m_service = new FakeAccountService();
        }

        [TearDown]
        public async Task Stop()
        {
            await m_service.DisposeAsync();
        }

        private AccountServiceClient Client(string url = null, string token = FakeAccountService.Token)
        {
            return new AccountServiceClient(url ?? m_service.BaseUrl, token);
        }

        [Test]
        public async Task OptionsAreAPostWithTheBearerTokenAJsonBodyAndTheCallersAddress()
        {
            m_service.Reply = "{\"outcome\":\"ok\",\"modes\":[\"invite\",\"approval\"]}";

            SignUpOptions options = await Client().GetSignUpOptionsAsync("203.0.113.7", CancellationToken.None);

            Assert.That(options.Modes, Is.EqualTo(new[] { "invite", "approval" }));
            AccountServiceCall call = m_service.Calls.Single();
            Assert.That(call.Path, Is.EqualTo("/account-service/v1/signup/options"));
            Assert.That(call.Authorization, Is.EqualTo("Bearer " + FakeAccountService.Token));
            Assert.That(call.ContentType, Does.StartWith("application/json"));
            Assert.That(JsonDocument.Parse(call.Body).RootElement.GetProperty("address").GetString(), Is.EqualTo("203.0.113.7"));
        }

        [Test]
        public async Task ATrailingSlashOnTheAddressMakesNoDifference()
        {
            SignUpOptions options = await Client(m_service.BaseUrl + "/").GetSignUpOptionsAsync("203.0.113.7", CancellationToken.None);

            Assert.That(options.Modes, Is.EqualTo(new[] { "invite" }));
            Assert.That(m_service.Calls.Single().Path, Is.EqualTo("/account-service/v1/signup/options"));
        }

        [TestCase(404, "")]
        [TestCase(401, "{\"error\":\"unauthorized\"}")]
        [TestCase(500, "{\"outcome\":\"ok\",\"modes\":[\"open\"]}")]
        [TestCase(503, "")]
        [TestCase(200, "not json")]
        [TestCase(200, "{\"outcome\":\"unavailable\",\"modes\":[\"open\"]}")]
        [TestCase(200, "{\"modes\":[\"open\"]}")]
        [TestCase(200, "{\"outcome\":\"ok\"}")]
        [TestCase(200, "{\"outcome\":\"ok\",\"modes\":\"open\"}")]
        [TestCase(200, "[]")]
        public async Task AnythingButAnOkAnswerWithAListOfModesIsNoModesAndIsNotRetried(int status, string reply)
        {
            m_service.Status = status;
            m_service.Reply = reply;

            SignUpOptions options = await Client().GetSignUpOptionsAsync("203.0.113.7", CancellationToken.None);

            Assert.That(options.Modes, Is.Empty);
            Assert.That(m_service.Calls, Has.Count.EqualTo(1), "a POST is never sent twice");
        }

        [Test]
        public async Task AWordThatIsNotAModeIsIgnoredAndTheRestStand()
        {
            m_service.Reply = "{\"outcome\":\"ok\",\"modes\":[\"invite\",\"bogus\",\"approval\",\"invite\"]}";

            Assert.That((await Client().GetSignUpOptionsAsync("203.0.113.7", CancellationToken.None)).Modes, Is.EqualTo(new[] { "invite", "approval" }));
        }

        [Test]
        public async Task AnAddressNothingListensOnIsNoModes()
        {
            SignUpOptions options = await Client("http://127.0.0.1:" + Halcyon.IntegrationTests.ChildProcess.FreeTcpPort()).GetSignUpOptionsAsync("203.0.113.7", CancellationToken.None);

            Assert.That(options.Modes, Is.Empty);
        }

        [Test]
        public async Task AServiceThatNeverAnswersIsGivenUpOnAfterAboutThreeSeconds()
        {
            m_service.Hang = true;
            Stopwatch clock = Stopwatch.StartNew();

            SignUpOptions options = await Client().GetSignUpOptionsAsync("203.0.113.7", CancellationToken.None);

            Assert.That(options.Modes, Is.Empty);
            Assert.That(clock.Elapsed, Is.GreaterThan(TimeSpan.FromSeconds(2.5)).And.LessThan(TimeSpan.FromSeconds(6)));
            Assert.That(m_service.Calls, Has.Count.EqualTo(1), "no retry");
        }

        [Test]
        public async Task AnAnswerOfMoreThan16KiBIsNotReadWhole()
        {
            m_service.Reply = "{\"outcome\":\"ok\",\"modes\":[\"invite\"],\"pad\":\"" + new string('x', 64 * 1024) + "\"}";

            Assert.That((await Client().GetSignUpOptionsAsync("203.0.113.7", CancellationToken.None)).Modes, Is.Empty);
        }

        [Test]
        public async Task WithNoTokenOrNoAddressThereIsNoCallAtAll()
        {
            Assert.That((await new AccountServiceClient(m_service.BaseUrl, String.Empty).GetSignUpOptionsAsync("203.0.113.7", CancellationToken.None)).Modes, Is.Empty);
            Assert.That((await new AccountServiceClient(String.Empty, FakeAccountService.Token).GetSignUpOptionsAsync("203.0.113.7", CancellationToken.None)).Modes, Is.Empty);
            Assert.That(new AccountServiceClient(String.Empty, String.Empty).Configured, Is.False);
            Assert.That(new AccountServiceClient(m_service.BaseUrl, FakeAccountService.Token).Configured, Is.True);
            Assert.That(m_service.Calls, Is.Empty);
        }

        [Test]
        public async Task NeitherTheTokenNorTheBodyIsLoggedWhateverGoesWrong()
        {
            using (Halcyon.ServiceHost.Tests.Contract.LogCapture log = new Halcyon.ServiceHost.Tests.Contract.LogCapture())
            {
                m_service.Status = 500;
                m_service.Reply = "{\"outcome\":\"ok\",\"modes\":[\"open\"],\"detail\":\"reply-body-marker\"}";
                await Client().GetSignUpOptionsAsync("203.0.113.7", CancellationToken.None);
                await Client("http://127.0.0.1:" + Halcyon.IntegrationTests.ChildProcess.FreeTcpPort()).GetSignUpOptionsAsync("203.0.113.7", CancellationToken.None);

                string all = log.Text();
                Assert.That(all, Does.Not.Contain(FakeAccountService.Token));
                Assert.That(all, Does.Not.Contain("reply-body-marker"));
            }
        }
    }
}
