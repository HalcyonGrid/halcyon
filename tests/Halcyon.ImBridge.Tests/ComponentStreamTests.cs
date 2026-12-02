using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Halcyon.ImBridge.Xmpp;
using NUnit.Framework;

namespace Halcyon.ImBridge.Tests
{
    /// <summary>
    /// The contract test of the component stream (brief 41 stage 1 item 2): the traps of docs/in-world-messaging.md section 12.1, each one pinned against a fake server that
    /// speaks what ejabberd speaks. It is the first line of defence for a future server upgrade, so every test names the trap it guards. The stream is hand-written on
    /// <c>System.Xml</c> (ADR messaging/0001 point 11); the server is <see cref="FakeXmppServer"/>.
    /// </summary>
    [TestFixture]
    public class ComponentStreamTests
    {
        private const string Secret = "component-test-secret-0123456789";
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

        private FakeXmppServer m_server;
        private ConcurrentQueue<XElement> m_stanzas;
        private CancellationTokenSource m_stop;
        private ComponentStream m_stream;
        private Task m_run;
        private Func<XElement, Task> m_handler;

        [SetUp]
        public void SetUp()
        {
            m_server = new FakeXmppServer(Secret);
            m_stanzas = new ConcurrentQueue<XElement>();
            m_stop = new CancellationTokenSource();
            m_handler = stanza =>
            {
                m_stanzas.Enqueue(stanza);
                return Task.CompletedTask;
            };
        }

        [TearDown]
        public void TearDown()
        {
            m_stop.Cancel();
            try
            {
                m_run?.Wait(TimeSpan.FromSeconds(5));
            }
            catch (AggregateException)
            {
            }
            m_server.Dispose();
            m_stop.Dispose();
        }

        private ComponentOptions Options(Action<ComponentOptions> change = null)
        {
            ComponentOptions options = new ComponentOptions
            {
                Host = "127.0.0.1",
                Port = m_server.Port,
                Domain = m_server.ComponentDomain,
                ServerDomain = "example.test",
                Secret = Secret,
                ReconnectMinimum = TimeSpan.FromMilliseconds(100),
                ReconnectMaximum = TimeSpan.FromMilliseconds(800),
                ConnectTimeout = TimeSpan.FromSeconds(5),
                WriteTimeout = TimeSpan.FromSeconds(5),
                CloseGrace = TimeSpan.FromMilliseconds(500),
                PingInterval = TimeSpan.Zero,
                PingTimeout = TimeSpan.FromMilliseconds(300),
            };
            change?.Invoke(options);
            return options;
        }

        private FakeConnection Start(Action<ComponentOptions> change = null)
        {
            m_stream = new ComponentStream(Options(change), m_handler);
            m_run = Task.Run(() => m_stream.RunAsync(m_stop.Token));
            FakeConnection connection = m_server.NextAuthenticated(Patience);

            // The server is authenticated when it has written <handshake/>; the stream is when it has read it, a moment later (a thread pool that is busy makes the moment long). A test that sends
            // straight after Start would otherwise be sending on a stream that is not yet connected and be told false.
            DateTime deadline = DateTime.UtcNow + Patience;
            while (!m_stream.IsConnected && DateTime.UtcNow < deadline)
                Thread.Sleep(1);
            return connection;
        }

        private async Task<XElement> NextStanza(string what)
        {
            DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            while (DateTime.UtcNow < deadline)
            {
                if (m_stanzas.TryDequeue(out XElement stanza))
                    return stanza;
                await Task.Delay(5);
            }
            Assert.Fail("no stanza arrived: " + what);
            return null;
        }

        private const string Chat = "<message from='a-abc@example.test/phone' to='bob.builder@avatars.example.test' type='chat'><body>hello</body></message>";

        // ---- the handshake ----------------------------------------------------------------------------------------------------------

        [Test]
        public void TheHandshakeIsTheLowercaseDigestOfTheDecimalStreamIdAndTheSecretAndTheHeaderNamesTheComponentDomainAndItsNamespace()
        {
            FakeConnection connection = Start();

            // The fake refuses an upper-case digest, as ejabberd does, so being authenticated is the proof that the digest was lowercase.
            Assert.That(connection.Authenticated, Is.True);
            Assert.That(m_server.RefusedHandshakes, Is.Empty);
            Assert.That(connection.StreamId, Does.Match("^[0-9]+$"), "ejabberd's stream id is a decimal number: nothing may assume a UUID");
            Assert.That(connection.Header, Does.Contain("to='" + m_server.ComponentDomain + "'").Or.Contain("to=\"" + m_server.ComponentDomain + "\""));
            Assert.That(connection.Header, Does.Contain("jabber:component:accept"));
            Assert.That(connection.Header, Does.Contain("http://etherx.jabber.org/streams"));
            Assert.That(() => m_stream.IsConnected, Is.True.After(2000, 10));
        }

