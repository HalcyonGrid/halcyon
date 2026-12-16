using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Halcyon.Grid.UserServer.Modules;
using Halcyon.SharedStore;
using NUnit.Framework;
using StackExchange.Redis;

namespace Halcyon.UserServer.Tests.WebSession
{
    /// <summary>
    /// What every <see cref="IWebSessionStore"/> does (ADR 0051 decisions 10 and 17, brief 123 item C4 stage 1): the same for this process's memory and for the shared store on Valkey and on Garnet. A sign-in token is kept by its
    /// hash for its life and is exchanged <b>once</b>; a second exchange within its life is a replay and <b>ends the session the first made</b>; a session is found by the hash of its value and never by the value; sessions end one at
    /// a time, by the login session they belong to, and by account.
    /// </summary>
    public abstract class WebSessionStoreContract
    {
        protected static readonly TimeSpan TokenLife = TimeSpan.FromSeconds(120);
        protected static readonly TimeSpan SessionLife = TimeSpan.FromHours(12);

        protected abstract IWebSessionStore Store { get; }

        /// <summary>Lets <paramref name="time"/> pass for the entries: a clock moved, or a real wait.</summary>
        protected abstract Task Pass(TimeSpan time);

        /// <summary>A lifetime short enough to wait for on a real server, and long enough not to end in the middle of a test.</summary>
        protected virtual TimeSpan ShortLife { get { return TimeSpan.FromSeconds(2); } }

        /// <summary>A browser binding as the pages make it (64 lower-case hex digits).</summary>
        protected static readonly string Binding = new string('c', 64);

        protected static string Hash()
        {
            return Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        }

        protected static WebSessionRecord Record(Guid account, Guid loginSession, long generation = 0)
        {
            return new WebSessionRecord(account, loginSession, "anti-forgery-value-0123456789-abcdefghijklmnop", 1_800_000_000, "0123456789abcdef", generation);
        }

        /// <summary>The exchange as the service does it: take the token, then open the session.</summary>
        protected (SignInTakeOutcome Outcome, string SessionHash, bool Opened) Exchange(string tokenHash, Guid account, Guid loginSession, TimeSpan? life = null)
        {
            string sessionHash = Hash();
            SignInTake take = Store.TakeSignIn(tokenHash, sessionHash, TokenLife);
            if (take.Outcome != SignInTakeOutcome.Taken)
                return (take.Outcome, sessionHash, false);
            return (take.Outcome, sessionHash, Store.OpenSession(tokenHash, sessionHash, Record(take.Account, take.LoginSession), life ?? SessionLife));
        }

        [Test]
        public void ATokenIsExchangedOnceAndTheSessionIsFoundByItsHash()
        {
            Guid account = Guid.NewGuid(), login = Guid.NewGuid();
            string token = Hash();
            Store.PutSignIn(token, account, login, TokenLife);

            (SignInTakeOutcome outcome, string session, bool opened) = Exchange(token, account, login);

            Assert.That(outcome, Is.EqualTo(SignInTakeOutcome.Taken));
            Assert.That(opened, Is.True);
            WebSessionRecord found = Store.FindSession(session);
            Assert.That(found, Is.Not.Null);
            Assert.That((found.Account, found.LoginSession), Is.EqualTo((account, login)));
            Assert.That(found.AntiForgery, Is.EqualTo(Record(account, login).AntiForgery));
        }

        [Test]
        public void ASessionKeepsTheGenerationItWasMadeUnder()
        {
            Guid account = Guid.NewGuid(), login = Guid.NewGuid();
            string token = Hash(), session = Hash();
            Store.PutSignIn(token, account, login, TokenLife);
            Store.TakeSignIn(token, session, TokenLife);
            Assert.That(Store.OpenSession(token, session, Record(account, login, 7), SessionLife), Is.True);

            Assert.That(Store.FindSession(session).Generation, Is.EqualTo(7));
        }

        [Test]
        public void TheGenerationStartsAtZero()
        {
            Assert.That(Store.ReadGeneration(), Is.EqualTo(0));
        }

        [Test]
        public void TheTokenCarriesTheAccountAndTheLoginSessionItWasIssuedTo()
        {
            Guid account = Guid.NewGuid(), login = Guid.NewGuid();
            string token = Hash();
            Store.PutSignIn(token, account, login, TokenLife);

            SignInTake take = Store.TakeSignIn(token, Hash(), TokenLife);

            Assert.That((take.Outcome, take.Account, take.LoginSession), Is.EqualTo((SignInTakeOutcome.Taken, account, login)));
        }

        [Test]
        public void ASecondExchangeOfTheSameTokenIsAReplayAndEndsTheSessionTheFirstMade()
        {
            Guid account = Guid.NewGuid(), login = Guid.NewGuid();
            string token = Hash();
            Store.PutSignIn(token, account, login, TokenLife);
            (_, string first, _) = Exchange(token, account, login);
            Assert.That(Store.FindSession(first), Is.Not.Null);

            (SignInTakeOutcome outcome, string second, bool opened) = Exchange(token, account, login);

            Assert.That(outcome, Is.EqualTo(SignInTakeOutcome.Replayed));
            Assert.That(opened, Is.False);
            Assert.That(Store.FindSession(first), Is.Null, "one of the two was not the viewer: the session the first made is ended");
            Assert.That(Store.FindSession(second), Is.Null);
        }

