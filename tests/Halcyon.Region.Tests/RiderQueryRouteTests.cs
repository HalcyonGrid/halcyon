using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Messages;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.ServiceConnectors.Interregion;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The rider query route (ADR 0048 point 4): <c>GET /agent2/&lt;agent&gt;/&lt;handle&gt;/rider/&lt;session&gt;</c> on the grid-key channel, on a real region's HTTP server. The key is checked before anything is read, the answer is one
    /// of the words of <see cref="RiderAnswer"/>, and a request that is not one is refused and never taken for the wait for a presence the same method means on the older route.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class RiderQueryRouteTests
    {
        private const string Key = "key";

        private Scene _scene;
        private BaseHttpServer _server;
        private RESTInterregionComms _comms;
        private MockClientAPI _client;
        private ScenePresence _presence;

        [OneTimeSetUp]
        public void StartThePool()
        {
            try { Util.InitThreadPool(Util.PoolSelection.Default, 4); }
            catch (InvalidOperationException) { }
        }

        [SetUp]
        public void SetUp()
        {
            _scene = SceneHelper.CreateFullScene(0, 1000, 1000);
            _server = (BaseHttpServer)_scene.CommsManager.HttpServer;
            _comms = new RESTInterregionComms();
            _comms.Initialize_Unittest(_scene);
            _comms.AddHTTPHandlers_Unittest();
            _client = new MockClientAPI { AgentId = UUID.Random(), SessionId = UUID.Random(), Scene = _scene };
            _presence = ControlsTestKit.Present(_scene, _client, child: false);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(_scene);
        }

        private string Route(UUID? agent = null, string session = null)
        {
            return "/agent2/" + (agent ?? _client.AgentId) + "/" + _scene.RegionInfo.RegionHandle + "/rider/" + (session ?? _client.SessionId.ToString());
        }

        private async Task<(int Status, string Body)> Get(string route, string key = Key, string hops = null)
        {
            using HttpClient http = new HttpClient();
            HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:" + _server.Port + route);
            if (key != null)
                request.Headers.Authorization = AuthenticationHeaderValue.Parse(Util.GenerateHttpAuthorization(key));
            if (hops != null)
                request.Headers.TryAddWithoutValidation(AuthorityEpoch.RiderHopsHeader, hops);
            using HttpResponseMessage answer = await http.SendAsync(request);
            return ((int)answer.StatusCode, await answer.Content.ReadAsStringAsync());
        }

        [Test]
        public async Task AQueryWithTheRightKeyForARiderTheRegionHoldsIsAnswered200Held()
        {
            (int status, string body) = await Get(Route());

            Assert.That(status, Is.EqualTo(200));
            Assert.That(body, Is.EqualTo("held"));
        }

        [Test]
        public async Task AQueryForASessionTheRegionKnowsNothingOfIsAnswered200None()
        {
            (int status, string body) = await Get(Route(session: UUID.Random().ToString()));

            Assert.That(status, Is.EqualTo(200));
            Assert.That(body, Is.EqualTo("none"));
        }

        [Test]
        public async Task AQueryForAnAvatarTheRegionKnowsNothingOfIsAnswered200None()
        {
            (int status, string body) = await Get(Route(agent: UUID.Random()));

            Assert.That(status, Is.EqualTo(200));
            Assert.That(body, Is.EqualTo("none"));
        }

        [TestCase(null)]
        [TestCase("wrong")]
        public async Task AQueryWithNoKeyOrTheWrongKeyIs401AndSaysNothingOfTheRider(string key)
        {
            (int status, string body) = await Get(Route(), key);

            Assert.That(status, Is.EqualTo(401));
            Assert.That(body, Does.Not.Contain("held"));
            Assert.That(body, Does.Not.Contain("none"));
        }

        [TestCase("not-a-uuid")]
        [TestCase("00000000-0000-0000-0000-000000000000")]
        public async Task AQueryWhoseSessionIsNotASessionIs400(string session)
        {
            (int status, _) = await Get(Route(session: session));

            Assert.That(status, Is.EqualTo(400));
        }

        [TestCase("abc")]
        [TestCase("-1")]
        [TestCase("1001")]
        public async Task AQueryWhoseHopCountIsNotACountIs400(string hops)
        {
            (int status, _) = await Get(Route(), hops: hops);

            Assert.That(status, Is.EqualTo(400));
        }

        [Test]
        public async Task AQueryWhoseHopCountIsInTheHeaderIsTaken()
        {
            (int status, string body) = await Get(Route(), hops: "3");

            Assert.That(status, Is.EqualTo(200));
            Assert.That(body, Is.EqualTo("held"));
        }

        [Test]
        public async Task AQueryForARegionTheServerDoesNotHostIs421()
        {
            (int status, _) = await Get("/agent2/" + _client.AgentId + "/" + (_scene.RegionInfo.RegionHandle + 256UL * 256UL) + "/rider/" + _client.SessionId);

            Assert.That(status, Is.EqualTo(421));
        }

        [Test]
        public async Task TheOlderWaitForAPresenceRouteIsStillServedAsItWas()
        {
            (int status, _) = await Get("/agent2/" + _client.AgentId + "/" + _scene.RegionInfo.RegionHandle + "/");

            Assert.That(status, Is.EqualTo(200).Or.EqualTo(404).Or.EqualTo(500), "a GET with no action is the wait for a presence, as in the previous minor");
        }
    }
}
