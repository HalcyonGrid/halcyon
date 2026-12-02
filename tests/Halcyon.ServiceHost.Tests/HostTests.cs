using System;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using Halcyon.AdminApi;
using Halcyon.Configuration;
using Halcyon.IntegrationTests;
using Halcyon.Framework.Health;
using Halcyon.ServiceHost.Tests.Contract;
using log4net.Core;
using NUnit.Framework;

namespace Halcyon.ServiceHost.Tests
{
    /// <summary>
    /// The host with a trivial service in process on a free port (brief 37 stage 1 item 1): the health contract, a start-up check that
    /// holds readiness back, the admin API hook, and the unhandled-error answer.
    /// </summary>
    [TestFixture]
    public class HostTests
    {
        private static HttpClient NewClient(string token = null)
        {
            HttpClient client = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(15) };
            if (token != null)
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return client;
        }

        // (a) the health contract

        [Test]
        public async Task TheHealthEndpointsAreTheContractAndTheServiceKeepsAnsweringAfterReadinessGoes()
        {
            using (ServiceApp app = TestService.Start())
            {
                string url = TestService.BaseUrl(app);
                await HealthContract.Assert(url, app.Health.BeginShutdown, url + "/test/ok", TestSettings.GoodToken);
            }
        }

        [Test]
        public async Task AStartUpCheckTheServiceAddedHoldsStartUpAndReadinessBackUntilItIsSet()
        {
            HealthFlag ready = null;
            using (ServiceApp app = TestService.Start(builder => ready = builder.AddStartupCheck("the service's own start-up work")))
            {
                string url = TestService.BaseUrl(app);

                await HealthContract.AssertUnhealthy(url, "/health/startup");
                await HealthContract.AssertUnhealthy(url, "/health/ready");
                using (HttpClient client = NewClient())
                using (HttpResponseMessage live = await client.GetAsync(url + "/health/live"))
                    Assert.That((int)live.StatusCode, Is.EqualTo(200), "liveness does not wait for start-up");

                ready.Set();
                await HealthContract.AssertServing(url);

                // Latched: once started it stays started.
                ready.Clear();
                using (HttpClient client = NewClient())
                using (HttpResponseMessage startup = await client.GetAsync(url + "/health/startup"))
                    Assert.That((int)startup.StatusCode, Is.EqualTo(200));
            }
        }

        // plain HTTP

        [TestCase("*")]
        [TestCase("0.0.0.0")]
        [TestCase("::")]
        public void ListeningOnEveryAddressWithoutTlsIsOneWarningThatNamesTheRemedies(string address)
        {
            using (LogCapture log = new LogCapture())
            using (TestService.Start(adjust: settings => settings.ListenAddress = address))
            {
                string[] warnings = log.Lines(Level.Warn).Where(w => w.Contains("TLS")).ToArray();

                Assert.That(warnings, Has.Length.EqualTo(1), log.Text());
                Assert.That(warnings[0], Does.Contain("without TLS").And.Contain("in the clear"));
                Assert.That(warnings[0], Does.Contain("TLS-terminating proxy").And.Contain("private network").And.Contain("127.0.0.1"));
                Assert.That(warnings[0], Does.Not.Contain(TestSettings.GoodToken));
            }
        }

        [TestCase("127.0.0.1")]
        [TestCase("::1")]
        [TestCase("localhost")]
        public void ListeningOnLoopbackIsNotWarnedAbout(string address)
        {
            using (LogCapture log = new LogCapture())
            using (TestService.Start(adjust: settings => settings.ListenAddress = address))
            {
                Assert.That(log.Text(), Does.Not.Contain("TLS"));
            }
        }

        [Test]
        public void ThePlainHttpWarningNamesTheSettingThatSilencesIt()
        {
            using (LogCapture log = new LogCapture())
            using (TestService.Start(adjust: settings => settings.ListenAddress = "*"))
            {
                string warning = log.Lines(Level.Warn).Single(w => w.Contains("TLS"));

                Assert.That(warning, Does.Contain("behind_tls_proxy"), "the operator who has a proxy or a private network is told how to say so");
                Assert.That(warning, Does.Contain("[" + TestSettings.SectionName + "]"));
            }
        }

        [TestCase("*")]
        [TestCase("0.0.0.0")]
        public void SayingATlsProxyOrAPrivateNetworkFrontsTheServiceSilencesThePlainHttpWarning(string address)
        {
            using (LogCapture log = new LogCapture())
            using (TestService.Start(adjust: settings => { settings.ListenAddress = address; settings.BehindTlsProxy = true; }))
            {
                Assert.That(log.Lines(Level.Warn).Where(w => w.Contains("TLS")), Is.Empty, log.Text());
                Assert.That(log.Lines(Level.Info).Count(l => l.Contains("behind_tls_proxy")), Is.EqualTo(1),
                    "the acknowledgement is recorded once, so a log reader sees it was a decision and not an oversight");
            }
        }

