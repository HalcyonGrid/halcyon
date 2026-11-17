/*
 * Copyright (c) InWorldz Halcyon Developers
 * All rights reserved.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the owner nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using log4net;
using LibreMetaverse;

namespace OpenSim.Region.CoreModules.Capabilities
{
    /// <summary>
    /// Tells the inventory service which capability belongs to which agent (ADR inventory/0002 point 4): ADDCAP when a
    /// region makes an agent's capabilities, ADDCAP again for every live one each minute (the renewal of the lease), REMCAP
    /// when they go. Aperture's control protocol, but not the way the region calls Aperture: nothing here is sent on the
    /// caller's thread. Calls are queued and sent in order, each with a 5-second timeout, so no lock a caller holds is held
    /// across a network call.
    ///
    /// A grid that runs several copies of the service behind a balancer lists every copy (ADR 0032 point 7, ADR
    /// inventory/0003), and each copy has a queue and a thread of its own, so a copy that does not answer delays only its
    /// own calls. A copy that failed is skipped for 30 seconds. A copy that comes back, or that restarted and so forgot
    /// every registration (it names itself in <see cref="InstanceHeader"/> on every answer, and a probe asks every
    /// <see cref="ProbeInterval"/>), is sent every live registration at once, so a new or restarted copy is complete within
    /// one probe interval of becoming reachable and not after the next renewal.
    /// </summary>
    public sealed class InventoryServiceRegistrar : IDisposable
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        public static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(5);
        public static readonly TimeSpan PeerBackoff = TimeSpan.FromSeconds(30);
        public static readonly TimeSpan Backoff = PeerBackoff;
        public static readonly TimeSpan RenewInterval = TimeSpan.FromSeconds(60);
        public static readonly TimeSpan ProbeInterval = TimeSpan.FromSeconds(10);

        /// <summary>The header on every answer from the internal port of a copy of the service: names that process.</summary>
        public const string InstanceHeader = "X-Halcyon-Instance";

        private sealed class Registration
        {
            public UUID Agent;
            public UUID SecureSession;
        }

        private enum Kind { Add, Remove, Probe }

        private struct Call
        {
            public Kind Kind;
            public UUID Capability;
        }

        /// <summary>One copy of the service: its queue, its thread, and what is known of it. Only its own thread touches the state.</summary>
        private sealed class Peer
        {
            public string Url;
            public BlockingCollection<Call> Queue = new BlockingCollection<Call>();
            public Thread Worker;
            public DateTime SkipUntil;
            public string InstanceId;
            public bool NeedsResync;
        }

        private readonly Peer[] m_peers;
        private readonly string m_token;
        private readonly HttpClient m_http;
        private readonly Func<DateTime> m_clock;
        private readonly ConcurrentDictionary<UUID, Registration> m_live = new ConcurrentDictionary<UUID, Registration>();
        private readonly Timer m_renewal;
        private readonly Timer m_probe;
        private int m_pending;

        public InventoryServiceRegistrar(string controlUrl, string token, HttpMessageHandler handler = null, Func<DateTime> clock = null, bool renew = true)
        {
            throw new NotImplementedException();
        }

        /// <param name="controlUrls">The internal port of each copy of the service, for example http://10.0.0.5:8005.</param>
        /// <param name="handler">The HTTP stack, for tests; null for the real one.</param>
        /// <param name="renew">False to leave renewal and probing to the caller (<see cref="RenewAll"/>, <see cref="ProbeAll"/>), for tests.</param>
        public InventoryServiceRegistrar(IEnumerable<string> controlUrls, string token, HttpMessageHandler handler = null, Func<DateTime> clock = null, bool renew = true)
        {
            List<Peer> peers = new List<Peer>();
            foreach (string url in controlUrls)
            {
                if (!String.IsNullOrWhiteSpace(url))
                    peers.Add(new Peer { Url = url.Trim().TrimEnd('/') });
            }
            m_peers = peers.ToArray();
            m_token = token;
            m_clock = clock ?? (() => DateTime.UtcNow);
            m_http = handler == null
                ? new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
                : new HttpClient(handler, false);
            m_http.Timeout = CallTimeout;

            foreach (Peer peer in m_peers)
            {
                Peer mine = peer;
                mine.Worker = new Thread(() => Run(mine)) { IsBackground = true, Name = "Inventory service registrar " + mine.Url };
                mine.Worker.Start();
            }

            m_renewal = renew ? new Timer(_ => RenewAll(), null, RenewInterval, RenewInterval) : null;
            m_probe = renew ? new Timer(_ => ProbeAll(), null, TimeSpan.Zero, ProbeInterval) : null;
        }

        /// <summary>How many capabilities this region has registered and not removed.</summary>
        public int Count { get { return m_live.Count; } }

        /// <summary>Registers a capability (queued; returns at once).</summary>
        public void Register(UUID capability, UUID agent, UUID secureSession)
        {
            m_live[capability] = new Registration { Agent = agent, SecureSession = secureSession };
            EnqueueAll(new Call { Kind = Kind.Add, Capability = capability });
        }

        /// <summary>Removes a capability (queued; returns at once). From this moment no renewal of it is sent.</summary>
        public void Deregister(UUID capability)
        {
            Registration gone;
            m_live.TryRemove(capability, out gone);
            EnqueueAll(new Call { Kind = Kind.Remove, Capability = capability });
        }

        /// <summary>Queues an ADDCAP for every live capability: the renewal, every minute.</summary>
        public void RenewAll()
        {
            foreach (UUID capability in m_live.Keys)
                EnqueueAll(new Call { Kind = Kind.Add, Capability = capability });
        }

        /// <summary>Asks every copy of the service which process it is (TEST): the probe, every 10 seconds.</summary>
        public void ProbeAll()
        {
            EnqueueAll(new Call { Kind = Kind.Probe });
        }

        /// <summary>Waits until every queued call has been sent or given up on. For tests and an orderly stop.</summary>
        public bool WaitUntilIdle(TimeSpan timeout)
        {
            DateTime deadline = DateTime.UtcNow + timeout;
            while (Volatile.Read(ref m_pending) > 0)
            {
                if (DateTime.UtcNow > deadline)
                    return false;
                Thread.Sleep(10);
            }
            return true;
        }

        private void EnqueueAll(Call call)
        {
            foreach (Peer peer in m_peers)
                Enqueue(peer, call);
        }

        private void Enqueue(Peer peer, Call call)
        {
            Interlocked.Increment(ref m_pending);
            try
            {
                peer.Queue.Add(call);
            }
            catch (InvalidOperationException)
            {
                Interlocked.Decrement(ref m_pending);   // stopping
            }
        }

        private void Run(Peer peer)
        {
            foreach (Call call in peer.Queue.GetConsumingEnumerable())
            {
                try
                {
                    Send(peer, call);
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[INVENTORY SERVICE]: A control call to {0} failed: {1}", peer.Url, e.Message);
                }
                finally
                {
                    Interlocked.Decrement(ref m_pending);
                }
            }
        }

        private void Send(Peer peer, Call call)
        {
            string path, verb;
            switch (call.Kind)
            {
                case Kind.Add:
                    // A renewal queued before the capability was removed must not bring it back.
                    Registration registration;
                    if (!m_live.TryGetValue(call.Capability, out registration))
                        return;
                    path = "/CAPS/INV/ADDCAP/" + m_token + "/" + call.Capability + "/" + registration.Agent + "/" + registration.SecureSession;
                    verb = "ADDCAP";
                    break;
                case Kind.Remove:
                    path = "/CAPS/INV/REMCAP/" + m_token + "/" + call.Capability;
                    verb = "REMCAP";
                    break;
                default:
                    path = "/CAPS/INV/TEST";
                    verb = "TEST";
                    break;
            }

            DateTime now = m_clock();
            if (now < peer.SkipUntil)
                return;

            try
            {
                using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, peer.Url + path))
                using (HttpResponseMessage response = m_http.Send(request))
                {
                    if (response.StatusCode == HttpStatusCode.OK)
                    {
                        peer.SkipUntil = default(DateTime);
                        Observe(peer, response);
                        if (peer.NeedsResync)
                            Resync(peer);
                        return;
                    }

                    // The path carries the token, so it is never logged: the peer and the verb are.
                    m_log.WarnFormat("[INVENTORY SERVICE]: {0} {1} answered {2}; skipping it for {3} s", peer.Url, verb, (int)response.StatusCode, PeerBackoff.TotalSeconds);
                }
            }
            catch (Exception e) when (e is HttpRequestException || e is OperationCanceledException || e is System.IO.IOException)
            {
                // A timeout is a TaskCanceledException, an OperationCanceledException.
                m_log.WarnFormat("[INVENTORY SERVICE]: {0} {1} failed ({2}); skipping it for {3} s", peer.Url, verb, e.GetType().Name, PeerBackoff.TotalSeconds);
            }

            // What this copy missed while it was skipped (or down), it is sent in full when it answers again.
            peer.SkipUntil = now + PeerBackoff;
            peer.NeedsResync = true;
        }

        /// <summary>
        /// Notes which process answered. A copy that answers with another name than before restarted, and has forgotten
        /// every registration. A copy that sends no name (an older one) is never judged restarted.
        /// </summary>
        private void Observe(Peer peer, HttpResponseMessage response)
        {
            if (!response.Headers.TryGetValues(InstanceHeader, out IEnumerable<string> values))
                return;

            string id = values.FirstOrDefault();
            if (String.IsNullOrEmpty(id))
                return;

            if (peer.InstanceId != null && peer.InstanceId != id)
            {
                m_log.InfoFormat("[INVENTORY SERVICE]: {0} restarted; sending it the {1} live registrations again", peer.Url, m_live.Count);
                peer.NeedsResync = true;
            }
            peer.InstanceId = id;
        }

        private void Resync(Peer peer)
        {
            peer.NeedsResync = false;
            foreach (UUID capability in m_live.Keys)
                Enqueue(peer, new Call { Kind = Kind.Add, Capability = capability });
        }

        public void Dispose()
        {
            if (m_renewal != null)
                m_renewal.Dispose();
            if (m_probe != null)
                m_probe.Dispose();
            foreach (Peer peer in m_peers)
                peer.Queue.CompleteAdding();
            foreach (Peer peer in m_peers)
                peer.Worker.Join(CallTimeout + CallTimeout);
            m_http.Dispose();
        }
    }
}
