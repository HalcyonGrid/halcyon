using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// An avatar's own velocity across a border (handoff brief 63d-c stage C1, ADR 0050 point 9; <see cref="CrossingOwnVelocityTests"/>). Three ways an avatar has speed that its keys did not give it: a push on the ground (a script's
    /// <c>llPushObject</c>, <c>crossing-pusher.lsl</c>), a fall (the push is given in the air with flight turned off, so the avatar crosses the line while it falls), and a jump (the existing <see cref="Jump"/> scenario: a run, and the
    /// key pressed 3 m before the line). What is recorded is what the viewer is told, as in every other scenario; what is reported beyond the table of the other fixtures is the speed of the last update of the region left and the
    /// speed of the first update of the region entered (<see cref="VelocityTable"/>), because a push slows by the model's own rules over the half second the guard's speed change spans.
    /// </summary>
    public abstract partial class CrossingMeasurement
    {
        private const int PusherChannel = 7063;

        /// <summary>A push of 16 m/s on the ground from 4 m before the line: the avatar slides on over it, slowing as a pushed avatar does.</summary>
        internal static readonly Scenario Pushed = new Scenario { Name = "pushed", Push = 16, Approach = 4, Height = 27, Beyond = 14 };

        /// <summary>A push of 8 m/s from 14 m before the line, in the air, 40 m up with flight off: it falls across the line.</summary>
        internal static readonly Scenario Falling = new Scenario { Name = "falling", Push = 8, Fall = true, Approach = 14, Height = 27, Beyond = 14 };

        /// <summary>
        /// A scripted push, once, and the wait for the avatar to come to rest beyond the line (or for 15 s). The pusher is rezzed beside the avatar (in the air for a fall), and says "pushed" when it has done it; the push is
        /// given to the owner, which is allowed on any parcel.
        /// </summary>
        private async Task<UUID[]> PushOnFoot(Scenario scenario, bool east, double yaw, GodRezObjectTests.Visitor visitor, Recorder recorder)
        {
            GridClient client = visitor.Viewer.Client;
            UUID self = recorder.SelfId;

            if (scenario.Fall)
            {
                double began = recorder.Now;
                while (recorder.Now - began < 25 && recorder.ClientZ < scenario.Height + 40)
                {
                    recorder.Send(false, true, true, yaw, false);
                    await Task.Delay(100);
                }
                recorder.Send(false, true, false, yaw, false);
                await Task.Delay(1000);
            }

            string text = File.ReadAllText(Path.Combine(HalcyonDatabase.RepositoryRoot, "tests", "Halcyon.ViewerTests", "crossing-pusher.lsl"))
                .Replace("float SPEED = 8.0;", "float SPEED = " + scenario.Push.ToString("0.0###", CultureInfo.InvariantCulture) + ";")
                .Replace("float HEADING = 0.0;", "float HEADING = " + (east ? 0.0 : 180.0).ToString("0.0###", CultureInfo.InvariantCulture) + ";");
            LibreMetaverse.Primitive box = await GodRezObjectTests.RezBox(visitor.Viewer, visitor.Account);
            client.Objects.SetPosition(client.Network.CurrentSim, box.LocalID, client.Self.SimPosition + new Vector3(0f, 1.5f, scenario.Fall ? 0f : 2f));
            await Task.Delay(500);
            await GodRezObjectTests.InstallScriptInto(visitor, box, text);

            if (!scenario.Fall)
                await Task.Delay(500);

            double pushedAt = recorder.Now;
            if (scenario.Fall)
            {
                // Flight off: it falls from here. The push comes once the region has it falling (flying, a push dies away in a moment), and while it is still high.
                double dropped = recorder.Now;
                while (recorder.Now - dropped < 3)
                {
                    recorder.Send(false, false, false, yaw, false);
                    if (recorder.LastAvatar.T > dropped && recorder.LastAvatar.Vz < -3)
                        break;
                    await Task.Delay(50);
                }
                client.Objects.SetPosition(client.Network.CurrentSim, box.LocalID, client.Self.SimPosition + new Vector3(0f, 1.0f, -1.5f));   // the pusher is within its reach again, below it
                await Task.Delay(300);
                pushedAt = recorder.Now;
            }
            CrossingSample at = recorder.LastAvatar;
            recorder.ReleaseT = pushedAt;
            recorder.ReleaseX = at.X;
            await visitor.Say("push", PusherChannel);
            await LoginTests.WaitFor(() => visitor.HasHeard("pushed"), "the pusher to push the avatar");

            double waited = recorder.Now;
            while (recorder.Now - waited < 15)
            {
                recorder.Send(false, false, false, yaw, false);
                CrossingSample last = recorder.LastAvatar;
                if (last.T > pushedAt + 1.0 && Math.Abs(last.Vx) < 0.1 && Math.Abs(last.Vy) < 0.1 && Math.Abs(last.Vz) < 0.1)
                    break;
                await Task.Delay(100);
            }
            await Task.Delay(700);
            return new[] { self };
        }

        /// <summary>
        /// What the viewer was told of the avatar's velocity around the line, crossing by crossing: the last update of the region left (its speed, how long before the line the avatar was by its own velocity) and the first of the
        /// region entered (its speed, how long after), the horizontal speed and the vertical one, the speed 0.5 s before and after as the guards read it, and where the avatar came to rest. The spread of each over the crossings is the last row.
        /// </summary>
        internal string VelocityTable(IEnumerable<CrossingRun> runs)
        {
            StringBuilder text = new StringBuilder();
            text.AppendLine("| scenario | direction | # | load | outcome | last update left: horizontal / vertical m/s | first update entered: horizontal / vertical m/s | 0.5 s before to 0.5 s after (horizontal m/s) | at rest beyond the line m |");
            text.AppendLine("| --- | --- | --- | --- | --- | --- | --- | --- | --- |");
            List<(double hb, double ha, double zb, double za, double rest)> numbers = new List<(double, double, double, double, double)>();
            foreach (CrossingRun run in runs)
            {
                string left = run.East ? m_nameA : m_nameB, entered = run.East ? m_nameB : m_nameA;
                CrossingSample[] series = run.AvatarSeries;
                int firstNew = Array.FindIndex(series, s => s.Region == entered);
                int lastOld = -1;
                for (int i = 0; i < series.Length && (firstNew < 0 || i < firstNew); i++)
                    if (series[i].Region == left)
                        lastOld = i;
                if (run.Avatar == null || firstNew < 0 || lastOld < 0)
                {
                    text.AppendFormat(CultureInfo.InvariantCulture, "| {0} | {1} | {2} | {3} | {4} | - | - | - | - |\n", run.Scenario, run.East ? "A to B" : "B to A", run.Repetition, F(run.Load), run.Outcome);
                    continue;
                }

                CrossingSample o = series[lastOld], n = series[firstNew];
                double hb = Math.Sqrt(o.Vx * o.Vx + o.Vy * o.Vy), ha = Math.Sqrt(n.Vx * n.Vx + n.Vy * n.Vy);
                double rest = (run.East ? 1.0 : -1.0) * (run.Avatar.FinalX - Border);
                numbers.Add((hb, ha, o.Vz, n.Vz, rest));
                text.AppendFormat(CultureInfo.InvariantCulture, "| {0} | {1} | {2} | {3} | {4} | {5} / {6} (t {7:+0.00;-0.00}) | {8} / {9} (t {10:+0.00;-0.00}) | {11} to {12} | {13} |\n",
                    run.Scenario, run.East ? "A to B" : "B to A", run.Repetition, F(run.Load), run.Outcome,
                    F(hb), F(o.Vz), o.T - run.Avatar.BorderTime, F(ha), F(n.Vz), n.T - run.Avatar.BorderTime, F(run.Avatar.SpeedBefore), F(run.Avatar.SpeedAfter), F(rest));
            }

            if (numbers.Count > 0)
            {
                string Spread(Func<(double hb, double ha, double zb, double za, double rest), double> pick)
                {
                    (double min, double median, double max) = CrossingAnalysis.Spread(numbers.Select(pick));
                    return F(min) + " / " + F(median) + " / " + F(max);
                }

                text.AppendLine();
                text.AppendLine("| over " + numbers.Count + " crossings (min / median / max) | horizontal before | horizontal after | vertical before | vertical after | at rest beyond the line m |");
                text.AppendLine("| --- | --- | --- | --- | --- | --- |");
                text.AppendLine("| | " + Spread(x => x.hb) + " | " + Spread(x => x.ha) + " | " + Spread(x => x.zb) + " | " + Spread(x => x.za) + " | " + Spread(x => x.rest) + " |");
            }

            return text.ToString();
        }
    }

    /// <summary>
    /// An avatar's own velocity across the border, before and after (handoff brief 63d-c stage C1, ADR 0050 point 9): a pushed avatar, a falling one and a jumping one, 16 crossings each (8 sessions, an east and a west crossing in each,
    /// <c>HALCYON_CROSSING_VELOCITY_REPETITIONS</c>), all <c>[Explicit]</c>. Characterisations: they print their tables and assert only that the harness ran. Each waits before every crossing for the machine's one-minute load to be
    /// under 4 and prints the load. Run each alone on a quiet machine: <c>mise exec -- dotnet test tests/Halcyon.ViewerTests --filter "FullyQualifiedName~CrossingOwnVelocityTests.APushedAvatar" --logger "console;verbosity=detailed"</c>.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class CrossingOwnVelocityTests : CrossingMeasurement
    {
        private static int Sessions
        {
            get
            {
                return int.TryParse(Environment.GetEnvironmentVariable("HALCYON_CROSSING_VELOCITY_REPETITIONS"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n > 0 ? n : 8;
            }
        }

        private async Task Report(Scenario scenario)
        {
            List<CrossingRun> runs = await Measure(scenario, Sessions, retryHarnessFailures: true);
            Assert.That(runs.Where(run => run.Avatar != null), Is.Not.Empty, "the harness ran");
            TestContext.Out.WriteLine(Table(runs));
            TestContext.Out.WriteLine(VelocityTable(runs));
        }

        [Test]
        [Explicit("Characterisation, not a guard: an avatar pushed along the ground at 16 m/s from 4 m before the line (llPushObject by a script), 16 crossings; prints the speed just before and just after the line. About 15 minutes.")]
        public async Task APushedAvatar()
        {
            await Report(Pushed);
        }

        [Test]
        [Explicit("Characterisation, not a guard: an avatar that falls across the line (flown 40 m up, flight turned off, pushed at 8 m/s), 16 crossings; prints the speed just before and just after the line. About 20 minutes.")]
        public async Task AFallingAvatar()
        {
            await Report(Falling);
        }

        [Test]
        [Explicit("Characterisation, not a guard: an avatar that runs and jumps 3 m before the line and crosses in the air, 16 crossings; prints the speed just before and just after the line. About 15 minutes.")]
        public async Task AJumpingAvatar()
        {
            await Report(Jump);
        }
    }
}