        [Test]
        public void ThePeerNeverSeesAHeaderLeftWithoutItsClosingAngleBracket()
        {
            // The .NET writer keeps an element's start tag open until content follows; a header written that way is never seen by the server, which then waits for ever
            // (the fake answers only when it has the whole start tag, so reaching "authenticated" is the proof).
            FakeConnection connection = Start();
            Assert.That(connection.Header.TrimEnd(), Does.EndWith(">"));
            Assert.That(connection.Authenticated, Is.True);
        }

        [Test]
        public async Task AWrongSecretIsRefusedAndTheStreamKeepsTryingWithBackoffAndDeliversNothing()
        {
            m_stream = new ComponentStream(Options(o => o.Secret = "not-the-secret-at-all-0123456789"), m_handler);
            m_run = Task.Run(() => m_stream.RunAsync(m_stop.Token));

            DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            while (m_server.RefusedHandshakes.Count < 3 && DateTime.UtcNow < deadline)
                await Task.Delay(20);

            Assert.That(m_server.RefusedHandshakes.Count, Is.GreaterThanOrEqualTo(3), "it retries after a refusal");
            Assert.That(m_server.RefusedHandshakes, Has.All.EqualTo("wrong"));
            Assert.That(m_stream.IsConnected, Is.False);
            Assert.That(m_stanzas, Is.Empty);
        }

        // ---- reading --------------------------------------------------------------------------------------------------------------

        [Test]
        public async Task AStanzaIsDeliveredTheMomentItsEndTagArrivesNotWhenTheNextNodeDoes()
        {
            // The trap: XNode.ReadFromAsync leaves the reader on the node AFTER the stanza, so it waits for more bytes before it returns, and every stanza arrives one node
            // late. A complete stanza followed by silence must be delivered now.
            FakeConnection connection = Start();
            await connection.SendRawAsync(Chat);

            XElement stanza = await NextStanza("a complete stanza and then silence");
            Assert.That(stanza.Name, Is.EqualTo(Stanzas.Component + "message"));
            Assert.That(Stanzas.BodyOf(stanza), Is.EqualTo("hello"));
            Assert.That((string)stanza.Attribute("from"), Is.EqualTo("a-abc@example.test/phone"));
        }

        [Test]
        public async Task AStanzaWrittenOneByteAtATimeIsDeliveredOnceAndOnlyWhenItIsWhole()
        {
            FakeConnection connection = Start();
            await connection.SendOneByteSegmentsAsync(Chat.Substring(0, Chat.Length - 10));
            await Task.Delay(100);
            Assert.That(m_stanzas, Is.Empty, "half a stanza is not a stanza");

            await connection.SendOneByteSegmentsAsync(Chat.Substring(Chat.Length - 10));
            XElement stanza = await NextStanza("a stanza in one-byte segments");
            Assert.That(Stanzas.BodyOf(stanza), Is.EqualTo("hello"));
            await Task.Delay(100);
            Assert.That(m_stanzas, Is.Empty, "once");
        }

        [Test]
        public async Task TwoStanzasInOneSegmentAreBothDeliveredInOrder()
        {
            FakeConnection connection = Start();
            await connection.SendRawAsync("<message from='a@example.test' to='x@avatars.example.test'><body>one</body></message><message from='a@example.test' to='x@avatars.example.test'><body>two</body></message>");

            Assert.That(Stanzas.BodyOf(await NextStanza("the first of two")), Is.EqualTo("one"));
            Assert.That(Stanzas.BodyOf(await NextStanza("the second of two")), Is.EqualTo("two"));
        }

        [Test]
        public async Task AFourByteCharacterSplitAcrossSegmentsIsDecodedWhole()
        {
            FakeConnection connection = Start();
            byte[] all = Encoding.UTF8.GetBytes("<message from='a@example.test' to='x@avatars.example.test'><body>poo \U0001F4A9 end</body></message>");
            int emoji = Array.IndexOf(all, (byte)0xF0);
            await connection.SendBytesAsync(all[..(emoji + 2)]);
            await Task.Delay(50);
            await connection.SendBytesAsync(all[(emoji + 2)..]);

            Assert.That(Stanzas.BodyOf(await NextStanza("a split character")), Is.EqualTo("poo \U0001F4A9 end"));
        }

