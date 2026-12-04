using System.Net;
using NUnit.Framework;
using Halcyon.Framework.Servers.HttpServer;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The HttpListener prefix a BaseHttpServer binds. No address, or "any", is http://+:port/ as it always was (every process and region);
    /// a given address is bound as itself, which Windows lets a normal account do for 127.0.0.1 and not for http://+:.
    /// </summary>
    [TestFixture]
    public class ListenerPrefixTests
    {
        [Test]
        public void NoAddressAndAnyAddressAreEveryName()
        {
            Assert.That(BaseHttpServer.ListenerPrefix(null, 9000), Is.EqualTo("http://+:9000/"));
            Assert.That(BaseHttpServer.ListenerPrefix(IPAddress.Any, 9000), Is.EqualTo("http://+:9000/"));
            Assert.That(BaseHttpServer.ListenerPrefix(IPAddress.IPv6Any, 9000), Is.EqualTo("http://+:9000/"));
        }

        [Test]
        public void AGivenAddressIsBoundAsItself()
        {
            Assert.That(BaseHttpServer.ListenerPrefix(IPAddress.Loopback, 9001), Is.EqualTo("http://127.0.0.1:9001/"));
            Assert.That(BaseHttpServer.ListenerPrefix(IPAddress.Parse("192.0.2.7"), 80), Is.EqualTo("http://192.0.2.7:80/"));
        }

        [Test]
        public void AnIPv6AddressIsBracketedAndLosesItsScope()
        {
            Assert.That(BaseHttpServer.ListenerPrefix(IPAddress.IPv6Loopback, 9002), Is.EqualTo("http://[::1]:9002/"));
            Assert.That(BaseHttpServer.ListenerPrefix(IPAddress.Parse("fe80::1%3"), 9002), Is.EqualTo("http://[fe80::1]:9002/"));
        }
    }
}
