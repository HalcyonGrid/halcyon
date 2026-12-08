using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Clients;
using Halcyon.Region.CoreModules.Scripting.HttpRequest;
using Halcyon.Region.CoreModules.Scripting.XMLRPC;
using LibreMetaverse;
using NUnit.Framework;
using XmlRpcCore;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Handoff brief 123 item G5: the calls a region makes to another region and to the grid services reuse their connections. A region process loads the script HTTP module, which used to add a global
    /// <c>ServicePointManager.ServerCertificateValidationCallback</c>; an <see cref="HttpWebRequest"/> made while one is set is not sent through the runtime's shared client but through one of its own, and so
    /// opened a connection (and, behind a TLS proxy tier, a handshake) for each call. The module now gives a script request its certificate check on that request alone. These tests load the module as a region
    /// does and count the connections a local listener accepts; the certificate tests run the script request against a TLS listener with a generated certificate, and pin the rule: a request that verifies
    /// accepts only a certificate the system trusts (a self-signed certificate is refused, as is one from an authority nobody trusts, and the check has no exception), and only <c>HTTP_VERIFY_CERT</c> FALSE accepts every certificate.
    /// </summary>
    [TestFixture]
    public class InterregionConnectionReuseTests
    {
        private const string Key = "a grid key";

        private HttpRequestModule _module;

        [SetUp]
        public void LoadTheScriptHttpModuleAsARegionDoes()
        {
            ServicePointManager.ServerCertificateValidationCallback = null;
            _module = new HttpRequestModule();
        }

        [TearDown]
        public void LeaveNoGlobalCallbackBehind()
        {
            ServicePointManager.ServerCertificateValidationCallback = null;
        }

        [Test]
        public void LoadingTheScriptHttpModuleSetsNoGlobalCertificateCallback()
        {
            Assert.That(ServicePointManager.ServerCertificateValidationCallback, Is.Null);
        }

        [Test]
        public async Task TwoCallsOfTheRegionClientToOneRegionShareOneConnection()
        {
            using CountingServer server = new CountingServer();
            SimpleRegionInfo region = new SimpleRegionInfo(1000, 1000, new IPEndPoint(IPAddress.Loopback, 9001), "127.0.0.1") { HttpPort = (uint)server.Port };
            RegionClient client = new RegionClient(Key);

            Assert.That(await client.DoCloseAgentCallAsync(region, UUID.Random()), Is.True);
            Assert.That(await client.DoCloseAgentCallAsync(region, UUID.Random()), Is.True);

            Assert.That(server.Served, Is.EqualTo(2));
            Assert.That(server.Connections, Is.EqualTo(1), "one connection for the two calls");
        }

        [Test]
        public void TwoInterregionXmlRpcCallsToOneRegionShareOneConnection()
        {
            using CountingServer server = new CountingServer();
            string url = "http://127.0.0.1:" + server.Port + "/";

            for (int i = 0; i < 2; i++)
            {
                XmlRpcRequest request = new XmlRpcRequest("expect_user", new ArrayList { new Hashtable { { "first", "Test" } } });
                Assert.That(request.SendWithGridKey(url, 10000, Key), Is.Not.Null);
            }

            Assert.That(server.Served, Is.EqualTo(2));
            Assert.That(server.Connections, Is.EqualTo(1), "one connection for the two calls");
        }

        [Test]
        public void TwoPlainRequestsToOneGridServiceShareOneConnection()
        {
            // What the REST client, the inventory and offline callers and the rest of the region's calls to the grid services do: an HttpWebRequest of their own.
            using CountingServer server = new CountingServer();

            for (int i = 0; i < 2; i++)
            {
                HttpWebRequest request = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + server.Port + "/grid/");
                request.Timeout = 10000;
                using HttpWebResponse response = (HttpWebResponse)request.GetResponse();
                using System.IO.StreamReader reader = new System.IO.StreamReader(response.GetResponseStream());
                reader.ReadToEnd();
            }

            Assert.That(server.Served, Is.EqualTo(2));
            Assert.That(server.Connections, Is.EqualTo(1), "one connection for the two calls");
        }

        [Test]
        public void ScriptRequestsToOneServerStillAnswerWithTheLoadedModule()
        {
            // A script request keeps what it had: its own connection and its own check; this only pins that it works with the module loaded and answers as before.
            using CountingServer server = new CountingServer();

            HttpRequestObject request = Script("http://127.0.0.1:" + server.Port + "/", verify: true);

            Assert.That(request.Status, Is.EqualTo(200));
        }

        // ---- the certificate check of a script request, as it was

        [Test]
        public void VerifyCertFalseAcceptsASelfSignedCertificate()
        {
            using TlsServer server = new TlsServer(SelfSigned());

            Assert.That(Script(server.Url, verify: false).Status, Is.EqualTo(200));
        }

        [Test]
        public void VerifyCertTrueRefusesASelfSignedCertificate()
        {
            using TlsServer server = new TlsServer(SelfSigned());

            HttpRequestObject request = Script(server.Url, verify: true);

            Assert.That(request.Status, Is.EqualTo(499), "the request fails (the 499 of an exception) and nothing is read");
            Assert.That(request.ResponseBody, Does.Not.Contain("OK"));
        }

        [Test]
        public void TheCheckOfAVerifyingRequestAcceptsOnlyWhatTheSystemFindsNoErrorWithAndOneThatDoesNotVerifyAcceptsEverything()
        {
            using CountingServer server = new CountingServer();

            HttpRequestObject verifying = Script("http://127.0.0.1:" + server.Port + "/", verify: true);
            HttpRequestObject unverified = Script("http://127.0.0.1:" + server.Port + "/", verify: false);

            RemoteCertificateValidationCallback strict = verifying.Request.ServerCertificateValidationCallback;
            Assert.That(strict(null, null, null, SslPolicyErrors.None), Is.True);
            foreach (SslPolicyErrors errors in new[] { SslPolicyErrors.RemoteCertificateChainErrors, SslPolicyErrors.RemoteCertificateNameMismatch, SslPolicyErrors.RemoteCertificateNotAvailable, SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch })
                Assert.That(strict(null, null, null, errors), Is.False, errors.ToString());

            RemoteCertificateValidationCallback acceptAll = unverified.Request.ServerCertificateValidationCallback;
            Assert.That(acceptAll(null, null, null, SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch), Is.True);
        }

        [Test]
        public void TheStrictCheckRefusesASelfSignedCertificateAndAcceptsNothingThatIsNotAnErrorFreeChain()
        {
            using X509Certificate2 certificate = SelfSigned();
            using X509Chain chain = new X509Chain();
            chain.Build(certificate);

            Assert.That(chain.ChainStatus.Select(s => s.Status), Does.Contain(X509ChainStatusFlags.UntrustedRoot), "the system does not trust it");
            Assert.That(OutsideCertificateCheck.Validate(null, certificate, chain, SslPolicyErrors.RemoteCertificateChainErrors), Is.False);
            Assert.That(OutsideCertificateCheck.Validate(null, certificate, chain, SslPolicyErrors.None), Is.True, "no error found by the system is the one thing accepted");
        }

        [Test]
        public void VerifyCertTrueRefusesACertificateFromAnAuthorityNobodyTrusts()
        {
            using TlsServer server = new TlsServer(SignedByAnUnknownAuthority());

            HttpRequestObject request = Script(server.Url, verify: true);

            Assert.That(request.Status, Is.EqualTo(499), "the request fails (the 499 of an exception) and nothing is read");
            Assert.That(request.ResponseBody, Does.Not.Contain("OK"));
        }

        [Test]
        public void VerifyCertFalseAcceptsACertificateFromAnAuthorityNobodyTrusts()
        {
            using TlsServer server = new TlsServer(SignedByAnUnknownAuthority());

            Assert.That(Script(server.Url, verify: false).Status, Is.EqualTo(200));
        }

        [Test]
        public void ARequestThatChecksItsCertificateDoesNotLeakTheChoiceToTheNextOne()
        {
            using TlsServer server = new TlsServer(SignedByAnUnknownAuthority());

            Assert.That(Script(server.Url, verify: false).Status, Is.EqualTo(200));
            Assert.That(Script(server.Url, verify: true).Status, Is.EqualTo(499));
            Assert.That(Script(server.Url, verify: false).Status, Is.EqualTo(200));
        }

        [Test]
        public void AScriptRequestKeepsItsHeadersMethodAndBody()
        {
            using CountingServer server = new CountingServer();
            HttpRequestObject request = new HttpRequestObject
            {
                Url = "http://127.0.0.1:" + server.Port + "/post",
                HttpMethod = "POST",
                HttpMIMEType = "application/json",
                OutboundBody = "{\"a\":1}",
                ResponseHeaders = new Dictionary<string, string> { ["X-Thing"] = "1" },
                HttpTimeout = 10000,
            };

            request.SendRequest();

            Assert.That(request.Status, Is.EqualTo(200));
            Assert.That(server.LastRequest, Does.StartWith("POST /post HTTP/1.1"));
            Assert.That(server.LastRequest, Does.Contain("X-Thing: 1"));
            Assert.That(server.LastRequest, Does.Contain("Content-Type: application/json"));
        }

        [Test]
        public void ARequestThatDoesNotVerifyTheCertificateStillSendsTheHeaderItAlwaysSent()
        {
            // The module marked such a request with this header for its global callback to read; the header went to the script's server, and still does (no change on the wire).
            using CountingServer server = new CountingServer();

            Script("http://127.0.0.1:" + server.Port + "/", verify: false);

            Assert.That(server.LastRequest, Does.Contain("NoVerifyCert: true"));
        }

        [Test]
        public void AScriptRequestIsStillMadeThroughTheConfiguredProxy()
        {
            using CountingServer proxy = new CountingServer();
            HttpRequestObject request = new HttpRequestObject
            {
                Url = "http://example.invalid/via-the-proxy",
                ResponseHeaders = new Dictionary<string, string>(),
                HttpTimeout = 10000,
                proxyurl = "http://127.0.0.1:" + proxy.Port,
            };

            request.SendRequest();

            Assert.That(request.Status, Is.EqualTo(200));
            Assert.That(proxy.LastRequest, Does.StartWith("GET http://example.invalid/via-the-proxy HTTP/1.1"));
        }

        // ---- what is not between Halcyon processes keeps its old path: an XML-RPC call to a URL a script or an operator chose

        [Test]
        public void ASendRemoteDataCallToASelfSignedServerIsRefused()
        {
            using TlsServer server = new TlsServer(SelfSigned(), RemoteDataAnswer);
            SendRemoteDataRequest request = new SendRemoteDataRequest(1, UUID.Random(), "a-method", server.Url, 5, "ping");

            request.SendRequest();

            Assert.That(request.Sdata, Is.Not.EqualTo("pong"), "the text of a refused certificate, not the answer of the server");
            Assert.That(request.Idata, Is.Not.EqualTo(7));
        }

        [Test]
        public void AnOutsideXmlRpcCallRefusesASelfSignedCertificateAndOneFromAnUnknownAuthority()
        {
            using (TlsServer self = new TlsServer(SelfSigned()))
                Assert.Throws<WebException>(() => new XmlRpcRequest("m", new ArrayList()).SendOutside(self.Url, 10000));
            using (TlsServer unknown = new TlsServer(SignedByAnUnknownAuthority()))
                Assert.Throws<WebException>(() => new XmlRpcRequest("m", new ArrayList()).SendOutside(unknown.Url, 10000));
        }

        [Test]
        public void AnOutsideXmlRpcCallUsesTheDefaultProxyAndACallBetweenProcessesDoesNot()
        {
            using CountingServer proxy = new CountingServer();
            IWebProxy before = WebRequest.DefaultWebProxy;
            WebRequest.DefaultWebProxy = new WebProxy("http://127.0.0.1:" + proxy.Port);
            try
            {
                new XmlRpcRequest("m", new ArrayList()).SendOutside("http://outside.invalid/RPC2", 10000);
                Assert.That(proxy.LastRequest, Does.StartWith("POST http://outside.invalid/RPC2 HTTP/1.1"));

                Assert.Throws<WebException>(() => new XmlRpcRequest("m", new ArrayList()).Send("http://inside.invalid/RPC2", 3000));
                Assert.That(proxy.Served, Is.EqualTo(1), "the second call was not sent to the proxy");
            }
            finally
            {
                WebRequest.DefaultWebProxy = before;
            }
        }

        private static HttpRequestObject Script(string url, bool verify)
        {
            HttpRequestObject request = new HttpRequestObject
            {
                Url = url,
                HttpVerifyCert = verify,
                ResponseHeaders = new Dictionary<string, string>(),
                HttpTimeout = 10000,
            };
            request.SendRequest();
            return request;
        }

        private static X509Certificate2 SelfSigned()
        {
            using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            CertificateRequest request = new CertificateRequest("CN=a self-signed test server", key, HashAlgorithmName.SHA256);
            using X509Certificate2 made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null);
        }

        private static X509Certificate2 SignedByAnUnknownAuthority()
        {
            using ECDsa authorityKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            CertificateRequest authorityRequest = new CertificateRequest("CN=an authority nobody trusts", authorityKey, HashAlgorithmName.SHA256);
            authorityRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            using X509Certificate2 authority = authorityRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));

            using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            CertificateRequest request = new CertificateRequest("CN=127.0.0.1", key, HashAlgorithmName.SHA256);
            byte[] serial = new byte[8];
            RandomNumberGenerator.Fill(serial);
            serial[0] &= 0x7F;
            using X509Certificate2 signed = request.Create(authority, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddHours(12), serial);
            using X509Certificate2 withKey = signed.CopyWithPrivateKey(key);
            return X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pfx), null);
        }

        private const string XmlRpcAnswer = "<?xml version=\"1.0\"?><methodResponse><params><param><value><string>OK</string></value></param></params></methodResponse>";

        private const string RemoteDataAnswer = "<?xml version=\"1.0\"?><methodResponse><params><param><value><struct><member><name>StringValue</name><value><string>pong</string></value></member><member><name>IntValue</name><value><string>7</string></value></member></struct></value></param></params></methodResponse>";

        private static byte[] Answer(string xml = XmlRpcAnswer)
        {
            return Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/xml\r\nContent-Length: " + xml.Length + "\r\n\r\n" + xml);
        }

        /// <summary>Reads requests off a stream one after another, as a keep-alive server does, and answers each with <see cref="Answer"/>.</summary>
        private static async Task ServeAsync(System.IO.Stream stream, Action<string> served, string xml = XmlRpcAnswer)
        {
            byte[] buffer = new byte[8192];
            string seen = "";
            while (true)
            {
                int read;
                try { read = await stream.ReadAsync(buffer); } catch (Exception) { return; }
                if (read == 0)
                    return;
                seen += Encoding.ASCII.GetString(buffer, 0, read);
                int end = seen.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                if (end < 0)
                    continue;
                int length = 0;
                foreach (string line in seen.Substring(0, end).Split("\r\n"))
                    if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                        length = int.Parse(line.Substring(15).Trim());
                if (seen.Length - (end + 4) < length)
                    continue;
                string request = seen.Substring(0, end);
                seen = seen.Substring(end + 4 + length);
                served(request);
                try { await stream.WriteAsync(Answer(xml)); } catch (Exception) { return; }
            }
        }

        private sealed class CountingServer : IDisposable
        {
            private readonly TcpListener _listener = new TcpListener(IPAddress.Loopback, 0);
            private int _connections;
            private int _served;

            public CountingServer()
            {
                _listener.Start();
                Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                _ = Task.Run(AcceptAsync);
            }

            public int Port { get; }

            public int Connections => Volatile.Read(ref _connections);

            public int Served => Volatile.Read(ref _served);

            public string LastRequest { get; private set; }

            private async Task AcceptAsync()
            {
                while (true)
                {
                    TcpClient accepted;
                    try { accepted = await _listener.AcceptTcpClientAsync(); } catch (Exception) { return; }
                    Interlocked.Increment(ref _connections);
                    _ = Task.Run(async () =>
                    {
                        using (accepted)
                        using (NetworkStream stream = accepted.GetStream())
                            await ServeAsync(stream, request =>
                            {
                                LastRequest = request;
                                Interlocked.Increment(ref _served);
                            });
                    });
                }
            }

            public void Dispose()
            {
                _listener.Stop();
            }
        }

        private sealed class TlsServer : IDisposable
        {
            private readonly TcpListener _listener = new TcpListener(IPAddress.Loopback, 0);
            private readonly X509Certificate2 _certificate;

            private readonly string _xml;

            public TlsServer(X509Certificate2 certificate, string xml = XmlRpcAnswer)
            {
                _certificate = certificate;
                _xml = xml;
                _listener.Start();
                Url = "https://127.0.0.1:" + ((IPEndPoint)_listener.LocalEndpoint).Port + "/";
                _ = Task.Run(AcceptAsync);
            }

            public string Url { get; }

            private async Task AcceptAsync()
            {
                while (true)
                {
                    TcpClient accepted;
                    try { accepted = await _listener.AcceptTcpClientAsync(); } catch (Exception) { return; }
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            using (accepted)
                            using (SslStream tls = new SslStream(accepted.GetStream(), false))
                            {
                                await tls.AuthenticateAsServerAsync(_certificate);
                                await ServeAsync(tls, _ => { }, _xml);
                            }
                        }
                        catch (Exception)
                        {
                            // a client that refuses the certificate ends the handshake here: that is the test's point
                        }
                    });
                }
            }

            public void Dispose()
            {
                _listener.Stop();
                _certificate.Dispose();
            }
        }
    }
}
