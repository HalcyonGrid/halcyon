using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Clients;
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
    /// The acknowledgement of an authority epoch on the wire (ADR 0047 point 7, handoff brief 63c-2): the answer to <c>PUT /agent2/</c> says in a response header that the region entered took the epoch, its status and body
    /// as they always were; the region left reads it, and takes its absence (a region of the previous minor never sends it) as "do what you do today for this crossing".
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class Agent2EpochAcknowledgementTests
    {
        private const string Key = "key";
        private const ulong Left = 1000UL << 40 | 1001UL << 8;

        private Scene _scene;
        private RESTInterregionComms _comms;
        private MockClientAPI _client;
        private ScenePresence _presence;
        private BaseHttpServer _server;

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
            _client = new MockClientAPI { AgentId = UUID.Random(), Scene = _scene };
            _presence = ControlsTestKit.Present(_scene, _client, child: true);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(_scene);
        }

        private SimpleRegionInfo Entered(int port)
        {
            // the handle is the one of the scene (a region is named in the path by its handle); the host and port are where its HTTP listener is
            return new SimpleRegionInfo(_scene.RegionInfo.RegionLocX, _scene.RegionInfo.RegionLocY, new IPEndPoint(IPAddress.Loopback, 9001), "127.0.0.1") { HttpPort = (uint)port };
        }

        private async Task<HttpResponseMessage> Put(uint epoch, string key = Key)
        {
            AgentData data = ControlsTestKit.CrossingUpdate(_client.AgentId, Left, epoch);
            using HttpClient http = new HttpClient();
            HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, "http://127.0.0.1:" + _server.Port + "/agent2/" + _client.AgentId + "/" + _scene.RegionInfo.RegionHandle + "/");
            request.Headers.Authorization = AuthenticationHeaderValue.Parse(Util.GenerateHttpAuthorization(key));
            using MemoryStream body = new MemoryStream();
            ProtoBuf.Serializer.Serialize(body, AgentPutMessage.FromAgentData(data));
            request.Content = new ByteArrayContent(body.ToArray());
            return await http.SendAsync(request);
        }

        [Test]
        public async Task ARegionOfThisMinorTakingTheEpochSaysSoInAHeaderAndTheStatusAndBodyAreAsTheyWere()
        {
            using HttpResponseMessage answer = await Put(5);

            Assert.That((int)answer.StatusCode, Is.EqualTo(200));
            Assert.That(await answer.Content.ReadAsStringAsync(), Is.EqualTo("True"), "the body is what it always was");
            Assert.That(answer.Headers.GetValues(AuthorityEpoch.AcknowledgementHeader), Is.EqualTo(new[] { "5" }));
            Assert.That(_presence.Authority.Epoch, Is.EqualTo(5u));
            Assert.That(_presence.HasOpenIncomingControlsWindow, Is.True);
        }

        [Test]
        public async Task AnUpdateOfTheOldReleaseIsTakenAsTodayAndAcknowledgedWithNothing()
        {
            using HttpResponseMessage answer = await Put(0);

            Assert.That((int)answer.StatusCode, Is.EqualTo(200));
            Assert.That(answer.Headers.Contains(AuthorityEpoch.AcknowledgementHeader), Is.False);
            Assert.That(_presence.HasOpenIncomingControlsWindow, Is.False);
        }

        [Test]
        public async Task AStaleEpochIsRefusedWithA403AndNoAcknowledgement()
        {
            using (await Put(5)) { }

            using HttpResponseMessage answer = await Put(4);

            Assert.That((int)answer.StatusCode, Is.EqualTo(403));
            Assert.That(answer.Headers.Contains(AuthorityEpoch.AcknowledgementHeader), Is.False);
        }

        // ---- the region left reads the header -------------------------------------------------------------------------------------------

        [Test]
        public async Task TheRegionLeftTakesTheHeaderOfARegionOfThisMinorAsTheEpochTaken()
        {
            RegionClient client = new RegionClient(Key);
            AgentData sent = ControlsTestKit.CrossingUpdate(_client.AgentId, Left, 6);

            RegionClient.AgentUpdate2Ret ret = await Task.Run(() => client.DoChildAgentUpdateCall2(Entered((int)_server.Port), sent));

            Assert.That(ret, Is.EqualTo(RegionClient.AgentUpdate2Ret.Ok));
            Assert.That(sent.AuthorityEpochTaken, Is.True);
        }

        [Test]
        public async Task TheRegionLeftTakesNoHeaderFromARegionOfThePreviousMinorAsNoAcknowledgement()
        {
            // The previous minor's /agent2/ answers 200 "True" and ignores the epoch (unknown protobuf field): nothing else.
            using HttpListener old = new HttpListener();
            int port = TestPorts.Free();
            old.Prefixes.Add("http://127.0.0.1:" + port + "/");
            old.Start();
            Task serve = Task.Run(async () =>
            {
                HttpListenerContext context = await old.GetContextAsync();
                byte[] answer = System.Text.Encoding.UTF8.GetBytes("True");
                context.Response.StatusCode = 200;
                await context.Response.OutputStream.WriteAsync(answer);
                context.Response.Close();
            });

            RegionClient client = new RegionClient(Key);
            AgentData sent = ControlsTestKit.CrossingUpdate(_client.AgentId, Left, 6);

            RegionClient.AgentUpdate2Ret ret = await Task.Run(() => client.DoChildAgentUpdateCall2(Entered(port), sent));
            await serve;

            Assert.That(ret, Is.EqualTo(RegionClient.AgentUpdate2Ret.Ok), "the crossing goes on as it always did");
            Assert.That(sent.AuthorityEpochTaken, Is.False, "and nothing is forwarded for it");
        }

        [TestCase("6", 6u, true)]
        [TestCase("7", 6u, false)]
        [TestCase("", 6u, false)]
        [TestCase(null, 6u, false)]
        [TestCase("6", 0u, false)]
        [TestCase("-6", 6u, false)]
        [TestCase("six", 6u, false)]
        public void OnlyTheEpochThatWasSentIsAcknowledged(string header, uint sent, bool expected)
        {
            Assert.That(RegionClient.IsAcknowledged(header, sent), Is.EqualTo(expected));
        }

        [Test]
        public void TheEpochIsAFieldOfItsOwnAtANewNumberAndAnOlderMessageReadsAsNoEpoch()
        {
            AgentData data = ControlsTestKit.CrossingUpdate(_client.AgentId, Left, 0);
            AgentPutMessage without = AgentPutMessage.FromAgentData(data);
            data.AuthorityEpoch = 12;
            data.AuthorityChain = 0xABCDEF0123456789UL;
            AgentPutMessage with = AgentPutMessage.FromAgentData(data);

            byte[] a = Write(without);
            byte[] b = Write(with);

            Assert.That(b.Length, Is.GreaterThan(a.Length));
            Assert.That(b.AsSpan(0, a.Length).ToArray(), Is.EqualTo(a), "the rest of the message is the same bytes: the field is added at the end (41 and 42, varints)");
            Assert.That(Read(a).AuthorityEpoch, Is.EqualTo(0u), "no field, no epoch: today's crossing");
            Assert.That(Read(b).ToAgentData().AuthorityEpoch, Is.EqualTo(12u));
            Assert.That(Read(b).ToAgentData().AuthorityChain, Is.EqualTo(0xABCDEF0123456789UL), "the chain travels with the epoch, in one more optional field (42)");
            Assert.That(Read(a).AuthorityChain, Is.EqualTo(0UL));
        }

        private static byte[] Write(AgentPutMessage message)
        {
            using MemoryStream stream = new MemoryStream();
            ProtoBuf.Serializer.Serialize(stream, message);
            return stream.ToArray();
        }

        private static AgentPutMessage Read(byte[] bytes)
        {
            using MemoryStream stream = new MemoryStream(bytes);
            return ProtoBuf.Serializer.Deserialize<AgentPutMessage>(stream);
        }
    }
}
