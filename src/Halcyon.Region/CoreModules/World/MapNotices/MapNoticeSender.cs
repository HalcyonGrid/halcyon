// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Halcyon.Region.CoreModules.World.MapNotices
{
    /// <summary>
    /// One region's pending changes and the background sender of them (handoff brief 123 item M1). A region has one pending set of <see cref="MapChange"/>s; the first change after a quiet time opens a
    /// window of <see cref="MapNoticeSettings.Debounce"/> and the notice goes when it ends, with everything that was added in the meantime once each. Nothing is sent on the thread that made the
    /// change: <see cref="Add"/> and <see cref="NotePrim"/> take a lock for a few instructions and arm a timer, and the request is made by a task. Nothing is shared with another region but the
    /// <see cref="MapNoticeShared"/> client.
    /// <para>
    /// A prim change is held until the store has written it (<see cref="NotePrim"/>, <see cref="PrimsStored"/>) because the map service reads the databases; the other changes are noted after they are
    /// stored, by the code that stores them. Region start and stop are always sent; the other changes only when the rules the service publishes want them, and <see cref="MapChange.Environment"/> only
    /// when the service advertises it (an older one answers 400).
    /// </para>
    /// <para>
    /// A request that fails does not touch the region. 429 is tried again after its <c>Retry-After</c> and then at doubling waits up to a minute; 500, 502, 503 and an unreachable service at doubling waits
    /// up to five minutes; after <see cref="MaxRetries"/> tries in a row the changes stay pending for the next change to send. 403 and 400 are logged once for each cause and dropped; a 413 is split into one
    /// request for each change, or dropped and logged when it is one.
    /// </para>
    /// </summary>
    public sealed class MapNoticeSender : IDisposable
    {
        /// <summary>The most times one notice is tried again in a row before it is left pending for the next change to send.</summary>
        public const int MaxRetries = 8;

        private const int RulesBodyLimit = 64 * 1024;
        private static readonly TimeSpan RulesTimeout = TimeSpan.FromSeconds(15);
        private static readonly TimeSpan LongestRetryAfter = TimeSpan.FromSeconds(60);
        private static readonly TimeSpan LongestBackoff = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan FirstBackoff = TimeSpan.FromSeconds(2);

        private enum Kind
        {
            Done,
            Full,           // 429: try again after the service's time
            Unavailable,    // 500, 502, 503 or any other 5xx
            Unreachable,    // no answer
            TooLarge,       // 413
            Dropped,        // 400, 403 and what no retry can mend
        }

        private sealed class Result
        {
            public Kind Kind;
            public TimeSpan RetryAfter;
        }

        private readonly Guid m_region;
        private readonly MapNoticeSettings m_settings;
        private readonly MapNoticeShared m_shared;
        private readonly string m_updateUrl;
        private readonly string m_rulesUrl;
        private readonly object m_lock = new object();
        private readonly CancellationTokenSource m_cancel = new CancellationTokenSource();
        private readonly Timer m_timer;
        private Timer m_rulesTimer;

        private MapChange m_pending;
        private bool m_online;
        private bool m_stopped;
        private bool m_armed;
        private bool m_sending;
        private Task m_cycle = Task.CompletedTask;
        private Task m_firstRules = Task.CompletedTask;
        private int m_readingRules;
        private volatile MapRules m_rules;
        private long m_primOldest;
        private long m_primNewest;

        public MapNoticeSender(Guid region, MapNoticeSettings settings, MapNoticeShared shared)
        {
            m_region = region;
            m_settings = settings;
            m_shared = shared;
            string id = region.ToString("D");
            m_updateUrl = settings.BaseUrl + "/updateregion/" + id;
            m_rulesUrl = settings.BaseUrl + "/maprules/" + id;
            m_timer = new Timer(OnTimer, null, System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite);
        }

        /// <summary>The rules last read, or null before the first read (or when none could be read).</summary>
        public MapRules Rules { get { return m_rules; } }

        /// <summary>The region is online: it tells the service so, and reads the rules. What was loaded before it was online is covered by the start.</summary>
        public void Start()
        {
            lock (m_lock)
            {
                if (m_online || m_stopped)
                    return;
                m_online = true;
                m_pending |= MapChange.RegionStart;
                m_firstRules = Task.Run(() => ReadRulesAsync());
                m_rulesTimer = new Timer(_ => { _ = ReadRulesAsync(); }, null, m_settings.RulesRefresh, m_settings.RulesRefresh);
                Arm(TimeSpan.Zero);
            }
        }

        /// <summary>A change that was stored: it is sent at the end of the window. A change before the region is online, or after it has gone, is not noted.</summary>
        public void Add(MapChange change)
        {
            lock (m_lock)
            {
                if (!m_online || m_stopped)
                    return;
                m_pending |= change;
                if (!m_armed && !m_sending)
                    Arm(m_settings.Debounce);
            }
        }

        /// <summary>
        /// A prim that the map shows was changed in the scene (not yet stored). A prim whose code the service ignores is not noted. It is held until <see cref="PrimsStored"/> says the store
        /// has written everything changed before it started.
        /// </summary>
        public void NotePrim(int pcode)
        {
            MapRules rules = m_rules;
            if (rules != null && rules.Ignores(pcode))
                return;

            lock (m_lock)
            {
                if (!m_online || m_stopped)
                    return;
                long now = Stopwatch.GetTimestamp();
                if (m_primOldest == 0)
                    m_primOldest = now;
                m_primNewest = now;
            }
        }

        /// <summary>
        /// A store of changed objects finished. <paramref name="startedAt"/> is the <see cref="Stopwatch.GetTimestamp"/> from before it chose what to write, so a prim noted before that time is in the
        /// database and one noted after may not be: it waits for the next store.
        /// </summary>
        public void PrimsStored(long startedAt)
        {
            bool release = false;
            lock (m_lock)
            {
                if (m_primOldest != 0 && m_primOldest < startedAt)
                {
                    release = true;
                    if (m_primNewest < startedAt)
                        m_primOldest = m_primNewest = 0;
                    else
                        m_primOldest = startedAt;
                }
            }

            if (release)
                Add(MapChange.Prim);
        }

        /// <summary>
        /// The region leaves: what is pending goes with <see cref="MapChange.RegionStop"/> in one request, which waits for its answer for the stop time-out at the most (a fraction of it once a stop in this
        /// process has run out of time). Never throws.
        /// </summary>
        public void Stop()
        {
            MapChange last;
            lock (m_lock)
            {
                if (m_stopped)
                    return;
                m_stopped = true;
                if (!m_online)
                {
                    DisposeTimers();
                    return;
                }
            }

            // The send that is under way is cancelled, and what it was carrying goes back to the pending set: the stop takes everything in one request.
            m_cancel.Cancel();
            DisposeTimers();
            try
            {
                m_cycle.Wait(TimeSpan.FromSeconds(1));
            }
            catch (Exception)
            {
            }

            lock (m_lock)
            {
                last = Filter(m_pending & ~MapChange.RegionStart) | MapChange.RegionStop;
                m_pending = MapChange.None;
            }

            TimeSpan timeout = m_shared.StopTimedOut ? TimeSpan.FromTicks(m_settings.StopTimeout.Ticks / 4) : m_settings.StopTimeout;
            try
            {
                using (CancellationTokenSource limit = new CancellationTokenSource(timeout))
                {
                    try
                    {
                        PostAsync(last, limit.Token, null).GetAwaiter().GetResult();
                    }
                    catch (OperationCanceledException)
                    {
                        m_shared.StopTimedOut = true;
                        m_shared.Log(MapNoticeShared.Level.Debug, "[MAPNOTICE] The map service did not answer the stop notice in time; the close goes on without it.");
                    }
                }
            }
            catch (Exception e)
            {
                m_shared.Log(MapNoticeShared.Level.Debug, "[MAPNOTICE] The stop notice to the map service was not sent (" + e.GetType().Name + ")");
            }
        }

        public void Dispose()
        {
            lock (m_lock)
            {
                m_stopped = true;
            }
            m_cancel.Cancel();
            DisposeTimers();
        }

        private void DisposeTimers()
        {
            m_timer.Dispose();
            Timer rules = m_rulesTimer;
            if (rules != null)
                rules.Dispose();
        }

        // Called with the lock held.
        private void Arm(TimeSpan delay)
        {
            if (m_stopped)
                return;
            m_armed = true;
            try
            {
                m_timer.Change(delay, System.Threading.Timeout.InfiniteTimeSpan);
            }
            catch (ObjectDisposedException)
            {
                m_armed = false;
            }
        }

        private void OnTimer(object state)
        {
            lock (m_lock)
            {
                m_armed = false;
                if (m_stopped || m_sending || m_pending == MapChange.None)
                    return;
                m_sending = true;
                m_cycle = Task.Run(SendCycleAsync);
            }
        }

        /// <summary>Sends what is pending, and again after a wait while the service says to wait, up to <see cref="MaxRetries"/> times.</summary>
        private async Task SendCycleAsync()
        {
            CancellationToken cancel = m_cancel.Token;
            int failures = 0;
            bool gaveUp = false;
            try
            {
                await m_firstRules.ConfigureAwait(false);

                while (!cancel.IsCancellationRequested)
                {
                    MapChange take;
                    lock (m_lock)
                    {
                        take = m_pending;
                        m_pending = MapChange.None;
                    }

                    MapChange send = Filter(take);
                    if (send == MapChange.None)
                        return;

                    Result result;
                    try
                    {
                        result = await PostAsync(send, cancel, rejected => send = rejected).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        Return(send);
                        return;
                    }

                    if (result.Kind == Kind.Done)
                    {
                        m_shared.ClearCauses();
                        return;   // what was added meanwhile is sent at the end of the next window: the finally below opens it
                    }

                    if (result.Kind == Kind.Dropped)
                        return;

                    // A retry: what was not delivered goes back and joins whatever came meanwhile.
                    Return(send);
                    failures++;
                    if (failures > MaxRetries)
                    {
                        gaveUp = true;   // no window is opened for what stays pending: the next change opens it
                        if (result.Kind == Kind.Unreachable)
                            m_shared.LogOnce("gave-up-unreachable", MapNoticeShared.Level.Debug, "[MAPNOTICE] The map service could not be reached after " + MaxRetries + " tries; the changes stay pending and go with the next change.");
                        else
                            m_shared.LogOnce("gave-up", MapNoticeShared.Level.Warn,
                                "[MAPNOTICE] The map service did not take the notices after " + MaxRetries + " tries; they stay pending and go with the next change. The region is not affected.");
                        return;
                    }

                    TimeSpan wait = result.Kind == Kind.Full ? Doubling(result.RetryAfter, failures, LongestRetryAfter) : Doubling(FirstBackoff, failures, LongestBackoff);
                    await m_shared.RetryDelay(wait, cancel).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception e)
            {
                m_shared.Log(MapNoticeShared.Level.Debug, "[MAPNOTICE] A notice was not sent (" + e.GetType().Name + ")");
            }
            finally
            {
                lock (m_lock)
                {
                    m_sending = false;
                    if (!gaveUp && !m_stopped && !m_armed && m_pending != MapChange.None)
                        Arm(m_settings.Debounce);
                }
            }
        }

        private static TimeSpan Doubling(TimeSpan first, int attempt, TimeSpan longest)
        {
            double seconds = first.TotalSeconds * Math.Pow(2, attempt - 1);
            return seconds >= longest.TotalSeconds ? longest : TimeSpan.FromSeconds(seconds);
        }

        private void Return(MapChange changes)
        {
            lock (m_lock)
                m_pending |= changes;
        }

        /// <summary>What the service wants of a set: start and stop always; the rest as the rules say, and nothing of the environment before the service has said it knows it.</summary>
        private MapChange Filter(MapChange set)
        {
            MapRules rules = m_rules;
            if (rules == null)
                return set & ~MapChange.Environment;

            if (!rules.WantsPrim)
                set &= ~MapChange.Prim;
            if (!rules.WantsTerrain)
                set &= ~(MapChange.TerrainElevation | MapChange.TerrainTexture);
            if (!rules.WantsEnvironment)
                set &= ~MapChange.Environment;
            return set;
        }

        // ---- the requests

        /// <summary>
        /// One update. A 413 of a set of several changes is sent again one change at a time; the changes of those that must be tried again are given to <paramref name="retry"/> (and the result is that retry).
        /// </summary>
        private async Task<Result> PostAsync(MapChange changes, CancellationToken cancel, Action<MapChange> retry)
        {
            Result result = await PostOnceAsync(changes, cancel).ConfigureAwait(false);
            if (result.Kind != Kind.TooLarge)
                return result;

            MapChange[] each = MapChanges.Each(changes).ToArray();
            if (each.Length <= 1)
            {
                m_shared.LogOnce("413", MapNoticeShared.Level.Warn, "[MAPNOTICE] The map service answered 413 (the notice is too large) to a notice of one change; it is dropped.");
                return new Result { Kind = Kind.Dropped };
            }

            MapChange again = MapChange.None;
            Result worst = new Result { Kind = Kind.Done };
            foreach (MapChange one in each)
            {
                Result part = await PostOnceAsync(one, cancel).ConfigureAwait(false);
                if (part.Kind == Kind.Full || part.Kind == Kind.Unavailable || part.Kind == Kind.Unreachable)
                {
                    again |= one;
                    worst = part;
                }
                else if (part.Kind == Kind.TooLarge)
                {
                    m_shared.LogOnce("413", MapNoticeShared.Level.Warn, "[MAPNOTICE] The map service answered 413 (the notice is too large) to a notice of one change; it is dropped.");
                }
            }

            retry?.Invoke(again);
            return again == MapChange.None ? new Result { Kind = Kind.Done } : worst;
        }

        private async Task<Result> PostOnceAsync(MapChange changes, CancellationToken cancel)
        {
            string body = "{\"changes\":[" + string.Join(",", MapChanges.Names(changes).Select(n => "\"" + n + "\"")) + "]}";
            using (HttpRequestMessage request = m_shared.CreateUpdateRequest(m_updateUrl, body, m_settings.Key))
            using (CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancel))
            {
                limit.CancelAfter(m_settings.Timeout);
                try
                {
                    using (HttpResponseMessage response = await m_shared.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false))
                        return Classify(response);
                }
                catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
                {
                    // The request's own time-out (or the connection's): the service did not answer. A cancellation by the caller (the region is leaving, the stop ran out of time) is the caller's to see.
                    m_shared.Log(MapNoticeShared.Level.Debug, "[MAPNOTICE] The map service did not answer in time; the changes stay pending and the next change sends them again.");
                    return new Result { Kind = Kind.Unreachable };
                }
                catch (HttpRequestException e)
                {
                    if (e.InnerException is System.Security.Authentication.AuthenticationException)
                    {
                        m_shared.LogOnce("tls", MapNoticeShared.Level.Warn,
                            "[MAPNOTICE] The map service's certificate was not accepted. The check is the system's own, with no exception for a self-signed certificate: give the service a certificate the system trusts, or add its authority to the system's trust store.");
                    }
                    else
                    {
                        m_shared.Log(MapNoticeShared.Level.Debug, "[MAPNOTICE] The map service could not be reached (" + e.GetType().Name + "); the changes stay pending and the next change sends them again.");
                    }
                    return new Result { Kind = Kind.Unreachable };
                }
                catch (System.IO.IOException e)
                {
                    m_shared.Log(MapNoticeShared.Level.Debug, "[MAPNOTICE] The map service could not be reached (" + e.GetType().Name + "); the changes stay pending and the next change sends them again.");
                    return new Result { Kind = Kind.Unreachable };
                }
            }
        }

        private Result Classify(HttpResponseMessage response)
        {
            int status = (int)response.StatusCode;
            if (status >= 200 && status < 300)
                return new Result { Kind = Kind.Done };

            switch (status)
            {
                case 429:
                    return new Result { Kind = Kind.Full, RetryAfter = RetryAfter(response) };
                case 413:
                    return new Result { Kind = Kind.TooLarge };
                case 403:
                    m_shared.LogOnce("403", MapNoticeShared.Level.Error,
                        "[MAPNOTICE] The map service refused the key ([MapNotices] key). Change notices are not accepted until the key matches the service's; the region is not affected.");
                    return new Result { Kind = Kind.Dropped };
                case 400:
                    m_shared.LogOnce("400", MapNoticeShared.Level.Warn,
                        "[MAPNOTICE] The map service answered 400 to a notice (it did not understand it: a service that is older than this region may not know a change name). The notice is dropped; the region is not affected.");
                    return new Result { Kind = Kind.Dropped };
            }

            if (status >= 500)
            {
                m_shared.Log(MapNoticeShared.Level.Debug, "[MAPNOTICE] The map service answered " + status + "; the changes stay pending and are tried again later.");
                return new Result { Kind = Kind.Unavailable };
            }

            m_shared.LogOnce("status-" + status, MapNoticeShared.Level.Warn, "[MAPNOTICE] The map service answered " + status + " to a notice, which is not an answer this region knows; the notice is dropped.");
            return new Result { Kind = Kind.Dropped };
        }

        private static TimeSpan RetryAfter(HttpResponseMessage response)
        {
            TimeSpan wait = TimeSpan.FromSeconds(1);
            System.Net.Http.Headers.RetryConditionHeaderValue header = response.Headers.RetryAfter;
            if (header?.Delta != null)
                wait = header.Delta.Value;
            else if (header?.Date != null)
                wait = header.Date.Value - DateTimeOffset.UtcNow;
            if (wait < TimeSpan.FromSeconds(1))
                wait = TimeSpan.FromSeconds(1);
            return wait > LongestRetryAfter ? LongestRetryAfter : wait;
        }

        // ---- the rules

        private async Task ReadRulesAsync()
        {
            if (Interlocked.Exchange(ref m_readingRules, 1) != 0)
                return;
            try
            {
                using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, m_rulesUrl))
                using (CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(m_cancel.Token))
                {
                    limit.CancelAfter(RulesTimeout);
                    // The rules are public: the key goes with updates only.
                    using (HttpResponseMessage response = await m_shared.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false))
                    {
                        if (!response.IsSuccessStatusCode)
                        {
                            m_shared.Log(MapNoticeShared.Level.Debug, "[MAPNOTICE] The map service answered " + (int)response.StatusCode + " to a read of its rules; the rules known stay in force.");
                            return;
                        }

                        string text = await ReadLimitedAsync(response, limit.Token).ConfigureAwait(false);
                        MapRules rules = MapRules.Parse(text);
                        if (rules == null)
                            m_shared.Log(MapNoticeShared.Level.Debug, "[MAPNOTICE] The map service's rules could not be read; the rules known stay in force.");
                        else
                            m_rules = rules;
                    }
                }
            }
            catch (Exception e)
            {
                m_shared.Log(MapNoticeShared.Level.Debug, "[MAPNOTICE] The map service's rules were not read (" + e.GetType().Name + "); the rules known stay in force.");
            }
            finally
            {
                Volatile.Write(ref m_readingRules, 0);
            }
        }

        private static async Task<string> ReadLimitedAsync(HttpResponseMessage response, CancellationToken cancel)
        {
            using (System.IO.Stream stream = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false))
            {
                byte[] buffer = new byte[RulesBodyLimit + 1];
                int total = 0;
                while (total < buffer.Length)
                {
                    int read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), cancel).ConfigureAwait(false);
                    if (read == 0)
                        break;
                    total += read;
                }
                return total > RulesBodyLimit ? null : Encoding.UTF8.GetString(buffer, 0, total);
            }
        }
    }
}
