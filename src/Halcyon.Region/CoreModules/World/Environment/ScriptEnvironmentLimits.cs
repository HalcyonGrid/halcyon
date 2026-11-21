// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Linq;
using LibreMetaverse;

namespace Halcyon.Region.CoreModules.World.LightShare
{
    /// <summary>
    /// The throttle on <c>llSetEnvironment</c> (<c>ENV_THROTTLE</c>, the wiki's "the scripts have exceeded the throttle"): a token bucket for each script and one for the whole region, so that no script and no crowd of
    /// scripts can make the region write a row and tell its agents at the speed a script loops. The numbers are Halcyon's own (docs/environment.md); the clock is a parameter so a test does not wait.
    /// </summary>
    public sealed class ScriptEnvironmentThrottle
    {
        private sealed class Bucket
        {
            public double Tokens;
            public long Last;
        }

        private readonly Func<long> m_now;
        private readonly int m_scriptBurst;
        private readonly double m_scriptPerSecond;
        private readonly int m_regionBurst;
        private readonly double m_regionPerSecond;
        private readonly Dictionary<UUID, Bucket> m_scripts = new Dictionary<UUID, Bucket>();
        private readonly Bucket m_region;
        private readonly object m_lock = new object();
        private long m_lastPrune;

        /// <summary>The buckets are not kept for ever: past this many, the ones that are full again are forgotten (a script that stopped calling costs nothing).</summary>
        private const int PruneAbove = 256;

        public ScriptEnvironmentThrottle(Func<long> nowMilliseconds, int scriptBurst = 10, double scriptPerSecond = 2, int regionBurst = 40, double regionPerSecond = 10)
        {
            m_now = nowMilliseconds;
            m_scriptBurst = scriptBurst;
            m_scriptPerSecond = scriptPerSecond;
            m_regionBurst = regionBurst;
            m_regionPerSecond = regionPerSecond;
            long now = nowMilliseconds();
            m_region = new Bucket { Tokens = regionBurst, Last = now };
            m_lastPrune = now;
        }

        /// <summary>How many scripts have a bucket now (a test reads it to see that full ones are forgotten).</summary>
        public int TrackedScripts { get { lock (m_lock) return m_scripts.Count; } }

        private static void Refill(Bucket bucket, long now, int burst, double perSecond)
        {
            // A clock that goes backwards adds nothing and is not followed back (the time it then goes forward over would count twice).
            long elapsed = Math.Max(0, now - bucket.Last);
            bucket.Last = Math.Max(bucket.Last, now);
            bucket.Tokens = Math.Min(burst, bucket.Tokens + elapsed / 1000.0 * perSecond);
        }

        /// <summary>Takes one call for the script from its bucket and the region's. False (and nothing taken from either) when either is empty.</summary>
        public bool TryAcquire(UUID script)
        {
            lock (m_lock)
            {
                long now = m_now();
                Prune(now);

                if (!m_scripts.TryGetValue(script, out Bucket bucket))
                    m_scripts[script] = bucket = new Bucket { Tokens = m_scriptBurst, Last = now };
                Refill(bucket, now, m_scriptBurst, m_scriptPerSecond);
                Refill(m_region, now, m_regionBurst, m_regionPerSecond);

                if (bucket.Tokens < 1 || m_region.Tokens < 1)
                    return false;
                bucket.Tokens -= 1;
                m_region.Tokens -= 1;
                return true;
            }
        }

        private void Prune(long now)
        {
            if (m_scripts.Count <= PruneAbove || now - m_lastPrune < 1000)
                return;
            m_lastPrune = now;
            foreach (UUID id in m_scripts.Where(p => Math.Min(m_scriptBurst, p.Value.Tokens + Math.Max(0, now - p.Value.Last) / 1000.0 * m_scriptPerSecond) >= m_scriptBurst).Select(p => p.Key).ToList())
                m_scripts.Remove(id);
        }
    }

    /// <summary>
    /// Merges the "tell the agents" of script changes: a scope (the region, or a parcel's id) that changed is told once, at the next call after its interval is up, however many changes there were in
    /// between; the first change after a quiet spell is told at once. Pure of the clock (a parameter) and of what telling means.
    /// </summary>
    public sealed class EnvironmentBroadcastGate
    {
        private readonly Func<long> m_now;
        private readonly int m_interval;
        private readonly HashSet<UUID> m_pending = new HashSet<UUID>();
        private readonly Dictionary<UUID, long> m_last = new Dictionary<UUID, long>();
        private readonly object m_lock = new object();
        private long m_lastPrune;

        /// <summary>A scope that has not been told anything for this long is forgotten (the next change to it is told at once, as the first one was).</summary>
        private const int ForgetAfterMilliseconds = 60_000;

        public EnvironmentBroadcastGate(Func<long> nowMilliseconds, int intervalMilliseconds)
        {
            m_now = nowMilliseconds;
            m_interval = intervalMilliseconds;
            m_lastPrune = nowMilliseconds();
        }

        public int TrackedScopes { get { lock (m_lock) return m_last.Count; } }

        public void Mark(UUID scope)
        {
            lock (m_lock)
                m_pending.Add(scope);
        }

        /// <summary>The scopes that changed and may be told now; each is returned once and starts its interval.</summary>
        public List<UUID> TakeDue()
        {
            lock (m_lock)
            {
                long now = m_now();
                List<UUID> due = new List<UUID>();
                foreach (UUID scope in m_pending)
                {
                    if (!m_last.TryGetValue(scope, out long last) || now - last >= m_interval)
                        due.Add(scope);
                }
                foreach (UUID scope in due)
                {
                    m_pending.Remove(scope);
                    m_last[scope] = now;
                }

                if (now - m_lastPrune >= ForgetAfterMilliseconds)
                {
                    m_lastPrune = now;
                    foreach (UUID scope in m_last.Where(p => now - p.Value >= ForgetAfterMilliseconds && !m_pending.Contains(p.Key)).Select(p => p.Key).ToList())
                        m_last.Remove(scope);
                }
                return due;
            }
        }
    }
}
