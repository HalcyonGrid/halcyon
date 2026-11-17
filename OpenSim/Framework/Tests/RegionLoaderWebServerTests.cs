/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LibreMetaverse;
using Halcyon.Configuration;
using NUnit.Framework;
using OpenSim.Framework.RegionLoader.Web;

namespace OpenSim.Framework.Tests
{
    /// <summary>
    /// The web region loader against a local HTTP server. The website toolkit serves each region its
    /// definition this way (RegXML.aspx), so this is a canary for ADR 0018: a change that stops this
    /// document loading is a change the toolkit can see.
    /// </summary>
    [TestFixture]
    public class RegionLoaderWebServerTests
    {
        private const string RegionId = "11111111-2222-3333-4444-555555555555";
        private const string OwnerId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";

        // The attributes, in the order the website writes them, with values as it formats them.
        // lastmap_uuid and lastmap_refresh are not read by the simulator; future_attribute is made up.
        private static readonly string s_websiteDocument =
            "<Regions><Root><Config " +
            "sim_UUID=\"" + RegionId + "\" " +
            "sim_name=\"Welcome Island\" " +
            "sim_location_x=\"1000\" " +
            "sim_location_y=\"1001\" " +
            "internal_ip_address=\"0.0.0.0\" " +
            "internal_ip_port=\"9002\" " +
            "allow_alternate_ports=\"false\" " +
            "external_host_name=\"sim.example.org\" " +
            "master_avatar_uuid=\"" + OwnerId + "\" " +
            "lastmap_uuid=\"00000000-0000-0000-0000-000000000000\" " +
            "lastmap_refresh=\"0\" " +
            "nonphysical_prim_max=\"15000\" " +
            "physical_prim_max=\"0\" " +
            "clamp_prim_size=\"false\" " +
            "object_capacity=\"0\" " +
            "region_product=\"0\" " +
            "region_access=\"0\" " +
            "outside_ip=\"\" " +
            "future_attribute=\"a later website may add this\" " +
            "/></Root></Regions>";

        /// <summary>A throwaway HTTP server that answers every request with what the test gives it.</summary>
        private sealed class WebServer : IDisposable
        {
            private readonly HttpListener _listener = new HttpListener();
            private readonly CancellationTokenSource _stop = new CancellationTokenSource();

            public string Url { get; }
            public string LastPathAndQuery { get; private set; }
            public System.Collections.Specialized.NameValueCollection LastHeaders { get; private set; }

            public WebServer(Func<HttpListenerResponse, Task> answer)
            {
                var probe = new TcpListener(IPAddress.Loopback, 0);
                probe.Start();
                int port = ((IPEndPoint)probe.LocalEndpoint).Port;
                probe.Stop();

                Url = "http://127.0.0.1:" + port + "/Regxml.aspx?Port=9002";
                _listener.Prefixes.Add("http://127.0.0.1:" + port + "/");
                _listener.Start();

                Task.Run(async () =>
                {
                    while (!_stop.IsCancellationRequested)
                    {
                        HttpListenerContext context;
                        try { context = await _listener.GetContextAsync(); }
                        catch { return; }

                        LastPathAndQuery = context.Request.Url.PathAndQuery;
                        LastHeaders = context.Request.Headers;
                        try { await answer(context.Response); }
                        catch { }
                    }
                });
            }

            public void Dispose()
            {
                _stop.Cancel();
                _listener.Close();
            }
        }

        private static async Task Write(HttpListenerResponse response, int status, string body, string contentType = "text/xml")
        {
            response.StatusCode = status;
            response.ContentType = contentType;
            byte[] bytes = Encoding.UTF8.GetBytes(body);
            response.ContentLength64 = bytes.Length;
            await response.OutputStream.WriteAsync(bytes);
            response.Close();
        }

        private static RegionLoaderWebServer LoaderFor(string url, string header = null)
        {
            var source = new ConfigSource();
            IConfig startup = source.AddConfig("Startup");
            startup.Set("region_info_source", "webserver");
            if (url != null)
                startup.Set("regionload_webserver_url", url);
            if (header != null)
                startup.Set("regionload_webserver_header", header);

            var loader = new RegionLoaderWebServer();
            loader.SetIniConfigSource(source);
            return loader;
        }

        [Test]
        public void LoadsTheRegionTheWebsiteDescribes()
        {
            using (var server = new WebServer(r => Write(r, 200, s_websiteDocument)))
            {
                RegionInfo[] regions = LoaderFor(server.Url).LoadRegions();

                Assert.That(regions, Is.Not.Null);
                Assert.That(regions, Has.Length.EqualTo(1));

                RegionInfo region = regions[0];
                Assert.That(region.RegionID, Is.EqualTo(UUID.Parse(RegionId)));
                Assert.That(region.RegionName, Is.EqualTo("Welcome Island"));
                Assert.That(region.RegionLocX, Is.EqualTo(1000u));
                Assert.That(region.RegionLocY, Is.EqualTo(1001u));
                Assert.That(region.InternalEndPoint.Port, Is.EqualTo(9002));
                Assert.That(region.InternalEndPoint.Address, Is.EqualTo(IPAddress.Any));
                Assert.That(region.ExternalHostName, Is.EqualTo("sim.example.org"));
                Assert.That(region.MasterAvatarAssignedUUID, Is.EqualTo(UUID.Parse(OwnerId)));
                Assert.That(server.LastPathAndQuery, Is.EqualTo("/Regxml.aspx?Port=9002"), "the URL is requested as configured");
            }
        }

