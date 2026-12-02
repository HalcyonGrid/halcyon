using System;
using System.Collections;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;
using XmlRpcCore;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// Handoff brief 64 stage a: <c>expect_user</c> pre-registers an agent's circuit as a root agent, so it is the call that would let someone in as any avatar. It now needs the grid key twice: in the
    /// <c>Authorization</c> header (checked before the body is read, which is bounded) and in its second parameter (compared in constant time; an empty key matches nothing). A call without either is refused
    /// and registers no circuit.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class ExpectUserAuthenticationTests
    {
        private const string Key = "a-real-grid-key-for-the-test";

        private Scene _scene;
        private Halcyon.Client.Linden.LLProxyLoginModule _module;
        private int _port;

        [SetUp]
        public void SetUp()
        {
            _scene = SceneHelper.CreateScene(0, 1000, 1000);
            _scene.GridSendKey = Key;
            ConfigSource source = new ConfigSource();
            source.AddConfig("Network").Set("grid_send_key", Key);
            _module = new Halcyon.Client.Linden.LLProxyLoginModule();
            _module.Initialize(_scene, source);
            _port = (int)((BaseHttpServer)_scene.CommsManager.HttpServer).Port;
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(_scene);
        }

        private static XmlRpcRequest Request(string key)
        {
            Hashtable data = new Hashtable
            {
                ["session_id"] = UUID.Random().ToString(), ["secure_session_id"] = UUID.Random().ToString(), ["firstname"] = "Test", ["lastname"] = "Avatar",
                ["agent_id"] = UUID.Random().ToString(), ["circuit_code"] = "12345", ["caps_path"] = UUID.Random().ToString(), ["regionhandle"] = "0",
                ["startpos_x"] = "128", ["startpos_y"] = "128", ["startpos_z"] = "30", ["client_version"] = "test",
            };
            ArrayList parameters = new ArrayList { data };
            if (key != null)
                parameters.Add(key);
            return new XmlRpcRequest("expect_user", parameters);
        }

        private static string Reason(XmlRpcResponse response)
        {
            Hashtable table = (Hashtable)response.Value;
            return table["success"] + ":" + table["reason"];
        }

        [Test]
        public void AWrongOrMissingOrEmptyKeyInTheParametersIsRefused()
        {
            foreach (string key in new[] { "another-key", "", null })
            {
                XmlRpcRequest request = Request(key);
                request.AddParam(new IPEndPoint(IPAddress.Loopback, 1));

                Assert.That(Reason(_module.ExpectUser(request, null)), Is.EqualTo("FALSE:Grid authorization failed"), "key: " + (key ?? "<none>"));
            }
        }

        [Test]
        public async Task TheHeaderIsCheckedBeforeTheBodyIsReadAndTheBodyIsBounded()
        {
            string[] none = { "Content-Type: text/xml", "Content-Length: 10737418240" };
            string[] wrong = { "Authorization: " + Util.GenerateHttpAuthorization("another-key"), "Content-Type: text/xml", "Content-Length: 10737418240" };
            string[] over = { "Authorization: " + Util.GenerateHttpAuthorization(Key), "Content-Type: text/xml", "Content-Length: " + (Halcyon.Region.CoreModules.ServiceConnectors.Interregion.InterregionBounds.XmlRpcControlBytes + 1) };

            Assert.That((await RawHttp.Send(_port, "POST", Util.XmlRpcRequestPrefix("expect_user"), none, null)).Status, Is.EqualTo(401));
            Assert.That((await RawHttp.Send(_port, "POST", Util.XmlRpcRequestPrefix("expect_user"), wrong, null)).Status, Is.EqualTo(401));
            Assert.That((await RawHttp.Send(_port, "POST", Util.XmlRpcRequestPrefix("expect_user"), over, null)).Status, Is.EqualTo(413));
        }

        [Test]
        public async Task TheRightHeaderWithAWrongKeyParameterStillRegistersNothing()
        {
            byte[] body = Encoding.UTF8.GetBytes(XmlRpcWire.Serialize(Request("another-key")));
            string[] headers = { "Authorization: " + Util.GenerateHttpAuthorization(Key), "Content-Type: text/xml", "Content-Length: " + body.Length };

            (int status, string answer) = await RawHttp.Send(_port, "POST", Util.XmlRpcRequestPrefix("expect_user"), headers, body);

            Assert.That(status, Is.EqualTo(200));
            Assert.That(answer, Does.Contain("Grid authorization failed"));
        }

        [Test]
        public void ExpectUserIsNotInTheBodyDispatchedTableAndLogoffUserIsStillThereBounded()
        {
            BaseHttpServer server = (BaseHttpServer)_scene.CommsManager.HttpServer;

            Assert.That(server.GetXmlRPCHandler("expect_user"), Is.Null);
            Assert.That(server.TryFindStreamHandler("POST", Util.XmlRpcRequestPrefix("expect_user"), out IRequestHandler guarded), Is.True);
            Assert.That(((XmlRpcStreamHandler)guarded).Authorize, Is.Not.Null);
            Assert.That(server.TryFindStreamHandler("POST", Util.XmlRpcRequestPrefix("logoff_user"), out IRequestHandler logoff), Is.True);
            Assert.That(((XmlRpcStreamHandler)logoff).MaxRequestBytes, Is.GreaterThan(0));
        }
    }
}
