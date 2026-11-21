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
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using log4net;
using LibreMetaverse;

namespace Halcyon.Region.CoreModules.Capabilities
{
    /// <summary>
    /// How long the region's side of Aperture's control protocol waits and retries. The defaults are the ones the region
    /// runs with; tests pass shorter ones.
    /// </summary>
    public sealed class ApertureTiming
    {
        /// <summary>The longest one control request may take.</summary>
        public TimeSpan CallTimeout = TimeSpan.FromSeconds(5);

        /// <summary>The longest one try of the registration at login may take (it is also held to what is left of <see cref="RegisterBudget"/>).</summary>
        public TimeSpan RegisterAttemptTimeout = TimeSpan.FromSeconds(1);

        /// <summary>The whole of the registration at login, tries and pauses between them: a login waits at most this long.</summary>
        public TimeSpan RegisterBudget = TimeSpan.FromSeconds(2);

        /// <summary>The pause before the second try of the registration; it doubles before each one after.</summary>
        public TimeSpan RegisterRetryDelay = TimeSpan.FromMilliseconds(300);

        /// <summary>
        /// After a request to an instance fails, requests to it that are not the login's registration are skipped for this
        /// long (the re-sync brings back what they would have said), so a dead host costs one timeout, not one per avatar.
        /// </summary>
        public TimeSpan InstanceBackoff = TimeSpan.FromSeconds(15);

        /// <summary>The clock the backoff and the log interval are read from; a test passes one it moves by hand, so that a window cannot end while a slow machine is still inside the test.</summary>
        public TimeProvider Clock = TimeProvider.System;

        /// <summary>At most one failure per instance is logged in this time; the log line says how many were left out.</summary>
        public TimeSpan LogInterval = TimeSpan.FromSeconds(30);

        /// <summary>How many avatars a re-sync pass brings up to date at once.</summary>
        public int ResyncConcurrency = 4;
    }

    /// <summary>
    /// The region's side of Aperture's control protocol (ADR 0027, docs/aperture/api.md) for one or several Aperture
    /// instances. Aperture keeps a capability's registration, its bandwidth limit and its pause state in memory, so every
    /// control verb goes to every instance the region is configured with, and the region keeps what it has told them so that
    /// a restarted or newly added instance can be brought up to date (<see cref="ResyncAsync"/>).
    ///
    /// <list type="bullet">
    /// <item><see cref="Register"/> (ADDCAP at login) blocks its caller for at most <see cref="ApertureTiming.RegisterBudget"/>,
    /// tries every instance at once, and succeeds when at least one answers 200. It is called on the login's thread, not the
    /// scene's frame loop.</item>
    /// <item><see cref="Pause"/>, <see cref="Resume"/>, <see cref="SetLimit"/> and <see cref="Remove"/> only record the new
    /// state and queue the request: nothing is sent on the caller's thread, and no lock the caller holds is held across a
    /// network call (the deregistration is raised inside CapabilitiesModule's lock, the bandwidth from a network thread).
    /// The requests for one capability are sent one at a time in the order they were made, so a PAUSE never overtakes the
    /// RESUME after it and nothing is sent after the REMCAP.</item>
    /// <item><see cref="ResyncAsync"/> is one pass over the registered capabilities with
    /// <see cref="ApertureTiming.ResyncConcurrency"/> in hand at once. Each capability's re-sync is queued behind its
    /// other requests and reads the state when it runs; a capability removed in the meantime is skipped, so a re-sync can
    /// never bring back what REMCAP took away.</item>
    /// </list>
    ///
    /// A request that fails is logged with the instance and the verb, never the URL (it carries the token), at most once per
    /// <see cref="ApertureTiming.LogInterval"/> per instance.
    /// </summary>
    public sealed class ApertureControl : IDisposable
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private enum Step { Pause, Resume, Limit, Remove, Resync }

        private sealed class Item
        {
            public Step Step;
            public TaskCompletionSource<bool> Done;   // set for a re-sync, which a pass waits for
        }

        private sealed class Registration
        {
            public readonly UUID Capability;
            public readonly string[] Instances;

            // Everything below is guarded by lock (this).
            public int Limit;
            public bool Paused;
            public bool Removed;
            public bool ResumeOwed;   // the last RESUME did not reach every instance
            public bool Draining;
            public TaskCompletionSource<bool> ResyncPending;
            public readonly Queue<Item> Queue = new Queue<Item>();

