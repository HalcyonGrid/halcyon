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
    /// caller's thread. Calls are queued and sent in order by one background thread, each with a 5-second timeout, so no
    /// lock a caller holds is held across a network call. A copy of the service that failed is skipped for 30 seconds;
    /// what it missed, the next renewal brings back, or the lease ends.
    /// </summary>
    public sealed class InventoryServiceRegistrar : IDisposable
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        public static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(5);
        public static readonly TimeSpan PeerBackoff = TimeSpan.FromSeconds(30);
        public static readonly TimeSpan RenewInterval = TimeSpan.FromSeconds(60);

        private sealed class Registration
        {
            public UUID Agent;
            public UUID SecureSession;
        }

        private struct Call
        {
            public bool Add;
            public UUID Capability;
        }

        private readonly string[] m_peers;
        private readonly string m_token;
        private readonly HttpClient m_http;
        private readonly Func<DateTime> m_clock;
        private readonly ConcurrentDictionary<UUID, Registration> m_live = new ConcurrentDictionary<UUID, Registration>();
        private readonly BlockingCollection<Call> m_queue = new BlockingCollection<Call>();
        private readonly Dictionary<string, DateTime> m_skipUntil = new Dictionary<string, DateTime>();   // the worker thread's only
        private readonly Thread m_worker;
        private readonly Timer m_renewal;
        private int m_pending;

        /// <param name="controlUrls">The internal port of each copy of the service, for example http://10.0.0.5:8005.</param>
        /// <param name="handler">The HTTP stack, for tests; null for the real one.</param>
        /// <param name="renew">False to leave renewal to the caller (<see cref="RenewAll"/>), for tests.</param>
        public InventoryServiceRegistrar(IEnumerable<string> controlUrls, string token, HttpMessageHandler handler = null, Func<DateTime> clock = null, bool renew = true)
        {
            List<string> peers = new List<string>();
            foreach (string url in controlUrls)
            {
                if (!String.IsNullOrWhiteSpace(url))
                    peers.Add(url.Trim().TrimEnd('/'));
            }
            m_peers = peers.ToArray();
            m_token = token;
            m_clock = clock ?? (() => DateTime.UtcNow);
            m_http = handler == null
                ? new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
                : new HttpClient(handler, false);
            m_http.Timeout = CallTimeout;

            m_worker = new Thread(Run) { IsBackground = true, Name = "Inventory service registrar" };
            m_worker.Start();

            m_renewal = renew
                ? new Timer(_ => RenewAll(), null, RenewInterval, RenewInterval)
                : null;
        }

        /// <summary>How many capabilities this region has registered and not removed.</summary>
        public int Count { get { return m_live.Count; } }

        /// <summary>Registers a capability (queued; returns at once).</summary>
        public void Register(UUID capability, UUID agent, UUID secureSession)
        {
            m_live[capability] = new Registration { Agent = agent, SecureSession = secureSession };
            Enqueue(new Call { Add = true, Capability = capability });
        }

        /// <summary>Removes a capability (queued; returns at once). From this moment no renewal of it is sent.</summary>
        public void Deregister(UUID capability)
        {
            Registration gone;
            m_live.TryRemove(capability, out gone);
            Enqueue(new Call { Add = false, Capability = capability });
        }

        /// <summary>Queues an ADDCAP for every live capability: the renewal, every minute.</summary>
        public void RenewAll()
        {
            foreach (UUID capability in m_live.Keys)
                Enqueue(new Call { Add = true, Capability = capability });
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

        private void Enqueue(Call call)
        {
            Interlocked.Increment(ref m_pending);
            try
            {
                m_queue.Add(call);
            }
            catch (InvalidOperationException)
            {
                Interlocked.Decrement(ref m_pending);   // stopping
            }
        }

        private void Run()
        {
            foreach (Call call in m_queue.GetConsumingEnumerable())
            {
                try
                {
                    Send(call);
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[INVENTORY SERVICE]: A control call failed: {0}", e.Message);
                }
                finally
                {
                    Interlocked.Decrement(ref m_pending);
                }
            }
        }

        private void Send(Call call)
        {
            string path;
            if (call.Add)
            {
                // A renewal queued before the capability was removed must not bring it back.
                Registration registration;
                if (!m_live.TryGetValue(call.Capability, out registration))
                    return;
                path = "/CAPS/INV/ADDCAP/" + m_token + "/" + call.Capability + "/" + registration.Agent + "/" + registration.SecureSession;
            }
            else
            {
                path = "/CAPS/INV/REMCAP/" + m_token + "/" + call.Capability;
            }

            foreach (string peer in m_peers)
            {
                DateTime now = m_clock();
                DateTime until;
                if (m_skipUntil.TryGetValue(peer, out until) && now < until)
                    continue;

                string verb = call.Add ? "ADDCAP" : "REMCAP";
                try
                {
                    using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, peer + path))
                    using (HttpResponseMessage response = m_http.Send(request))
                    {
                        if (response.StatusCode == HttpStatusCode.OK)
                        {
                            m_skipUntil.Remove(peer);
                            continue;
                        }

                        // The path carries the token, so it is never logged: the peer and the verb are.
                        m_log.WarnFormat("[INVENTORY SERVICE]: {0} {1} answered {2}; skipping it for {3} s", peer, verb, (int)response.StatusCode, PeerBackoff.TotalSeconds);
                    }
                }
                catch (Exception e) when (e is HttpRequestException || e is OperationCanceledException || e is System.IO.IOException)
                {
                    // A timeout is a TaskCanceledException, an OperationCanceledException.
                    m_log.WarnFormat("[INVENTORY SERVICE]: {0} {1} failed ({2}); skipping it for {3} s", peer, verb, e.GetType().Name, PeerBackoff.TotalSeconds);
                }

                m_skipUntil[peer] = now + PeerBackoff;
            }
        }

        public void Dispose()
        {
            if (m_renewal != null)
                m_renewal.Dispose();
            m_queue.CompleteAdding();
            m_worker.Join(CallTimeout + CallTimeout);
            m_http.Dispose();
        }
    }
}
