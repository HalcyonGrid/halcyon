using System;
using System.Collections;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NSubstitute;
using NUnit.Framework;
using XmlRpcCore;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Handoff brief 64 stage b, item 1: an avatar arriving at a region over the wire (the user server's <c>expect_user</c> at login, a REST <c>POST /agent/</c> for a teleport or a child agent) is checked
    /// against the user server's record of the session the avatar logged in with. Before, the region trusted whatever circuit the caller registered, and the check that existed (<c>Scene.AuthenticateUser</c>) was
    /// never called. A positive answer is kept for a few seconds (a crossing or a burst of child agents asks once); a negative one, or no answer, refuses the arrival with a fixed text.
    /// </summary>
    [TestFixture]
    public class ArrivalSessionCheckTests
    {
        private long _now;
        private int _asked;
        private bool _answer;
        private bool _throws;
        private ArrivalSessionCheck _check;

        [SetUp]
        public void SetUp()
        {
            _now = 10_000;
            _asked = 0;
            _answer = true;
            _throws = false;
            _check = new ArrivalSessionCheck((agent, session) =>
            {
                _asked++;
                if (_throws)
                    throw new WebException("the user server is down");
                return _answer;
            }, () => _now);
        }

        [Test]
        public void AVerifiedSessionIsKeptForAFewSecondsAndOnlyThenAskedAgain()
        {
            UUID agent = UUID.Random(), session = UUID.Random();

            Assert.That(_check.Verify(agent, session, out _), Is.True);
            Assert.That(_check.Verify(agent, session, out _), Is.True);
            Assert.That(_asked, Is.EqualTo(1), "the second arrival is answered from the kept result");

            _now += (long)ArrivalSessionCheck.PositiveLifetime.TotalMilliseconds + 1;

            Assert.That(_check.Verify(agent, session, out _), Is.True);
            Assert.That(_asked, Is.EqualTo(2));
        }

        [Test]
        public void AFloodOfQuestionsIsCappedAndTheOnesOverTheCapAreRefusedAtOnce()
        {
            // review of brief 64b, item 5: every question holds a thread for up to 3 s when the user server is slow
            using ManualResetEventSlim release = new ManualResetEventSlim();
            int inFlight = 0;
            ArrivalSessionCheck check = new ArrivalSessionCheck((agent, session) =>
            {
                Interlocked.Increment(ref inFlight);
                release.Wait(10_000);
                return true;
            }, () => _now);

            Task<bool>[] holders = new Task<bool>[ArrivalSessionCheck.MaxConcurrentQuestions];
            for (int i = 0; i < holders.Length; i++)
                // A thread of its own for each: the pool starts about one thread a second beyond its minimum, which is the core count, so on a 4-core machine
                // 16 blocked tasks would not all be in flight within the wait below. The test is of the cap, not of the pool.
                holders[i] = Task.Factory.StartNew(() => check.Verify(UUID.Random(), UUID.Random(), out _), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            SpinWait.SpinUntil(() => Volatile.Read(ref inFlight) == holders.Length, 5000);
            Assert.That(inFlight, Is.EqualTo(holders.Length));

            System.Diagnostics.Stopwatch took = System.Diagnostics.Stopwatch.StartNew();
            bool over = check.Verify(UUID.Random(), UUID.Random(), out string reason);
            took.Stop();

            Assert.That(over, Is.False, "the question over the cap is refused");
            Assert.That(reason, Is.EqualTo(ArrivalSessionCheck.RefusedReason));
            Assert.That(took.ElapsedMilliseconds, Is.LessThan(500), "and does not wait for a slot");
            Assert.That(inFlight, Is.EqualTo(holders.Length), "it never reached the user server");

            release.Set();
            Assert.That(Task.WhenAll(holders).Wait(5000), Is.True);
            Assert.That(check.Verify(UUID.Random(), UUID.Random(), out _), Is.True, "the slots are free again");
        }

        [Test]
        public void TheKeptResultIsForThatAvatarAndThatSessionOnly()
        {
            UUID agent = UUID.Random(), session = UUID.Random();
            _check.Verify(agent, session, out _);

            _answer = false;

            Assert.That(_check.Verify(agent, UUID.Random(), out _), Is.False, "another session of the same avatar is asked about");
            Assert.That(_check.Verify(UUID.Random(), session, out _), Is.False, "the same session id for another avatar is asked about");
            Assert.That(_asked, Is.EqualTo(3));
        }

        [Test]
        public void ARefusedSessionIsRefusedWithAFixedTextAndIsNotKept()
        {
            UUID agent = UUID.Random(), session = UUID.Random();
            _answer = false;

            Assert.That(_check.Verify(agent, session, out string reason), Is.False);
            Assert.That(reason, Is.EqualTo(ArrivalSessionCheck.RefusedReason));
            Assert.That(reason, Does.Not.Contain(agent.ToString()).And.Not.Contain(session.ToString()));

            _answer = true;   // the login commits its session a moment later
            Assert.That(_check.Verify(agent, session, out _), Is.True, "a refusal is not kept: the next arrival asks again");
        }

        [Test]
        public void AUserServerThatCannotBeAskedRefusesTheArrivalWithTheSameFixedText()
        {
            _throws = true;

            Assert.That(_check.Verify(UUID.Random(), UUID.Random(), out string reason), Is.False);
            Assert.That(reason, Is.EqualTo(ArrivalSessionCheck.RefusedReason));
            Assert.That(reason, Does.Not.Contain("down").And.Not.Contain("Exception"));
        }

        [Test]
        public void ANilAvatarOrSessionIsRefusedWithoutAskingAnyone()
        {
            Assert.That(_check.Verify(UUID.Zero, UUID.Random(), out _), Is.False);
            Assert.That(_check.Verify(UUID.Random(), UUID.Zero, out _), Is.False);
            Assert.That(_asked, Is.EqualTo(0));
        }

        [Test]
        public void TheKeptResultsAreBounded()
        {
            for (int i = 0; i < ArrivalSessionCheck.Capacity * 3; i++)
                _check.Verify(UUID.Random(), UUID.Random(), out _);

            Assert.That(_check.Count, Is.LessThanOrEqualTo(ArrivalSessionCheck.Capacity));
        }
    }

    /// <summary>The two doors an arrival comes through over the wire, driven for real: both refuse an avatar whose session the user server does not confirm.</summary>
    [TestFixture]
    [NonParallelizable]
    public class ArrivalSessionGateTests
    {
        private const string Key = "a-real-grid-key-for-the-test";

        private Scene _scene;
        private Halcyon.Client.Linden.LLProxyLoginModule _module;
        private int _port;
        private int _asked;
        private bool _confirm;

        [SetUp]
        public void SetUp()
        {
            _scene = SceneHelper.CreateScene(0, 1000, 1000);
            _scene.GridSendKey = Key;
            _asked = 0;
            _confirm = false;
            // A test scene has no grid service; expect_user asks it whether logins are enabled.
            Halcyon.Framework.Communications.IGridServices grid = NSubstitute.Substitute.For<Halcyon.Framework.Communications.IGridServices>();
            grid.RegionLoginsEnabled.Returns(true);
            typeof(Halcyon.Framework.Communications.CommunicationsManager).GetField("m_gridService", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(_scene.CommsManager, grid);
            _scene.ArrivalSessions = new ArrivalSessionCheck((agent, session) => { _asked++; return _confirm; });
            ConfigSource source = new ConfigSource();
            source.AddConfig("Network").Set("grid_send_key", Key);
            _module = new Halcyon.Client.Linden.LLProxyLoginModule();
            _module.Initialize(_scene, source);
            _port = (int)((BaseHttpServer)_scene.CommsManager.HttpServer).Port;
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(_scene);
        }

        private XmlRpcRequest ExpectUserRequest()
        {
            Hashtable data = new Hashtable
            {
                ["session_id"] = UUID.Random().ToString(), ["secure_session_id"] = UUID.Random().ToString(), ["firstname"] = "Test", ["lastname"] = "Avatar",
                ["agent_id"] = UUID.Random().ToString(), ["circuit_code"] = "12345", ["caps_path"] = UUID.Random().ToString(), ["regionhandle"] = _scene.RegionInfo.RegionHandle.ToString(),
                ["startpos_x"] = "128", ["startpos_y"] = "128", ["startpos_z"] = "30", ["client_version"] = "test",
            };
            return new XmlRpcRequest("expect_user", new ArrayList { data, Key });
        }

        [Test]
        public void ExpectUserRefusesALoginWhoseSessionTheUserServerDoesNotConfirm()
        {
            XmlRpcRequest request = ExpectUserRequest();
            request.AddParam(new IPEndPoint(IPAddress.Loopback, 1));

            Hashtable answer = (Hashtable)_module.ExpectUser(request, null).Value;

            Assert.That(answer["success"], Is.EqualTo("FALSE"));
            Assert.That(answer["reason"], Is.EqualTo(ArrivalSessionCheck.RefusedReason));
            Assert.That(_asked, Is.EqualTo(1));
        }

        private async Task<(int Status, string Body)> PostAgent(UUID agent, string key)
        {
            AgentCircuitData circuit = new AgentCircuitData
            {
                AgentID = agent, SessionID = UUID.Random(), SecureSessionID = UUID.Random(), FirstName = "Test", LastName = "Avatar", CircuitCode = 777, CapsPath = UUID.Random().ToString(), child = true,
            };
            OSDMap args = circuit.PackAgentCircuitData();
            args["destination_handle"] = OSD.FromString(_scene.RegionInfo.RegionHandle.ToString());
            byte[] body = Encoding.UTF8.GetBytes(OSDParser.SerializeJsonString(args));
            string[] headers = { "Authorization: " + Util.GenerateHttpAuthorization(key), "Content-Type: application/json", "Content-Length: " + body.Length };

            return await RawHttp.Send(_port, "POST", "/agent/" + agent + "/" + _scene.RegionInfo.RegionHandle + "/", headers, body);
        }

        [Test]
        public async Task ARestChildAgentArrivalIsRefusedWhenTheUserServerDoesNotConfirmTheSession()
        {
            // The REST handler needs the module that serves /agent/ on this scene's server.
            Halcyon.Region.CoreModules.ServiceConnectors.Interregion.RESTInterregionComms comms = new Halcyon.Region.CoreModules.ServiceConnectors.Interregion.RESTInterregionComms();
            comms.Initialize_Unittest(_scene);
            comms.AddHTTPHandlers_Unittest();

            (int status, string body) = await PostAgent(UUID.Random(), "key");   // Initialize_Unittest's key

            Assert.That(status, Is.EqualTo(200));
            OSDMap answer = (OSDMap)OSDParser.DeserializeJson(body);
            Assert.That(answer["success"].AsBoolean(), Is.False);
            Assert.That(answer["reason"].AsString(), Is.EqualTo(ArrivalSessionCheck.RefusedReason));
            Assert.That(_asked, Is.EqualTo(1));
        }
    }
}
