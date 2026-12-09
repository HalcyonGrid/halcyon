// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using Halcyon.Phlox.Types;
using LibreMetaverse;

namespace Halcyon.Scripting
{
    /// <summary>The bounds of <c>llMinEventDelay</c> (handoff brief 105 batch S1-11, SECURITY): what a script may ask is held to 0 to <see cref="MaxSeconds"/>.</summary>
    internal static class MinEventDelay
    {
        /// <summary>The longest floor a script can set: a minute. A script that sets more than it can live with is held to this one, not silenced for ever.</summary>
        public const double MaxSeconds = 60.0;

        /// <summary>A value as a script gives it to the delay it gets: not a number and negative are 0 (no floor), and anything above <see cref="MaxSeconds"/>, infinity included, is the maximum.</summary>
        public static double Clamp(double asked)
        {
            if (double.IsNaN(asked) || asked <= 0.0)
                return 0.0;
            return asked > MaxSeconds ? MaxSeconds : asked;
        }
    }

    /// <summary>
    /// The floor <c>llMinEventDelay</c> sets (handoff brief 105 batch S1-11): for a script that asked for a delay, an event that arrives sooner than the delay after the last event the gate let through is dropped
    /// (the wiki: events are lost, not queued; the scheduler holds the newest <c>game_control</c> state it would lose and delivers it when the delay ends, because that event fires on change only). The lifecycle events <c>state_entry</c>, <c>state_exit</c> and <c>on_rez</c> always pass and do not start the delay, so a script that sets a long floor can still
    /// change state and be rezzed. Only scripts that set a delay have an entry, and setting 0 removes it, so the gate's memory is bounded by the scripts that use it, and it removes work, never adds
    /// any: no delay a script can ask for starves another script or the region. Used on the scheduler's one event thread; the lock is for the thread that sets a delay.
    /// </summary>
    internal sealed class EventDelayGate
    {
        private sealed class Floor
        {
            public long DelayMs;
            public long LastMs;
            public bool Started;
        }

        private readonly object m_lock = new object();
        private readonly Dictionary<UUID, Floor> m_floors = new Dictionary<UUID, Floor>();
        private readonly Func<long> m_nowMs;

        public EventDelayGate(Func<long> nowMs)
        {
            m_nowMs = nowMs;
        }

        public int Count
        {
            get { lock (m_lock) return m_floors.Count; }
        }

        public void Set(UUID script, double seconds)
        {
            double held = MinEventDelay.Clamp(seconds);
            lock (m_lock)
            {
                if (held <= 0.0)
                {
                    m_floors.Remove(script);
                    return;
                }

                if (!m_floors.TryGetValue(script, out Floor floor))
                {
                    floor = new Floor();
                    m_floors[script] = floor;
                }
                floor.DelayMs = (long)Math.Ceiling(held * 1000.0);
            }
        }

        public void Remove(UUID script)
        {
            lock (m_lock)
                m_floors.Remove(script);
        }

        /// <summary>The gate's clock, in milliseconds.</summary>
        public long NowMs()
        {
            return m_nowMs();
        }

        /// <summary>How long until an event of a kind the delay applies to is let through: 0 when the script has no delay, none started, or the delay has passed (the same test as <see cref="Admit"/>, without starting a delay).</summary>
        public long RemainingMs(UUID script)
        {
            lock (m_lock)
            {
                if (!m_floors.TryGetValue(script, out Floor floor) || !floor.Started)
                    return 0;
                long now = m_nowMs();
                if (now < floor.LastMs || now - floor.LastMs >= floor.DelayMs)
                    return 0;
                return floor.DelayMs - (now - floor.LastMs);
            }
        }

        /// <summary>Whether an event of this kind is handled now: false when the script's delay has not passed since the last event handled.</summary>
        public bool Admit(UUID script, SupportedEventList.Events kind)
        {
            lock (m_lock)
            {
                if (!m_floors.TryGetValue(script, out Floor floor))
                    return true;
                if (kind == SupportedEventList.Events.STATE_ENTRY || kind == SupportedEventList.Events.STATE_EXIT || kind == SupportedEventList.Events.ON_REZ)
                    return true;

                long now = m_nowMs();
                // A clock that went back (a counter that wrapped, a clock stepped) starts the delay again: never a long silence because of the clock.
                if (floor.Started && now >= floor.LastMs && now - floor.LastMs < floor.DelayMs)
                    return false;

                floor.Started = true;
                floor.LastMs = now;
                return true;
            }
        }
    }
}
