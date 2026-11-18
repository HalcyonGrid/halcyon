using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Halcyon.GridInit;
using NUnit.Framework;

namespace Halcyon.GridInit.Tests
{
    /// <summary>
    /// The generated Caddyfile run by the pinned Caddy image in front of two fake upstreams that record the request line they are sent (ADR 0030 decision 10). Skipped, with the reason,
    /// when Docker or the pinned image is not on this machine (nothing is pulled here: the container tests pull it). Requests are written by hand on a TLS stream because an HTTP client
    /// normalises a path (<c>%2e%2e</c>, dot segments) before it is sent, and what is under test is exactly what the proxy does with the raw one.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class ProxyBehaviourTests
    {
        private const string GridHost = "grid.localhost";
        private const string RegionHost = "sim.localhost";

        private readonly ConcurrentQueue<string> m_loginRequests = new ConcurrentQueue<string>();
        private readonly ConcurrentQueue<string> m_apertureRequests = new ConcurrentQueue<string>();
        private readonly ConcurrentQueue<string> m_regionARequests = new ConcurrentQueue<string>();
        private readonly ConcurrentQueue<string> m_regionBRequests = new ConcurrentQueue<string>();
        private readonly List<TcpListener> m_listeners = new List<TcpListener>();
        private readonly CancellationTokenSource m_stop = new CancellationTokenSource();
        private string m_container;
        private string m_dir;
        private int m_port;

        [OneTimeSetUp]
        public void StartTheProxy()
        {
            Assume.That(Docker("image", "inspect", ComposeRenderer.CaddyImage).ExitCode, Is.EqualTo(0), "Docker or the pinned Caddy image is not here");

            int login = Upstream("login", m_loginRequests);
            int aperture = Upstream("aperture", m_apertureRequests);
            int regionA = Upstream("region-a", m_regionARequests);
            int regionB = Upstream("region-b", m_regionBRequests);
            m_port = FreePort();

            string caddyfile = CaddyfileRenderer.Render(new ProxyTable
            {
                GridHost = GridHost,
                RegionHost = RegionHost,
                TlsArgument = "internal",
                HttpsPort = m_port,
                HealthListener = false,
                Routes = new[]
                {
                    new ProxyRoute { Name = "userserver", Host = ProxyHost.Grid, Prefix = ProxyPrefixes.Login, Upstream = "127.0.0.1:" + login, HealthCheck = false },
                    new ProxyRoute { Name = "aperture", Host = ProxyHost.Grid, Prefix = ProxyPrefixes.Aperture, Upstream = "127.0.0.1:" + aperture, HealthCheck = false },
                    new ProxyRoute { Name = "region-a", Host = ProxyHost.Regions, Prefix = "/region-a", Upstream = "127.0.0.1:" + regionA, HealthCheck = false },
                    new ProxyRoute { Name = "region-b", Host = ProxyHost.Regions, Prefix = "/region-b", Upstream = "127.0.0.1:" + regionB, HealthCheck = false },
                },
            });

            m_dir = Path.Combine(Path.GetTempPath(), "halcyon-proxybehaviour-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_dir);
            File.WriteAllText(Path.Combine(m_dir, "Caddyfile"), caddyfile);
            m_container = "halcyon-proxybehaviour-" + Guid.NewGuid().ToString("N").Substring(0, 12);
            (int exit, string output) = Docker("run", "-d", "--rm", "--name", m_container, "--network", "host", "-v", m_dir + ":/etc/caddy:ro", ComposeRenderer.CaddyImage, "caddy", "run", "--config", "/etc/caddy/Caddyfile");
            Assert.That(exit, Is.EqualTo(0), output);

            DateTime deadline = DateTime.UtcNow.AddSeconds(60);
            while (true)
            {
                try
                {
                    Response probe = Get(RegionHost, "/", RegionHost);
                    if (probe.Status == 404)
                        return;
                }
                catch (Exception) when (DateTime.UtcNow < deadline)
                {
                }

                if (DateTime.UtcNow > deadline)
                    Assert.Fail("The proxy did not come up: " + Docker("logs", m_container).Output);
                Thread.Sleep(250);
            }
        }

        [OneTimeTearDown]
        public void StopTheProxy()
        {
            m_stop.Cancel();
            if (m_container != null)
                Docker("rm", "-f", m_container);
            foreach (TcpListener listener in m_listeners)
                listener.Stop();
            if (m_dir != null && Directory.Exists(m_dir))
                Directory.Delete(m_dir, true);
        }

        [SetUp]
        public void ForgetEarlierRequests()
        {
            foreach (ConcurrentQueue<string> queue in new[] { m_loginRequests, m_apertureRequests, m_regionARequests, m_regionBRequests })
                while (queue.TryDequeue(out _))
                {
                }
        }

        [Test]
        public void ANormalRequestIsRoutedAndItsPrefixIsStrippedOnce()
        {
            Response a = Get(GridHost, "/login/login/x?token=1", GridHost);
            Response b = Get(GridHost, "/aperture/texture/abc", GridHost);
            Response c = Get(RegionHost, "/region-a/CAPS/xyz", RegionHost);

            Assert.That(a.Status, Is.EqualTo(200));
            Assert.That(m_loginRequests.ToArray(), Is.EqualTo(new[] { "GET /login/x?token=1 HTTP/1.1" }), "stripped once: only the first /login is the prefix");
            Assert.That(b.Status, Is.EqualTo(200));
            Assert.That(m_apertureRequests.ToArray(), Is.EqualTo(new[] { "GET /texture/abc HTTP/1.1" }));
            Assert.That(c.Status, Is.EqualTo(200));
            Assert.That(m_regionARequests.ToArray(), Is.EqualTo(new[] { "GET /CAPS/xyz HTTP/1.1" }));
        }

        [Test]
        public void AnEncodedPercentInTheQueryIsNotAPathSeparatorAndIsRoutedAsAlways()
        {
            Response a = Get(GridHost, "/login/x?return=%2fhome%2e", GridHost);

            Assert.That(a.Status, Is.EqualTo(200));
            Assert.That(m_loginRequests.ToArray(), Is.EqualTo(new[] { "GET /x?return=%2fhome%2e HTTP/1.1" }));
        }

        [TestCase(GridHost, "/login/..%2faperture/x")]
        [TestCase(GridHost, "/login/..%2Faperture/x")]
        [TestCase(GridHost, "/aperture/%2e%2e/login")]
        [TestCase(GridHost, "/aperture/%2E%2E/login")]
        [TestCase(GridHost, "/aperture/.%2e/login")]
        [TestCase(GridHost, "/login/a%2fb")]
        [TestCase(GridHost, "/login/a%5cb")]
        [TestCase(GridHost, "/login/a%5Cb")]
        [TestCase(GridHost, "/%2e%2e%2faperture/x")]
        [TestCase(RegionHost, "/region-a%2f..%2fregion-b/x")]
        [TestCase(RegionHost, "/region-a/%2e%2e/region-b/x")]
        public void ARequestWithAnEncodedPathSeparatorOrDotIsRefusedBeforeItIsRoutedAndNothingIsForwarded(string host, string target)
        {
            Response r = Get(host, target, host);

            Assert.That(r.Status, Is.EqualTo(400), target);
            Assert.That(m_loginRequests.Count + m_apertureRequests.Count + m_regionARequests.Count + m_regionBRequests.Count, Is.EqualTo(0), "no upstream was reached");
        }

        [Test]
        public void ARequestWhoseHostIsNotTheNameItWasSentToIsRefused()
        {
            // The TLS server name says one site and the Host header another: that is how a client rides a certificate and a connection into the wrong site (domain fronting).
            Response r = Get(RegionHost, "/login/x", GridHost);

            Assert.That(r.Status, Is.EqualTo(421));
            Assert.That(m_loginRequests.Count, Is.EqualTo(0));
        }

        private sealed class Response
        {
            public int Status;
            public string Head;
        }

        private Response Get(string serverName, string target, string hostHeader)
        {
            using TcpClient client = new TcpClient();
            client.Connect(IPAddress.Loopback, m_port);
            client.ReceiveTimeout = 10000;
            using SslStream tls = new SslStream(client.GetStream(), false, (sender, certificate, chain, errors) => true);
            tls.AuthenticateAsClient(serverName);
            byte[] request = Encoding.ASCII.GetBytes("GET " + target + " HTTP/1.1\r\nHost: " + hostHeader + "\r\nConnection: close\r\n\r\n");
            tls.Write(request, 0, request.Length);
            tls.Flush();

            StringBuilder head = new StringBuilder();
            byte[] buffer = new byte[4096];
            int read;
            while ((read = tls.Read(buffer, 0, buffer.Length)) > 0)
            {
                head.Append(Encoding.ASCII.GetString(buffer, 0, read));
                if (head.ToString().Contains("\r\n\r\n"))
                    break;
            }

            string text = head.ToString();
            string[] parts = text.Split(' ');
            return new Response { Status = parts.Length > 1 ? int.Parse(parts[1]) : 0, Head = text };
        }

        /// <summary>A listener that records the request line of every request and answers 200.</summary>
        private int Upstream(string name, ConcurrentQueue<string> requests)
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            m_listeners.Add(listener);
            Thread accept = new Thread(() =>
            {
                while (!m_stop.IsCancellationRequested)
                {
                    TcpClient client;
                    try
                    {
                        client = listener.AcceptTcpClient();
                    }
                    catch (Exception)
                    {
                        return;
                    }

                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        using (client)
                        {
                            try
                            {
                                NetworkStream stream = client.GetStream();
                                StringBuilder head = new StringBuilder();
                                byte[] buffer = new byte[4096];
                                while (!head.ToString().Contains("\r\n\r\n"))
                                {
                                    int n = stream.Read(buffer, 0, buffer.Length);
                                    if (n <= 0)
                                        return;
                                    head.Append(Encoding.ASCII.GetString(buffer, 0, n));
                                }

                                requests.Enqueue(head.ToString().Split("\r\n")[0]);
                                byte[] body = Encoding.ASCII.GetBytes(name);
                                byte[] header = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n");
                                stream.Write(header, 0, header.Length);
                                stream.Write(body, 0, body.Length);
                            }
                            catch (Exception)
                            {
                            }
                        }
                    });
                }
            }) { IsBackground = true };
            accept.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }

        private static int FreePort()
        {
            TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }

        private static (int ExitCode, string Output) Docker(params string[] arguments)
        {
            System.Diagnostics.ProcessStartInfo start = new System.Diagnostics.ProcessStartInfo("docker") { RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (string argument in arguments)
                start.ArgumentList.Add(argument);
            try
            {
                using System.Diagnostics.Process p = System.Diagnostics.Process.Start(start);
                System.Threading.Tasks.Task<string> error = p.StandardError.ReadToEndAsync();
                string output = p.StandardOutput.ReadToEnd();
                p.WaitForExit(120000);
                return (p.ExitCode, output + error.Result);
            }
            catch (Exception e)
            {
                return (-1, e.Message);
            }
        }
    }
}
