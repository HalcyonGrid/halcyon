using System;
using System.Collections;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Communications.Clients;
using Halcyon.Framework.Servers.HttpServer;
using LibreMetaverse;
using NUnit.Framework;
using XmlRpcCore;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// A region's two calls to the user server about a held avatar (ADR 0048 points 5, 6 and 8, A8 stage 4) against a real HTTP server standing in for the user server: what is on the wire (the method's own
    /// path, the grid key in the <c>Authorization</c> header, the members) and what the region makes of every answer. A user server of 10.0.x has no such method: it answers a fault or a <c>404</c>, which is "no
    /// answer", never an exception.
    /// </summary>
    [TestFixture]
    public class HeldSessionClientTests
    {
        private const string Key = "a-real-grid-key";

        private BaseHttpServer m_server;
        private int m_port;
        private string Url { get { return "http://127.0.0.1:" + m_port + "/"; } }
        private Hashtable m_seen;
        private string m_seenMethod;
        private string m_seenAuthorization;
        private XmlRpcResponse m_answer;
        private int m_calls;

        [SetUp]
        public void Start()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            m_port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            m_seen = null;
            m_seenMethod = null;
            m_calls = 0;
            m_answer = Answer("ok");
            m_server = new BaseHttpServer((uint)m_port, IPAddress.Loopback);
            foreach (string method in new[] { "agent_held", "agent_session_ended" })
            {
                string name = method;
                m_server.AddStreamHandler(new XmlRpcStreamHandler("POST", Util.XmlRpcRequestPrefix(name), (request, remote) =>
                {
                    Interlocked.Increment(ref m_calls);
                    m_seenMethod = name;
                    m_seen = (Hashtable)request.Params[0];
                    return m_answer;
                })
                {
                    Authorize = headers =>
                    {
                        m_seenAuthorization = headers["Authorization"];
                        return Util.CheckHttpAuthorization(Key, headers);
                    },
                });
            }
            m_server.Start();
        }

        [TearDown]
        public void Stop()
        {
            m_server.Stop();
        }

        private static XmlRpcResponse Answer(string result)
        {
            return new XmlRpcResponse { Value = new Hashtable { ["result"] = result } };
        }

        [Test]
        public void AgentHeldIsPostedToItsOwnPathWithTheGridKeyAndTheMembersTheUserServerReads()
        {
            UUID agent = UUID.Random(), session = UUID.Random();

            HeldListing listing = HeldSessionClient.ReportHeld(Url, agent, session, 1099511628032000UL, TimeSpan.FromMilliseconds(12345), Key);

            Assert.That(listing, Is.EqualTo(HeldListing.Listed));
            Assert.That(m_seenMethod, Is.EqualTo("agent_held"));
            Assert.That(m_seenAuthorization, Is.EqualTo(Util.GenerateHttpAuthorization(Key)));
            Assert.That(m_seen["agent_id"], Is.EqualTo(agent.ToString()));
            Assert.That(m_seen["session_id"], Is.EqualTo(session.ToString()));
            Assert.That(m_seen["region_handle"], Is.EqualTo("1099511628032000"), "a handle is a string, as in every other call");
            Assert.That(m_seen["time_left_ms"], Is.EqualTo("12345"));
        }

        [Test]
        public void StaleIsStaleAndAnythingElseThatIsNotOkIsNoAnswer()
        {
            m_answer = Answer("stale");
            Assert.That(HeldSessionClient.ReportHeld(Url, UUID.Random(), UUID.Random(), 1, TimeSpan.FromSeconds(1), Key), Is.EqualTo(HeldListing.Stale));

            m_answer = Answer("something else");
            Assert.That(HeldSessionClient.ReportHeld(Url, UUID.Random(), UUID.Random(), 1, TimeSpan.FromSeconds(1), Key), Is.EqualTo(HeldListing.NoAnswer));

            m_answer = new XmlRpcResponse { Value = "not a struct" };
            Assert.That(HeldSessionClient.ReportHeld(Url, UUID.Random(), UUID.Random(), 1, TimeSpan.FromSeconds(1), Key), Is.EqualTo(HeldListing.NoAnswer));
        }

        [Test]
        public void AFaultFromAUserServerOfTheKindThatHasNoSuchMethodIsNoAnswerAndNotAnException()
        {
            m_answer = XmlRpcFault.Create(-32601, "method not found");

            HeldListing listing = HeldSessionClient.ReportHeld(Url, UUID.Random(), UUID.Random(), 1, TimeSpan.FromSeconds(1), Key);

            Assert.That(listing, Is.EqualTo(HeldListing.NoAnswer));
        }

        [Test]
        public void AUserServerWithNoHandlerForTheMethodAnswers404AndThatIsNoAnswer()
        {
            m_server.Stop();
            m_server = new BaseHttpServer((uint)m_port, IPAddress.Loopback);
            m_server.Start();   // nothing registered: what a user server of 10.0.x does

            Assert.That(HeldSessionClient.ReportHeld(Url, UUID.Random(), UUID.Random(), 1, TimeSpan.FromSeconds(1), Key), Is.EqualTo(HeldListing.NoAnswer));
            Assert.That(HeldSessionClient.ReportSessionEnded(Url, UUID.Random(), UUID.Random(), 1, "m", Key), Is.False);
        }

        [Test]
        public void AUserServerThatIsNotThereIsNoAnswerInsideTheTimeout()
        {
            m_server.Stop();
            DateTime start = DateTime.UtcNow;

            Assert.That(HeldSessionClient.ReportHeld(Url, UUID.Random(), UUID.Random(), 1, TimeSpan.FromSeconds(1), Key, 1000), Is.EqualTo(HeldListing.NoAnswer));
            Assert.That(HeldSessionClient.ReportSessionEnded(Url, UUID.Random(), UUID.Random(), 1, "m", Key, 1000), Is.False);
            Assert.That(DateTime.UtcNow - start, Is.LessThan(TimeSpan.FromSeconds(5)));
        }

        [Test]
        public void ANegativeTimeLeftIsSentAsZero()
        {
            HeldSessionClient.ReportHeld(Url, UUID.Random(), UUID.Random(), 1, TimeSpan.FromSeconds(-4), Key);

            Assert.That(m_seen["time_left_ms"], Is.EqualTo("0"));
        }

        [Test]
        public void AgentSessionEndedCarriesTheMessageCutToTheLimitAndIsTrueWhenTheUserServerTookIt()
        {
            UUID agent = UUID.Random(), session = UUID.Random();

            bool told = HeldSessionClient.ReportSessionEnded(Url, agent, session, 77, new string('é', 1000), Key);

            Assert.That(told, Is.True);
            Assert.That(m_seenMethod, Is.EqualTo("agent_session_ended"));
            Assert.That(m_seenAuthorization, Is.EqualTo(Util.GenerateHttpAuthorization(Key)));
            Assert.That(m_seen["agent_id"], Is.EqualTo(agent.ToString()));
            Assert.That(m_seen["session_id"], Is.EqualTo(session.ToString()));
            Assert.That(m_seen["region_handle"], Is.EqualTo("77"));
            Assert.That(((string)m_seen["message"]).Length, Is.EqualTo(HeldSessionClient.MaxMessageCharacters));

            m_answer = Answer("stale");
            Assert.That(HeldSessionClient.ReportSessionEnded(Url, agent, session, 77, null, Key), Is.True, "stale is an answer: the user server took it");
            Assert.That(m_seen["message"], Is.Null.Or.Empty, "an empty string may come out of an XML-RPC read as no member: the user server takes both as no message");
        }

        [Test]
        public void AWrongGridKeyIsRefusedByTheUserServerAndIsNoAnswerHere()
        {
            Assert.That(HeldSessionClient.ReportHeld(Url, UUID.Random(), UUID.Random(), 1, TimeSpan.FromSeconds(1), "another-key"), Is.EqualTo(HeldListing.NoAnswer));
            Assert.That(m_calls, Is.EqualTo(0));
        }
    }
}