        [Test]
        public async Task WhitespaceKeepAlivesBetweenStanzasAreIgnoredAndEntitiesComeOutUnescaped()
        {
            FakeConnection connection = Start();
            await connection.SendRawAsync(" ");
            await connection.SendRawAsync("\n");
            await connection.SendRawAsync("<message from='a@example.test' to='x@avatars.example.test'><body>fish &amp; chips &lt;3</body></message> ");
            await connection.SendRawAsync("<message from='a@example.test' to='x@avatars.example.test'><body>after</body></message>");

            Assert.That(Stanzas.BodyOf(await NextStanza("the first")), Is.EqualTo("fish & chips <3"));
            Assert.That(Stanzas.BodyOf(await NextStanza("the second")), Is.EqualTo("after"));
            Assert.That(m_stanzas, Is.Empty);
        }

        [Test]
        public async Task EveryKindOfStanzaAServerSendsUnpromptedReachesTheHandlerIncludingABounce()
        {
            FakeConnection connection = Start();
            await connection.SendRawAsync("<iq type='get' id='d1' from='a-abc@example.test/p' to='avatars.example.test'><query xmlns='http://jabber.org/protocol/disco#info'/></iq>");
            await connection.SendRawAsync("<presence type='subscribe' from='a-abc@example.test' to='bob.builder@avatars.example.test'/>");
            await connection.SendRawAsync("<message type='error' from='a-abc@example.test' to='bob.builder@avatars.example.test' id='m1'><error type='cancel'><policy-violation xmlns='urn:ietf:params:xml:ns:xmpp-stanzas'/></error></message>");

            XElement iq = await NextStanza("iq get");
            Assert.That(iq.Name, Is.EqualTo(Stanzas.Component + "iq"));
            Assert.That(iq.Elements().Single().Name, Is.EqualTo(XNamespace.Get("http://jabber.org/protocol/disco#info") + "query"));
            Assert.That((await NextStanza("presence subscribe")).Name.LocalName, Is.EqualTo("presence"));
            XElement bounce = await NextStanza("error bounce");
            Assert.That(Stanzas.TypeOf(bounce), Is.EqualTo("error"));
        }

        [Test]
        public async Task AHandlerThatThrowsDoesNotEndTheStream()
        {
            int calls = 0;
            m_handler = stanza =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                    throw new InvalidOperationException("the handler failed");
                m_stanzas.Enqueue(stanza);
                return Task.CompletedTask;
            };
            FakeConnection connection = Start();
            await connection.SendRawAsync(Chat);
            await connection.SendRawAsync(Chat);

            Assert.That(Stanzas.BodyOf(await NextStanza("the second stanza")), Is.EqualTo("hello"));
            Assert.That(m_server.Connections, Is.EqualTo(1), "no reconnect: the stream was never touched");
        }

        // ---- hostile input: each ends the connection attempt, never the process ---------------------------------------------------------

        [TestCase("a stanza of 400 000 bytes that never ends")]
        [TestCase("a stanza nested forty deep")]
        [TestCase("a document type declaration")]
        [TestCase("ill-formed markup")]
        public async Task AHostileStanzaEndsThatConnectionAndTheStreamReconnectsAndNothingIsDelivered(string kind)
        {
            FakeConnection first = Start(o => o.MaxStanzaBytes = 100_000);
            string hostile = kind switch
            {
                "a stanza of 400 000 bytes that never ends" => "<message from='a@example.test' to='x@avatars.example.test'><body>" + new string('x', 400_000),
                "a stanza nested forty deep" => "<message from='a@example.test' to='x@avatars.example.test'>" + String.Concat(Enumerable.Repeat("<a>", 40)) + String.Concat(Enumerable.Repeat("</a>", 40)) + "</message>",
                "a document type declaration" => "<!DOCTYPE message [<!ENTITY e 'boom'>]><message from='a@example.test' to='x@avatars.example.test'><body>&e;</body></message>",
                _ => "<message from='a@example.test' to='x@avatars.example.test'><body>oops</message>",
            };
            try
            {
                await first.SendRawAsync(hostile);
            }
            catch (Exception e) when (e is System.IO.IOException || e is System.Net.Sockets.SocketException)
            {
                // the component may already have hung up on the oversized one
            }

            FakeConnection second = m_server.NextAuthenticated(Patience);
            Assert.That(second, Is.Not.SameAs(first), "a new connection after the hostile one: " + kind);
            Assert.That(m_stanzas, Is.Empty, "nothing hostile reached the handler");

            // And the new connection works.
            await second.SendRawAsync(Chat);
            Assert.That(Stanzas.BodyOf(await NextStanza("a stanza on the new connection")), Is.EqualTo("hello"));
        }

