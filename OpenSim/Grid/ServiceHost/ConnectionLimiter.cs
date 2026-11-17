using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace Halcyon.ServiceHost
{
    /// <summary>
    /// <c>max_concurrent_connections</c>, kept so that a flood of idle sockets cannot take the health probes with it. Kestrel's own cap
    /// refuses the connection that arrives over it, whoever it is: anyone who can reach the port opens that many sockets and says nothing, and
    /// <c>/health/live</c> and the container's <c>--health-check</c> are refused like everyone else, the supervisor restarts a healthy
    /// process, and the outage-by-restart that ADR 0028 point 2 exists to prevent is a script of ten lines.
    /// <para>
    /// The cap here is on the connections, as before, but the connection that is over it is not the one refused. A connection counts as
    /// <i>unproven</i> until a request on it has shown the service's token (<see cref="Prove"/>, called by the token guard), and when the open
    /// connections would exceed the cap the <b>oldest unproven one is closed</b> to make room, the newcomer's own if it is the only one. A
    /// stranger's sockets therefore only ever take the places that strangers' sockets held; a connection that has shown the token is never
    /// closed to make room; and a probe, which is a new connection that sends one request, is served (the oldest idle socket is closed for it).
    /// What an attacker keeps is bounded by the same timeouts as before: a connection that has not sent its headers in
    /// <c>request_header_timeout_seconds</c> is closed by Kestrel itself (30 s), an idle keep-alive one after
    /// <c>keep_alive_timeout_seconds</c> (120 s), a slow body below Kestrel's minimum rate (240 B/s) after its grace period. Only when every
    /// place is held by a connection that has shown the token (a real overload by the regions) is anyone refused, the probes included, and
    /// that is a service that needs a bigger cap.
    /// </para>
    /// </summary>
    internal sealed class ConnectionLimiter
    {
        private readonly int m_cap;
        private readonly object m_lock = new object();
        private readonly Dictionary<string, Entry> m_open = new Dictionary<string, Entry>();
        private readonly LinkedList<Entry> m_unproven = new LinkedList<Entry>();

        /// <param name="cap">The most connections open at once; the caller does not make a limiter for no cap.</param>
        public ConnectionLimiter(int cap)
        {
            if (cap < 1)
                throw new ArgumentOutOfRangeException(nameof(cap));
            m_cap = cap;
        }

        /// <summary>The connections open right now (for tests).</summary>
        public int Open
        {
            get { lock (m_lock) return m_open.Count; }
        }

        /// <summary>Adds the limiter to a listener's connection pipeline, in front of the HTTP server.</summary>
        public void Attach(ListenOptions listen)
        {
            listen.Use(next => connection => Serve(connection, next));
        }

        private async Task Serve(ConnectionContext connection, ConnectionDelegate next)
        {
            ConnectionContext evict = null;
            Entry entry = new Entry(connection);
            lock (m_lock)
            {
                m_open[connection.ConnectionId] = entry;
                entry.Node = m_unproven.AddLast(entry);

                if (m_open.Count > m_cap)
                {
                    // The oldest unproven connection goes: the newcomer's own when it is the only one (everything else has shown the token).
                    Entry victim = m_unproven.First.Value;
                    Remove(victim);
                    evict = victim.Connection;
                }
            }

            if (evict != null)
            {
                evict.Abort();
                if (ReferenceEquals(evict, connection))
                    return;
            }

            try
            {
                await next(connection);
            }
            finally
            {
                lock (m_lock)
                    Remove(entry);
            }
        }

        /// <summary>The connection that carries this id has shown the service's token: it is never closed to make room for another.</summary>
        public void Prove(string connectionId)
        {
            lock (m_lock)
            {
                if (m_open.TryGetValue(connectionId, out Entry entry) && entry.Node.List != null)
                    m_unproven.Remove(entry.Node);
            }
        }

        /// <summary>Forgets a connection (closed by us to make room, or ended by itself). Called under the lock, and harmless twice.</summary>
        private void Remove(Entry entry)
        {
            if (entry.Node.List != null)
                m_unproven.Remove(entry.Node);
            if (m_open.TryGetValue(entry.Connection.ConnectionId, out Entry current) && ReferenceEquals(current, entry))
                m_open.Remove(entry.Connection.ConnectionId);
        }

        private sealed class Entry
        {
            public Entry(ConnectionContext connection)
            {
                Connection = connection;
            }

            public ConnectionContext Connection { get; }

            public LinkedListNode<Entry> Node { get; set; }
        }
    }
}