        [Test]
        public void AThirdExchangeAfterAReplayIsUnknownAndMakesNothing()
        {
            Guid account = Guid.NewGuid(), login = Guid.NewGuid();
            string token = Hash();
            Store.PutSignIn(token, account, login, TokenLife);
            Exchange(token, account, login);
            Exchange(token, account, login);

            (SignInTakeOutcome outcome, string session, bool opened) = Exchange(token, account, login);

            Assert.That(outcome, Is.EqualTo(SignInTakeOutcome.Unknown));
            Assert.That(opened, Is.False);
            Assert.That(Store.FindSession(session), Is.Null);
        }

        [Test]
        public void ATokenThatWasNeverIssuedIsUnknownAndLeavesNoMark()
        {
            string token = Hash();

            (SignInTakeOutcome first, _, _) = Exchange(token, Guid.NewGuid(), Guid.NewGuid());
            (SignInTakeOutcome second, _, _) = Exchange(token, Guid.NewGuid(), Guid.NewGuid());

            Assert.That((first, second), Is.EqualTo((SignInTakeOutcome.Unknown, SignInTakeOutcome.Unknown)), "an exchange of a made-up token writes nothing a later exchange could meet");
        }

        [Test]
        public async Task ATokenOlderThanItsLifeFails()
        {
            Guid account = Guid.NewGuid(), login = Guid.NewGuid();
            string token = Hash();
            Store.PutSignIn(token, account, login, ShortLife);

            await Pass(ShortLife + TimeSpan.FromSeconds(1));
            (SignInTakeOutcome outcome, string session, bool opened) = Exchange(token, account, login);

            Assert.That(outcome, Is.EqualTo(SignInTakeOutcome.Unknown));
            Assert.That(opened, Is.False);
            Assert.That(Store.FindSession(session), Is.Null);
        }

        [Test]
        public async Task ASessionEndsAtItsLifeAndNotBefore()
        {
            Guid account = Guid.NewGuid(), login = Guid.NewGuid();
            string token = Hash();
            Store.PutSignIn(token, account, login, TokenLife);
            (_, string session, _) = Exchange(token, account, login, ShortLife);

            Assert.That(Store.FindSession(session), Is.Not.Null);
            await Pass(ShortLife + TimeSpan.FromSeconds(1));

            Assert.That(Store.FindSession(session), Is.Null);
        }

        [Test]
        public void ASessionIsNeverFoundByTheValueThatItsHashCameFrom()
        {
            Guid account = Guid.NewGuid(), login = Guid.NewGuid();
            string value = WebSessionRules.NewValue();
            string token = Hash();
            Store.PutSignIn(token, account, login, TokenLife);
            string sessionHash = WebSessionRules.Hash(value);
            Store.TakeSignIn(token, sessionHash, TokenLife);
            Store.OpenSession(token, sessionHash, Record(account, login), SessionLife);

            Assert.That(Store.FindSession(sessionHash), Is.Not.Null);
            Assert.That(Store.FindSession(value), Is.Null, "the value itself is not a key");
            Assert.That(WebSessionRules.Hash(value), Is.EqualTo(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant()));
        }

        [Test]
        public void EndingASessionEndsThatOneAndNoOther()
        {
            Guid account = Guid.NewGuid(), login = Guid.NewGuid();
            string a = Hash(), b = Hash();
            Store.PutSignIn(a, account, login, TokenLife);
            Store.PutSignIn(b, account, login, TokenLife);
            (_, string first, _) = Exchange(a, account, login);
            (_, string second, _) = Exchange(b, account, login);

            Assert.That(Store.EndSession(first), Is.True);

            Assert.That(Store.FindSession(first), Is.Null);
            Assert.That(Store.FindSession(second), Is.Not.Null);
            Assert.That(Store.EndSession(first), Is.False, "ending an ended session says so and does nothing");
            Assert.That(Store.EndSession(Hash()), Is.False);
        }

        [Test]
        public void EndingALoginSessionEndsItsSessionsAndNotTheAccountsOthers()
        {
            Guid account = Guid.NewGuid(), other = Guid.NewGuid(), login = Guid.NewGuid();
            string a = Hash(), b = Hash();
            Store.PutSignIn(a, account, login, TokenLife);
            (_, string mine, _) = Exchange(a, account, login);
            Store.PutSignIn(b, other, Guid.NewGuid(), TokenLife);
            (_, string theirs, _) = Exchange(b, other, Guid.NewGuid());

            int ended = Store.EndLoginSession(account, login);

            Assert.That(ended, Is.EqualTo(1));
            Assert.That(Store.FindSession(mine), Is.Null);
            Assert.That(Store.FindSession(theirs), Is.Not.Null, "another account's session is not touched");
            Assert.That(Store.EndLoginSession(account, login), Is.EqualTo(0));
            Assert.That(Store.EndLoginSession(account, Guid.NewGuid()), Is.EqualTo(0));
        }

        [Test]
        public void EndingAnAccountEndsEverySessionItHasAndNoOneElses()
        {
            Guid account = Guid.NewGuid(), other = Guid.NewGuid(), login = Guid.NewGuid();
            string a = Hash(), b = Hash();
            Store.PutSignIn(a, account, login, TokenLife);
            Store.PutSignIn(b, account, login, TokenLife);
            (_, string first, _) = Exchange(a, account, login);
            (_, string second, _) = Exchange(b, account, login);
            string c = Hash();
            Store.PutSignIn(c, other, Guid.NewGuid(), TokenLife);
            (_, string theirs, _) = Exchange(c, other, Guid.NewGuid());

            int ended = Store.EndAccount(account);

            Assert.That(ended, Is.EqualTo(2));
            Assert.That(Store.FindSession(first), Is.Null);
            Assert.That(Store.FindSession(second), Is.Null);
            Assert.That(Store.FindSession(theirs), Is.Not.Null);
            Assert.That(Store.EndAccount(account), Is.EqualTo(0));
        }

