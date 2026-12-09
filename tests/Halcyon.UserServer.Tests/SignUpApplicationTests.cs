using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Communications.Services;
using Halcyon.Framework.Names;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Grid.UserServer.Modules;
using Halcyon.Security;
using Halcyon.ServiceHost.Tests.Contract;
using Halcyon.Testing;
using NUnit.Framework;

namespace Halcyon.UserServer.Tests
{
    /// <summary>
    /// The approval queue of the account service (ADR 0051 decision 6, brief 123 item C1 stage 4): <c>signup/apply</c> stores a name, a note and the hash of a code and makes no account (no <c>users</c> row, no password, no hash);
    /// the name is checked at once and two live applications cannot hold a name or a look-alike; the queue is capped and an address is limited; the note is cut between characters at 500, stored as typed and never logged.
    /// <c>signup/status</c> says waiting, approved (and then <c>signup/create</c> with that code makes that name and no other, and deletes the application) or, alike for a rejected, a lapsed and an unknown code, not approved. A name
    /// taken between approval and finishing ends the application. The sweep removes what lapsed, and a read ignores a lapsed row before it runs.
    /// </summary>
    [TestFixture]
    public class SignUpApplicationTests
    {
        private const string Token = "account-service-token-0123456789-abcdefghij";
        private const string Prefix = "/account-service/v1/";
        private const string Password = "a-good-password";
        private const long Now = 1800000000;

        private BaseHttpServer m_server;
        private int m_port;
        private FakeAccountUsers m_users;
        private MemoryNameStore m_names;
        private Argon2idHasher m_hasher;
        private ManualTimeProvider m_clock;
        private MemoryThrottleCounters m_counters;
        private MemoryInviteStore m_invites;
        private MemoryApplicationStore m_applications;
        private SignUpModesSetting m_modes;
        private readonly Guid m_operator = Guid.NewGuid();

        private void Start(string[] modes = null, SignUpSettings settings = null)
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            m_port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();

            m_clock = new ManualTimeProvider();
            m_counters = new MemoryThrottleCounters(m_clock);
            m_names = new MemoryNameStore();
            m_hasher = new Argon2idHasher();
            m_users = new FakeAccountUsers { Passwords = new PasswordVerifier(m_hasher) };
            m_users.Names = new NameGuard(m_names, new NamePolicySettings { Mode = ConfusablesMode.Refuse });
            m_invites = new MemoryInviteStore { Now = Now };
            m_applications = new MemoryApplicationStore { Now = Now };

            SignUpSettings configured = settings ?? new SignUpSettings();
            SignUpModesSetting modeSetting = m_modes = new SignUpModesSetting(new FakeGridSettings(), modes ?? new[] { "approval" }, TimeSpan.Zero);
            SignUpService create = new SignUpService(m_users, modeSetting, configured, m_counters, new LoginGate(8), m_invites, m_applications);
            SignUpApplicationService apply = new SignUpApplicationService(m_users, modeSetting, configured, m_counters, m_applications, m_invites);
            AccountServiceRoutes routes = new AccountServiceRoutes(new AccountServiceSettings { Token = Token }, modeSetting, create, applications: apply);
            m_server = new BaseHttpServer((uint)m_port, IPAddress.Loopback);
            routes.Register(m_server);
            m_server.Start();
        }

        [TearDown]
        public void StopServer()
        {
            m_server?.Stop();
        }

        private sealed class Answer
        {
            public int Status;
            public string Body;

            public string Outcome
            {
                get { return JsonDocument.Parse(Body).RootElement.GetProperty("outcome").GetString(); }
            }

            public string Field(string name)
            {
                return JsonDocument.Parse(Body).RootElement.GetProperty(name).GetString();
            }
        }

        private async Task<Answer> PostRaw(string route, string body, string token = Token)
        {
            using HttpClient http = new HttpClient();
            HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:" + m_port + Prefix + route)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            if (token != null)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using HttpResponseMessage answer = await http.SendAsync(request);
            return new Answer { Status = (int)answer.StatusCode, Body = await answer.Content.ReadAsStringAsync() };
        }

        private Task<Answer> Apply(string first, string last = "Jones", string note = "I would like to join.", string address = "203.0.113.7")
        {
            Dictionary<string, object> body = new Dictionary<string, object> { ["first"] = first };
            if (last != null)
                body["last"] = last;
            if (note != null)
                body["note"] = note;
            if (address != null)
                body["address"] = address;
            return PostRaw("signup/apply", JsonSerializer.Serialize(body));
        }

