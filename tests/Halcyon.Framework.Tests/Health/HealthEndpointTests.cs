using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using log4net.Core;
using NUnit.Framework;
using Halcyon.Framework.Health;
using Halcyon.Framework.Servers.HttpServer;

namespace Halcyon.Framework.Tests.Health
{
    /// <summary>The health endpoints on the real BaseHttpServer: the stack the simulator and grid servers use.</summary>
    [TestFixture]
    public class HealthEndpointTests
    {
        private BaseHttpServer m_server;
        private HealthState m_state;
        private HealthFlag m_started;
        private HealthFlag m_ticking;
        private HttpClient m_client;
        private string m_base;

        [SetUp]
        public void StartServer()
        {
            m_state = new HealthState();
            m_started = m_state.AddFlag("started", HealthCheckKind.Startup);
            m_ticking = m_state.AddFlag("ticking", HealthCheckKind.Live, true);

            uint port = FreePort();
            m_server = new BaseHttpServer(port, IPAddress.Loopback);
            HealthHttpHandler.Register(m_server, m_state);
            m_server.Start();

            m_base = "http://127.0.0.1:" + port;
            m_client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        }

        [TearDown]
        public void StopServer()
        {
            m_client.Dispose();
            m_server.Stop();
        }

        private static uint FreePort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            uint port = (uint)((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        private HttpResponseMessage Send(HttpMethod method, string path)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, m_base + path))
                return m_client.SendAsync(request).GetAwaiter().GetResult();
        }

        [TestCase("/health/live")]
        [TestCase("/health/startup")]
        [TestCase("/health/ready")]
        public void HealthyAnswersWithTheContractBody(string path)
        {
            m_started.Set();

            using (HttpResponseMessage response = Send(HttpMethod.Get, path))
            {
                Assert.That((int)response.StatusCode, Is.EqualTo(200));
                Assert.That(response.Content.Headers.ContentType.ToString(), Is.EqualTo("application/json"));
                Assert.That(response.Content.ReadAsStringAsync().Result, Is.EqualTo("{\"status\":\"Healthy\"}"));
            }
        }

        [TestCase("/health/startup")]
        [TestCase("/health/ready")]
        public void UnhealthyAnswers503WithTheContractBody(string path)
        {
            // Not started yet.
            using (HttpResponseMessage response = Send(HttpMethod.Get, path))
            {
                Assert.That((int)response.StatusCode, Is.EqualTo(503));
                Assert.That(response.Content.Headers.ContentType.ToString(), Is.EqualTo("application/json"));
                Assert.That(response.Content.ReadAsStringAsync().Result, Is.EqualTo("{\"status\":\"Unhealthy\"}"));
            }
        }

        [Test]
        public void LivenessFailsWhenALiveCheckFails()
        {
            m_ticking.Clear();

            using (HttpResponseMessage response = Send(HttpMethod.Get, "/health/live"))
            {
                Assert.That((int)response.StatusCode, Is.EqualTo(503));
                Assert.That(response.Content.ReadAsStringAsync().Result, Is.EqualTo("{\"status\":\"Unhealthy\"}"));
            }
        }

        [TestCase("/health/live", 200)]
        [TestCase("/health/startup", 503)]
        [TestCase("/health/ready", 503)]
        public void HeadAnswersTheStatusAndNoBody(string path, int status)
        {
            using (HttpResponseMessage response = Send(HttpMethod.Head, path))
            {
                Assert.That((int)response.StatusCode, Is.EqualTo(status));
                Assert.That(response.Content.Headers.ContentType.ToString(), Is.EqualTo("application/json"));
                Assert.That(response.Content.ReadAsStringAsync().Result, Is.Empty);
            }
        }

        [Test]
        public void StartupStaysHealthyOnceItHasBeen()
        {
            m_started.Set();
            Assert.That((int)Send(HttpMethod.Get, "/health/startup").StatusCode, Is.EqualTo(200));

            m_started.Clear();

            Assert.That((int)Send(HttpMethod.Get, "/health/startup").StatusCode, Is.EqualTo(200));
            Assert.That((int)Send(HttpMethod.Get, "/health/ready").StatusCode, Is.EqualTo(200));
        }

        [Test]
        public void ReadinessTurns503WhileShuttingDownAndLivenessDoesNot()
        {
            m_started.Set();
            Assert.That((int)Send(HttpMethod.Get, "/health/ready").StatusCode, Is.EqualTo(200));

            m_state.BeginShutdown();

            Assert.That((int)Send(HttpMethod.Get, "/health/ready").StatusCode, Is.EqualTo(503));
            Assert.That((int)Send(HttpMethod.Get, "/health/live").StatusCode, Is.EqualTo(200));
        }

        [Test]
        public void AQueryStringIsIgnoredButOtherPathsAreNotHealthEndpoints()
        {
            Assert.That((int)Send(HttpMethod.Get, "/health/live?x=1").StatusCode, Is.EqualTo(200));
            Assert.That((int)Send(HttpMethod.Get, "/health/liveness").StatusCode, Is.EqualTo(404));
            Assert.That((int)Send(HttpMethod.Get, "/health/live/extra").StatusCode, Is.EqualTo(404));
        }

        [Test]
        public void TheBodyNamesNoCheckAndNoHost()
        {
            using (HttpResponseMessage response = Send(HttpMethod.Get, "/health/startup"))
            {
                string body = response.Content.ReadAsStringAsync().Result;
                Assert.That(body, Does.Not.Contain("started"));
                Assert.That(body, Does.Not.Contain("127.0.0.1"));
                Assert.That(body, Is.EqualTo("{\"status\":\"Unhealthy\"}"));
            }
        }

        [Test]
        public void HealthRequestsAreNotLoggedAboveDebug()
        {
            m_started.Set();

            using (LogCapture log = new LogCapture(Level.Info))
            {
                log.Clear();

                for (int i = 0; i < 5; i++)
                {
                    Send(HttpMethod.Get, "/health/live").Dispose();
                    Send(HttpMethod.Get, "/health/startup").Dispose();
                    Send(HttpMethod.Head, "/health/ready").Dispose();
                }

                Assert.That(log.Events.Select(e => e.RenderedMessage).ToList(), Is.Empty);
            }
        }

        [Test]
        public void AFailingCheckIsLoggedOnceAndNotAnswered()
        {
            m_ticking.Clear();

            using (LogCapture log = new LogCapture(Level.Warn))
            {
                log.Clear();

                string body = null;
                for (int i = 0; i < 4; i++)
                {
                    using (HttpResponseMessage response = Send(HttpMethod.Get, "/health/live"))
                        body = response.Content.ReadAsStringAsync().Result;
                }

                Assert.That(log.Events.Count(e => e.RenderedMessage.Contains("ticking")), Is.EqualTo(1));
                Assert.That(body, Does.Not.Contain("ticking"));
            }
        }
    }
}
