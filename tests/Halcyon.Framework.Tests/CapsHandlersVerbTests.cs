using System.Linq;
using System.Net;
using Caps = Halcyon.Framework.Communications.Capabilities.Caps;
using Halcyon.Framework.Servers.HttpServer;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>A capability that answers more than one verb at its URL (ExtEnvironment: GET, PUT and DELETE, handoff brief 16) leaves nothing behind when it is removed.</summary>
    [TestFixture]
    public class CapsHandlersVerbTests
    {
        [Test]
        public void RemovingACapabilityRemovesEveryVerbThatAnsweredAtItsUrl()
        {
            BaseHttpServer server = new BaseHttpServer(9000, IPAddress.Loopback);
            Caps caps = new Caps(server, "abc", UUID.Random(), "Region");
            string path = caps.CapsBase + "/env";

            caps.RegisterHandler("ExtEnvironment", new RestStreamHandler("GET", path, (r, p, q, a, b) => "get"));
            server.AddStreamHandler(new RestStreamHandler("PUT", path, (r, p, q, a, b) => "put"));
            server.AddStreamHandler(new RestStreamHandler("DELETE", path, (r, p, q, a, b) => "delete"));
            server.AddStreamHandler(new RestStreamHandler("POST", path, (r, p, q, a, b) => "post"));
            Assert.That(server.GetStreamHandlerKeys().Count(k => k.EndsWith(":" + path)), Is.EqualTo(4));

            caps.DeregisterHandler("ExtEnvironment");

            Assert.That(server.GetStreamHandlerKeys().Where(k => k.EndsWith(":" + path)), Is.Empty, "no verb of the capability answers at its old URL");
        }
    }
}