        private Task<Answer> Status(string code, string address = "203.0.113.7")
        {
            return PostRaw("signup/status", JsonSerializer.Serialize(new Dictionary<string, object> { ["code"] = code, ["address"] = address }));
        }

        private Task<Answer> Create(string first, string last, string code, string password = Password, string address = "203.0.113.7")
        {
            Dictionary<string, object> body = new Dictionary<string, object> { ["first"] = first, ["password"] = password, ["code"] = code, ["address"] = address };
            if (last != null)
                body["last"] = last;
            return PostRaw("signup/create", JsonSerializer.Serialize(body));
        }

        private static string HashOf(string code)
        {
            InviteCodes.TryNormalise(code, out string normalised);
            return InviteCodes.Hash(normalised);
        }

        private ApplicationRow RowOf(string code)
        {
            return m_applications.FindByCodeHash(HashOf(code));
        }

        /// <summary>An application made and approved by an operator; returns its code.</summary>
        private async Task<string> Approved(string first = "Alice", string last = "Jones", string address = "203.0.113.50")
        {
            string code = (await Apply(first, last, address: address)).Field("code");
            ApplicationDecisions.Approve(m_applications, m_invites, RowOf(code).Id, m_operator, 14, Now);
            return code;
        }

        // Applying

        [Test]
        public async Task AnApplicationStoresTheNameTheNoteAndTheHashOfItsCodeAndMakesNoAccount()
        {
            Start();

            Answer answer = await Apply("Alice", "Jones", "Please let me in.");

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((200, "applied")));
            string code = answer.Field("code");
            Assert.That(InviteCodes.TryNormalise(code, out _), Is.True, "an application code has the format of an invitation code");
            Assert.That(code, Does.Match("^[0-9A-Z]{5}(-[0-9A-Z]{5}){3}$"));
            ApplicationRow row = RowOf(code);
            Assert.That((row.FirstName, row.LastName, row.Note, row.State, row.Applied, row.Expires), Is.EqualTo(("Alice", "Jones", "Please let me in.", ApplicationState.Waiting, Now, Now + 14 * 86400L)));
            Assert.That(JsonDocument.Parse(answer.Body).RootElement.GetProperty("days").GetInt32(), Is.EqualTo(14));
            Assert.That(m_applications.Everything(), Does.Not.Contain(code).And.Not.Contain(code.Replace("-", "")), "only the hash of the code is kept");
            Assert.That(m_applications.Everything(), Does.Not.Contain(Password));
            Assert.That(m_users.Calls, Is.Empty, "no users row");
            Assert.That(m_users.Taken, Is.Empty);
            Assert.That(m_hasher.Computations, Is.EqualTo(0), "no password, so no hash");
            Assert.That(m_invites.Count, Is.EqualTo(0), "an invitation is made only when an operator approves");
        }

        [Test]
        public async Task ASingleNameApplicationIsStoredWithThePlaceholderLastName()
        {
            Start();

            string code = (await Apply("Zoe", "")).Field("code");

            Assert.That(RowOf(code).LastName, Is.EqualTo(AccountRules.SingleNameLastName));
        }

        [Test]
        public async Task ANameInAnotherScriptAndADecomposedNameAreStoredComposed()
        {
            Start();

            string japanese = (await Apply("田中", "太郎", address: "203.0.113.1")).Field("code");
            string decomposed = (await Apply("José", "Müller", address: "203.0.113.2")).Field("code");

            Assert.That((RowOf(japanese).FirstName, RowOf(japanese).LastName), Is.EqualTo(("田中", "太郎")));
            Assert.That((RowOf(decomposed).FirstName, RowOf(decomposed).LastName), Is.EqualTo(("José", "Müller")));
        }

        [Test]
        public async Task TheNameIsCheckedAtOnceByTheRulesOfAnAccount()
        {
            Start(settings: new SignUpSettings { PostsPerAddressPerHour = 100 });
            m_names.AddPattern("*cosmic*", Guid.Empty, out _);
            m_users.Names.Admit(NameSet.Account, AccountRules.CanonicalUserName("Carol", "Jones"), Guid.NewGuid().ToString());
            m_users.Taken.Add(FakeAccountUsers.Key("Dave", "Jones"));

            Answer badFirst = await Apply("Al ice");
            Answer badLast = await Apply("Alice", "Jo nes");
            Answer resident = await Apply("Alice", "Rеsident");   // a Cyrillic e: a look-alike of the placeholder
            Answer taken = await Apply("Dave", "Jones");
            Answer lookalike = await Apply("Carоl", "Jones");   // a Cyrillic o
            Answer reserved = await Apply("Cosmicbob", "Jones");

            Assert.That(badFirst.Outcome, Is.EqualTo("bad_first_name"));
            Assert.That((badLast.Outcome, resident.Outcome), Is.EqualTo(("bad_last_name", "bad_last_name")));
            Assert.That(taken.Outcome, Is.EqualTo("name_unavailable"));
            Assert.That((lookalike.Status, lookalike.Body), Is.EqualTo((taken.Status, taken.Body)), "a name in use, a look-alike and a reserved name are one class");
            Assert.That((reserved.Status, reserved.Body), Is.EqualTo((taken.Status, taken.Body)));
            Assert.That(m_applications.Count, Is.EqualTo(0), "nothing was stored");
            Assert.That(m_users.Calls, Is.Empty);
        }

        [Test]
        public async Task ASecondLiveApplicationForTheSameNameOrALookAlikeIsRefused()
        {
            Start(settings: new SignUpSettings { PostsPerAddressPerHour = 100, ApplicationsPerAddressPerDay = 100 });

            Assert.That((await Apply("Carol", "Jones")).Outcome, Is.EqualTo("applied"));

            Assert.That((await Apply("Carol", "Jones", address: "203.0.113.2")).Outcome, Is.EqualTo("name_unavailable"));
            Assert.That((await Apply("carol", "JONES", address: "203.0.113.3")).Outcome, Is.EqualTo("name_unavailable"), "whatever its case");
            Assert.That((await Apply("Carоl", "Jones", address: "203.0.113.4")).Outcome, Is.EqualTo("name_unavailable"), "a look-alike");
            Assert.That(m_applications.Count, Is.EqualTo(1));
        }

        [Test]
        public async Task ALapsedApplicationDoesNotHoldTheNameAndAReadIgnoresItBeforeTheSweep()
        {
            Start();
            string code = (await Apply("Carol", "Jones")).Field("code");
            m_applications.Lapse(RowOf(code).Id);

            Assert.That((await Status(code)).Outcome, Is.EqualTo("not_approved"), "a read ignores a lapsed row");
            Assert.That((await Apply("Carol", "Jones", address: "203.0.113.2")).Outcome, Is.EqualTo("applied"), "and its name is free");
        }

        [Test]
        public async Task TheQueueHasACapAndPastItTheAnswerIsFull()
        {
            Start(settings: new SignUpSettings { ApplicationsPendingMax = 2, PostsPerAddressPerHour = 100, ApplicationsPerAddressPerDay = 100 });

            Assert.That((await Apply("Alice")).Outcome, Is.EqualTo("applied"));
            Assert.That((await Apply("Bob")).Outcome, Is.EqualTo("applied"));
            Answer full = await Apply("Carol");

            Assert.That((full.Status, full.Outcome), Is.EqualTo((200, "full")));
            Assert.That(m_applications.Count, Is.EqualTo(2));
        }

        [Test]
        public async Task ADecidedApplicationNoLongerCountsAgainstTheCap()
        {
            Start(settings: new SignUpSettings { ApplicationsPendingMax = 1, PostsPerAddressPerHour = 100, ApplicationsPerAddressPerDay = 100 });
            string code = (await Apply("Alice")).Field("code");
            Assert.That((await Apply("Bob")).Outcome, Is.EqualTo("full"));

            ApplicationDecisions.Reject(m_applications, m_invites, RowOf(code).Id, m_operator);

            Assert.That((await Apply("Bob")).Outcome, Is.EqualTo("applied"));
        }

        [Test]
        public async Task ApplicationsFromOneAddressAreLimitedAndOnlyAStoredOneCounts()
        {
            Start(settings: new SignUpSettings { ApplicationsPerAddressPerDay = 2, PostsPerAddressPerHour = 100 });

            Assert.That((await Apply("Alice")).Outcome, Is.EqualTo("applied"));
            Assert.That((await Apply("Al ice")).Outcome, Is.EqualTo("bad_first_name"), "a refused name is not an application");
            Assert.That((await Apply("Bob")).Outcome, Is.EqualTo("applied"));
            Answer busy = await Apply("Carol");

            Assert.That((busy.Status, busy.Outcome), Is.EqualTo((200, "busy")));
            Assert.That(m_applications.Count, Is.EqualTo(2));
            Assert.That((await Apply("Carol", address: "203.0.113.99")).Outcome, Is.EqualTo("applied"), "another address is not touched");
            Assert.That(await m_counters.GetAsync("signup:apply:203.0.113.7"), Is.EqualTo(2), "a key in the throttle namespace, by address");
        }

        [Test]
        public async Task ApplicationsFromAllAddressesTogetherAreLimitedPerHourAndTheLimitComesBeforeAnyReadOrWrite()
        {
            // Review M1: by address only, a botnet (or one IPv6 /56, which is 256 addresses of the /64 the counters use) fills the queue. A grid-wide hour limit, like the accounts', refuses before the name is checked or anything is stored.
            Start(settings: new SignUpSettings { ApplicationsPerHour = 2, PostsPerAddressPerHour = 100, ApplicationsPerAddressPerDay = 100 });

            Assert.That((await Apply("Alice", address: "203.0.113.1")).Outcome, Is.EqualTo("applied"));
            Assert.That((await Apply("Al ice", address: "203.0.113.2")).Outcome, Is.EqualTo("bad_first_name"), "a refused name is not an application and does not count");
            Assert.That((await Apply("Bob", address: "203.0.113.3")).Outcome, Is.EqualTo("applied"));
            int stored = m_applications.Count;
            int reads = m_applications.Reads;

            Answer busy = await Apply("Carol", address: "203.0.113.4");

            Assert.That((busy.Status, busy.Outcome), Is.EqualTo((200, "busy")));
            Assert.That(m_applications.Count, Is.EqualTo(stored), "nothing was written");
            Assert.That(m_applications.Reads, Is.EqualTo(reads), "nothing was read");
            Assert.That(m_users.Calls, Is.Empty, "and no account was ever made");
            Assert.That(await m_counters.GetAsync("signup:apply-grid"), Is.EqualTo(2), "a key in the throttle namespace, for the whole grid");
        }

        [Test]
        public async Task TheGridWideApplicationHourEndsAnHourAfterTheFirstApplication()
        {
            Start(settings: new SignUpSettings { ApplicationsPerHour = 1, PostsPerAddressPerHour = 100, ApplicationsPerAddressPerDay = 100 });

            Assert.That((await Apply("Alice", address: "203.0.113.1")).Outcome, Is.EqualTo("applied"));
            Assert.That((await Apply("Bob", address: "203.0.113.2")).Outcome, Is.EqualTo("busy"));
            m_clock.Advance(TimeSpan.FromMinutes(61));
            Assert.That((await Apply("Bob", address: "203.0.113.2")).Outcome, Is.EqualTo("applied"));
        }

        [Test]
        public async Task ThePostLimitOfAnAddressCountsApplicationsToo()
        {
            Start(settings: new SignUpSettings { PostsPerAddressPerHour = 2, ApplicationsPerAddressPerDay = 100 });

            await Apply("Al ice");
            await Apply("Al ice");
            Answer busy = await Apply("Alice");

            Assert.That(busy.Outcome, Is.EqualTo("busy"), "any outcome counts toward the hour");
            Assert.That(m_applications.Count, Is.EqualTo(0));
        }

        [Test]
        public async Task TheNoteIsCutBetweenCharactersAt500AndStoredAsTyped()
        {
            Start();
            string emoji = "\U0001F600";
            string typed = new string('a', 499) + emoji + "tail";   // the 500th character is an emoji of two UTF-16 units

            string code = (await Apply("Alice", "Jones", typed)).Field("code");

            string stored = RowOf(code).Note;
            Assert.That(TextLimits.CodePointCount(stored), Is.EqualTo(500));
            Assert.That(stored, Is.EqualTo(new string('a', 499) + emoji), "cut after the last whole character, never inside a pair");
            Assert.That(stored.Any(char.IsHighSurrogate), Is.True);

            string odd = (await Apply("Bob", "Jones", "  two  spaces\tand a tab \u0001 ‮", address: "203.0.113.2")).Field("code");
            Assert.That(RowOf(odd).Note, Is.EqualTo("  two  spaces\tand a tab \u0001 ‮"), "as typed: the command line cleans it when it prints it");
        }

        [Test]
        public async Task TheNoteIsNeverLogged()
        {
            using LogCapture log = new LogCapture();
            Start();
            string note = "typed-note-marker " + new string('z', 40);

            await Apply("Alice", "Jones", note);
            await Apply("Alice", "Jones", note, address: "203.0.113.2");   // refused: the name is held
            m_applications.Fails = new InvalidOperationException("the store typed-note-marker is away");
            await Apply("Bob", "Jones", note, address: "203.0.113.3");

            string everything = String.Join("\n", log.Lines);
            Assert.That(everything, Does.Not.Contain("typed-note-marker"));
            Assert.That(everything, Does.Not.Contain("Alice").And.Not.Contain("Bob"), "nor a name a stranger typed");
        }

        [Test]
        public async Task WithNoNoteAskedForTheNoteIsIgnored()
        {
            Start(settings: new SignUpSettings { AskNote = false });

            string code = (await Apply("Alice", "Jones", "a note nobody asked for")).Field("code");

            Assert.That(RowOf(code).Note, Is.EqualTo(String.Empty));
        }

        [Test]
        public async Task AnApplicationWithNoNoteIsFine()
        {
            Start();

            Assert.That((await Apply("Alice", "Jones", note: null)).Outcome, Is.EqualTo("applied"));
        }

        [TestCase("approval", true)]
        [TestCase("invite,approval", true)]
        [TestCase("invite", false)]
        [TestCase("open", false)]
        [TestCase("", false)]
        public async Task ApplyingWorksOnlyWhileApprovalIsAModeInForce(string modes, bool works)
        {
            Start(modes.Length == 0 ? Array.Empty<string>() : modes.Split(','));

            Answer answer = await Apply("Alice");

            Assert.That(answer.Outcome, Is.EqualTo(works ? "applied" : "closed"));
            Assert.That(m_applications.Count, Is.EqualTo(works ? 1 : 0));
            if (!works)
                Assert.That(await m_counters.GetAsync("signup:post:203.0.113.7"), Is.EqualTo(0), "nothing was attempted");
        }

        [Test]
        public async Task AStoreThatFailsIsAnErrorAndQuotesNothing()
        {
            using LogCapture log = new LogCapture();
            Start();
            m_applications.Fails = new InvalidOperationException("the table typed-marker is away");

            Answer answer = await Apply("Alice");

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((500, "error")));
            Assert.That(String.Join("\n", log.Lines), Does.Not.Contain("typed-marker"));
        }

        [TestCase("{\"first\":5}")]
        [TestCase("{\"first\":\"Alice\",\"note\":[\"typed-marker\"]}")]
        [TestCase("{\"first\":\"Alice\",\"address\":7}")]
        public async Task AFieldThatIsNotAStringIsABadRequestThatEchoesNothing(string body)
        {
            Start();

            Answer answer = await PostRaw("signup/apply", body);

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((400, "bad_request")));
            Assert.That(answer.Body, Does.Not.Contain("typed-marker"));
        }

        [Test]
        public async Task TheRoutesAreBehindTheTokenLikeEveryOther()
        {
            Start();

            Answer apply = await PostRaw("signup/apply", "{\"first\":\"Alice\"}", token: null);
            Answer status = await PostRaw("signup/status", "{\"code\":\"x\"}", token: "wrong-token-0123456789-0123456789-abcdef");

            Assert.That((apply.Status, status.Status), Is.EqualTo((404, 404)), "a stranger is told nothing: the server's own 404");
            Assert.That(m_applications.Count, Is.EqualTo(0));
        }

        // Status

        [Test]
        public async Task AWaitingApplicationSaysWaiting()
        {
            Start();
            string code = (await Apply("Alice")).Field("code");

            Answer answer = await Status(code);

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((200, "waiting")));
            Assert.That(answer.Body, Does.Not.Contain("Alice"), "a waiting application says nothing of itself");
        }

        [TestCase("lower")]
        [TestCase("spaced")]
        [TestCase("dashless")]
        public async Task TheCodeIsAcceptedInAnyCaseWithSpacesAndDashes(string how)
        {
            Start();
            string code = (await Apply("Alice")).Field("code");
            string typed = how switch { "lower" => code.ToLowerInvariant(), "spaced" => code.Replace('-', ' '), _ => code.Replace("-", "") };

            Assert.That((await Status(typed)).Outcome, Is.EqualTo("waiting"));
        }

        [Test]
        public async Task ARejectedALapsedAndAnUnknownCodeAreOneClassWithOneBody()
        {
            Start(settings: new SignUpSettings { WrongCodesPerAddressPerHour = 100, PostsPerAddressPerHour = 100, ApplicationsPerAddressPerDay = 100 });
            string rejected = (await Apply("Alice", address: "203.0.113.1")).Field("code");
            string lapsed = (await Apply("Bob", address: "203.0.113.2")).Field("code");
            ApplicationDecisions.Reject(m_applications, m_invites, RowOf(rejected).Id, m_operator);
            m_applications.Lapse(RowOf(lapsed).Id);

            List<Answer> answers = new List<Answer>();
            foreach (string code in new[] { rejected, lapsed, InviteCodes.Generate(), "NOT-A-CODE", "", new string('A', 500) })
                answers.Add(await Status(code));

            Assert.That(answers.Select(a => a.Outcome).Distinct(), Is.EqualTo(new[] { "not_approved" }));
            Assert.That(answers.Select(a => (a.Status, a.Body)).Distinct().Count(), Is.EqualTo(1));
        }

        [Test]
        public async Task AnApprovedApplicationSaysApprovedWithTheNameItWasFor()
        {
            Start();
            string code = await Approved("Alice", "Jones");

            Answer answer = await Status(code);

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((200, "approved")));
            Assert.That((answer.Field("first"), answer.Field("last"), answer.Field("name")), Is.EqualTo(("Alice", "Jones", "Alice Jones")));
        }

        [Test]
        public async Task ASingleNameIsApprovedWithAnEmptyLastNameThatTheFormCanPostBack()
        {
            Start();
            string code = await Approved("Zoe", "");

            Answer answer = await Status(code);

            Assert.That((answer.Field("first"), answer.Field("last"), answer.Field("name")), Is.EqualTo(("Zoe", "", "Zoe")));
            Assert.That((await Create("Zoe", "", code)).Outcome, Is.EqualTo("created"));
            Assert.That(m_users.Calls.Single().LastName, Is.EqualTo("Resident"));
        }

        [Test]
        public async Task ApprovalWithdrawnByRevokingTheInvitationIsNotApproved()
        {
            Start();
            string code = await Approved("Alice");
            m_invites.Revoke(RowOf(code).Id, null);

            Assert.That((await Status(code)).Outcome, Is.EqualTo("not_approved"));
        }

        [Test]
        public async Task WrongCodesAreLimitedPerAddressAndTheLimitComesBeforeTheTableIsRead()
        {
            Start(settings: new SignUpSettings { WrongCodesPerAddressPerHour = 3 });
            string good = (await Apply("Alice")).Field("code");

            for (int i = 0; i < 3; i++)
                Assert.That((await Status(InviteCodes.Generate())).Outcome, Is.EqualTo("not_approved"), "wrong " + i);
            int reads = m_applications.Reads;

            Answer refused = await Status(good);

            Assert.That(refused.Outcome, Is.EqualTo("busy"), "past the limit even a good code is refused");
            Assert.That(m_applications.Reads, Is.EqualTo(reads), "and the table was not read");
            Assert.That((await Status(good, address: "203.0.113.99")).Outcome, Is.EqualTo("waiting"), "another address is not touched");
        }

        [Test]
        public async Task AWaitingApplicationIsNotAWrongCode()
        {
            Start(settings: new SignUpSettings { WrongCodesPerAddressPerHour = 1 });
            string code = (await Apply("Alice")).Field("code");

            for (int i = 0; i < 5; i++)
                Assert.That((await Status(code)).Outcome, Is.EqualTo("waiting"), "ask " + i);
        }

        [Test]
        public async Task StatusWorksOnlyWhileApprovalIsAMode()
        {
            Start();
            string code = (await Apply("Alice")).Field("code");
            m_modes.Set(new[] { "invite" });

            Assert.That((await Status(code)).Outcome, Is.EqualTo("closed"));
        }

        [Test]
        public async Task AStatusStoreThatFailsIsAnErrorAndQuotesNothing()
        {
            using LogCapture log = new LogCapture();
            Start();
            string code = (await Apply("Alice")).Field("code");
            m_applications.Fails = new InvalidOperationException("the table typed-marker is away");

            Answer answer = await Status(code);

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((500, "error")));
            Assert.That(String.Join("\n", log.Lines), Does.Not.Contain("typed-marker").And.Not.Contain(code));
        }

        [Test]
        public async Task NoCodeIsEverLoggedOrAnswered()
        {
            using LogCapture log = new LogCapture();
            Start(settings: new SignUpSettings { WrongCodesPerAddressPerHour = 1 });
            string wrong = InviteCodes.Generate();
            string good = (await Apply("Alice")).Field("code");

            Answer a = await Status(wrong);
            Answer b = await Status(good);   // busy: past the wrong-code limit
            Answer c = await Status(good, address: "203.0.113.99");

            string everything = String.Join("\n", log.Lines) + a.Body + b.Body + c.Body;
            foreach (string code in new[] { wrong, good })
            {
                Assert.That(everything, Does.Not.Contain(code));
                Assert.That(everything, Does.Not.Contain(code.Replace("-", String.Empty)));
                Assert.That(everything, Does.Not.Contain(HashOf(code)), "nor its hash");
            }
        }

        // Finishing

        [Test]
        public async Task TheApprovedCodeMakesThatNameAndNoOtherAndDeletesTheApplication()
        {
            Start();
            string code = await Approved("Alice", "Jones");
            Guid id = RowOf(code).Id;

            Assert.That((await Create("Bob", "Jones", code)).Outcome, Is.EqualTo("bad_code"), "no other name");
            Assert.That((await Create("Alice", "Smith", code)).Outcome, Is.EqualTo("bad_code"));
            Assert.That(m_users.Calls, Is.Empty);

            Answer made = await Create("Alice", "Jones", code);

            Assert.That((made.Status, made.Outcome), Is.EqualTo((200, "created")));
            Assert.That(m_users.Calls.Single().FirstName, Is.EqualTo("Alice"));
            Assert.That(m_applications.Find(id), Is.Null, "the application is deleted");
            Assert.That(m_applications.Count, Is.EqualTo(0));
            Assert.That((await Status(code)).Outcome, Is.EqualTo("not_approved"), "and the code is gone");
            Assert.That((await Create("Alice", "Jones", code, address: "203.0.113.99")).Outcome, Is.EqualTo("bad_code"), "a second use is no use");
            Assert.That(m_invites.Uses.Single().User, Is.EqualTo(m_users.Calls.Single().Id.Guid), "who was let in by which code is recorded as for any code");
        }

        [Test]
        public async Task AMistypedPasswordLeavesTheApplicationAndTheCodeForAnotherTry()
        {
            Start();
            string code = await Approved("Alice", "Jones");
            Guid id = RowOf(code).Id;

            Assert.That((await Create("Alice", "Jones", code, password: "short")).Outcome, Is.EqualTo("bad_password"));

            Assert.That(m_applications.Find(id), Is.Not.Null);
            Assert.That(m_invites.Find(id).Uses, Is.EqualTo(0), "the use was given back");
            Assert.That((await Create("Alice", "Jones", code)).Outcome, Is.EqualTo("created"));
        }

        [Test]
        public async Task ANameTakenBetweenApprovalAndFinishingEndsTheApplicationAndSaysSo()
        {
            Start();
            string code = await Approved("Alice", "Jones");
            Guid id = RowOf(code).Id;
            m_users.Taken.Add(FakeAccountUsers.Key("Alice", "Jones"));   // someone else got the name meanwhile

            Answer answer = await Create("Alice", "Jones", code);

            Assert.That(answer.Outcome, Is.EqualTo("name_unavailable"));
            Assert.That(m_applications.Find(id), Is.Null, "the application is over");
            Assert.That(m_invites.Find(id).State, Is.EqualTo(InviteState.UsedUp), "and its code cannot be used again");
            m_users.Taken.Remove(FakeAccountUsers.Key("Alice", "Jones"));
            Assert.That((await Create("Alice", "Jones", code, address: "203.0.113.99")).Outcome, Is.EqualTo("bad_code"));
            Assert.That((await Status(code)).Outcome, Is.EqualTo("not_approved"));
            Assert.That(m_users.Calls, Is.Empty);
        }

        [Test]
        public async Task ALostRaceForTheNameAtTheClaimEndsTheApplicationToo()
        {
            Start();
            string code = await Approved("Alice", "Jones");
            m_users.LoseTheRaceWith = NameVerdict.Lookalike;

            Answer answer = await Create("Alice", "Jones", code);

            Assert.That(answer.Outcome, Is.EqualTo("name_unavailable"));
            Assert.That(m_applications.Count, Is.EqualTo(0));
        }

        [Test]
        public async Task WithApprovalAloneAnOrdinaryInvitationCodeDoesNotWork()
        {
            Start();
            string ordinary = InviteIssuing.Issue(m_invites, m_operator, new InviteRequest(), Now).Code;
            string approved = await Approved("Alice", "Jones");

            Assert.That((await Create("Bob", "Jones", ordinary)).Outcome, Is.EqualTo("bad_code"), "approval means an operator said yes to this name");
            Assert.That(m_invites.Find(InviteIssuing.Issue(m_invites, m_operator, new InviteRequest(), Now).Id).Uses, Is.EqualTo(0));
            Assert.That((await Create("Alice", "Jones", approved)).Outcome, Is.EqualTo("created"));
        }

        [Test]
        public async Task WithInviteAndApprovalACodeLetsYouInAtOnce()
        {
            Start(new[] { "invite", "approval" });
            string ordinary = InviteIssuing.Issue(m_invites, m_operator, new InviteRequest(), Now).Code;

            Assert.That((await Create("Bob", "Jones", ordinary)).Outcome, Is.EqualTo("created"));
            Assert.That((await Apply("Carol")).Outcome, Is.EqualTo("applied"), "and without one you ask");
        }

        [Test]
        public async Task WithApprovalAloneNoCodeIsClosed()
        {
            Start();

            Assert.That((await Create("Bob", "Jones", "")).Outcome, Is.EqualTo("closed"));
        }

        [Test]
        public async Task AnApprovedApplicationThatLapsedCannotBeFinished()
        {
            Start();
            string code = await Approved("Alice", "Jones");
            m_applications.Lapse(RowOf(code).Id);
            m_invites.Now = Now + 15 * 86400;   // the invitation lapses with it: it was made for as long as the application

            Assert.That((await Create("Alice", "Jones", code)).Outcome, Is.EqualTo("bad_code"));
        }

        // The sweep

        [Test]
        public async Task TheSweepRemovesLapsedApplicationsAndNoOther()
        {
            Start();
            string lapsed = (await Apply("Alice", address: "203.0.113.1")).Field("code");
            string waiting = (await Apply("Bob", address: "203.0.113.2")).Field("code");
            m_applications.Lapse(RowOf(lapsed).Id);

            new InviteSweeper(m_invites, 90, m_applications).RunOnce();

            Assert.That(m_applications.Count, Is.EqualTo(1));
            Assert.That(RowOf(waiting), Is.Not.Null);
        }

        [Test]
        public void AStoreThatIsAwayIsNotACrashForTheSweep()
        {
            m_invites = new MemoryInviteStore { Now = Now };
            m_applications = new MemoryApplicationStore { Now = Now, Fails = new InvalidOperationException("typed-marker") };

            using LogCapture log = new LogCapture();
            Assert.DoesNotThrow(() => new InviteSweeper(m_invites, 90, m_applications).RunOnce());
            Assert.That(String.Join("\n", log.Lines), Does.Not.Contain("typed-marker"));
        }

        // The wire

        [Test]
        public async Task TheAnswersArePinnedByGoldenFiles()
        {
            Start(settings: new SignUpSettings { ApplicationsPendingMax = 1, PostsPerAddressPerHour = 100, ApplicationsPerAddressPerDay = 100 });

            Answer applied = await Apply("Alice", "Jones");
            GoldenJson.Assert(applied.Body, "account-service-signup-apply-applied");
            GoldenJson.Assert((await Apply("Bob", "Jones")).Body, "account-service-signup-apply-full");
            GoldenJson.Assert((await Apply("Al ice", "Jones")).Body, "account-service-signup-apply-bad-name");
            GoldenJson.Assert((await Status(applied.Field("code"))).Body, "account-service-signup-status-waiting");
            GoldenJson.Assert((await Status(InviteCodes.Generate())).Body, "account-service-signup-status-not-approved");
            ApplicationDecisions.Approve(m_applications, m_invites, RowOf(applied.Field("code")).Id, m_operator, 14, Now);
            GoldenJson.Assert((await Status(applied.Field("code"))).Body, "account-service-signup-status-approved");
        }
    }
}
