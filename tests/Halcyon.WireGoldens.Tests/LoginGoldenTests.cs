using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Services;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Security;
using LibreMetaverse;
using NUnit.Framework;
using XmlRpcCore;

namespace Halcyon.WireGoldens.Tests
{
    /// <summary>
    /// The viewer login (Golden/login/): the request a viewer sends, read as the login service reads it, and every answer the login service gives, as the bytes a viewer's parser sees
    /// (<c>XmlRpcWire.SerializeToUtf8</c>, which the HTTP servers send). The answer is built in Hashtables, whose member order differs from process to process, so the recorded
    /// bytes have the members in name order (<see cref="Golden.SortMembers"/>); every other byte is exactly as sent. A viewer reads the members by name.
    /// The terms-of-service answer (<c>reason</c> <c>tos</c>, brief 123 item C2) is recorded here too, as the answer alone and as the login service gives it; the three refusals of the second factor (<c>mfa_challenge</c>, <c>mfa_locked</c>, <c>mfa_unavailable</c>, brief 123 item C5 stage 2) and the success that carries <c>mfa_hash</c> are recorded too, and a viewer's <c>token</c> and <c>mfa_hash</c> are read from the wire as the login service reads them.
    /// </summary>
    [TestFixture]
    public class LoginGoldenTests
    {
        private string m_directory;
        private string m_savedDirectory;

