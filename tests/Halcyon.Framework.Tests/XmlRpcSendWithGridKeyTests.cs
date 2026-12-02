using System.Collections;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using NUnit.Framework;
using XmlRpcCore;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// Handoff brief 64 stage a: <see cref="XmlRpcWire.SendWithGridKey"/> is how every region, the user server and the bridge's equivalent call another region's guarded XML-RPC method. A fake receiver records
    /// the <c>Authorization</c> header: with a key it is exactly <c>Basic base64(key:key)</c>, and with none it is absent, so a sender cannot send a header by accident.
    /// </summary>
    [TestFixture]
    public class XmlRpcSendWithGridKeyTests
    {
        private static string Call(string key, bool useKey)
        {
            TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            HttpListener listener = new HttpListener();
            string url = "http://127.0.0.1:" + port + "/xmlrpc/land_data";
            listener.Prefixes.Add("http://127.0.0.1:" + port + "/");
            listener.Start();
            string seen = "<unset>";
            Task done = Task.Run(() =>
            {
                HttpListenerContext context = listener.GetContext();
                seen = context.Request.Headers["Authorization"] ?? "<none>";
                new StreamReader(context.Request.InputStream).ReadToEnd();
                byte[] answer = XmlRpcWire.SerializeToUtf8(new XmlRpcResponse { Value = new Hashtable { { "ok", "yes" } } });
                context.Response.ContentLength64 = answer.Length;
                context.Response.OutputStream.Write(answer, 0, answer.Length);
                context.Response.Close();
            });

            try
            {
                XmlRpcRequest request = new XmlRpcRequest("land_data", new ArrayList { new Hashtable { { "a", "b" } } });
                XmlRpcResponse response = useKey ? request.SendWithGridKey(url, 5000, key) : request.Send(url, 5000);
                Assert.That(response.IsFault, Is.False);
                done.Wait(5000);
                return seen;
            }
            finally
            {
                listener.Close();
            }
        }

        [Test]
        public void AKeyedCallCarriesBasicBase64OfKeyColonKey()
        {
            Assert.That(Call("a-real-grid-key", true), Is.EqualTo(Util.GenerateHttpAuthorization("a-real-grid-key")));
        }

        [TestCase(null)]
        [TestCase("")]
        public void ACallWithNoKeySendsNoHeader(string key)
        {
            Assert.That(Call(key, true), Is.EqualTo("<none>"));
        }

        [Test]
        public void ThePlainSendIsUnchangedAndCarriesNoHeader()
        {
            Assert.That(Call(null, false), Is.EqualTo("<none>"));
        }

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

        /// <summary>A first listener answers 302 to a second; returns what the second one was asked (0 requests is what a sender that never follows a redirect leaves).</summary>
        private static int RequestsTheSecondListenerSawAfterARedirect(bool withKey)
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
                    System.Threading.Interlocked.Increment(ref seen);
                    seenAuthorization = context.Request.Headers["Authorization"];
                    new StreamReader(context.Request.InputStream).ReadToEnd();
                    byte[] answer = XmlRpcWire.SerializeToUtf8(new XmlRpcResponse { Value = new Hashtable { { "ok", "yes" } } });
                    context.Response.ContentLength64 = answer.Length;
                    context.Response.OutputStream.Write(answer, 0, answer.Length);
                    context.Response.Close();
                }
                catch (HttpListenerException) { }
            });

            try
            {
                XmlRpcRequest request = new XmlRpcRequest("land_data", new ArrayList { new Hashtable { { "a", "b" } } });
                string url = "http://127.0.0.1:" + firstPort + "/xmlrpc/land_data";
                try
                {
                    if (withKey)
                        request.SendWithGridKey(url, 3000, "a-real-grid-key");
                    else
                        request.Send(url, 3000);
                }
                catch (System.Exception)
                {
                    // A redirect is not an answer: the call fails, which is the point.
                }

                firstDone.Wait(3000);
                secondDone.Wait(500);
                return seen;
            }
            finally
            {
                first.Close();
                second.Close();
            }
        }

        [Test]
        public void ACallWithTheGridKeyNeverFollowsARedirectToAnotherListener()
        {
            Assert.That(RequestsTheSecondListenerSawAfterARedirect(true), Is.EqualTo(0));
        }

        [Test]
        public void ThePlainSendNeverFollowsARedirectEither()
        {
            Assert.That(RequestsTheSecondListenerSawAfterARedirect(false), Is.EqualTo(0));
        }
    }
}
