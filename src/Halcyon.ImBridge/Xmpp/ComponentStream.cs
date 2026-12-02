using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using log4net;

namespace Halcyon.ImBridge.Xmpp
{
    /// <summary>
    /// The bridge's XEP-0114 component stream, written by hand on sockets and <c>System.Xml</c> (ADR messaging/0001 point 11: no XMPP library), following
    /// docs/in-world-messaging.md section 12.1. One instance holds one connection at a time and makes it again when it ends, with a backoff of
    /// <see cref="ComponentOptions.ReconnectMinimum"/> doubling to <see cref="ComponentOptions.ReconnectMaximum"/> (reset by a connection that worked). Every instance of the bridge
    /// connects as the same component, there is no lock and no standby (ADR messaging/0001 Amendment 1, owner decision (a)).
    /// <para>
    /// The traps it is written around, each pinned by <c>ComponentStreamTests</c>: the digest is the <b>lowercase</b> hex SHA-1 of the stream id and the secret (ejabberd refuses upper
    /// case); the stream id is whatever the server sends (a decimal number on ejabberd, a UUID on Prosody); a stanza is read with <c>ReadSubtree</c> and handed on the moment
    /// its end tag arrives (<c>XNode.ReadFromAsync</c> would wait for the node after it); the header is written complete (a start tag left open is never seen by the
    /// server); a stanza is written whole in one flush with no explicit namespace; a stanza that cannot be serialised (an invalid XML character) fails that one send and
    /// not the stream; an XML exception, an I/O exception or a disposed socket all mean "this connection ended"; a stanza over <see cref="ComponentOptions.MaxStanzaBytes"/> or
    /// nested deeper than <see cref="ComponentOptions.MaxStanzaDepth"/> ends the connection and is never delivered; a DTD is prohibited. <c>XmlReader.ReadAsync</c> takes no
    /// cancellation token, so a read is ended by closing the socket.
    /// </para>
    /// <para>
    /// A clean stop writes <c>&lt;/stream:stream&gt;</c> and waits a moment for the server's own before the socket closes. An application-level ping to the server's domain
    /// (<see cref="ComponentOptions.PingInterval"/>) drops a connection whose peer has gone silent without a reset, which the TCP stack would take a minute or more to notice;
    /// whether the server answers a component's ping is the container test's to show. The handler is awaited in order for each stanza; it is given the stanza in the
    /// component namespace and its exceptions are logged by type and do not end the stream.
    /// </para>
    /// <para>No log line carries a body, a name, an address of a phone or the secret: ids and exception types only.</para>
    /// </summary>
    internal sealed class ComponentStream
    {
        private static readonly ILog Log = LogManager.GetLogger(typeof(ComponentStream));
        private const string StreamsNamespace = "http://etherx.jabber.org/streams";
        private const string XmlnsNamespace = "http://www.w3.org/2000/xmlns/";

        private readonly ComponentOptions m_options;
        private readonly Func<XElement, Task> m_handler;
        private readonly ConcurrentDictionary<string, TaskCompletionSource<bool>> m_pings = new ConcurrentDictionary<string, TaskCompletionSource<bool>>();
        private volatile Connection m_current;

        /// <summary>The socket of the connection this copy holds now, or null (the test that reads the keep-alive options back).</summary>
        internal System.Net.Sockets.Socket CurrentSocket { get { return m_current?.Client.Client; } }
        private long m_pingCounter;
        private volatile bool m_worked;

        public ComponentStream(ComponentOptions options, Func<XElement, Task> handler)
        {
            m_options = options;
            m_handler = handler;
        }

        /// <summary>Whether a connection is open and authenticated right now. For a log line and an operator, never for a health endpoint (AGENTS.md rule 10).</summary>
        public bool IsConnected
        {
            get
            {
                Connection connection = m_current;
                return connection != null && connection.Authenticated && !connection.IsClosed;
            }
        }