            public Registration(UUID capability, string[] instances)
            {
                Capability = capability;
                Instances = instances;
            }
        }

        private sealed class Instance
        {
            public long SkipUntil;        // Stopwatch ticks; requests other than the login's are skipped until then
            public long NextLog;          // Stopwatch ticks
            public int Suppressed;
            public bool Failing;
        }

        private readonly string m_token;
        private readonly ApertureTiming m_timing;
        private readonly HttpClient m_http;
        private readonly ConcurrentDictionary<UUID, Registration> m_registrations = new ConcurrentDictionary<UUID, Registration>();
        private readonly ConcurrentDictionary<string, Instance> m_instances = new ConcurrentDictionary<string, Instance>();
        private Timer m_resyncTimer;
        private int m_resyncing;
        private int m_pending;
        private bool m_disposed;

        /// <param name="token">Aperture's AdminToken.</param>
        /// <param name="timing">Timeouts and retries; null for the defaults.</param>
        /// <param name="handler">The HTTP stack, for tests; null for the real one.</param>
        public ApertureControl(string token, ApertureTiming timing = null, HttpMessageHandler handler = null)
        {
            m_token = token ?? throw new ArgumentNullException(nameof(token));
            m_timing = timing ?? new ApertureTiming();
            m_http = handler == null
                ? new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
                : new HttpClient(handler, false);
            m_http.Timeout = Timeout.InfiniteTimeSpan;   // each request has its own, from a token
        }

        /// <summary>How many capabilities are registered (and not removed).</summary>
        public int Count { get { return m_registrations.Count; } }

        #region Register

        /// <summary>
        /// Registers a capability (ADDCAP) with every instance. Blocks, for at most the registration budget (about two
        /// seconds): tries every instance at once, and again after a short pause if none answered 200. Returns true when at
        /// least one instance acknowledged: the capability is then offered, and the re-sync brings the others up to date.
        /// Returns false, having logged an error, when none did; nothing is then registered.
        /// </summary>
        public bool Register(UUID capability, string[] instances)
        {
            if (instances == null || instances.Length == 0)
                throw new ArgumentException("No Aperture instance to register with.", nameof(instances));

            Registration registration = new Registration(capability, instances);
            long start = Stopwatch.GetTimestamp();
            TimeSpan delay = m_timing.RegisterRetryDelay;

            for (int attempt = 1; ; attempt++)
            {
                TimeSpan remaining = m_timing.RegisterBudget - Stopwatch.GetElapsedTime(start);
                if (remaining <= TimeSpan.Zero)
                    break;

                TimeSpan timeout = remaining < m_timing.RegisterAttemptTimeout ? remaining : m_timing.RegisterAttemptTimeout;
                int acknowledged = Task.Run(() => SendToAllAsync(registration.Instances, "ADDCAP", AddCapPath(capability, null), timeout, true)).GetAwaiter().GetResult();
                if (acknowledged > 0)
                {
                    m_registrations[capability] = registration;
                    return true;
                }

                remaining = m_timing.RegisterBudget - Stopwatch.GetElapsedTime(start);
                if (remaining <= delay)
                    break;

                Thread.Sleep(delay);
                delay += delay;
            }

            m_log.ErrorFormat("[APERTURE] No Aperture instance acknowledged the registration of a capability ({0}): the avatar is offered no texture, mesh or asset capabilities.",
                String.Join(", ", instances));
            return false;
        }

        #endregion

        #region The verbs that follow a registration (never block)

        /// <summary>Holds the capability's requests in Aperture from now on (a region crossing starts).</summary>
        public void Pause(UUID capability)
        {
            Registration registration;
            if (!m_registrations.TryGetValue(capability, out registration))
                return;

            lock (registration)
            {
                if (registration.Removed)
                    return;
                registration.Paused = true;
                Enqueue(registration, Step.Pause, null);
            }
        }

        /// <summary>Lets them through again.</summary>
        public void Resume(UUID capability)
        {
            Registration registration;
            if (!m_registrations.TryGetValue(capability, out registration))
                return;

            lock (registration)
            {
                if (registration.Removed)
                    return;
                registration.Paused = false;
                Enqueue(registration, Step.Resume, null);
            }
        }

