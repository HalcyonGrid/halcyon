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
using Halcyon.Framework.Communications;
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
    /// <c>signup/create</c> of the account service in <c>open</c> mode (ADR 0051 decisions 3, 4 and 7, brief 123 item C1 stage 2): an account is made by the one function; every throttle refuses at its limit
    /// and before any hash is paid for (the hasher's calls are counted); the address that is counted is the one in the call; a taken name, a look-alike and a reserved name are one class; and nothing a stranger typed is logged.
    /// </summary>
    [TestFixture]
    public class SignUpCreateTests
    {
        private const string Token = "account-service-token-0123456789-abcdefghij";
        private const string CreatePath = "/account-service/v1/signup/create";
        private const string Password = "a-good-password";

        private BaseHttpServer m_server;
        private int m_port;
        private FakeAccountUsers m_users;
        private MemoryNameStore m_store;
        private Argon2idHasher m_hasher;
        private ManualTimeProvider m_clock;
        private MemoryThrottleCounters m_counters;
        private LoginGate m_gate;

        private void Start(string[] modes = null, SignUpSettings settings = null, IThrottleCounters counters = null, LoginGate gate = null)
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            m_port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();

            m_clock = new ManualTimeProvider();
            m_counters = new MemoryThrottleCounters(m_clock);
            m_gate = gate ?? new LoginGate(8);
            m_store = new MemoryNameStore();
            m_hasher = new Argon2idHasher();
            m_users = new FakeAccountUsers { Passwords = new PasswordVerifier(m_hasher) };
            m_users.Names = new NameGuard(m_store, new NamePolicySettings { Mode = ConfusablesMode.Refuse });

            SignUpModesSetting modeSetting = new SignUpModesSetting(new FakeGridSettings(), modes ?? new[] { "open" }, TimeSpan.Zero);
            SignUpService service = new SignUpService(m_users, modeSetting, settings ?? new SignUpSettings(), counters ?? m_counters, m_gate);
            AccountServiceRoutes routes = new AccountServiceRoutes(new AccountServiceSettings { Token = Token }, modeSetting, service);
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

        private async Task<Answer> PostRaw(string body)
        {
            using HttpClient http = new HttpClient();
            HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:" + m_port + CreatePath)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
            using HttpResponseMessage answer = await http.SendAsync(request);
            return new Answer { Status = (int)answer.StatusCode, Body = await answer.Content.ReadAsStringAsync() };
        }

        private Task<Answer> SignUp(string first, string last = null, string password = Password, string address = "203.0.113.7")
        {
            Dictionary<string, object> body = new Dictionary<string, object> { ["first"] = first, ["password"] = password };
            if (last != null)
                body["last"] = last;
            if (address != null)
                body["address"] = address;
            return PostRaw(JsonSerializer.Serialize(body));
        }

        // The account

        [Test]
        public async Task InOpenModeAnAccountIsMadeThroughTheOneFunctionWithTheDefaults()
        {
            Start();

            Answer answer = await SignUp("Alice", "Jones");

            Assert.That(answer.Status, Is.EqualTo(200));
            Assert.That(answer.Outcome, Is.EqualTo("created"));
            Assert.That((answer.Field("first"), answer.Field("last"), answer.Field("name")), Is.EqualTo(("Alice", "Jones", "Alice Jones")));
            FakeAccountUsers.Call call = m_users.Calls.Single();
            Assert.That((call.FirstName, call.LastName, call.Email, call.AllowReservedName), Is.EqualTo(("Alice", "Jones", "", false)));
            Assert.That((call.RegionX, call.RegionY), Is.EqualTo((AccountRules.DefaultStartRegion, AccountRules.DefaultStartRegion)));
            Assert.That(m_hasher.Computations, Is.EqualTo(1));
        }

        [Test]
        public async Task ASingleNameAccountHasNoLastNameToTypeAndIsShownByItsFirstName()
        {
            Start();

            Answer answer = await SignUp("Bob");

            Assert.That(answer.Outcome, Is.EqualTo("created"));
            Assert.That(answer.Field("last"), Is.EqualTo("Resident"));
            Assert.That(answer.Field("name"), Is.EqualTo("Bob"), "what is typed at the viewer's login");
            Assert.That(m_users.Calls.Single().LastName, Is.EqualTo("Resident"));
        }

        [Test]
        public async Task ANameInANonLatinScriptIsMadeAndADecomposedNameIsStoredComposed()
        {
            Start();

            Answer japanese = await SignUp("田中", "太郎", address: "203.0.113.1");
            Answer decomposed = await SignUp("José", "Müller", address: "203.0.113.2");

            Assert.That(japanese.Outcome, Is.EqualTo("created"));
            Assert.That(japanese.Field("name"), Is.EqualTo("田中 太郎"));
            Assert.That(decomposed.Outcome, Is.EqualTo("created"));
            Assert.That((decomposed.Field("first"), decomposed.Field("last")), Is.EqualTo(("José", "Müller")));
            Assert.That(m_users.Calls.Last().FirstName, Is.EqualTo("José"), "stored composed");
        }

        [Test]
        public async Task ATakenALookAlikeAndAReservedNameAreOneClassWithOneBody()
        {
            Start();
            m_store.AddPattern("*cosmic*", Guid.Empty, out _);
            m_users.Names.Admit(NameSet.Account, AccountRules.CanonicalUserName("Carol", "Jones"), Guid.NewGuid().ToString());
            m_users.Taken.Add(FakeAccountUsers.Key("Dave", "Jones"));

            Answer taken = await SignUp("Dave", "Jones", address: "203.0.113.1");
            Answer lookalike = await SignUp("Carоl", "Jones", address: "203.0.113.2");   // a Cyrillic o
            Answer reserved = await SignUp("Cosmicbob", "Jones", address: "203.0.113.3");

            Assert.That(taken.Outcome, Is.EqualTo("name_unavailable"));
            Assert.That((lookalike.Status, lookalike.Body), Is.EqualTo((taken.Status, taken.Body)));
            Assert.That((reserved.Status, reserved.Body), Is.EqualTo((taken.Status, taken.Body)));
            Assert.That(m_users.Calls, Is.Empty);
            Assert.That(m_hasher.Computations, Is.EqualTo(0));
        }

        [Test]
        public async Task ALostRaceForTheNameIsTheSameClass()
        {
            Start();
            m_users.LoseTheRaceWith = NameVerdict.Lookalike;

            Assert.That((await SignUp("Alice", "Jones")).Outcome, Is.EqualTo("name_unavailable"));
        }

        [Test]
        public async Task TheRulesOfTheNameAndThePasswordAreOneClassEachAndCostNoHash()
        {
            Start();

            Assert.That((await SignUp("A B", "Jones")).Outcome, Is.EqualTo("bad_first_name"));
            Assert.That((await SignUp("Alice", "J:ones")).Outcome, Is.EqualTo("bad_last_name"));
            Assert.That((await SignUp("Alice", "resident")).Outcome, Is.EqualTo("bad_last_name"));
            Assert.That((await SignUp("Alice", "Jones", password: "short")).Outcome, Is.EqualTo("bad_password"));
            Assert.That((await SignUp("Alice", "Jones", password: "")).Outcome, Is.EqualTo("bad_password"));
            Assert.That(m_hasher.Computations, Is.EqualTo(0));
            Assert.That(m_users.Calls, Is.Empty);
        }

        [Test]
        public async Task AnAnswerCarriesNoCauseAndNeverTheValuesTyped()
        {
            Start();

            Answer bad = await SignUp("Zebulon X", "Quincy", password: "typed-secret-pw1");

            Assert.That(bad.Body, Does.Not.Contain("Zebulon").And.Not.Contain("Quincy").And.Not.Contain("typed-secret-pw1"));
        }

        [Test]
        public async Task AMalformedBodyIsABadRequestThatEchoesNothing()
        {
            Start();

            foreach (string body in new[] { "{not json typed-marker", "{\"first\":5,\"password\":\"x\"}", "{\"first\":\"Alice\",\"password\":[\"typed-marker\"]}", "{\"first\":\"Alice\",\"last\":{\"typed-marker\":1},\"password\":\"a-good-password\"}", "{\"first\":\"Alice\",\"password\":\"a-good-password\",\"address\":7}" })
            {
                Answer answer = await PostRaw(body);
                Assert.That(answer.Status, Is.EqualTo(400), body);
                Assert.That(answer.Outcome, Is.EqualTo("bad_request"), body);
                Assert.That(answer.Body, Does.Not.Contain("typed-marker"), body);
            }
            Assert.That(m_users.Calls, Is.Empty);
        }

        [Test]
        public async Task AMissingFirstNameOrPasswordIsTheClassOfThatFieldNotABadRequest()
        {
            Start();

            Assert.That((await PostRaw("{\"password\":\"a-good-password\"}")).Outcome, Is.EqualTo("bad_first_name"));
            Assert.That((await PostRaw("{\"first\":\"Alice\"}")).Outcome, Is.EqualTo("bad_password"));
            Assert.That((await PostRaw("")).Outcome, Is.EqualTo("bad_first_name"));
        }

        // The modes

        [TestCase("")]
        [TestCase("invite")]
        [TestCase("approval")]
        [TestCase("invite,approval")]
        public async Task WithoutTheOpenModeAnAttemptIsClosedAndCostsNothing(string modeList)
        {
            Start(modeList.Split(',', StringSplitOptions.RemoveEmptyEntries));

            Answer answer = await SignUp("Alice", "Jones");

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((200, "closed")));
            Assert.That(m_users.Calls, Is.Empty);
            Assert.That(m_hasher.Computations, Is.EqualTo(0));
            Assert.That(await m_counters.GetAsync("signup:post:203.0.113.7"), Is.EqualTo(0), "nothing was attempted, so nothing is counted");
        }

        [Test]
        public async Task OpenWithAnInviteModeStillMakesAccountsAtOnce()
        {
            Start(new[] { "invite", "open" });

            Assert.That((await SignUp("Alice", "Jones")).Outcome, Is.EqualTo("created"));
        }

        // The throttles

        [Test]
        public async Task PostsFromOneAddressAreLimitedWhateverTheirOutcomeAndBeforeAnyHash()
        {
            Start(settings: new SignUpSettings { PostsPerAddressPerHour = 3 });

            // Three posts that all fail on the password: counted all the same.
            for (int i = 0; i < 3; i++)
                Assert.That((await SignUp("Alice", "Jones", password: "short")).Outcome, Is.EqualTo("bad_password"), "post " + i);

            Answer fourth = await SignUp("Alice", "Jones");
            Assert.That(fourth.Outcome, Is.EqualTo("busy"), "refused at its limit, though this one was good");
            Assert.That(m_hasher.Computations, Is.EqualTo(0));
            Assert.That(m_users.Calls, Is.Empty);

            Assert.That((await SignUp("Alice", "Jones", address: "203.0.113.99")).Outcome, Is.EqualTo("created"), "another address is not touched");
        }

        [Test]
        public async Task TheHourOfThePostLimitEndsAnHourAfterItsFirstPost()
        {
            Start(settings: new SignUpSettings { PostsPerAddressPerHour = 1 });

            Assert.That((await SignUp("Alice", "Jones")).Outcome, Is.EqualTo("created"));
            Assert.That((await SignUp("Bob", "Jones")).Outcome, Is.EqualTo("busy"));
            m_clock.Advance(TimeSpan.FromMinutes(59));
            Assert.That((await SignUp("Bob", "Jones")).Outcome, Is.EqualTo("busy"));
            m_clock.Advance(TimeSpan.FromMinutes(2));
            Assert.That((await SignUp("Bob", "Jones")).Outcome, Is.EqualTo("created"));
        }

        [Test]
        public async Task AccountsMadeFromOneAddressAreLimitedPerDayAndAFailedPostDoesNotCount()
        {
            Start(settings: new SignUpSettings { AccountsPerAddressPerDay = 2 });

            m_users.Taken.Add(FakeAccountUsers.Key("Taken", "One"));
            Assert.That((await SignUp("Taken", "One")).Outcome, Is.EqualTo("name_unavailable"));
            Assert.That((await SignUp("Alice", "Jones")).Outcome, Is.EqualTo("created"));
            Assert.That((await SignUp("Bob", "Jones")).Outcome, Is.EqualTo("created"));
            long hashes = m_hasher.Computations;

            Answer third = await SignUp("Carol", "Jones");

            Assert.That(third.Outcome, Is.EqualTo("busy"));
            Assert.That(m_hasher.Computations, Is.EqualTo(hashes), "refused before a hash");
            Assert.That((await SignUp("Carol", "Jones", address: "203.0.113.50")).Outcome, Is.EqualTo("created"));

            m_clock.Advance(TimeSpan.FromHours(23));
            Assert.That((await SignUp("Dan", "Jones")).Outcome, Is.EqualTo("busy"));
            m_clock.Advance(TimeSpan.FromHours(2));
            Assert.That((await SignUp("Dan", "Jones")).Outcome, Is.EqualTo("created"));
        }

        [Test]
        public async Task AccountsMadeOnTheWholeGridAreLimitedPerHourWhateverTheAddress()
        {
            Start(settings: new SignUpSettings { AccountsPerHour = 2 });

            Assert.That((await SignUp("Alice", "Jones", address: "203.0.113.1")).Outcome, Is.EqualTo("created"));
            Assert.That((await SignUp("Bob", "Jones", address: "203.0.113.2")).Outcome, Is.EqualTo("created"));
            long hashes = m_hasher.Computations;

            Answer third = await SignUp("Carol", "Jones", address: "203.0.113.3");

            Assert.That(third.Outcome, Is.EqualTo("busy"));
            Assert.That(m_hasher.Computations, Is.EqualTo(hashes));
            m_clock.Advance(TimeSpan.FromMinutes(61));
            Assert.That((await SignUp("Carol", "Jones", address: "203.0.113.3")).Outcome, Is.EqualTo("created"));
        }

        [Test]
        public async Task TheAddressCountedIsTheOneInTheCallAndAnIpv6AddressCountsByItsSixtyFourBits()
        {
            Start(settings: new SignUpSettings { PostsPerAddressPerHour = 1 });

            Assert.That((await SignUp("Alice", "Jones", address: "2001:db8:1:2::1")).Outcome, Is.EqualTo("created"));
            Assert.That((await SignUp("Bob", "Jones", address: "2001:db8:1:2:ffff::9")).Outcome, Is.EqualTo("busy"), "the same /64");
            Assert.That((await SignUp("Bob", "Jones", address: "2001:db8:1:3::1")).Outcome, Is.EqualTo("created"), "another /64");
            Assert.That((await SignUp("Carol", "Jones", address: "198.51.100.4")).Outcome, Is.EqualTo("created"), "an IPv4 address is its own");
        }

        [Test]
        public async Task ACallWithNoAddressOrAnUnreadableOneCountsUnderOneUnknownAddressAndIsLimited()
        {
            Start(settings: new SignUpSettings { PostsPerAddressPerHour = 1 });

            Assert.That((await SignUp("Alice", "Jones", address: null)).Outcome, Is.EqualTo("created"));
            Assert.That((await SignUp("Bob", "Jones", address: "not an address")).Outcome, Is.EqualTo("busy"));
        }

        [Test]
        public async Task AFullGateIsBusyAndTheAddressesShareOfItIsToo()
        {
            LoginGate gate = new LoginGate(2, 1);
            Start(gate: gate);

            using (IDisposable held = gate.TryEnter(IPAddress.Parse("203.0.113.7"), out _))
            {
                Assert.That((await SignUp("Alice", "Jones")).Outcome, Is.EqualTo("busy"), "its share is held");
                Assert.That(m_hasher.Computations, Is.EqualTo(0));
                Assert.That((await SignUp("Alice", "Jones", address: "203.0.113.8")).Outcome, Is.EqualTo("created"), "another address still has a slot");
            }
            Assert.That(gate.InUse, Is.EqualTo(0));
        }

        [Test]
        public async Task ABusyAnswerForTheGateIsNotAnAccountMade()
        {
            LoginGate gate = new LoginGate(1);
            Start(settings: new SignUpSettings { AccountsPerAddressPerDay = 1 }, gate: gate);

            using (IDisposable held = gate.TryEnter())
                Assert.That((await SignUp("Alice", "Jones")).Outcome, Is.EqualTo("busy"));

            Assert.That((await SignUp("Alice", "Jones")).Outcome, Is.EqualTo("created"), "the refused post did not use the day's account");
        }

        private sealed class BrokenCounters : IThrottleCounters
        {
            public Task<(long Count, TimeSpan RetryAfter)> IncrementAsync(string key, TimeSpan window) { throw new InvalidOperationException("the store typed-marker is away"); }

            public Task<long> GetAsync(string key) { throw new InvalidOperationException("the store typed-marker is away"); }

            public Task ResetAsync(string key) { throw new InvalidOperationException("the store typed-marker is away"); }
        }

        [Test]
        public async Task WhenTheCountersCannotAnswerNoAccountIsMadeAndNothingIsQuoted()
        {
            using LogCapture log = new LogCapture();
            Start(counters: new BrokenCounters());

            Answer answer = await SignUp("Alice", "Jones");

            Assert.That(answer.Outcome, Is.EqualTo("busy"), "closed on failure: an unauthenticated form never makes an account it could not count");
            Assert.That(m_users.Calls, Is.Empty);
            Assert.That(m_hasher.Computations, Is.EqualTo(0));
            Assert.That(String.Join("\n", log.Lines), Does.Not.Contain("typed-marker"));
        }

        [Test]
        public async Task NoValueATypedIsLogged()
        {
            using LogCapture log = new LogCapture();
            Start();
            m_users.Throw = true;

            await SignUp("Zebulon", "Quincy", password: "typed-secret-pw1", address: "203.0.113.77");
            m_users.Throw = false;
            await SignUp("Yolanda", "Quincy", password: "typed-secret-pw2", address: "203.0.113.78");
            await SignUp("A B", "Quincy", password: "typed-secret-pw3", address: "203.0.113.79");

            string all = String.Join("\n", log.Lines);
            Assert.That(all, Does.Not.Contain("Zebulon").And.Not.Contain("Yolanda").And.Not.Contain("Quincy"));
            Assert.That(all, Does.Not.Contain("typed-secret-pw"));
        }

        [Test]
        public async Task AnAccountThatCouldNotBeStoredIsAnErrorClassNotACause()
        {
            Start();
            m_users.FailToStore = true;

            Answer answer = await SignUp("Alice", "Jones");

            Assert.That(answer.Status, Is.EqualTo(500));
            Assert.That(answer.Outcome, Is.EqualTo("error"));
        }

        [Test]
        public async Task TheAnswersArePinnedByGoldenFiles()
        {
            Start();
            m_store.AddPattern("*cosmic*", Guid.Empty, out _);

            GoldenJson.Assert((await SignUp("Alice", "Jones")).Body, "account-service-signup-create-created");
            GoldenJson.Assert((await SignUp("Cosmicbob", "Jones", address: "203.0.113.9")).Body, "account-service-signup-create-refused");
        }
    }
}
