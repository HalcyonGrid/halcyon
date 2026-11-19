using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// A measurement, not a regression test (handoff brief 58, stage 3): what a viewer is told while its avatar walks. The owner sees an avatar that sometimes glides on the ground (the
    /// legs slow while the avatar keeps moving, with <c>stand*</c> in Developer > Avatar > Animation Info). A viewer paces the walk animation from the horizontal velocity the region reports, and the
    /// region picks STAND whenever it believes no movement control is held. This session holds its controls steadily, so it is free of what a remote-desktop key path might do to a held key; if it
    /// shows no glide and no stray RUN, the region is cleared.
    ///
    /// For each scenario the test records every terse update of its own avatar (arrival time, position, velocity) and every <c>AvatarAnimation</c> for itself, and writes the numbers to the test output. It asserts only
    /// what is plainly a fault: no RUN while "always run" is off, and no STAND while forward is held steadily (that would be the region dropping held flags itself). The ground is the test region's own,
    /// not the walk field's: a new region's terrain is smooth, and the altitude range of each walk is printed.
    /// </summary>
    [TestFixture]
    public class WalkAnimationMeasurementTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        private static readonly Dictionary<UUID, string> s_animationNames = typeof(Animations).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.FieldType == typeof(UUID))
            .GroupBy(f => (UUID)f.GetValue(null)).ToDictionary(g => g.Key, g => g.First().Name);

        private static string Name(UUID animation)
        {
            return s_animationNames.TryGetValue(animation, out string name) ? name : animation.ToString();
        }

        /// <summary>One terse update of the avatar's own: when it arrived (seconds since the scenario began), where, how fast the region says.</summary>
        private readonly record struct Report(double T, Vector3 Position, Vector3 Velocity)
        {
            public double Reported { get { return Math.Sqrt(Velocity.X * Velocity.X + Velocity.Y * Velocity.Y); } }
        }

        /// <summary>The animation list the region sent, as names, when it arrived.</summary>
        private readonly record struct Playlist(double T, string[] Names);

        /// <summary>One AgentUpdate this session sent: when, and the control flags.</summary>
        private readonly record struct Sent(double T, string Flags);

        private sealed class Scenario : IDisposable
        {
            private readonly ViewerSession m_viewer;
            private readonly Stopwatch m_clock = Stopwatch.StartNew();
            public readonly List<Report> Reports = new List<Report>();
            public readonly List<Playlist> Playlists = new List<Playlist>();
            public readonly List<Sent> Sends = new List<Sent>();

            public Scenario(ViewerSession viewer)
            {
                m_viewer = viewer;
                viewer.Client.Objects.TerseObjectUpdate += Terse;
                viewer.Client.Avatars.AvatarAnimation += Animation;
                viewer.Client.Self.Movement.UpdateInterval = 0;   // this session sends its own updates, when it says
            }

            public double Now { get { return m_clock.Elapsed.TotalSeconds; } }

            private void Terse(object sender, TerseObjectUpdateEventArgs e)
            {
                if (e.Update.LocalID != m_viewer.Client.Self.LocalID || !e.Update.Avatar)
                    return;
                lock (Reports)
                    Reports.Add(new Report(Now, e.Update.Position, e.Update.Velocity));
            }

            private void Animation(object sender, AvatarAnimationEventArgs e)
            {
                if (e.AvatarID != m_viewer.Client.Self.AgentID)
                    return;
                lock (Playlists)
                    Playlists.Add(new Playlist(Now, e.Animations.Select(a => Name(a.AnimationID)).ToArray()));
            }

            /// <summary>Sends one AgentUpdate with exactly these flags (and the body facing <paramref name="yaw"/> radians), as a viewer does for a key.</summary>
            public void Send(AgentManager.ControlFlags flags, double yaw, bool alwaysRun = false)
            {
                AgentManager.AgentMovement movement = m_viewer.Client.Self.Movement;
                movement.BodyRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)yaw);
                movement.HeadRotation = movement.BodyRotation;
                movement.Camera.SetPositionOrientation(m_viewer.Client.Self.SimPosition + new Vector3(0, 0, 1), 0f, 0f, (float)yaw);
                if (movement.AlwaysRun != alwaysRun)
                    movement.AlwaysRun = alwaysRun;
                movement.ResetControlFlags();
                movement.AtPos = flags.HasFlag(AgentManager.ControlFlags.AGENT_CONTROL_AT_POS);
                movement.FastAt = flags.HasFlag(AgentManager.ControlFlags.AGENT_CONTROL_FAST_AT);
                movement.NudgeAtPos = flags.HasFlag(AgentManager.ControlFlags.AGENT_CONTROL_NUDGE_AT_POS);
                movement.SendUpdate(false);
                lock (Sends)
                    Sends.Add(new Sent(Now, flags.ToString()));
            }

            public Report[] SnapshotReports() { lock (Reports) return Reports.ToArray(); }

            public Playlist[] SnapshotPlaylists() { lock (Playlists) return Playlists.ToArray(); }

            public void Dispose()
            {
                m_viewer.Client.Objects.TerseObjectUpdate -= Terse;
                m_viewer.Client.Avatars.AvatarAnimation -= Animation;
            }
        }

        private const AgentManager.ControlFlags Walk = AgentManager.ControlFlags.AGENT_CONTROL_AT_POS;
        private const AgentManager.ControlFlags Run = AgentManager.ControlFlags.AGENT_CONTROL_AT_POS | AgentManager.ControlFlags.AGENT_CONTROL_FAST_AT;
        private const AgentManager.ControlFlags Nudge = AgentManager.ControlFlags.AGENT_CONTROL_NUDGE_AT_POS;
        private const AgentManager.ControlFlags None = AgentManager.ControlFlags.NONE;

        private static async Task Hold(Scenario scenario, AgentManager.ControlFlags flags, double seconds, double turnDegreesEvery, double turnDegrees, double startYaw, bool run = false)
        {
            double yaw = startYaw;
            double began = scenario.Now;
            double nextTurn = began + turnDegreesEvery;
            while (scenario.Now - began < seconds)
            {
                if (turnDegreesEvery > 0 && scenario.Now >= nextTurn)
                {
                    yaw += turnDegrees * Math.PI / 180.0;
                    nextTurn += turnDegreesEvery;
                }
                scenario.Send(flags, yaw, run);
                await Task.Delay(100);   // a viewer sends an update about every 100 ms while a key is held
            }
        }

        private static string Percentiles(double[] values)
        {
            if (values.Length == 0)
                return "none";
            double[] sorted = values.OrderBy(v => v).ToArray();
            double At(double q) { return sorted[Math.Min(sorted.Length - 1, (int)(q * sorted.Length))]; }
            return string.Format("n {0}, min {1:0.00}, 5% {2:0.00}, 25% {3:0.00}, median {4:0.00}, 75% {5:0.00}, max {6:0.00}", sorted.Length, sorted[0], At(0.05), At(0.25), At(0.5), At(0.75), sorted[^1]);
        }

        /// <summary>Between consecutive reports: the speed the positions imply, and the speed the region reported.</summary>
        private static (double[] Ratios, List<(double From, double To)> LowStretches, double[] Implied, double[] Reported) Compare(Report[] reports, double from, double to)
        {
            List<double> ratios = new List<double>(), implied = new List<double>(), reported = new List<double>();
            List<(double, double)> low = new List<(double, double)>();
            double lowStart = double.NaN;
            for (int i = 1; i < reports.Length; i++)
            {
                if (reports[i].T < from || reports[i].T > to)
                    continue;
                double dt = reports[i].T - reports[i - 1].T;
                if (dt < 0.005)
                    continue;
                Vector3 d = reports[i].Position - reports[i - 1].Position;
                double imp = Math.Sqrt(d.X * d.X + d.Y * d.Y) / dt;
                double rep = reports[i].Reported;
                implied.Add(imp);
                reported.Add(rep);
                if (imp > 0.5)
                {
                    double ratio = rep / imp;
                    ratios.Add(ratio);
                    if (ratio < 0.5 && double.IsNaN(lowStart))
                        lowStart = reports[i - 1].T;
                    else if (ratio >= 0.5 && !double.IsNaN(lowStart))
                    {
                        low.Add((lowStart, reports[i].T));
                        lowStart = double.NaN;
                    }
                }
            }
            if (!double.IsNaN(lowStart))
                low.Add((lowStart, to));
            return (ratios.ToArray(), low, implied.ToArray(), reported.ToArray());
        }

        private static string Sequence(Playlist[] playlists, double from, double to)
        {
            StringBuilder text = new StringBuilder();
            foreach (Playlist p in playlists.Where(p => p.T >= from && p.T <= to))
                text.AppendFormat("  t {0,6:0.00}  {1}\n", p.T - from, string.Join(", ", p.Names));
            return text.Length == 0 ? "  (no playlist)\n" : text.ToString();
        }

        private static async Task<(ViewerSession Viewer, Scenario Scenario)> Start()
        {
            ViewerAccount account = await World.CreateAccount();
            ViewerSession viewer = await ViewerSession.LogIn(World, account);
            await Task.Delay(4000);   // the avatar has finished arriving
            return (viewer, new Scenario(viewer));
        }

        [Test]
        public async Task WalkingWithTurnsHoldingForwardSteadilyThePaceTheRegionReportsAndTheAnimationsItChooses()
        {
            (ViewerSession viewer, Scenario scenario) = await Start();
            await using (viewer)
            using (scenario)
            {
                // The avatar faces east and walks; 10 s, a turn of 30 degrees every 2 s.
                double from = scenario.Now;
                double altitudeLow = double.MaxValue, altitudeHigh = double.MinValue;
                Task hold = Hold(scenario, Walk, 10.0, 2.0, 30.0, 0.0);
                while (!hold.IsCompleted)
                {
                    float z = viewer.Client.Self.SimPosition.Z;
                    altitudeLow = Math.Min(altitudeLow, z);
                    altitudeHigh = Math.Max(altitudeHigh, z);
                    await Task.Delay(100);
                }
                await hold;
                double to = scenario.Now;
                scenario.Send(None, 0.0);
                await Task.Delay(500);

                Report[] reports = scenario.SnapshotReports();
                Playlist[] playlists = scenario.SnapshotPlaylists();
                var comparison = Compare(reports, from + 1.0, to);   // the first second is the start

                StringBuilder text = new StringBuilder("\nSTEADY HOLD, AT_POS for 10 s with a 30 degree turn every 2 s (always run off)\n");
                text.AppendFormat("  terse updates of the avatar's own: {0} in {1:0.0} s ({2:0.0} a second); altitude {3:0.00} to {4:0.00} m\n", reports.Count(r => r.T >= from && r.T <= to), to - from, reports.Count(r => r.T >= from && r.T <= to) / (to - from), altitudeLow, altitudeHigh);
                text.AppendFormat("  reported horizontal speed (m/s): {0}\n", Percentiles(comparison.Reported));
                text.AppendFormat("  implied horizontal speed (m/s):  {0}\n", Percentiles(comparison.Implied));
                text.AppendFormat("  ratio of reported to implied (while implied > 0.5 m/s): {0}\n", Percentiles(comparison.Ratios));
                text.AppendFormat("  below 0.5: {0} of {1} pairs; longest stretch {2:0.00} s\n", comparison.Ratios.Count(r => r < 0.5), comparison.Ratios.Length, comparison.LowStretches.Count == 0 ? 0.0 : comparison.LowStretches.Max(s => s.To - s.From));
                text.Append("  animation changes (time from the start of the walk):\n").Append(Sequence(playlists, from, to + 0.5));
                TestContext.Out.WriteLine(text.ToString());

                // Faults, not numbers.
                foreach (Playlist playlist in playlists.Where(p => p.T >= from && p.T <= to))
                    Assert.That(playlist.Names, Has.None.EqualTo("RUN"), "RUN at " + (playlist.T - from).ToString("0.00") + " s, with always run off");
                foreach (Playlist playlist in playlists.Where(p => p.T >= from + 1.5 && p.T <= to))
                    Assert.That(playlist.Names, Has.None.EqualTo("STAND"), "STAND at " + (playlist.T - from).ToString("0.00") + " s while forward was held steadily: the region dropped held flags (candidate ii)");
            }
        }

        [Test]
        public async Task CoastingFromTheUpdateThatClearsTheFlagsWalkingAndRunning()
        {
            (ViewerSession viewer, Scenario scenario) = await Start();
            await using (viewer)
            using (scenario)
            {
                StringBuilder text = new StringBuilder();
                foreach ((string label, AgentManager.ControlFlags flags, bool run) in new[] { ("WALKING", Walk, false), ("RUNNING", Run, true) })
                {
                    // Get up to speed for 3 s facing east (or west on the second, to stay in the region), then clear the flags.
                    double yaw = label == "WALKING" ? 0.0 : Math.PI;
                    await Hold(scenario, flags, 3.0, 0, 0, yaw, run);
                    Report[] before = scenario.SnapshotReports();
                    Report last = before.Last();
                    double cleared = scenario.Now;
                    scenario.Send(None, yaw, run);
                    Vector3 where = viewer.Client.Self.SimPosition;
                    await Task.Delay(4000);

                    Report[] after = scenario.SnapshotReports().Where(r => r.T >= cleared).ToArray();
                    Report slow = after.FirstOrDefault(r => r.Reported < 0.1);
                    text.AppendFormat("\nCOASTING, {0}: speed when the flags were cleared {1:0.00} m/s (the last report before it)\n", label, last.Reported);
                    if (slow.T == 0)
                        text.Append("  the reported speed did not fall below 0.1 m/s in 4 s\n");
                    else
                        text.AppendFormat("  reported speed below 0.1 m/s after {0:0.00} s and {1:0.00} m from the position at the clear\n", slow.T - cleared, Vector2.Distance(new Vector2(where.X, where.Y), new Vector2(slow.Position.X, slow.Position.Y)));
                    text.AppendFormat("  reports after the clear: {0}\n", string.Join("  ", after.Take(12).Select(r => string.Format("[{0:0.00} s {1:0.00} m/s]", r.T - cleared, r.Reported))));
                    await Task.Delay(500);
                }
                scenario.Send(None, 0.0, false);
                TestContext.Out.WriteLine(text.ToString());
            }
        }

        [Test]
        public async Task NudgesEvery200msForThreeSecondsThenHeldForwardTheAnimationsAndTheSpeed()
        {
            (ViewerSession viewer, Scenario scenario) = await Start();
            await using (viewer)
            using (scenario)
            {
                double from = scenario.Now;
                Vector3 begin = viewer.Client.Self.SimPosition;
                while (scenario.Now - from < 3.0)
                {
                    scenario.Send(Nudge, 0.0);
                    await Task.Delay(60);
                    scenario.Send(None, 0.0);
                    await Task.Delay(140);
                }
                double nudgesEnd = scenario.Now;
                Vector3 afterNudges = viewer.Client.Self.SimPosition;

                // Then held forward as AT_POS for 3 s.
                await Hold(scenario, Walk, 3.0, 0, 0, 0.0);
                double heldEnd = scenario.Now;
                scenario.Send(None, 0.0);
                await Task.Delay(1000);

                Report[] reports = scenario.SnapshotReports();
                Playlist[] playlists = scenario.SnapshotPlaylists();
                StringBuilder text = new StringBuilder("\nNUDGES, NUDGE_AT_POS every 0.2 s for 3 s, then AT_POS held for 3 s\n");
                text.AppendFormat("  moved {0:0.00} m during the nudges\n", Vector2.Distance(new Vector2(begin.X, begin.Y), new Vector2(afterNudges.X, afterNudges.Y)));
                text.AppendFormat("  reported speed during the nudges (m/s): {0}\n", Percentiles(reports.Where(r => r.T >= from && r.T <= nudgesEnd).Select(r => r.Reported).ToArray()));
                text.AppendFormat("  reported speed while held (m/s): {0}\n", Percentiles(reports.Where(r => r.T > nudgesEnd + 0.5 && r.T <= heldEnd).Select(r => r.Reported).ToArray()));
                text.Append("  animation changes (time from the first nudge):\n").Append(Sequence(playlists, from, heldEnd + 1.0));
                TestContext.Out.WriteLine(text.ToString());

                foreach (Playlist playlist in playlists.Where(p => p.T >= from && p.T <= heldEnd))
                    Assert.That(playlist.Names, Has.None.EqualTo("RUN"), "RUN at " + (playlist.T - from).ToString("0.00") + " s with always run off");
                foreach (Playlist playlist in playlists.Where(p => p.T >= nudgesEnd + 1.5 && p.T <= heldEnd))
                    Assert.That(playlist.Names, Has.None.EqualTo("STAND"), "STAND at " + (playlist.T - from).ToString("0.00") + " s while forward was held steadily");
            }
        }

        /// <summary>
        /// A model of candidate (i), not a measurement of the owner's remote-desktop key path (which is only Recalled): forward is held, but the key reaches the viewer as a release and a press every 200 ms, so that
        /// the viewer's updates carry AT_POS for 150 ms and nothing for 50 ms. It shows what the region does with brief drops of a held key, for the owner to set beside his Animation Info reading.
        /// </summary>
        [Test]
        public async Task ForwardHeldButDroppedFor50msEvery200msWhatTheRegionDoesWithBriefDropsOfAHeldKey()
        {
            (ViewerSession viewer, Scenario scenario) = await Start();
            await using (viewer)
            using (scenario)
            {
                double from = scenario.Now;
                while (scenario.Now - from < 6.0)
                {
                    await Hold(scenario, Walk, 0.15, 0, 0, 0.0);
                    scenario.Send(None, 0.0);
                    await Task.Delay(50);
                }
                double to = scenario.Now;
                scenario.Send(None, 0.0);
                await Task.Delay(500);

                Report[] reports = scenario.SnapshotReports();
                Playlist[] playlists = scenario.SnapshotPlaylists();
                var comparison = Compare(reports, from + 1.0, to);
                Playlist[] changes = playlists.Where(p => p.T >= from && p.T <= to).ToArray();
                StringBuilder text = new StringBuilder("\nDROPPED KEY (a model of candidate (i)): AT_POS for 150 ms, nothing for 50 ms, for 6 s\n");
                text.AppendFormat("  reported horizontal speed (m/s): {0}\n", Percentiles(comparison.Reported));
                text.AppendFormat("  implied horizontal speed (m/s):  {0}\n", Percentiles(comparison.Implied));
                text.AppendFormat("  ratio of reported to implied (while implied > 0.5 m/s): {0}\n", Percentiles(comparison.Ratios));
                text.AppendFormat("  animation changes: {0} in 6 s, of which to STAND {1}, to WALK {2}\n", changes.Length, changes.Count(p => p.Names.Contains("STAND")), changes.Count(p => p.Names.Contains("WALK")));
                text.Append(Sequence(playlists, from, from + 3.0));
                TestContext.Out.WriteLine(text.ToString());

                // Faults, not numbers: still no RUN with always run off.
                foreach (Playlist playlist in changes)
                    Assert.That(playlist.Names, Has.None.EqualTo("RUN"));
            }
        }
    }
}
