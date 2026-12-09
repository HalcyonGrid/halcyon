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

        // The approval queue (ADR 0051 decision 6, brief 123 item C1 stage 4)

        [Test]
        public async Task OptionsSayWhetherANoteIsAskedForAndAskIfTheServiceSaysNothing()
        {
            m_service.Reply = "{\"outcome\":\"ok\",\"modes\":[\"approval\"],\"ask_note\":false}";
            Assert.That((await Client().GetSignUpOptionsAsync("203.0.113.7", CancellationToken.None)).AskNote, Is.False);

            m_service.Reply = "{\"outcome\":\"ok\",\"modes\":[\"approval\"]}";
            Assert.That((await Client().GetSignUpOptionsAsync("203.0.113.7", CancellationToken.None)).AskNote, Is.True);

            m_service.Reply = "{\"outcome\":\"ok\",\"modes\":[\"approval\"],\"ask_note\":\"no\"}";
            Assert.That((await Client().GetSignUpOptionsAsync("203.0.113.7", CancellationToken.None)).AskNote, Is.True, "anything but a false is the default");
        }

        [Test]
        public async Task ApplyIsAPostToSignupApplyWithTheNameTheNoteAndTheAddressAndReadsTheCodeAndTheDays()
        {
            m_service.ApplyReply = "{\"outcome\":\"applied\",\"code\":\"ABCDE-FGHJK-MNPQR-STVWX\",\"days\":21}";

            SignUpApplyAnswer answer = await Client().ApplyAsync("203.0.113.7", "Alice", "Jones", "A note.", CancellationToken.None);

            Assert.That((answer.Outcome, answer.Code, answer.Days), Is.EqualTo(("applied", "ABCDE-FGHJK-MNPQR-STVWX", 21)));
            AccountServiceCall call = m_service.ApplyCalls.Single();
            Assert.That(call.Path, Is.EqualTo("/account-service/v1/signup/apply"));
            Assert.That(call.Authorization, Is.EqualTo("Bearer " + FakeAccountService.Token));
            JsonElement body = JsonDocument.Parse(call.Body).RootElement;
            Assert.That((body.GetProperty("first").GetString(), body.GetProperty("last").GetString(), body.GetProperty("note").GetString(), body.GetProperty("address").GetString()), Is.EqualTo(("Alice", "Jones", "A note.", "203.0.113.7")));
        }

        [TestCase("closed")]
        [TestCase("busy")]
        [TestCase("full")]
        [TestCase("name_unavailable")]
        [TestCase("bad_first_name")]
        [TestCase("bad_last_name")]
        public async Task ApplyKnowsTheRefusalsOfTheContract(string outcome)
        {
            m_service.ApplyReply = "{\"outcome\":\"" + outcome + "\"}";

            Assert.That((await Client().ApplyAsync("203.0.113.7", "Alice", "Jones", "", CancellationToken.None)).Outcome, Is.EqualTo(outcome));
        }

        [TestCase("{\"outcome\":\"applied\"}", 200)]
        [TestCase("{\"outcome\":\"applied\",\"code\":5,\"days\":14}", 200)]
        [TestCase("{\"outcome\":\"applied\",\"code\":\"not a code\",\"days\":14}", 200)]
        [TestCase("{\"outcome\":\"applied\",\"code\":\"ABCDE-FGHJK-MNPQR-STVWX\",\"days\":-1}", 200)]
        [TestCase("{\"outcome\":\"something_new\"}", 200)]
        [TestCase("{\"outcome\":\"error\"}", 500)]
        [TestCase("garbage", 200)]
        [TestCase("", 404)]
        public async Task ApplyAnythingElseIsNoAnswer(string reply, int status)
        {
            m_service.ApplyReply = reply;
            m_service.ApplyStatus = status;

            Assert.That((await Client().ApplyAsync("203.0.113.7", "Alice", "Jones", "", CancellationToken.None)).Outcome, Is.EqualTo("unavailable"));
        }

        [Test]
        public async Task StatusIsAPostToSignupStatusWithTheCodeAsTypedAndTheAddress()
        {
            m_service.StatusReply = "{\"outcome\":\"approved\",\"first\":\"Alice\",\"last\":\"Jones\",\"name\":\"Alice Jones\"}";

            SignUpStatusAnswer answer = await Client().StatusAsync("203.0.113.7", "abcde fghjk", CancellationToken.None);

            Assert.That((answer.Outcome, answer.First, answer.Last, answer.Name), Is.EqualTo(("approved", "Alice", "Jones", "Alice Jones")));
            AccountServiceCall call = m_service.StatusCalls.Single();
            Assert.That(call.Path, Is.EqualTo("/account-service/v1/signup/status"));
            JsonElement body = JsonDocument.Parse(call.Body).RootElement;
            Assert.That((body.GetProperty("code").GetString(), body.GetProperty("address").GetString()), Is.EqualTo(("abcde fghjk", "203.0.113.7")));
        }

        [TestCase("waiting")]
        [TestCase("not_approved")]
        [TestCase("busy")]
        [TestCase("closed")]
        public async Task StatusKnowsTheOtherWordsOfTheContract(string outcome)
        {
            m_service.StatusReply = "{\"outcome\":\"" + outcome + "\"}";

            Assert.That((await Client().StatusAsync("203.0.113.7", "x", CancellationToken.None)).Outcome, Is.EqualTo(outcome));
        }

        [TestCase("{\"outcome\":\"approved\"}", 200)]
        [TestCase("{\"outcome\":\"approved\",\"first\":\"Alice\",\"last\":5,\"name\":\"Alice\"}", 200)]
        [TestCase("{\"outcome\":\"something_new\"}", 200)]
        [TestCase("{\"outcome\":\"error\"}", 500)]
        [TestCase("garbage", 200)]
        public async Task StatusAnythingElseIsNoAnswer(string reply, int status)
        {
            m_service.StatusReply = reply;
            m_service.StatusStatus = status;

            Assert.That((await Client().StatusAsync("203.0.113.7", "x", CancellationToken.None)).Outcome, Is.EqualTo("unavailable"));
        }

        [Test]
        public async Task NeitherTheCodeNorTheNoteNorTheNameIsLoggedWhateverGoesWrongWithTheNewCalls()
        {
            using (Halcyon.ServiceHost.Tests.Contract.LogCapture log = new Halcyon.ServiceHost.Tests.Contract.LogCapture())
            {
                m_service.ApplyStatus = 500;
                m_service.StatusStatus = 500;
                m_service.ApplyReply = m_service.StatusReply = "{\"outcome\":\"error\",\"detail\":\"reply-body-marker\"}";
                await Client().ApplyAsync("203.0.113.7", "Typedfirst", "Typedlast", "typed-note-marker", CancellationToken.None);
                await Client().StatusAsync("203.0.113.7", "TYPED-CODE-MARKER", CancellationToken.None);
                await Client("http://127.0.0.1:" + Halcyon.IntegrationTests.ChildProcess.FreeTcpPort()).ApplyAsync("203.0.113.7", "Typedfirst", "Typedlast", "typed-note-marker", CancellationToken.None);

                string all = log.Text();
                foreach (string never in new[] { FakeAccountService.Token, "reply-body-marker", "Typedfirst", "Typedlast", "typed-note-marker", "TYPED-CODE-MARKER" })
                    Assert.That(all, Does.Not.Contain(never));
            }
        }

        [Test]
        public async Task WithNoTokenTheNewCallsMakeNoCall()
        {
            AccountServiceClient unconfigured = new AccountServiceClient(m_service.BaseUrl, String.Empty);

            Assert.That((await unconfigured.ApplyAsync("203.0.113.7", "Alice", "Jones", "", CancellationToken.None)).Outcome, Is.EqualTo("unavailable"));
            Assert.That((await unconfigured.StatusAsync("203.0.113.7", "x", CancellationToken.None)).Outcome, Is.EqualTo("unavailable"));
            Assert.That(m_service.Calls, Is.Empty);
        }
    }
}
