using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading.Tasks;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Grid.UserServer.Modules;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;
using XmlRpcCore;

namespace Halcyon.UserServer.Tests
{
    /// <summary>
    /// The user server's lookups answer "no such account" only when the account is not there (handoff brief 123 item L3, after <c>get_user_by_uuid</c>, compatibility row 284): a read of the store that failed is answered
    /// <c>lookup_failed</c> by the XML-RPC handlers, and <c>503</c> by the REST route, never <c>unknown_user</c>, an empty list of results or <c>404</c>. A store that answered keeps its answers byte for byte.
    /// </summary>
    [TestFixture]
    public class UserLookupFailureTests
    {
        private static readonly IPEndPoint Remote = new IPEndPoint(IPAddress.Loopback, 1);

        private FailableUserStore m_store;
        private UserDataBaseService m_service;
        private UserManager m_manager;

        [SetUp]
        public void SetUp()
        {
            (IUserDataPlugin plugin, FailableUserStore store) = FailableUserStore.Make();
            m_store = store;
            m_service = new UserDataBaseService(null, UserDataCaching.UserServer(0));
            m_service.AddPlugin(plugin);
            m_manager = new UserManager(m_service);
        }

        private UserProfileData Account(string first = "Ada", string last = "Resident")
        {
            UserProfileData account = new UserProfileData { ID = UUID.Random(), FirstName = first, SurName = last };
            m_store.Accounts[account.ID] = account;
            return account;
        }

        private static XmlRpcRequest Ask(string method, Hashtable data)
        {
            return new XmlRpcRequest(method, new object[] { data });
        }

        private static string ErrorType(XmlRpcResponse response)
        {
            return ((Hashtable)response.Value)["error_type"] as string;
        }

        // ---- get_user_by_name ----

        [Test]
        public void AnAccountFoundByNameIsAnswered()
        {
            Account();

            Hashtable answer = (Hashtable)m_manager.XmlRPCGetUserMethodName(Ask("get_user_by_name", new Hashtable { ["avatar_name"] = "Ada Resident" }), Remote).Value;

            Assert.That(answer["firstname"], Is.EqualTo("Ada"));
        }

        [Test]
        public void ANameThatIsNotAnAccountIsAnUnknownUser()
        {
            XmlRpcResponse answer = m_manager.XmlRPCGetUserMethodName(Ask("get_user_by_name", new Hashtable { ["avatar_name"] = "Nobody Here" }), Remote);

            Assert.That(ErrorType(answer), Is.EqualTo("unknown_user"));
        }

        [Test]
        public void ALookupByNameThatFailedIsNotAnUnknownUser()
        {
            Account();
            m_store.Fail = true;

            XmlRpcResponse answer = m_manager.XmlRPCGetUserMethodName(Ask("get_user_by_name", new Hashtable { ["avatar_name"] = "Ada Resident" }), Remote);

            Assert.That(ErrorType(answer), Is.EqualTo("lookup_failed"));
        }

        // ---- get_user_by_uuid, the store failing underneath it (row 284's answer, end to end) ----

        [Test]
        public void ALookupByIdThatFailedInTheStoreIsNotAnUnknownUser()
        {
            UserProfileData account = Account();
            m_store.Fail = true;

            XmlRpcResponse answer = m_manager.XmlRPCGetUserMethodUUID(Ask("get_user_by_uuid", new Hashtable { ["avatar_uuid"] = account.ID.ToString() }), Remote);

            Assert.That(ErrorType(answer), Is.EqualTo("lookup_failed"));
        }

        // ---- get_agent_by_uuid ----

        [Test]
        public void AnAgentRowThatCouldNotBeReadIsNotAnUnknownUser()
        {
            UserProfileData account = Account();
            m_store.Agents[account.ID] = new UserAgentData { ProfileID = account.ID, SessionID = UUID.Random(), AgentOnline = true };
            m_store.Fail = true;

            XmlRpcResponse answer = m_manager.XmlRPCGetAgentMethodUUID(Ask("get_agent_by_uuid", new Hashtable { ["avatar_uuid"] = account.ID.ToString() }), Remote);

            Assert.That(ErrorType(answer), Is.EqualTo("lookup_failed"));
        }