        /// <summary>Limits the capability to this many bytes per second (the viewer's slider); 0 lifts the limit.</summary>
        public void SetLimit(UUID capability, int bytesPerSecond)
        {
            Registration registration;
            if (!m_registrations.TryGetValue(capability, out registration))
                return;

            lock (registration)
            {
                if (registration.Removed)
                    return;
                registration.Limit = Math.Max(0, bytesPerSecond);
                Enqueue(registration, Step.Limit, null);
            }
        }

        /// <summary>
        /// Removes the capability (REMCAP) from every instance, after anything still queued for it. From this call on
        /// nothing else is sent for it, and the re-sync skips it.
        /// </summary>
        public void Remove(UUID capability)
        {
            Registration registration;
            if (!m_registrations.TryRemove(capability, out registration))
                return;

            lock (registration)
            {
                registration.Removed = true;
                Enqueue(registration, Step.Remove, null);
            }
        }

        #endregion

        #region The re-sync

        /// <summary>
        /// Starts the re-sync: one pass now and then every <paramref name="interval"/>, so that an instance that was down,
        /// restarted or added learns the capabilities it is missing within one interval.
        /// </summary>
        public void StartResync(TimeSpan interval)
        {
            if (interval <= TimeSpan.Zero)
                return;

            lock (m_instances)
            {
                if (m_resyncTimer != null || m_disposed)
                    return;
                m_resyncTimer = new Timer(_ => { Task ignored = ResyncAsync(); }, null, interval, interval);
            }
        }

        /// <summary>
        /// One re-sync pass: for every registered capability, ADDCAP with the limit the region last set (and, if paused,
        /// PAUSE) to every instance. A pass already running makes this one return at once. Never throws.
        /// </summary>
        public async Task ResyncAsync(CancellationToken cancellation = default)
        {
            if (Interlocked.CompareExchange(ref m_resyncing, 1, 0) != 0)
                return;

            try
            {
                // The one allocation that grows with the avatars: the snapshot the pass walks.
                Registration[] snapshot = m_registrations.Values.ToArray();
                if (snapshot.Length == 0)
                    return;

                ParallelOptions options = new ParallelOptions
                {
                    MaxDegreeOfParallelism = Math.Max(1, m_timing.ResyncConcurrency),
                    CancellationToken = cancellation,
                };
                await Parallel.ForEachAsync(snapshot, options, async (registration, token) =>
                {
                    Task done = null;
                    lock (registration)
                    {
                        if (!registration.Removed)
                        {
                            if (registration.ResyncPending == null)
                            {
                                registration.ResyncPending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                                Enqueue(registration, Step.Resync, registration.ResyncPending);
                            }
                            done = registration.ResyncPending.Task;
                        }
                    }

                    if (done != null)
                        await done.ConfigureAwait(false);
                }).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("[APERTURE] The re-sync of the capabilities failed: {0}", e.Message);
            }
            finally
            {
                Volatile.Write(ref m_resyncing, 0);
            }
        }

        #endregion

        #region The per-capability queue

        // Called with the registration's lock held; sends nothing.
        private void Enqueue(Registration registration, Step step, TaskCompletionSource<bool> done)
        {
            registration.Queue.Enqueue(new Item { Step = step, Done = done });
            Interlocked.Increment(ref m_pending);

            if (registration.Draining)
                return;

            registration.Draining = true;
            Task ignored = Task.Run(() => DrainAsync(registration));
        }

        private async Task DrainAsync(Registration registration)
        {
            while (true)
            {
                Item item;
                lock (registration)
                {
                    if (!registration.Queue.TryDequeue(out item))
                    {
                        registration.Draining = false;
                        return;
                    }
                }

                try
                {
                    await RunAsync(registration, item.Step).ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[APERTURE] A control request failed unexpectedly: {0}", e.Message);
                }
                finally
                {
                    if (item.Step == Step.Resync)
                    {
                        lock (registration)
                            registration.ResyncPending = null;
                    }

                    item.Done?.TrySetResult(true);
                    Interlocked.Decrement(ref m_pending);
                }
            }
        }

