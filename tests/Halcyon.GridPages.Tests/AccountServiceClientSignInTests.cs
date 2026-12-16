using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.GridPages.Tests
{
    /// <summary>
    /// The sign-in calls of the pages' client (ADR 0051, the note of 2026-12-15, brief 123 item C6): the question "is the page on?", and the two steps. An answer that is not the contract's is never a session or a step; the
    /// visitor's words go in the body, the secret in the header.
    /// </summary>
    [TestFixture]
    public class AccountServiceClientSignInTests
    {
        private static readonly string Bind = SignInEndpoints.Binding("a form cookie");

        private FakeAccountService m_service;

        [SetUp]
        public void Start()
        {
            m_service = new FakeAccountService { SignInOn = true };
        }

        [TearDown]
        public async Task Stop()
        {
            await m_service.DisposeAsync();
        }

        private AccountServiceClient Client()
        {
            return new AccountServiceClient(m_service.BaseUrl, FakeAccountService.Token);
        }

        [Test]
        public async Task TheQuestionIsAnEmptyBodyWithTheBearerTokenAndTheAnswerIsTheSwitch()
        {
            Assert.That(await Client().SignInIsOnAsync(CancellationToken.None), Is.True);
            m_service.SignInOn = false;
            Assert.That(await Client().SignInIsOnAsync(CancellationToken.None), Is.False);

            AccountServiceCall call = m_service.AllCalls.First();
            Assert.That(call.Path, Is.EqualTo("/account-service/v1/session/options"));
            Assert.That(call.Authorization, Is.EqualTo("Bearer " + FakeAccountService.Token));
            Assert.That(call.Body, Is.EqualTo("{}"));
        }

        [Test]
        public async Task AMissingRouteAndAnyFailureToAskAreOff()
        {
            m_service.SignInRoutes = false;
            Assert.That(await Client().SignInIsOnAsync(CancellationToken.None), Is.False);
            m_service.SignInRoutes = true;
            m_service.SignInStatus = 500;
            Assert.That(await Client().SignInIsOnAsync(CancellationToken.None), Is.False);
            Assert.That(await new AccountServiceClient(String.Empty, String.Empty).SignInIsOnAsync(CancellationToken.None), Is.False);
            Assert.That(await new AccountServiceClient("http://127.0.0.1:1", FakeAccountService.Token).SignInIsOnAsync(CancellationToken.None), Is.False);
        }

        [Test]
        public async Task TheTwoStepsSendTheWordsOfTheVisitorAndTheAddressAndAnswerWithTheContractsWords()
        {
            SignInAnswer ok = await Client().SignInAsync("203.0.113.7", Bind, "Alice", "Jones", FakeAccountService.SignInPassword, CancellationToken.None);
            Assert.That(ok.Outcome, Is.EqualTo("ok"));
            Assert.That(SessionCookie.LooksLikeValue(ok.Session) && SessionCookie.LooksLikeValue(ok.AntiForgery), Is.True);

            SignInAnswer refused = await Client().SignInAsync("203.0.113.7", Bind, "Alice", "Jones", "wrong", CancellationToken.None);
            Assert.That(refused, Is.EqualTo(new SignInAnswer("refused", String.Empty, String.Empty, String.Empty)));

            JsonElement body = JsonDocument.Parse(m_service.SessionCalls("sign-in").First().Body).RootElement;
            Assert.That((body.GetProperty("first").GetString(), body.GetProperty("last").GetString(), body.GetProperty("address").GetString()), Is.EqualTo(("Alice", "Jones", "203.0.113.7")));

            m_service.SignInSecondFactor = true;
            SignInAnswer step = await Client().SignInAsync("203.0.113.7", Bind, "Alice", "Jones", FakeAccountService.SignInPassword, CancellationToken.None);
            Assert.That(step.Outcome, Is.EqualTo("second_factor"));
            Assert.That((await Client().SignInCodeAsync("203.0.113.7", Bind, step.Step, FakeAccountService.RightCode, CancellationToken.None)).Outcome, Is.EqualTo("ok"));
        }

        [Test]
        public async Task AClosedUserServerAndAMissingRouteAreClosed()
        {
            m_service.SignInOn = false;
            Assert.That((await Client().SignInAsync("a", Bind, "Alice", "Jones", "x", CancellationToken.None)).Outcome, Is.EqualTo("closed"));
            m_service.SignInRoutes = false;
            Assert.That((await Client().SignInCodeAsync("a", Bind, new string('A', 43), "123456", CancellationToken.None)).Outcome, Is.EqualTo("closed"));
            Assert.That((await new AccountServiceClient(String.Empty, String.Empty).SignInAsync("a", Bind, "A", "J", "x", CancellationToken.None)).Outcome, Is.EqualTo("closed"));
        }

        [TestCase("garbage")]
        [TestCase("[]")]
        [TestCase("{\"outcome\":7}")]
        [TestCase("{\"outcome\":\"surprise\"}")]
        [TestCase("{\"outcome\":\"ok\",\"session\":\"x\",\"anti_forgery\":\"y\"}")]
        [TestCase("{\"outcome\":\"second_factor\"}")]
        public async Task AnAnswerThatIsNotTheContractsIsUnavailableAndNeverASessionOrAStep(string reply)
        {
            m_service.SignInOverride = reply;

            Assert.That((await Client().SignInAsync("a", Bind, "Alice", "Jones", "x", CancellationToken.None)).Outcome, Is.EqualTo("unavailable"));
        }

        [Test]
        public async Task ARefusalCarriesNothingWhateverTheBodyAlsoSaid()
        {
            m_service.SignInOverride = "{\"outcome\":\"refused\",\"session\":\"" + new string('A', 43) + "\",\"step\":\"" + new string('B', 43) + "\"}";

            Assert.That(await Client().SignInAsync("a", Bind, "Alice", "Jones", "x", CancellationToken.None), Is.EqualTo(new SignInAnswer("refused", String.Empty, String.Empty, String.Empty)));
        }

        [Test]
        public async Task TheSignInPostIsNeverRetried()
        {
            m_service.SignInStatus = 500;

            Assert.That((await Client().SignInAsync("a", Bind, "Alice", "Jones", "x", CancellationToken.None)).Outcome, Is.EqualTo("unavailable"));
            Assert.That(m_service.SessionCalls("sign-in"), Has.Count.EqualTo(1));
        }
    }
}