        [Test]
        public void ANewSessionEndsTheAccountsSessionsOfEveryOtherLoginSessionBecauseThoseAreDead()
        {
            Guid account = Guid.NewGuid(), older = Guid.NewGuid(), newer = Guid.NewGuid();
            string a = Hash(), b = Hash();
            Store.PutSignIn(a, account, older, TokenLife);
            (_, string oldSession, _) = Exchange(a, account, older);
            Store.PutSignIn(b, account, newer, TokenLife);

            (_, string newSession, bool opened) = Exchange(b, account, newer);

            Assert.That(opened, Is.True);
            Assert.That(Store.FindSession(oldSession), Is.Null, "the old login session is no longer the account's current one");
            Assert.That(Store.FindSession(newSession), Is.Not.Null);
        }

        [Test]
        public void ALoginSessionHoldsAtMostEightSessionsAndTheNinthIsRefusedWithNothingLeftBehind()
        {
            Guid account = Guid.NewGuid(), login = Guid.NewGuid();
            for (int i = 0; i < WebSessionRules.MaxSessionsPerAccount; i++)
            {
                string t = Hash();
                Store.PutSignIn(t, account, login, TokenLife);
                Assert.That(Exchange(t, account, login).Opened, Is.True);
            }

            string last = Hash();
            Store.PutSignIn(last, account, login, TokenLife);
            (SignInTakeOutcome outcome, string session, bool opened) = Exchange(last, account, login);

            Assert.That(outcome, Is.EqualTo(SignInTakeOutcome.Taken));
            Assert.That(opened, Is.False);
            Assert.That(Store.FindSession(session), Is.Null);
        }

        [Test]
        public void TwoExchangesAtOnceNeverLeaveAnySessionBehind()
        {
            for (int round = 0; round < 40; round++)
            {
                Guid account = Guid.NewGuid(), login = Guid.NewGuid();
                string token = Hash();
                Store.PutSignIn(token, account, login, TokenLife);

                Task<(SignInTakeOutcome Outcome, string SessionHash, bool Opened)>[] posts =
                {
                    Task.Run(() => Exchange(token, account, login)),
                    Task.Run(() => Exchange(token, account, login)),
                };
                Task.WaitAll(posts);

                (SignInTakeOutcome Outcome, string SessionHash, bool Opened)[] results = posts.Select(p => p.Result).ToArray();
                Assert.That(results.Count(r => r.Outcome == SignInTakeOutcome.Taken), Is.LessThanOrEqualTo(1), "the token is taken once");
                foreach ((SignInTakeOutcome Outcome, string SessionHash, bool Opened) r in results)
                    Assert.That(Store.FindSession(r.SessionHash), Is.Null, "two posts of one token: one was not the viewer, so no session survives (round " + round + ")");
            }
        }

        private static long s_created = 1_800_000_000;

        protected static WebSessionRecord PageRecord(Guid account, long pageGeneration = 0)
        {
            return new WebSessionRecord(account, WebSessionRules.PageLogin, "anti-forgery-value-0123456789-abcdefghijklmnop", System.Threading.Interlocked.Increment(ref s_created), "0123456789abcdef", 0, WebSessionKind.Page, pageGeneration);
        }

        protected string OpenPage(Guid account, long pageGeneration = 0)
        {
            string session = Hash();
            Store.OpenPageSession(session, PageRecord(account, pageGeneration), SessionLife);
            return session;
        }

        [Test]
        public void APageSessionIsFoundByItsHashWithItsKindAndItsPageGenerationAndNoLoginSession()
        {
            Guid account = Guid.NewGuid();

            string session = OpenPage(account, 3);

            WebSessionRecord found = Store.FindSession(session);
            Assert.That(found, Is.Not.Null);
            Assert.That((found.Account, found.Kind, found.LoginSession, found.PageGeneration), Is.EqualTo((account, WebSessionKind.Page, WebSessionRules.PageLogin, 3L)));
        }

        [Test]
        public void ATokenSessionIsOfKindTokenAndALoginSessionIsNeverMistakenForAPageOne()
        {
            Guid account = Guid.NewGuid(), login = Guid.NewGuid();
            string token = Hash();
            Store.PutSignIn(token, account, login, TokenLife);
            (_, string session, _) = Exchange(token, account, login);

            Assert.That(Store.FindSession(session).Kind, Is.EqualTo(WebSessionKind.Token));
        }

        [Test]
        public void ATokenRecordIsNotAPageSession()
        {
            Assert.Catch<ArgumentException>(() => Store.OpenPageSession(Hash(), Record(Guid.NewGuid(), Guid.NewGuid()), SessionLife));
        }

        [Test]
        public void EndingALoginSessionNeverEndsAPageSessionAndTheViewersTokenSessionsGoOnEndingAsTheyDid()
        {
            Guid account = Guid.NewGuid(), login = Guid.NewGuid();
            string token = Hash();
            Store.PutSignIn(token, account, login, TokenLife);
            (_, string tokenSession, _) = Exchange(token, account, login);
            string page = OpenPage(account);

            int ended = Store.EndLoginSession(account, login);

            Assert.That(ended, Is.EqualTo(1));
            Assert.That(Store.FindSession(tokenSession), Is.Null);
            Assert.That(Store.FindSession(page), Is.Not.Null, "a viewer logout is not a page session's end");
            Assert.That(Store.EndLoginSession(account, WebSessionRules.PageLogin), Is.EqualTo(0), "no login session is not a login session to end");
            Assert.That(Store.FindSession(page), Is.Not.Null);
        }

