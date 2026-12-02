using System;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading.Tasks;
using Halcyon.AdminApi.Tokens;
using Halcyon.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Halcyon.AdminApi.Auth;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>How the server opens its token store, hands it to routes, and reports it in <c>/v1/health</c>; and RESP start-up errors.</summary>
    [TestFixture]
    public sealed class TokenStoreHostingTests
    {
        /// <summary>A loopback port nothing listens on.</summary>
        private static int ClosedPort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        [Test]
        public async Task TheDefaultStoreIsInThisProcessAndRoutesGetItFromTheServices()
        {
            AdminApiRouteGroup probe = new AdminApiRouteGroup("tokens", group =>
                group.MapGet("/probe", (ITokenStore store) => TypedResults.Ok(store.GetType().Name)).AllowWithoutToken());
            using ApiServerFixture api = new ApiServerFixture(groups: new[] { probe });

            Assert.That(api.Server.TokenStore, Is.InstanceOf<MemoryTokenStore>());
            Assert.That(await api.Http.GetStringAsync("/v1/tokens/probe"), Is.EqualTo("\"MemoryTokenStore\""));
        }

        [Test]
        public async Task HealthIsDownWhileTheStoreCannotBeReached()
        {
            MemoryTokenStore store = new MemoryTokenStore();
            using ApiServerFixture api = new ApiServerFixture(tokenStore: store);

            using (HttpResponseMessage up = await api.Http.GetAsync("/v1/health"))
                Assert.That(up.StatusCode, Is.EqualTo(HttpStatusCode.OK));

            store.Dispose();

            using HttpResponseMessage down = await api.Http.GetAsync("/v1/health");
            Assert.That(down.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(await down.Content.ReadAsStringAsync(), Is.EqualTo("{\"status\":\"down\"}"));
        }

        [Test]
        public void WithNoSharedStoreAutoIsThePerProcessStoreWithOneLineSayingSo()
        {
            using LogCapture log = new LogCapture();

            using ITokenStore store = AdminApiServer.OpenTokenStore(new AdminApiSettings { Enabled = true });

            Assert.That(store, Is.InstanceOf<MemoryTokenStore>());
            Assert.That(log.Lines, Has.Exactly(1).Contains("no [SharedStore] is configured"));
        }

        [Test]
        public void RespWithNoSharedStoreDoesNotStart()
        {
            AdminApiSettings settings = new AdminApiSettings { Enabled = true, TokenStore = "resp" };

            ConfigException e = Assert.Throws<ConfigException>(() => new AdminApiServer(settings, null));

            Assert.That(e.Message, Does.Contain("[SharedStore] connection"));
        }

        [Test]
        public async Task TheServerDisposesTheStoreItOpenedButNotOneItWasGiven()
        {
            ITokenStore opened;
            using (ApiServerFixture api = new ApiServerFixture())
                opened = api.Server.TokenStore;
            Assert.That(opened.IsAvailable, Is.False);

            using MemoryTokenStore given = new MemoryTokenStore();
            using (new ApiServerFixture(tokenStore: given))
            {
            }
            Assert.That(given.IsAvailable, Is.True);
            Assert.That((await given.CreateAsync(new NewPrincipal { UserId = Guid.NewGuid() })).Token, Is.Not.Empty);
        }

        [Test]
        public void AnUnreachableRespStoreIsAStartUpErrorThatNamesTheServerButNotThePassword()
        {
            int port = ClosedPort();
            AdminApiSettings settings = new AdminApiSettings
            {
                Enabled = true,
                Listen = "127.0.0.1:0",
                TokenStore = "resp",
                SharedStore = new SharedStore.SharedStoreSettings
                {
                    Connection = "127.0.0.1:" + port + ",password=hunter2-not-logged,connectTimeout=500",
                    ConnectionFromEnvironment = true,
                },
            };
            Assert.That(settings.Problems(), Is.Empty);

            using LogCapture log = new LogCapture();
            Stopwatch watch = Stopwatch.StartNew();
            ConfigException e = Assert.Throws<ConfigException>(() => new AdminApiServer(settings, null));

            Assert.That(e.Message, Does.Contain("127.0.0.1:" + port));
            Assert.That(e.Message, Does.Contain("cannot be reached"));
            Assert.That(e.ToString(), Does.Not.Contain("hunter2"));
            Assert.That(e.InnerException, Is.Null);
            Assert.That(String.Join("\n", log.Lines), Does.Not.Contain("hunter2"));
            Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(30)));
        }

        [Test]
        public void ARespConnectionThatDoesNotParseIsAStartUpErrorThatDoesNotQuoteIt()
        {
            ConfigException e = Assert.Throws<ConfigException>(() => RespTokenStore.Connect("127.0.0.1:6379,password=hunter2-not-logged,frobnicate=yes"));

            Assert.That(e.ToString(), Does.Not.Contain("hunter2"));
            Assert.That(e.ToString(), Does.Not.Contain("frobnicate"));
        }

        [Test]
        public void ARespStoreWithNoConnectionIsAStartUpError()
        {
            Assert.Throws<ConfigException>(() => RespTokenStore.Connect(""));
            Assert.Throws<ConfigException>(() => RespTokenStore.Connect(null));
        }
    }
}