        private async Task RunAsync(Registration registration, Step step)
        {
            string cap = registration.Capability.ToString();
            string[] instances = registration.Instances;
            TimeSpan timeout = m_timing.CallTimeout;

            switch (step)
            {
                case Step.Pause:
                    await SendToAllAsync(instances, "PAUSE", AssetCapsModule.PAUSE_TOKEN_URL + m_token + "/" + cap, timeout, false).ConfigureAwait(false);
                    break;

                case Step.Resume:
                {
                    int acknowledged = await SendToAllAsync(instances, "RESUME", AssetCapsModule.RESUME_TOKEN_URL + m_token + "/" + cap, timeout, false).ConfigureAwait(false);
                    lock (registration)
                        registration.ResumeOwed = acknowledged < instances.Length;
                    break;
                }

                case Step.Limit:
                {
                    // The limit when this runs, not when it was asked for: a queue of slider moves sends the last one.
                    int limit;
                    lock (registration)
                        limit = registration.Limit;
                    await SendToAllAsync(instances, "LIMIT", LimitPath(registration.Capability, limit), timeout, false).ConfigureAwait(false);
                    break;
                }

                case Step.Remove:
                    await SendToAllAsync(instances, "REMCAP", AssetCapsModule.REM_CAPS_TOKEN_URL + m_token + "/" + cap, timeout, false).ConfigureAwait(false);
                    break;

                case Step.Resync:
                    await ResyncOneAsync(registration, timeout).ConfigureAwait(false);
                    break;
            }
        }

        private async Task ResyncOneAsync(Registration registration, TimeSpan timeout)
        {
            int limit;
            bool paused;
            bool resumeOwed;
            lock (registration)
            {
                // Removed while this waited its turn: REMCAP is behind us in the queue or already sent, and nothing may
                // add the capability back. (Every request for one capability is sent from this loop, one at a time, so the
                // check and the sends below cannot interleave with the REMCAP.)
                if (registration.Removed)
                    return;
                limit = registration.Limit;
                paused = registration.Paused;
                resumeOwed = registration.ResumeOwed;
            }

            Task<bool>[] each = new Task<bool>[registration.Instances.Length];
            for (int i = 0; i < each.Length; i++)
                each[i] = ResyncInstanceAsync(registration.Capability, registration.Instances[i], limit, paused, resumeOwed, timeout);

            bool[] results = await Task.WhenAll(each).ConfigureAwait(false);
            if (resumeOwed && !paused && results.All(r => r))
            {
                lock (registration)
                {
                    if (!registration.Paused)
                        registration.ResumeOwed = false;
                }
            }
        }

        /// <summary>
        /// What one instance is told: ADDCAP (idempotent; a restarted instance has nothing, a healthy one is unchanged),
        /// the limit (ADDCAP with 0 lifts a limit, and LIMIT applies the slider maximum's raise that ADDCAP's limit does not),
        /// and PAUSE if the capability is paused. A RESUME the last time did not reach every instance is repeated.
        /// </summary>
        private async Task<bool> ResyncInstanceAsync(UUID capability, string instance, int limit, bool paused, bool resumeOwed, TimeSpan timeout)
        {
            string cap = capability.ToString();
            if (!await SendAsync(instance, "ADDCAP", AddCapPath(capability, limit > 0 ? (int?)null : 0), timeout, false).ConfigureAwait(false))
                return false;

            if (limit > 0 && !await SendAsync(instance, "LIMIT", LimitPath(capability, limit), timeout, false).ConfigureAwait(false))
                return false;

            if (paused)
                return await SendAsync(instance, "PAUSE", AssetCapsModule.PAUSE_TOKEN_URL + m_token + "/" + cap, timeout, false).ConfigureAwait(false);

            if (resumeOwed)
                return await SendAsync(instance, "RESUME", AssetCapsModule.RESUME_TOKEN_URL + m_token + "/" + cap, timeout, false).ConfigureAwait(false);

            return true;
        }

        #endregion

        #region The wire

        private string AddCapPath(UUID capability, int? bandwidth)
        {
            string path = AssetCapsModule.ADD_CAPS_TOKEN_URL + m_token + "/" + capability;
            return bandwidth.HasValue ? path + "/" + bandwidth.Value : path;
        }

        private string LimitPath(UUID capability, int limit)
        {
            return AssetCapsModule.LIMIT_TOKEN_URL + m_token + "/" + capability + "/" + limit;
        }

