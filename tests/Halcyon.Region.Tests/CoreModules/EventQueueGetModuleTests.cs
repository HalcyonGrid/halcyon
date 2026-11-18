using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Caps = Halcyon.Framework.Communications.Capabilities.Caps;
using Halcyon.Framework.Servers;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.Capabilities;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// The event queue keeps the last batch it sent until a poll's <c>ack</c> names its id, and sends it again under the same id when the ack is older (ADR 0030 decision 10:
    /// a batch in flight on a connection a proxy or a network cut was lost). Real polls against the region's real listener, as a viewer sends them: a POST of an LLSD map
    /// <c>{ ack, done }</c>.
    /// </summary>
    [TestFixture]
    public class EventQueueGetModuleTests
    {
        private static readonly TimeSpan Quick = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan NothingComes = TimeSpan.FromMilliseconds(1500);

        private Scene m_scene;
        private BaseHttpServer m_server;
        private uint m_port;
        private EventQueueGetModule m_module;
        private Caps m_caps;
        private readonly UUID m_agent = UUID.Random();
        private HttpClient m_http;

        [SetUp]
        public void SetUp()
        {
            TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            m_port = (uint)((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            m_scene = SceneHelper.CreateScene((ushort)m_port, 1000, 1000);
            m_server = (BaseHttpServer)m_scene.CommsManager.HttpServer;
            m_server.HostName = "127.0.0.1";
            MainServer.AddHttpServer(m_server);
            MainServer.Instance = m_server;

            m_module = new EventQueueGetModule();
            m_module.AddRegion(m_scene);
            m_module.RegionLoaded(m_scene);

            m_caps = new Caps(m_server, UUID.Random().ToString(), m_agent, "test region");
            m_module.OnRegisterCaps(m_agent, m_caps);

            m_http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        }

        [TearDown]
        public void TearDown()
        {
            m_http.Dispose();
            MainServer.RemoveHttpServer(m_port);
            SceneHelper.TearDownScene(m_scene);
        }

        private string QueuePath
        {
            get { return m_caps.CapsHandlers["EventQueueGet"].RequestHandler.Path; }
        }

        private void Send(string name, int n)
        {
            OSDMap body = new OSDMap { { "n", new OSDInteger(n) } };
            Assert.That(m_module.Enqueue(m_module.BuildEvent(name, body), m_agent), Is.True);
        }

        private sealed class Answer
        {
            public int Status;
            public int Id;
            public List<string> Messages = new List<string>();
            public List<int> Numbers = new List<int>();
        }

        private static string Body(int? ack)
        {
            StringBuilder b = new StringBuilder("<llsd><map>");
            if (ack.HasValue)
                b.Append("<key>ack</key><integer>").Append(ack.Value).Append("</integer>");
            else
                b.Append("<key>ack</key><undef />");
            b.Append("<key>done</key><boolean>0</boolean></map></llsd>");
            return b.ToString();
        }

        private Task<Answer> PollAsync(int? ack, TimeSpan? limit = null)
        {
            return PollRawAsync(Body(ack), limit);
        }

        private async Task<Answer> PollRawAsync(string body, TimeSpan? limit)
        {
            using (CancellationTokenSource cts = new CancellationTokenSource(limit ?? Quick))
            {
                try
                {
                    HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:" + m_port + QueuePath)
                    {
                        Content = new StringContent(body, Encoding.UTF8, "application/llsd+xml")
                    };
                    using (HttpResponseMessage response = await m_http.SendAsync(request, cts.Token))
                    {
                        Answer answer = new Answer { Status = (int)response.StatusCode };
                        string text = await response.Content.ReadAsStringAsync();
                        if (answer.Status == 200)
                        {
                            OSDMap map = (OSDMap)OSDParser.DeserializeLLSDXml(text);
                            answer.Id = map["id"].AsInteger();
                            foreach (OSD ev in (OSDArray)map["events"])
                            {
                                OSDMap e = (OSDMap)ev;
                                answer.Messages.Add(e["message"].AsString());
                                answer.Numbers.Add(((OSDMap)e["body"])["n"].AsInteger());
                            }
                        }
                        return answer;
                    }
                }
                catch (OperationCanceledException)
                {
                    return null; // nothing came: the poll is still waiting at the server
                }
            }
        }

        private async Task<Answer> PollAnswered(int? ack)
        {
            Answer answer = await PollAsync(ack);
            Assert.That(answer, Is.Not.Null, "the poll was answered");
            return answer;
        }

        [Test]
        public async Task AFirstPollWithNoAckGetsTheQueuedEventsAndTheirId()
        {
            Send("One", 1);
            Send("Two", 2);

            Answer first = await PollAnswered(null);

            Assert.That(first.Status, Is.EqualTo(200));
            Assert.That(first.Numbers, Is.EqualTo(new[] { 1, 2 }));
        }

        [Test]
        public async Task ABatchThatWasNeverAckedIsSentAgainUnderTheSameId()
        {
            Send("One", 1);
            Send("Two", 2);
            Answer first = await PollAnswered(null);

            // The connection was cut before the viewer read it: it polls again with the ack it had before.
            Answer again = await PollAsync(null);

            Assert.That(again, Is.Not.Null, "the poll is answered at once with the batch in flight, not left waiting");
            Assert.That(again.Status, Is.EqualTo(200));
            Assert.That(again.Id, Is.EqualTo(first.Id), "the same id");
            Assert.That(again.Numbers, Is.EqualTo(first.Numbers), "the same events");
        }

        [Test]
        public async Task ABatchThatWasSentAfterAnEarlierOneIsSentAgainWhenTheAckIsTheEarlierId()
        {
            Send("One", 1);
            Answer first = await PollAnswered(null);
            Send("Two", 2);
            Answer second = await PollAnswered(first.Id);
            Assert.That(second.Numbers, Is.EqualTo(new[] { 2 }));

            Answer again = await PollAsync(first.Id);

            Assert.That(again, Is.Not.Null);
            Assert.That(again.Id, Is.EqualTo(second.Id));
            Assert.That(again.Numbers, Is.EqualTo(new[] { 2 }));
        }

        [Test]
        public async Task AnAckThatNamesTheBatchDropsItAndNothingIsSentAgain()
        {
            Send("One", 1);
            Answer first = await PollAnswered(null);

            Task<Answer> acked = PollAsync(first.Id, NothingComes);

            Assert.That(await acked, Is.Null, "the batch was acknowledged and nothing else is queued: the poll waits");
        }

        [Test]
        public async Task AfterAnAckTheNextEventGoesOutAloneUnderANewId()
        {
            Send("One", 1);
            Answer first = await PollAnswered(null);
            Task<Answer> waiting = PollAsync(first.Id);
            await Task.Delay(200);

            Send("Two", 2);
            Answer second = await waiting;

            Assert.That(second, Is.Not.Null);
            Assert.That(second.Numbers, Is.EqualTo(new[] { 2 }), "the acknowledged event is not in it");
            Assert.That(second.Id, Is.Not.EqualTo(first.Id));
        }

        [Test]
        public async Task AFurtherPollAfterTheAckedBatchIsNotRedelivered()
        {
            Send("One", 1);
            Answer first = await PollAnswered(null);
            Send("Two", 2);
            Answer second = await PollAnswered(first.Id);

            Task<Answer> third = PollAsync(second.Id, NothingComes);

            Assert.That(await third, Is.Null);
        }

        [Test]
        public async Task EventsQueuedWhileABatchIsInFlightWaitForItsAckAndGoOutAfterIt()
        {
            Send("One", 1);
            Answer first = await PollAnswered(null);
            Send("Two", 2);

            // The viewer never got batch one; the resend is exactly batch one, and two is not mixed into it (a batch is sent under one id, always the same events).
            Answer again = await PollAnswered(null);
            Assert.That(again.Id, Is.EqualTo(first.Id));
            Assert.That(again.Numbers, Is.EqualTo(new[] { 1 }));

            Answer next = await PollAnswered(first.Id);
            Assert.That(next.Numbers, Is.EqualTo(new[] { 2 }));
        }

        [Test]
        public async Task AnAckForAnIdItWasNeverSentDoesNotDropTheBatchInFlight()
        {
            Send("One", 1);
            Answer first = await PollAnswered(null);

            Answer again = await PollAnswered(first.Id + 12345);

            Assert.That(again.Id, Is.EqualTo(first.Id));
            Assert.That(again.Numbers, Is.EqualTo(new[] { 1 }));
        }

        [Test]
        public async Task AnAckWithNothingInFlightIsIgnored()
        {
            Task<Answer> waiting = PollAsync(424242, NothingComes);

            Assert.That(await waiting, Is.Null, "no batch, so no resend and no error");
        }

        [Test]
        public async Task AMalformedBodyIsAPollWithNoAck()
        {
            Send("One", 1);
            Answer first = await PollAnswered(null);

            Answer again = await PollRawAsync("this is not llsd", Quick);

            Assert.That(again, Is.Not.Null);
            Assert.That(again.Id, Is.EqualTo(first.Id));
        }

        [Test]
        public async Task ASecondPollWhileOneWaitsAnswersTheFirstAndTheSecondTakesOver()
        {
            Task<Answer> firstPoll = PollAsync(null);
            await Task.Delay(300);
            Task<Answer> secondPoll = PollAsync(null);

            Answer replaced = await firstPoll;
            Assert.That(replaced, Is.Not.Null, "the poll that was replaced is answered, not left open");
            Assert.That(replaced.Status, Is.EqualTo(502), "as a poll that timed out: the viewer polls again");

            Send("One", 1);
            Answer delivered = await secondPoll;
            Assert.That(delivered.Numbers, Is.EqualTo(new[] { 1 }));
        }

        [Test]
        public async Task ABatchInFlightIsDroppedWhenTheAgentsCapabilitiesAreDeregistered()
        {
            Send("One", 1);
            await PollAnswered(null);
            Task<Answer> waiting = PollAsync(null);
            Answer resent = await waiting; // batch one again
            Assert.That(resent.Numbers, Is.EqualTo(new[] { 1 }));

            m_module.OnDeregisterCaps(m_agent, m_caps);

            Assert.That(m_module.Enqueue(m_module.BuildEvent("Late", new OSDMap { { "n", new OSDInteger(9) } }), m_agent), Is.False,
                "the agent has no queue any more, so nothing is kept for them");
        }

        [Test]
        public async Task APollThatWaitsGetsA404WhenTheRegionIsRemoved()
        {
            Task<Answer> waiting = PollAsync(null);
            await Task.Delay(300);

            m_module.RemoveRegion(m_scene);

            Answer answer = await waiting;
            Assert.That(answer, Is.Not.Null, "the waiting poll was answered when the region went");
            Assert.That(answer.Status, Is.EqualTo(404));
        }

        [Test]
        public async Task AViewerWhoseFirstTwoResponsesAreLostStillGetsItsFirstBatchAndKeepsGettingEvents()
        {
            Send("One", 1);
            await PollAnswered(null);                  // lost
            Answer second = await PollAnswered(null);  // lost
            Answer third = await PollAnswered(null);   // arrives
            Assert.That(third.Numbers, Is.EqualTo(new[] { 1 }), "the first batch was not given up");
            Assert.That(third.Id, Is.EqualTo(second.Id));

            Send("Two", 2);
            Answer next = await PollAnswered(third.Id);
            Assert.That(next.Numbers, Is.EqualTo(new[] { 2 }));

            Answer again = await PollAnswered(third.Id); // its response was lost: sent again, because the viewer acks
            Assert.That(again.Id, Is.EqualTo(next.Id));
            Assert.That(again.Numbers, Is.EqualTo(new[] { 2 }));
        }

        [Test]
        public async Task AClientThatNeverAcksIsNotRepeatedAtForever()
        {
            Send("One", 1);
            for (int n = 0; n < 3; n++)
                Assert.That((await PollAnswered(null)).Numbers, Is.EqualTo(new[] { 1 }));

            Task<Answer> fourth = PollAsync(null, NothingComes);

            Assert.That(await fourth, Is.Null, "the first batch went out three times and is not kept any longer");
        }

        [Test]
        public async Task TakingAViewerForOneThatDoesNotAckIsLoggedWithCountsAndNoEventContents()
        {
            using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Info))
            {
                Send("SecretChatLine", 123456);
                await PollAnswered(null);
                await PollAnswered(null);
                Answer last = await PollAnswered(null);
                Send("Two", 2);
                await PollAnswered(last.Id);

                List<string> eq = log.Messages.Where(m => m.Contains("[EVENTQUEUE]")).ToList();
                List<string> demoted = eq.Where(m => m.Contains("has not acknowledged")).ToList();
                Assert.That(demoted, Has.Count.EqualTo(1), "once, at the change");
                Assert.That(demoted[0], Does.Contain(m_agent.ToString()).And.Contain("test region"));
                List<string> restored = eq.Where(m => m.Contains("acknowledged a batch")).ToList();
                Assert.That(restored, Has.Count.EqualTo(1), "and once when it acks");
                AssertNoContents(eq);
            }
        }

        [Test]
        public async Task GivingUpOnABatchIsLoggedWithCountsAndNoEventContents()
        {
            using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Info))
            {
                Send("One", 1);
                Answer first = await PollAnswered(null);
                Send("SecretChatLine", 123456);
                await PollAnswered(first.Id); // acks: this viewer acks
                for (int n = 0; n < 3; n++)
                    await PollAnswered(first.Id); // the batch with the second event sent again, three times
                Assert.That(await PollAsync(first.Id, NothingComes), Is.Null, "given up");

                List<string> gaveUp = log.Messages.Where(m => m.Contains("[EVENTQUEUE]") && m.Contains("gave up")).ToList();
                Assert.That(gaveUp, Has.Count.EqualTo(1));
                Assert.That(gaveUp[0], Does.Contain(m_agent.ToString()).And.Contain("test region").And.Contain("1 event"));
                AssertNoContents(log.Messages);
            }
        }

        private void AssertNoContents(IEnumerable<string> messages)
        {
            foreach (string message in messages)
            {
                Assert.That(message, Does.Not.Contain("SecretChatLine"));
                Assert.That(message, Does.Not.Contain("123456"));
                Assert.That(message, Does.Not.Contain(QueuePath), "a capability URL is a bearer secret");
            }
        }
    }
}