        /// <summary>
        /// Holds the stream until <paramref name="stopping"/> is cancelled: connects, reads, and connects again after a loss. Never throws for a failed connection; returns
        /// after a clean stop (which wrote the closing tag) or at once if the stop came first.
        /// </summary>
        public async Task RunAsync(CancellationToken stopping)
        {
            TimeSpan wait = m_options.ReconnectMinimum;
            while (!stopping.IsCancellationRequested)
            {
                m_worked = false;
                try
                {
                    await RunOneConnectionAsync(stopping).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stopping.IsCancellationRequested)
                {
                    break;
                }
                catch (InvalidDataException e)
                {
                    // Our own sentences (the server refused the handshake, sent a stream error, a stanza too deep): the only peer text in them is a condition name, checked in Condition().
                    Log.Warn("[IM BRIDGE] The XMPP stream ended: " + e.Message);
                }
                catch (Exception e)
                {
                    Log.Warn("[IM BRIDGE] The XMPP stream ended: " + e.GetType().Name);
                }
                finally
                {
                    m_current = null;
                }

                if (stopping.IsCancellationRequested)
                    break;

                // A connection that delivered something worked, so the next loss starts again from the minimum; one that was refused or dropped at once does not.
                if (m_worked)
                    wait = m_options.ReconnectMinimum;

                TimeSpan jittered = TimeSpan.FromMilliseconds(wait.TotalMilliseconds * (0.8 + Random.Shared.NextDouble() * 0.4));
                Log.Info("[IM BRIDGE] The XMPP stream is down; trying again in " + (int)jittered.TotalMilliseconds + " ms.");
                try
                {
                    await Task.Delay(jittered, stopping).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                wait = TimeSpan.FromMilliseconds(Math.Min(m_options.ReconnectMaximum.TotalMilliseconds, wait.TotalMilliseconds * 2));
            }
        }

        /// <summary>
        /// Writes one stanza as one unit. False when there is no connection, when the stanza cannot be serialised (the stream carries on) or when the write fails or times out (the
        /// connection is given up as dead and made again). Nothing is queued: a stanza sent while the stream is down is lost, and the caller says so to whoever is waiting.
        /// </summary>
        public async Task<bool> SendAsync(XElement stanza)
        {
            Connection connection = m_current;
            if (connection == null || !connection.Authenticated || connection.IsClosed)
                return false;

            byte[] bytes;
            try
            {
                bytes = new UTF8Encoding(false).GetBytes(stanza.ToString(SaveOptions.DisableFormatting));
            }
            catch (Exception e) when (e is ArgumentException || e is InvalidOperationException || e is XmlException)
            {
                Log.Warn("[IM BRIDGE] A stanza could not be written as XML (" + e.GetType().Name + "); the stream is unaffected.");
                return false;
            }

            return await connection.WriteAsync(bytes, m_options.WriteTimeout).ConfigureAwait(false);
        }

        // ---- one connection ----------------------------------------------------------------------------------------------------------

        private async Task RunOneConnectionAsync(CancellationToken stopping)
        {
            using (Connection connection = new Connection())
            {
                TcpKeepAlive.Apply(connection.Client.Client, m_options.TcpKeepAlive);
                using (CancellationTokenSource connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(stopping))
                {
                    connectTimeout.CancelAfter(m_options.ConnectTimeout);
                    await connection.Client.ConnectAsync(m_options.Host, m_options.Port, connectTimeout.Token).ConfigureAwait(false);
                }

                connection.Open(m_options.MaxStanzaBytes);
                m_current = connection;

                // A clean stop writes the closing tag first and gives the server a moment to answer it; a dead peer is cut loose by the grace.
                using (CancellationTokenRegistration stopRegistration = stopping.Register(() => _ = connection.CloseGracefullyAsync(m_options.CloseGrace)))
                using (CancellationTokenSource handshakeTimeout = new CancellationTokenSource())
                {
                    // The header goes out complete (an open start tag is never seen by the server). The domain was checked as a host name by the settings.
                    string header = "<stream:stream xmlns='jabber:component:accept' xmlns:stream='" + StreamsNamespace + "' to='"
                        + System.Security.SecurityElement.Escape(m_options.Domain) + "'>";
                    if (!await connection.WriteAsync(new UTF8Encoding(false).GetBytes(header), m_options.ConnectTimeout).ConfigureAwait(false))
                        return;

                    XmlReader reader = XmlReader.Create(connection.Input, new XmlReaderSettings
                    {
                        ConformanceLevel = ConformanceLevel.Fragment,
                        Async = true,
                        DtdProcessing = DtdProcessing.Prohibit,
                        CloseInput = false,
                    });

                    // The handshake must finish in the connect timeout; reading cannot be cancelled, so the timer closes the socket.
                    using (handshakeTimeout.Token.Register(() => connection.Dispose()))
                    {
                        handshakeTimeout.CancelAfter(m_options.ConnectTimeout);
                        await AuthenticateAsync(reader, connection).ConfigureAwait(false);
                        handshakeTimeout.CancelAfter(Timeout.InfiniteTimeSpan);
                    }

                    Log.Info("[IM BRIDGE] The XMPP stream is up.");
                    using (CancellationTokenSource pingStop = new CancellationTokenSource())
                    {
                        Task pinger = m_options.PingInterval > TimeSpan.Zero ? PingLoopAsync(connection, pingStop.Token) : Task.CompletedTask;
                        try
                        {
                            await ReadLoopAsync(reader, connection, stopping).ConfigureAwait(false);
                        }
                        finally
                        {
                            pingStop.Cancel();
                            connection.Dispose();
                            await pinger.ConfigureAwait(false);
                        }
                    }
                }
            }
        }

        private async Task AuthenticateAsync(XmlReader reader, Connection connection)
        {
            // Land on the server's stream header (an XML declaration may come first); its id is the salt of the handshake.
            while (await reader.ReadAsync().ConfigureAwait(false))
            {
                if (reader.NodeType == XmlNodeType.Element)
                    break;
            }

            if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "stream" || reader.NamespaceURI != StreamsNamespace)
                throw new InvalidDataException("the server did not open a stream");

            string id = reader.GetAttribute("id");
            if (String.IsNullOrEmpty(id))
                throw new InvalidDataException("the stream header has no id");

            string digest = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(id + m_options.Secret))).ToLowerInvariant();
            if (!await connection.WriteAsync(new UTF8Encoding(false).GetBytes("<handshake>" + digest + "</handshake>"), m_options.ConnectTimeout).ConfigureAwait(false))
                throw new IOException("the handshake could not be written");