        // ---- writing --------------------------------------------------------------------------------------------------------------

        [Test]
        public async Task AMessageIsWrittenWithNoExplicitNamespaceAndLowerCaseAddressesAndTheServerSeesItWhole()
        {
            FakeConnection connection = Start();
            Assert.That(await m_stream.SendAsync(Stanzas.Message("Bob.Builder@Avatars.Example.Test", "A-ABC@Example.Test", "hi & <you>")), Is.True);

            Assert.That(await connection.WaitForReceivedAsync(r => r.Contains("</message>"), Patience), Is.True);
            string written = connection.Received;
            Assert.That(written, Does.Not.Contain("jabber:client"), "a stanza written with xmlns='jabber:client' is bounced by Prosody");
            Assert.That(written, Does.Not.Contain("xmlns"), "the header carries the namespace and nothing after it does");
            Assert.That(written, Does.Contain("bob.builder@avatars.example.test"));
            Assert.That(written, Does.Contain("a-abc@example.test"));
            Assert.That(written, Does.Not.Match("[A-Z]@"), "local parts are lowercase");
            Assert.That(XElement.Parse(written).Element("body")?.Value, Is.EqualTo("hi & <you>"));
        }

        [Test]
        public async Task AnInvalidXmlCharacterInABodyDoesNotEndTheStream()
        {
            FakeConnection connection = Start();

            // The builder removes it; a stanza that still holds one (built by hand) fails to serialise: that one send is false and the stream carries on.
            XElement raw = new XElement("message", new XAttribute("from", "bob.builder@avatars.example.test"), new XAttribute("to", "a-abc@example.test"), new XElement("body", "bell\u0007here"));
            Assert.That(await m_stream.SendAsync(raw), Is.False);
            Assert.That(await m_stream.SendAsync(Stanzas.Message("bob.builder@avatars.example.test", "a-abc@example.test", "bell\u0007here")), Is.True);

            Assert.That(await connection.WaitForReceivedAsync(r => r.Contains("</message>"), Patience), Is.True);
            Assert.That(connection.Received, Does.Contain("bellhere"));
            Assert.That(m_server.Connections, Is.EqualTo(1));
            Assert.That(m_stream.IsConnected, Is.True);
        }

        [Test]
        public async Task SendingWithNoConnectionIsFalseAndNothingIsQueued()
        {
            m_stream = new ComponentStream(Options(), m_handler);
            Assert.That(await m_stream.SendAsync(Stanzas.Message("bob.builder@avatars.example.test", "a-abc@example.test", "nobody home")), Is.False);
        }

        // ---- the connection comes and goes ----------------------------------------------------------------------------------------------

        [Test]
        public void AStreamErrorFollowedByAClosedSocketIsReconnectedWithBackoff()
        {
            Start();
            FakeConnection first = m_server.AllConnections[0];
            first.StreamErrorAsync("conflict").GetAwaiter().GetResult();
            FakeConnection second = m_server.NextAuthenticated(Patience);
            second.StreamErrorAsync("conflict").GetAwaiter().GetResult();
            FakeConnection third = m_server.NextAuthenticated(Patience);

            Assert.That(third, Is.Not.Null);
            DateTime[] times = m_server.AcceptedAt.ToArray();
            double firstGap = (times[1] - times[0]).TotalMilliseconds, secondGap = (times[2] - times[1]).TotalMilliseconds;
            TestContext.Out.WriteLine("reconnect gaps: " + firstGap + " ms, " + secondGap + " ms (minimum 100 ms, doubling, jitter 20%)");
            Assert.That(firstGap, Is.GreaterThanOrEqualTo(70));
            Assert.That(secondGap, Is.GreaterThanOrEqualTo(150), "the wait grew: the backoff doubles");
        }

