using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using LibreMetaverse;
using LibreMetaverse.Packets;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// The base of the four crossing fixtures: the world, the headless viewer's recording, the scenarios, the analysis, the guard and the table. Each derived fixture (<see cref="CrossingSmoothnessOnFootTests"/>,
    /// <see cref="CrossingSmoothnessFlightTests"/>, <see cref="CrossingSmoothnessSlowVehicleTests"/>, <see cref="CrossingSmoothnessFastVehicleTests"/>) starts its own pair of regions, so the viewer runner can put them in different shards
    /// to keep the whole viewer run near the time of its slowest ordinary shard (the one fixture of ten tests took 19 minutes). Each fixture writes its own table to <c>artifacts/crossing/&lt;time&gt;/&lt;fixture&gt;/</c>.
    ///
    /// How smooth a crossing is, with numbers, and a guard that fails when it gets worse (docs/crossings.md). Two regions next to each other are started from the seed world's archives (the same two as
    /// <see cref="CrossingBridgeTests"/>, in a world of their own) with script crossings allowed, and a headless viewer crosses the border in each scenario, east and then west, ten times each (<c>HALCYON_CROSSING_REPETITIONS</c> changes
    /// the count): walking, running, flying, flying with the viewer's speed boost, jumping into the border, and sitting on a scripted vehicle that holds 5, 10, 20 and 40 m/s, once straight and once at an angle.
    ///
    /// What is recorded is what the viewer is told: every update of its avatar (and of the vehicle it sits on) with the time it arrived on the viewer's clock and the region that sent it. <see cref="CrossingAnalysis"/> computes from them the largest
    /// position pop, the vertical dip, the speed across the border, the time from the border to the first update of the new region, the longest silence, out-of-order and repeated updates, and the outcome. The regions' own timing of each phase of the
    /// crossing (the debug lines <c>[CROSSING]</c>, which carry the agent's id only) is read from their logs and put in the same table. The table, the raw series and a CSV are written to <c>artifacts/crossing/&lt;time&gt;/</c> and to the test output.
    ///
    /// <para>Every crossing is the first of a session of its own (a new account logged in on the side it starts from): LibreMetaverse 3.3.0 does not always send the new region its CompleteAgentMovement after the second or third crossing of one session,
    /// which is the harness's client and not what is under test (see <see cref="CrossingBridgeTests"/>).</para>
    ///
    /// <para>The guards are <see cref="Guard"/>: thresholds with a margin over the measured baseline, for the scenarios that are clean today. A scenario that is not clean is an <c>[Explicit]</c> characterisation test that prints its numbers and asserts only that it ran.</para>
    /// </summary>
    [Category("CrossingMeasurement")]
    public abstract partial class CrossingMeasurement
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        private const double Border = 256.0;

        /// <summary>The thresholds of the guard, from the baseline measured on the seed world; see docs/crossings.md "The guard" for the runs, their loads and the margin.</summary>
        internal static class Guard
        {
            // THE BASELINE (corrected in 63a2). Two runs of the whole fixture on 2026-11-22 (4 crossings each way per scenario), started with /proc/loadavg 2.11 and 2.19 and no other viewer test running on the machine; a run of 10 each way started at load 22 (another worktree's tests were running) is a spread witness and is inside every limit.
            // Each limit is 1.5 times the largest value any baseline crossing of that scenario had, plus a floor (pop 0.3 m, speed change 0.3 m/s, first update 0.1 s, gap 0.3 s; the dip limit is the 0.35 m of CrossingBridgeTests).
            // A pop is measured on the viewer's arrival clock, so it carries the harness's own scheduling noise (60 ms at 30 m/s is 1.8 m): that is why the flying limits are wide. Those limits come from the 63a runs, in which a flier going west went at 30.7 m/s (a bug, fixed in 63a2) and so had larger pops;
            // they were not tightened when the speed came back to 15.36 m/s in both directions. Speed change for running and jumping was not guarded in 63a (the run state was lost at the border: 7.68 to 3.84 m/s) and is, since the fix, at the floor of 0.3 m/s over a baseline of 0.00.
            // The walk, run and jump cruise ranges are the gait of the whole slider range (walk 1.22 to 1.85 m/s, run and jump 2.44 to 3.69; they were 3.84 and 7.68 ), the avatar of a test wearing whatever shape the viewer sent; the viewer run has to re-baseline them.
            // The gap is guarded for the vehicles only: a walker or a flier gets no updates while it moves steadily, a vehicle one a second. The cruise speed (walk 3.84, run and jump 7.68, fly and boosted fly 15.36 m/s) is a range of about +-5 per cent either side.

            /// <summary>The limits of one scenario: the largest pop (m), the largest dip (m), the largest change of speed across the border (m/s, either way), the longest from the border to the first update of the new region (s) and, for a vehicle (whose updates keep coming), the longest gap between updates in the window (s), and the speed the body is going at 0.5 s before the border (m/s, a range: it catches a body that goes at twice its speed in one direction), and the largest burst of speed in the second after the border (m/s over the speed before it; guarded on foot, where the recorded crossings have none). NaN is not guarded.</summary>
            public sealed record Limits(double Pop, double Dip, double SpeedChange, double FirstUpdate, double Gap, double CruiseMin = double.NaN, double CruiseMax = double.NaN, double Burst = double.NaN);

            // fly: 16 crossings; largest pop 1.85 m, dip 0.00 m, speed change 1.54 m/s, border to first update 0.061 s, gap 3.568 s
            public static readonly Limits Fly = new Limits(3.10, 0.35, 2.65, 0.20, double.NaN, 14.4, 16.4);
            // fly boosted: 16 crossings; largest pop 1.31 m, dip 0.00 m, speed change 1.08 m/s, border to first update 0.057 s, gap 5.274 s
            public static readonly Limits FlyBoosted = new Limits(2.30, 0.35, 1.95, 0.19, double.NaN, 14.4, 16.4);
            // jump: 16 crossings of the baseline; largest pop 0.80 m, dip 0.00 m, speed change 0.00 m/s (8 crossings; 3.84 m/s when the run state is lost at the border), border to first update 0.065 s, gap 1.583 s
            public static readonly Limits Jump = new Limits(1.50, 0.35, 0.30, 0.20, double.NaN, 2.3, 3.9, Burst: 0.30);
            // run: 16 crossings of the baseline; largest pop 0.43 m, dip 0.00 m, speed change 0.00 m/s (8 crossings; 3.84 m/s when the run state is lost at the border), border to first update 0.084 s, gap 3.636 s
            public static readonly Limits Run = new Limits(0.95, 0.35, 0.30, 0.23, double.NaN, 2.3, 3.9, Burst: 0.30);
            // vehicle 10 m/s: 16 crossings; largest pop 0.28 m, dip 0.00 m, speed change 0.18 m/s, border to first update 0.120 s, gap 0.997 s
            public static readonly Limits Vehicle10 = new Limits(0.75, 0.35, 0.60, 0.29, 1.80);
            // vehicle 20 m/s: 16 crossings; largest pop 0.52 m, dip 0.00 m, speed change 0.70 m/s, border to first update 0.039 s, gap 0.994 s
            public static readonly Limits Vehicle20 = new Limits(1.10, 0.35, 1.35, 0.16, 1.80);
            // vehicle 40 m/s: 16 crossings; largest pop 0.97 m, dip 0.00 m, speed change 1.45 m/s, border to first update 0.052 s, gap 0.994 s
            public static readonly Limits Vehicle40 = new Limits(1.80, 0.35, 2.50, 0.18, 1.80);
            // vehicle 5 m/s: 16 crossings; largest pop 0.10 m, dip 0.00 m, speed change 0.01 m/s, border to first update 0.039 s, gap 0.996 s
            public static readonly Limits Vehicle5 = new Limits(0.45, 0.35, 0.35, 0.16, 1.80);
            // vehicle 20 m/s at 30 degrees: 16 crossings; largest pop 0.42 m, dip 0.00 m, speed change 0.35 m/s, border to first update 0.051 s, gap 0.999 s
            public static readonly Limits VehicleAngled = new Limits(0.95, 0.35, 0.85, 0.18, 1.80);
            // walk: 16 crossings; largest pop 0.23 m, dip 0.00 m, speed change 0.00 m/s, border to first update 0.077 s, gap 4.923 s
            public static readonly Limits Walk = new Limits(0.65, 0.35, 0.30, 0.22, double.NaN, 1.1, 1.95, Burst: 0.30);

            /// <summary>
            /// A standing rider on the ride platform (ADR 0050). Two kinds of number: the acceptance of the stage, which is not a baseline's: the rider is on the deck within <see cref="StandingPlaceMetres"/> of where it stood
            /// 2 s after the border, its own dip is at most <see cref="StandingDip"/> (the 0.35 m of every guard here), none of its updates arrives out of order, and it is never left behind (the crossing's outcome is "clean": within 2.5 m of the deck at the end, not fallen,
            /// not stopped at the line); and the limits of the rider's own updates (pop, mean speed change, border to first update, longest gap), which are the rule above applied to the 16-crossing east baseline of the rider (<c>StandingOnThePlatform</c> with
            /// <c>HALCYON_CROSSING_LATENCY_REPETITIONS=16</c>, 2026-12-09; the load of each run is in docs/crossings.md "A standing rider crosses with its ride"). The limits are those of the rider, the dip also that of the platform. NaN is not guarded.
            /// The rider's speed is guarded by <see cref="CrossingAnalysis.MeanSpeedChange"/>, the mean of a second against the mean of the second before: a standing rider's speed swings about the deck's (1.6 to 2.5 m/s on a deck at 2 m/s), and two moments of it differ by up to 0.8 m/s with no border near.
            /// </summary>
            public const double StandingPlaceMetres = 0.5, StandingDip = 0.35;

            // standing rider, platform 2 m/s: 16 clean east crossings of 16 (2026-12-10, after the displacement carry; 16 clean of 16 on 2026-12-09 less the analysis's artefact); the rider's largest pop 0.11 m, dip 0.00 m, speed change 0.32 m/s, border to first update 0.069 s, longest gap 0.069 s; its place error at most 0.06 m. The limits are those of the baseline of 2026-12-09 (largest pop 0.12 m, speed change 0.21 m/s, first update 0.010 s, gap 0.224 s), this baseline is inside them; the speed's is the rule applied to the largest mean speed change of 41 east crossings, 0.30 m/s
            public static readonly Limits Standing2 = new Limits(0.50, StandingDip, 0.75, 0.12, 0.65);
            // standing rider, platform 10 m/s: 16 clean east crossings of 16 (2026-12-10, with the displacement carry, 1-minute load 0.22 to 2.95); the rider's largest pop 0.46 m, dip 0.00 m, speed change 2.99 m/s, border to first update 0.062 s, longest gap 0.062 s; its place error 0.01 to 0.44 m (the acceptance's 0.5 m is met). The speed's limit is the rule applied to the largest mean speed change of 20 east crossings, 1.06 m/s
            public static readonly Limits Standing10 = new Limits(0.99, StandingDip, 1.89, 0.19, 0.40);
            // standing rider, platform 20 m/s: 16 clean east crossings of 16 (2026-12-11, 1-minute load 2.82 to 3.96 at the crossings, up to 13 in the run from other builds); the rider's largest pop 1.02 m, dip 0.00 m, speed change 4.61 m/s (either way), border to first update 0.077 s, longest gap 0.077 s; its place error 0.00 / 0.21 / 0.52 m (one crossing over the 0.5 m of the acceptance, which is not relaxed), nothing out of order. The speed's limit is from the change between two moments, which is wider than the mean's
            public static readonly Limits Standing20 = new Limits(1.83, StandingDip, 7.22, 0.22, 0.42);
        }

        /// <summary>Every crossing of the scenario came out clean and within the limits.</summary>
        internal static void AssertWithin(IReadOnlyList<CrossingRun> runs, Guard.Limits limits)
        {
            List<string> broken = new List<string>();
            foreach (CrossingRun r in runs)
            {
                string who = r.Scenario + " " + r.Direction + " #" + r.Repetition;
                if (!r.Clean)
                {
                    broken.Add(who + ": " + r.Outcome + " " + r.Notes);
                    continue;
                }
                CrossingAnalysis a = r.Avatar;
                if (a.MaxPop > limits.Pop) broken.Add(who + ": pop " + F(a.MaxPop) + " m is over " + F(limits.Pop));
                if (a.Dip > limits.Dip) broken.Add(who + ": dip " + F(a.Dip) + " m is over " + F(limits.Dip));
                if (Math.Abs(a.SpeedChange) > limits.SpeedChange) broken.Add(who + ": the speed changed by " + F(a.SpeedChange) + " m/s, limit " + F(limits.SpeedChange));
                if (a.SpeedBurst > limits.Burst) broken.Add(who + ": a burst of " + F(a.SpeedBurst) + " m/s over the speed before the border, limit " + F(limits.Burst));
                if (a.BorderToFirstUpdate > limits.FirstUpdate) broken.Add(who + ": " + F(a.BorderToFirstUpdate, "0.000") + " s from the border to the first update of the new region is over " + F(limits.FirstUpdate, "0.000"));
                if (a.LongestGapInWindow > limits.Gap) broken.Add(who + ": a gap of " + F(a.LongestGapInWindow, "0.000") + " s is over " + F(limits.Gap, "0.000"));
                if (a.OutOfOrder > 0) broken.Add(who + ": " + a.OutOfOrder + " updates out of order");
                if (!double.IsNaN(limits.CruiseMin) && (a.SpeedBefore < limits.CruiseMin || a.SpeedBefore > limits.CruiseMax)) broken.Add(who + ": the speed at the border was " + F(a.SpeedBefore) + " m/s, expected " + F(limits.CruiseMin) + " to " + F(limits.CruiseMax));
            }
            Assert.That(broken, Is.Empty, string.Join("\n", broken));
        }

        /// <summary>
        /// Every east crossing of a standing rider on the platform came out clean, and the rider is within <see cref="Guard.StandingPlaceMetres"/> of its place on the deck 2 s after the border, has no dip over <see cref="Guard.StandingDip"/>
        /// and no update out of order (its own or the platform's), and its own pop, speed change, first update and longest gap are within <paramref name="limits"/>. The west crossing is reported and not asserted while the harness's known limit on a second crossing of a session stands (see <see cref="Recorder"/>).
        /// </summary>
        internal void AssertStandingRidersRode(IReadOnlyList<CrossingRun> runs, Guard.Limits limits)
        {
            List<string> broken = new List<string>();
            CrossingRun[] east = runs.Where(r => r.East).ToArray();
            if (east.Length == 0)
                broken.Add("no east crossing was made");
            foreach (CrossingRun r in east)
            {
                string who = r.Scenario + " #" + r.Repetition;
                if (!r.Clean)
                {
                    broken.Add(who + ": " + r.Outcome + " " + r.Notes);
                    continue;
                }
                if (!m_standing.TryGetValue(r, out StandingStats s))
                {
                    broken.Add(who + ": the rider's track was not analysed");
                    continue;
                }
                if (!s.OnTheDeck.OnTheDeck(Guard.StandingPlaceMetres)) broken.Add(who + ": the rider was " + F(s.OnTheDeck.PlaceError) + " m from its place on the deck 2 s after the border (limit " + F(Guard.StandingPlaceMetres) + ")");
                if (s.Rider == null) broken.Add(who + ": the rider was told nothing");
                else
                {
                    if (s.Rider.Dip > Guard.StandingDip) broken.Add(who + ": the rider's dip " + F(s.Rider.Dip) + " m is over " + F(Guard.StandingDip));
                    if (s.Rider.OutOfOrder > 0) broken.Add(who + ": " + s.Rider.OutOfOrder + " of the rider's updates out of order");
                    if (s.Rider.MaxPop > limits.Pop) broken.Add(who + ": the rider's pop " + F(s.Rider.MaxPop) + " m is over " + F(limits.Pop));
                    if (Math.Abs(s.Rider.MeanSpeedChange) > limits.SpeedChange) broken.Add(who + ": the rider's mean speed changed by " + F(s.Rider.MeanSpeedChange) + " m/s, limit " + F(limits.SpeedChange));
                    if (s.Rider.BorderToFirstUpdate > limits.FirstUpdate) broken.Add(who + ": " + F(s.Rider.BorderToFirstUpdate, "0.000") + " s from the border to the rider's first update of the new region is over " + F(limits.FirstUpdate, "0.000"));
                    if (s.Rider.LongestGapInWindow > limits.Gap) broken.Add(who + ": a gap of " + F(s.Rider.LongestGapInWindow, "0.000") + " s between the rider's updates is over " + F(limits.Gap, "0.000"));
                }
                if (r.Avatar.OutOfOrder > 0) broken.Add(who + ": " + r.Avatar.OutOfOrder + " of the platform's updates out of order");
                if (r.Avatar.Dip > limits.Dip) broken.Add(who + ": the platform's dip " + F(r.Avatar.Dip) + " m is over " + F(limits.Dip));
            }
            Assert.That(broken, Is.Empty, string.Join("\n", broken));
        }

        private ChildProcess m_regionA, m_regionB;
        protected string m_nameA, m_nameB, m_seedDirectory;
        protected int m_blockX;
        private static readonly string s_stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        private readonly List<CrossingRun> m_runs = new List<CrossingRun>();

        /// <summary>The network between the viewer and the regions in this measurement (none unless a latency characterisation sets it).</summary>
        internal CrossingLatency m_latency = CrossingLatency.None;

        /// <summary>
        /// Crossings per scenario and direction. The default (3) keeps the fixture to a few minutes in the whole viewer run: at 10 it took over an hour, because every crossing is a real walk,
        /// flight or drive over the border. A baseline measurement (and any new threshold) uses <c>HALCYON_CROSSING_REPETITIONS=10</c> (docs/crossings.md).
        /// </summary>
        protected static int Repetitions
        {
            get
            {
                string text = Environment.GetEnvironmentVariable("HALCYON_CROSSING_REPETITIONS");
                return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n > 0 ? n : 3;
            }
        }

        /// <summary>
        /// The frame the measurements are in: the side of region A the neighbour (the second region of the pair) is on. Region B of this build is to the east; an earlier release's region stands on an open side (<see cref="CrossingPreviousNeighbourTests"/>).
        /// </summary>
        protected virtual CrossingFrame Frame { get { return CrossingFrame.East; } }

        /// <summary>What the neighbour is called in a table: "B", or the release and the side of an earlier neighbour.</summary>
        protected virtual string PairLabel { get { return "B"; } }

        /// <summary>The folder of <c>artifacts/crossing/&lt;time&gt;/</c> this fixture writes to.</summary>
        protected virtual string ArtifactName { get { return GetType().Name; } }

        /// <summary>Extra arguments of the seed builder (the earlier neighbours' fixtures ask for the ground beside region A).</summary>
        protected virtual string[] SeedBuilderArguments { get { return Array.Empty<string>(); } }

        /// <summary>Called first of the set-up, before anything is started: a fixture that cannot run says so here (<c>Assert.Ignore</c>) and one that needs something fetched fetches it.</summary>
        protected virtual void BeforeTheRegionsStart() { }

        /// <summary>Called last of the set-up, with both regions up: a fixture that wants the processes warm before it measures says so here.</summary>
        internal virtual Task AfterTheRegionsStart() { return Task.CompletedTask; }

        /// <summary>The name of the neighbour region (the second of the pair) and the region it is started as, with the archive and settings of the harness: this build's region B to the east by default.</summary>
        protected virtual string NeighbourName { get { return "Measure B " + (m_blockX + 1); } }

        protected virtual Task<ChildProcess> StartNeighbour(Action<Halcyon.Configuration.ConfigSource> configure)
        {
            return World.StartRegion(m_nameB, m_blockX + 1, config =>
            {
                config.Configs["Startup"].Set("seed_oar", Path.Combine(m_seedDirectory, "region-b.oar"));
                configure(config);
            });
        }

        [OneTimeSetUp]
        public async Task StartTheSeedWorldInTwoRegions()
        {
            BeforeTheRegionsStart();

            m_seedDirectory = Path.Combine(Path.GetTempPath(), "halcyon-crossing-measure-" + Guid.NewGuid().ToString("N"));
            using (ChildProcess builder = new ChildProcess("Halcyon.SeedBuilder", HalcyonDatabase.RepositoryRoot, new[] { "--content", Path.Combine("deploy", "compose", "seed"), "--output", m_seedDirectory }.Concat(SeedBuilderArguments).ToArray()))
            {
                Assert.That(builder.WaitForExit(TimeSpan.FromMinutes(2)), Is.True, "the seed builder did not finish\n" + builder.OutputTail());
                Assert.That(builder.ExitCode, Is.EqualTo(0), builder.OutputTail());
            }

            m_blockX = TestGrid.UniqueRegionXBlock(6) + 2;   // two unused locations on each side
            m_nameA = "Measure A " + m_blockX;
            m_nameB = NeighbourName;
            m_regionB = await StartNeighbour(config => { });
            m_regionA = await World.StartRegion(m_nameA, m_blockX, config =>
            {
                config.Configs["Startup"].Set("seed_oar", Path.Combine(m_seedDirectory, "region-a.oar"));
            });
            await AfterTheRegionsStart();
        }

        [OneTimeTearDown]
        public void RemoveTheArchivesAndWriteTheTable()
        {
            WriteArtifacts();
            if (m_seedDirectory != null && Directory.Exists(m_seedDirectory))
                Directory.Delete(m_seedDirectory, true);
        }

        // ---------------------------------------------------------------------------------------------------------------------------------------------------------------
        // What a viewer is told
        // ---------------------------------------------------------------------------------------------------------------------------------------------------------------

        /// <summary>Records every update of the avatar, and of one object (the vehicle), with the arrival time and the sending region.</summary>
        internal sealed class Recorder : IDisposable
        {
            private readonly GridClient m_client;
            private readonly Stopwatch m_clock = Stopwatch.StartNew();
            private readonly long m_unixMillisecondsAtStart = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            private readonly double m_originX, m_originY;
            private readonly CrossingFrame m_frame;
            private readonly List<CrossingSample> m_avatar = new List<CrossingSample>();
            private readonly List<(double T, string Region)> m_avatarTimes = new List<(double, string)>();
            private readonly List<CrossingSample> m_vehicle = new List<CrossingSample>();
            private readonly HashSet<(ulong, uint)> m_vehicleIds = new HashSet<(ulong, uint)>();
            private UUID m_vehicle_id = UUID.Zero;
            private string m_disconnected;
            private readonly object m_lock = new object();
            private readonly CrossingLatency m_latency;
            private readonly CrossingLatency.UpstreamQueue m_upstream;
            private double m_lastStamp;
            private Simulator m_controlSim;

            /// <param name="originX">The global x of region A's south-west corner, in metres, and <paramref name="originY"/> its y.</param>
            /// <param name="frame">What every position, velocity and yaw is in: the frame of the side the neighbour is on (<see cref="CrossingFrame"/>); the east frame is global metres from region A's corner.</param>
            public Recorder(GridClient client, double originX, double originY, CrossingFrame frame, CrossingLatency latency)
            {
                m_client = client;
                m_originX = originX;
                m_originY = originY;
                m_frame = frame;
                m_latency = latency;
                m_upstream = new CrossingLatency.UpstreamQueue(latency);
                if (latency.Active)
                {
                    // A viewer sends its AgentUpdates to the region it is in until the new region's AgentMovementComplete has reached it (LLAgent::sendMessage); LibreMetaverse switches when it connects.
                    m_controlSim = client.Network.CurrentSim;
                    client.Network.RegisterCallback(PacketType.AgentMovementComplete, MovementComplete);
                }
                client.Objects.TerseObjectUpdate += Terse;
                client.Objects.ObjectUpdate += Full;
                client.Objects.AvatarUpdate += FullAvatar;
                client.Network.Disconnected += Disconnected;
                client.Self.Movement.UpdateInterval = 0;   // this session sends its own updates, when it says
            }

            public double Now { get { return m_clock.Elapsed.TotalSeconds; } }

            /// <summary>The avatar's own updates are kept as samples although a body (the platform) is tracked too (a rider standing on it); a seated rider's are positions relative to the seat, which are never kept.</summary>
            public bool KeepAvatarSamples;

            /// <summary>The time a viewer would have a message that has just arrived (now plus the one-way delay, never before the one stamped ahead of it): for the wire log of <see cref="CrossingWire"/>, which stamps as the samples are.</summary>
            public double Arrival()
            {
                lock (m_lock)
                    return Stamp();
            }

            /// <summary>The Unix time in milliseconds of a moment on this recorder's clock: the regions' control lines carry the machine's clock, which is the same one.</summary>
            public double UnixMillisecondsAt(double t) { return m_unixMillisecondsAtStart + t * 1000.0; }

            /// <summary>Set by <see cref="MoveOnFoot"/> when it lets go of the forward key: when (this clock) and where (the viewer's own extrapolation, global x) it decided to.</summary>
            public double ReleaseT = double.NaN, ReleaseX = double.NaN;

            /// <summary>The time a viewer would have an update that has just arrived: now plus the one-way delay, never before the one stamped ahead of it (called with the lock held).</summary>
            private double Stamp()
            {
                m_lastStamp = Math.Max(m_lastStamp, Now + m_latency.NextSeconds());
                return m_lastStamp;
            }

            private void MovementComplete(object sender, PacketReceivedEventArgs e)
            {
                Simulator sim = e.Simulator;
                System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(m_latency.NextSeconds())).ContinueWith(_ => { m_controlSim = sim; });
            }

            public UUID SelfId { get { return m_client.Self.AgentID; } }

            public double ClientZ { get { return m_client.Self.SimPosition.Z; } }

            public void TrackVehicle(UUID id, ulong handle, uint localId)
            {
                lock (m_lock)
                {
                    m_vehicle_id = id;
                    m_vehicleIds.Add((handle, localId));
                }
            }

            private CrossingSample Make(Simulator sim, bool full, Vector3 position, Vector3 velocity)
            {
                Utils.LongToUInts(sim.Handle, out uint west, out uint south);
                (double x, double y) = m_frame.ToFrame(west - m_originX + position.X, south - m_originY + position.Y);
                (double vx, double vy) = m_frame.VelocityToFrame(velocity.X, velocity.Y);
                return new CrossingSample(Stamp(), sim.Name, full, x, y, position.Z, vx, vy, velocity.Z);
            }

            private void Terse(object sender, TerseObjectUpdateEventArgs e)
            {
                lock (m_lock)
                {
                    if (e.Update.Avatar)
                    {
                        if (m_vehicle_id != UUID.Zero && !KeepAvatarSamples)
                            m_avatarTimes.Add((Stamp(), e.Simulator.Name));
                        else
                            m_avatar.Add(Make(e.Simulator, false, e.Update.Position, e.Update.Velocity));
                    }
                    else if (m_vehicleIds.Contains((e.Simulator.Handle, e.Update.LocalID)))
                    {
                        m_vehicle.Add(Make(e.Simulator, false, e.Update.Position, e.Update.Velocity));
                    }
                }
            }

            private void Full(object sender, PrimEventArgs e)
            {
                lock (m_lock)
                {
                    if (m_vehicle_id != UUID.Zero && e.Prim.ID == m_vehicle_id)
                    {
                        m_vehicleIds.Add((e.Simulator.Handle, e.Prim.LocalID));
                        m_vehicle.Add(Make(e.Simulator, true, e.Prim.Position, e.Prim.Velocity));
                    }
                }
            }

            private void FullAvatar(object sender, AvatarUpdateEventArgs e)
            {
                if (e.Avatar.ID != m_client.Self.AgentID)
                    return;

                lock (m_lock)
                {
                    if ((m_vehicle_id != UUID.Zero && !KeepAvatarSamples) || e.Avatar.ParentID != 0)
                        m_avatarTimes.Add((Stamp(), e.Simulator.Name));
                    else
                        m_avatar.Add(Make(e.Simulator, true, e.Avatar.Position, e.Avatar.Velocity));
                }
            }

            private void Disconnected(object sender, DisconnectedEventArgs e)
            {
                lock (m_lock)
                    m_disconnected = e.Reason + " " + e.Message;
            }

            public CrossingSample[] Avatar { get { lock (m_lock) return m_avatar.ToArray(); } }
            public CrossingSample[] Vehicle { get { lock (m_lock) return m_vehicle.ToArray(); } }
            public (double T, string Region)[] AvatarTimes { get { lock (m_lock) return m_avatarTimes.ToArray(); } }
            public string DisconnectedBecause { get { lock (m_lock) return m_disconnected; } }
            public CrossingSample LastAvatar { get { lock (m_lock) return m_avatar.Count == 0 ? default : m_avatar[^1]; } }
            public CrossingSample LastVehicle { get { lock (m_lock) return m_vehicle.Count == 0 ? default : m_vehicle[^1]; } }

            /// <summary>
            /// Sends one AgentUpdate with these controls, the body facing <paramref name="yaw"/> radians (0 is east), as the viewer does for a held key: <b>every forward key sets AGENT_CONTROL_FAST_AT with AT_POS</b> and every
            /// up key FAST_UP with UP_POS (LLAgent::moveAt, ::moveUp), and what the viewer calls running or boosting is not a control flag but the SetAlwaysRun message, which is sent when it changes
            /// (always run, or the Shift key or a double tap as a temporary run). <paramref name="alwaysRun"/> is that state. <paramref name="yaw"/> is a heading of the recorder's frame (0 towards the neighbour on a crossing out). With a latency the update leaves after the one-way delay, with the controls as they were when it was called.
            /// </summary>
            public void Send(bool forward, bool fly, bool up, double yaw, bool alwaysRun, bool turnLeft = false)
            {
                Vector3 camera = m_client.Self.SimPosition + new Vector3(0, 0, 1);
                float worldYaw = (float)m_frame.GlobalYaw(yaw);
                m_upstream.Post(() =>
                {
                    AgentManager.AgentMovement movement = m_client.Self.Movement;
                    movement.BodyRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, worldYaw);
                    movement.HeadRotation = movement.BodyRotation;
                    movement.Camera.SetPositionOrientation(camera, 0f, 0f, worldYaw);
                    if (movement.AlwaysRun != alwaysRun)
                        movement.AlwaysRun = alwaysRun;
                    movement.ResetControlFlags();
                    movement.AtPos = forward;
                    movement.FastAt = forward;
                    movement.Fly = fly;
                    movement.UpPos = up;
                    movement.FastUp = up;
                    movement.YawPos = turnLeft;
                    Simulator target = m_latency.Active ? m_controlSim : null;
                    if (target != null)
                        movement.SendUpdate(false, target);
                    else
                        movement.SendUpdate(false);
                });
            }

            public void Dispose()
            {
                m_upstream.Dispose();
                if (m_latency.Active)
                    m_client.Network.UnregisterCallback(PacketType.AgentMovementComplete, MovementComplete);
                m_client.Objects.TerseObjectUpdate -= Terse;
                m_client.Objects.ObjectUpdate -= Full;
                m_client.Objects.AvatarUpdate -= FullAvatar;
                m_client.Network.Disconnected -= Disconnected;
            }
        }

        // ---------------------------------------------------------------------------------------------------------------------------------------------------------------
        // Scenarios
        // ---------------------------------------------------------------------------------------------------------------------------------------------------------------

        /// <summary>One thing to cross with. A scenario on foot is a way of moving; a vehicle one is a speed and a heading.</summary>
        internal sealed class Scenario
        {
            public string Name;
            public bool Vehicle;
            // on foot: Run is Always Run (the SetAlwaysRun message), Fast is the boost in flight (the same message, sent while flying: the viewer has no other boost), Jump presses the jump key
            public bool Run, Fly, Fast, Jump;
            // the vehicle's speed (m/s) and heading in degrees from the direction of travel (0 is straight at the border)
            public double Speed, Angle;
            /// <summary>Metres before the border the body starts from, the lane (y), and the height it starts at.</summary>
            public double Approach, Lane = 122, Height = 27;
            /// <summary>Metres past the border the body is taken to before it is released.</summary>
            public double Beyond = 22;
            /// <summary>The lowest height, in metres, below which it has fallen through the world.</summary>
            public double Floor = 23.0;
            /// <summary>Milliseconds between the harness's updates while it moves, and after it lets go (a viewer sends at most every 8 ms and the default 100 ms keeps a run light; the stop at the border uses 25 and 50 to place the release and the first update after it).</summary>
            public int MoveCadence = 100, ReleaseCadence = 100;
            /// <summary>A vehicle whose script takes the driver's turn key (the <c>STEERABLE</c> variant of crossing-vehicle.lsl).</summary>
            public bool Steerable;
            /// <summary>The forward key is let go at <see cref="Beyond"/> (negative: that many metres before the border): the body is meant to stop, and may or may not have crossed. See <c>CrossingMeasurement.Targets.cs</c>.</summary>
            public bool Stop;
            /// <summary>The avatar wears scripted attachments (an account made by <c>AccountWithAttachments</c>): the run reads when its scripts started in the region entered.</summary>
            public bool Attachments;
            /// <summary>An avatar's own velocity (<c>CrossingMeasurement.Velocity.cs</c>): the speed, in m/s along the direction of travel, of a push a scripted object gives the standing avatar (<c>crossing-pusher.lsl</c>) before the border; 0 is none.</summary>
            public double Push;
            /// <summary>With <see cref="Push"/>: the avatar flies up first and the push is given in the air, with the flight turned off, so that it crosses the border falling.</summary>
            public bool Fall;
        }

        internal static readonly Scenario Walk = new Scenario { Name = "walk", Approach = 20, Height = 27, Beyond = 14 };
        internal static readonly Scenario Run = new Scenario { Name = "run", Run = true, Approach = 30, Height = 27, Beyond = 16 };
        internal static readonly Scenario Fly = new Scenario { Name = "fly", Fly = true, Approach = 60, Lane = 122, Height = 27, Beyond = 25, Floor = 24.0 };
        internal static readonly Scenario FlyFast = new Scenario { Name = "fly boosted", Fly = true, Fast = true, Approach = 90, Lane = 122, Height = 27, Beyond = 30, Floor = 24.0 };
        internal static readonly Scenario Jump = new Scenario { Name = "jump", Run = true, Jump = true, Approach = 14, Height = 27, Beyond = 14 };

        internal static Scenario VehicleAt(double speed, double angle = 0)
        {
            double approach = Math.Max(25, speed * 3.5 + 10);
            return new Scenario
            {
                Name = "vehicle " + speed.ToString("0", CultureInfo.InvariantCulture) + " m/s" + (angle != 0 ? " at " + angle.ToString("0", CultureInfo.InvariantCulture) + " degrees" : ""),
                Vehicle = true, Speed = speed, Angle = angle, Approach = approach, Lane = 112, Height = 27, Beyond = angle != 0 ? 14 : Math.Max(12, speed * 1.2), Floor = 24.0,
            };
        }

        // ---------------------------------------------------------------------------------------------------------------------------------------------------------------
        // One crossing
        // ---------------------------------------------------------------------------------------------------------------------------------------------------------------

        /// <summary>What one crossing came to: the analysis of the viewer's track, the outcome in a word, and what the regions logged of their own time.</summary>
        internal sealed class CrossingRun
        {
            public string Scenario;
            public bool East;
            /// <summary>What region A's neighbour is called in a table: "B" for this build's region B (the east crossing is "A to B"), the release and side of an earlier neighbour ("10.0.2 west").</summary>
            public string Pair = "B";
            public int Repetition;
            public string Outcome;
            public string Notes = "";
            public double Load;
            /// <summary>The moment the harness changed the controls (let go of the forward key, pressed the turn key): when on the viewer's clock, the same in Unix milliseconds (the regions' control lines), and where the viewer's own extrapolation had the body (global x, y). NaN when it did not.</summary>
            public double DecisionT = double.NaN, DecisionUnixMilliseconds = double.NaN, DecisionX = double.NaN, DecisionY = double.NaN;
            /// <summary>What the scenario's own extras recorded, as text for the run's line (<c>CrossingMeasurement.Targets.cs</c>).</summary>
            public string Extra = "";
            /// <summary>The ids the regions' lines were looked up by (the avatar, and the vehicle when there is one).</summary>
            public UUID[] Subjects = Array.Empty<UUID>();
            /// <summary>A stop at the border: from the viewer's release to where the body came to rest along its direction of travel (m), and from the viewer's change of controls to the region applying it, minus the one-way delay (ms), with the region that applied it.</summary>
            public double Overshoot = double.NaN, RestX = double.NaN, Blackout = double.NaN;
            public string AppliedBy = "";
            /// <summary>An avatar with attachments: for each script the region entered started after the viewer arrived, the milliseconds from its start being requested to its running.</summary>
            public List<double> ScriptStarts = new List<double>();
            /// <summary>An avatar with attachments: how many the region entered said it was rezzing (-1: no such line).</summary>
            public int AttachmentsBrought = -1;
            /// <summary>A turn at the border: the heading of the vehicle before, the change one second (plus the round trip) after the command and at the end (degrees, counter-clockwise), and the sideways offset at that time (m, to the left).</summary>
            public double HeadingBefore = double.NaN, HeadingChange = double.NaN, HeadingChangeFinal = double.NaN, Lateral = double.NaN;
            /// <summary>Where the two regions' logs ended when this crossing's session began (region A, region B): what is above it is an earlier session's.</summary>
            public (int A, int B) LogMarks;
            /// <summary>The one-way delay the viewer was given, in milliseconds (0 for none).</summary>
            public double LatencyMilliseconds;
            public CrossingAnalysis Avatar;
            public CrossingSample[] AvatarSeries = Array.Empty<CrossingSample>();
            public CrossingSample[] VehicleSeries = Array.Empty<CrossingSample>();
            /// <summary>The server's phases: the line <c>[CROSSING]</c> of the region it left and the region it entered, as (region, kind, phase, milliseconds).</summary>
            public List<(string Region, string Kind, string Phase, double Milliseconds)> Phases = new List<(string, string, string, double)>();
            /// <summary>The controls this crossing's avatar had applied, as (region, flags, Unix milliseconds) in the order the regions logged them (region A's lines, then B's: sort by the time).</summary>
            public List<(string Region, uint Flags, long UnixMilliseconds)> ControlApplies = new List<(string, uint, long)>();
            /// <summary>An object crossing's transit as the region entered logged it: (region, milliseconds from the sender's suspend to its send, milliseconds from the receipt to the add).</summary>
            public List<(string Region, double SenderMilliseconds, double ReceiverMilliseconds)> ObjectTransits = new List<(string, double, double)>();
            /// <summary>What the region entered moved the object on by: the milliseconds from its receipt to its physics resuming (the line has no id: the physics actor has none yet).</summary>
            public List<(string Region, double Milliseconds)> Interpolations = new List<(string, double)>();
            /// <summary>The server's end of the crossing: (region, kind, outcome, reason, milliseconds).</summary>
            public List<(string Region, string Kind, string Outcome, string Reason, double Milliseconds)> Ends = new List<(string, string, string, string, double)>();
            public bool Clean { get { return Outcome == "clean"; } }

            /// <summary>The direction as a table names it: "A to B" and "B to A", or the earlier neighbour's name in place of B.</summary>
            public string Direction { get { return East ? "A to " + Pair : Pair + " to A"; } }

            /// <summary>The server's time for one phase of the avatar's crossing (the avatar's own, not the object's), in milliseconds; NaN when it was not logged.</summary>
            public double PhaseMilliseconds(string phase)
            {
                double[] found = Phases.Where(p => p.Kind.StartsWith("avatar", StringComparison.Ordinal) && p.Phase == phase).Select(p => p.Milliseconds).ToArray();
                return found.Length == 0 ? double.NaN : found.Max();
            }

            /// <summary>
            /// How long nobody simulated the avatar, in milliseconds: from the region left suspending its physics to the region entered starting the avatar's character at the acceptance of the crossing's update. Two durations the
            /// regions measured with their own clocks and logged, so that no clock has to agree: the region left's suspend to its send (<c>SuspendedMilliseconds</c> of the update) and the region entered's receipt to its character. The way
            /// the update takes between them is not in it (loopback here: the harness delays the viewer's traffic, not the regions'). Before the provisional root the column was <c>child_update + viewer_arrival + upgrade</c>, an estimate
            /// that grew with the viewer's delay, and was labelled <c>(est.)</c>. NaN when the crossing started no provisional root (a region of the previous minor, a teleport, a seated avatar).
            /// </summary>
            public double NotSimulatedMilliseconds { get { return Unsimulated.Count == 0 ? double.NaN : Unsimulated.Max(); } }

            /// <summary>The time nobody simulated the avatar, as each provisional root of the crossing logged it (suspended in the region left plus the region entered's own), in milliseconds.</summary>
            public List<double> Unsimulated = new List<double>();
        }

        private static readonly Regex ProvisionalLine = new Regex(@"\[CROSSING\]: (?<id>[0-9a-f-]{36}) provisional root started (?<suspended>[0-9.]+) ms after the suspend in the region left, (?<own>[0-9.]+) ms after the receipt here", RegexOptions.Compiled);
        private static readonly Regex PhaseLine = new Regex(@"\[CROSSING\]: (?<id>[0-9a-f-]{36}) (?<kind>\w+) phase (?<phase>\w+) took (?<ms>[0-9.]+) ms", RegexOptions.Compiled);
        private static readonly Regex EndLine = new Regex(@"\[CROSSING\]: (?<id>[0-9a-f-]{36}) (?<kind>\w+) (?<outcome>\w+) \((?<reason>\w+)\) after (?<ms>[0-9.]+) ms", RegexOptions.Compiled);

        private static readonly Regex ControlLine = new Regex(@"\[CROSSING\]: (?<id>[0-9a-f-]{36}) controls (?<flags>[0-9A-F]+) applied at (?<ms>[0-9]+)", RegexOptions.Compiled);
        private static readonly Regex TransitLine = new Regex(@"\[CROSSING\]: (?<id>[0-9a-f-]{36}) object transit: (?<sender>[0-9.]+) ms from the suspend to the send, (?<receiver>[0-9.]+) ms from the receipt to the add", RegexOptions.Compiled);
        private static readonly Regex InterpolatedLine = new Regex(@"\[CROSSING\]: object interpolated for (?<ms>[0-9]+) ms from its receipt", RegexOptions.Compiled);

        /// <summary>The ends of the regions' logs as they are now: where a session that reuses an account starts reading them (the account's earlier sessions are above it).</summary>
        private (int A, int B) LogMarks() { return (m_regionA.Output().Length, m_regionB.Output().Length); }

        private void ReadServerTimings(CrossingRun run, (int A, int B) from, params UUID[] subjects)
        {
            foreach ((ChildProcess process, string name, int start) in new[] { (m_regionA, m_nameA, from.A), (m_regionB, m_nameB, from.B) })
            {
                string output = process.Output();
                foreach (string line in output.Substring(Math.Min(start, output.Length)).Split('\n'))
                {
                    if (!line.Contains("[CROSSING]", StringComparison.Ordinal))
                        continue;
                    Match control = ControlLine.Match(line);
                    if (control.Success && subjects.Any(s => s.ToString() == control.Groups["id"].Value))
                    {
                        run.ControlApplies.Add((name, Convert.ToUInt32(control.Groups["flags"].Value, 16), long.Parse(control.Groups["ms"].Value, CultureInfo.InvariantCulture)));
                        continue;
                    }
                    Match transit = TransitLine.Match(line);
                    if (transit.Success && subjects.Any(s => s.ToString() == transit.Groups["id"].Value))
                    {
                        run.ObjectTransits.Add((name, double.Parse(transit.Groups["sender"].Value, CultureInfo.InvariantCulture), double.Parse(transit.Groups["receiver"].Value, CultureInfo.InvariantCulture)));
                        continue;
                    }
                    Match interpolated = InterpolatedLine.Match(line);
                    if (interpolated.Success && subjects.Length > 1)   // the line has no id (the physics actor has none yet): it is this session's, in the region logs after the session began, and only a session with a vehicle counts
                    {
                        run.Interpolations.Add((name, double.Parse(interpolated.Groups["ms"].Value, CultureInfo.InvariantCulture)));
                        continue;
                    }
                    Match provisional = ProvisionalLine.Match(line);
                    if (provisional.Success && subjects.Any(s => s.ToString() == provisional.Groups["id"].Value))
                    {
                        run.Unsimulated.Add(double.Parse(provisional.Groups["suspended"].Value, CultureInfo.InvariantCulture) + double.Parse(provisional.Groups["own"].Value, CultureInfo.InvariantCulture));
                        continue;
                    }
                    Match phase = PhaseLine.Match(line);
                    if (phase.Success && subjects.Any(s => s.ToString() == phase.Groups["id"].Value))
                    {
                        run.Phases.Add((name, phase.Groups["kind"].Value, phase.Groups["phase"].Value, double.Parse(phase.Groups["ms"].Value, CultureInfo.InvariantCulture)));
                        continue;
                    }
                    Match end = EndLine.Match(line);
                    if (end.Success && subjects.Any(s => s.ToString() == end.Groups["id"].Value))
                        run.Ends.Add((name, end.Groups["kind"].Value, end.Groups["outcome"].Value, end.Groups["reason"].Value, double.Parse(end.Groups["ms"].Value, CultureInfo.InvariantCulture)));
                }
            }
        }

        private static double LoadNow()
        {
            try
            {
                return double.Parse(File.ReadAllText("/proc/loadavg").Split(' ')[0], CultureInfo.InvariantCulture);
            }
            catch (Exception)
            {
                return double.NaN;
            }
        }

        /// <summary>The way a crossing ended, from the viewer's side, in a word.</summary>
        private string Classify(Scenario scenario, bool east, CrossingAnalysis track, GridClient client, Recorder recorder, string newRegion)
        {
            if (!client.Network.Connected || recorder.DisconnectedBecause != null)
                return "disconnected";
            string current = client.Network.CurrentSim?.Name;
            if (current != m_nameA && current != m_nameB)
                return "returned home or teleported (in " + current + ")";
            if (track.Updates == 0)
                return "no updates";
            if (track.LowestZ < scenario.Floor)
                return "fell through";
            if (scenario.Stop)
            {
                // A stop is a crossing or not by design (the release is before the border or just past it): what matters is that it did not bounce back or leave the viewer behind.
                if (track.BorderPasses >= 2)
                    return "bounced back";
                if (track.BorderPasses == 1 && current != newRegion)
                    return "left behind (the viewer's own region is " + current + ")";
                return track.BorderPasses == 1 ? "crossed" : "stopped before the border";
            }
            if (track.BorderPasses == 0)
                return "stuck at the border";
            if (track.BorderPasses >= 2)
                return "bounced back";
            if (double.IsNaN(track.BorderToFirstUpdate))
                return "crossed but the new region never sent an update";
            if (current != newRegion)
                return "left behind (the viewer's own region is " + current + ")";
            return "clean";
        }

        /// <summary>
        /// The event queue's delay for the one event whose handling sends something: <c>CrossedRegion</c> reaches the client one way later, and the client's answer, a CompleteAgentMovement sent from inside its own handler, reaches the
        /// new region one way after that. LibreMetaverse 3.3.0 runs each event's callbacks on a pool thread of their own, so a callback of ours cannot hold the client's back: its handler (a private method of <c>AgentManager</c>) is taken off the event
        /// and called by ours after the delay. The other events are not held (they come at start-up).
        /// </summary>
        private void HoldCrossings(GridClient client)
        {
            if (!m_latency.Active)
                return;

            System.Reflection.MethodInfo method = typeof(AgentManager).GetMethod("CrossedRegionEventHandler", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null, "LibreMetaverse's handler of CrossedRegion (this harness is written for 3.3.0)");
            Caps.EventQueueCallback original = (Caps.EventQueueCallback)Delegate.CreateDelegate(typeof(Caps.EventQueueCallback), client.Self, method);
            client.Network.UnregisterEventCallback("CrossedRegion", original);
            client.Network.RegisterEventCallback("CrossedRegion", (name, message, simulator) =>
            {
                System.Threading.Thread.Sleep(TimeSpan.FromSeconds(m_latency.NextSeconds() + m_latency.NextSeconds()));
                original(name, message, simulator);
            });
        }

        /// <summary>A heading of the frame in degrees (0 towards the neighbour, counter-clockwise on the east frame) as the world's, which a scripted object's heading is: the same on the east frame, the way the frame points on the others.</summary>
        internal double HeadingDegrees(double frameDegrees)
        {
            if (Frame.Side == CrossingSide.East)
                return frameDegrees;

            double degrees = Frame.GlobalYaw(frameDegrees * Math.PI / 180.0) * 180.0 / Math.PI;
            return Math.Round(degrees < 0 ? degrees + 360.0 : degrees, 4);
        }

        /// <summary>One crossing each way of a scenario that is not recorded (not in the tables or the artifacts): the line of each is written to the test output, so that what a cold process does is not lost.</summary>
        internal async Task WarmUpWith(Scenario scenario)
        {
            foreach (bool east in new[] { true, false })
            {
                CrossingRun run = await CrossOrFail(scenario, east, 0, null, null);
                run.Scenario = "warm-up: " + run.Scenario;
                TestContext.Out.WriteLine(Line(run));
            }
        }

        private async Task<CrossingRun> CrossOnce(Scenario scenario, bool east, int repetition, Func<GodRezObjectTests.Visitor, Task> setup = null, Func<Recorder, CrossingRun, Task> during = null)
        {
            CrossingRun run = new CrossingRun { Scenario = scenario.Name + m_latency.Label, East = east, Pair = PairLabel, Repetition = repetition, Load = LoadNow(), LatencyMilliseconds = m_latency.OneWayMilliseconds, LogMarks = LogMarks() };
            string home = east ? m_nameA : m_nameB, other = east ? m_nameB : m_nameA;
            double originX = m_blockX * 256.0, originY = 1000 * 256.0;
            double yaw = east ? 0.0 : Math.PI;

            // The start: Approach metres from the border on its own side (the frame's x), in the lane; the place in the region it logs in to.
            double startAlong = east ? Border - scenario.Approach : scenario.Approach;
            double lane = scenario.Lane;
            if (scenario.Vehicle && scenario.Angle != 0)
                lane = scenario.Lane - Math.Tan(scenario.Angle * Math.PI / 180.0) * scenario.Approach;

            ViewerAccount account = await World.CreateReturningAccount();
            (double startX, double startY) = Frame.Local(!east, startAlong, lane);
            string start = string.Format(CultureInfo.InvariantCulture, "{0:0}&{1:0}&{2:0}", startX, startY, scenario.Height);
            GodRezObjectTests.Visitor visitor = await GodRezObjectTests.Visitor.Enter(account, home, start, client =>
            {
                EventQueueTap.Attach(client, connectNeighbours: true);
                HoldCrossings(client);
            });
            try
            {
                GridClient client = visitor.Viewer.Client;
                Assert.That(await EventQueueTap.WaitForSimulator(client, other), Is.Not.Null, "the viewer did not connect to " + other + "\n" + World.Logs(m_regionB));
                await Task.Delay(3000);   // the avatar has finished arriving and has landed
                if (setup != null)
                    await setup(visitor);   // the scenario's own preparation of the avatar (the attachments a scenario crosses with)

                UUID[] subjects;
                using (Recorder recorder = new Recorder(client, originX, originY, Frame, m_latency))
                {
                    if (scenario.Vehicle)
                        subjects = await DriveVehicle(scenario, east, visitor, recorder, run, during);
                    else if (scenario.Push != 0)
                        subjects = await PushOnFoot(scenario, east, yaw, visitor, recorder);
                    else
                        subjects = await MoveOnFoot(scenario, east, yaw, recorder);
                    if (!double.IsNaN(recorder.ReleaseT))
                    {
                        run.DecisionT = recorder.ReleaseT;
                        run.DecisionUnixMilliseconds = recorder.UnixMillisecondsAt(recorder.ReleaseT);
                        run.DecisionX = recorder.ReleaseX;
                    }

                    run.AvatarSeries = recorder.Avatar;
                    run.VehicleSeries = recorder.Vehicle;
                    // The track the guard looks at is the vehicle's when there is one, and the avatar's otherwise; the avatar's own update times are still read for gaps.
                    CrossingSample[] body = scenario.Vehicle ? run.VehicleSeries : run.AvatarSeries;
                    run.Avatar = CrossingAnalysis.Analyse(body, east, home, other);
                    if (scenario.Vehicle)
                    {
                        (double T, string Region)[] times = recorder.AvatarTimes;
                        string firstNewForAvatar = times.Any(t => t.Region == other) ? (times.First(t => t.Region == other).T - run.Avatar.BorderTime).ToString("0.000", CultureInfo.InvariantCulture) : "never";
                        run.Notes += "avatar updates " + times.Length + ", first from " + other + " " + firstNewForAvatar + " s after the vehicle passed the border; ";
                    }
                    run.Outcome = Classify(scenario, east, run.Avatar, client, recorder, other);
                    if (scenario.Vehicle && run.Outcome == "clean" && !recorder.AvatarTimes.Any(t => t.Region == other))
                        run.Outcome = "vehicle crossed, avatar left behind (no update of it from " + other + ")";
                    if (recorder.DisconnectedBecause != null)
                        run.Notes += "disconnected: " + recorder.DisconnectedBecause + "; ";
                }

                await Task.Delay(500);
                ReadServerTimings(run, run.LogMarks, subjects);
                run.Subjects = subjects;
                run.Extra = Interpret(scenario, east, run);
            }
            finally
            {
                await visitor.DisposeAsync();
            }

            return run;
        }

        /// <summary>The control flags of walking, running or flying until the avatar is past the target, then released, as a viewer's keys do. Returns the ids to look up in the regions' logs.</summary>
        private async Task<UUID[]> MoveOnFoot(Scenario scenario, bool east, double yaw, Recorder recorder)
        {
            double target = east ? Border + scenario.Beyond : Border - scenario.Beyond;
            bool jumped = false;
            double began = recorder.Now;
            UUID self = recorder.SelfId;

            if (scenario.Fly)
            {
                // Take off and climb to a clear height with no forward motion, then fly.
                while (recorder.Now - began < 8 && recorder.ClientZ < scenario.Height + 8)
                {
                    recorder.Send(false, true, true, yaw, false);
                    await Task.Delay(100);
                }
                recorder.Send(false, true, false, yaw, false);
                await Task.Delay(800);
            }

            double moving = recorder.Now;
            double releaseX = double.NaN;
            while (recorder.Now - moving < 60)
            {
                // The region sends an update when the avatar's motion changes, not while it moves steadily (the viewer extrapolates), so where the avatar is now is its last report plus the time since at the velocity it gave.
                CrossingSample last = recorder.LastAvatar;
                double now = last.X + last.Vx * (recorder.Now - last.T);
                releaseX = now;
                if (last.Region != null && (east ? now >= target : now <= target))
                    break;
                bool up = false;
                if (scenario.Jump && !jumped && last.Region != null && (east ? now >= Border - 3.0 : now <= Border + 3.0))
                {
                    jumped = true;
                    up = true;
                }
                recorder.Send(true, scenario.Fly, up, yaw, scenario.Run || scenario.Fast);
                await Task.Delay(scenario.Jump && jumped ? 40 : scenario.MoveCadence);
            }

            double released = recorder.Now;
            recorder.ReleaseT = released;
            recorder.ReleaseX = releaseX;
            while (recorder.Now - released < 7)
            {
                recorder.Send(false, scenario.Fly, false, yaw, scenario.Run || scenario.Fast);
                CrossingSample last = recorder.LastAvatar;
                if (last.T > released && Math.Abs(last.Vx) < 0.1 && Math.Abs(last.Vy) < 0.1 && Math.Abs(last.Vz) < 0.1)
                    break;
                await Task.Delay(scenario.ReleaseCadence);
            }
            await Task.Delay(700);
            return new[] { self };
        }

        /// <summary>Rezzes the vehicle with the script, sits on it, and lets it carry the avatar across.</summary>
        private async Task<UUID[]> DriveVehicle(Scenario scenario, bool east, GodRezObjectTests.Visitor visitor, Recorder recorder, CrossingRun run, Func<Recorder, CrossingRun, Task> during = null)
        {
            GridClient client = visitor.Viewer.Client;
            double distance = scenario.Approach + scenario.Beyond;
            double life = 1.5 + distance / scenario.Speed + 2.0 + 3.0;   // the wait before it drives, the run, the time to reach speed, a margin
            string text = File.ReadAllText(Path.Combine(HalcyonDatabase.RepositoryRoot, "tests", "Halcyon.ViewerTests", "crossing-vehicle.lsl"))
                .Replace("float SPEED = 10.0;", "float SPEED = " + scenario.Speed.ToString("0.0###", CultureInfo.InvariantCulture) + ";")
                .Replace("float HEADING = 0.0;", "float HEADING = " + HeadingDegrees((east ? 0.0 : 180.0) + (east ? scenario.Angle : -scenario.Angle)).ToString("0.0###", CultureInfo.InvariantCulture) + ";")
                .Replace("float LIFE = 20.0;", "float LIFE = " + life.ToString("0.0###", CultureInfo.InvariantCulture) + ";")
                .Replace("integer STEERABLE = 0;", "integer STEERABLE = " + (scenario.Steerable ? "1" : "0") + ";");

            LibreMetaverse.Primitive box = await GodRezObjectTests.RezBox(visitor.Viewer, visitor.Account);
            Vector3 place = client.Self.SimPosition + new Vector3(0, 1.5f, 5.0f);
            client.Objects.SetPosition(client.Network.CurrentSim, box.LocalID, place);
            await Task.Delay(500);
            await GodRezObjectTests.InstallScriptInto(visitor, box, text);

            recorder.TrackVehicle(box.ID, client.Network.CurrentSim.Handle, box.LocalID);
            client.Self.RequestSit(box.ID, Vector3.Zero);
            client.Self.Sit();
            await LoginTests.WaitFor(() => visitor.HasHeard("seated"), "the vehicle's script to see the avatar sit");
            double seated = recorder.Now;
            await LoginTests.WaitFor(() => visitor.HasHeard("driving"), "the vehicle to start");
            double driving = recorder.Now;
            if (during != null)
            {
                await during(recorder, run);   // the scenario drives the controls itself and says when it is done
                double remaining = life - 1.5 - 1.0 - (recorder.Now - driving);   // then the vehicle runs on to the end of its life, as it does without
                if (remaining > 0.2)
                    await Task.Delay(TimeSpan.FromSeconds(remaining));
            }
            else
                await Task.Delay(TimeSpan.FromSeconds(Math.Max(0.5, life - 1.5 - 1.0)));   // until just before the vehicle removes itself
            run.Notes += "seated at t=" + seated.ToString("0.0", CultureInfo.InvariantCulture) + "; ";
            await Task.Delay(700);
            return new[] { box.ID, client.Self.AgentID };
        }

        // ---------------------------------------------------------------------------------------------------------------------------------------------------------------
        // The table
        // ---------------------------------------------------------------------------------------------------------------------------------------------------------------

        internal async Task<List<CrossingRun>> Measure(Scenario scenario, int repetitions = 0, Func<GodRezObjectTests.Visitor, Task> setup = null, Func<Scenario, bool, Func<Recorder, CrossingRun, Task>> during = null, bool retryHarnessFailures = false)
        {
            List<CrossingRun> runs = new List<CrossingRun>();
            int failedInARow = 0;
            if (repetitions <= 0)
                repetitions = Repetitions;
            for (int i = 1; i <= repetitions; i++)
            {
                foreach (bool east in new[] { true, false })
                {
                    if (retryHarnessFailures)
                    {
                        // A characterisation starts each crossing on a quiet machine (a crossing under a load of 13 stalled a region's HTTP server for 21 s and the world did not recover: see docs/crossings.md).
                        await WaitForQuietMachine();
                    }
                    CrossingRun run = await CrossOrFail(scenario, east, i, setup, during);
                    if (retryHarnessFailures && (run.Outcome.StartsWith("harness failed", StringComparison.Ordinal) || run.Outcome == "disconnected" || run.Outcome.StartsWith("refused", StringComparison.Ordinal)))
                    {
                        // The harness did not get a viewer to the neighbour, or the session dropped: that is not a number about crossings. Say so, and try the same crossing once more.
                        TestContext.Out.WriteLine(Line(run));
                        CrossingRun again = await CrossOrFail(scenario, east, i, setup, during);
                        again.Notes = "retried after \"" + run.Outcome + "\"; " + again.Notes;
                        run = again;
                    }
                    runs.Add(run);
                    lock (m_runs)
                        m_runs.Add(run);
                    TestContext.Out.WriteLine(Line(run));
                    if (retryHarnessFailures)
                    {
                        // Three crossings in a row that the harness could not make, each retried, is a world that has stopped answering (the regions' logins fail and stay failed), not a number about crossings: stop and say so, instead of running the rest of the cell against it.
                        failedInARow = run.Outcome.StartsWith("harness failed", StringComparison.Ordinal) ? failedInARow + 1 : 0;
                        if (failedInARow >= 3)
                        {
                            WriteArtifacts();
                            Assert.Fail("the regions stopped answering: " + failedInARow + " crossings in a row could not be made (the last at load " + F(run.Load) + "); the table so far is in artifacts/crossing. " + run.Notes);
                        }
                    }
                }
            }

            TestContext.Out.WriteLine(Table(runs));
            WriteArtifacts();
            return runs;
        }

        private async Task<CrossingRun> CrossOrFail(Scenario scenario, bool east, int repetition, Func<GodRezObjectTests.Visitor, Task> setup, Func<Scenario, bool, Func<Recorder, CrossingRun, Task>> during)
        {
            try
            {
                return await CrossOnce(scenario, east, repetition, setup, during?.Invoke(scenario, east));
            }
            catch (Exception e)
            {
                return new CrossingRun { Scenario = scenario.Name + m_latency.Label, East = east, Pair = PairLabel, Repetition = repetition, Outcome = "harness failed: " + e.GetType().Name, Notes = e.Message, Load = LoadNow(), LatencyMilliseconds = m_latency.OneWayMilliseconds };
            }
        }

        internal static string F(double v, string format = "0.00")
        {
            return double.IsNaN(v) ? "-" : v.ToString(format, CultureInfo.InvariantCulture);
        }

        private static string Line(CrossingRun r)
        {
            StringBuilder text = new StringBuilder();
            text.AppendFormat(CultureInfo.InvariantCulture, "{0} {1} #{2} (load {3}): {4}", r.Scenario, r.Direction, r.Repetition, F(r.Load), r.Outcome);
            if (r.Avatar != null)
                text.Append("\n    ").Append(r.Avatar.Describe());
            if (r.Notes.Length > 0)
                text.Append("\n    ").Append(r.Notes);
            foreach (var p in r.Phases)
                text.AppendFormat(CultureInfo.InvariantCulture, "\n    server {0} {1} phase {2}: {3:0.0} ms", p.Region, p.Kind, p.Phase, p.Milliseconds);
            foreach (var e in r.Ends)
                text.AppendFormat(CultureInfo.InvariantCulture, "\n    server {0} {1} {2} ({3}) after {4:0.0} ms", e.Region, e.Kind, e.Outcome, e.Reason, e.Milliseconds);
            foreach (var t in r.ObjectTransits)
                text.AppendFormat(CultureInfo.InvariantCulture, "\n    server {0} object transit: {1:0.0} ms from the suspend to the send, {2:0.0} ms from the receipt to the add", t.Region, t.SenderMilliseconds, t.ReceiverMilliseconds);
            foreach (var i in r.Interpolations)
                text.AppendFormat(CultureInfo.InvariantCulture, "\n    server {0} object interpolated for {1:0} ms from its receipt", i.Region, i.Milliseconds);
            if (r.Extra.Length > 0)
                text.Append("\n    ").Append(r.Extra);
            return text.ToString();
        }

        private static string Cell((double Min, double Median, double Max) s, string format = "0.00")
        {
            return double.IsNaN(s.Median) ? "-" : F(s.Min, format) + " / " + F(s.Median, format) + " / " + F(s.Max, format);
        }

        /// <summary>The scenario table: per scenario and direction, how many came out each way and the min / median / max of each number.</summary>
        internal static string Table(IEnumerable<CrossingRun> runs)
        {
            StringBuilder text = new StringBuilder();
            text.AppendLine("| scenario | direction | runs | outcomes | pop m | dip m | speed before m/s | speed change m/s | border to first update s | longest gap in window s | out of order | duplicates | viewer_arrival ms | not simulated ms |");
            text.AppendLine("| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |");
            foreach (IGrouping<(string, bool), CrossingRun> group in runs.GroupBy(r => (r.Scenario, r.East)))
            {
                CrossingRun[] g = group.ToArray();
                CrossingRun[] clean = g.Where(r => r.Avatar != null).ToArray();
                string outcomes = string.Join(", ", g.GroupBy(r => r.Outcome).Select(o => o.Count() + " " + o.Key));
                text.AppendFormat(CultureInfo.InvariantCulture, "| {0} | {1} | {2} | {3} | {4} | {5} | {6} | {7} | {8} | {9} | {10} | {11} | {12} | {13} |\n", group.Key.Item1, g[0].Direction, g.Length, outcomes,
                    Cell(CrossingAnalysis.Spread(clean.Select(r => r.Avatar.MaxPop))),
                    Cell(CrossingAnalysis.Spread(clean.Select(r => r.Avatar.Dip))),
                    Cell(CrossingAnalysis.Spread(clean.Select(r => r.Avatar.SpeedBefore))),
                    Cell(CrossingAnalysis.Spread(clean.Select(r => r.Avatar.SpeedChange))),
                    Cell(CrossingAnalysis.Spread(clean.Select(r => r.Avatar.BorderToFirstUpdate)), "0.000"),
                    Cell(CrossingAnalysis.Spread(clean.Select(r => r.Avatar.LongestGapInWindow)), "0.000"),
                    Cell(CrossingAnalysis.Spread(clean.Select(r => (double)r.Avatar.OutOfOrder)), "0"),
                    Cell(CrossingAnalysis.Spread(clean.Select(r => (double)r.Avatar.Duplicates)), "0"),
                    Cell(CrossingAnalysis.Spread(g.Select(r => r.PhaseMilliseconds("viewer_arrival"))), "0.0"),
                    Cell(CrossingAnalysis.Spread(g.Select(r => r.NotSimulatedMilliseconds)), "0.0"));
            }

            // Where the server's time goes: per scenario, the phases of the region the crossing leaves and the region it enters.
            text.AppendLine();
            text.AppendLine("| scenario | server phase | runs | ms min / median / max |");
            text.AppendLine("| --- | --- | --- | --- |");
            foreach (IGrouping<string, CrossingRun> scenario in runs.GroupBy(r => r.Scenario))
            {
                foreach (IGrouping<(string, string), (string Kind, string Phase, double Ms)> phase in scenario.SelectMany(r => r.Phases.Select(p => (p.Kind, p.Phase, p.Milliseconds))).GroupBy(p => (p.Kind, p.Phase)))
                    text.AppendFormat(CultureInfo.InvariantCulture, "| {0} | {1} {2} | {3} | {4} |\n", scenario.Key, phase.Key.Item1, phase.Key.Item2, phase.Count(), Cell(CrossingAnalysis.Spread(phase.Select(p => p.Ms)), "0.0"));
                foreach (IGrouping<(string, string), (string Kind, string Outcome, double Ms)> end in scenario.SelectMany(r => r.Ends.Select(e => (e.Kind, e.Outcome, e.Milliseconds))).GroupBy(e => (e.Kind, e.Outcome)))
                    text.AppendFormat(CultureInfo.InvariantCulture, "| {0} | {1} total ({2}) | {3} | {4} |\n", scenario.Key, end.Key.Item1, end.Key.Item2, end.Count(), Cell(CrossingAnalysis.Spread(end.Select(e => e.Ms)), "0.0"));
            }
            // The object's transit time: what the sender counted from the suspend of the object's physics to its message, the region entered's from the receipt to the add, and what it moved the object on by.
            IGrouping<string, CrossingRun>[] withTransits = runs.GroupBy(r => r.Scenario).Where(g => g.Any(r => r.ObjectTransits.Count > 0)).ToArray();
            if (withTransits.Length > 0)
            {
                text.AppendLine();
                text.AppendLine("| scenario | object transit | runs | ms min / median / max |");
                text.AppendLine("| --- | --- | --- | --- |");
                foreach (IGrouping<string, CrossingRun> scenario in withTransits)
                {
                    (string Region, double Sender, double Receiver)[] transits = scenario.SelectMany(r => r.ObjectTransits.Select(t => (t.Region, t.SenderMilliseconds, t.ReceiverMilliseconds))).ToArray();
                    text.AppendFormat(CultureInfo.InvariantCulture, "| {0} | sender: from the suspend to the send | {1} | {2} |\n", scenario.Key, transits.Length, Cell(CrossingAnalysis.Spread(transits.Select(t => t.Sender)), "0.0"));
                    text.AppendFormat(CultureInfo.InvariantCulture, "| {0} | region entered: from the receipt to the add | {1} | {2} |\n", scenario.Key, transits.Length, Cell(CrossingAnalysis.Spread(transits.Select(t => t.Receiver)), "0.0"));
                    double[] interpolated = scenario.SelectMany(r => r.Interpolations.Select(i => i.Milliseconds)).ToArray();
                    if (interpolated.Length > 0)
                        text.AppendFormat(CultureInfo.InvariantCulture, "| {0} | region entered: the interpolation, from the receipt to the physics resuming | {1} | {2} |\n", scenario.Key, interpolated.Length, Cell(CrossingAnalysis.Spread(interpolated), "0.0"));
                }
            }
            return text.ToString();
        }

        private void WriteArtifacts()
        {
            CrossingRun[] runs;
            lock (m_runs)
                runs = m_runs.ToArray();
            if (runs.Length == 0 || HalcyonDatabase.RepositoryRoot == null)
                return;

            try
            {
                string directory = Path.Combine(HalcyonDatabase.RepositoryRoot, "artifacts", "crossing", s_stamp, ArtifactName);
                Directory.CreateDirectory(Path.Combine(directory, "series"));
                File.WriteAllText(Path.Combine(directory, "table.md"), Table(runs));
                File.WriteAllText(Path.Combine(directory, "runs.txt"), string.Join("\n", runs.Select(Line)));

                StringBuilder csv = new StringBuilder("scenario,direction,repetition,outcome,load,updates,pop,pop_horizontal,pop_vertical,steady_pop,dip,speed_before,speed_after,speed_change,speed_burst,border_to_first_update,last_old_to_first_new,longest_gap_in_window,out_of_order,duplicates,border_passes,lowest_z,latency_ms,viewer_arrival_ms,not_simulated_ms\n");
                foreach (CrossingRun r in runs)
                {
                    CrossingAnalysis a = r.Avatar;
                    csv.AppendFormat(CultureInfo.InvariantCulture, "{0},{1},{2},{3},{4},", r.Scenario, Frame.Side == CrossingSide.East ? (r.East ? "east" : "west") : (r.East ? "out" : "in"), r.Repetition, r.Outcome.Replace(',', ';'), F(r.Load));
                    if (a != null)
                        csv.AppendFormat(CultureInfo.InvariantCulture, "{0},{1},{2},{3},{4},{5},{6},{7},{8},{9},{10},{11},{12},{13},{14},{15},{16}", a.Updates, F(a.MaxPop, "0.000"), F(a.MaxHorizontalPop, "0.000"), F(a.MaxVerticalPop, "0.000"), F(a.SteadyMaxPop, "0.000"), F(a.Dip, "0.000"),
                            F(a.SpeedBefore), F(a.SpeedAfter), F(a.SpeedChange), F(a.SpeedBurst), F(a.BorderToFirstUpdate, "0.000"), F(a.LastOldToFirstNew, "0.000"), F(a.LongestGapInWindow, "0.000"), a.OutOfOrder, a.Duplicates, a.BorderPasses, F(a.LowestZ));
                    else
                        csv.Append(",,,,,,,,,,,,,,,,");
                    csv.AppendFormat(CultureInfo.InvariantCulture, ",{0},{1},{2}\n", F(r.LatencyMilliseconds, "0"), F(r.PhaseMilliseconds("viewer_arrival"), "0.0"), F(r.NotSimulatedMilliseconds, "0.0"));

                    string name = (r.Scenario + "-" + (r.East ? "east" : "west") + "-" + r.Repetition).Replace(' ', '_').Replace('/', '_');
                    foreach ((string suffix, CrossingSample[] series) in new[] { ("body", r.VehicleSeries.Length > 0 ? r.VehicleSeries : r.AvatarSeries), ("avatar", r.AvatarSeries) })
                    {
                        if (series.Length == 0)
                            continue;
                        StringBuilder rows = new StringBuilder("t,region,full,x,y,z,vx,vy,vz\n");
                        foreach (CrossingSample s in series)
                            rows.AppendFormat(CultureInfo.InvariantCulture, "{0:0.000},{1},{2},{3:0.000},{4:0.000},{5:0.000},{6:0.000},{7:0.000},{8:0.000}\n", s.T, s.Region, s.Full ? 1 : 0, s.X, s.Y, s.Z, s.Vx, s.Vy, s.Vz);
                        File.WriteAllText(Path.Combine(directory, "series", name + "-" + suffix + ".csv"), rows.ToString());
                    }
                }
                File.WriteAllText(Path.Combine(directory, "runs.csv"), csv.ToString());
            }
            catch (IOException)
            {
                // The artifact is for reading; a run is not failed because it could not be written.
            }
        }
    }
}