        [Test]
        public void AnAgentWithNoRowIsAnUnknownUserAndOneWithARowIsAnswered()
        {
            UserProfileData account = Account();
            Assert.That(ErrorType(m_manager.XmlRPCGetAgentMethodUUID(Ask("get_agent_by_uuid", new Hashtable { ["avatar_uuid"] = account.ID.ToString() }), Remote)), Is.EqualTo("unknown_user"));

            m_store.Agents[account.ID] = new UserAgentData { ProfileID = account.ID, SessionID = UUID.Random(), AgentOnline = true };
            Hashtable answer = (Hashtable)m_manager.XmlRPCGetAgentMethodUUID(Ask("get_agent_by_uuid", new Hashtable { ["avatar_uuid"] = account.ID.ToString() }), Remote).Value;
            Assert.That(answer["agent_online"], Is.EqualTo("TRUE"));
        }

        // ---- get_avatar_picker_avatar ----

        [Test]
        public void APickerSearchThatFailedIsNotNoResults()
        {
            m_store.Pickers.Add(new AvatarPickerAvatar { AvatarID = UUID.Random(), firstName = "Ada", lastName = "Resident" });
            m_store.Fail = true;

            XmlRpcResponse answer = m_manager.XmlRPCGetAvatarPickerAvatar(Ask("get_avatar_picker_avatar", new Hashtable { ["avquery"] = "Ada", ["queryid"] = UUID.Random().ToString() }), Remote);

            Assert.That(ErrorType(answer), Is.EqualTo("lookup_failed"));
        }

        [Test]
        public void APickerSearchThatFoundNothingIsAnEmptyListAndOneThatFoundSomeoneIsTheList()
        {
            Hashtable none = (Hashtable)m_manager.XmlRPCGetAvatarPickerAvatar(Ask("get_avatar_picker_avatar", new Hashtable { ["avquery"] = "Ada", ["queryid"] = UUID.Random().ToString() }), Remote).Value;
            Assert.That(none["avcount"], Is.EqualTo("0"));

            m_store.Pickers.Add(new AvatarPickerAvatar { AvatarID = UUID.Random(), firstName = "Ada", lastName = "Resident" });
            Hashtable one = (Hashtable)m_manager.XmlRPCGetAvatarPickerAvatar(Ask("get_avatar_picker_avatar", new Hashtable { ["avquery"] = "Ada", ["queryid"] = UUID.Random().ToString() }), Remote).Value;
            Assert.That(one["avcount"], Is.EqualTo("1"));
        }

        // ---- update_user_profile: a profile that cannot be looked up is not an account that is not there ----

        [Test]
        public void AProfileUpdateWhoseAccountCouldNotBeLookedUpIsNotAnUnknownUser()
        {
            UserProfileData account = Account();
            m_store.Fail = true;

            XmlRpcResponse answer = m_manager.XmlRpcResponseXmlRPCUpdateUserProfile(Ask("update_user_profile", new Hashtable { ["avatar_uuid"] = account.ID.ToString(), ["changed"] = "AboutText", ["AboutText"] = "hi" }), Remote);

            Assert.That(ErrorType(answer), Is.EqualTo("lookup_failed"));
        }

        // ---- GET /users/<id> ----

        private string m_directory;
        private string m_savedDirectory;

        private async Task<(HttpStatusCode Status, string Body)> Get(UUID id)
        {
            m_savedDirectory = Directory.GetCurrentDirectory();
            m_directory = Path.Combine(Path.GetTempPath(), "halcyon-users-rest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_directory);
            Directory.SetCurrentDirectory(m_directory);

            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            BaseHttpServer server = new BaseHttpServer((uint)port, IPAddress.Loopback);
            try
            {
                m_manager.RegisterHandlers(server);
                server.Start();
                using HttpClient http = new HttpClient();
                HttpResponseMessage response = await http.GetAsync("http://127.0.0.1:" + port + "/users/" + id);
                return (response.StatusCode, await response.Content.ReadAsStringAsync());
            }
            finally
            {
                server.Stop();
                Directory.SetCurrentDirectory(m_savedDirectory);
                try { Directory.Delete(m_directory, true); } catch (IOException) { }
            }
        }

        [Test]
        public async Task TheRestRouteAnswers404ForAMissingAccountAnd503ForALookupThatFailed()
        {
            UserProfileData account = Account();

            (HttpStatusCode missing, _) = await Get(UUID.Random());
            Assert.That(missing, Is.EqualTo(HttpStatusCode.NotFound));

            (HttpStatusCode found, _) = await Get(account.ID);
            Assert.That(found, Is.EqualTo(HttpStatusCode.OK));

            m_store.Fail = true;
            m_service.ForgetProfile(account.ID);
            (HttpStatusCode failed, string body) = await Get(account.ID);
            Assert.That(failed, Is.EqualTo(HttpStatusCode.ServiceUnavailable), "a database that did not answer is not a missing account");
            Assert.That(body, Does.Not.Contain("Not Found"));
        }
    }
}
