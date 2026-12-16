using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using NUnit.Framework;

namespace Halcyon.GridPages.Tests
{
    /// <summary>The layout's memory of the user server's answer to "is the sign-in page on?" (ADR 0051, the note of 2026-12-15): kept for fifteen seconds, asked once at a time, and a way to ask that fails is off.</summary>
    [TestFixture]
    public class AccountBarTests
    {
        private FakeAccountService m_service;
        private FakeTime m_time;

        [SetUp]
        public void Start()
        {
            m_service = new FakeAccountService { SignInOn = true };
            m_time = new FakeTime();
        }

        [TearDown]
        public async Task Stop()
        {
            await m_service.DisposeAsync();
        }

        private AccountBar Bar(AccountServiceClient client = null)
        {
            return new AccountBar(client ?? new AccountServiceClient(m_service.BaseUrl, FakeAccountService.Token), new UnknownSessions(m_time), m_time);
        }

        [Test]
        public async Task TheAnswerIsKeptForFifteenSecondsAndThenAskedAgain()
        {
            AccountBar bar = Bar();

            Assert.That(await bar.SignInIsOnAsync(CancellationToken.None), Is.True);
            m_service.SignInOn = false;
            m_time.Advance(TimeSpan.FromSeconds(14));
            Assert.That(await bar.SignInIsOnAsync(CancellationToken.None), Is.True, "still the answer of a moment ago");
            Assert.That(m_service.OptionsCalls, Has.Count.EqualTo(1));

            m_time.Advance(TimeSpan.FromSeconds(2));
            Assert.That(await bar.SignInIsOnAsync(CancellationToken.None), Is.False);
            Assert.That(m_service.OptionsCalls, Has.Count.EqualTo(2));
        }

        [Test]
        public async Task AFailureToAskIsOffForTheWindowAndTheNextWindowAsksAgain()
        {
            m_service.SignInStatus = 500;
            AccountBar bar = Bar();

            Assert.That(await bar.SignInIsOnAsync(CancellationToken.None), Is.False);
            Assert.That(await bar.SignInIsOnAsync(CancellationToken.None), Is.False);
            Assert.That(m_service.OptionsCalls, Has.Count.EqualTo(1), "a user server that is down is asked once, not once for each page");

            m_service.SignInStatus = 200;
            m_time.Advance(TimeSpan.FromSeconds(16));
            Assert.That(await bar.SignInIsOnAsync(CancellationToken.None), Is.True);
        }

        [Test]
        public async Task AnUnconfiguredClientIsOffAndIsAskedAgainWhenTheWindowEndsNotStuck()
        {
            AccountBar bar = Bar(new AccountServiceClient(String.Empty, String.Empty));

            Assert.That(await bar.SignInIsOnAsync(CancellationToken.None), Is.False);
            m_time.Advance(TimeSpan.FromSeconds(16));
            Assert.That(await bar.SignInIsOnAsync(CancellationToken.None), Is.False);
            Assert.That(m_service.AllCalls, Is.Empty);
        }

        [Test]
        public async Task RequestsThatArriveWhileTheQuestionIsOutShareItsAnswer()
        {
            m_service.Hang = true;
            AccountBar bar = Bar();

            Task<bool>[] all = Enumerable.Range(0, 8).Select(_ => bar.SignInIsOnAsync(CancellationToken.None)).ToArray();
            bool[] answers = await Task.WhenAll(all);

            Assert.That(answers, Is.All.False);
            Assert.That(m_service.OptionsCalls, Has.Count.EqualTo(1), "eight requests, one question");
        }

        private static DefaultHttpContext RequestWith(string cookie)
        {
            DefaultHttpContext context = new DefaultHttpContext();
            context.Request.Headers.Cookie = "halcyon_session=" + cookie;
            context.Request.Path = "/terms";
            return context;
        }

        private static string MadeUpCookie(int i)
        {
            return i.ToString("D43");
        }

        [Test]
        public async Task ACopyAsksAtMostFiftyFreshSessionQuestionsASecondAndTheRestGetTheSignInLinkWithNoQuestion()
        {
            AccountBar bar = Bar();

            for (int i = 0; i < 80; i++)
            {
                AccountBarState state = await bar.StateAsync(RequestWith(MadeUpCookie(i)), "/terms");
                Assert.That(state.SignedIn, Is.False);
                Assert.That(state.Html, Does.Contain("Sign in"));
            }

            Assert.That(m_service.SessionCalls("check"), Has.Count.EqualTo(AccountBar.FreshChecksPerSecond), "a flood of made-up cookies costs the user server fifty reads a second");

            m_time.Advance(TimeSpan.FromMilliseconds(1100));
            await bar.StateAsync(RequestWith(MadeUpCookie(500)), "/terms");
            Assert.That(m_service.SessionCalls("check"), Has.Count.EqualTo(AccountBar.FreshChecksPerSecond + 1), "the next second asks again");
        }

        [Test]
        public async Task ACookieTheMemoryHoldsCostsNeitherAQuestionNorAPlaceInTheLimit()
        {
            AccountBar bar = Bar();

            for (int i = 0; i < 200; i++)
                await bar.StateAsync(RequestWith(MadeUpCookie(1)), "/terms");

            Assert.That(m_service.SessionCalls("check"), Has.Count.EqualTo(1));
        }

        [Test]
        public async Task AUserServerThatCannotAnswerIsAskedOnceASecondAndNotOnceForEachPage()
        {
            AccountBar bar = Bar();
            Assert.That(await bar.SignInIsOnAsync(CancellationToken.None), Is.True);
            m_service.SessionStatus = 500;

            for (int i = 0; i < 20; i++)
                Assert.That((await bar.StateAsync(RequestWith(MadeUpCookie(i)), "/terms")).SignedIn, Is.False);
            Assert.That(m_service.SessionCalls("check"), Has.Count.EqualTo(1), "one wait for the whole second");

            m_time.Advance(TimeSpan.FromMilliseconds(1100));
            await bar.StateAsync(RequestWith(MadeUpCookie(99)), "/terms");
            Assert.That(m_service.SessionCalls("check"), Has.Count.EqualTo(2));
        }

        [TestCase("/terms", "/terms")]
        [TestCase("/account", "/account")]
        [TestCase("/nope", "/account")]
        [TestCase("//evil", "/account")]
        [TestCase(null, "/account")]
        public void OnlyThePagesOwnPagesAreReturnPages(string asked, string expected)
        {
            Assert.That(AccountBar.ReturnPath(asked), Is.EqualTo(expected));
        }

        [Test]
        public void TheLinkOfAPageThatIsNoReturnPageCarriesNoReturnPage()
        {
            Assert.That(AccountBar.SignedOut("../", "/signup/status"), Is.EqualTo("<p class=\"note\"><a href=\"../account/sign-in\">Sign in</a></p>"));
        }
    }
}
