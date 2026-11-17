using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Tasks;
using Halcyon.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Halcyon.AdminApi.Auth;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// The listener: the error shape for every failure, the headers on every answer, the body limits, CORS, TLS, and
    /// start-up errors. A test route group stands in for the real ones.
    /// </summary>
    [TestFixture]
    public sealed class ListenerTests
    {
        private const string Secret = "do-not-show-this-0a1b2c";

        public sealed record EchoRequest(string Text);

        private static AdminApiRouteGroup TestGroup()
        {
            return new AdminApiRouteGroup("console", group =>
            {
                // A listener test, not an access test: the routes take no token (every group route must say what it takes).
                group.AllowWithoutToken();
                group.MapGet("/ok", () => TypedResults.Ok(new ApiHealth("fine")));
                group.MapGet("/throw", new Func<Ok<ApiHealth>>(() => throw new InvalidOperationException("failed with " + Secret)));
                group.MapPost("/echo", (EchoRequest request) => TypedResults.Ok(request));
                group.MapGet("/status/{code:int}", (int code) => Results.StatusCode(code));
            });
        }

        private string m_directory;

        [SetUp]
        public void MakeDirectory()
        {
            m_directory = Path.Combine(TestContext.CurrentContext.WorkDirectory, "AdminApiListener-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_directory);
        }

        [TearDown]
        public void RemoveDirectory()
        {
            Directory.Delete(m_directory, true);
        }

        [Test]
        public async Task ARouteOfAGroupAnswersUnderV1()
        {
            using ApiServerFixture api = new ApiServerFixture(groups: new[] { TestGroup() });

            using HttpResponseMessage response = await api.Http.GetAsync("/v1/console/ok");

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(response.Content.Headers.ContentType.MediaType, Is.EqualTo("application/json"));
            Assert.That(await response.Content.ReadAsStringAsync(), Is.EqualTo("{\"status\":\"fine\"}"));
            Assert.That(api.Server.RouteGroups, Is.EqualTo(new[] { "console" }));
        }

        [Test]
        public async Task AnUnknownRouteIsNotFoundInTheErrorShape()
        {
            using ApiServerFixture api = new ApiServerFixture();

            foreach (string path in new[] { "/", "/v1", "/v1/nothing", "/StartSession/", "/xmlrpc/RemoteAdmin" })
            {
                using HttpResponseMessage response = await api.Http.GetAsync(path);

                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), path);
                Assert.That(response.Content.Headers.ContentType.MediaType, Is.EqualTo("application/json"), path);
                Assert.That((await ApiServerFixture.ReadError(response)).Error, Is.EqualTo("not_found"), path);
            }
        }

        [Test]
        public async Task AWrongMethodIsRefusedInTheErrorShape()
        {
            using ApiServerFixture api = new ApiServerFixture(groups: new[] { TestGroup() });

            using HttpResponseMessage response = await api.Http.DeleteAsync("/v1/console/ok");

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.MethodNotAllowed));
            Assert.That((await ApiServerFixture.ReadError(response)).Error, Is.EqualTo("method_not_allowed"));
        }

        [Test]
        public async Task AnExceptionIsA500ThatShowsNothingOfIt()
        {
            using ApiServerFixture api = new ApiServerFixture(groups: new[] { TestGroup() });

            using HttpResponseMessage response = await api.Http.GetAsync("/v1/console/throw");
            string body = await response.Content.ReadAsStringAsync();

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.InternalServerError));
            Assert.That(body, Does.Not.Contain(Secret));
            Assert.That(body, Does.Not.Contain("InvalidOperationException"));
            Assert.That((await ApiServerFixture.ReadError(response)).Error, Is.EqualTo("internal_error"));
        }

        [TestCase(401, "unauthorized")]
        [TestCase(403, "forbidden")]
        [TestCase(429, "too_many_requests")]
        [TestCase(503, "unavailable")]
        public async Task AStatusWithoutABodyGetsTheErrorShape(int status, string code)
        {
            using ApiServerFixture api = new ApiServerFixture(groups: new[] { TestGroup() });

            using HttpResponseMessage response = await api.Http.GetAsync("/v1/console/status/" + status);

            Assert.That((int)response.StatusCode, Is.EqualTo(status));
            Assert.That((await ApiServerFixture.ReadError(response)).Error, Is.EqualTo(code));
        }

        [Test]
        public async Task AJsonBodyIsRead()
        {
            using ApiServerFixture api = new ApiServerFixture(groups: new[] { TestGroup() });

            using HttpResponseMessage response = await api.Http.PostAsync("/v1/console/echo", Json("{\"text\":\"hello\"}"));

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await response.Content.ReadAsStringAsync(), Is.EqualTo("{\"text\":\"hello\"}"));
        }

        [TestCase("{\"text\":", TestName = "BrokenJsonIsABadRequest")]
        [TestCase("{\"text\":\"hello\",\"scopes\":[\"tokens:admin\"]}", TestName = "AnUnknownFieldIsABadRequest")]
        [TestCase("[]", TestName = "TheWrongJsonTypeIsABadRequest")]
        public async Task ABadBodyIsABadRequest(string body)
        {
            using ApiServerFixture api = new ApiServerFixture(groups: new[] { TestGroup() });

            using HttpResponseMessage response = await api.Http.PostAsync("/v1/console/echo", Json(body));

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await ApiServerFixture.ReadError(response)).Error, Is.EqualTo("bad_request"));
        }

        [Test]
        public async Task ABodyThatIsNotJsonIsRefused()
        {
            using ApiServerFixture api = new ApiServerFixture(groups: new[] { TestGroup() });

            using HttpResponseMessage response = await api.Http.PostAsync("/v1/console/echo", new StringContent("text=hello", Encoding.UTF8, "application/x-www-form-urlencoded"));

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.UnsupportedMediaType));
            Assert.That((await ApiServerFixture.ReadError(response)).Error, Is.EqualTo("unsupported_media_type"));
        }

        [Test]
        public async Task ABodyOverTheLimitIsRefused()
        {
            using ApiServerFixture api = new ApiServerFixture(groups: new[] { TestGroup() });
            string text = new string('a', (int)AdminApiServer.MaxRequestBodyBytes + 1);

            using HttpResponseMessage response = await api.Http.PostAsync("/v1/console/echo", Json("{\"text\":\"" + text + "\"}"));

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.RequestEntityTooLarge));
            Assert.That((await ApiServerFixture.ReadError(response)).Error, Is.EqualTo("payload_too_large"));
        }

        [Test]
        public async Task NoAnswerMayBeCached()
        {
            using ApiServerFixture api = new ApiServerFixture(groups: new[] { TestGroup() });

            foreach (string path in new[] { "/v1/console/ok", "/v1/nothing", "/v1/console/throw" })
            {
                using HttpResponseMessage response = await api.Http.GetAsync(path);

                Assert.That(response.Headers.CacheControl?.NoStore, Is.True, path);
                Assert.That(response.Headers.GetValues("X-Content-Type-Options"), Is.EqualTo(new[] { "nosniff" }), path);
                Assert.That(response.Headers.Contains("Server"), Is.False, path);
            }
        }

        [Test]
        public async Task CorsAnswersOnlyAnAllowedOrigin()
        {
            using ApiServerFixture api = new ApiServerFixture(s => s.AllowedOrigins = new[] { "https://admin.example.org" }, new[] { TestGroup() });

            using (HttpResponseMessage allowed = await Preflight(api, "https://admin.example.org"))
            {
                Assert.That(allowed.Headers.GetValues("Access-Control-Allow-Origin"), Is.EqualTo(new[] { "https://admin.example.org" }));
                Assert.That(allowed.Headers.Contains("Access-Control-Allow-Credentials"), Is.False);
            }

            using (HttpResponseMessage other = await Preflight(api, "https://evil.example.com"))
                Assert.That(other.Headers.Contains("Access-Control-Allow-Origin"), Is.False);

            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, "/v1/console/ok"))
            {
                request.Headers.Add("Origin", "https://evil.example.com");
                using HttpResponseMessage response = await api.Http.SendAsync(request);
                Assert.That(response.Headers.Contains("Access-Control-Allow-Origin"), Is.False);
            }

            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, "/v1/console/ok"))
            {
                request.Headers.Add("Origin", "https://admin.example.org");
                using HttpResponseMessage response = await api.Http.SendAsync(request);
                Assert.That(response.Headers.GetValues("Access-Control-Allow-Origin"), Is.EqualTo(new[] { "https://admin.example.org" }));
            }
        }

        [Test]
        public async Task WithNoOriginsConfiguredNoOriginIsAllowed()
        {
            using ApiServerFixture api = new ApiServerFixture(groups: new[] { TestGroup() });

            using HttpResponseMessage response = await Preflight(api, "https://admin.example.org");

            Assert.That(response.Headers.Contains("Access-Control-Allow-Origin"), Is.False);
        }

        private static async Task<HttpResponseMessage> Preflight(ApiServerFixture api, string origin)
        {
            using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Options, "/v1/console/echo");
            request.Headers.Add("Origin", origin);
            request.Headers.Add("Access-Control-Request-Method", "POST");
            request.Headers.Add("Access-Control-Request-Headers", "authorization,content-type");
            return await api.Http.SendAsync(request);
        }

        [TestCase(true, TestName = "TlsWithTheKeyInItsOwnFile")]
        [TestCase(false, TestName = "TlsWithTheKeyInTheCertificateFile")]
        public async Task TlsIsOnWhenACertificateIsConfigured(bool separateKey)
        {
            await TlsIsOn(separateKey);
        }

        [Test]
        public async Task TheLoginWorksOverTlsAndAnswersAPreflightOnlyForAnAllowedOrigin()
        {
            // Brief 10 stage 3 item 5: TLS on when configured, CORS only for the allowed origins, on the auth routes themselves.
            (string certificatePath, string keyPath, string thumbprint) = WriteSelfSignedCertificate(true);
            HttpClientHandler handler = new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = (message, certificate, chain, errors) => certificate.Thumbprint == thumbprint,
            };
            TestAccounts accounts = new TestAccounts();
            accounts.Grant(accounts.Add("Grid", "Owner", AuthFixture.Password, 0), Scopes.AuthLogin);
            AdminLogin login = new AdminLogin(accounts.Accounts(), new AdminApiSettings());

            using ApiServerFixture api = new ApiServerFixture(s =>
            {
                s.TlsCertificate = certificatePath;
                s.TlsKey = keyPath;
                s.AllowedOrigins = new[] { "https://admin.example.org" };
            }, new[] { AuthRoutes.Group(login) }, handler);

            Assert.That(api.BaseAddress.Scheme, Is.EqualTo("https"));
            using (HttpResponseMessage response = await api.Http.PostAsync("/v1/auth/login",
                Json("{\"name\":\"Grid Owner\",\"password\":\"" + AuthFixture.Password + "\"}")))
            {
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            }

            foreach ((string origin, bool allowed) in new[] { ("https://admin.example.org", true), ("https://elsewhere.example.org", false) })
            {
                using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Options, "/v1/auth/login");
                request.Headers.Add("Origin", origin);
                request.Headers.Add("Access-Control-Request-Method", "POST");
                request.Headers.Add("Access-Control-Request-Headers", "content-type");
                using HttpResponseMessage preflight = await api.Http.SendAsync(request);
                Assert.That(preflight.Headers.Contains("Access-Control-Allow-Origin"), Is.EqualTo(allowed), origin);
                Assert.That(preflight.Headers.Contains("Access-Control-Allow-Credentials"), Is.False, "bearer tokens, never cookies");
            }
        }

        private async Task TlsIsOn(bool separateKey)
        {
            (string certificatePath, string keyPath, string thumbprint) = WriteSelfSignedCertificate(separateKey);
            HttpClientHandler handler = new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = (message, certificate, chain, errors) => certificate.Thumbprint == thumbprint,
            };

            using ApiServerFixture api = new ApiServerFixture(s =>
            {
                s.TlsCertificate = certificatePath;
                s.TlsKey = keyPath;
            }, new[] { TestGroup() }, handler);

            Assert.That(api.BaseAddress.Scheme, Is.EqualTo("https"));

            using (HttpResponseMessage response = await api.Http.GetAsync("/v1/console/ok"))
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));

            // Plain HTTP to the same port gets no answer from the API.
            using HttpClient plain = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            Uri insecure = new UriBuilder(api.BaseAddress) { Scheme = "http" }.Uri;
            try
            {
                using HttpResponseMessage response = await plain.GetAsync(new Uri(insecure, "/v1/console/ok"));
                Assert.That(response.StatusCode, Is.Not.EqualTo(HttpStatusCode.OK));
            }
            catch (HttpRequestException)
            {
                // The connection was closed: also a refusal.
            }
        }

        [Test]
        public void ACertificateThatIsNotPemIsAStartUpError()
        {
            string path = Path.Combine(m_directory, "broken.crt");
            File.WriteAllText(path, "-----BEGIN CERTIFICATE-----\n" + Secret + "\n-----END CERTIFICATE-----\n");

            ConfigException error = Assert.Throws<ConfigException>(() => new ApiServerFixture(s => s.TlsCertificate = path));

            Assert.That(error.Message, Does.Contain(path));
            Assert.That(error.Message, Does.Not.Contain(Secret));
        }

        [Test]
        public void ACertificateWithoutItsKeyIsAStartUpError()
        {
            (string certificatePath, string keyPath, string thumbprint) = WriteSelfSignedCertificate(true);

            ConfigException error = Assert.Throws<ConfigException>(() => new ApiServerFixture(s => s.TlsCertificate = certificatePath));

            Assert.That(error.Message, Does.Contain(certificatePath));
        }

        [Test]
        public void SettingsWithAProblemAreRefused()
        {
            Assert.Throws<ConfigException>(() => new AdminApiServer(new AdminApiSettings { Listen = "nowhere" }, null));
        }

        [Test]
        public void AnAddressInUseIsAStartUpErrorThatSaysWhatToChange()
        {
            TcpListener taken = new TcpListener(IPAddress.Loopback, 0);
            taken.Start();
            try
            {
                int port = ((IPEndPoint)taken.LocalEndpoint).Port;
                using AdminApiServer server = new AdminApiServer(new AdminApiSettings { Enabled = true, Listen = "127.0.0.1:" + port }, null);

                ConfigException error = Assert.Throws<ConfigException>(() => server.Start());
                Assert.That(error.Message, Does.Contain("127.0.0.1:" + port));
                Assert.That(error.Message, Does.Contain("HALCYON__ADMINAPI__LISTEN"));
            }
            finally
            {
                taken.Stop();
            }
        }

        [Test]
        public void ARouteGroupMustBeOneTheApiDefines()
        {
            Assert.Throws<ArgumentException>(() => new AdminApiRouteGroup("remote-admin", group => { }));
        }

        [Test]
        public void ARouteGroupCannotBeGivenTwice()
        {
            Assert.Throws<ArgumentException>(() => new AdminApiServer(new AdminApiSettings { Listen = "127.0.0.1:0" }, new[] { TestGroup(), TestGroup() }));
        }

        private static StringContent Json(string body)
        {
            return new StringContent(body, Encoding.UTF8, "application/json");
        }

        /// <returns>The certificate file, the key file (null when the key is in the certificate file) and the thumbprint.</returns>
        private (string Certificate, string Key, string Thumbprint) WriteSelfSignedCertificate(bool separateKey)
        {
            using RSA rsa = RSA.Create(2048);
            CertificateRequest request = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            SubjectAlternativeNameBuilder names = new SubjectAlternativeNameBuilder();
            names.AddIpAddress(IPAddress.Loopback);
            names.AddDnsName("localhost");
            request.CertificateExtensions.Add(names.Build());

            using X509Certificate2 certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            string certificatePem = certificate.ExportCertificatePem();
            string keyPem = rsa.ExportPkcs8PrivateKeyPem();

            string certificatePath = Path.Combine(m_directory, "api.crt");
            if (separateKey)
            {
                string keyPath = Path.Combine(m_directory, "api.key");
                File.WriteAllText(certificatePath, certificatePem);
                File.WriteAllText(keyPath, keyPem);
                return (certificatePath, keyPath, certificate.Thumbprint);
            }

            File.WriteAllText(certificatePath, certificatePem + "\n" + keyPem);
            return (certificatePath, null, certificate.Thumbprint);
        }
    }
}
