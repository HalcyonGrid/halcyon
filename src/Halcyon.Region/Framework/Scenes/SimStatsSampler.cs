// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Diagnostics;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>What <c>llGetSimStats</c> can say, from what the region measures under its metric names (docs/metrics.md); anything not here is not measured and is answered as 0.</summary>
    public struct SimStatsSample
    {
        /// <summary><c>halcyon.region.agents</c> with <c>halcyon.agent.presence</c> <c>root</c>.</summary>
        public int RootAgents;
        /// <summary><c>halcyon.region.agents</c>, <c>child</c>.</summary>
        public int ChildAgents;
        /// <summary><c>halcyon.region.scripts.active</c>.</summary>
        public int ActiveScripts;
        /// <summary><c>halcyon.region.udp.unacked</c>, bytes.</summary>
        public long UnackedBytes;
        /// <summary>The rate of <c>halcyon.region.udp.packets</c>, <c>receive</c>, per second.</summary>
        public double PacketsInPerSecond;
        /// <summary>The rate of <c>halcyon.region.udp.packets</c>, <c>transmit</c>, per second.</summary>
        public double PacketsOutPerSecond;
        /// <summary><c>halcyon.region.frame.duration</c>, milliseconds, smoothed over the last second or so of frames.</summary>
        public double FrameMs;
        /// <summary><c>halcyon.region.frame.phase.duration</c> of the phase <c>other</c> (updates, targets, presences), milliseconds, smoothed the same way.</summary>
        public double OtherMs;
        /// <summary>The rate of <c>halcyon.script.execution.time</c> over the rate of <c>halcyon.region.frames</c>: milliseconds of script time a frame.</summary>
        public double ScriptMsPerFrame;
    }

    /// <summary>
    /// The numbers of <c>llGetSimStats</c> that are rates (handoff brief 123 item B2). The region's metrics are totals since it started (packets, frames, script seconds); a rate needs two readings, and a script may
    /// ask at any moment, so the sampler keeps two: the reading a second or more ago (at least <see cref="WindowMs"/>) and the one before it, and a rate is the change since the older of the two, over the time
    /// between. The first sample after the region starts is the average since it started. A caller's reading costs a few field reads and one short lock, never a database or a scene walk, and takes no
    /// part in the frame loop (rule 14: the sampler reads the fields the metrics already publish).
    /// </summary>
    public sealed class SimStatsSampler
    {
        /// <summary>A rate is taken over at least this long (and at most twice it): a script that asks every frame gets a steady number, not one frame's.</summary>
        public const long WindowMs = 2000;

        private struct Reading
        {
            public long Ms;
            public long PacketsIn;
            public long PacketsOut;
            public long Frames;
            public double ScriptSeconds;
        }

        private readonly RegionMeasurements m_measurements;
        private readonly object m_lock = new object();
        private Func<long> m_clock = () => Stopwatch.GetTimestamp() * 1000L / Stopwatch.Frequency;
        private Reading m_older;
        private Reading m_newer;

        internal SimStatsSampler(RegionMeasurements measurements)
        {
            m_measurements = measurements;
            Rebase();
        }

        // The region's own totals begin at 0 when it starts (the measurements are made with the region), so the first window is "since it started".
        private void Rebase()
        {
            m_older = m_newer = new Reading { Ms = m_clock() };
        }

        /// <summary>A test seam: the clock in milliseconds. Setting it starts the first window again from now, with every total at 0.</summary>
        internal Func<long> Clock
        {
            set { lock (m_lock) { m_clock = value; Rebase(); } }
        }

        /// <summary>Takes a reading and answers it. <paramref name="scriptSeconds"/> is <c>halcyon.script.execution.time</c> of this region (the script engine keeps it).</summary>
        public SimStatsSample Sample(double scriptSeconds)
        {
            lock (m_lock)
            {
                long now = m_clock();
                Reading current = new Reading
                {
                    Ms = now,
                    PacketsIn = m_measurements.PacketsReceived,
                    PacketsOut = m_measurements.PacketsSent,
                    Frames = m_measurements.Frames,
                    ScriptSeconds = scriptSeconds,
                };
                if (now - m_newer.Ms >= WindowMs || now < m_newer.Ms)
                {
                    m_older = m_newer;
                    m_newer = current;
                    if (now < m_older.Ms)
                        m_older = current;   // a clock that went back starts again
                }

                double seconds = (now - m_older.Ms) / 1000.0;
                long frames = current.Frames - m_older.Frames;
                return new SimStatsSample
                {
                    RootAgents = m_measurements.RootAgents,
                    ChildAgents = m_measurements.ChildAgents,
                    ActiveScripts = m_measurements.ActiveScripts,
                    UnackedBytes = Math.Max(0, m_measurements.UnackedBytes),
                    PacketsInPerSecond = seconds > 0 ? Math.Max(0, current.PacketsIn - m_older.PacketsIn) / seconds : 0,
                    PacketsOutPerSecond = seconds > 0 ? Math.Max(0, current.PacketsOut - m_older.PacketsOut) / seconds : 0,
                    FrameMs = m_measurements.FrameMs,
                    OtherMs = m_measurements.OtherMs,
                    ScriptMsPerFrame = frames > 0 ? Math.Max(0, current.ScriptSeconds - m_older.ScriptSeconds) * 1000.0 / frames : 0,
                };
            }
        }
    }
}