        [Test]
        public void BehindTlsProxyIsOffByDefaultAndReadStrictlyFromItsKey()
        {
            Assert.That(new TestSettings().BehindTlsProxy, Is.False, "the warning is on unless the operator says otherwise");

            ConfigSource source = new ConfigSource();
            IConfig config = source.AddConfig(TestSettings.SectionName);
            config.Set("behind_tls_proxy", "true");
            TestSettings on = new TestSettings();
            on.ReadFrom(source);
            Assert.That(on.BehindTlsProxy, Is.True);
            Assert.That(on.Problems(), Is.Empty);

            config.Set("behind_tls_proxy", "yes please");
            TestSettings typo = new TestSettings();
            typo.ReadFrom(source);
            Assert.That(typo.Problems().Single(), Does.Contain("behind_tls_proxy").And.Contain("true or false"));
        }

        // (e) the admin API hook

        [Test]
        public void TheAdminApiIsOffUnlessTheEnvironmentEnablesIt()
        {
            // The hook reads the environment and nothing else (a shared Halcyon.toml must not start a second listener, as for the grid servers).
            using (ServiceApp off = TestService.Start(builder => builder.AdminApi(Array.Empty<AdminApiRouteGroup>(), new EnvironmentConfigSource(TestService.NoEnvironment()))))
            {
                Assert.That(off.AdminApiServer, Is.Null, "no HALCYON__ADMINAPI__ENABLED: no second listener");
            }
        }

        [Test]
        public async Task TheAdminApiListensWhenTheEnvironmentEnablesItReportsDownWhileDrainingAndStopsWithTheHost()
        {
            int port = ChildProcess.FreeTcpPort();
            System.Collections.Hashtable environment = new System.Collections.Hashtable
            {
                { "HALCYON__ADMINAPI__ENABLED", "true" },
                { "HALCYON__ADMINAPI__LISTEN", "127.0.0.1:" + port },
            };

            ServiceApp app = TestService.Start(builder => builder.AdminApi(Array.Empty<AdminApiRouteGroup>(), new EnvironmentConfigSource(environment)));
            try
            {
                Assert.That(app.AdminApiServer, Is.Not.Null);

                using (HttpClient client = NewClient())
                {
                    using (HttpResponseMessage up = await client.GetAsync("http://127.0.0.1:" + port + "/v1/health"))
                        Assert.That((int)up.StatusCode, Is.EqualTo(200), "an empty route list still serves /v1/health (H6)");

                    app.Health.BeginShutdown();
                    using (HttpResponseMessage draining = await client.GetAsync("http://127.0.0.1:" + port + "/v1/health"))
                        Assert.That((int)draining.StatusCode, Is.EqualTo(503), "the admin API reports down while the host drains");
                    using (HttpResponseMessage service = await client.SendAsync(Authorized(TestService.BaseUrl(app) + "/test/ok")))
                        Assert.That((int)service.StatusCode, Is.EqualTo(200), "the service still answers in the drain");

                    app.Stop();
                    await Assert.ThrowsAsync<HttpRequestException>(async () => await client.GetAsync("http://127.0.0.1:" + port + "/v1/health"), "the admin API is stopped with the host");
                }
            }
            finally
            {
                app.Dispose();
            }
        }

        private static HttpRequestMessage Authorized(string url)
        {
            HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestSettings.GoodToken);
            return request;
        }

        // (f) the unhandled-error middleware

        [Test]
        public async Task AnUnhandledErrorAnswersAFixed500AndTheLogHoldsTheRouteTemplateNotThePathOrTheExceptionText()
        {
            using (LogCapture log = new LogCapture())
            using (ServiceApp app = TestService.Start())
            using (HttpClient client = NewClient(TestSettings.GoodToken))
            {
                using (HttpResponseMessage failed = await client.GetAsync(TestService.BaseUrl(app) + "/test/items/agent-0000-secret-id"))
                {
                    Assert.That((int)failed.StatusCode, Is.EqualTo(500));
                    Assert.That(failed.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/json"));
                    Assert.That(await failed.Content.ReadAsStringAsync(), Is.EqualTo("{\"error\":\"internal_error\"}"));
                }

                string text = log.Text();
                Assert.That(log.Lines(Level.Error), Has.Count.EqualTo(1), text);
                Assert.That(text, Does.Contain("/test/items/{id}"), "the route template, so the line says which route failed");
                Assert.That(text, Does.Contain(nameof(FakeDatabaseException)), "the exception's type");
                Assert.That(text, Does.Not.Contain("agent-0000-secret-id"), "never the path: it carries identifiers");
                Assert.That(text, Does.Not.Contain("INSERT"), "never the exception's message: a database error carries SQL");
                Assert.That(text, Does.Not.Contain("private message text"), "never the data being written");
                Assert.That(text, Does.Not.Contain(TestSettings.GoodToken));
            }
        }

        [Test]
        public async Task ABodyOverTheLimitIsRefusedByTheHostAndTheServiceStaysUp()
        {
            using (ServiceApp app = TestService.Start(builder => builder.MaxRequestBodyBytes = 100))
            using (HttpClient client = NewClient(TestSettings.GoodToken))
            {
                using (HttpResponseMessage tooBig = await client.PostAsync(TestService.BaseUrl(app) + "/test/echo", new StringContent(new string('a', 5000))))
                    Assert.That((int)tooBig.StatusCode, Is.EqualTo(413));

                using (HttpResponseMessage fine = await client.PostAsync(TestService.BaseUrl(app) + "/test/echo", new StringContent("small")))
                    Assert.That(await fine.Content.ReadAsStringAsync(), Is.EqualTo("got 5"));
            }
        }
    }
}
