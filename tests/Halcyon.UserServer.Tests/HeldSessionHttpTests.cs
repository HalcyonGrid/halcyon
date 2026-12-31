using System;
using System.Collections;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Grid.UserServer.Modules;
using LibreMetaverse;
using NUnit.Framework;
using XmlRpcCore;

namespace Halcyon.UserServer.Tests
{
    /// <summary>
    /// <c>agent_held</c> and <c>agent_session_ended</c> on the real HTTP server (ADR 0048 points 5 and 6, docs/security.md): the grid key is checked from the headers before the body is read, the body is bounded,
    /// and the methods are reachable only at their own path, never as a method named in a POST to <c>/</c>.
    /// </summary>
    [TestFixture]
    public class HeldSessionHttpTests
    {
        private const string Key = "a-real-grid-key";

        private BaseHttpServer m_server;
        private int m_port;
        private Accounts m_accounts;
        private MemoryHeldAgentStore m_held;
        private UserProfileDataFixture m_user;

        private sealed class UserProfileDataFixture
        {
            public UUID Agent = UUID.Random();
            public UUID Session = UUID.Random();
        }

        private sealed class Accounts : Halcyon.Framework.Communications.UserProfileManager
        {
            public UUID Agent, Session;
            public Accounts() : base(null) { }
            public override bool VerifySession(UUID userID, UUID sessionID) { return userID == Agent && sessionID == Session; }
            public override UserProfileData GetUserProfile(UUID uuid, bool forceRefresh)
            {
                if (uuid != Agent) return null;
                UserProfileData p = new UserProfileData { ID = Agent };
                p.CurrentAgent = new UserAgentData { ProfileID = Agent, SessionID = Session, SecureSessionID = UUID.Random(), AgentOnline = true };
                return p;
            }
            public override bool CommitAgent(ref UserProfileData profile) { return true; }
            public override UserAgentData ReadAgentSession(UUID agent)
            {
                return agent != Agent ? null : new UserAgentData { ProfileID = Agent, SessionID = Session, SecureSessionID = UUID.Random(), AgentOnline = true };
            }
            public override bool EndAgentSession(UUID agent, UUID session, int logoutTime) { return agent == Agent && session == Session; }
            public override UserProfileData SetupMasterUser(string a, string b) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(string a, string b, string c) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(UUID uuid) { throw new NotSupportedException(); }
        }

        [SetUp]
        public void StartServer()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            m_port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();

            m_user = new UserProfileDataFixture();
            m_accounts = new Accounts { Agent = m_user.Agent, Session = m_user.Session };
            m_held = new MemoryHeldAgentStore();
            UserLoginService service = new UserLoginService(m_accounts, null, null, null, new UserConfig { GridSendKey = Key, GridRecvKey = "r", GridServerURL = new Uri("http://127.0.0.1:1/") }, "welcome", null)
            {
                HeldAgents = m_held,
            };
            m_server = new BaseHttpServer((uint)m_port, IPAddress.Loopback);
            service.RegisterHandlers(m_server);
            m_server.Start();
        }

        [TearDown]
        public void StopServer()
        {
            m_server.Stop();
        }

        private string Body(string method, string session = null)
        {
            Hashtable data = new Hashtable
            {
                ["agent_id"] = m_user.Agent.ToString(), ["session_id"] = session ?? m_user.Session.ToString(), ["region_handle"] = "1099511628032000", ["time_left_ms"] = "20000", ["message"] = "m",
            };
            return Encoding.UTF8.GetString(XmlRpcWire.SerializeRequestToUtf8(new XmlRpcRequest(method, new ArrayList { data })));
        }

        private async Task<(int Status, string Text)> Post(string path, string body, string key = Key)
        {
            using HttpClient http = new HttpClient();
            HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:" + m_port + path) { Content = new StringContent(body, Encoding.UTF8, "text/xml") };
            if (key != null)
                request.Headers.Authorization = AuthenticationHeaderValue.Parse(Util.GenerateHttpAuthorization(key));
            using HttpResponseMessage answer = await http.SendAsync(request);
            return ((int)answer.StatusCode, await answer.Content.ReadAsStringAsync());
        }

        [Test]
        public async Task WithTheGridKeyAgentHeldListsTheRegionAndAnswersOk()
        {
            (int status, string text) = await Post("/xmlrpc/agent_held", Body("agent_held"));

            Assert.That(status, Is.EqualTo(200));
            Assert.That(text, Does.Contain("ok"));
            Assert.That(m_held.List(m_user.Agent), Has.Count.EqualTo(1));
        }

        [Test]
        public async Task AStaleSessionIsAnsweredStale()
        {
            (int status, string text) = await Post("/xmlrpc/agent_held", Body("agent_held", UUID.Random().ToString()));

            Assert.That(status, Is.EqualTo(200));
            Assert.That(text, Does.Contain("stale"));
        }

        [TestCase("agent_held")]
        [TestCase("agent_session_ended")]
        public async Task WithoutTheGridKeyOrWithAWrongOneNothingIsReadOrDone(string method)
        {
            (int none, _) = await Post("/xmlrpc/" + method, Body(method), key: null);
            (int wrong, _) = await Post("/xmlrpc/" + method, Body(method), key: "not-the-key");

            Assert.That(none, Is.EqualTo(401));
            Assert.That(wrong, Is.EqualTo(401));
            Assert.That(m_held.List(m_user.Agent), Is.Empty);
        }

        [TestCase("agent_held")]
        [TestCase("agent_session_ended")]
        public async Task ABodyOverTheBoundIsRefusedUnread(string method)
        {
            string big = Body(method).Replace("<string>m</string>", "<string>" + new string('x', (int)HeldAgentRules.RequestBytes + 100) + "</string>");

            (int status, _) = await Post("/xmlrpc/" + method, big);

            Assert.That(status, Is.EqualTo(413));
            Assert.That(m_held.List(m_user.Agent), Is.Empty);
        }

        [TestCase("agent_held")]
        [TestCase("agent_session_ended")]
        public async Task TheMethodIsNotReachableAsAMethodNamedInAPostToTheRoot(string method)
        {
            (int status, string text) = await Post("/", Body(method));

            Assert.That(text, Does.Not.Contain("<string>ok</string>"));
            Assert.That(m_held.List(m_user.Agent), Is.Empty);
        }
    }
}
