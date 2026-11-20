// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading;
using Halcyon.Framework.Servers.HttpServer;
using LibreMetaverse;

namespace Halcyon.Framework.Communications.Capabilities
{
    /// <summary>
    /// The one-shot URLs a viewer is given to send an upload to (a notecard or script save, a settings save, a new file, a baked texture). A URL is a bearer secret: whoever posts to it first
    /// supplies the content that is stored in the agent's name. So a path is 128 bits from the operating system's random source and nothing else (never derived from the agent's capability path,
    /// whose leak would then reach the capabilities too), it takes one post and is removed with the first, it is removed when it is not used within <see cref="DefaultLifetime"/>, an agent has at most
    /// <see cref="DefaultMaxPendingPerAgent"/> pending (the oldest is dropped for a new one) and all of an agent's are removed with its capabilities. A path is never logged.
    /// </summary>
    public sealed class OneShotUploaders
    {
        /// <summary>Where every uploader path starts. The capability proxies already forward <c>/CAPS/</c>.</summary>
        public const string PathPrefix = "/CAPS/UL/";

        /// <summary>The longest an uploader waits for its post.</summary>
        public static readonly TimeSpan DefaultLifetime = TimeSpan.FromMinutes(10);

        /// <summary>The most one agent has pending at once (a viewer asks for a ticket and posts to it before the next).</summary>
        public const int DefaultMaxPendingPerAgent = 32;

        /// <summary>The registry the simulator uses.</summary>
        public static OneShotUploaders Shared { get; } = new OneShotUploaders();

        private sealed class Entry
        {
            public string Path;
            public UUID AgentId;
            public IHttpServer Http;
            public Func<byte[], (string Body, int Status)> Accept;
            public ITimer Expiry;
        }

        private readonly object m_lock = new object();
        private readonly Dictionary<string, Entry> m_byPath = new Dictionary<string, Entry>();
        private readonly Dictionary<UUID, List<Entry>> m_byAgent = new Dictionary<UUID, List<Entry>>();
        private readonly TimeProvider m_time;
        private readonly TimeSpan m_lifetime;
        private readonly int m_maxPerAgent;

        public OneShotUploaders() : this(TimeProvider.System, DefaultLifetime, DefaultMaxPendingPerAgent) { }

        public OneShotUploaders(TimeProvider time, TimeSpan lifetime, int maxPendingPerAgent)
        {
            if (maxPendingPerAgent < 1)
                throw new ArgumentOutOfRangeException(nameof(maxPendingPerAgent));
            m_time = time;
            m_lifetime = lifetime;
            m_maxPerAgent = maxPendingPerAgent;
        }

        /// <summary>A new path: <see cref="PathPrefix"/> and 32 hex digits (128 bits) from the system's cryptographic generator.</summary>
        public static string NewPath()
        {
            return PathPrefix + RandomNumberGenerator.GetHexString(32, lowercase: true);
        }

        /// <summary>How many uploaders are waiting for a post, all agents.</summary>
        public int PendingCount
        {
            get { lock (m_lock) return m_byPath.Count; }
        }

        /// <summary>How many uploaders of one agent are waiting for a post.</summary>
        public int PendingCountFor(UUID agentId)
        {
            lock (m_lock)
                return m_byAgent.TryGetValue(agentId, out List<Entry> list) ? list.Count : 0;
        }

        /// <summary>
        /// Registers a one-shot POST handler on <paramref name="http"/> for <paramref name="agentId"/> and returns its path (the caller puts the server's public address in front of it for the
        /// viewer). <paramref name="accept"/> gets the posted bytes and returns the answer; it runs for the first post only. A positive <paramref name="maxRequestBytes"/> refuses a larger body with 413 before it is read to the end.
        /// </summary>
        public string Register(IHttpServer http, UUID agentId, Func<byte[], string> accept, int maxRequestBytes = 0)
        {
            return RegisterWithStatus(http, agentId, data => (accept(data), 200), maxRequestBytes);
        }

        /// <summary>
        /// As <see cref="Register"/>, for an upload whose answer also says the HTTP status (a handler that cannot take the bytes now answers 503 and the ticket is spent all the same: the viewer asks for a new one).
        /// </summary>
        public string RegisterWithStatus(IHttpServer http, UUID agentId, Func<byte[], (string Body, int Status)> accept, int maxRequestBytes = 0)
        {
            Entry entry = new Entry { Path = NewPath(), AgentId = agentId, Http = http, Accept = accept };
            List<Entry> dropped = null;

            // The handler is in place before the entry is, so an expiry can never find an entry whose handler is not yet registered (and leave it behind).
            http.AddStreamHandler(new BinaryStreamHandler("POST", entry.Path, (BinaryStatusMethod)((data, path, param) => Take(entry, data))) { MaxRequestBytes = maxRequestBytes });

            lock (m_lock)
            {
                if (!m_byAgent.TryGetValue(agentId, out List<Entry> list))
                    m_byAgent[agentId] = list = new List<Entry>();
                while (list.Count >= m_maxPerAgent)
                {
                    // The oldest goes: a viewer that asks for tickets and never posts to them cannot grow what the region holds.
                    Entry oldest = list[0];
                    list.RemoveAt(0);
                    m_byPath.Remove(oldest.Path);
                    (dropped ??= new List<Entry>()).Add(oldest);
                }
                list.Add(entry);
                m_byPath[entry.Path] = entry;
                entry.Expiry = m_time.CreateTimer(_ => Expire(entry), null, m_lifetime, Timeout.InfiniteTimeSpan);
            }

            if (dropped != null)
                foreach (Entry old in dropped)
                    Release(old);

            return entry.Path;
        }

        /// <summary>Removes every uploader an agent has waiting: its capabilities are gone, and so is anything it was going to upload.</summary>
        public void CancelAgent(UUID agentId)
        {
            List<Entry> cancelled;
            lock (m_lock)
            {
                if (!m_byAgent.Remove(agentId, out cancelled))
                    return;
                foreach (Entry entry in cancelled)
                    m_byPath.Remove(entry.Path);
            }

            foreach (Entry entry in cancelled)
                Release(entry);
        }

        private void Expire(Entry entry)
        {
            if (Claim(entry))
                Release(entry);
        }

        /// <summary>True for the first caller only: the entry leaves the tables, so there is no second post, no expiry and no eviction of it after this.</summary>
        private bool Claim(Entry entry)
        {
            lock (m_lock)
            {
                if (!m_byPath.TryGetValue(entry.Path, out Entry current) || !ReferenceEquals(current, entry))
                    return false;
                m_byPath.Remove(entry.Path);
                if (m_byAgent.TryGetValue(entry.AgentId, out List<Entry> list))
                {
                    list.Remove(entry);
                    if (list.Count == 0)
                        m_byAgent.Remove(entry.AgentId);
                }
                return true;
            }
        }

        private static void Release(Entry entry)
        {
            entry.Http.RemoveStreamHandler("POST", entry.Path);
            entry.Expiry?.Dispose();
        }

        private (string Body, int Status) Take(Entry entry, byte[] data)
        {
            // The server removed the handler a moment ago when a second post gets here, but a request already inside it holds the handler: it is told no.
            if (!Claim(entry))
                return (Refused(), 200);

            Release(entry);
            return entry.Accept(data);
        }

        private static string Refused()
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\"?><llsd><map><key>uploader</key><string /><key>state</key><string>error</string></map></llsd>";
        }
    }
}