        [Test]
        public void LineBreaksAndIndentationInTheDocumentAreFine()
        {
            string pretty = s_websiteDocument.Replace("<Root>", "\r\n  <Root>\r\n    ").Replace("</Root>", "\r\n  </Root>\r\n");

            using (var server = new WebServer(r => Write(r, 200, pretty)))
            {
                RegionInfo[] regions = LoaderFor(server.Url).LoadRegions();

                Assert.That(regions, Has.Length.EqualTo(1));
                Assert.That(regions[0].RegionName, Is.EqualTo("Welcome Island"));
            }
        }

        [Test]
        public void AnXmlDeclarationInFrontOfTheDocumentIsFine()
        {
            // A server in front of the toolkit, or another toolkit, may add one; the website does not.
            using (var server = new WebServer(r => Write(r, 200, "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" + s_websiteDocument)))
            {
                RegionInfo[] regions = LoaderFor(server.Url).LoadRegions();

                Assert.That(regions, Is.Not.Null);
                Assert.That(regions, Has.Length.EqualTo(1));
            }
        }

        [Test]
        public void TheConfiguredHeaderIsSentWithTheRequest()
        {
            // Handoff brief 11 stage 2: the admin API's region XML wants a bearer token, and the loader could not send one.
            using (var server = new WebServer(r => Write(r, 200, s_websiteDocument)))
            {
                RegionInfo[] regions = LoaderFor(server.Url, "Authorization: Bearer a-token-value").LoadRegions();

                Assert.That(regions, Has.Length.EqualTo(1));
                Assert.That(server.LastHeaders["Authorization"], Is.EqualTo("Bearer a-token-value"));
            }
        }

        [Test]
        public void NoHeaderSettingSendsNoAuthorizationHeader()
        {
            using (var server = new WebServer(r => Write(r, 200, s_websiteDocument)))
            {
                Assert.That(LoaderFor(server.Url).LoadRegions(), Has.Length.EqualTo(1));
                Assert.That(server.LastHeaders["Authorization"], Is.Null, "the loader sent nothing extra before, and still does not");
            }
        }

        [TestCase("not a header line")]
        [TestCase(": value-with-no-name")]
        [TestCase("Authorization:")]
        [TestCase("Authorization:    ")]
        [TestCase("Bad Name: value")]
        public void AHeaderSettingThatIsNotOneHeaderLineStopsTheLoadBeforeAnyRequest(string header)
        {
            using (var server = new WebServer(r => Write(r, 200, s_websiteDocument)))
            {
                Assert.That(LoaderFor(server.Url, header).LoadRegions(), Is.Null);
                Assert.That(server.LastPathAndQuery, Is.Null, "no request is made with a header nobody meant");
            }
        }

        [Test]
        public void ARefusedHeaderReturnsNoRegions()
        {
            using (var server = new WebServer(r => Write(r, 401, "")))
            {
                Assert.That(LoaderFor(server.Url, "Authorization: Bearer wrong-token").LoadRegions(), Is.Null);
            }
        }

        [Test]
        public void NoConfigurationSourceReturnsNoRegions()
        {
            Assert.That(new RegionLoaderWebServer().LoadRegions(), Is.Null);
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("   ")]
        public void AnEmptyUrlReturnsNoRegions(string url)
        {
            Assert.That(LoaderFor(url).LoadRegions(), Is.Null);
        }

        [Test]
        public void ServerThatIsNotRunningReturnsNoRegions()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int closedPort = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            Assert.That(LoaderFor("http://127.0.0.1:" + closedPort + "/Regxml.aspx?Port=9002").LoadRegions(), Is.Null);
        }

        [Test]
        public void ServerThatNeverAnswersReturnsNoRegionsAfterTheTimeout()
        {
            using (var server = new WebServer(r => Task.Delay(TimeSpan.FromSeconds(30))))
            {
                RegionLoaderWebServer loader = LoaderFor(server.Url);
                loader.Timeout = TimeSpan.FromMilliseconds(400);

                var clock = System.Diagnostics.Stopwatch.StartNew();
                RegionInfo[] regions = loader.LoadRegions();

                Assert.That(regions, Is.Null);
                Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromSeconds(10)));
            }
        }

        [Test]
        public void TheDefaultTimeoutIsFortyFiveSeconds()
        {
            Assert.That(new RegionLoaderWebServer().Timeout, Is.EqualTo(TimeSpan.FromSeconds(45)));
        }

        [Test]
        public void ServerErrorReturnsNoRegions()
        {
            using (var server = new WebServer(r => Write(r, 500, "<html>Server Error</html>", "text/html")))
            {
                Assert.That(LoaderFor(server.Url).LoadRegions(), Is.Null);
            }
        }

        [Test]
        public void NotFoundReturnsNoRegions()
        {
            using (var server = new WebServer(r => Write(r, 404, "")))
            {
                Assert.That(LoaderFor(server.Url).LoadRegions(), Is.Null);
            }
        }

        [Test]
        public void MalformedXmlReturnsNoRegions()
        {
            using (var server = new WebServer(r => Write(r, 200, "<Regions><Root><Config sim_UUID=")))
            {
                Assert.That(LoaderFor(server.Url).LoadRegions(), Is.Null);
            }
        }

        [Test]
        public void EmptyAnswerReturnsNoRegions()
        {
            // What the website's RegXML page writes for a port it has no region for: nothing at all.
            using (var server = new WebServer(r => Write(r, 200, "")))
            {
                Assert.That(LoaderFor(server.Url).LoadRegions(), Is.Null);
            }
        }

        [Test]
        public void ADocumentThatIsNotRegionsReturnsNoRegions()
        {
            using (var server = new WebServer(r => Write(r, 200, "<html><body>Login</body></html>", "text/html")))
            {
                Assert.That(LoaderFor(server.Url).LoadRegions(), Is.Null);
            }
        }
    }
}
