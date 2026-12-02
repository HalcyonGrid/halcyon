using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;
using Halcyon.GridInit;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The proxy tier of ADR 0030 for the automated tests: the pinned Caddy (<see cref="ComposeRenderer.CaddyImage"/>, the image the Compose overlay runs) as a Testcontainers
    /// container on the host's network, in its <c>tls internal</c> mode (its own certificate authority: nothing here goes to a public authority), configured from the same
    /// <see cref="CaddyfileRenderer"/> that writes the Compose grid's table and <c>halcyon-admin grid init</c>'s. Two host names (the grid's and the regions'), a route per
    /// listener under its prefix, or, for the layout of a port per listener, one host and a port per route.
    ///
    /// The proxy's root certificate is read from the container (<c>/data/caddy/pki/authorities/local/root.crt</c>) for the clients of the test that started it, and <b>certificate
    /// validation is never turned off</b>: a client that does not know the root refuses the proxy.
    /// </summary>
    public sealed class TestProxy : IAsyncDisposable
    {
        private IContainer m_container;
        private string m_directory;

        /// <summary>Where the proxy listens, on the loopback addresses.</summary>
        public int Port { get; private set; }

        /// <summary>The root of the proxy's certificate authority.</summary>
        public X509Certificate2 Root { get; private set; }

        /// <summary>The root as a PEM file, for LibreMetaverse's <c>Settings.Security.CaBundlePath</c>.</summary>
        public string RootPemPath { get; private set; }

        /// <summary>The Caddyfile the proxy was started with, for a failure message.</summary>
        public string Caddyfile { get; private set; }

        /// <summary>The end of the proxy's log, for a failure message. Caddy's configuration logs no request path, query or header.</summary>
        public async Task<string> LogsAsync()
        {
            if (m_container == null)
                return string.Empty;
            (string stdout, string stderr) = await m_container.GetLogsAsync();
            return stdout + stderr;
        }

        /// <summary>
        /// Whether the name resolves to the loopback address on this machine. The test names are <c>grid.localhost</c> and <c>sim.localhost</c>: a client that cannot be told where to
        /// connect (LibreMetaverse's) needs a name the resolver knows, and <c>*.localhost</c> is one wherever the resolver follows RFC 6761.
        /// </summary>
        public static bool ResolvesToLoopback(string host)
        {
            try
            {
                IPAddress[] addresses = Dns.GetHostAddresses(host);
                return addresses.Length > 0 && Array.TrueForAll(addresses, IPAddress.IsLoopback);
            }
            catch (SocketException)
            {
                return false;
            }
        }

        public static int FreePort()
        {
            TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }

        /// <summary>
        /// Starts the proxy with the given table. <paramref name="table"/>'s <c>TlsArgument</c> is forced to <c>internal</c>, its health listener off (two proxies may share a machine)
        /// and its port the one given.
        /// </summary>
        /// <param name="table">The two host names and the routes; every upstream is an address on the machine (127.0.0.1:port).</param>
        /// <param name="port">The port to listen on; 0 for a free one.</param>
        public static Task<TestProxy> Start(ProxyTable table, int port = 0)
        {
            int listen = port != 0 ? port : FreePort();
            ProxyTable internalTable = new ProxyTable
            {
                GridHost = table.GridHost,
                RegionHost = table.RegionHost,
                TlsArgument = "internal",
                Routes = table.Routes,
                StorageDirectory = table.StorageDirectory,
                HealthListener = false,
                HttpsPort = listen,
            };

            return StartWithCaddyfile(CaddyfileRenderer.Render(internalTable), listen);
        }

        /// <summary>
        /// Starts the proxy with a Caddyfile of the test's own: for a layout the generator does not write (the measurement of a port per listener, ADR 0030 "Fewer hosts for a viewer",
        /// is one). It must use <c>tls internal</c> for every site, keep its state in <c>/data/caddy</c> and have no health listener.
        /// </summary>
        /// <param name="listenPort">The port reported as <see cref="Port"/>; the Caddyfile decides where the proxy listens.</param>
        public static async Task<TestProxy> StartWithCaddyfile(string caddyfile, int listenPort)
        {
            TestProxy proxy = new TestProxy { Port = listenPort };
            proxy.m_directory = Path.Combine(Path.GetTempPath(), "halcyon-test-proxy-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(proxy.m_directory);
            try
            {
                proxy.Caddyfile = caddyfile;
                string file = Path.Combine(proxy.m_directory, "Caddyfile");
                File.WriteAllText(file, proxy.Caddyfile);

                proxy.m_container = new ContainerBuilder(ComposeRenderer.CaddyImage)
                    .WithCreateParameterModifier(p => p.HostConfig.NetworkMode = "host")
                    .WithBindMount(file, "/etc/caddy/Caddyfile", AccessMode.ReadOnly)
                    .WithLabel("halcyon.integration-tests", "caddy")
                    .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("serving initial configuration"))
                    .Build();
                using (CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5)))
                    await proxy.m_container.StartAsync(timeout.Token);

                // The authority's root certificate is made when the first site is served; it is read from the container, never from the repository.
                byte[] pem = null;
                DateTime deadline = DateTime.UtcNow.AddSeconds(30);
                while (pem == null)
                {
                    try
                    {
                        pem = await proxy.m_container.ReadFileAsync("/data/caddy/pki/authorities/local/root.crt");
                    }
                    catch (Exception) when (DateTime.UtcNow < deadline)
                    {
                        await Task.Delay(250);
                    }
                }

                proxy.RootPemPath = Path.Combine(proxy.m_directory, "root.pem");
                File.WriteAllBytes(proxy.RootPemPath, pem);
                proxy.Root = X509Certificate2.CreateFromPem(Encoding.ASCII.GetString(pem));
                return proxy;
            }
            catch
            {
                await proxy.DisposeAsync();
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (m_container != null)
            {
                try
                {
                    await m_container.DisposeAsync();
                }
                catch (Exception)
                {
                    // already gone
                }

                m_container = null;
            }

            if (m_directory != null && Directory.Exists(m_directory))
            {
                try
                {
                    Directory.Delete(m_directory, true);
                }
                catch (IOException)
                {
                }

                m_directory = null;
            }
        }
    }
}
