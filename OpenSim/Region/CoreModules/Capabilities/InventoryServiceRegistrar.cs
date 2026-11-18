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
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using log4net;
using LibreMetaverse;

namespace Halcyon.Region.CoreModules.Capabilities
{
    /// <summary>
    /// Tells the inventory service which capability belongs to which agent (ADR inventory/0002 point 4): ADDCAP when a
    /// region makes an agent's capabilities, ADDCAP again for every live one each minute (the renewal of the lease), REMCAP
    /// when they go. Aperture's control protocol, but not the way the region calls Aperture: nothing here is sent on the
    /// caller's thread. Calls are queued and sent in order by one thread, each with a 5-second timeout, so no lock a caller
    /// holds is held across a network call.
    ///
    /// The registrations are kept in the grid's shared store and not in the copy that took the call (ADR 0034), so the region
    /// sends to <b>one</b> URL: a copy's internal port, or a balancer's internal address, and any copy takes any call. A
    /// service that failed is skipped for 30 seconds; a call dropped or failed meanwhile sets a flag, and as soon as the skip is
    /// over (a timer checks every second; a renewal does it too), every live registration is sent again, so a login's ADDCAP
    /// that was dropped goes out when the service answers and not at the next 60-second renewal. A dropped REMCAP is not re-sent:
    /// the 180-second lease ends it. There is no probe and no re-send when a copy restarts.
    /// </summary>
    public sealed class InventoryServiceRegistrar : IDisposable
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        public static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(5);
        public static readonly TimeSpan Backoff = TimeSpan.FromSeconds(30);
        public static readonly TimeSpan RenewInterval = TimeSpan.FromSeconds(60);
        public static readonly TimeSpan RecoveryInterval = TimeSpan.FromSeconds(1);

        private sealed class Registration
        {
            public UUID Agent;
            public UUID SecureSession;
        }

        private enum Kind { Add, Remove }

        private struct Call
        {
            public Kind Kind;
            public UUID Capability;
        }

        private readonly string m_url;
        private readonly string m_token;
        private readonly HttpClient m_http;
        private readonly Func<DateTime> m_clock;
        private readonly ConcurrentDictionary<UUID, Registration> m_live = new ConcurrentDictionary<UUID, Registration>();
        private readonly BlockingCollection<Call> m_queue = new BlockingCollection<Call>();
        private readonly Thread m_worker;
        private readonly Timer m_renewal;
        private readonly Timer m_recovery;
        private long m_skipUntilTicks;   // written by the worker's thread, read by the recovery timer
        private int m_dirty;             // 1 when a call was dropped by a skip or failed, and every live registration is owed again
        private int m_pending;

        /// <param name="controlUrl">The internal port of a copy of the service, or of a balancer in front of them, for example http://10.0.0.5:8005.</param>
        /// <param name="handler">The HTTP stack, for tests; null for the real one.</param>
        /// <param name="renew">False to leave renewal to the caller (<see cref="RenewAll"/>), for tests.</param>
        public InventoryServiceRegistrar(string controlUrl, string token, HttpMessageHandler handler = null, Func<DateTime> clock = null, bool renew = true)
        {
            m_url = controlUrl.Trim().TrimEnd('/');
            m_token = token;
            m_clock = clock ?? (() => DateTime.UtcNow);
            m_http = handler == null
                ? new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
                : new HttpClient(handler, false);
            m_http.Timeout = CallTimeout;

            m_worker = new Thread(Run) { IsBackground = true, Name = "Inventory service registrar" };
            m_worker.Start();

            m_renewal = renew ? new Timer(_ => RenewAll(), null, RenewInterval, RenewInterval) : null;
            m_recovery = renew ? new Timer(_ => RecoverIfDue(), null, RecoveryInterval, RecoveryInterval) : null;
        }

        /// <summary>How many capabilities this region has registered and not removed.</summary>
        public int Count { get { return m_live.Count; } }

        /// <summary>Registers a capability (queued; returns at once).</summary>
        public void Register(UUID capability, UUID agent, UUID secureSession)
        {
            m_live[capability] = new Registration { Agent = agent, SecureSession = secureSession };
            Enqueue(new Call { Kind = Kind.Add, Capability = capability });
        }

        /// <summary>Removes a capability (queued; returns at once). From this moment no renewal of it is sent.</summary>
        public void Deregister(UUID capability)
        {
            Registration gone;
            m_live.TryRemove(capability, out gone);
            Enqueue(new Call { Kind = Kind.Remove, Capability = capability });
        }

        /// <summary>Queues an ADDCAP for every live capability: the renewal, every minute, and the whole of the repair after a failure.</summary>
        public void RenewAll()
        {
            // Everything live is owed from here on, so the flag is cleared first: a call that is dropped or fails sets it again.
            Volatile.Write(ref m_dirty, 0);
            foreach (UUID capability in m_live.Keys)
                Enqueue(new Call { Kind = Kind.Add, Capability = capability });
        }

        /// <summary>When a call was dropped or failed and the skip is over, sends every live registration again. Called every second by a timer.</summary>
        public void RecoverIfDue()
        {
            if (Volatile.Read(ref m_dirty) == 0 || m_clock().Ticks < Interlocked.Read(ref m_skipUntilTicks))
                return;

            RenewAll();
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
                    // The type only: a message can carry the request's URL, which has the token in it.
                    m_log.ErrorFormat("[INVENTORY SERVICE]: A control call to {0} failed ({1})", m_url, e.GetType().Name);
                }
                finally
                {
                    Interlocked.Decrement(ref m_pending);
                }
            }
        }

        private void Send(Call call)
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
                default:
                    path = "/CAPS/INV/REMCAP/" + m_token + "/" + call.Capability;
                    verb = "REMCAP";
                    break;
            }

            DateTime now = m_clock();
            if (now.Ticks < Interlocked.Read(ref m_skipUntilTicks))
            {
                Volatile.Write(ref m_dirty, 1);   // dropped: owed again once the skip is over
                return;
            }

            try
            {
                using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, m_url + path))
                using (HttpResponseMessage response = m_http.Send(request))
                {
                    if (response.StatusCode == HttpStatusCode.OK)
                    {
                        Interlocked.Exchange(ref m_skipUntilTicks, 0);
                        return;
                    }

                    // The path carries the token, so it is never logged: the service and the verb are.
                    m_log.WarnFormat("[INVENTORY SERVICE]: {0} {1} answered {2}; skipping it for {3} s", m_url, verb, (int)response.StatusCode, Backoff.TotalSeconds);
                }
            }
            catch (Exception e) when (e is HttpRequestException || e is OperationCanceledException || e is System.IO.IOException)
            {
                // A timeout is a TaskCanceledException, an OperationCanceledException.
                m_log.WarnFormat("[INVENTORY SERVICE]: {0} {1} failed ({2}); skipping it for {3} s", m_url, verb, e.GetType().Name, Backoff.TotalSeconds);
            }

            // What is missed while it is skipped is sent when the skip ends (RecoverIfDue), or by the next renewal, whichever is first.
            // A REMCAP that is dropped is not repaired: the lease (180 s) ends the registration.
            Volatile.Write(ref m_dirty, 1);
            Interlocked.Exchange(ref m_skipUntilTicks, (now + Backoff).Ticks);
        }

        public void Dispose()
        {
            if (m_renewal != null)
                m_renewal.Dispose();
            if (m_recovery != null)
                m_recovery.Dispose();
            m_queue.CompleteAdding();
            m_worker.Join(CallTimeout + CallTimeout);
            m_http.Dispose();
        }
    }
}
