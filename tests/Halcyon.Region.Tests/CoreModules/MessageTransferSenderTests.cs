using System;
using System.Collections;
using System.Collections.Specialized;
using System.IO;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.Avatar.InstantMessage;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;
using XmlRpcCore;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// Handoff brief 64 stage a, item 3: the region's own sender of <c>grid_instant_message</c> carries the grid key, and the region that receives it takes it only with that key. The first test is a fake
    /// receiver that records the header (so a sender that forgot it is caught); the others run a real sender against a real receiver, the key matching and not, so that a mismatch is an undelivered
    /// message and not a silent success, and so the registration is the guarded one (a call without the header never reaches the handler).
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class MessageTransferSenderTests
    {
        private const string Key = "a-real-grid-key-for-the-test";

        private sealed class Probe : MessageTransferModule
        {
            public void Use(Scene scene) { m_Scenes.Add(scene); }
            public bool Send(RegionInfo to, Hashtable data) { return doIMSending(to, data); }
            public int Received;
            protected override XmlRpcResponse processXMLRPCGridInstantMessage(XmlRpcRequest request, System.Net.IPEndPoint remoteClient)
            {
                Received++;
                return new XmlRpcResponse { Value = new Hashtable { { "success", "TRUE" } } };
            }
        }

        private static Hashtable Message()
        {
            return new Hashtable
            {
                ["from_agent_id"] = UUID.Random().ToString(), ["from_agent_session"] = UUID.Zero.ToString(), ["to_agent_id"] = UUID.Random().ToString(), ["im_session_id"] = UUID.Random().ToString(),
                ["timestamp"] = "1700000000", ["from_agent_name"] = "Alice Liddell", ["message"] = "hello", ["dialog"] = Convert.ToBase64String(new byte[] { 0 }), ["from_group"] = "FALSE",
                ["offline"] = Convert.ToBase64String(new byte[] { 0 }), ["parent_estate_id"] = "1", ["position_x"] = "1", ["position_y"] = "1", ["position_z"] = "1",
                ["region_id"] = UUID.Zero.ToString(), ["binary_bucket"] = "", ["region_handle"] = "0",
            };
        }

        private static RegionInfo Target(uint port)
        {
            return new RegionInfo(1001, 1000, new IPEndPoint(IPAddress.Loopback, 9001), "127.0.0.1") { HttpPort = port };
        }

        [Test]
        public void TheSenderPutsTheGridKeyInTheAuthorizationHeader()
        {
            Scene sender = SceneHelper.CreateScene(0, 1000, 1000);
            sender.GridSendKey = Key;
            HttpListener receiver = new HttpListener();
            int port = TestPorts.Free();
            receiver.Prefixes.Add("http://127.0.0.1:" + port + "/");
            receiver.Start();
            string seen = null;
            Task serve = Task.Run(() =>
            {
                HttpListenerContext context = receiver.GetContext();
                seen = context.Request.Headers["Authorization"];
                string ignored = new StreamReader(context.Request.InputStream).ReadToEnd();
                byte[] answer = XmlRpcWire.SerializeToUtf8(new XmlRpcResponse { Value = new Hashtable { { "success", "TRUE" } } });
                context.Response.ContentLength64 = answer.Length;
                context.Response.OutputStream.Write(answer, 0, answer.Length);
                context.Response.Close();
            });

            try
            {
                Probe probe = new Probe();
                probe.Use(sender);

                Assert.That(probe.Send(Target((uint)port), Message()), Is.True);
                serve.Wait(5000);

                Assert.That(seen, Is.EqualTo(Util.GenerateHttpAuthorization(Key)));
            }
            finally
            {
                receiver.Close();
                SceneHelper.TearDownScene(sender);
            }
        }

        [Test]
        public void ARealSenderAndAReceiverThatShareTheKeyDeliverAndAMismatchedKeyDoesNot()
        {
            Scene receiverScene = SceneHelper.CreateScene(0, 1001, 1000);
            receiverScene.GridSendKey = Key;
            Probe receiver = new Probe();
            receiver.Initialize(receiverScene, new ConfigSource());

            Scene senderScene = SceneHelper.CreateScene(0, 1000, 1000);
            Probe sender = new Probe();
            sender.Use(senderScene);
            uint port = ((BaseHttpServer)receiverScene.CommsManager.HttpServer).Port;

            try
            {
                senderScene.GridSendKey = Key;
                Assert.That(sender.Send(Target(port), Message()), Is.True, "the same key is delivered");
                Assert.That(receiver.Received, Is.EqualTo(1));

                senderScene.GridSendKey = "another-grid-key";
                Assert.That(sender.Send(Target(port), Message()), Is.False, "another key is refused, and the message is reported undelivered");
                Assert.That(receiver.Received, Is.EqualTo(1), "the handler never ran");

                senderScene.GridSendKey = null;
                Assert.That(sender.Send(Target(port), Message()), Is.False, "no key at all is refused");
                Assert.That(receiver.Received, Is.EqualTo(1));
            }
            finally
            {
                SceneHelper.TearDownScene(senderScene);
                SceneHelper.TearDownScene(receiverScene);
            }
        }

        [Test]
        public void TheReceiverIsRegisteredBehindTheGuardAndNotInTheBodyDispatchedTable()
        {
            Scene scene = SceneHelper.CreateScene(0, 1002, 1000);
            scene.GridSendKey = Key;
            try
            {
                new Probe().Initialize(scene, new ConfigSource());
                BaseHttpServer server = (BaseHttpServer)scene.CommsManager.HttpServer;

                Assert.That(server.GetXmlRPCHandler("grid_instant_message"), Is.Null);
                Assert.That(server.TryFindStreamHandler("POST", Util.XmlRpcRequestPrefix("grid_instant_message"), out IRequestHandler handler), Is.True);
                Assert.That(((XmlRpcStreamHandler)handler).Authorize, Is.Not.Null);
            }
            finally
            {
                SceneHelper.TearDownScene(scene);
            }
        }
    }
}
