using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Framework.Communications.Clients;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// Handoff brief 64 follow-up, item 1: a request that carries the grid key in its <c>Authorization</c> header must never follow a redirect, or a peer (or a proxy in front of it) that answers
    /// 302 could make the sender present the key to another host. A first listener answers 302 to a second; the second must see no request. <see cref="XmlRpcSendWithGridKeyTests"/> holds the XML-RPC
    /// call to the same rule, and <see cref="InterregionSendersGuardTests"/> holds every other sender in src/ to it by reading the source.
    /// </summary>
    [TestFixture]
    public class GridKeyRedirectTests
    {
        private const string Key = "a-real-grid-key-of-some-length";

        private static HttpListener Listen(out int port)
        {
            TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            HttpListener listener = new HttpListener();
            listener.Prefixes.Add("http://127.0.0.1:" + port + "/");
            listener.Start();
            return listener;
        }

        /// <summary>Runs <paramref name="call"/> against a 302 to a second listener; returns what the second was asked and with which Authorization header.</summary>
        private static (int Requests, string Authorization) RedirectedCall(Action<int> call)
        {
            HttpListener first = Listen(out int firstPort);
            HttpListener second = Listen(out int secondPort);
            int seen = 0;
            string seenAuthorization = null;

            Task firstDone = Task.Run(() =>
            {
                try
                {
                    HttpListenerContext context = first.GetContext();
                    new StreamReader(context.Request.InputStream).ReadToEnd();
                    context.Response.StatusCode = 302;
                    context.Response.RedirectLocation = "http://127.0.0.1:" + secondPort + "/elsewhere";
                    context.Response.Close();
                }
                catch (HttpListenerException) { }
            });
            Task secondDone = Task.Run(() =>
            {
                try
                {
                    HttpListenerContext context = second.GetContext();
                    Interlocked.Increment(ref seen);
                    seenAuthorization = context.Request.Headers["Authorization"];
                    new StreamReader(context.Request.InputStream).ReadToEnd();
                    context.Response.StatusCode = 200;
                    context.Response.Close();
                }
                catch (HttpListenerException) { }
            });

            try
            {
                call(firstPort);
                firstDone.Wait(3000);
                secondDone.Wait(500);
                return (seen, seenAuthorization);
            }
            finally
            {
                first.Close();
                second.Close();
            }
        }

        [Test]
        public void TheReleaseCallNeverFollowsARedirect()
        {
            var seen = RedirectedCall(port => new RegionClient(Key).DoReleaseAgentCall(1UL, UUID.Random(), "http://127.0.0.1:" + port + "/agent/x/1/"));
            Assert.That(seen.Requests, Is.EqualTo(0), "the second listener was sent a request, with Authorization: " + seen.Authorization);
        }

        [Test]
        public void TheAsyncCloseCallNeverFollowsARedirect()
        {
            var seen = RedirectedCall(port =>
            {
                SimpleRegionInfo region = new SimpleRegionInfo(1000, 1000, "127.0.0.1", (uint)port) { HttpPort = (uint)port };
                new RegionClient(Key).DoCloseAgentCallAsync(region, UUID.Random()).Wait(5000);
            });
            Assert.That(seen.Requests, Is.EqualTo(0), "the second listener was sent a request, with Authorization: " + seen.Authorization);
        }

        [Test]
        public void TheHelpersRequestCarriesTheKeyAndNeverFollowsARedirect()
        {
            var seen = RedirectedCall(port =>
            {
                HttpWebRequest request = GridKeyRequest.Create("http://127.0.0.1:" + port + "/x", Key);
                Assert.That(request.AllowAutoRedirect, Is.False);
                Assert.That(request.Headers[HttpRequestHeader.Authorization], Is.EqualTo(Util.GenerateHttpAuthorization(Key)));
                request.Method = "GET";
                request.Timeout = 3000;
                try { request.GetResponse().Dispose(); } catch (WebException) { }
            });
            Assert.That(seen.Requests, Is.EqualTo(0));
        }
    }
}
