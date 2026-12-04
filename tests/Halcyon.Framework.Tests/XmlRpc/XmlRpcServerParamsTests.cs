using System;
using System.Collections;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using NUnit.Framework;
using Halcyon.Framework.Servers.HttpServer;
using XmlRpcCore;

namespace Halcyon.Framework.Tests.XmlRpc
{
    /// <summary>
    /// Both XML-RPC entry points append the caller's endpoint, the URL and the X-Forwarded-For value to the
    /// request's parameters as parameters 1 to 3, and the grid servers read them from there.
    /// </summary>
    [TestFixture]
    public class XmlRpcServerParamsTests
    {
        private BaseHttpServer m_server;
        private string m_base;
        private IList m_seen;

        [SetUp]
        public void StartServer()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            uint port = (uint)((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();

            m_seen = null;
            m_server = new BaseHttpServer(port, IPAddress.Loopback);
            m_server.AddXmlRPCHandler("test.base", Capture);
            m_server.AddStreamHandler(new XmlRpcStreamHandler("POST", "/stream", Capture));
            m_server.Start();
            m_base = "http://127.0.0.1:" + port;
        }

        [TearDown]
        public void StopServer()
        {
            m_server.Stop();
        }

        private XmlRpcResponse Capture(XmlRpcRequest request, IPEndPoint remote)
        {
            m_seen = new ArrayList(new List<object>(request.ParamsGeneric));
            XmlRpcResponse response = new XmlRpcResponse();
            response.Value = new Hashtable { { "ok", "yes" } };
            return response;
        }

        private void AssertParams()
        {
            Assert.That(m_seen, Is.Not.Null, "the handler was not called");
            Assert.That(m_seen.Count, Is.EqualTo(4));
            Assert.That(((Hashtable)m_seen[0])["first"], Is.EqualTo("Test"));
            Assert.That(m_seen[1], Is.InstanceOf<IPEndPoint>());
            Assert.That(((IPEndPoint)m_seen[1]).Address, Is.EqualTo(IPAddress.Loopback));
            Assert.That(((Uri)m_seen[2]).AbsolutePath, Is.Not.Empty);
        }

        private static XmlRpcRequest Request(string method)
        {
            return new XmlRpcRequest(method, new ArrayList { new Hashtable { { "first", "Test" } } });
        }

        [Test]
        public void BaseHttpServerAppendsEndpointUrlAndForwardedFor()
        {
            XmlRpcResponse response = Request("test.base").Send(m_base + "/", 10000);
            Assert.That(response.IsFault, Is.False);
            AssertParams();
        }

        [Test]
        public void XmlRpcStreamHandlerAppendsEndpointUrlAndForwardedFor()
        {
            XmlRpcResponse response = Request("anything").Send(m_base + "/stream", 10000);
            Assert.That(response.IsFault, Is.False);
            AssertParams();
        }
    }
}