        [SetUp]
        public void SetUp()
        {
            Golden.UseTheProcessCulture();
            // The login reads bans.txt and badviewers.txt from the working directory: a directory of the test's own.
            m_savedDirectory = Directory.GetCurrentDirectory();
            m_directory = Path.Combine(Path.GetTempPath(), "halcyon-login-golden-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_directory);
            Directory.SetCurrentDirectory(m_directory);
        }

        [TearDown]
        public void TearDown()
        {
            Directory.SetCurrentDirectory(m_savedDirectory);
            try { Directory.Delete(m_directory, true); } catch (IOException) { }
        }

        private static string Input(string name)
        {
            return File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Golden", "login", name), new UTF8Encoding(false));
        }

        [TestCase("viewer-request.xml")]
        [TestCase("viewer-request-minimal-untyped.xml")]
        [TestCase("viewer-request-web-login-key.xml")]
        public void AViewersRequestIsReadAsRecorded(string file)
        {
            Golden.CheckText("login/" + file.Replace(".xml", ".parsed.txt"), ParseGoldenTests.Request(Input(file)));
        }

        private static string Sent(XmlRpcResponse response)
        {
            string xml = Encoding.UTF8.GetString(XmlRpcWire.SerializeToUtf8(response));
            // The one member that is the time of the answer.
            xml = Regex.Replace(xml, "(<name>seconds_since_epoch</name>\\s*<value>\\s*<i4>)\\d+(</i4>)", "${1}1700000000${2}");
            return Golden.SortMembers(xml);
        }

        private static LoginResponse SuccessfulLogin()
        {
            LoginResponse login = new LoginResponse();
            login.DST = "N";
            login.Firstname = "Test";
            login.Lastname = "User";
            login.AgentID = new UUID("11111111-2222-3333-4444-555555555555");
            login.SessionID = new UUID("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
            login.SecureSessionID = new UUID("99999999-8888-7777-6666-555555555555");
            login.CircuitCode = 987654321;
            login.SimAddress = "203.0.113.10";
            login.SimPort = 9000;
            login.SimHttpPort = 9000;
            login.RegionX = 1000;
            login.RegionY = 1001;
            login.SeedCapability = "http://203.0.113.10:9000/CAPS/seed00000000/";
            login.StartLocation = "last";
            login.Home = "{'region_handle':[r256000,r256256], 'position':[r128,r128,r30], 'look_at':[r1,r0,r0]}";
            login.LookAt = "[r0.99949799999999999756,r0.03166859999999999814,r0]";
            login.Message = "Welcome to the test grid, caf\u00e9 \u2603";
            login.MapServerURI = "http://203.0.113.10:8002/";
            login.ProfileServerURI = "http://203.0.113.10:8002/profile/";
            login.CurrencySymbol = "G$";
            login.CofVersion = "1";

            Hashtable root = new Hashtable { { "folder_id", "c0ffee00-0000-0000-0000-000000000001" } };
            login.InventoryRoot = new ArrayList { root };
            login.InventorySkeleton = new ArrayList
            {
                new Hashtable { { "name", "My Inventory" }, { "parent_id", "00000000-0000-0000-0000-000000000000" }, { "version", 3 }, { "type_default", 8 }, { "folder_id", "c0ffee00-0000-0000-0000-000000000001" } },
                new Hashtable { { "name", "Clothing & <Bodies>" }, { "parent_id", "c0ffee00-0000-0000-0000-000000000001" }, { "version", 1 }, { "type_default", 5 }, { "folder_id", "c0ffee00-0000-0000-0000-000000000002" } },
            };
            login.InventoryLibRoot = new ArrayList { new Hashtable { { "folder_id", "00000112-000f-0000-0000-000100bba000" } } };
            login.InventoryLibraryOwner = new ArrayList { new Hashtable { { "agent_id", "11111111-2222-3333-4444-666666666666" } } };
            login.InventoryLibrary = new ArrayList { new Hashtable { { "name", "Library" }, { "parent_id", "00000000-0000-0000-0000-000000000000" }, { "version", 1 }, { "type_default", 8 }, { "folder_id", "00000112-000f-0000-0000-000100bba000" } } };
            login.ActiveGestures = new ArrayList { new Hashtable { { "asset_id", "22222222-0000-0000-0000-000000000001" }, { "item_id", "22222222-0000-0000-0000-000000000002" } } };
            LoginResponse.BuddyList buddies = new LoginResponse.BuddyList();
            buddies.AddNewBuddy(new LoginResponse.BuddyList.BuddyInfo(new UUID("33333333-0000-0000-0000-000000000001")) { BuddyRightsHave = 1, BuddyRightsGiven = 3 });
            login.BuddList = buddies;
            return login;
        }

        [Test]
        public void TheSuccessfulAnswerIsWrittenAsRecorded()
        {
            Golden.CheckText("login/answer-success.xml", Sent(SuccessfulLogin().ToXmlRpcResponse()));
        }

        [Test]
        public void TheSuccessfulAnswerWithNoBuddiesNoCurrencyAndNoProfileUrlIsWrittenAsRecorded()
        {
            LoginResponse login = SuccessfulLogin();
            login.BuddList = null;
            login.CurrencySymbol = "";
            login.ProfileServerURI = "";
            login.InventorySkeleton = null;
            Golden.CheckText("login/answer-success-sparse.xml", Sent(login.ToXmlRpcResponse()));
        }

        [Test]
        public void TheSuccessfulAnswerOfAGridWithTheWebSessionOnCarriesTheSignInUrlAndToken()
        {
            // ADR 0051 decision 10 (brief 123 item C4 stage 1): two members more, only with the switch on; answer-success.xml above is the answer with it off and has neither.
            LoginResponse login = SuccessfulLogin();
            login.OpenIdUrl = "https://grid.example.org/session";
            login.OpenIdToken = "token=AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
            Golden.CheckText("login/answer-success-web-session.xml", Sent(login.ToXmlRpcResponse()));
        }

        [Test]
        public void TheSuccessfulAnswerAfterACodeCarriesTheMfaHashAsOneMoreMember()
        {
            // ADR 0051 decision 12.6 (brief 123 item C5 stage 2): one member more, only after a login that passed with a code; answer-success.xml above has none.
            LoginResponse login = SuccessfulLogin();
            login.MfaHash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
            Golden.CheckText("login/answer-success-mfa-hash.xml", Sent(login.ToXmlRpcResponse()));
        }

        [Test]
        public void EveryFailureAnswerIsWrittenAsRecorded()
        {
            Golden.CheckText("login/answer-failed-credentials.xml", Sent(new LoginResponse().CreateLoginFailedResponse()));
            Golden.CheckText("login/answer-password-reset-required.xml", Sent(new LoginResponse().CreatePasswordResetRequiredResponse()));
            Golden.CheckText("login/answer-too-many-attempts-1-minute.xml", Sent(new LoginResponse().CreateTooManyAttemptsResponse(TimeSpan.FromSeconds(20))));
            Golden.CheckText("login/answer-too-many-attempts-5-minutes.xml", Sent(new LoginResponse().CreateTooManyAttemptsResponse(TimeSpan.FromMinutes(4.2))));
            Golden.CheckText("login/answer-server-busy.xml", Sent(new LoginResponse().CreateServerBusyResponse()));
            Golden.CheckText("login/answer-viewer-not-allowed.xml", Sent(new LoginResponse().CreateViewerNotAllowedResponse()));
            Golden.CheckText("login/answer-ip-banned.xml", Sent(new LoginResponse().CreateIPBannedResponseLLSD()));
            Golden.CheckText("login/answer-inventory-failed.xml", Sent(new LoginResponse().CreateLoginInventoryFailedResponse()));
            Golden.CheckText("login/answer-already-logged-in.xml", Sent(new LoginResponse().CreateAlreadyLoggedInResponse()));
            Golden.CheckText("login/answer-logins-restricted.xml", Sent(new LoginResponse().CreateLoginBlockedResponse()));
            Golden.CheckText("login/answer-dead-region.xml", Sent(new LoginResponse().CreateDeadRegionResponse()));
            Golden.CheckText("login/answer-grid-error.xml", Sent(new LoginResponse().CreateGridErrorResponse()));
            Golden.CheckText("login/answer-terms-required.xml", Sent(new LoginResponse().CreateTermsRequiredResponse("https://grid.example/terms#http://")));
            Golden.CheckText("login/answer-terms-required-plain-http.xml", Sent(new LoginResponse().CreateTermsRequiredResponse("http://grid.example:8009/terms")));
            Golden.CheckText("login/answer-mfa-challenge.xml", Sent(new LoginResponse().CreateSecondFactorRequiredResponse()));
            Golden.CheckText("login/answer-mfa-locked-15-minutes.xml", Sent(new LoginResponse().CreateSecondFactorLockedResponse(TimeSpan.FromMinutes(15))));
            Golden.CheckText("login/answer-mfa-locked-1-minute.xml", Sent(new LoginResponse().CreateSecondFactorLockedResponse(TimeSpan.FromSeconds(20))));
            Golden.CheckText("login/answer-mfa-unavailable.xml", Sent(new LoginResponse().CreateSecondFactorUnavailableResponse()));
            Golden.CheckText("login/answer-custom-failure.xml", Sent(new LoginResponse().GenerateFailureResponse("key", "caf\u00e9 \u2603 & <more>", "false")));
        }

        /// <summary>A login service with no user store, as the login metrics tests use it.</summary>
        private sealed class TestLogin : LoginService
        {
            public UserProfileData Account;
            public PasswordOutcome PasswordResult = PasswordOutcome.Rejected;
            public bool PasswordAccepted;

            public TestLogin() : base(null, null, null, null, null) { }

            public int MinimumLevel { set { m_minLoginLevel = value; } }

            protected override RegionInfo RequestClosestRegion(string region) { return null; }
            protected override RegionInfo GetRegionInfo(ulong homeRegionHandle) { return null; }
            protected override RegionInfo GetRegionInfo(UUID homeRegionId) { return null; }
            protected override bool PrepareLoginToRegion(RegionInfo regionInfo, UserProfileData user, LoginResponse response, string clientVersion) { return false; }
            public override UserProfileData GetTheUser(string firstname, string lastname) { return Account; }

            public override bool AuthenticateUser(UserProfileData profile, string password, out PasswordOutcome outcome)
            {
                outcome = PasswordResult;
                return PasswordAccepted;
            }
        }

        /// <summary>A terms table with no row for anyone: every account has yet to accept.</summary>
        private sealed class NoAcceptances : Halcyon.Data.MySQL.AccountTermsStore
        {
            public override bool Has(Guid user, string version) { return false; }
            public override bool Record(Guid user, string version, int via) { return true; }
            public override System.Collections.Generic.IReadOnlyList<Halcyon.Data.MySQL.TermsAcceptance> List(Guid user) { return Array.Empty<Halcyon.Data.MySQL.TermsAcceptance>(); }
        }

        private static XmlRpcRequest ViewerRequest(string first, string last, bool password, object agreeToTos = null)
        {
            Hashtable data = new Hashtable { { "first", first }, { "last", last }, { "start", "last" }, { "version", "Test Viewer 1.0" } };
            if (agreeToTos != null)
            {
                data["agree_to_tos"] = agreeToTos;
            }
            if (password)
            {
                data["passwd"] = "$1$secret";
            }
            return new XmlRpcRequest("login_to_simulator", new ArrayList { data, "unused", new Uri("http://localhost:8002/") });
        }

        private static readonly IPEndPoint Home = new IPEndPoint(IPAddress.Parse("192.0.2.10"), 40000);

        [Test]
        public void TheLoginServiceAnswersTheFailuresItCanGiveWithoutAGridAsRecorded()
        {
            TestLogin unknown = new TestLogin { Account = null };
            Golden.CheckText("login/service-no-such-account.xml", Sent(unknown.XmlRpcLoginMethod(ViewerRequest("No", "Body", true), Home)));

            TestLogin wrongPassword = new TestLogin { Account = new UserProfileData { ID = UUID.Random(), FirstName = "Test", SurName = "User", GodLevel = 0 } };
            Golden.CheckText("login/service-wrong-password.xml", Sent(wrongPassword.XmlRpcLoginMethod(ViewerRequest("Test", "User", true), Home)));

            TestLogin noPassword = new TestLogin { Account = new UserProfileData { ID = UUID.Random(), FirstName = "Test", SurName = "User", GodLevel = 0 } };
            Golden.CheckText("login/service-no-password.xml", Sent(noPassword.XmlRpcLoginMethod(ViewerRequest("Test", "User", false), Home)));

            TestLogin restricted = new TestLogin { Account = new UserProfileData { ID = UUID.Random(), FirstName = "Test", SurName = "User", GodLevel = 0 }, PasswordAccepted = true, PasswordResult = PasswordOutcome.Accepted, MinimumLevel = 200 };
            Golden.CheckText("login/service-logins-restricted.xml", Sent(restricted.XmlRpcLoginMethod(ViewerRequest("Test", "User", true), Home)));

            // With the terms asked at login (brief 123 item C2): a right password, no acceptance, and the viewer's first attempt (agree_to_tos false).
            TestLogin terms = new TestLogin { Account = new UserProfileData { ID = UUID.Random(), FirstName = "Test", SurName = "User", GodLevel = 0 }, PasswordAccepted = true, PasswordResult = PasswordOutcome.Accepted };
            terms.Terms = new AccountTerms(new NoAcceptances(), new[] { "login" }, () => "2026-12-09", "https://grid.example/terms", null);
            Golden.CheckText("login/service-terms-required.xml", Sent(terms.XmlRpcLoginMethod(ViewerRequest("Test", "User", true, agreeToTos: false), Home)));
        }

        /// <summary>A second factor on for one account, over an in-memory store: what the login needs to ask for a code.</summary>
        private static AccountTwoFactor TurnedOn(Guid user, out byte[] key)
        {
            Halcyon.Testing.MemoryTwoFactorStore store = new Halcyon.Testing.MemoryTwoFactorStore { Now = DateTimeOffset.UtcNow.ToUnixTimeSeconds() };
            AccountTwoFactor service = new AccountTwoFactor(store, new TwoFactorKeys(new byte[32].Select((_, i) => (byte)(i + 1)).ToArray()), new MemoryThrottleCounters(), 30, TimeProvider.System);
            service.Begin(user, out string secret);
            Totp.TryDecodeBase32(secret, out key);
            Assert.That(service.Confirm(user, Totp.Code(key, DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 30), IPAddress.Loopback, out _), Is.EqualTo(ConfirmOutcome.Confirmed));
            return service;
        }

        [Test]
        public void TheLoginServiceAnswersTheChallengeOfAnAccountWithASecondFactorAsRecorded()
        {
            UserProfileData account = new UserProfileData { ID = UUID.Random(), FirstName = "Test", SurName = "User", GodLevel = 0 };
            TestLogin login = new TestLogin { Account = account, PasswordAccepted = true, PasswordResult = PasswordOutcome.Accepted, TwoFactor = TurnedOn(account.ID.Guid, out _) };

            Golden.CheckText("login/service-mfa-challenge.xml", Sent(login.XmlRpcLoginMethod(ViewerRequest("Test", "User", true), Home)));
        }

        /// <summary>A viewer's <c>token</c> and <c>mfa_hash</c> as the wire carries them (the recorded request has both, empty): the login service reads a code from the first and a device value from the second.</summary>
        [Test]
        public void ATokenAndAnMfaHashAreReadFromTheWireAsTheLoginServiceReadsThem()
        {
            UserProfileData account = new UserProfileData { ID = UUID.Random(), FirstName = "Test", SurName = "User", GodLevel = 0 };
            TestLogin login = new TestLogin { Account = account, PasswordAccepted = true, PasswordResult = PasswordOutcome.Accepted, TwoFactor = TurnedOn(account.ID.Guid, out byte[] key) };
            string withToken = Input("viewer-request.xml").Replace("<name>token</name><value><string></string></value>", "<name>token</name><value><string>" + Totp.Code(key, DateTimeOffset.UtcNow.ToUnixTimeSeconds()) + "</string></value>");
            Assert.That(withToken, Is.Not.EqualTo(Input("viewer-request.xml")));

            // The empty fields a viewer that was never asked sends: a challenge. The code in the field: the login goes on (this one has no user store, so it ends where it first needs one).
            Hashtable empty = (Hashtable)login.XmlRpcLoginMethod(Wire(Input("viewer-request.xml")), Home).Value;
            Assert.That((string)empty["reason"], Is.EqualTo("mfa_challenge"));
            Assert.Throws<NullReferenceException>(() => login.XmlRpcLoginMethod(Wire(withToken), Home));
        }

        private static XmlRpcRequest Wire(string xml)
        {
            return new XmlRpcRequest("login_to_simulator", new ArrayList { LibraryShim.Params(XmlRpcWire.DeserializeRequest(xml))[0], "unused", new Uri("http://localhost:8002/") });
        }

        /// <summary>
        /// <c>agree_to_tos</c> as a viewer writes it is a boolean (<c>&lt;boolean&gt;1&lt;/boolean&gt;</c>); a lenient client may send a string or an integer (brief 123 item C2, forgiving input): each spelling of true is read
        /// from the wire as true, each spelling of false as false, and the answer to a login that did not agree is the recorded one.
        /// </summary>
        [TestCase("<boolean>1</boolean>", true)]
        [TestCase("<string>true</string>", true)]
        [TestCase("<string>1</string>", true)]
        [TestCase("<int>1</int>", true)]
        [TestCase("<i4>1</i4>", true)]
        [TestCase("<boolean>0</boolean>", false)]
        [TestCase("<string>false</string>", false)]
        [TestCase("<string></string>", false)]
        [TestCase("<int>0</int>", false)]
        public void AgreeToTosIsReadFromTheWireInEverySpellingAViewerMightWrite(string value, bool agreed)
        {
            string xml = Input("viewer-request.xml").Replace("<name>agree_to_tos</name><value><boolean>1</boolean></value>", "<name>agree_to_tos</name><value>" + value + "</value>");
            Assert.That(xml, Does.Contain(value), "the request has the spelling under test");
            // What the HTTP server hands the method: the struct as parsed, then the placeholders and the request's own address.
            XmlRpcRequest request = new XmlRpcRequest("login_to_simulator", new ArrayList { LibraryShim.Params(XmlRpcWire.DeserializeRequest(xml))[0], "unused", new Uri("http://localhost:8002/") });
            TestLogin login = new TestLogin { Account = new UserProfileData { ID = UUID.Random(), FirstName = "Test", SurName = "User", GodLevel = 0 }, PasswordAccepted = true, PasswordResult = PasswordOutcome.Accepted };
            login.Terms = new AccountTerms(new NoAcceptances(), new[] { "login" }, () => "2026-12-09", "http://grid.example/terms", null);

            if (agreed)
            {
                // The login goes on: this one has no user store, so it ends where it first needs one.
                Assert.Throws<NullReferenceException>(() => login.XmlRpcLoginMethod(request, Home));
            }
            else
            {
                Hashtable answer = (Hashtable)login.XmlRpcLoginMethod(request, Home).Value;
                Assert.That((string)answer["reason"], Is.EqualTo("tos"));
            }
        }

        /// <summary>The login as a viewer meets it: the request bytes POSTed to an HTTP server, the answer bytes and headers read back (BaseHttpServer, and the stream handler).</summary>
        [Test]
        public void TheLoginOverHttpIsAnsweredWithTheRecordedBytes()
        {
            int port;
            using (System.Net.Sockets.TcpListener probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0))
            {
                probe.Start();
                port = ((IPEndPoint)probe.LocalEndpoint).Port;
                probe.Stop();
            }

            TestLogin login = new TestLogin { Account = null };
            BaseHttpServer server = new BaseHttpServer((uint)port, IPAddress.Loopback);
            server.AddXmlRPCHandler("login_to_simulator", login.XmlRpcLoginMethod);
            server.AddStreamHandler(new XmlRpcStreamHandler("POST", "/login", login.XmlRpcLoginMethod));
            server.Start();
            try
            {
                foreach (string path in new[] { "/", "/login" })
                {
                    HttpWebRequest request = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + port + path);
                    request.Method = "POST";
                    request.ContentType = "text/xml";
                    byte[] body = new UTF8Encoding(false).GetBytes(Input("viewer-request.xml"));
                    using (Stream stream = request.GetRequestStream())
                    {
                        stream.Write(body, 0, body.Length);
                    }
                    using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                    using (MemoryStream copy = new MemoryStream())
                    {
                        response.GetResponseStream().CopyTo(copy);
                        Assert.That((int)response.StatusCode, Is.EqualTo(200));
                        Assert.That(response.ContentType, Does.StartWith("text/xml"));
                        Golden.CheckText("login/http" + (path == "/" ? "-root" : "-stream") + "-failure-answer.xml", Golden.SortMembers(Encoding.UTF8.GetString(copy.ToArray())));
                    }
                }
            }
            finally
            {
                server.Stop();
            }
        }
    }
}