        [Test]
        public void ANewTokenSessionEndsTheOtherLoginSessionsTokenSessionsAndLeavesPageSessionsAlone()
        {
            Guid account = Guid.NewGuid(), older = Guid.NewGuid(), newer = Guid.NewGuid();
            string a = Hash(), b = Hash();
            Store.PutSignIn(a, account, older, TokenLife);
            (_, string oldSession, _) = Exchange(a, account, older);
            string page = OpenPage(account);
            Store.PutSignIn(b, account, newer, TokenLife);

            (_, string newSession, bool opened) = Exchange(b, account, newer);

            Assert.That(opened, Is.True);
            Assert.That(Store.FindSession(oldSession), Is.Null);
            Assert.That(Store.FindSession(newSession), Is.Not.Null);
            Assert.That(Store.FindSession(page), Is.Not.Null, "a new login does not end the page's session");
        }

        [Test]
        public void EndingAnAccountEndsItsPageSessionsAndItsTokenSessionsAndNoOneElses()
        {
            Guid account = Guid.NewGuid(), other = Guid.NewGuid(), login = Guid.NewGuid();
            string token = Hash();
            Store.PutSignIn(token, account, login, TokenLife);
            (_, string tokenSession, _) = Exchange(token, account, login);
            string page = OpenPage(account);
            string theirs = OpenPage(other);

            int ended = Store.EndAccount(account);

            Assert.That(ended, Is.EqualTo(2));
            Assert.That(Store.FindSession(tokenSession), Is.Null);
            Assert.That(Store.FindSession(page), Is.Null);
            Assert.That(Store.FindSession(theirs), Is.Not.Null);
        }

        [Test]
        public void EndingOnePageSessionEndsThatOneAndNoOther()
        {
            Guid account = Guid.NewGuid();
            string first = OpenPage(account), second = OpenPage(account);

            Assert.That(Store.EndSession(first), Is.True);

            Assert.That(Store.FindSession(first), Is.Null);
            Assert.That(Store.FindSession(second), Is.Not.Null);
        }

        [Test]
        public async Task APageSessionEndsAtItsLife()
        {
            Guid account = Guid.NewGuid();
            string session = Hash();
            Store.OpenPageSession(session, PageRecord(account), ShortLife);
            Assert.That(Store.FindSession(session), Is.Not.Null);

            await Pass(ShortLife + TimeSpan.FromSeconds(1));

            Assert.That(Store.FindSession(session), Is.Null);
        }

        [Test]
        public void AnAccountHoldsAtMostEightPageSessionsAndAnotherSignInEndsTheOldestNotTheNewOneAndNoTokenSession()
        {
            Guid account = Guid.NewGuid(), login = Guid.NewGuid();
            string token = Hash();
            Store.PutSignIn(token, account, login, TokenLife);
            (_, string tokenSession, _) = Exchange(token, account, login);
            string[] pages = new string[WebSessionRules.MaxSessionsPerAccount];
            for (int i = 0; i < pages.Length; i++)
                pages[i] = OpenPage(account);

            string ninth = OpenPage(account);

            Assert.That(Store.FindSession(ninth), Is.Not.Null, "the newest sign-in always works: the page of a stranger's tries cannot lock the owner out");
            Assert.That(Store.FindSession(pages[0]), Is.Null, "the oldest ended");
            Assert.That(pages.Skip(1).Select(p => Store.FindSession(p) != null), Is.All.True);
            Assert.That(Store.FindSession(tokenSession), Is.Not.Null, "the viewer's token session is not counted and not touched");
        }

        [Test]
        public void ASignInStepIsTakenOnceWithTheAccountAndTheTriesLeft()
        {
            Guid account = Guid.NewGuid();
            string step = Hash();
            Store.PutSignInStep(step, account, 2, Binding, TimeSpan.FromMinutes(5));

            SignInStep? taken = Store.TakeSignInStep(step);

            Assert.That(taken, Is.Not.Null);
            Assert.That((taken.Value.Account, taken.Value.Tries, taken.Value.Binding), Is.EqualTo((account, 2, Binding)), "the step comes back with the browser binding it was kept with");
            Assert.That(Store.TakeSignInStep(step), Is.Null, "a step is used once");
            Assert.That(Store.TakeSignInStep(Hash()), Is.Null, "a made-up step is nothing");
        }

        [Test]
        public async Task ASignInStepLapsesAtItsLife()
        {
            string step = Hash();
            Store.PutSignInStep(step, Guid.NewGuid(), 3, Binding, ShortLife);

            await Pass(ShortLife + TimeSpan.FromSeconds(1));

            Assert.That(Store.TakeSignInStep(step), Is.Null);
        }

        [Test]
        public void ASignInStepOfALifeOutsideTheBoundsIsRefusedAndIsNeverASession()
        {
            Assert.Catch<ArgumentOutOfRangeException>(() => Store.PutSignInStep(Hash(), Guid.NewGuid(), 3, Binding, TimeSpan.Zero));
            Assert.Catch<ArgumentOutOfRangeException>(() => Store.PutSignInStep(Hash(), Guid.NewGuid(), 3, Binding, WebSessionRules.MaxStepLife + TimeSpan.FromSeconds(1)));
            string step = Hash();
            Store.PutSignInStep(step, Guid.NewGuid(), 3, Binding, TimeSpan.FromMinutes(5));
            Assert.That(Store.FindSession(step), Is.Null);
        }

