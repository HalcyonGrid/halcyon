using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Halcyon.ImBridge.Tests
{
    /// <summary>
    /// An XMPP server's component listener, in process on a free port, speaking what ejabberd speaks (docs/in-world-messaging.md section 12.1): the stream header with a
    /// decimal <c>id</c> and no <c>stream:features</c>, a handshake that accepts only the <b>lowercase</b> digest of <c>id + secret</c> (an upper-case one is
    /// <c>not-authorized</c> and the stream is closed, as ejabberd does), and the <c>check_from</c> refusal of a stanza from another domain (<c>invalid-from</c>, then
    /// close). A test drives it: it sends bytes in any segmentation, goes silent, answers or does not answer a ping, sends a stream error, and reads back exactly what the
    /// component wrote. A test class, not a mock of an interface (AGENTS.md rule 2).
    /// </summary>
    internal sealed class FakeXmppServer : IDisposable
    {
        public const string ComponentNamespace = "jabber:component:accept";

        private readonly TcpListener m_listener;
        private readonly CancellationTokenSource m_stop = new CancellationTokenSource();
        private readonly BlockingCollection<FakeConnection> m_accepted = new BlockingCollection<FakeConnection>();
        private readonly List<FakeConnection> m_all = new List<FakeConnection>();

        public FakeXmppServer(string secret, string componentDomain = "avatars.example.test")
        {
            Secret = secret;
            ComponentDomain = componentDomain;
            m_listener = new TcpListener(IPAddress.Loopback, 0);
            m_listener.Start();
            Port = ((IPEndPoint)m_listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptLoop);
        }

        public int Port { get; }
        public string Secret { get; }
        public string ComponentDomain { get; }

        /// <summary>Whether the fake answers an <c>iq get</c> ping to its own domain (a test turns it off to make a connection that just stops).</summary>
        public bool AnswersPings { get; set; } = true;

        /// <summary>The time each connection was accepted, in order (for the backoff test).</summary>
        public ConcurrentQueue<DateTime> AcceptedAt { get; } = new ConcurrentQueue<DateTime>();

        /// <summary>Every handshake that was refused, by its reason (<c>upper-case</c>, <c>wrong</c>).</summary>
        public ConcurrentQueue<string> RefusedHandshakes { get; } = new ConcurrentQueue<string>();

        public int Connections { get { lock (m_all) return m_all.Count; } }

        public FakeConnection[] AllConnections { get { lock (m_all) return m_all.ToArray(); } }

        /// <summary>The next connection that has completed its handshake.</summary>
        public FakeConnection NextAuthenticated(TimeSpan timeout)
        {
            if (!m_accepted.TryTake(out FakeConnection connection, timeout))
                throw new TimeoutException("no component connected and authenticated within " + timeout);
            return connection;
        }

        private async Task AcceptLoop()
        {
            try
            {
                while (!m_stop.IsCancellationRequested)
                {
                    TcpClient client = await m_listener.AcceptTcpClientAsync(m_stop.Token);
                    AcceptedAt.Enqueue(DateTime.UtcNow);
                    FakeConnection connection = new FakeConnection(this, client);
                    lock (m_all)
                        m_all.Add(connection);
                    _ = Task.Run(() => connection.RunAsync(m_accepted));
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }

        public void Dispose()
        {
            m_stop.Cancel();
            m_listener.Stop();
            foreach (FakeConnection connection in AllConnections)
                connection.Dispose();
        }

        internal static string Digest(string id, string secret, bool upperCase = false)
        {
            string hex = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(id + secret)));
            return upperCase ? hex : hex.ToLowerInvariant();
        }
    }

    /// <summary>One accepted connection of <see cref="FakeXmppServer"/>.</summary>
    internal sealed class FakeConnection : IDisposable
    {
        private readonly FakeXmppServer m_server;
        private readonly TcpClient m_client;
        private readonly NetworkStream m_net;
        private readonly StringBuilder m_received = new StringBuilder();
        private readonly object m_lock = new object();
        private readonly ManualResetEventSlim m_closed = new ManualResetEventSlim();

        public FakeConnection(FakeXmppServer server, TcpClient client)
        {
            m_server = server;
            m_client = client;
            m_net = client.GetStream();
        }

        /// <summary>The stream id the fake gave (a decimal number, as ejabberd's is).</summary>
        public string StreamId { get; } = Random.Shared.NextInt64(1_000_000_000L, 9_999_999_999L).ToString();

        /// <summary>The header the component sent, as text.</summary>
        public string Header { get; private set; } = String.Empty;

        /// <summary>When true, nothing the component writes is read and nothing is answered: a connection that has just stopped.</summary>
        public bool Silent { get; set; }

        public bool Authenticated { get; private set; }

        public bool IsClosed { get { return m_closed.IsSet; } }

        /// <summary>Everything the component wrote after the handshake, as text.</summary>
        public string Received { get { lock (m_lock) return m_received.ToString(); } }

        public bool Closing { get; private set; }

        internal async Task RunAsync(BlockingCollection<FakeConnection> accepted)
        {
            try
            {
                // The component opens the stream; the server answers its header only when it has the whole start tag (a tag left unfinished is silence).
                string header = await ReadUntilAsync(text => Regex.IsMatch(text, "<stream:stream[^>]*>"));
                Header = header;
                await SendRawAsync("<?xml version='1.0'?><stream:stream xmlns:stream='http://etherx.jabber.org/streams' xmlns='" + FakeXmppServer.ComponentNamespace
                    + "' from='" + m_server.ComponentDomain + "' id='" + StreamId + "'>");

                string handshake = await ReadUntilAsync(text => text.Contains("</handshake>", StringComparison.Ordinal) || text.Contains("<handshake/>", StringComparison.Ordinal));
                Match digest = Regex.Match(handshake, "<handshake[^>]*>([^<]*)</handshake>");
                string supplied = digest.Success ? digest.Groups[1].Value : String.Empty;
                if (supplied != FakeXmppServer.Digest(StreamId, m_server.Secret))
                {
                    m_server.RefusedHandshakes.Enqueue(String.Equals(supplied, FakeXmppServer.Digest(StreamId, m_server.Secret, upperCase: true), StringComparison.Ordinal) ? "upper-case" : "wrong");
                    await StreamErrorAsync("not-authorized");
                    return;
                }

                Authenticated = true;
                await SendRawAsync("<handshake/>");
                accepted.Add(this);

                await ReadLoopAsync();
            }
            catch (Exception e) when (e is IOException || e is ObjectDisposedException || e is SocketException || e is OperationCanceledException || e is InvalidOperationException)
            {
            }
            finally
            {
                m_closed.Set();
            }
        }

        private async Task<string> ReadUntilAsync(Func<string, bool> done)
        {
            StringBuilder text = new StringBuilder();
            byte[] buffer = new byte[4096];
            while (true)
            {
                int read = await m_net.ReadAsync(buffer);
                if (read == 0)
                    throw new IOException("the component closed the connection");
                text.Append(Encoding.UTF8.GetString(buffer, 0, read));
                if (done(text.ToString()))
                    return text.ToString();
            }
        }

        private async Task ReadLoopAsync()
        {
            byte[] buffer = new byte[4096];
            Decoder decoder = Encoding.UTF8.GetDecoder();
            while (true)
            {
                int read = await m_net.ReadAsync(buffer);
                if (read == 0)
                    return;
                if (Silent)
                    continue;

                char[] chars = new char[buffer.Length + 4];
                string text = new string(chars, 0, decoder.GetChars(buffer, 0, read, chars, 0));
                string seenNow;
                lock (m_lock)
                {
                    m_received.Append(text);
                    seenNow = m_received.ToString();
                }

                if (seenNow.Contains("</stream:stream>", StringComparison.Ordinal) && !Closing)
                {
                    // A clean close from the component is answered with ours, as a server does.
                    Closing = true;
                    await SendRawAsync("</stream:stream>");
                    return;
                }

                // check_from: a stanza from a domain that is not the component's own is refused and the stream is closed.
                foreach (Match from in Regex.Matches(text, "<(?:message|presence|iq)\\b[^>]*\\bfrom=(['\"])([^'\"]*)\\1"))
                {
                    string domain = from.Groups[2].Value.Split('/')[0];
                    int at = domain.IndexOf('@');
                    if (at >= 0)
                        domain = domain.Substring(at + 1);
                    if (!String.Equals(domain, m_server.ComponentDomain, StringComparison.Ordinal))
                    {
                        await StreamErrorAsync("invalid-from");
                        return;
                    }
                }

                // A ping to the server's own domain is answered (the application-level check of H4) unless the test said the fake has stopped.
                foreach (Match ping in Regex.Matches(text, "<iq\\b[^>]*\\bid=(['\"])([^'\"]+)\\1[^>]*\\btype=(['\"])get\\3[^>]*><ping\\b"))
                {
                    if (m_server.AnswersPings)
                        await SendRawAsync("<iq type='result' id='" + ping.Groups[2].Value + "'/>");
                }
                foreach (Match ping in Regex.Matches(text, "<iq\\b[^>]*\\btype=(['\"])get\\1[^>]*\\bid=(['\"])([^'\"]+)\\2[^>]*><ping\\b"))
                {
                    if (m_server.AnswersPings)
                        await SendRawAsync("<iq type='result' id='" + ping.Groups[3].Value + "'/>");
                }
            }
        }

        /// <summary>Writes text as one segment.</summary>
        public async Task SendRawAsync(string text)
        {
            await SendBytesAsync(Encoding.UTF8.GetBytes(text));
        }

        public async Task SendBytesAsync(byte[] bytes)
        {
            await m_net.WriteAsync(bytes);
            await m_net.FlushAsync();
        }

        /// <summary>Writes text one byte at a time, with a short pause between bytes, so no two bytes share a segment.</summary>
        public async Task SendOneByteSegmentsAsync(string text, int pauseMilliseconds = 1)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            foreach (byte b in bytes)
            {
                await SendBytesAsync(new[] { b });
                await Task.Delay(pauseMilliseconds);
            }
        }

        /// <summary>A stream error and the closing tag, as a server sends before it closes.</summary>
        public async Task StreamErrorAsync(string condition)
        {
            await SendRawAsync("<stream:error><" + condition + " xmlns='urn:ietf:params:xml:ns:xmpp-streams'/></stream:error></stream:stream>");
            m_client.Close();
        }

        /// <summary>A reset: the socket is closed with a linger of zero, which sends RST.</summary>
        public void Abort()
        {
            m_client.LingerState = new LingerOption(true, 0);
            m_client.Close();
        }

        public async Task<bool> WaitForReceivedAsync(Func<string, bool> condition, TimeSpan timeout)
        {
            DateTime deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                if (condition(Received))
                    return true;
                await Task.Delay(10);
            }
            return condition(Received);
        }

        public bool WaitForClosed(TimeSpan timeout)
        {
            return m_closed.Wait(timeout);
        }

        public void Dispose()
        {
            try
            {
                m_client.Close();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }
}