        [Test]
        public void AResetConnectionIsReconnected()
        {
            FakeConnection first = Start();
            first.Abort();
            FakeConnection second = m_server.NextAuthenticated(Patience);
            Assert.That(second, Is.Not.SameAs(first));
            Assert.That(() => m_stream.IsConnected, Is.True.After(2000, 10), "the stream is connected again");
        }

        [Test]
        public async Task ABackoffThatReachedItsMaximumStartsAgainAtTheMinimumAfterAConnectionThatWorked()
        {
            Start(o => o.ReconnectMaximum = TimeSpan.FromMilliseconds(400));
            for (int i = 0; i < 4; i++)
            {
                m_server.AllConnections.Last().StreamErrorAsync("conflict").GetAwaiter().GetResult();
                m_server.NextAuthenticated(Patience);
            }

            // Four failures took the wait to its 400 ms ceiling; this connection delivers a stanza (it worked), so the next loss starts from 100 ms again.
            FakeConnection working = m_server.AllConnections.Last();
            await working.SendRawAsync(Chat);
            await NextStanza("the stanza of a working connection");
            DateTime before = DateTime.UtcNow;
            working.Abort();
            m_server.NextAuthenticated(Patience);
            Assert.That((DateTime.UtcNow - before).TotalMilliseconds, Is.LessThan(350), "the wait is back at the minimum");
        }

        [Test]
        public void AConnectionThatJustStopsIsDetectedByThePingAndReplaced()
        {
            FakeConnection first = Start(o =>
            {
                o.PingInterval = TimeSpan.FromMilliseconds(150);
                o.PingTimeout = TimeSpan.FromMilliseconds(300);
            });
            m_server.AnswersPings = false;   // the fake has stopped answering; the socket stays open, no FIN, no RST: the silent cut

            FakeConnection second = m_server.NextAuthenticated(TimeSpan.FromSeconds(5));
            Assert.That(second, Is.Not.SameAs(first), "the unanswered ping made the stream drop the connection and connect again");
            Assert.That(first.WaitForClosed(TimeSpan.FromSeconds(2)), Is.True, "the dead connection was closed, not left open");
        }

        [Test]
        public async Task AnsweredPingsKeepTheConnectionAndTheStreamPingsTheServerDomainNotTheComponent()
        {
            FakeConnection connection = Start(o =>
            {
                o.PingInterval = TimeSpan.FromMilliseconds(100);
                o.PingTimeout = TimeSpan.FromMilliseconds(500);
            });

            Assert.That(await connection.WaitForReceivedAsync(r => System.Text.RegularExpressions.Regex.Matches(r, "urn:xmpp:ping").Count >= 3, TimeSpan.FromSeconds(5)), Is.True);
            Assert.That(connection.Received, Does.Contain("to=\"example.test\""), "the ping is for the server's own domain");
            Assert.That(m_server.Connections, Is.EqualTo(1), "answered pings are no reason to reconnect");
        }

        // ---- the clean stop -------------------------------------------------------------------------------------------------------------

        [Test]
        public async Task ACleanStopSendsTheClosingTagAndTheStreamEndsWithoutAnError()
        {
            FakeConnection connection = Start();
            Assert.That(() => m_stream.IsConnected, Is.True.After(2000, 10), "the component has seen the server's handshake answer (a stop during the handshake has no stream to close)");
            m_stop.Cancel();

            Assert.That(await connection.WaitForReceivedAsync(r => r.Contains("</stream:stream>"), TimeSpan.FromSeconds(5)), Is.True, "</stream:stream> was written before the socket closed");
            Task finished = await Task.WhenAny(m_run, Task.Delay(TimeSpan.FromSeconds(5)));
            Assert.That(finished, Is.SameAs(m_run), "RunAsync ends once the stop is asked for");
            Assert.That(m_run.IsFaulted, Is.False);
            Assert.That(m_stream.IsConnected, Is.False);
            Assert.That(m_server.Connections, Is.EqualTo(1), "and it does not reconnect");
        }

        [Test]
        public async Task AStopWhileTheServerIsUnreachableEndsPromptly()
        {
            m_server.Dispose();
            m_stream = new ComponentStream(Options(), m_handler);
            m_run = Task.Run(() => m_stream.RunAsync(m_stop.Token));
            await Task.Delay(300);
            m_stop.Cancel();

            Task finished = await Task.WhenAny(m_run, Task.Delay(TimeSpan.FromSeconds(5)));
            Assert.That(finished, Is.SameAs(m_run));
        }
    }
}