        [Test]
        public void ThePageGenerationStartsAtZero()
        {
            Assert.That(Store.ReadPageGeneration(), Is.EqualTo(0));
        }

        [Test]
        public void ALifetimeOutsideTheBoundsIsRefused()
        {
            Assert.Catch<ArgumentOutOfRangeException>(() => Store.PutSignIn(Hash(), Guid.NewGuid(), Guid.NewGuid(), TimeSpan.Zero));
            Assert.Catch<ArgumentOutOfRangeException>(() => Store.PutSignIn(Hash(), Guid.NewGuid(), Guid.NewGuid(), WebSessionRules.MaxTokenLife + TimeSpan.FromSeconds(1)));
            Assert.Catch<ArgumentOutOfRangeException>(() => Store.OpenSession(Hash(), Hash(), Record(Guid.NewGuid(), Guid.NewGuid()), WebSessionRules.MaxSessionLife + TimeSpan.FromSeconds(1)));
        }

        [Test]
        public void AValueOverItsBoundIsRefused()
        {
            WebSessionRecord big = new WebSessionRecord(Guid.NewGuid(), Guid.NewGuid(), new string('x', 1000), 1, "0123456789abcdef");

            Assert.Catch<ArgumentException>(() => Store.OpenSession(Hash(), Hash(), big, SessionLife));
        }
    }

    [TestFixture]
    public sealed class MemoryWebSessionStoreTests : WebSessionStoreContract
    {
        private ManualTimeProvider m_time;
        private MemoryWebSessionStore m_store;

        [SetUp]
        public void NewStore()
        {
            m_time = new ManualTimeProvider();
            m_store = new MemoryWebSessionStore(m_time);
        }

        protected override IWebSessionStore Store { get { return m_store; } }

        protected override Task Pass(TimeSpan time)
        {
            m_time.Advance(time);
            return Task.CompletedTask;
        }

        [Test]
        public void EntriesThatHaveLapsedAreForgottenWithoutAnyoneAskingForThem()
        {
            for (int i = 0; i < 500; i++)
                m_store.PutSignIn(Hash(), Guid.NewGuid(), Guid.NewGuid(), TimeSpan.FromSeconds(10));
            Assert.That(m_store.EntryCount, Is.EqualTo(500));

            m_time.Advance(TimeSpan.FromMinutes(5));
            m_store.PutSignIn(Hash(), Guid.NewGuid(), Guid.NewGuid(), TimeSpan.FromSeconds(10));

            Assert.That(m_store.EntryCount, Is.EqualTo(1), "a token nobody asks about again does not stay in memory");
        }

        [Test]
        public void TheMemoryHoldsAtMostItsBoundOfSignInTokensAndRefusesMore()
        {
            for (int i = 0; i < MemoryWebSessionStore.MaxEntries; i++)
                m_store.PutSignIn(Hash(), Guid.NewGuid(), Guid.NewGuid(), TokenLife);

            Assert.Catch<InvalidOperationException>(() => m_store.PutSignIn(Hash(), Guid.NewGuid(), Guid.NewGuid(), TokenLife),
                "a flood of logins cannot grow this process's memory without bound: the store says no and the login goes on without a sign-in token");
        }
    }

    /// <summary>The shared store on a real server, Valkey and Garnet in their default configurations (category Integration).</summary>
    [TestFixture(RespMessageServerStoreTests.Valkey)]
    [TestFixture(RespMessageServerStoreTests.Garnet)]
    [Category("Integration")]
    public sealed class RespWebSessionStoreTests : WebSessionStoreContract
    {
        private const string Timeouts = ",connectTimeout=3000,syncTimeout=3000,asyncTimeout=3000";

        private readonly string m_image;
        private IContainer m_server;
        private SharedStoreConnection m_shared;
        private SharedStoreConnection m_second;
        private RespWebSessionStore m_store;
        private ConnectionMultiplexer m_inspector;
        private string m_connection;

        public RespWebSessionStoreTests(string image)
        {
            m_image = image;
        }

        [OneTimeSetUp]
        public async Task StartServer()
        {
            m_server = new ContainerBuilder(m_image)
                .WithPortBinding(6379, true)
                .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Ready to accept connections"))
                .WithLabel("halcyon.integration-tests", "resp")
                .Build();
            await m_server.StartAsync();
            m_connection = m_server.Hostname + ":" + m_server.GetMappedPublicPort(6379) + Timeouts;
            m_shared = SharedStoreConnection.Open(new SharedStoreSettings { Connection = m_connection }, RespWebSessionStore.RequiredFeatures);
            m_store = new RespWebSessionStore(m_shared);
            m_inspector = await ConnectionMultiplexer.ConnectAsync(m_connection);
        }

        [SetUp]
        public async Task NoGenerationYet()
        {
            // The one key is shared by every test of the server's life; each starts from none.
            await Inspect.KeyDeleteAsync("halcyon:websessiongen:0");
            await Inspect.KeyDeleteAsync("halcyon:websessiongen:1");
        }

        [OneTimeTearDown]
        public async Task StopServer()
        {
            m_inspector?.Dispose();
            m_second?.Dispose();
            m_shared?.Dispose();
            if (m_server != null)
                await m_server.DisposeAsync();
        }

        protected override IWebSessionStore Store { get { return m_store; } }

        protected override Task Pass(TimeSpan time)
        {
            return Task.Delay(time);
        }

        private IDatabase Inspect { get { return m_inspector.GetDatabase(); } }

