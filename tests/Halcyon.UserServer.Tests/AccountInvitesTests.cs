using Halcyon.Framework;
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
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Grid.UserServer.Modules;
using Halcyon.Security;
using Halcyon.ServiceHost.Tests.Contract;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.UserServer.Tests
{
    /// <summary>
    /// <c>account/invites</c> of the account service (ADR 0051 decisions 5.4, 5.5 and 11, brief 123 item C1 stage 3): what the account page (C4 stage 3) calls to let a resident make, list, revoke and clear the codes it made.
    /// Off unless <c>[SignUp] resident_invites</c> says how many unused codes a resident may hold; the account must be old enough; a resident's code is single-use (nothing a caller sends changes that) and takes a lifetime
    /// from one hour to none; a resident reaches only the codes it made; a code is in the answer to <c>make</c> once and in no list; asking the password again is the caller's, never this route's.
    /// </summary>
    [TestFixture]
    public class AccountInvitesTests
    {
        private const string Token = "account-service-token-0123456789-abcdefghij";
        private const long Now = 1800000000;

        private FakeAccountUsers m_users;
        private MemoryInviteStore m_invites;
        private AccountInviteService m_service;
        private UUID m_alice;
        private UUID m_bob;

        // The route is not registered in this release (review M2: it trusts a caller-supplied user_id; the signed-in browser stage wires it with the resident's session), so the service is called as that stage will
        // call it: with the body the route would hand it. AccountServiceRoutesTests and the fixture at the end of this file hold the route to being absent.
        private void Start(int residentInvites = 2, int minDays = 30, long aliceCreated = Now - 40 * 86400)
        {
            m_users = new FakeAccountUsers();
            m_alice = UUID.Random();
            m_bob = UUID.Random();
            m_users.Profiles[m_alice] = new UserProfileData { ID = m_alice, FirstName = "Alice", SurName = "Jones", Created = (int)aliceCreated };
            m_users.Profiles[m_bob] = new UserProfileData { ID = m_bob, FirstName = "Bob", SurName = "Jones", Created = (int)(Now - 100 * 86400) };
            m_invites = new MemoryInviteStore { Now = Now };

            SignUpSettings settings = new SignUpSettings { ResidentInvites = residentInvites, ResidentInviteMinAccountDays = minDays };
            m_service = new AccountInviteService(m_users, m_invites, settings, () => Now);
        }

        private sealed class Answer
        {
            public int Status;
            public string Body;
            public JsonElement Json => JsonDocument.Parse(Body).RootElement;
            public string Outcome => Json.GetProperty("outcome").GetString();
        }

        private Task<Answer> Call(object body)
        {
            JsonElement element = JsonDocument.Parse(body as string ?? JsonSerializer.Serialize(body)).RootElement.Clone();
            AccountServiceAnswer answer;
            try
            {
                answer = m_service.Handle(element);
            }
            catch (Exception)
            {
                // What the route table does with a call that throws.
                answer = new AccountServiceAnswer(500, "error", null);
            }
            return Task.FromResult(new Answer { Status = answer.Status, Body = Encoding.UTF8.GetString(answer.ToUtf8()) });
        }

        private Task<Answer> Make(UUID user, Dictionary<string, object> more = null)
        {
            Dictionary<string, object> body = new Dictionary<string, object> { ["action"] = "make", ["user_id"] = user.ToString() };
            if (more != null)
                foreach (KeyValuePair<string, object> pair in more)
                    body[pair.Key] = pair.Value;
            return Call(body);
        }

        private Task<Answer> List(UUID user) => Call(new { action = "list", user_id = user.ToString() });

        private Task<Answer> Revoke(UUID user, string id) => Call(new { action = "revoke", user_id = user.ToString(), id });

        private Task<Answer> Clear(UUID user, string id) => Call(new { action = "clear", user_id = user.ToString(), id });

        private InviteRow RowById(string id)
        {
            return m_invites.Find(Guid.Parse(id));
        }

        // Making

        [Test]
        public async Task AResidentMakesASingleUseCodeThatLastsAWeekAndTheCodeIsInTheAnswerOnce()
        {
            Start();

            Answer made = await Make(m_alice);

            Assert.That((made.Status, made.Outcome), Is.EqualTo((200, "ok")));
            string code = made.Json.GetProperty("code").GetString();
            Assert.That(code, Does.Match("^[0-9A-Z]{5}(-[0-9A-Z]{5}){3}$"));
            InviteRow row = RowById(made.Json.GetProperty("id").GetString());
            Assert.That((row.CreatedBy, row.MaxUses, row.Expires, row.Created), Is.EqualTo((m_alice.Guid, (int?)1, Now + 7 * 86400, Now)));
            Assert.That(made.Json.GetProperty("expires").GetInt64(), Is.EqualTo(Now + 7 * 86400));
            Assert.That(m_invites.Everything(), Does.Not.Contain(code.Replace("-", String.Empty)), "the store has the hash only");
        }

        [Test]
        public async Task NothingACallerSendsMakesAResidentsCodeMoreThanSingleUse()
        {
            Start(residentInvites: 5);

            Answer made = await Make(m_alice, new Dictionary<string, object> { ["max_uses"] = 50, ["maxUses"] = 50, ["unlimited"] = true, ["uses"] = 50, ["for_first"] = "Zed", ["forFirst"] = "Zed" });

            Assert.That(made.Outcome, Is.EqualTo("ok"));
            InviteRow row = RowById(made.Json.GetProperty("id").GetString());
            Assert.That((row.MaxUses, row.ForFirst), Is.EqualTo(((int?)1, String.Empty)), "single-use and for no name, whatever was asked");
        }

        [Test]
        public async Task ALifetimeIsChosenFromOneHourToNoEndAtAll()
        {
            Start(residentInvites: 5);

            Answer hour = await Make(m_alice, new Dictionary<string, object> { ["lifetime_hours"] = 1 });
            Answer long5 = await Make(m_alice, new Dictionary<string, object> { ["lifetime_hours"] = 24 * 365 * 5 });
            Answer never = await Make(m_alice, new Dictionary<string, object> { ["no_expiry"] = true });

            Assert.That(hour.Json.GetProperty("expires").GetInt64(), Is.EqualTo(Now + 3600));
            Assert.That(long5.Json.GetProperty("expires").GetInt64(), Is.EqualTo(Now + 24L * 365 * 5 * 3600));
            Assert.That(never.Json.GetProperty("expires").GetInt64(), Is.EqualTo(0));
        }

        [TestCase(0)]
        [TestCase(-3)]
        public async Task ALifetimeUnderAnHourIsRefusedAndNothingIsStored(int hours)
        {
            Start();

            Answer made = await Make(m_alice, new Dictionary<string, object> { ["lifetime_hours"] = hours });

            Assert.That((made.Status, made.Outcome), Is.EqualTo((200, "bad_lifetime")));
            Assert.That(m_invites.Count, Is.EqualTo(0));
        }

        [Test]
        public async Task ALabelIsKeptAndABadOneIsRefused()
        {
            Start(residentInvites: 5);

            Answer ok = await Make(m_alice, new Dictionary<string, object> { ["label"] = "for my sister" });
            Answer bad = await Make(m_alice, new Dictionary<string, object> { ["label"] = new string('x', 65) });

            Assert.That(RowById(ok.Json.GetProperty("id").GetString()).Label, Is.EqualTo("for my sister"));
            Assert.That(bad.Outcome, Is.EqualTo("bad_label"));
        }

        [Test]
        public async Task WithTheSettingAtZeroNoResidentMakesACode()
        {
            Start(residentInvites: 0);

            Answer made = await Make(m_alice);

            Assert.That((made.Status, made.Outcome), Is.EqualTo((200, "disabled")));
            Assert.That(m_invites.Count, Is.EqualTo(0));
            Assert.That((await List(m_alice)).Json.GetProperty("allowed").GetBoolean(), Is.False);
        }

        [Test]
        public async Task AnAccountTooNewMakesNoCodeAndOneOldEnoughDoes()
        {
            Start(minDays: 30, aliceCreated: Now - 10 * 86400);

            Assert.That((await Make(m_alice)).Outcome, Is.EqualTo("too_new"));
            Assert.That((await Make(m_bob)).Outcome, Is.EqualTo("ok"), "100 days old");
            m_users.Profiles[m_alice].Created = (int)(Now - 31 * 86400);
            Assert.That((await Make(m_alice)).Outcome, Is.EqualTo("ok"));
        }

        [Test]
        public async Task AResidentMayHoldOnlyAsManyUnusedCodesAsTheSettingSaysAndARevokedOrUsedOneFreesASlot()
        {
            Start(residentInvites: 2);

            Answer first = await Make(m_alice);
            Answer second = await Make(m_alice);
            Assert.That((first.Outcome, second.Outcome), Is.EqualTo(("ok", "ok")));
            Assert.That((await Make(m_alice)).Outcome, Is.EqualTo("limit"));
            Assert.That((await Make(m_bob)).Outcome, Is.EqualTo("ok"), "the limit is each resident's own");

            Assert.That((await Revoke(m_alice, first.Json.GetProperty("id").GetString())).Outcome, Is.EqualTo("ok"));
            Assert.That((await Make(m_alice)).Outcome, Is.EqualTo("ok"), "a revoked code frees its slot");
            Assert.That((await Make(m_alice)).Outcome, Is.EqualTo("limit"));

            InviteCodes.TryNormalise(second.Json.GetProperty("code").GetString(), out string normalised);
            m_invites.TryUse(InviteCodes.Hash(normalised), "", "");
            Assert.That((await Make(m_alice)).Outcome, Is.EqualTo("ok"), "a used code frees its slot: the limit is on codes not yet used");
        }

        [TestCase("{\"action\":\"make\"}")]
        [TestCase("{\"action\":\"make\",\"user_id\":\"not-a-guid\"}")]
        [TestCase("{\"action\":\"make\",\"user_id\":5}")]
        [TestCase("{\"action\":\"dance\",\"user_id\":\"6f1c2b0a-3d4e-4f5a-8b6c-7d8e9f0a1b2c\"}")]
        [TestCase("{\"user_id\":\"6f1c2b0a-3d4e-4f5a-8b6c-7d8e9f0a1b2c\"}")]
        [TestCase("{\"action\":\"make\",\"user_id\":\"6f1c2b0a-3d4e-4f5a-8b6c-7d8e9f0a1b2c\",\"lifetime_hours\":\"soon\"}")]
        [TestCase("{\"action\":\"revoke\",\"user_id\":\"6f1c2b0a-3d4e-4f5a-8b6c-7d8e9f0a1b2c\",\"id\":\"typed-marker\"}")]
        public async Task ABodyThatIsNotACallOfThisRouteIsABadRequestThatEchoesNothing(string body)
        {
            Start();

            Answer answer = await Call(body);

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((400, "bad_request")));
            Assert.That(answer.Body, Does.Not.Contain("typed-marker").And.Not.Contain("dance"));
            Assert.That(m_invites.Count, Is.EqualTo(0));
        }

        [Test]
        public async Task AnAccountThatIsNotThereMakesNoCode()
        {
            Start();

            Answer answer = await Make(UUID.Random());

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((200, "unknown_user")));
            Assert.That(m_invites.Count, Is.EqualTo(0));
        }

        // Listing: labels and counts

        [Test]
        public async Task TheListHoldsOnlyTheResidentsOwnCodesAsLabelsAndCountsAndNeverACodeOrAHash()
        {
            Start(residentInvites: 5);
            Answer mine = await Make(m_alice, new Dictionary<string, object> { ["label"] = "friend" });
            await Make(m_bob, new Dictionary<string, object> { ["label"] = "bobs" });
            string code = mine.Json.GetProperty("code").GetString();

            Answer list = await List(m_alice);

            JsonElement root = list.Json;
            Assert.That((list.Status, list.Outcome), Is.EqualTo((200, "ok")));
            Assert.That(root.GetProperty("allowed").GetBoolean(), Is.True);
            Assert.That((root.GetProperty("limit").GetInt32(), root.GetProperty("held").GetInt32()), Is.EqualTo((5, 1)));
            JsonElement only = root.GetProperty("invites").EnumerateArray().Single();
            Assert.That((only.GetProperty("label").GetString(), only.GetProperty("state").GetString(), only.GetProperty("uses").GetInt32(), only.GetProperty("max_uses").GetInt32()), Is.EqualTo(("friend", "live", 0, 1)));
            Assert.That(list.Body, Does.Not.Contain(code).And.Not.Contain(code.Replace("-", String.Empty)).And.Not.Contain(InviteCodes.Hash(code.Replace("-", String.Empty))));
            Assert.That(list.Body, Does.Not.Contain("code").And.Not.Contain("hash").And.Not.Contain("bobs"));
        }

        [Test]
        public async Task TheListAnswerIsPinnedByAGoldenFile()
        {
            Start();
            await Make(m_alice, new Dictionary<string, object> { ["label"] = "friend" });

            GoldenJson.Assert((await List(m_alice)).Body, "account-service-account-invites-list");
        }

        // Revoking and clearing: the maker's own

        [Test]
        public async Task AResidentRevokesItsOwnCodeAndNoOnesElseAndAnEndedCodeIsEnded()
        {
            Start();
            string mine = (await Make(m_alice)).Json.GetProperty("id").GetString();
            string bobs = (await Make(m_bob)).Json.GetProperty("id").GetString();

            Assert.That((await Revoke(m_alice, bobs)).Outcome, Is.EqualTo("not_found"), "another resident's code is not found, not forbidden: a stranger learns nothing");
            Assert.That(RowById(bobs).State, Is.EqualTo(InviteState.Live));
            Assert.That((await Revoke(m_alice, Guid.NewGuid().ToString())).Outcome, Is.EqualTo("not_found"));
            Assert.That((await Revoke(m_alice, mine)).Outcome, Is.EqualTo("ok"));
            Assert.That(RowById(mine).State, Is.EqualTo(InviteState.Revoked));
            Assert.That((await Revoke(m_alice, mine)).Outcome, Is.EqualTo("ended"));
        }

        [Test]
        public async Task AResidentClearsItsOwnEndedCodeByIdAndNotALiveOneOrAnotherOnesAndTheRecordGoesWithIt()
        {
            Start(residentInvites: 5);
            string ended = (await Make(m_alice)).Json.GetProperty("id").GetString();
            string live = (await Make(m_alice)).Json.GetProperty("id").GetString();
            string bobs = (await Make(m_bob)).Json.GetProperty("id").GetString();
            await Revoke(m_alice, ended);
            await Revoke(m_bob, bobs);
            m_invites.RecordUse(Guid.Parse(ended), Guid.NewGuid());

            Assert.That((await Clear(m_alice, live)).Outcome, Is.EqualTo("still_usable"));
            Assert.That((await Clear(m_alice, bobs)).Outcome, Is.EqualTo("not_found"));
            Assert.That((await Clear(m_alice, ended)).Outcome, Is.EqualTo("ok"));

            Assert.That(m_invites.Find(Guid.Parse(ended)), Is.Null);
            Assert.That(m_invites.Uses, Is.Empty);
            Assert.That(m_invites.Find(Guid.Parse(live)), Is.Not.Null);
            Assert.That(m_invites.Find(Guid.Parse(bobs)), Is.Not.Null);
            Assert.That((await Clear(m_alice, ended)).Outcome, Is.EqualTo("not_found"));
        }

        [Test]
        public async Task ARouteThatMakesACodeNeverLogsIt()
        {
            using LogCapture log = new LogCapture();
            Start();
            string code = (await Make(m_alice)).Json.GetProperty("code").GetString();
            await List(m_alice);
            m_invites.Fails = new InvalidOperationException("the invite store typed-marker is away");
            Answer failed = await Make(m_bob);

            Assert.That((failed.Status, failed.Outcome), Is.EqualTo((500, "error")));
            string all = String.Join("\n", log.Lines) + failed.Body;
            Assert.That(all, Does.Not.Contain(code).And.Not.Contain(code.Replace("-", String.Empty)).And.Not.Contain("typed-marker"));
        }

        // Making is one conditional statement (review L7)

        [Test]
        public async Task ACallThatFallsBetweenTheCountAndTheIssueCannotPassTheLimit()
        {
            Start(residentInvites: 1);
            bool inner = false;
            // The moment between "how many are held" and "make one": another call made in it (what two requests at once do) would be missed by a count taken before it.
            m_invites.AfterHeldBy = () =>
            {
                if (inner)
                    return;
                inner = true;
                m_service.Handle(JsonDocument.Parse(JsonSerializer.Serialize(new { action = "make", user_id = m_alice.ToString() })).RootElement.Clone());
            };

            Answer outer = await Make(m_alice);

            Assert.That(m_invites.List(new InviteFilter(InviteStateFilter.All, m_alice.Guid), 10, null).Items.Count, Is.EqualTo(1), "never more than the limit, whatever fell between the count and the issue");
            Assert.That(outer.Outcome, Is.AnyOf("ok", "limit"));
        }

        [Test]
        public async Task ManyCallsAtOnceMakeExactlyTheLimit()
        {
            Start(residentInvites: 3);

            Answer[] answers = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => Make(m_alice))));

            Assert.That(answers.Count(a => a.Outcome == "ok"), Is.EqualTo(3));
            Assert.That(answers.Count(a => a.Outcome == "limit"), Is.EqualTo(17));
            Assert.That(m_invites.HeldBy(m_alice.Guid), Is.EqualTo(3));
        }
    }

    /// <summary>
    /// <c>account/invites</c> is not registered in this release (review M2, brief 123 item C1): it takes the resident from a caller-supplied <c>user_id</c>, so a holder of the channel's token would act as any resident, which
    /// the design says never happens (every change needs the resident's password). The signed-in browser stage (C4 stage 3) wires it with the resident's session and asks for the password again for a change. Until then the
    /// path is the server's own <c>404</c> even with the token and <c>resident_invites</c> above 0.
    /// </summary>
    [TestFixture]
    public class AccountInvitesRouteIsNotRegisteredTests
    {
        private const string Token = "account-service-token-0123456789-abcdefghij";
        private const string Path = "/account-service/v1/account/invites";

        private BaseHttpServer m_server;
        private int m_port;

        [TearDown]
        public void StopServer()
        {
            m_server?.Stop();
        }

        [Test]
        public async Task WithTheTokenAndResidentInvitesAboveZeroTheRouteAnswersAsAnUnknownOne()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            m_port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            FakeAccountUsers users = new FakeAccountUsers();
            UUID alice = UUID.Random();
            users.Profiles[alice] = new UserProfileData { ID = alice, FirstName = "Alice", SurName = "Jones", Created = 1 };
            SignUpSettings settings = new SignUpSettings { ResidentInvites = 5, ResidentInviteMinAccountDays = 0 };
            MemoryInviteStore invites = new MemoryInviteStore();
            SignUpModesSetting modes = new SignUpModesSetting(new FakeGridSettings(), new[] { "invite" }, TimeSpan.Zero);
            SignUpService signUp = new SignUpService(users, modes, settings, new MemoryThrottleCounters(), new LoginGate(8), invites);
            AccountServiceRoutes routes = new AccountServiceRoutes(new AccountServiceSettings { Token = Token }, modes, signUp);
            m_server = new BaseHttpServer((uint)m_port, IPAddress.Loopback);
            routes.Register(m_server);
            m_server.Start();

            using HttpClient http = new HttpClient();
            async Task<(int Status, string Body)> Post(string path)
            {
                HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:" + m_port + path)
                {
                    Content = new StringContent("{\"action\":\"make\",\"user_id\":\"" + alice + "\"}", Encoding.UTF8, "application/json"),
                };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
                using HttpResponseMessage answer = await http.SendAsync(request);
                return ((int)answer.StatusCode, await answer.Content.ReadAsStringAsync());
            }

            (int status, string body) = await Post(Path);
            (int otherStatus, string otherBody) = await Post("/account-service/v1/account/nothing");

            Assert.That(status, Is.EqualTo(404));
            Assert.That(body, Is.EqualTo(otherBody), "the same answer as any path that is not there");
            Assert.That(otherStatus, Is.EqualTo(404));
            Assert.That(invites.Count, Is.EqualTo(0), "and nothing was made");
        }

        [Test]
        public void TheRoutesTakeNoInvitesServiceSoNothingCanRegisterOneByMistake()
        {
            foreach (System.Reflection.ConstructorInfo constructor in typeof(AccountServiceRoutes).GetConstructors())
            {
                Assert.That(constructor.GetParameters().Select(p => p.ParameterType), Has.None.EqualTo(typeof(AccountInviteService)),
                    "the signed-in browser stage (C4 stage 3) adds the parameter back with the session check; until then there is none");
            }
        }
    }
}
