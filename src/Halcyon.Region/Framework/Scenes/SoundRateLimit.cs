// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Diagnostics;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>What <see cref="SoundRateLimit.TryAcquire(long)"/> decided.</summary>
    public enum SoundRateVerdict
    {
        /// <summary>The sound may be sent.</summary>
        Allowed,

        /// <summary>The object is over its rate: the sound is dropped.</summary>
        Dropped,

        /// <summary>Dropped, and it is the first drop of a spell (the caller says so once, at debug level).</summary>
        DroppedFirstOfSpell,
    }

    /// <summary>
    /// The sound throttle of one object, a linkset (security review of the link sound batch, handoff brief 105): a token bucket that refills at <see cref="SoundsPerSecond"/> and holds
    /// at most <see cref="Burst"/>. Every sound packet an object's prims would send to viewers (a triggered sound, an attached one, a volume change, a collision sound) takes one token; with none
    /// left the sound is dropped, never queued. Second Life's page for <c>llTriggerSound</c> documents the same rule: an object whose average passes 22 sounds a second has its sounds suppressed
    /// until the average falls, and splitting the sounds over links does not help because the limit is the object's, not the link's or the script's. Without it one loop of
    /// <c>llLinkPlaySound</c> sends 60,000 reliable packets to a viewer in a fifth of a second, which is more than the circuit's queue holds: the viewer is disconnected.
    /// <para>
    /// One instance lives in the object's <see cref="SceneObjectGroup"/> (made on the first sound) and goes with it, so there is nothing to clean up. A call takes a short lock and does
    /// arithmetic: no allocation.
    /// </para>
    /// </summary>
    public sealed class SoundRateLimit
    {
        /// <summary>The sustained rate, sounds a second for the object (Second Life's documented 22).</summary>
        public const double SoundsPerSecond = 22.0;

        /// <summary>The most an object may send at once after a quiet spell: a second's worth.</summary>
        public const double Burst = 22.0;

        private readonly object m_lock = new object();
        private double m_tokens = Burst;
        private long m_last;
        private bool m_started;
        private bool m_throttling;

        /// <summary>Takes a token for a sound sent now.</summary>
        public SoundRateVerdict TryAcquire()
        {
            return TryAcquire(Stopwatch.GetTimestamp());
        }

        /// <summary>Takes a token for a sound sent at <paramref name="timestamp"/> (<see cref="Stopwatch.GetTimestamp"/> units; a clock that goes back adds nothing).</summary>
        public SoundRateVerdict TryAcquire(long timestamp)
        {
            lock (m_lock)
            {
                if (!m_started)
                {
                    m_started = true;
                    m_last = timestamp;
                }

                long elapsed = timestamp - m_last;
                if (elapsed > 0)
                {
                    m_tokens = Math.Min(Burst, m_tokens + elapsed * SoundsPerSecond / Stopwatch.Frequency);
                    m_last = timestamp;
                }

                if (m_throttling && m_tokens >= Burst)
                    m_throttling = false;   // the object went quiet long enough to be full again: a new flood is a new spell

                if (m_tokens >= 1.0)
                {
                    m_tokens -= 1.0;
                    return SoundRateVerdict.Allowed;
                }

                if (m_throttling)
                    return SoundRateVerdict.Dropped;

                m_throttling = true;
                return SoundRateVerdict.DroppedFirstOfSpell;
            }
        }
    }
}