        [Test]
        public async Task TheServerHasTheOneStepReadAndDeleteTheStoreRelies()
        {
            // Garnet 2.2.12 and Valkey 9.1 both answer GETDEL and SET NX PX: checked here, not remembered (the start-up probe checks it too).
            RedisKey key = SharedKeys.Probe.Key(Guid.NewGuid());
            Assert.That(await Inspect.StringSetAsync(key, "once", TimeSpan.FromSeconds(30), When.NotExists), Is.True);
            Assert.That(await Inspect.StringSetAsync(key, "twice", TimeSpan.FromSeconds(30), When.NotExists), Is.False);

            Assert.That((string)await Inspect.StringGetDeleteAsync(key), Is.EqualTo("once"));
            Assert.That((string)await Inspect.StringGetDeleteAsync(key), Is.Null);
        }

        [Test]
        public async Task TheKeysAreTheDocumentedOnesWithTheirLifetimesAndHoldNoTokenAndNoSessionValue()
        {
            Guid account = Guid.NewGuid(), login = Guid.NewGuid();
            string tokenText = WebSessionRules.NewValue();
            string token = WebSessionRules.Hash(tokenText);
            string sessionText = WebSessionRules.NewValue();
            string session = WebSessionRules.Hash(sessionText);
            m_store.PutSignIn(token, account, login, TokenLife);

            Assert.That(await Inspect.KeyTimeToLiveAsync("halcyon:websignin:" + token), Is.Not.Null.And.LessThanOrEqualTo(TokenLife).And.GreaterThan(TimeSpan.FromSeconds(100)));

            m_store.TakeSignIn(token, session, TokenLife);
            Assert.That(await Inspect.KeyExistsAsync("halcyon:websignin:" + token), Is.False, "read and deleted in one step");
            Assert.That((string)await Inspect.StringGetAsync("halcyon:websigninused:" + token), Is.EqualTo(session), "the mark of a used token names the session it made, by hash");
            Assert.That(await Inspect.KeyTimeToLiveAsync("halcyon:websigninused:" + token), Is.Not.Null.And.LessThanOrEqualTo(TokenLife));

            m_store.OpenSession(token, session, Record(account, login), SessionLife);
            Assert.That((string)await Inspect.StringGetAsync("halcyon:websession:" + session), Is.Not.Null);
            Assert.That(await Inspect.KeyTimeToLiveAsync("halcyon:websession:" + session), Is.Not.Null.And.GreaterThan(TimeSpan.FromHours(11)).And.LessThanOrEqualTo(SessionLife));
            HashEntry[] index = await Inspect.HashGetAllAsync("halcyon:websessionof:" + account.ToString("D"));
            Assert.That(index.Select(e => (string)e.Name), Is.EqualTo(new[] { session }));
            Assert.That(await Inspect.KeyTimeToLiveAsync("halcyon:websessionof:" + account.ToString("D")), Is.Not.Null.And.GreaterThan(TimeSpan.FromHours(11)));

            IServer server = m_inspector.GetServer(m_inspector.GetEndPoints().Single());
            foreach (RedisKey key in server.Keys(pattern: "halcyon:websession*").Concat(server.Keys(pattern: "halcyon:websignin*")))
            {
                string name = key.ToString();
                Assert.That(name, Does.Not.Contain(tokenText).And.Not.Contain(sessionText));
                string value = (await Inspect.KeyTypeAsync(key)) == RedisType.String ? (string)await Inspect.StringGetAsync(key) : String.Join(" ", (await Inspect.HashGetAllAsync(key)).Select(e => e.Name + " " + e.Value));
                Assert.That(value ?? String.Empty, Does.Not.Contain(tokenText).And.Not.Contain(sessionText), name + " holds a value it must not");
            }
        }

        [Test]
        public async Task ThreePostsOfOneTokenLeaveNoSessionEvenWhenTheFirstIsSlowBetweenItsMarkAndItsTake()
        {
            // The three-post corner (review L1 of item C4), driven step by step. A (the viewer) has set the used mark and has not yet taken the token; B (a replay) arrives; C arrives. Whatever B and C do, neither may
            // be given the token: a token posted three times is a token that was not the viewer's alone, and no session survives it.
            Guid account = Guid.NewGuid(), login = Guid.NewGuid();
            string token = Hash();
            m_store.PutSignIn(token, account, login, TokenLife);
            string a = Hash();
            Assert.That(await Inspect.StringSetAsync("halcyon:websigninused:" + token, a, TokenLife, When.NotExists), Is.True);

            string bSession = Hash(), cSession = Hash();
            SignInTake b = m_store.TakeSignIn(token, bSession, TokenLife);
            SignInTake c = m_store.TakeSignIn(token, cSession, TokenLife);
            RedisValue aTakes = await Inspect.StringGetDeleteAsync("halcyon:websignin:" + token);

            Assert.That(b.Outcome, Is.EqualTo(SignInTakeOutcome.Replayed), "B is a second post");
            Assert.That(c.Outcome, Is.Not.EqualTo(SignInTakeOutcome.Taken), "C is a third post: the token is no longer anyone's");
            Assert.That(aTakes.IsNull, Is.True, "and A, when it goes on, finds nothing to take, so it makes no session either");
            Assert.That(m_store.FindSession(cSession), Is.Null);
        }

