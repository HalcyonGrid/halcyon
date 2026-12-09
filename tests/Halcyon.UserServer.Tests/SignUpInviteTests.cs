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
    /// <c>signup/create</c> with the <c>invite</c> mode (ADR 0051 decisions 4.1 and 5, brief 123 item C1 stage 3): a valid code makes the account at once and the use is taken and recorded; a code that is wrong, used up,
    /// expired, revoked, for another name or malformed is one class whatever was wrong with it; the wrong-code limit of an address refuses before the table is read; a code is accepted in lower case, with spaces and with
    /// dashes; with <c>invite</c> alone, no code is "closed"; a refusal after the code was valid gives the use back; a code is never in an answer or a log.
    /// </summary>
    [TestFixture]
    public class SignUpInviteTests
    {
        private const string Token = "account-service-token-0123456789-abcdefghij";
        private const string CreatePath = "/account-service/v1/signup/create";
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
        private readonly Guid m_maker = Guid.NewGuid();

        private void Start(string[] modes = null, SignUpSettings settings = null, MemoryInviteStore invites = null)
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
            m_invites = invites ?? new MemoryInviteStore { Now = Now };

            SignUpModesSetting modeSetting = new SignUpModesSetting(new FakeGridSettings(), modes ?? new[] { "invite" }, TimeSpan.Zero);
            SignUpService service = new SignUpService(m_users, modeSetting, settings ?? new SignUpSettings(), m_counters, new LoginGate(8), m_invites);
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

        private Task<Answer> SignUp(string first, string last, string code, string password = Password, string address = "203.0.113.7")
        {
            Dictionary<string, object> body = new Dictionary<string, object> { ["first"] = first, ["password"] = password };
            if (last != null)
                body["last"] = last;
            if (code != null)
                body["code"] = code;
            if (address != null)
                body["address"] = address;
            return PostRaw(JsonSerializer.Serialize(body));
        }

        /// <summary>A code made through the one way a code is made; returns what the maker would hand out.</summary>
        private string Issue(InviteRequest request = null, long? now = null, Guid? maker = null)
        {
            return InviteIssuing.Issue(m_invites, maker ?? m_maker, request ?? new InviteRequest(), now ?? Now).Code;
        }

        private InviteRow RowOf(string code)
        {
            InviteCodes.TryNormalise(code, out string normalised);
            string hash = InviteCodes.Hash(normalised);
            return m_invites.List(new InviteFilter(InviteStateFilter.All), 100, null).Items.Single(r => m_invites.Everything().Contains(r.Id + "|" + hash));
        }

        // A valid code

        [Test]
        public async Task AValidCodeMakesTheAccountAtOnceAndTheUseIsTakenAndRecorded()
        {
            Start();
            string code = Issue();

            Answer answer = await SignUp("Alice", "Jones", code);

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((200, "created")));
            FakeAccountUsers.Call call = m_users.Calls.Single();
            Assert.That((call.FirstName, call.LastName, call.Email, call.AllowReservedName), Is.EqualTo(("Alice", "Jones", "", false)));
            InviteRow row = RowOf(code);
            Assert.That((row.Uses, row.State), Is.EqualTo((1, InviteState.UsedUp)));
            (Guid invite, Guid user, long used) = m_invites.Uses.Single();
            Assert.That((invite, user, used), Is.EqualTo((row.Id, call.Id.Guid, Now)), "who was invited, by which code, when");
            Assert.That(answer.Body, Does.Not.Contain(code), "the code is never in an answer");
        }

        [TestCase("lower")]
        [TestCase("spaced")]
        [TestCase("dashless")]
        [TestCase("sloppy")]
        public async Task ACodeIsAcceptedInLowerCaseWithSpacesAndWithDashes(string how)
        {
            Start();
            string code = Issue();
            string typed = how switch
            {
                "lower" => code.ToLowerInvariant(),
                "spaced" => code.Replace('-', ' '),
                "dashless" => code.Replace("-", String.Empty),
                _ => " " + code.ToLowerInvariant().Replace("-", " - ") + "\t",
            };

            Assert.That((await SignUp("Alice", "Jones", typed)).Outcome, Is.EqualTo("created"), typed);
        }

        [Test]
        public async Task AUsedUpCodeIsOneClassAndAnUnlimitedCodeServesAnyNumber()
        {
            Start(settings: new SignUpSettings { AccountsPerAddressPerDay = 100, AccountsPerHour = 100, PostsPerAddressPerHour = 100 });
            string single = Issue();
            string group = Issue(new InviteRequest { Unlimited = true });
            string three = Issue(new InviteRequest { MaxUses = 3 });

            Assert.That((await SignUp("Alice", "Jones", single)).Outcome, Is.EqualTo("created"));
            Assert.That((await SignUp("Bob", "Jones", single)).Outcome, Is.EqualTo("bad_code"));
            for (int i = 0; i < 6; i++)
                Assert.That((await SignUp("Group" + i, "Jones", group)).Outcome, Is.EqualTo("created"), "unlimited, use " + i);
            for (int i = 0; i < 3; i++)
                Assert.That((await SignUp("Three" + i, "Jones", three)).Outcome, Is.EqualTo("created"), "three, use " + i);
            Assert.That((await SignUp("Three9", "Jones", three)).Outcome, Is.EqualTo("bad_code"));
            Assert.That(m_invites.Uses.Count, Is.EqualTo(10));
        }

        // A wrong code is one class

        [Test]
        public async Task AWrongCodeIsOneClassWhateverWasWrongWithItAndNothingIsHashedOrMade()
        {
            Start(settings: new SignUpSettings { WrongCodesPerAddressPerHour = 100 });
            string expired = Issue(new InviteRequest { LifetimeHours = 1 });
            string revoked = Issue();
            string usedUp = Issue();
            string forOther = Issue(new InviteRequest { ForFirst = "Zed", ForLast = "Quux" });
            m_invites.Revoke(RowOf(revoked).Id, null);
            InviteCodes.TryNormalise(usedUp, out string usedUpNormalised);
            m_invites.TryUse(InviteCodes.Hash(usedUpNormalised), "", "");
            m_invites.Now = Now + 2 * 3600;   // an hour and more later: the one-hour code has ended

            string[] typed =
            {
                InviteCodes.Generate(),   // a code nobody made
                expired, revoked, usedUp, forOther,
                "NOT-A-CODE", "12345", new string('A', 500), "ÄÖÜ-ÄÖÜ", "ABCDE-FGHJK-MNPQR-STVWU",
            };
            List<(int, string)> answers = new List<(int, string)>();
            foreach (string code in typed)
            {
                Answer answer = await SignUp("Alice", "Jones", code);
                Assert.That(answer.Outcome, Is.EqualTo("bad_code"), code);
                answers.Add((answer.Status, answer.Body));
            }

            Assert.That(answers.Distinct().Count(), Is.EqualTo(1), "one status and one body for every kind of wrong code");
            Assert.That(m_users.Calls, Is.Empty);
            Assert.That(m_hasher.Computations, Is.EqualTo(0));
        }

        [Test]
        public async Task ACodeForAnotherNameMakesOnlyThatNameAndIsNotUsedUpByTheWrongOne()
        {
            Start();
            string code = Issue(new InviteRequest { ForFirst = "Alice", ForLast = "Jones" });

            Assert.That((await SignUp("Bob", "Jones", code)).Outcome, Is.EqualTo("bad_code"));
            Assert.That((await SignUp("Alice", "Smith", code)).Outcome, Is.EqualTo("bad_code"));
            Assert.That(RowOf(code).Uses, Is.EqualTo(0), "the wrong name took nothing");

            Assert.That((await SignUp("Alice", "Jones", code, address: "203.0.113.9")).Outcome, Is.EqualTo("created"));
            Assert.That(m_users.Calls.Single().FirstName, Is.EqualTo("Alice"));
            Assert.That(RowOf(code).Uses, Is.EqualTo(1));
        }

        [Test]
        public async Task ACodeBoundToANameServesExactlyThatNameAsAnAccountWouldBeStoredNotACaseOrAccentVariant()
        {
            // Review L6: the use compared the name with the column's collation, so an approval of "Jose Smith" served "JOSE Smith", "jose smith" and "Jos\u00e9 Smith". An account is stored with the case and the letters it was
            // made with (ADR 0044: the skeleton keys are for uniqueness, not for the name), so the approval is for those letters: ordinal, after the same composition the account would get.
            Start(settings: new SignUpSettings { WrongCodesPerAddressPerHour = 100 });
            string code = Issue(new InviteRequest { ForFirst = "Jose", ForLast = "Smith" });

            Assert.That((await SignUp("JOS\u00c9", "Smith", code)).Outcome, Is.EqualTo("bad_code"), "an accent");
            Assert.That((await SignUp("jose", "smith", code)).Outcome, Is.EqualTo("bad_code"), "the case");
            Assert.That((await SignUp("Jose", "SMITH", code)).Outcome, Is.EqualTo("bad_code"), "the case of the last name");
            Assert.That(RowOf(code).Uses, Is.EqualTo(0), "none of them took the use");

            Assert.That((await SignUp("Jose", "Smith", code, address: "203.0.113.9")).Outcome, Is.EqualTo("created"));
            Assert.That((m_users.Calls.Single().FirstName, m_users.Calls.Single().LastName), Is.EqualTo(("Jose", "Smith")));
        }

        [Test]
        public async Task ACodeBoundToAComposedNameServesItsDecomposedSpellingToo()
        {
            Start();
            string code = Issue(new InviteRequest { ForFirst = "Jos\u00e9", ForLast = "Smith" });

            Assert.That((await SignUp("Jose\u0301", "Smith", code)).Outcome, Is.EqualTo("created"), "typed decomposed: the same name once composed");
            Assert.That(m_users.Calls.Single().FirstName, Is.EqualTo("Jos\u00e9"));
        }

        [Test]
        public async Task ACodeForASingleNameMakesThatSingleNameAccount()
        {
            Start();
            string code = Issue(new InviteRequest { ForFirst = "Zoe" });

            Assert.That((await SignUp("Zoe", "Jones", code)).Outcome, Is.EqualTo("bad_code"));
            Assert.That((await SignUp("Zoe", null, code)).Outcome, Is.EqualTo("created"));
            Assert.That(m_users.Calls.Single().LastName, Is.EqualTo("Resident"));
        }

        [Test]
        public async Task TheNameIsComparedAsAnAccountWouldStoreItComposed()
        {
            Start();
            string code = Issue(new InviteRequest { ForFirst = "José", ForLast = "Müller" });   // composed in the store

            Assert.That((await SignUp("José", "Müller", code)).Outcome, Is.EqualTo("created"), "typed decomposed");
        }

        // The wrong-code limit

        [Test]
        public async Task WrongCodesFromOneAddressAreLimitedAndTheLimitRefusesBeforeTheTableIsRead()
        {
            Start(settings: new SignUpSettings { WrongCodesPerAddressPerHour = 3 });
            string good = Issue();

            for (int i = 0; i < 3; i++)
                Assert.That((await SignUp("Alice", "Jones", InviteCodes.Generate())).Outcome, Is.EqualTo("bad_code"), "wrong " + i);
            int reads = m_invites.Reads;

            Answer refused = await SignUp("Alice", "Jones", good);

            Assert.That(refused.Outcome, Is.EqualTo("busy"), "past the limit even a good code is refused");
            Assert.That(m_invites.Reads, Is.EqualTo(reads), "and the table was not read");
            Assert.That(m_hasher.Computations, Is.EqualTo(0));
            Assert.That(RowOf(good).Uses, Is.EqualTo(0));

            Assert.That((await SignUp("Alice", "Jones", good, address: "203.0.113.99")).Outcome, Is.EqualTo("created"), "another address is not touched");
        }

        [Test]
        public async Task TheWrongCodeHourEndsAnHourAfterTheFirstWrongCode()
        {
            Start(settings: new SignUpSettings { WrongCodesPerAddressPerHour = 1, PostsPerAddressPerHour = 100 });
            string good = Issue();
            await SignUp("Alice", "Jones", InviteCodes.Generate());

            Assert.That((await SignUp("Alice", "Jones", good)).Outcome, Is.EqualTo("busy"));
            m_clock.Advance(TimeSpan.FromMinutes(61));
            Assert.That((await SignUp("Alice", "Jones", good)).Outcome, Is.EqualTo("created"));
        }

        [Test]
        public async Task ARightCodeDoesNotCountAsAWrongOne()
        {
            Start(settings: new SignUpSettings { WrongCodesPerAddressPerHour = 1, AccountsPerAddressPerDay = 100, AccountsPerHour = 100 });

            for (int i = 0; i < 5; i++)
                Assert.That((await SignUp("Alice" + i, "Jones", Issue())).Outcome, Is.EqualTo("created"), "right " + i);
        }

        [Test]
        public async Task TheWrongCodeCounterIsSharedByTheStoreSoItHoldsAcrossCopies()
        {
            Start(settings: new SignUpSettings { WrongCodesPerAddressPerHour = 5 });

            await SignUp("Alice", "Jones", InviteCodes.Generate(), address: "203.0.113.20");

            Assert.That(await m_counters.GetAsync("signup:code:203.0.113.20"), Is.EqualTo(1), "a key in the throttle namespace, by address");
        }

        // Closed

        [TestCase(null)]
        [TestCase("")]
        [TestCase("   ")]
        public async Task WithInviteAloneNoCodeIsClosedAndNothingIsCountedOrRead(string code)
        {
            Start(new[] { "invite" });

            Answer answer = await SignUp("Alice", "Jones", code);

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((200, "closed")));
            Assert.That(m_invites.Reads, Is.EqualTo(0));
            Assert.That(m_users.Calls, Is.Empty);
            Assert.That(await m_counters.GetAsync("signup:post:203.0.113.7"), Is.EqualTo(0));
            Assert.That(await m_counters.GetAsync("signup:code:203.0.113.7"), Is.EqualTo(0));
        }

        [Test]
        public async Task InInviteModeACodeIsNeededEvenWhenTheOtherModesAreNot()
        {
            Start(new[] { "approval" });
            string code = Issue();

            Assert.That((await SignUp("Alice", "Jones", code)).Outcome, Is.EqualTo("closed"), "approval alone has no code path in this stage: the application is stage 4");
        }

        [Test]
        public async Task WithOpenAndInviteNoCodeIsNeededAndAGivenCodeIsRecordedWhenItIsValid()
        {
            Start(new[] { "invite", "open" });
            string code = Issue();

            Assert.That((await SignUp("Alice", "Jones", null)).Outcome, Is.EqualTo("created"));
            Assert.That((await SignUp("Bob", "Jones", code)).Outcome, Is.EqualTo("created"));
            Assert.That(m_invites.Uses.Single().Invite, Is.EqualTo(RowOf(code).Id), "recorded when one is given");
            Assert.That(RowOf(code).Uses, Is.EqualTo(1));
        }

        [Test]
        public async Task WithOpenAndInviteAWrongCodeDoesNotStopTheAccountAndIsNotCounted()
        {
            Start(new[] { "invite", "open" });

            Assert.That((await SignUp("Alice", "Jones", InviteCodes.Generate())).Outcome, Is.EqualTo("created"));
            Assert.That(await m_counters.GetAsync("signup:code:203.0.113.7"), Is.EqualTo(0), "open does not make the code a gate");
        }

        // The use is given back

        [Test]
        public async Task ARefusalAfterTheCodeWasValidGivesTheUseBack()
        {
            Start();
            string code = Issue();
            m_users.Taken.Add(FakeAccountUsers.Key("Taken", "One"));

            Assert.That((await SignUp("Taken", "One", code)).Outcome, Is.EqualTo("name_unavailable"));
            Assert.That((await SignUp("Alice", "Jones", code, password: "short")).Outcome, Is.EqualTo("bad_password"));
            Assert.That((await SignUp("A B", "Jones", code)).Outcome, Is.EqualTo("bad_first_name"));
            Assert.That(RowOf(code).Uses, Is.EqualTo(0), "the code is still whole");
            Assert.That(m_invites.Uses, Is.Empty, "and nothing was recorded");

            Assert.That((await SignUp("Alice", "Jones", code)).Outcome, Is.EqualTo("created"));
        }

        [Test]
        public async Task AnAccountThatCouldNotBeStoredGivesTheUseBackToo()
        {
            Start();
            string code = Issue();
            m_users.FailToStore = true;

            Assert.That((await SignUp("Alice", "Jones", code)).Outcome, Is.EqualTo("error"));
            Assert.That(RowOf(code).Uses, Is.EqualTo(0));
        }

        [Test]
        public async Task ACodeIsNotTakenForAPostThatTheNameRulesOrThePasswordRuleRefuseAndTheTableIsNotReadAtAll()
        {
            // Review L8: a use was taken before the cheap checks and given back after them, so for that moment a legitimate holder of the same single-use code got bad_code and a wrong-code count.
            Start(settings: new SignUpSettings { WrongCodesPerAddressPerHour = 1 });
            string code = Issue();

            Assert.That((await SignUp("Alice", "Jones", code, password: "short")).Outcome, Is.EqualTo("bad_password"));
            Assert.That((await SignUp("A B", "Jones", code)).Outcome, Is.EqualTo("bad_first_name"));
            Assert.That((await SignUp("Alice", "J\u0000nes", code)).Outcome, Is.EqualTo("bad_last_name"));

            Assert.That(m_invites.Reads, Is.EqualTo(0), "the code table was not read: no use was taken or given back");
            Assert.That(await m_counters.GetAsync("signup:code:203.0.113.7"), Is.EqualTo(0), "and nothing counted as a wrong code");
            Assert.That(m_users.Calls, Is.Empty);
            Assert.That((await SignUp("Alice", "Jones", code)).Outcome, Is.EqualTo("created"));
        }

        [Test]
        public async Task ACodeIsNotGivenBackWhenTheAccountRowWasStoredBeforeTheFailure()
        {
            Start();
            string code = Issue();
            m_users.ThrowAfterStoring = true;

            Answer answer = await SignUp("Alice", "Jones", code);

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((500, "error")));
            Assert.That(m_users.Taken, Does.Contain(FakeAccountUsers.Key("Alice", "Jones")), "the account exists");
            Assert.That(RowOf(code).Uses, Is.EqualTo(1), "so the single-use code is spent, not usable for a second account");
        }

        [Test]
        public async Task ACodeIsGivenBackWhenTheCreationFailedBeforeAnyRowWasStored()
        {
            Start();
            string code = Issue();
            m_users.Throw = true;

            Assert.That((await SignUp("Alice", "Jones", code)).Outcome, Is.EqualTo("error"));

            Assert.That(m_users.Taken, Is.Empty);
            Assert.That(RowOf(code).Uses, Is.EqualTo(0));
        }

        [Test]
        public async Task TheAccountThrottlesComeBeforeTheCodeIsTaken()
        {
            Start(settings: new SignUpSettings { AccountsPerAddressPerDay = 1 });
            string first = Issue();
            string second = Issue();

            Assert.That((await SignUp("Alice", "Jones", first)).Outcome, Is.EqualTo("created"));
            Assert.That((await SignUp("Bob", "Jones", second)).Outcome, Is.EqualTo("busy"));
            Assert.That(RowOf(second).Uses, Is.EqualTo(0), "a busy answer took no use");
        }

        [Test]
        public async Task ACodeStoreThatFailsIsAnErrorNotAnAccountAndQuotesNothing()
        {
            using LogCapture log = new LogCapture();
            Start();
            string code = Issue();
            m_invites.Fails = new InvalidOperationException("the invite store typed-marker is away");

            Answer answer = await SignUp("Alice", "Jones", code);

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((500, "error")));
            Assert.That(m_users.Calls, Is.Empty);
            Assert.That(String.Join("\n", log.Lines), Does.Not.Contain("typed-marker").And.Not.Contain(code));
        }

        // What is never shown

        [Test]
        public async Task NoCodeIsEverLoggedOrAnswered()
        {
            using LogCapture log = new LogCapture();
            Start(settings: new SignUpSettings { WrongCodesPerAddressPerHour = 1 });
            string good = Issue();
            string wrong = InviteCodes.Generate();

            Answer a = await SignUp("Alice", "Jones", wrong);
            Answer b = await SignUp("Alice", "Jones", good);    // busy: past the wrong-code limit
            Answer c = await SignUp("Alice", "Jones", good, address: "203.0.113.99");
            m_users.Throw = true;
            Answer d = await SignUp("Carol", "Jones", Issue(), address: "203.0.113.98");

            string everything = String.Join("\n", log.Lines) + a.Body + b.Body + c.Body + d.Body;
            foreach (string code in new[] { wrong, good })
            {
                Assert.That(everything, Does.Not.Contain(code));
                Assert.That(everything, Does.Not.Contain(code.Replace("-", String.Empty)));
                Assert.That(everything, Does.Not.Contain(code.ToLowerInvariant()));
            }
            Assert.That(everything, Does.Not.Contain(InviteCodes.Hash(good.Replace("-", String.Empty))), "nor its hash");
        }

        [TestCase("{\"first\":\"Alice\",\"password\":\"a-good-password\",\"code\":5}")]
        [TestCase("{\"first\":\"Alice\",\"password\":\"a-good-password\",\"code\":[\"typed-marker\"]}")]
        public async Task ACodeThatIsNotAStringIsABadRequestThatEchoesNothing(string body)
        {
            Start();

            Answer answer = await PostRaw(body);

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((400, "bad_request")));
            Assert.That(answer.Body, Does.Not.Contain("typed-marker"));
        }

        [Test]
        public async Task TheWrongCodeAnswerIsPinnedByAGoldenFile()
        {
            Start();

            GoldenJson.Assert((await SignUp("Alice", "Jones", InviteCodes.Generate())).Body, "account-service-signup-create-bad-code");
        }
    }
}