            while (await reader.ReadAsync().ConfigureAwait(false))
            {
                if (reader.NodeType != XmlNodeType.Element)
                    continue;

                if (reader.LocalName == "handshake")
                {
                    using (XmlReader sub = reader.ReadSubtree())
                    {
                        while (await sub.ReadAsync().ConfigureAwait(false))
                        {
                        }
                    }

                    connection.Authenticated = true;
                    return;
                }

                // Anything else is the server refusing: name the condition for the log, never anything that was sent.
                string condition = "unexpected";
                if (reader.LocalName == "error")
                {
                    using (XmlReader sub = reader.ReadSubtree())
                    {
                        XElement error = await XElement.LoadAsync(sub, LoadOptions.None, CancellationToken.None).ConfigureAwait(false);
                        XElement first = error.Elements().FirstOrDefault();
                        condition = first == null ? "error" : first.Name.LocalName;
                    }
                }

                throw new InvalidDataException("the server refused the handshake (" + Condition(condition) + ")");
            }

            throw new IOException("the stream ended during the handshake");
        }

        private async Task ReadLoopAsync(XmlReader reader, Connection connection, CancellationToken stopping)
        {
            try
            {
                while (await reader.ReadAsync().ConfigureAwait(false))
                {
                    // Each node is a stanza boundary for the size budget: whitespace and keep-alives never add up to a limit.
                    connection.Input.ResetBudget();

                    if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == 0)
                        return;   // </stream:stream>
                    if (reader.NodeType != XmlNodeType.Element || reader.Depth != 1)
                        continue;

                    XElement stanza = await ReadStanzaAsync(reader).ConfigureAwait(false);
                    connection.Input.ResetBudget();

                    if (stanza.Name.LocalName == "error" && stanza.Name.Namespace == XNamespace.Get(StreamsNamespace))
                    {
                        XElement condition = stanza.Elements().FirstOrDefault();
                        throw new InvalidDataException("the server sent a stream error (" + Condition(condition?.Name.LocalName) + ")");
                    }

                    // A stream error is the server refusing, not something delivered: only a real stanza makes the connection one that worked.
                    m_worked = true;

                    if (stanza.Name == Stanzas.Component + "iq" && NoteIfAPingAnswer(stanza))
                        continue;

                    try
                    {
                        await m_handler(stanza).ConfigureAwait(false);
                    }
                    catch (Exception e) when (!(e is OperationCanceledException && stopping.IsCancellationRequested))
                    {
                        // A handler's failure is that stanza's, not the stream's.
                        Log.Warn("[IM BRIDGE] A stanza handler failed: " + e.GetType().Name);
                    }
                }
            }
            catch (Exception e) when (IsTheStreamEnding(e))
            {
                if (!stopping.IsCancellationRequested)
                    throw new IOException("the connection ended (" + e.GetType().Name + ")", e);
            }
        }

        /// <summary>A stream error's condition name for the log: a short lowercase word with hyphens (<c>not-authorized</c>, <c>conflict</c>), and nothing else the peer might have put there.</summary>
        private static string Condition(string name)
        {
            return name != null && System.Text.RegularExpressions.Regex.IsMatch(name, "^[a-z-]{1,40}$") ? name : "other";
        }

        /// <summary>All of these are "this connection is over" (a dropped connection reads as an XmlException, "unexpected end of file").</summary>
        private static bool IsTheStreamEnding(Exception e)
        {
            return e is XmlException || e is IOException || e is ObjectDisposedException || e is SocketException || e is InvalidOperationException;
        }

        /// <summary>
        /// Reads the stanza the reader is on into a tree, with the size budget and the depth limit, and leaves the reader on its end tag (<c>ReadSubtree</c>, not
        /// <c>XNode.ReadFromAsync</c>: the stanza is delivered the moment its end tag arrives).
        /// </summary>
        private async Task<XElement> ReadStanzaAsync(XmlReader reader)
        {
            using (XmlReader sub = reader.ReadSubtree())
            {
                XElement root = null;
                XElement current = null;
                int depth = 0;
                while (await sub.ReadAsync().ConfigureAwait(false))
                {
                    switch (sub.NodeType)
                    {
                        case XmlNodeType.Element:
                            if (++depth > m_options.MaxStanzaDepth)
                                throw new InvalidDataException("a stanza nested deeper than " + m_options.MaxStanzaDepth);

                            XElement element = new XElement(XName.Get(sub.LocalName, sub.NamespaceURI));
                            if (sub.HasAttributes)
                            {
                                while (sub.MoveToNextAttribute())
                                {
                                    if (sub.NamespaceURI == XmlnsNamespace)
                                        continue;
                                    element.SetAttributeValue(XName.Get(sub.LocalName, sub.NamespaceURI), sub.Value);
                                }
                                sub.MoveToElement();
                            }

                            if (current == null)
                                root = element;
                            else
                                current.Add(element);

                            if (sub.IsEmptyElement)
                                depth--;
                            else
                                current = element;
                            break;

                        case XmlNodeType.Text:
                        case XmlNodeType.CDATA:
                        case XmlNodeType.SignificantWhitespace:
                            current?.Add(new XText(sub.Value));
                            break;

                        case XmlNodeType.EndElement:
                            depth--;
                            current = current?.Parent;
                            break;
                    }
                }

                return root ?? throw new InvalidDataException("an empty stanza");
            }
        }

        private bool NoteIfAPingAnswer(XElement iq)
        {
            string type = Stanzas.TypeOf(iq);
            if (type != "result" && type != "error")
                return false;

            string id = (string)iq.Attribute("id");
            if (id != null && m_pings.TryRemove(id, out TaskCompletionSource<bool> waiting))
            {
                waiting.TrySetResult(true);
                return true;
            }

            return false;
        }

        /// <summary>
        /// Every <see cref="ComponentOptions.PingInterval"/> an <c>iq get</c> ping goes to the server's own domain and must be answered (a result or an error both prove the
        /// peer is alive) within <see cref="ComponentOptions.PingTimeout"/>; if not, the connection is dropped and the stream connects again. This notices a peer that went silent
        /// without a reset (a network cut), which TCP would take a minute or more to notice.
        /// </summary>
        private async Task PingLoopAsync(Connection connection, CancellationToken stop)
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    await Task.Delay(m_options.PingInterval, stop).ConfigureAwait(false);

                    string id = "ping-" + Interlocked.Increment(ref m_pingCounter).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    TaskCompletionSource<bool> answered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    m_pings[id] = answered;

                    XElement ping = Stanzas.Ping(id, m_options.Domain, m_options.ServerDomain);
                    bool written = await connection.WriteAsync(new UTF8Encoding(false).GetBytes(ping.ToString(SaveOptions.DisableFormatting)), m_options.WriteTimeout).ConfigureAwait(false);
                    bool alive = written && await Task.WhenAny(answered.Task, Task.Delay(m_options.PingTimeout, stop)).ConfigureAwait(false) == answered.Task;
                    m_pings.TryRemove(id, out _);

                    if (stop.IsCancellationRequested)
                        return;

                    if (!alive)
                    {
                        Log.Warn("[IM BRIDGE] The XMPP server did not answer a ping within " + (int)m_options.PingTimeout.TotalMilliseconds + " ms; the connection is dropped.");
                        connection.Dispose();
                        return;
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        // ---- the socket ----------------------------------------------------------------------------------------------------------------

        /// <summary>One TCP connection: its stream, a write lock (one stanza, one write), and a counted input that ends the connection on a stanza that never finishes.</summary>
        private sealed class Connection : IDisposable
        {
            private readonly SemaphoreSlim m_writeLock = new SemaphoreSlim(1, 1);
            private int m_closed;

            public TcpClient Client { get; } = new TcpClient { NoDelay = true };
            public CountingStream Input { get; private set; }
            public volatile bool Authenticated;

            public bool IsClosed { get { return Volatile.Read(ref m_closed) != 0; } }

            public void Open(int maxStanzaBytes)
            {
                Input = new CountingStream(Client.GetStream(), maxStanzaBytes);
            }

            public async Task<bool> WriteAsync(byte[] bytes, TimeSpan timeout)
            {
                if (IsClosed)
                    return false;

                using (CancellationTokenSource cancel = new CancellationTokenSource(timeout))
                {
                    try
                    {
                        await m_writeLock.WaitAsync(cancel.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        Dispose();
                        return false;
                    }

                    try
                    {
                        await Input.Inner.WriteAsync(bytes, cancel.Token).ConfigureAwait(false);
                        await Input.Inner.FlushAsync(cancel.Token).ConfigureAwait(false);
                        return true;
                    }
                    catch (Exception e) when (e is IOException || e is ObjectDisposedException || e is SocketException || e is OperationCanceledException || e is InvalidOperationException)
                    {
                        // A write that fails or does not finish means the peer is gone (or cut off): this connection is over.
                        Dispose();
                        return false;
                    }
                    finally
                    {
                        m_writeLock.Release();
                    }
                }
            }

            /// <summary>Writes <c>&lt;/stream:stream&gt;</c>, waits up to the grace for the server's own, then closes.</summary>
            public async Task CloseGracefullyAsync(TimeSpan grace)
            {
                try
                {
                    if (Authenticated && !IsClosed)
                        await WriteAsync(Encoding.UTF8.GetBytes("</stream:stream>"), grace).ConfigureAwait(false);
                    await Task.Delay(grace).ConfigureAwait(false);
                }
                catch (Exception e) when (e is ObjectDisposedException || e is IOException || e is InvalidOperationException)
                {
                }
                finally
                {
                    Dispose();
                }
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref m_closed, 1) != 0)
                    return;
                try
                {
                    Client.Dispose();
                }
                catch (Exception e) when (e is ObjectDisposedException || e is SocketException)
                {
                }
            }
        }

        /// <summary>
        /// The reading side of a connection: counts the bytes read since the last <see cref="ResetBudget"/> and ends the connection (an <see cref="IOException"/>) when a stanza
        /// does not finish within the budget, so one peer cannot make the process hold an unbounded stanza.
        /// </summary>
        private sealed class CountingStream : Stream
        {
            private readonly int m_budget;
            private long m_count;

            public CountingStream(Stream inner, int budget)
            {
                Inner = inner;
                m_budget = budget;
            }

            public Stream Inner { get; }

            public void ResetBudget()
            {
                Interlocked.Exchange(ref m_count, 0);
            }

            private void Count(int read)
            {
                // A little slack for what the reader had already buffered past the last boundary.
                if (Interlocked.Add(ref m_count, read) > (long)m_budget + 16384)
                    throw new IOException("a stanza is larger than " + m_budget + " bytes");
            }

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                int read = await Inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                Count(read);
                return read;
            }

            public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            {
                int read = await Inner.ReadAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false);
                Count(read);
                return read;
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                int read = Inner.Read(buffer, offset, count);
                Count(read);
                return read;
            }

            public override bool CanRead { get { return true; } }
            public override bool CanSeek { get { return false; } }
            public override bool CanWrite { get { return false; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
            public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
        }
    }
}