        [Test]
        public void ThreePostsAtOnceNeverLeaveAnySessionBehind()
        {
            for (int round = 0; round < 60; round++)
            {
                Guid account = Guid.NewGuid(), login = Guid.NewGuid();
                string token = Hash();
                Store.PutSignIn(token, account, login, TokenLife);

                Task<(SignInTakeOutcome Outcome, string SessionHash, bool Opened)>[] posts =
                {
                    Task.Run(() => Exchange(token, account, login)),
                    Task.Run(() => Exchange(token, account, login)),
                    Task.Run(() => Exchange(token, account, login)),
                };
                Task.WaitAll(posts);

                foreach (Task<(SignInTakeOutcome Outcome, string SessionHash, bool Opened)> post in posts)
                    Assert.That(Store.FindSession(post.Result.SessionHash), Is.Null, "three posts of one token: no session survives (round " + round + ")");
            }
        }

        [Test]
        public void ASessionOpenedWhileTheAccountsSessionsAreEndedIsEitherEndedOrStillEndableLater()
        {
            // The index is read, its sessions deleted and (before review L2 of item C4) its key deleted: a session opened between the read and the key delete lost its index entry and could not be ended by account.
            for (int round = 0; round < 60; round++)
            {
                Guid account = Guid.NewGuid(), login = Guid.NewGuid();
                string first = Hash(), firstSession = Hash();
                m_store.PutSignIn(first, account, login, TokenLife);
                Assert.That(Exchange(first, account, login).Opened, Is.True);

                string second = Hash();
                m_store.PutSignIn(second, account, login, TokenLife);
                Task<(SignInTakeOutcome Outcome, string SessionHash, bool Opened)> opening = Task.Run(() => Exchange(second, account, login));
                Task<int> ending = Task.Run(() => m_store.EndAccount(account));
                Task.WaitAll(opening, ending);

                m_store.EndAccount(account);
                Assert.That(m_store.FindSession(opening.Result.SessionHash), Is.Null, "a session that survived the first ending is found in the index by the second (round " + round + ")");
            }
        }

        [Test]
        public async Task StartingWithTheSwitchOffRaisesTheGenerationByOneKeyAndTouchesNothingElse()
        {
            // Review L3 of item C4, as the coordinator decided it: no scan. A user server that starts with the browser session off does one INCR of the one key; a session made before is of an earlier generation.
            Guid account = Guid.NewGuid(), login = Guid.NewGuid();
            string token = Hash();
            m_store.PutSignIn(token, account, login, TokenLife);
            (_, string session, bool opened) = Exchange(token, account, login);
            Assert.That(opened, Is.True);
            Assert.That(m_store.ReadGeneration(), Is.EqualTo(0), "no key yet: generation 0");

            Assert.That(RespWebSessionStore.BumpGeneration(m_shared), Is.EqualTo(1));
            Assert.That(RespWebSessionStore.BumpGeneration(m_shared), Is.EqualTo(2), "every start with the switch off raises it again");

            Assert.That(m_store.ReadGeneration(), Is.EqualTo(2));
            Assert.That(await Inspect.StringGetAsync("halcyon:websessiongen:0"), Is.EqualTo((RedisValue)"2"));
            Assert.That(await Inspect.KeyTimeToLiveAsync("halcyon:websessiongen:0"), Is.Null, "one small key that only grows, with no lifetime");
            Assert.That(m_store.FindSession(session), Is.Not.Null, "the bump touches no other key: the old record lapses with its own lifetime and the service refuses it");
            Assert.That(await Inspect.KeyExistsAsync("halcyon:websessionof:" + account.ToString("D")), Is.True);
        }

        [Test]
        public async Task AGenerationThatIsNotANumberCannotBeReadAndIsNeverTakenForZero()
        {
            await Inspect.StringSetAsync("halcyon:websessiongen:0", "not a number");

            Assert.Catch<Exception>(() => m_store.ReadGeneration(), "a planted value must not read as generation 0, which would bring old sessions back");
        }

        [Test]
        public async Task StartingWithTheSignInPageOffRaisesThePageGenerationInItsOwnKeyAndLeavesTheTokenGenerationAlone()
        {
            string session = OpenPage(Guid.NewGuid(), 0);
            Assert.That(m_store.ReadPageGeneration(), Is.EqualTo(0));

            Assert.That(RespWebSessionStore.BumpPageGeneration(m_shared), Is.EqualTo(1));
            Assert.That(RespWebSessionStore.BumpPageGeneration(m_shared), Is.EqualTo(2));

            Assert.That(m_store.ReadPageGeneration(), Is.EqualTo(2));
            Assert.That(m_store.ReadGeneration(), Is.EqualTo(0), "the viewer's sessions have their own generation");
            Assert.That(await Inspect.StringGetAsync("halcyon:websessiongen:1"), Is.EqualTo((RedisValue)"2"));
            Assert.That(await Inspect.KeyTimeToLiveAsync("halcyon:websessiongen:1"), Is.Null);
            Assert.That(m_store.FindSession(session), Is.Not.Null, "the bump touches no other key: the service refuses the record of the older generation");
        }

