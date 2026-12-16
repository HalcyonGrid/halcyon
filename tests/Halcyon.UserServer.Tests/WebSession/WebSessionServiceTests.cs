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

        public override UserProfileData GetUserProfileFromStorage(UUID uuid)
        {
            return GetUserProfile(uuid, true);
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
        public int EndAccountExcept(Guid account, string keepSessionHash) { Enter(); return m_inner.EndAccountExcept(account, keepSessionHash); }
        public void OpenPageSession(string sessionHash, WebSessionRecord record, TimeSpan life) { Enter(); m_inner.OpenPageSession(sessionHash, record, life); }
        public void PutSignInStep(string stepHash, Guid account, int tries, string binding, TimeSpan life) { Enter(); m_inner.PutSignInStep(stepHash, account, tries, binding, life); }
        public SignInStep? TakeSignInStep(string stepHash) { Enter(); return m_inner.TakeSignInStep(stepHash); }

        /// <summary>The page-made sessions' generation the store says; <see cref="PageGenerationAway"/> makes only that read fail.</summary>
        public long PageGeneration;
        public bool PageGenerationAway;

        public long ReadPageGeneration()
        {
            if (Away || PageGenerationAway)
                throw new SharedStoreUnavailableException();
            return PageGeneration;
        }

        /// <summary>The generation the store says (not counted in <see cref="Calls"/>: it is read once per service and kept); <see cref="GenerationAway"/> makes only that read fail.</summary>
        public long Generation;
        public bool GenerationAway;
        public int GenerationReads;

        public long ReadGeneration()
        {
            GenerationReads++;
            if (Away || GenerationAway)
                throw new SharedStoreUnavailableException();
            return Generation;
        }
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
            m_counters = null;
        }

        private Halcyon.Security.IThrottleCounters m_counters;

        private WebSessionService Service()
        {
            WebSessionPreconditions conditions = new WebSessionPreconditions(m_settings, m_accountService, m_publicUrl, m_profileSetting, m_hosts, m_time);
            return new WebSessionService(m_settings, m_store, m_users, conditions, m_time, m_counters);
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

        // The generation (review L3 of item C4)

        [Test]
        public void ASessionRecordsTheGenerationTheServiceKept()
        {
            m_store.Generation = 3;

            (WebSessionService _, string session, string _) = SignedIn();

            Assert.That(m_memory.FindSession(WebSessionRules.Hash(session)).Generation, Is.EqualTo(3));
        }

        [Test]
        public void ASessionOfAnEarlierGenerationIsNoSessionAndIsEnded()
        {
            m_store.Generation = 0;
            (WebSessionService _, string session, string _) = SignedIn();
            Assert.That(m_memory.FindSession(WebSessionRules.Hash(session)), Is.Not.Null);

            // A user server started with the switch off, and then with it on: it reads the raised generation.
            m_store.Generation = 1;
            WebSessionService later = Service();

            Assert.That(later.Identify(session), Is.Null);
            Assert.That(later.Check(Body(new { session })).Outcome, Is.EqualTo("no_session"));
            Assert.That(m_memory.FindSession(WebSessionRules.Hash(session)), Is.Null, "an old session is ended, so it does not come back whatever the generation does later");
        }

        [Test]
        public void TheGenerationIsReadOnceAndKept()
        {
            m_store.Generation = 2;
            (WebSessionService service, string session, string _) = SignedIn();

            m_store.Generation = 9;
            service.Identify(session);
            service.Identify(session);

            Assert.That(m_store.GenerationReads, Is.EqualTo(1), "one read for the life of the service");
            Assert.That(service.Identify(session), Is.Not.Null, "a generation raised meanwhile by another start does not end this service's own sessions");
        }

        [Test]
        public void AGenerationThatCannotBeReadMakesNoSessionLeavesTheTokenAndIsTriedAgain()
        {
            m_store.GenerationAway = true;
            WebSessionService service = Service();
            WebSignIn signIn = service.Issue(m_account, m_login);
            using LogCapture log = new LogCapture();

            AccountServiceAnswer first = service.Exchange(Body(new { token = RawOf(signIn) }));

            Assert.That(first.Outcome, Is.EqualTo("no_session"));
            Assert.That(log.Lines.Count(l => l.Contains("[WEBSESSION]")), Is.EqualTo(1), "said once");

            m_store.GenerationAway = false;
            AccountServiceAnswer second = service.Exchange(Body(new { token = RawOf(signIn) }));
            Assert.That(second.Outcome, Is.EqualTo("ok"), "the token was not used up by the refused try, and the read is tried again at the next call");
            Assert.That(m_store.GenerationReads, Is.EqualTo(2));
        }

        [Test]
        public void ASessionIsNotServedWhileTheGenerationCannotBeRead()
        {
            // The first read fails: the record found cannot be compared, so it is no session this time and it is not ended (nothing says it is old).
            m_store.Generation = 0;
            (WebSessionService _, string session, string _) = SignedIn();
            WebSessionService fresh = Service();
            m_store.GenerationAway = true;

            Assert.That(fresh.Check(Body(new { session })).Outcome, Is.EqualTo("no_session"));
            Assert.That(m_memory.FindSession(WebSessionRules.Hash(session)), Is.Not.Null);

            m_store.GenerationAway = false;
            Assert.That(fresh.Identify(session), Is.Not.Null);
        }

        [Test]
        public void LoadingTheGenerationAtStartSaysWhetherItWasRead()
        {
            WebSessionService service = Service();
            m_store.GenerationAway = true;
            Assert.That(service.LoadGeneration(), Is.False);

            m_store.GenerationAway = false;
            Assert.That(service.LoadGeneration(), Is.True);
            Assert.That(service.LoadGeneration(), Is.True);
            Assert.That(m_store.GenerationReads, Is.EqualTo(2), "read again only while it was not read");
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

        // What the account was when the session was made (review M2 of item C4)

        private void MakeAccountPasswordsLookLikeAnUpgradedAccount()
        {
            string placeholder = new string('a', 32);
            m_users.Profile.PasswordHash = placeholder;
            m_users.Profile.PasswordMarker = placeholder;
            m_users.Profile.PasswordSalt = String.Empty;
            m_users.Profile.PasswordHash2 = "$argon2id$v=19$m=65536,t=3,p=1$c29tZXNhbHQ$aGFzaA";
            m_users.Profile.PasswordScheme = 1;
            m_users.Profile.Email = "alice@example.org";
        }

        [Test]
        public void ASessionEndsWhenThePasswordIsChangedByAnyoneEvenWhenNobodyWasToldAndTheStoreWasAway()
        {
            MakeAccountPasswordsLookLikeAnUpgradedAccount();
            (WebSessionService service, string session, _) = SignedIn();

            // A password set while the store is unreachable: the ending hook cannot end the session, and the check must notice by itself.
            m_store.Away = true;
            Assert.That(service.EndAccount(m_account), Is.EqualTo(0));
            m_store.Away = false;
            string placeholder = new string('b', 32);
            m_users.Profile.PasswordHash = placeholder;
            m_users.Profile.PasswordMarker = placeholder;
            m_users.Profile.PasswordHash2 = "$argon2id$v=19$m=65536,t=3,p=1$b3RoZXJzYWx0$b3RoZXI";

            Assert.That(service.Check(Body(new { session })).Outcome, Is.EqualTo("no_session"));
            m_users.Profile.PasswordHash = new string('a', 32);
            m_users.Profile.PasswordMarker = new string('a', 32);
            Assert.That(service.Check(Body(new { session })).Outcome, Is.EqualTo("no_session"), "the session was ended, not just hidden, so the old password does not bring it back");
        }

        [Test]
        public void ASessionEndsWhenAWebsiteWritesANewLegacyHashOrSalt()
        {
            MakeAccountPasswordsLookLikeAnUpgradedAccount();
            (WebSessionService service, string session, _) = SignedIn();

            m_users.Profile.PasswordHash = "0123456789abcdef0123456789abcdef";   // the toolkit's own write: the hash now differs from the marker
            m_users.Profile.PasswordSalt = "toolkitsalt";

            Assert.That(service.Check(Body(new { session })).Outcome, Is.EqualTo("no_session"));
        }

        [Test]
        public void ASessionEndsWhenTheAccountIsBlockedByEitherMarker()
        {
            foreach (string how in new[] { "nopass", "salt" })
            {
                SetUp();
                MakeAccountPasswordsLookLikeAnUpgradedAccount();
                (WebSessionService service, string session, _) = SignedIn();

                if (how == "nopass")
                    m_users.Profile.PasswordHash = "NoPass";
                else
                    m_users.Profile.PasswordSalt = m_users.Profile.Email;

                Assert.That(service.Check(Body(new { session })).Outcome, Is.EqualTo("no_session"), how);
            }
        }

        [Test]
        public void ASessionEndsWhenTheAccountIsDeleted()
        {
            MakeAccountPasswordsLookLikeAnUpgradedAccount();
            (WebSessionService service, string session, _) = SignedIn();

            m_users.Profile.PasswordHash = "NoPass";
            m_users.Profile.PasswordSalt = String.Empty;
            m_users.Profile.PasswordHash2 = null;
            m_users.Profile.PasswordMarker = null;
            m_users.Profile.Email = AccountRules.DeletedEmail(m_account.Guid);

            Assert.That(service.Check(Body(new { session })).Outcome, Is.EqualTo("no_session"));
        }

        [Test]
        public void AStrongerArgon2idHashOfTheSamePasswordKeepsTheSession()
        {
            MakeAccountPasswordsLookLikeAnUpgradedAccount();
            (WebSessionService service, string session, _) = SignedIn();

            // The login's own improvement of a stored hash (a new cost) rewrites only the Argon2id text: the password is the same.
            m_users.Profile.PasswordHash2 = "$argon2id$v=19$m=131072,t=4,p=1$c3Ryb25nZXI$aGFzaDI";

            Assert.That(service.Check(Body(new { session })).Outcome, Is.EqualTo("ok"));
        }

        [Test]
        public void ATokenOfABlockedAccountMakesNoSession()
        {
            MakeAccountPasswordsLookLikeAnUpgradedAccount();
            WebSessionService service = Service();
            WebSignIn signIn = service.Issue(m_account, m_login);
            m_users.Profile.PasswordHash = "NoPass";

            Assert.That(service.Exchange(Body(new { token = RawOf(signIn) })).Outcome, Is.EqualTo("no_session"));
        }

        [Test]
        public void TheRecordKeepsAFingerprintNotThePasswordHashItIsMadeFrom()
        {
            MakeAccountPasswordsLookLikeAnUpgradedAccount();
            m_users.Profile.PasswordHash = "0123456789abcdef0123456789abcdef";
            m_users.Profile.PasswordMarker = "fedcba9876543210fedcba9876543210";
            (_, string session, _) = SignedIn();

            string json = m_memory.FindSession(WebSessionRules.Hash(session)).ToJson();

            Assert.That(json, Does.Not.Contain("0123456789abcdef0123456789abcdef").And.Not.Contain("fedcba9876543210").And.Not.Contain("argon2id"));
            Assert.That(m_memory.FindSession(WebSessionRules.Hash(session)).Fingerprint, Does.Match("^[0-9a-f]{16}$"));
        }

        // A replay is logged (review L8 of item C4)

        [Test]
        public void AReplayIsLoggedOnceWithNoTokenNoSessionAndNoAccount()
        {
            WebSessionService service = Service();
            string raw = RawOf(service.Issue(m_account, m_login));
            AccountServiceAnswer first = service.Exchange(Body(new { token = raw }));
            using LogCapture log = new LogCapture();

            service.Exchange(Body(new { token = raw }));
            service.Exchange(Body(new { token = raw }));

            string[] lines = log.Lines.Where(l => l.Contains("[WEBSESSION]")).ToArray();
            Assert.That(lines, Has.Length.EqualTo(1), "the replay is logged; the third post is an unknown token and says nothing");
            Assert.That(lines[0], Does.Contain("twice"));
            string all = String.Join("\n", lines);
            Assert.That(all, Does.Not.Contain(raw).And.Not.Contain(Field(first, "session")).And.Not.Contain(m_account.ToString()).And.Not.Contain(m_login.ToString()));
            Assert.That(all, Does.Not.Match("[A-Za-z0-9_-]{40,}"));
        }

        // A switch turned off, or a region on the pages' host, never leaves a session to come back (review L3 of item C4)

        [Test]
        public void ARegionFoundOnThePagesHostEndsTheSessionsThatAreCheckedAndTheyDoNotComeBackWhenItLeaves()
        {
            (WebSessionService service, string session, _) = SignedIn();
            m_hosts.Names.Add("grid.example.org");
            m_time.Advance(TimeSpan.FromSeconds(61));

            Assert.That(service.Check(Body(new { session })).Outcome, Is.EqualTo("no_session"));

            m_hosts.Names.Remove("grid.example.org");
            m_time.Advance(TimeSpan.FromSeconds(61));
            Assert.That(service.Check(Body(new { session })).Outcome, Is.EqualTo("no_session"), "the session ended when the region was found: the guard clearing does not revive it");
            Assert.That(m_memory.FindSession(WebSessionRules.Hash(session)), Is.Null);
        }

        [Test]
        public void ARegionsTableThatCannotBeReadHidesTheSessionsButEndsNone()
        {
            (WebSessionService service, string session, _) = SignedIn();
            m_hosts.Fails = true;
            m_time.Advance(TimeSpan.FromSeconds(61));

            Assert.That(service.Check(Body(new { session })).Outcome, Is.EqualTo("no_session"));

            m_hosts.Fails = false;
            m_time.Advance(TimeSpan.FromSeconds(11));
            Assert.That(service.Check(Body(new { session })).Outcome, Is.EqualTo("ok"), "a read that merely failed is not a region on the host: the session is good again once it can be read");
        }

        // The host guard compares normalised forms (review N3 of item C4)

        [TestCase("https://[::1]", "::1")]
        [TestCase("https://[::1]", "[::1]")]
        [TestCase("https://[2001:db8::1]", "2001:0db8:0:0:0:0:0:1")]
        [TestCase("https://[::ffff:192.0.2.7]", "192.0.2.7")]
        [TestCase("https://grid.example.org.", "grid.example.org")]
        [TestCase("https://grid.example.org", "GRID.example.org.")]
        [TestCase("https://grid.example.org.", "sim.grid.example.org.")]
        public void AHostIsTheSameHostInEveryWayOfWritingIt(string pages, string region)
        {
            m_publicUrl = pages;
            m_hosts.Names.Clear();
            m_hosts.Names.Add(region);

            Assert.That(Service().Issue(m_account, m_login), Is.Null, "pages " + pages + " and region " + region);
        }

        [TestCase("https://[::1]", "::2")]
        [TestCase("https://[2001:db8::1]", "2001:db8::10")]
        [TestCase("https://grid.example.org.", "notgrid.example.org.")]
        public void AnotherHostIsAnotherHostInEveryWayOfWritingIt(string pages, string region)
        {
            m_publicUrl = pages;
            m_hosts.Names.Clear();
            m_hosts.Names.Add(region);

            Assert.That(Service().Issue(m_account, m_login), Is.Not.Null);
        }

        // Refused exchanges are counted by address (review L6 of item C4)

        [Test]
        public void AnAddressThatHasHadTooManyExchangesRefusedGetsNoMoreAnswersFromTheStoreAndAnotherAddressIsUntouched()
        {
            m_counters = new Halcyon.Security.MemoryThrottleCounters(m_time);
            WebSessionService service = Service();
            for (int i = 0; i < WebSessionService.RefusedExchangesPerAddress; i++)
                Assert.That(service.Exchange(Body(new { token = WebSessionRules.NewValue(), address = "203.0.113.9" })).Outcome, Is.EqualTo("no_session"));

            string good = RawOf(service.Issue(m_account, m_login));
            int calls = m_store.Calls;
            Assert.That(service.Exchange(Body(new { token = good, address = "203.0.113.9" })).Outcome, Is.EqualTo("no_session"), "over the limit even a token that would be good is refused");
            Assert.That(m_store.Calls, Is.EqualTo(calls), "and the store is not asked");

            Assert.That(service.Exchange(Body(new { token = good, address = "203.0.113.10" })).Outcome, Is.EqualTo("ok"), "another address is not limited by this one's refusals");
        }

        [Test]
        public void TheCountOfRefusedExchangesLapsesAndGoodExchangesCostNothing()
        {
            m_counters = new Halcyon.Security.MemoryThrottleCounters(m_time);
            WebSessionService service = Service();
            for (int i = 0; i < WebSessionService.RefusedExchangesPerAddress; i++)
                service.Exchange(Body(new { token = WebSessionRules.NewValue(), address = "203.0.113.9" }));

            m_time.Advance(WebSessionService.RefusedExchangeWindow + TimeSpan.FromSeconds(1));
            // good exchanges are never counted: more than the limit's worth would be refused only by the store's own bound of sessions per login
            for (int i = 0; i < WebSessionRules.MaxSessionsPerAccount - 1; i++)
                Assert.That(service.Exchange(Body(new { token = RawOf(service.Issue(m_account, m_login)), address = "203.0.113.9" })).Outcome, Is.EqualTo("ok"), "round " + i);
        }

        [Test]
        public void AnExchangeWithNoAddressOrOneThatIsNoAddressIsCountedUnderOneNamelessAddress()
        {
            m_counters = new Halcyon.Security.MemoryThrottleCounters(m_time);
            WebSessionService service = Service();
            for (int i = 0; i < WebSessionService.RefusedExchangesPerAddress / 2; i++)
            {
                service.Exchange(Body(new { token = WebSessionRules.NewValue() }));
                service.Exchange(Body(new { token = WebSessionRules.NewValue(), address = "not an address " + i }));
            }

            Assert.That(service.Exchange(Body(new { token = RawOf(service.Issue(m_account, m_login)) })).Outcome, Is.EqualTo("no_session"), "no way to name another address and be counted apart");
        }

        [Test]
        public void CountersThatCannotAnswerLetAnExchangeGoAheadAndSayOnceThatTheyCannot()
        {
            m_counters = new FailingCounters();
            WebSessionService service = Service();
            using LogCapture log = new LogCapture();

            Assert.That(service.Exchange(Body(new { token = RawOf(service.Issue(m_account, m_login)), address = "203.0.113.9" })).Outcome, Is.EqualTo("ok"), "the token is the credential: a counter store that is away does not stop a viewer signing in");
            service.Exchange(Body(new { token = WebSessionRules.NewValue(), address = "203.0.113.9" }));

            Assert.That(log.Lines.Count(l => l.Contains("[WEBSESSION]") && l.Contains("counter")), Is.EqualTo(1));
        }

        private sealed class FailingCounters : Halcyon.Security.IThrottleCounters
        {
            public System.Threading.Tasks.Task<(long Count, TimeSpan RetryAfter)> IncrementAsync(string key, TimeSpan window) { throw new InvalidOperationException("away"); }
            public System.Threading.Tasks.Task<long> GetAsync(string key) { throw new InvalidOperationException("away"); }
            public System.Threading.Tasks.Task ResetAsync(string key) { throw new InvalidOperationException("away"); }
        }
    }
}
