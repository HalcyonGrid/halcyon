using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// The network between a headless viewer and the regions in the crossing measurements (handoff brief 63a2, docs/crossings.md "Latency"): a one-way delay, with optional jitter,
    /// that the test client applies at its own edges. It is a delay hook, not a proxy: LibreMetaverse 3.3.0 connects to the addresses the regions announce, so a relay would have to
    /// rewrite them in the login response and the event queue, and the regions' HTTP traffic with each other would pass it too. What the hook delays:
    /// <list type="bullet">
    /// <item>what the client sends (an AgentUpdate), by one way: <see cref="UpstreamQueue"/>, in order;</item>
    /// <item>the event queue's messages, by one way before the client acts on them, and the client's answer to <c>CrossedRegion</c> (its <c>CompleteAgentMovement</c> to the new region,
    /// which LibreMetaverse sends from inside the handler) by one more way: the neighbour hears it a one-way delay after the viewer heard of the crossing, as it would;</item>
    /// <item>what the regions send over UDP (terse and full updates): not held back but <b>stamped</b> a one-way delay later (<see cref="Recorder"/>), the time a viewer would have had them;</item>
    /// <item>which region the client sends its AgentUpdates to: the one it was in until the new region's <c>AgentMovementComplete</c> has reached it, as a viewer does (LLAgent::sendMessage).</item>
    /// </list>
    /// What it does not model: the acknowledgements and resends of the UDP circuits, the capability requests (textures, the seed capability), and a delay that differs between the two regions.
    /// </summary>
    internal sealed class CrossingLatency
    {
        public static readonly CrossingLatency None = new CrossingLatency(0, 0);

        private readonly Random m_random = new Random(20261122);
        private readonly object m_lock = new object();

        public CrossingLatency(double oneWayMilliseconds, double jitterMilliseconds)
        {
            OneWayMilliseconds = oneWayMilliseconds;
            JitterMilliseconds = jitterMilliseconds;
        }

        /// <summary>The one-way delay between the viewer and a region, in milliseconds.</summary>
        public double OneWayMilliseconds { get; }

        /// <summary>Each message's delay is the one-way delay plus or minus up to this, uniformly, in milliseconds.</summary>
        public double JitterMilliseconds { get; }

        public bool Active { get { return OneWayMilliseconds > 0 || JitterMilliseconds > 0; } }

        /// <summary>A label for tables: empty for no delay.</summary>
        public string Label
        {
            get
            {
                if (!Active)
                    return "";
                return " @" + OneWayMilliseconds.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + (JitterMilliseconds > 0 ? "+-" + JitterMilliseconds.ToString("0", System.Globalization.CultureInfo.InvariantCulture) : "") + " ms";
            }
        }

        /// <summary>One message's delay, in seconds.</summary>
        public double NextSeconds()
        {
            double ms = OneWayMilliseconds;
            if (JitterMilliseconds > 0)
            {
                lock (m_lock)
                    ms += (m_random.NextDouble() * 2.0 - 1.0) * JitterMilliseconds;
            }
            return Math.Max(0.0, ms) / 1000.0;
        }

        /// <summary>
        /// Runs actions one after another, each no earlier than its delay after it was queued and never before the one queued ahead of it (a circuit does not reorder what the client sends).
        /// With no delay an action runs at once on the calling thread.
        /// </summary>
        public sealed class UpstreamQueue : IDisposable
        {
            private readonly CrossingLatency m_latency;
            private readonly BlockingCollection<(double Due, Action Act)> m_queue = new BlockingCollection<(double, Action)>();
            private readonly Stopwatch m_clock = Stopwatch.StartNew();
            private readonly Thread m_thread;
            private double m_lastDue;

            public UpstreamQueue(CrossingLatency latency)
            {
                m_latency = latency;
                if (!latency.Active)
                    return;

                m_thread = new Thread(Run) { IsBackground = true, Name = "crossing upstream delay" };
                m_thread.Start();
            }

            public void Post(Action action)
            {
                if (m_thread == null)
                {
                    action();
                    return;
                }

                lock (m_queue)
                {
                    double due = Math.Max(m_lastDue, m_clock.Elapsed.TotalSeconds + m_latency.NextSeconds());
                    m_lastDue = due;
                    m_queue.Add((due, action));
                }
            }

            private void Run()
            {
                foreach ((double due, Action act) in m_queue.GetConsumingEnumerable())
                {
                    double wait = due - m_clock.Elapsed.TotalSeconds;
                    if (wait > 0)
                        Thread.Sleep(TimeSpan.FromSeconds(wait));
                    try
                    {
                        act();
                    }
                    catch (Exception)
                    {
                        // A send on a circuit that has closed: the crossing's outcome says what happened.
                    }
                }
            }

            public void Dispose()
            {
                if (m_thread == null)
                    return;
                m_queue.CompleteAdding();
                m_thread.Join(2000);
            }
        }
    }
}