        [Test]
        public async Task APageSessionIsIndexedWithAMarkAndASignInStepKeepsItsLifeAndHoldsNoValueOfItsOwn()
        {
            Guid account = Guid.NewGuid();
            string sessionText = WebSessionRules.NewValue();
            string session = WebSessionRules.Hash(sessionText);
            m_store.OpenPageSession(session, PageRecord(account), SessionLife);

            HashEntry[] index = await Inspect.HashGetAllAsync("halcyon:websessionof:" + account.ToString("D"));
            Assert.That(index.Select(e => (string)e.Name), Is.EqualTo(new[] { session }));
            Assert.That(index.Single().Value.ToString(), Does.EndWith("|p"), "a page session is told from a viewer's token session in the index");
            Assert.That(await Inspect.KeyTimeToLiveAsync("halcyon:websession:" + session), Is.Not.Null.And.GreaterThan(TimeSpan.FromHours(11)));

            string stepText = WebSessionRules.NewValue();
            string step = WebSessionRules.Hash(stepText);
            m_store.PutSignInStep(step, account, 3, Binding, TimeSpan.FromMinutes(5));
            Assert.That(await Inspect.KeyTimeToLiveAsync("halcyon:websigninstep:" + step), Is.Not.Null.And.LessThanOrEqualTo(TimeSpan.FromMinutes(5)).And.GreaterThan(TimeSpan.FromMinutes(4)));
            Assert.That(m_store.TakeSignInStep(step), Is.Not.Null);
            Assert.That(await Inspect.KeyExistsAsync("halcyon:websigninstep:" + step), Is.False, "read and deleted in one step");

            IServer server = m_inspector.GetServer(m_inspector.GetEndPoints().Single());
            foreach (RedisKey key in server.Keys(pattern: "halcyon:websession*").Concat(server.Keys(pattern: "halcyon:websigninstep*")))
                Assert.That(key.ToString(), Does.Not.Contain(sessionText).And.Not.Contain(stepText));
        }

        [Test]
        public async Task AnIndexEntryOfAPageSessionIsNeverCountedAgainstATokenSessionOrEndedByALoginSession()
        {
            Guid account = Guid.NewGuid(), login = Guid.NewGuid();
            string page = OpenPage(account);
            for (int i = 0; i < WebSessionRules.MaxSessionsPerAccount; i++)
            {
                string t = Hash();
                m_store.PutSignIn(t, account, login, TokenLife);
                Assert.That(Exchange(t, account, login).Opened, Is.True, "eight token sessions fit beside a page session");
            }

            Assert.That(m_store.EndLoginSession(account, login), Is.EqualTo(WebSessionRules.MaxSessionsPerAccount));
            Assert.That(m_store.FindSession(page), Is.Not.Null);
            Assert.That(await Inspect.HashLengthAsync("halcyon:websessionof:" + account.ToString("D")), Is.EqualTo(1));
        }

        [Test]
        public async Task EndingTheLastSessionOfAnAccountLeavesNoIndexKey()
        {
            Guid account = Guid.NewGuid(), login = Guid.NewGuid();
            string token = Hash();
            m_store.PutSignIn(token, account, login, TokenLife);
            (_, string session, _) = Exchange(token, account, login);

            m_store.EndSession(session);

            Assert.That(await Inspect.KeyExistsAsync("halcyon:websessionof:" + account.ToString("D")), Is.False);
        }

        [Test]
        public async Task ARecordPlantedByHandThatIsNotOneIsNeverASessionAndNeverQuoted()
        {
            string session = Hash();
            await Inspect.StringSetAsync("halcyon:websession:" + session, "not json {", TimeSpan.FromMinutes(5));

            using LogCapture log = new LogCapture();
            Assert.That(m_store.FindSession(session), Is.Null);
            Assert.That(log.All, Does.Not.Contain("not json"));
        }

        [Test]
        public void ATokenIssuedThroughOneConnectionIsExchangedThroughAnotherAndOnlyOnce()
        {
            // Two copies of the user server share the store: the token is made at one and posted at the other.
            m_second = SharedStoreConnection.Open(new SharedStoreSettings { Connection = m_connection }, RespWebSessionStore.RequiredFeatures);
            RespWebSessionStore other = new RespWebSessionStore(m_second);
            Guid account = Guid.NewGuid(), login = Guid.NewGuid();
            string token = Hash(), session = Hash();
            m_store.PutSignIn(token, account, login, TokenLife);

            SignInTake take = other.TakeSignIn(token, session, TokenLife);
            Assert.That((take.Outcome, take.Account, take.LoginSession), Is.EqualTo((SignInTakeOutcome.Taken, account, login)));
            Assert.That(other.OpenSession(token, session, Record(account, login), SessionLife), Is.True);

            Assert.That(m_store.FindSession(session), Is.Not.Null, "a session made at one copy is found by the other");
            Assert.That(m_store.TakeSignIn(token, Hash(), TokenLife).Outcome, Is.EqualTo(SignInTakeOutcome.Replayed));
            Assert.That(other.FindSession(session), Is.Null, "and the replay at the first copy ended it for both");
        }

        [Test]
        public async Task WithTheStoreAwayACallThrowsTheStoresOwnExceptionAndNothingElse()
        {
            // A server of its own, taken down: the shared one stays up for the other tests.
            IContainer doomed = new ContainerBuilder(m_image)
                .WithPortBinding(6379, true)
                .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Ready to accept connections"))
                .WithLabel("halcyon.integration-tests", "resp")
                .Build();
            await doomed.StartAsync();
            using SharedStoreConnection gone = SharedStoreConnection.Open(new SharedStoreSettings { Connection = doomed.Hostname + ":" + doomed.GetMappedPublicPort(6379) + Timeouts }, RespWebSessionStore.RequiredFeatures);
            RespWebSessionStore away = new RespWebSessionStore(gone);
            await doomed.DisposeAsync();

            Assert.Catch<SharedStoreUnavailableException>(() => away.PutSignIn(Hash(), Guid.NewGuid(), Guid.NewGuid(), TokenLife));
            Assert.Catch<SharedStoreUnavailableException>(() => away.FindSession(Hash()));
        }
    }
}
