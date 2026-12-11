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
    /// from one hour to none; a resident reaches only the codes it made; a code is in the answer to <c>make</c> once and in no list. The resident is the account the call's <b>session value</b> belongs to (never a
    /// <c>user_id</c> the body names: review M2), and a change asks the password again.
    /// </summary>
    [TestFixture]
    public class AccountInvitesTests
    {
        private const string Token = "account-service-token-0123456789-abcdefghij";
        private const long Now = 1800000000;

        private ResidentRig m_rig;
        private ResidentUsers m_users;
        private MemoryInviteStore m_invites;
        private AccountInviteService m_service;
        private UUID m_alice;
        private UUID m_bob;

        // The service is called with the body the route hands it: a session value (which the caller turns into the account), the password asked again, and the caller's address.
        private void Start(int residentInvites = 2, int minDays = 30, long aliceCreated = Now - 40 * 86400)
        {
            m_rig = new ResidentRig();
            m_users = m_rig.Users;
            m_alice = m_rig.Add("Alice", "Jones", aliceCreated);
            m_bob = m_rig.Add("Bob", "Jones", Now - 100 * 86400);
            m_invites = new MemoryInviteStore { Now = Now };

            SignUpSettings settings = new SignUpSettings { ResidentInvites = residentInvites, ResidentInviteMinAccountDays = minDays };
            m_service = new AccountInviteService(m_rig.Caller, m_invites, settings, () => Now);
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
            string text = body is string raw ? raw.Replace("{ALICE}", m_rig.SessionOf(m_alice)) : JsonSerializer.Serialize(body);
            JsonElement element = JsonDocument.Parse(text).RootElement.Clone();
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

        /// <summary>What the pages send: the action, the session of the resident, the password asked again and the address; and what the test adds.</summary>
        private Dictionary<string, object> Fields(UUID user, string action, Dictionary<string, object> more = null, string password = ResidentRig.RightPassword)
        {
            Dictionary<string, object> body = new Dictionary<string, object> { ["action"] = action, ["session"] = m_rig.SessionOf(user), ["address"] = "203.0.113.9" };
            if (password != null)
                body["password"] = password;
            if (more != null)
                foreach (KeyValuePair<string, object> pair in more)
                    body[pair.Key] = pair.Value;
            return body;
        }

        private Task<Answer> Make(UUID user, Dictionary<string, object> more = null, string password = ResidentRig.RightPassword) => Call(Fields(user, "make", more, password));

        private Task<Answer> List(UUID user) => Call(Fields(user, "list", null, null));

        private Task<Answer> Revoke(UUID user, string id, string password = ResidentRig.RightPassword) => Call(Fields(user, "revoke", new Dictionary<string, object> { ["id"] = id }, password));

        private Task<Answer> Clear(UUID user, string id, string password = ResidentRig.RightPassword) => Call(Fields(user, "clear", new Dictionary<string, object> { ["id"] = id }, password));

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
        [TestCase("{\"action\":\"make\",\"session\":5}")]
        [TestCase("{\"action\":5,\"session\":\"{ALICE}\",\"password\":\"the right password\"}")]
        [TestCase("{\"action\":\"dance\",\"session\":\"{ALICE}\",\"password\":\"the right password\"}")]
        [TestCase("{\"session\":\"{ALICE}\",\"password\":\"the right password\"}")]
        [TestCase("{\"action\":\"make\",\"session\":\"{ALICE}\",\"password\":\"the right password\",\"lifetime_hours\":\"soon\"}")]
        [TestCase("{\"action\":\"revoke\",\"session\":\"{ALICE}\",\"password\":\"the right password\",\"id\":\"typed-marker\"}")]
        [TestCase("{\"action\":\"make\",\"user_id\":\"6f1c2b0a-3d4e-4f5a-8b6c-7d8e9f0a1b2c\"}")]
        public async Task ABodyThatIsNotACallOfThisRouteIsABadRequestThatEchoesNothing(string body)
        {
            Start();

            Answer answer = await Call(body);

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((400, "bad_request")));
            Assert.That(answer.Body, Does.Not.Contain("typed-marker").And.Not.Contain("dance"));
            Assert.That(m_invites.Count, Is.EqualTo(0));
        }

        [Test]
        public async Task ASessionThatIsNotThereMakesNoCodeWhateverAccountTheBodyNames()
        {
            Start();

            Answer answer = await Call(new { action = "make", session = WebSessionRules.NewValue(), password = ResidentRig.RightPassword, user_id = m_alice.ToString() });

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((200, "no_session")));
            Assert.That(m_invites.Count, Is.EqualTo(0));
            Assert.That(m_rig.PasswordChecks, Is.Empty, "no session, no password check: a stranger spends none of the throttle");
        }

        // Review M2: the account is the session's, never the body's

        [Test]
        public async Task ACallThatNamesAnotherAccountActsOnTheSessionsAccount()
        {
            Start(residentInvites: 5);
            await Make(m_bob, new Dictionary<string, object> { ["label"] = "bobs" });
            Dictionary<string, object> decoy = new Dictionary<string, object> { ["user_id"] = m_bob.ToString(), ["userId"] = m_bob.ToString(), ["account"] = m_bob.ToString(), ["created_by"] = m_bob.ToString(), ["label"] = "made in alice's name" };

            Answer made = await Make(m_alice, decoy);

            Assert.That(made.Outcome, Is.EqualTo("ok"));
            Assert.That(RowById(made.Json.GetProperty("id").GetString()).CreatedBy, Is.EqualTo(m_alice.Guid), "Alice's session, so Alice's code");
            Assert.That(m_invites.HeldBy(m_alice.Guid), Is.EqualTo(1));
            Assert.That(m_invites.HeldBy(m_bob.Guid), Is.EqualTo(1), "and Bob's own is as it was");
        }

        [Test]
        public async Task AListThatNamesAnotherAccountIsTheSessionsOwnList()
        {
            Start(residentInvites: 5);
            await Make(m_alice, new Dictionary<string, object> { ["label"] = "alices" });
            await Make(m_bob, new Dictionary<string, object> { ["label"] = "bobs" });

            Answer list = await Call(Fields(m_alice, "list", new Dictionary<string, object> { ["user_id"] = m_bob.ToString() }, null));

            Assert.That(list.Json.GetProperty("invites").EnumerateArray().Select(i => i.GetProperty("label").GetString()), Is.EqualTo(new[] { "alices" }));
        }

        [Test]
        public async Task ARevokeOrAClearThatNamesAnotherAccountCannotReachItsCodes()
        {
            Start(residentInvites: 5);
            string bobs = (await Make(m_bob)).Json.GetProperty("id").GetString();
            Dictionary<string, object> decoy = new Dictionary<string, object> { ["user_id"] = m_bob.ToString(), ["id"] = bobs };

            Answer revoke = await Call(Fields(m_alice, "revoke", decoy));
            Answer clear = await Call(Fields(m_alice, "clear", decoy));

            Assert.That((revoke.Outcome, clear.Outcome), Is.EqualTo(("not_found", "not_found")));
            Assert.That(RowById(bobs).State, Is.EqualTo(InviteState.Live));
        }

        // The password asked again

        [Test]
        public async Task EveryChangeAsksThePasswordAndAWrongOrMissingOneChangesNothing()
        {
            Start(residentInvites: 5);
            string mine = (await Make(m_alice)).Json.GetProperty("id").GetString();
            string ended = (await Make(m_alice)).Json.GetProperty("id").GetString();
            await Revoke(m_alice, ended);
            int rows = m_invites.Count;

            foreach (string password in new[] { "wrong", "", null })
            {
                Answer make = await Make(m_alice, null, password);
                Answer revoke = await Revoke(m_alice, mine, password);
                Answer clear = await Clear(m_alice, ended, password);

                Assert.That(new[] { make.Outcome, revoke.Outcome, clear.Outcome }, Is.EqualTo(password == null ? new[] { "bad_request", "bad_request", "bad_request" } : new[] { "bad_password", "bad_password", "bad_password" }), "password: " + (password ?? "(none)"));
            }

            Assert.That(m_invites.Count, Is.EqualTo(rows), "nothing was made or cleared");
            Assert.That(RowById(mine).State, Is.EqualTo(InviteState.Live), "nothing was revoked");
        }

        [Test]
        public async Task ListingNeedsNoPasswordAndAsksNone()
        {
            Start();

            Answer list = await List(m_alice);

            Assert.That(list.Outcome, Is.EqualTo("ok"));
            Assert.That(m_rig.PasswordChecks, Is.Empty);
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
                m_service.Handle(m_rig.Body(m_alice, "make"));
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
    /// <c>account/invites</c> is registered with the browser session (review M2 of item C1, brief 123 item C4 stage 3): the route takes the resident from the session value in the call, asks the password again for a
    /// change, and never reads who the resident is from anything else. Without the browser session's services the path is the server's own <c>404</c>, as any path that is not there; without the channel's token it is
    /// that <c>404</c> too.
    /// </summary>
    [TestFixture]
    public class AccountInvitesRouteTests
    {
        private const string Token = "account-service-token-0123456789-abcdefghij";
        private const string Path = "/account-service/v1/account/invites";
        private const long Now = 1800000000;

        private BaseHttpServer m_server;
        private int m_port;
        private ResidentRig m_rig;
        private UUID m_alice;
        private UUID m_bob;
        private MemoryInviteStore m_invites;

        [TearDown]
        public void StopServer()
        {
            m_server?.Stop();
        }

        private void Start(bool registered = true)
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            m_port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            m_rig = new ResidentRig();
            m_alice = m_rig.Add("Alice", "Jones", 1);
            m_bob = m_rig.Add("Bob", "Jones", 1);
            m_invites = new MemoryInviteStore { Now = Now };
            SignUpSettings settings = new SignUpSettings { ResidentInvites = 5, ResidentInviteMinAccountDays = 0 };
            SignUpModesSetting modes = new SignUpModesSetting(new FakeGridSettings(), new[] { "invite" }, TimeSpan.Zero);
            AccountInviteService service = registered ? new AccountInviteService(m_rig.Caller, m_invites, settings, () => Now) : null;
            AccountServiceRoutes routes = new AccountServiceRoutes(new AccountServiceSettings { Token = Token }, modes, webSessions: m_rig.Sessions, invites: service);
            m_server = new BaseHttpServer((uint)m_port, IPAddress.Loopback);
            routes.Register(m_server);
            m_server.Start();
        }

        private async Task<(int Status, string Body)> Post(string path, string body, string bearer = Token)
        {
            using HttpClient http = new HttpClient();
            HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:" + m_port + path) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            if (bearer != null)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            using HttpResponseMessage answer = await http.SendAsync(request);
            return ((int)answer.StatusCode, await answer.Content.ReadAsStringAsync());
        }

        private string Make(UUID account, string named, string password = ResidentRig.RightPassword)
        {
            return JsonSerializer.Serialize(new { action = "make", session = m_rig.SessionOf(account), password, address = "203.0.113.9", user_id = named });
        }

        [Test]
        public async Task WithTheTokenAndASessionTheRouteMakesTheSessionsOwnersCode()
        {
            Start();

            (int status, string body) = await Post(Path, Make(m_alice, m_bob.ToString()));

            Assert.That(status, Is.EqualTo(200));
            Assert.That(JsonDocument.Parse(body).RootElement.GetProperty("outcome").GetString(), Is.EqualTo("ok"));
            Assert.That((m_invites.HeldBy(m_alice.Guid), m_invites.HeldBy(m_bob.Guid)), Is.EqualTo((1, 0)), "the body named Bob; the session is Alice's");
        }

        [Test]
        public async Task AHolderOfTheChannelsTokenWithNoSessionActsAsNoResident()
        {
            Start();

            (int noSession, string body) = await Post(Path, JsonSerializer.Serialize(new { action = "make", user_id = m_alice.ToString(), password = ResidentRig.RightPassword, address = "203.0.113.9", session = WebSessionRules.NewValue() }));
            (int noField, string field) = await Post(Path, JsonSerializer.Serialize(new { action = "make", user_id = m_alice.ToString(), password = ResidentRig.RightPassword }));

            Assert.That(noSession, Is.EqualTo(200));
            Assert.That(JsonDocument.Parse(body).RootElement.GetProperty("outcome").GetString(), Is.EqualTo("no_session"));
            Assert.That(noField, Is.EqualTo(400), "a user_id is not a session");
            Assert.That(field, Does.Not.Contain(m_alice.ToString()));
            Assert.That(m_invites.Count, Is.EqualTo(0));
            Assert.That(m_rig.PasswordChecks, Is.Empty);
        }

        [Test]
        public async Task WithoutTheTokenTheRouteIsAsAnyPathThatIsNotThere()
        {
            Start();

            (int status, string body) = await Post(Path, Make(m_alice, m_alice.ToString()), bearer: null);
            (int wrong, _) = await Post(Path, Make(m_alice, m_alice.ToString()), bearer: "not-the-token");
            (_, string other) = await Post("/account-service/v1/account/nothing", "{}", bearer: null);

            Assert.That((status, wrong), Is.EqualTo((404, 404)));
            Assert.That(body, Is.EqualTo(other));
            Assert.That(m_invites.Count, Is.EqualTo(0));
        }

        [Test]
        public async Task WithNoServiceGivenTheRoutesTheirPathIsNotThereEvenWithTheToken()
        {
            Start(registered: false);

            (int status, string body) = await Post(Path, Make(m_alice, m_alice.ToString()));
            (_, string other) = await Post("/account-service/v1/account/nothing", "{}");

            Assert.That(status, Is.EqualTo(404));
            Assert.That(body, Is.EqualTo(other));
        }
    }
}