        /// <summary>Sends one request to every instance at once; returns how many answered 200.</summary>
        private async Task<int> SendToAllAsync(string[] instances, string verb, string path, TimeSpan timeout, bool force)
        {
            if (instances.Length == 1)
                return await SendAsync(instances[0], verb, path, timeout, force).ConfigureAwait(false) ? 1 : 0;

            Task<bool>[] each = new Task<bool>[instances.Length];
            for (int i = 0; i < each.Length; i++)
                each[i] = SendAsync(instances[i], verb, path, timeout, force);

            bool[] results = await Task.WhenAll(each).ConfigureAwait(false);
            return results.Count(r => r);
        }

        /// <summary>
        /// One GET to one instance. False when it did not answer 200, when it is being skipped (it failed lately, and
        /// <paramref name="force"/> is false) or when the region is stopping. Never throws.
        /// </summary>
        private async Task<bool> SendAsync(string instance, string verb, string path, TimeSpan timeout, bool force)
        {
            Instance state = m_instances.GetOrAdd(instance, _ => new Instance());
            if (!force && m_timing.Clock.GetTimestamp() < Volatile.Read(ref state.SkipUntil))
                return false;

            string failure;
            try
            {
                using (CancellationTokenSource cancel = new CancellationTokenSource(timeout))
                using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, instance + path))
                using (HttpResponseMessage response = await m_http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel.Token).ConfigureAwait(false))
                {
                    if (response.StatusCode == HttpStatusCode.OK)
                    {
                        Succeeded(instance, state);
                        return true;
                    }

                    failure = "answered " + (int)response.StatusCode;
                }
            }
            catch (OperationCanceledException)
            {
                failure = "did not answer within " + timeout.TotalSeconds.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " s";
            }
            catch (ObjectDisposedException)
            {
                return false;   // the region is stopping
            }
            catch (Exception e)
            {
                // The message of an HttpRequestException names the host and the reason (connection refused), not the URL.
                failure = "failed (" + e.GetType().Name + (e.InnerException != null ? ": " + e.InnerException.Message : String.Empty) + ")";
            }

            Failed(instance, state, verb, failure);
            return false;
        }

        private void Succeeded(string instance, Instance state)
        {
            bool recovered;
            lock (state)
            {
                recovered = state.Failing;
                state.Failing = false;
                state.Suppressed = 0;
                state.NextLog = 0;
            }
            Volatile.Write(ref state.SkipUntil, 0);

            if (recovered)
                m_log.InfoFormat("[APERTURE] Aperture at {0} is answering again.", instance);
        }

        private void Failed(string instance, Instance state, string verb, string failure)
        {
            long now = m_timing.Clock.GetTimestamp();
            long ticksPerSecond = m_timing.Clock.TimestampFrequency;
            Volatile.Write(ref state.SkipUntil, now + (long)(m_timing.InstanceBackoff.TotalSeconds * ticksPerSecond));

            int suppressed = 0;
            bool log;
            lock (state)
            {
                state.Failing = true;
                log = now >= state.NextLog;
                if (log)
                {
                    suppressed = state.Suppressed;
                    state.Suppressed = 0;
                    state.NextLog = now + (long)(m_timing.LogInterval.TotalSeconds * ticksPerSecond);
                }
                else
                {
                    state.Suppressed++;
                }
            }

            if (log)
            {
                m_log.WarnFormat("[APERTURE] {0} to the Aperture at {1} {2}{3}.",
                    verb, instance, failure, suppressed > 0 ? " (" + suppressed + " more failures since the last line were not logged)" : String.Empty);
            }
        }

        #endregion

        /// <summary>Waits until every queued request has been sent or given up on. For tests and an orderly stop.</summary>
        public bool WaitUntilIdle(TimeSpan timeout)
        {
            Stopwatch watch = Stopwatch.StartNew();
            while (Volatile.Read(ref m_pending) > 0)
            {
                if (watch.Elapsed > timeout)
                    return false;
                Thread.Sleep(5);
            }
            return true;
        }

        public void Dispose()
        {
            lock (m_instances)
            {
                if (m_disposed)
                    return;
                m_disposed = true;
                m_resyncTimer?.Dispose();
            }

            // Let the deregistrations of the avatars that are leaving go out before the connections close.
            WaitUntilIdle(m_timing.CallTimeout);
            m_http.Dispose();
        }
    }
}
