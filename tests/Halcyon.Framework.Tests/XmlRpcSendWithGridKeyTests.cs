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
            string url = "http://127.0.0.1:" + port + "/xmlrpc/check";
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
                XmlRpcRequest request = new XmlRpcRequest("check", new ArrayList { new Hashtable { { "a", "b" } } });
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
    }
}
