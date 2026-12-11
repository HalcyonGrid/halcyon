using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Communications.Services;
using Halcyon.Grid.UserServer.Modules;
using Halcyon.SharedStore;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.UserServer.Tests.WebSession
{
    /// <summary>A user data layer that knows one account, its agent row and its name: what a session check reads.</summary>
    internal sealed class FakeSessionUsers : UserProfileManager
    {
        public UserProfileData Profile;
        public UserAgentData Agent;
        public bool AgentReadFails;
        public int AgentReads;

        public FakeSessionUsers() : base(null) { }

        public override UserProfileData GetUserProfile(UUID uuid, bool forceRefresh)
        {
            return Profile != null && Profile.ID == uuid ? Profile : null;
        }

        public override UserAgentData ReadAgentSession(UUID agent)
        {
            AgentReads++;
            if (AgentReadFails)
                throw new InvalidOperationException("the agents table could not be read");
            return Agent != null && Agent.ProfileID == agent ? Agent : null;
        }

        public override UserProfileData SetupMasterUser(string firstName, string lastName) { throw new NotSupportedException(); }
        public override UserProfileData SetupMasterUser(string firstName, string lastName, string password) { throw new NotSupportedException(); }
        public override UserProfileData SetupMasterUser(UUID uuid) { throw new NotSupportedException(); }
    }

    /// <summary>The regions' host names, as the guard reads them from the grid's tables; <see cref="Reads"/> counts the reads.</summary>
    internal sealed class FakeRegionHosts : IRegionHostSource
    {
        public List<string> Names = new List<string>();
        public bool Fails;
        public int Reads;

        public IReadOnlyList<string> Hosts()
        {
            Reads++;
            if (Fails)
                throw new InvalidOperationException("the regions table could not be read");
            return Names.ToArray();
        }
    }

    /// <summary>A store that counts what it is asked, and can be made to fail as an unreachable shared store does.</summary>
    internal sealed class CountingWebSessionStore : IWebSessionStore
    {
        private readonly IWebSessionStore m_inner;
        public int Calls;
        public bool Away;

        public CountingWebSessionStore(IWebSessionStore inner) { m_inner = inner; }

        private void Enter()
        {
            Calls++;
            if (Away)
                throw new SharedStoreUnavailableException();
        }

        public void PutSignIn(string tokenHash, Guid account, Guid loginSession, TimeSpan life) { Enter(); m_inner.PutSignIn(tokenHash, account, loginSession, life); }
        public SignInTake TakeSignIn(string tokenHash, string sessionHash, TimeSpan markLife) { Enter(); return m_inner.TakeSignIn(tokenHash, sessionHash, markLife); }
        public bool OpenSession(string tokenHash, string sessionHash, WebSessionRecord record, TimeSpan life) { Enter(); return m_inner.OpenSession(tokenHash, sessionHash, record, life); }
        public WebSessionRecord FindSession(string sessionHash) { Enter(); return m_inner.FindSession(sessionHash); }
        public bool EndSession(string sessionHash) { Enter(); return m_inner.EndSession(sessionHash); }
        public int EndLoginSession(Guid account, Guid loginSession) { Enter(); return m_inner.EndLoginSession(account, loginSession); }
        public int EndAccount(Guid account) { Enter(); return m_inner.EndAccount(account); }
    }

    /// <summary>
    /// The browser session's logic (ADR 0051 decision 10, brief 123 item C4 stage 1): the sign-in token a login may carry, its exchange for a session, the session's check against the account's current login session, and
    /// every way a session ends. The conditions that must hold before a login carries <c>openid_url</c> are each tested with the one log line that names the setting.
    /// </summary>
    [TestFixture]
    public sealed class WebSessionServiceTests
    {
        private static readonly Regex TokenShape = new Regex("^token=[A-Za-z0-9_-]{43}$");
        private static readonly Regex ValueShape = new Regex("^[A-Za-z0-9_-]{43}$");

        private ManualTimeProvider m_time;
        private MemoryWebSessionStore m_memory;
        private CountingWebSessionStore m_store;
        private FakeSessionUsers m_users;
        private FakeRegionHosts m_hosts;
        private WebSessionSettings m_settings;
        private UUID m_account, m_login;
        private bool m_accountService;
        private string m_publicUrl;
        private string m_profileSetting;

        [SetUp]
        public void SetUp()
        {
            m_time = new ManualTimeProvider();
            m_memory = new MemoryWebSessionStore(m_time);
            m_store = new CountingWebSessionStore(m_memory);
            m_account = UUID.Random();
            m_login = UUID.Random();
            m_users = new FakeSessionUsers
            {
                Profile = new UserProfileData { ID = m_account, FirstName = "Alice", SurName = "Jones" },
                Agent = new UserAgentData { ProfileID = m_account, SessionID = m_login, AgentOnline = true },
            };
            m_hosts = new FakeRegionHosts { Names = { "sim.example.org" } };
            m_settings = new WebSessionSettings { Enabled = true };
            m_accountService = true;
            m_publicUrl = "https://grid.example.org";
            m_profileSetting = null;
        }

        private WebSessionService Service()
        {
            WebSessionPreconditions conditions = new WebSessionPreconditions(m_settings, m_accountService, m_publicUrl, m_profileSetting, m_hosts, m_time);
            return new WebSessionService(m_settings, m_store, m_users, conditions, m_time);
        }

        private static JsonElement Body(object body)
        {
            return JsonDocument.Parse(JsonSerializer.Serialize(body)).RootElement.Clone();
        }

        private static string Field(AccountServiceAnswer answer, string name)
        {
            return answer.Fields != null && answer.Fields.TryGetValue(name, out object value) ? (string)value : null;
        }

        private static string RawOf(WebSignIn signIn)
        {
            return signIn.Token.Substring("token=".Length);
        }

        private (WebSessionService Service, string Session, string AntiForgery) SignedIn()
        {
            WebSessionService service = Service();
            WebSignIn signIn = service.Issue(m_account, m_login);
            AccountServiceAnswer exchange = service.Exchange(Body(new { token = RawOf(signIn) }));
            Assert.That(exchange.Outcome, Is.EqualTo("ok"));
            return (service, Field(exchange, "session"), Field(exchange, "anti_forgery"));
        }

        // The sign-in token

        [Test]
        public void ALoginWithEveryConditionMetCarriesTheAddressAndATokenOf43Characters()
        {
            WebSignIn signIn = Service().Issue(m_account, m_login);

            Assert.That(signIn, Is.Not.Null);
            Assert.That(signIn.Url, Is.EqualTo("https://grid.example.org/session"));
            Assert.That(signIn.Token, Does.Match(TokenShape));
        }

        [Test]
        public void TwoTokensAreNeverTheSame()
        {
            WebSessionService service = Service();

            Assert.That(service.Issue(m_account, m_login).Token, Is.Not.EqualTo(service.Issue(m_account, m_login).Token));
        }

        [Test]
        public void TheStoreIsGivenTheHashOfTheTokenAndNeverTheToken()
        {
            WebSignIn signIn = Service().Issue(m_account, m_login);

            Assert.That(m_memory.TakeSignIn(RawOf(signIn), WebSessionRules.Hash(WebSessionRules.NewValue()), TimeSpan.FromSeconds(120)).Outcome, Is.EqualTo(SignInTakeOutcome.Unknown), "the raw token is not a key");
            Assert.That(m_memory.TakeSignIn(WebSessionRules.Hash(RawOf(signIn)), WebSessionRules.Hash(WebSessionRules.NewValue()), TimeSpan.FromSeconds(120)).Outcome, Is.EqualTo(SignInTakeOutcome.Taken));
        }

        [Test]
        public void ATokenLivesForSigninTokenSecondsAndNoLonger()
        {
            m_settings.SignInTokenSeconds = 30;
            WebSessionService service = Service();
            WebSignIn fresh = service.Issue(m_account, m_login);
            WebSignIn stale = service.Issue(m_account, m_login);

            m_time.Advance(TimeSpan.FromSeconds(29));
            Assert.That(service.Exchange(Body(new { token = RawOf(fresh) })).Outcome, Is.EqualTo("ok"));
            m_time.Advance(TimeSpan.FromSeconds(2));

            Assert.That(service.Exchange(Body(new { token = RawOf(stale) })).Outcome, Is.EqualTo("no_session"));
        }

        [Test]
        public void WithTheSwitchOffNothingIsIssuedAndNothingIsSaid()
        {
            m_settings.Enabled = false;
            using LogCapture log = new LogCapture();

            WebSignIn signIn = Service().Issue(m_account, m_login);

            Assert.That(signIn, Is.Null);
            Assert.That(m_store.Calls, Is.EqualTo(0));
            Assert.That(log.Lines.Where(l => l.Contains("[WEBSESSION]")), Is.Empty);
        }

        private static IEnumerable<TestCaseData> MissingConditions()
        {
            yield return new TestCaseData("no account service token", "[AccountService] token");
            yield return new TestCaseData("no public url", "[GridPages] public_url");
            yield return new TestCaseData("an http address", "[WebSession] allow_plain_http");
            yield return new TestCaseData("a web profile address", "profile_server_uri");
            yield return new TestCaseData("a region on the pages' host", "[Network] public_url");
            yield return new TestCaseData("a region under the pages' host", "[Network] public_url");
            yield return new TestCaseData("a region host that cannot be read", "regions table");
        }

        private void Break(string condition)
        {
            switch (condition)
            {
                case "no account service token": m_accountService = false; break;
                case "no public url": m_publicUrl = null; break;
                case "an http address": m_publicUrl = "http://grid.example.org"; break;
                case "a web profile address": m_profileSetting = "profile_server_uri in UserServer_Config.xml"; break;
                case "a region on the pages' host": m_hosts.Names.Add("grid.example.org"); break;
                case "a region under the pages' host": m_hosts.Names.Add("east.grid.example.org"); break;
                case "a region host that cannot be read": m_hosts.Fails = true; break;
                default: throw new ArgumentException(condition);
            }
        }

        [TestCaseSource(nameof(MissingConditions))]
        public void EachMissingConditionGivesALoginWithoutTheFieldsAndOneLineThatNamesTheSetting(string condition, string setting)
        {
            Break(condition);
            WebSessionService service = Service();
            using LogCapture log = new LogCapture();

            WebSignIn signIn = service.Issue(m_account, m_login);
            WebSignIn again = service.Issue(m_account, m_login);

            Assert.That(signIn, Is.Null);
            Assert.That(again, Is.Null);
            string[] lines = log.Lines.Where(l => l.Contains("[WEBSESSION]")).ToArray();
            Assert.That(lines, Has.Length.EqualTo(1), "said once, not at every login: " + String.Join(" | ", lines));
            Assert.That(lines[0], Does.Contain(setting));
            Assert.That(m_store.Calls, Is.EqualTo(0), "nothing is stored for a token nobody will be given");
        }

        [Test]
        public void APlainHttpAddressIsFineOnADeveloperGridThatSaysSo()
        {
            m_publicUrl = "http://localhost:8009";
            m_settings.AllowPlainHttp = true;

            WebSignIn signIn = Service().Issue(m_account, m_login);

            Assert.That(signIn.Url, Is.EqualTo("http://localhost:8009/session"));
        }

        [Test]
        public void ARegionOnAnotherNameWhoseEndLooksLikeThePagesNameIsNotUnderIt()
        {
            m_hosts.Names.Add("notgrid.example.org");
            m_hosts.Names.Add("grid.example.org.evil.example");

            Assert.That(Service().Issue(m_account, m_login), Is.Not.Null, "under means a label boundary: evilgrid.example.org is another host");
        }

        [Test]
        public void TheRegionsHostsAreReadThroughACacheOfAtMostSixtySecondsAndAReadAfterItIsFresh()
        {
            WebSessionService service = Service();
            service.Issue(m_account, m_login);
            service.Issue(m_account, m_login);
            Assert.That(m_hosts.Reads, Is.EqualTo(1));

            m_hosts.Names.Add("grid.example.org");
            m_time.Advance(TimeSpan.FromSeconds(59));
            Assert.That(service.Issue(m_account, m_login), Is.Not.Null, "within the cache the old list is believed");
            m_time.Advance(TimeSpan.FromSeconds(2));

            Assert.That(service.Issue(m_account, m_login), Is.Null);
            Assert.That(m_hosts.Reads, Is.EqualTo(2));
            Assert.That(WebSessionPreconditions.RegionCacheSeconds, Is.LessThanOrEqualTo(60));
        }

        [Test]
        public void TheLineIsSaidAgainWhenAConditionComesBackAfterBeingMet()
        {
            WebSessionService service = Service();
            using LogCapture log = new LogCapture();
            m_hosts.Names.Add("grid.example.org");
            service.Issue(m_account, m_login);
            m_hosts.Names.Remove("grid.example.org");
            m_time.Advance(TimeSpan.FromSeconds(61));
            Assert.That(service.Issue(m_account, m_login), Is.Not.Null);
            m_hosts.Names.Add("grid.example.org");
            m_time.Advance(TimeSpan.FromSeconds(61));
            service.Issue(m_account, m_login);

            Assert.That(log.Lines.Count(l => l.Contains("[WEBSESSION]") && l.Contains("[Network] public_url")), Is.EqualTo(2));
        }

        [Test]
        public void WithTheStoreAwayTheLoginGetsNoTokenAndASingleLineThatNamesNoSecret()
        {
            WebSessionService service = Service();
            m_store.Away = true;
            using LogCapture log = new LogCapture();

            WebSignIn signIn = service.Issue(m_account, m_login);

            Assert.That(signIn, Is.Null);
            string[] lines = log.Lines.Where(l => l.Contains("[WEBSESSION]")).ToArray();
            Assert.That(lines, Has.Length.EqualTo(1));
            Assert.That(lines[0], Does.Contain("shared store"));
        }

        [Test]
        public void NoLineEverHoldsATokenASessionValueOrAHashOfEither()
        {
            WebSessionService service = Service();
            using LogCapture log = new LogCapture();
            WebSignIn signIn = service.Issue(m_account, m_login);
            string session = Field(service.Exchange(Body(new { token = RawOf(signIn) })), "session");
            service.Exchange(Body(new { token = RawOf(signIn) }));
            service.Check(Body(new { session }));
            service.End(Body(new { session }));

            Assert.That(log.All, Does.Not.Contain(RawOf(signIn)).And.Not.Contain(session)
                .And.Not.Contain(WebSessionRules.Hash(RawOf(signIn))).And.Not.Contain(WebSessionRules.Hash(session)));
        }

        // The exchange

        [Test]
        public void AGoodTokenIsExchangedForASessionAndAnAntiForgeryValueOfTheShapeTheCookieNeeds()
        {
            WebSessionService service = Service();
            WebSignIn signIn = service.Issue(m_account, m_login);

            AccountServiceAnswer answer = service.Exchange(Body(new { token = RawOf(signIn) }));

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((200, "ok")));
            Assert.That(Field(answer, "session"), Does.Match(ValueShape));
            Assert.That(Field(answer, "anti_forgery"), Does.Match(ValueShape));
            Assert.That(Field(answer, "session"), Is.Not.EqualTo(Field(answer, "anti_forgery")));
        }

        [Test]
        public void TheSecondPostOfATokenIsAReplayWhichEndsTheSessionTheFirstMade()
        {
            (WebSessionService service, string session, _) = SignedIn();
            // the first post's token is the one issued by SignedIn: replay it through a second issue is not the same, so issue and post twice by hand
            WebSignIn signIn = service.Issue(m_account, m_login);
            string raw = RawOf(signIn);
            AccountServiceAnswer first = service.Exchange(Body(new { token = raw }));
            Assert.That(service.Check(Body(new { session = Field(first, "session") })).Outcome, Is.EqualTo("ok"));

            AccountServiceAnswer second = service.Exchange(Body(new { token = raw }));

            Assert.That(second.Outcome, Is.EqualTo("no_session"));
            Assert.That(service.Check(Body(new { session = Field(first, "session") })).Outcome, Is.EqualTo("no_session"), "one of the two posters was not the viewer");
            Assert.That(session, Is.Not.Null);
        }

        [Test]
        public void ATokenWhoseLoginSessionIsNoLongerTheAccountsCurrentOneMakesNoSession()
        {
            WebSessionService service = Service();
            WebSignIn signIn = service.Issue(m_account, m_login);
            m_users.Agent = new UserAgentData { ProfileID = m_account, SessionID = UUID.Random(), AgentOnline = true };

            Assert.That(service.Exchange(Body(new { token = RawOf(signIn) })).Outcome, Is.EqualTo("no_session"));
        }

        [Test]
        public void ATokenOfAnAccountThatIsOfflineMakesNoSession()
        {
            WebSessionService service = Service();
            WebSignIn signIn = service.Issue(m_account, m_login);
            m_users.Agent.AgentOnline = false;

            Assert.That(service.Exchange(Body(new { token = RawOf(signIn) })).Outcome, Is.EqualTo("no_session"));
        }

        [TestCase("")]
        [TestCase("short")]
        [TestCase("token=")]
        [TestCase("a b c d e f g h i j k l m n o p q r s t u v w x y z")]
        [TestCase("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
        [TestCase("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA+")]
        [TestCase("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
        public void ATokenThatCannotBeOneIsRefusedWithoutAskingTheStore(string text)
        {
            Assert.That(Service().Exchange(Body(new { token = text })).Outcome, Is.EqualTo("no_session"));
            Assert.That(m_store.Calls, Is.EqualTo(0), "a made-up string costs the store nothing");
        }

        [TestCase("{}")]
        [TestCase("{\"token\": 5}")]
        [TestCase("{\"token\": null}")]
        [TestCase("[]")]
        public void ABodyThatIsNotACallOfTheRouteIs400AndQuotesNothing(string json)
        {
            AccountServiceAnswer answer = Service().Exchange(JsonDocument.Parse(json).RootElement.Clone());

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((400, "bad_request")));
            Assert.That(answer.Fields, Is.Null.Or.Empty);
        }

        [Test]
        public void AnExchangeWithNoBodyIs400()
        {
            Assert.That(Service().Exchange(null).Status, Is.EqualTo(400));
        }

        [Test]
        public void WithTheStoreAwayAnExchangeIsNoSession()
        {
            WebSessionService service = Service();
            WebSignIn signIn = service.Issue(m_account, m_login);
            m_store.Away = true;

            AccountServiceAnswer answer = service.Exchange(Body(new { token = RawOf(signIn) }));

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((200, "no_session")));
        }

        [Test]
        public void ARegionThatRegisteredOnThePagesHostSinceTheTokenWasIssuedMakesNoSessionEither()
        {
            WebSessionService service = Service();
            WebSignIn signIn = service.Issue(m_account, m_login);
            m_hosts.Names.Add("grid.example.org");
            m_time.Advance(TimeSpan.FromSeconds(61));

            Assert.That(service.Exchange(Body(new { token = RawOf(signIn) })).Outcome, Is.EqualTo("no_session"));
        }

        [Test]
        public void WithTheSwitchOffAnExchangeAndACheckAreNoSessionAndTouchNothing()
        {
            (WebSessionService on, string session, _) = SignedIn();
            m_settings.Enabled = false;
            int calls = m_store.Calls;
            WebSessionService off = Service();

            Assert.That(off.Exchange(Body(new { token = WebSessionRules.NewValue() })).Outcome, Is.EqualTo("no_session"));
            Assert.That(off.Check(Body(new { session })).Outcome, Is.EqualTo("no_session"));
            Assert.That(m_store.Calls, Is.EqualTo(calls));
            Assert.That(on, Is.Not.Null);
        }

        // The check

        [Test]
        public void ACheckOfAGoodSessionSaysWhoAndGivesTheAntiForgeryValueAndReadsTheAgentRowOnce()
        {
            (WebSessionService service, string session, string antiForgery) = SignedIn();
            int reads = m_users.AgentReads;

            AccountServiceAnswer answer = service.Check(Body(new { session }));

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((200, "ok")));
            Assert.That(Field(answer, "account"), Is.EqualTo(m_account.ToString()));
            Assert.That(Field(answer, "name"), Is.EqualTo("Alice Jones"));
            Assert.That(Field(answer, "anti_forgery"), Is.EqualTo(antiForgery));
            Assert.That(m_users.AgentReads - reads, Is.EqualTo(1), "one read of the agents row per page");
            Assert.That(answer.Fields.Keys, Is.EquivalentTo(new[] { "account", "name", "anti_forgery" }), "nothing else of the account leaves the user server");
        }

        [Test]
        public void ALoginAgainMakesTheOldSessionsCheckFail()
        {
            (WebSessionService service, string session, _) = SignedIn();
            m_users.Agent = new UserAgentData { ProfileID = m_account, SessionID = UUID.Random(), AgentOnline = true };

            Assert.That(service.Check(Body(new { session })).Outcome, Is.EqualTo("no_session"));
        }

        [Test]
        public void AnAgentMarkedOfflineMakesTheCheckFail()
        {
            (WebSessionService service, string session, _) = SignedIn();
            m_users.Agent.AgentOnline = false;

            Assert.That(service.Check(Body(new { session })).Outcome, Is.EqualTo("no_session"));
        }

        [Test]
        public void AnAccountWithNoAgentRowHasNoSession()
        {
            (WebSessionService service, string session, _) = SignedIn();
            m_users.Agent = null;

            Assert.That(service.Check(Body(new { session })).Outcome, Is.EqualTo("no_session"));
        }

        [Test]
        public void ASessionIsGoodForMaxHoursAndNoLonger()
        {
            m_settings.MaxHours = 2;
            (WebSessionService service, string session, _) = SignedIn();

            m_time.Advance(TimeSpan.FromMinutes(119));
            Assert.That(service.Check(Body(new { session })).Outcome, Is.EqualTo("ok"));
            m_time.Advance(TimeSpan.FromMinutes(2));

            Assert.That(service.Check(Body(new { session })).Outcome, Is.EqualTo("no_session"));
        }

        [Test]
        public void ASessionAlreadyOlderThanALoweredMaxHoursIsNotGoodEvenWhileTheStoreStillHoldsIt()
        {
            (WebSessionService service, string session, _) = SignedIn();
            m_time.Advance(TimeSpan.FromHours(3));
            m_settings.MaxHours = 2;

            Assert.That(service.Check(Body(new { session })).Outcome, Is.EqualTo("no_session"));
        }

        [Test]
        public void ACheckWhenTheAgentRowCannotBeReadFailsClosed()
        {
            (WebSessionService service, string session, _) = SignedIn();
            m_users.AgentReadFails = true;

            using LogCapture log = new LogCapture();
            Assert.That(service.Check(Body(new { session })).Outcome, Is.EqualTo("no_session"));
            Assert.That(log.All, Does.Not.Contain(session));
        }

        [Test]
        public void WithTheStoreAwayACheckIsNoSession()
        {
            (WebSessionService service, string session, _) = SignedIn();
            m_store.Away = true;

            AccountServiceAnswer answer = service.Check(Body(new { session }));

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((200, "no_session")));
        }

        [TestCase("")]
        [TestCase("not a cookie value")]
        [TestCase("halcyon_session=AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
        public void ACheckOfAValueThatCannotBeASessionIsNoSessionWithoutAskingTheStoreOrTheAgentRow(string text)
        {
            int reads = m_users.AgentReads;

            Assert.That(Service().Check(Body(new { session = text })).Outcome, Is.EqualTo("no_session"));
            Assert.That(m_store.Calls, Is.EqualTo(0));
            Assert.That(m_users.AgentReads, Is.EqualTo(reads));
        }

        [Test]
        public void AnUnknownButWellFormedValueIsNoSessionAndNeverReadsTheAgentRow()
        {
            int reads = m_users.AgentReads;

            Assert.That(Service().Check(Body(new { session = WebSessionRules.NewValue() })).Outcome, Is.EqualTo("no_session"));
            Assert.That(m_users.AgentReads, Is.EqualTo(reads));
        }

        // Ending

        [Test]
        public void SigningOutEndsTheSessionAndSaysOkWhetherOrNotThereWasOne()
        {
            (WebSessionService service, string session, _) = SignedIn();

            Assert.That(service.End(Body(new { session })).Outcome, Is.EqualTo("ok"));
            Assert.That(service.Check(Body(new { session })).Outcome, Is.EqualTo("no_session"));
            Assert.That(service.End(Body(new { session })).Outcome, Is.EqualTo("ok"));
            Assert.That(service.End(Body(new { session = WebSessionRules.NewValue() })).Outcome, Is.EqualTo("ok"));
        }

        [Test]
        public void EndingALoginSessionEndsItsSessions()
        {
            (WebSessionService service, string session, _) = SignedIn();

            service.EndLoginSession(m_account, m_login);

            Assert.That(service.Check(Body(new { session })).Outcome, Is.EqualTo("no_session"));
        }

        [Test]
        public void EndingAnAccountEndsEverySessionItHasAndCountsThem()
        {
            WebSessionService service = Service();
            string first = Field(service.Exchange(Body(new { token = RawOf(service.Issue(m_account, m_login)) })), "session");
            string second = Field(service.Exchange(Body(new { token = RawOf(service.Issue(m_account, m_login)) })), "session");

            int ended = service.EndAccount(m_account);

            Assert.That(ended, Is.EqualTo(2));
            Assert.That(service.Check(Body(new { session = first })).Outcome, Is.EqualTo("no_session"));
            Assert.That(service.Check(Body(new { session = second })).Outcome, Is.EqualTo("no_session"));
        }

        [Test]
        public void AnEndingWithTheStoreAwayIsLoggedWithoutTheIdOfASessionAndNeverThrows()
        {
            WebSessionService service = Service();
            m_store.Away = true;
            using LogCapture log = new LogCapture();

            Assert.DoesNotThrow(() => service.EndAccount(m_account));
            Assert.DoesNotThrow(() => service.EndLoginSession(m_account, m_login));

            Assert.That(log.Lines.Any(l => l.Contains("[WEBSESSION]")), Is.True, "the operator is told that sessions may still stand");
        }
    }
}
