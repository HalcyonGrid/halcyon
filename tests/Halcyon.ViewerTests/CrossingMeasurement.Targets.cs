using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// What ADR 0045 targets, measured (handoff brief 63c-0, docs/crossings.md "What ADR 0045 targets, measured"): the scenarios that the guards do not drive. A stop at the border (the forward key let go
    /// before it and just past it), a turn of a vehicle at the border, and an avatar that wears scripted attachments across it. The scenarios are in <see cref="CrossingSmoothnessTargetsTests"/>; this is what they
    /// share with the guards' base: the viewer's session, the recording, the regions' lines and the interpretation of a run.
    /// </summary>
    public abstract partial class CrossingMeasurement
    {
        private static readonly uint AtFlags = (uint)(AgentManager.ControlFlags.AGENT_CONTROL_AT_POS | AgentManager.ControlFlags.AGENT_CONTROL_FAST_AT);
        private static readonly uint TurnFlag = (uint)AgentManager.ControlFlags.AGENT_CONTROL_YAW_POS;

        /// <summary>
        /// Waits until the machine is quiet (the one-minute load average under 4, the brief's bar for a timing run), at most <c>HALCYON_CROSSING_QUIET_WAIT_MINUTES</c> (default 20), and returns the load it found: a measurement
        /// that starts on a busy machine says so in its load column, and does not stop.
        /// </summary>
        internal static async Task<double> WaitForQuietMachine()
        {
            int minutes = int.TryParse(Environment.GetEnvironmentVariable("HALCYON_CROSSING_QUIET_WAIT_MINUTES"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int m) && m >= 0 ? m : 20;
            DateTime deadline = DateTime.UtcNow.AddMinutes(minutes);
            double load = LoadNow();
            while (!double.IsNaN(load) && load >= 4.0 && DateTime.UtcNow < deadline)
            {
                await Task.Delay(10_000);
                load = LoadNow();
            }
            return load;
        }

        /// <summary>The one-way delays to run, from <c>HALCYON_CROSSING_LATENCY_MS</c> (a comma list), or the fallback.</summary>
        internal static double[] LatenciesFromEnvironment(string fallback)
        {
            string text = Environment.GetEnvironmentVariable("HALCYON_CROSSING_LATENCY_MS");
            return (string.IsNullOrEmpty(text) ? fallback : text).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(t => double.Parse(t, CultureInfo.InvariantCulture)).ToArray();
        }

        /// <summary>Crossings per cell and direction of the characterisations: <c>HALCYON_CROSSING_LATENCY_REPETITIONS</c> (the latency characterisation's own variable), 3 by default.</summary>
        internal static int CharacterisationRepetitions
        {
            get
            {
                return int.TryParse(Environment.GetEnvironmentVariable("HALCYON_CROSSING_LATENCY_REPETITIONS"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int r) && r > 0 ? r : 3;
            }
        }

        private string RegionLetter(string name)
        {
            return name == m_nameA ? "A" : name == m_nameB ? "B" : name;
        }

        // ---------------------------------------------------------------------------------------------------------------------------------------------------------------
        // Scenarios
        // ---------------------------------------------------------------------------------------------------------------------------------------------------------------

        /// <summary>Where a stop is let go: in open air 15 m before the border, at the border when the viewer's own view has the body 1 m past it, or timed to the crossing (see <see cref="StopScenario"/>).</summary>
        internal enum StopPlacement { OpenAir, AtTheBorder, TimedToTheCrossing }

        /// <summary>
        /// A stop: a flier (15.36 m/s) or a walker (3.84 m/s) lets go of the forward key (a) in open air, 15 m before the border, (b) at the border, when the viewer's own view has the body 1 m past it, or (c) timed to the crossing: the
        /// control is meant to reach the region the body is leaving just after the crossing began, which is the longest time the controls can be lost for. The viewer sees the body a one-way delay late and its control takes another to get
        /// there, so (c) lets go when the viewer's view is twice the body's speed times the delay before the border, plus the 30 ms that the leaving region takes to hand the avatar over. The harness sends every 25 ms while it moves and
        /// every 50 ms after the release, so that the release is placed within a few centimetres of where it is meant to be (a flier covers 0.4 m in 25 ms) and the first update after it is not late by the harness's own pace.
        /// </summary>
        internal Scenario StopScenario(bool fly, StopPlacement placement)
        {
            double speed = fly ? 15.36 : 3.84;
            double beyond = placement == StopPlacement.OpenAir ? -15.0 : placement == StopPlacement.AtTheBorder ? 1.0 : -2.0 * speed * m_latency.OneWayMilliseconds / 1000.0 + speed * 0.03;
            return new Scenario
            {
                Name = (fly ? "fly" : "walk") + " stop " + (placement == StopPlacement.OpenAir ? "in open air" : placement == StopPlacement.AtTheBorder ? "at the border" : "timed to the crossing"),
                Fly = fly, Stop = true, Approach = fly ? 60 : 30, Lane = 122, Height = 27, Beyond = beyond, Floor = fly ? 24.0 : 23.0,
                MoveCadence = 25, ReleaseCadence = 50,
            };
        }

        /// <summary>
        /// A vehicle at <paramref name="speed"/> whose script turns left for 0.6 s when its driver's rotate-left key goes down (crossing-vehicle.lsl with <c>STEERABLE</c>). It starts further back than the guards' vehicles
        /// so that it is at speed when the command comes, 5 s of its speed plus 10 m before the border.
        /// </summary>
        internal static Scenario SteerableVehicle(double speed, bool atBorder)
        {
            Scenario scenario = VehicleAt(speed);
            scenario.Name = "vehicle " + speed.ToString("0", CultureInfo.InvariantCulture) + " m/s turn " + (atBorder ? "at the border" : "in open air");
            scenario.Steerable = true;
            scenario.Approach = speed * 5.0 + 10.0;
            scenario.Beyond = Math.Max(20, speed * 1.5);
            return scenario;
        }

        /// <summary>The viewer's walk across the border with scripted attachments on (the scenario of the arrival's <c>attachments</c> phase and the scripts' start).</summary>
        internal static readonly Scenario WalkWithAttachments = new Scenario { Name = "walk with attachments", Attachments = true, Approach = 20, Height = 27, Beyond = 14 };

        /// <summary>
        /// The control for the turn, sent by the harness while it drives: when the vehicle (by the viewer's own extrapolation) is <paramref name="atBorder"/> at the border, or a distance before it that lets the one-second window finish in
        /// open air (1.6 s of the speed, plus the round trip, plus 8 m), the rotate-left key goes down and is held for a second, sent every 50 ms (a viewer repeats an unchanged state at least once a second, and a script's control event
        /// comes at the change).
        /// </summary>
        internal Func<Scenario, bool, Func<Recorder, CrossingRun, Task>> TurnAt(bool atBorder)
        {
            return (scenario, east) => async (recorder, run) =>
            {
                double yaw = east ? 0.0 : Math.PI;
                double back = atBorder ? 0.0 : scenario.Speed * (1.6 + 2.0 * m_latency.OneWayMilliseconds / 1000.0) + 8.0;
                double trigger = east ? Border - back : Border + back;
                double began = recorder.Now;
                CrossingSample last = default;
                double x = double.NaN, y = double.NaN;
                while (recorder.Now - began < 40)
                {
                    last = recorder.LastVehicle;
                    if (last.Region != null)
                    {
                        double age = recorder.Now - last.T;
                        x = last.X + last.Vx * age;
                        y = last.Y + last.Vy * age;
                        if (east ? x >= trigger : x <= trigger)
                            break;
                    }
                    await Task.Delay(10);
                }

                Assert.That(double.IsNaN(x), Is.False, "the vehicle was never seen");
                run.DecisionT = recorder.Now;
                run.DecisionUnixMilliseconds = recorder.UnixMillisecondsAt(run.DecisionT);
                run.DecisionX = x;
                run.DecisionY = y;
                double held = recorder.Now;
                while (recorder.Now - held < 1.0)
                {
                    recorder.Send(false, false, false, yaw, false, turnLeft: true);
                    await Task.Delay(50);
                }
                recorder.Send(false, false, false, yaw, false, turnLeft: false);
                // The one-second window, the round trip of the delay and a little more, so that the track shows what the turn came to.
                await Task.Delay(TimeSpan.FromSeconds(1.0 + 2.0 * m_latency.OneWayMilliseconds / 1000.0 + 1.5));
            };
        }

        // ---------------------------------------------------------------------------------------------------------------------------------------------------------------
        // What a run came to
        // ---------------------------------------------------------------------------------------------------------------------------------------------------------------

        private string Interpret(Scenario scenario, bool east, CrossingRun run)
        {
            if (scenario.Stop)
                return InterpretStop(east, run);
            if (scenario.Steerable)
                return InterpretTurn(east, run);
            if (scenario.Attachments)
                return InterpretAttachments(east, run);
            return "";
        }

        /// <summary>The first line of the regions that has the controls changed to what the harness sent, at or after the decision: the region that applied it and when (Unix ms); null when none did.</summary>
        private (string Region, long UnixMilliseconds)? FirstApplied(CrossingRun run, Func<uint, bool> isTheChange)
        {
            if (double.IsNaN(run.DecisionUnixMilliseconds))
                return null;
            (string Region, uint Flags, long UnixMilliseconds)[] hits = run.ControlApplies.Where(c => c.UnixMilliseconds >= run.DecisionUnixMilliseconds - 1 && isTheChange(c.Flags)).OrderBy(c => c.UnixMilliseconds).ToArray();
            return hits.Length == 0 ? ((string, long)?)null : (hits[0].Region, hits[0].UnixMilliseconds);
        }

        private string InterpretStop(bool east, CrossingRun run)
        {
            if (run.AvatarSeries.Length == 0 || double.IsNaN(run.DecisionX))
                return "stop: no track or no release";

            // A crossing the leaving region refused or rolled back is not a stop at the border: the avatar was put back inside (two seconds of its velocity back, 7.7 m for a walker) and the rest position says nothing about the overshoot.
            (string Region, string Kind, string Outcome, string Reason, double Milliseconds)[] refused = run.Ends.Where(e => e.Kind.StartsWith("avatar", StringComparison.Ordinal) && e.Outcome != "completed").ToArray();
            if (refused.Length > 0)
            {
                run.Outcome = "refused: " + refused[0].Outcome + " (" + refused[0].Reason + ")";
                return "stop: the crossing was " + refused[0].Outcome + " by " + RegionLetter(refused[0].Region) + " (" + refused[0].Reason + ") after " + F(refused[0].Milliseconds, "0.0") + " ms";
            }

            CrossingSample rest = run.AvatarSeries[^1];
            run.RestX = rest.X;
            run.Overshoot = (rest.X - run.DecisionX) * (east ? 1.0 : -1.0);
            (string Region, long UnixMilliseconds)? applied = FirstApplied(run, flags => (flags & AtFlags) == 0);
            if (applied.HasValue)
            {
                run.Blackout = applied.Value.UnixMilliseconds - (run.DecisionUnixMilliseconds + run.LatencyMilliseconds);
                run.AppliedBy = RegionLetter(applied.Value.Region);
            }

            return string.Format(CultureInfo.InvariantCulture,
                "stop: released by the viewer at x {0:0.00} ({1:+0.00;-0.00} m from the border along its travel), at rest at x {2:0.00}: overshoot {3:0.00} m; the region that applied the change: {4}, {5} ms after the one-way delay of {6:0} ms",
                run.DecisionX, (run.DecisionX - Border) * (east ? 1.0 : -1.0), run.RestX, run.Overshoot, applied.HasValue ? RegionLetter(applied.Value.Region) : "none logged", F(run.Blackout, "0"), run.LatencyMilliseconds);
        }

        private static double HeadingDegrees(CrossingSample s) { return Math.Atan2(s.Vy, s.Vx) * 180.0 / Math.PI; }

        private static double WrapDegrees(double d)
        {
            while (d > 180.0) d -= 360.0;
            while (d < -180.0) d += 360.0;
            return d;
        }

        private string InterpretTurn(bool east, CrossingRun run)
        {
            CrossingSample[] series = run.VehicleSeries;
            if (series.Length == 0 || double.IsNaN(run.DecisionT))
                return "turn: no track or no command";

            double t0 = run.DecisionT, window = 1.0 + 2.0 * run.LatencyMilliseconds / 1000.0;
            CrossingSample[] before = series.Where(s => s.T <= t0).ToArray();
            if (before.Length == 0)
                return "turn: the vehicle had no update before the command";
            CrossingSample b = before[^1];
            run.HeadingBefore = HeadingDegrees(b);

            double t1 = t0 + window;
            CrossingSample[] upTo = series.Where(s => s.T <= t1).ToArray();
            CrossingSample a = upTo[^1];
            double age = t1 - a.T;
            double x1 = a.X + a.Vx * age, y1 = a.Y + a.Vy * age;
            run.HeadingChange = WrapDegrees(HeadingDegrees(a) - run.HeadingBefore);
            double ux = Math.Cos(run.HeadingBefore * Math.PI / 180.0), uy = Math.Sin(run.HeadingBefore * Math.PI / 180.0);
            run.Lateral = ux * (y1 - run.DecisionY) - uy * (x1 - run.DecisionX);
            // The settled heading: the vehicle's heading one second after the window, while it still drives (its last update is of a vehicle that has died and slowed).
            CrossingSample[] settled = series.Where(s => s.T <= t1 + 1.0).ToArray();
            run.HeadingChangeFinal = WrapDegrees(HeadingDegrees(settled[^1]) - run.HeadingBefore);

            (string Region, long UnixMilliseconds)? applied = FirstApplied(run, flags => (flags & TurnFlag) != 0);
            if (applied.HasValue)
            {
                run.Blackout = applied.Value.UnixMilliseconds - (run.DecisionUnixMilliseconds + run.LatencyMilliseconds);
                run.AppliedBy = RegionLetter(applied.Value.Region);
            }

            return string.Format(CultureInfo.InvariantCulture,
                "turn: command at x {0:0.0}, y {1:0.0} heading {2:0.0}; {3:0.00} s later heading {4:+0.0;-0.0} degrees, {5:+0.00;-0.00} m to the left; at the end {6:+0.0;-0.0} degrees; the region that applied the key: {7}, {8} ms after the one-way delay of {9:0} ms; the vehicle's updates in the window: {10}",
                run.DecisionX, run.DecisionY, run.HeadingBefore, window, run.HeadingChange, run.Lateral, run.HeadingChangeFinal, applied.HasValue ? RegionLetter(applied.Value.Region) : "none logged", F(run.Blackout, "0"), run.LatencyMilliseconds,
                upTo.Count(s => s.T > t0));
        }

        private static readonly Regex ScriptLine = new Regex(@"\[CROSSING\]: (?<id>[0-9a-f-]{36}) script running (?<ms>[0-9.]+) ms after its start was requested", RegexOptions.Compiled);

        private string InterpretAttachments(bool east, CrossingRun run)
        {
            // The scripts of the avatar's attachments that the region it entered started, after the viewer arrived there: the lines that follow the avatar's `viewer_arrival` in that region's log.
            ChildProcess arrived = east ? m_regionB : m_regionA;
            int from = east ? run.LogMarks.B : run.LogMarks.A;
            string output = arrived.Output();
            string[] lines = output.Substring(Math.Min(from, output.Length)).Split('\n');
            string agent = run.Subjects.Length > 0 ? run.Subjects[0].ToString() : "?";
            int arrival = Array.FindIndex(lines, l => l.Contains(agent, StringComparison.Ordinal) && l.Contains("phase viewer_arrival", StringComparison.Ordinal));
            if (arrival < 0)
                return "attachments: the arrival is not in the region's log";

            for (int i = arrival + 1; i < lines.Length; i++)
            {
                Match m = ScriptLine.Match(lines[i]);
                if (m.Success)
                    run.ScriptStarts.Add(double.Parse(m.Groups["ms"].Value, CultureInfo.InvariantCulture));
            }

            // How many attachments the avatar brought (the region's own line) and what the scripts' loader refused or failed at, so that a count of scripts that is lower than the scripted attachments says why.
            string rezzing = lines.FirstOrDefault(l => l.Contains("Rezzing", StringComparison.Ordinal) && l.Contains(agent, StringComparison.Ordinal));
            Match brought = rezzing == null ? Match.Empty : Regex.Match(rezzing, @"Rezzing (?<n>\d+) attachments");
            int problems = lines.Skip(arrival + 1).Count(l => l.Contains("[Phlox]", StringComparison.Ordinal) && (l.Contains("Refusing", StringComparison.Ordinal) || l.Contains("Error", StringComparison.Ordinal) || l.Contains("Unable", StringComparison.Ordinal)));
            run.AttachmentsBrought = brought.Success ? int.Parse(brought.Groups["n"].Value, CultureInfo.InvariantCulture) : -1;

            double attachments = run.PhaseMilliseconds("attachments");
            double[] starts = run.ScriptStarts.ToArray();
            return string.Format(CultureInfo.InvariantCulture, "attachments: {4} came with the avatar and the arrival rezzed them in {0} ms; {5} script loader refusals or errors; {1} scripts started after it, each {2} ms after its start was requested (the last {3} ms after the root began to rez)",
                F(attachments, "0.0"), starts.Length, starts.Length == 0 ? "-" : string.Join(", ", starts.Select(s => s.ToString("0", CultureInfo.InvariantCulture))), starts.Length == 0 ? "-" : F(attachments + starts.Max(), "0"), run.AttachmentsBrought, problems);
        }

        // ---------------------------------------------------------------------------------------------------------------------------------------------------------------
        // The tables
        // ---------------------------------------------------------------------------------------------------------------------------------------------------------------

        private static string Row(params object[] cells)
        {
            return "| " + string.Join(" | ", cells.Select(c => Convert.ToString(c, CultureInfo.InvariantCulture))) + " |";
        }

        private static string Loads(IEnumerable<CrossingRun> runs)
        {
            double[] loads = runs.Select(r => r.Load).Where(l => !double.IsNaN(l)).ToArray();
            return loads.Length == 0 ? "-" : F(loads.Min(), "0.0") + " to " + F(loads.Max(), "0.0");
        }

        private static (double Min, double Median, double Max) Of(IEnumerable<CrossingRun> runs, Func<CrossingRun, double> selector)
        {
            return CrossingAnalysis.Spread(runs.Select(selector).Where(v => !double.IsNaN(v)));
        }

        private static bool Counts(CrossingRun r)
        {
            return r.Outcome == "crossed" || r.Outcome == "stopped before the border" || r.Outcome == "clean";
        }

        /// <summary>The stop at the border: per cell, then the extra overshoot of the stop at the border over the same stop in open air.</summary>
        internal static string StopTable(IEnumerable<CrossingRun> runs)
        {
            CrossingRun[] all = runs.ToArray();
            StringBuilder text = new StringBuilder();
            text.AppendLine("| scenario | direction | runs | outcomes | released at (m from the border, along the travel) | overshoot m | controls blackout ms | applied by | load |");
            text.AppendLine("| --- | --- | --- | --- | --- | --- | --- | --- | --- |");
            foreach (IGrouping<(string, bool), CrossingRun> group in all.GroupBy(r => (r.Scenario, r.East)))
            {
                CrossingRun[] g = group.ToArray();
                CrossingRun[] valid = g.Where(Counts).ToArray();
                text.AppendLine(Row(group.Key.Item1, group.Key.Item2 ? "A to B" : "B to A", g.Length, string.Join(", ", g.GroupBy(r => r.Outcome).Select(o => o.Count() + " " + o.Key)),
                    Cell(CrossingAnalysis.Spread(valid.Where(r => !double.IsNaN(r.DecisionX)).Select(r => (r.DecisionX - Border) * (r.East ? 1.0 : -1.0)))),
                    Cell(Of(valid, r => r.Overshoot)), Cell(Of(valid, r => r.Blackout), "0"), string.Join(" ", valid.Select(r => r.AppliedBy).Where(a => a.Length > 0).GroupBy(a => a).Select(a => a.Count() + "x" + a.Key)), Loads(g)));
            }

            text.AppendLine();
            text.AppendLine("The extra overshoot: the median overshoot of a stop at the border (b: the viewer's view has the body 1 m past the line) or timed to the crossing (c: the control meant to reach the old region just after the crossing began) minus that of the same stop in open air (both directions together), and the controls blackout of each (the ADR's \"controls blackout\": from the viewer's change to the region applying it, minus the one-way delay).");
            text.AppendLine();
            text.AppendLine("| body | one-way ms | open air: overshoot m (median) | (b) at the border: overshoot m | (b) extra overshoot m | (c) timed: overshoot m | (c) extra overshoot m | blackout in open air ms (median) | (b) blackout ms | (c) blackout ms | stops that crossed (b / c) | load |");
            text.AppendLine("| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |");
            foreach (IGrouping<(string, double), CrossingRun> cell in all.GroupBy(r => (r.Scenario.Split(' ')[0], r.LatencyMilliseconds)))
            {
                CrossingRun[] open = cell.Where(r => r.Scenario.Contains("in open air", StringComparison.Ordinal) && Counts(r)).ToArray();
                CrossingRun[] border = cell.Where(r => r.Scenario.Contains("at the border", StringComparison.Ordinal) && Counts(r)).ToArray();
                CrossingRun[] timed = cell.Where(r => r.Scenario.Contains("timed to the crossing", StringComparison.Ordinal) && Counts(r)).ToArray();
                double o = Of(open, r => r.Overshoot).Median, b = Of(border, r => r.Overshoot).Median, t = Of(timed, r => r.Overshoot).Median;
                text.AppendLine(Row(cell.Key.Item1, F(cell.Key.Item2, "0"), F(o), F(b), double.IsNaN(o) || double.IsNaN(b) ? "-" : F(b - o, "+0.00;-0.00"), F(t), double.IsNaN(o) || double.IsNaN(t) ? "-" : F(t - o, "+0.00;-0.00"),
                    F(Of(open, r => r.Blackout).Median, "0"), F(Of(border, r => r.Blackout).Median, "0"), F(Of(timed, r => r.Blackout).Median, "0"),
                    border.Count(r => r.Outcome == "crossed") + " of " + cell.Count(r => r.Scenario.Contains("at the border", StringComparison.Ordinal)) + " / " + timed.Count(r => r.Outcome == "crossed") + " of " + cell.Count(r => r.Scenario.Contains("timed to the crossing", StringComparison.Ordinal)), Loads(cell)));
            }
            return text.ToString();
        }

        /// <summary>The turn at the border: per cell, and the difference between the turn at the border and the same turn in open air.</summary>
        internal static string TurnTable(IEnumerable<CrossingRun> runs)
        {
            CrossingRun[] all = runs.ToArray();
            StringBuilder text = new StringBuilder();
            text.AppendLine("| scenario | direction | runs | outcomes | heading change at 1 s degrees | sideways offset at 1 s m | heading change at the end degrees | controls blackout ms | applied by | load |");
            text.AppendLine("| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |");
            foreach (IGrouping<(string, bool), CrossingRun> group in all.GroupBy(r => (r.Scenario, r.East)))
            {
                CrossingRun[] g = group.ToArray();
                CrossingRun[] valid = g.Where(r => r.Avatar != null).ToArray();
                text.AppendLine(Row(group.Key.Item1, group.Key.Item2 ? "A to B" : "B to A", g.Length, string.Join(", ", g.GroupBy(r => r.Outcome).Select(o => o.Count() + " " + o.Key)),
                    Cell(Of(valid, r => r.HeadingChange), "0.0"), Cell(Of(valid, r => r.Lateral)), Cell(Of(valid, r => r.HeadingChangeFinal), "0.0"), Cell(Of(valid, r => r.Blackout), "0"),
                    string.Join(" ", valid.Select(r => r.AppliedBy).Where(a => a.Length > 0).GroupBy(a => a).Select(a => a.Count() + "x" + a.Key)), Loads(g)));
            }

            text.AppendLine();
            text.AppendLine("The turn at the border against the same turn in open air (medians, both directions together; the errors are the border's minus the open air's: the ADR's target is within 2 degrees and 1 m).");
            text.AppendLine();
            text.AppendLine("| vehicle | one-way ms | open air: heading change degrees | at the border: heading change degrees | heading error degrees | open air: offset m | at the border: offset m | offset error m | turns that happened (open air / border) | load |");
            text.AppendLine("| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |");
            foreach (IGrouping<(string, double), CrossingRun> cell in all.GroupBy(r => (string.Join(" ", r.Scenario.Split(' ').Take(3)), r.LatencyMilliseconds)))
            {
                CrossingRun[] open = cell.Where(r => r.Scenario.Contains("in open air", StringComparison.Ordinal) && r.Avatar != null).ToArray();
                CrossingRun[] border = cell.Where(r => r.Scenario.Contains("at the border", StringComparison.Ordinal) && r.Avatar != null).ToArray();
                double oh = Of(open, r => r.HeadingChange).Median, bh = Of(border, r => r.HeadingChange).Median, ol = Of(open, r => r.Lateral).Median, bl = Of(border, r => r.Lateral).Median;
                text.AppendLine(Row(cell.Key.Item1, F(cell.Key.Item2, "0"), F(oh, "0.0"), F(bh, "0.0"), double.IsNaN(oh) || double.IsNaN(bh) ? "-" : F(bh - oh, "+0.0;-0.0"), F(ol), F(bl), double.IsNaN(ol) || double.IsNaN(bl) ? "-" : F(bl - ol, "+0.00;-0.00"),
                    open.Count(r => Math.Abs(r.HeadingChange) > 5) + " of " + open.Length + " / " + border.Count(r => Math.Abs(r.HeadingChange) > 5) + " of " + border.Length, Loads(cell)));
            }
            return text.ToString();
        }

        /// <summary>The arrival of an avatar with scripted attachments: the phase and each script's start, per crossing in order.</summary>
        internal static string AttachmentsTable(IEnumerable<CrossingRun> runs)
        {
            StringBuilder text = new StringBuilder();
            text.AppendLine("| crossing | direction | outcome | attachments that came | attachments phase ms | scripts started | script start ms (min / median / max after its request) | root to the last script running ms (the phase plus the longest start) | load |");
            text.AppendLine("| --- | --- | --- | --- | --- | --- | --- | --- | --- |");
            int n = 0;
            foreach (CrossingRun r in runs)
            {
                n++;
                double attachments = r.PhaseMilliseconds("attachments");
                text.AppendLine(Row(n + " (repetition " + r.Repetition + ")", r.East ? "A to B" : "B to A", r.Outcome, r.AttachmentsBrought, F(attachments, "0.0"), r.ScriptStarts.Count, Cell(CrossingAnalysis.Spread(r.ScriptStarts), "0"), r.ScriptStarts.Count == 0 ? "-" : F(attachments + r.ScriptStarts.Max(), "0"), F(r.Load, "0.0")));
            }
            return text.ToString();
        }

        // ---------------------------------------------------------------------------------------------------------------------------------------------------------------
        // An avatar that wears attachments with scripts in them
        // ---------------------------------------------------------------------------------------------------------------------------------------------------------------

        private static readonly AttachmentPoint[] AttachmentPoints =
        {
            AttachmentPoint.Chest, AttachmentPoint.Skull, AttachmentPoint.LeftShoulder, AttachmentPoint.RightShoulder, AttachmentPoint.LeftHand,
            AttachmentPoint.RightHand, AttachmentPoint.LeftFoot, AttachmentPoint.RightFoot, AttachmentPoint.Pelvis, AttachmentPoint.Stomach,
            AttachmentPoint.Nose, AttachmentPoint.Chin, AttachmentPoint.LeftEar, AttachmentPoint.RightEar, AttachmentPoint.Spine,
        };

        private static string AttachmentScript(int number)
        {
            // Distinct text per script (a distinct asset each), and what a worn script does: it listens, holds a timer and a little state.
            return "// worn script " + number + " of the crossing measurement (handoff brief 63c-0)\n" +
                "integer count = " + number + ";\nstring last = \"\";\n" +
                "default\n{\n    state_entry()\n    {\n        llListen(" + (100 + number) + ", \"\", NULL_KEY, \"\");\n        llSetTimerEvent(20.0);\n        llSay(0, \"ready\");\n    }\n" +
                "    listen(integer channel, string name, key id, string message)\n    {\n        last = message;\n        count += 1;\n    }\n" +
                "    timer()\n    {\n        count += llStringLength(last);\n        llSetTimerEvent(20.0);\n    }\n}\n";
        }

        /// <summary>
        /// Makes the avatar wear <paramref name="count"/> attachments, <paramref name="scripted"/> of them with a script, as a resident does: a box rezzed, a script saved into it through the capability a viewer's editor uses,
        /// and the box attached from the world (which stores it as an inventory item and an asset). It is done in the session that then crosses: what a login restores of attachments worn in a session is one of them only
        /// (found while building this), so a session of its own per crossing wears them itself. Every script is a new asset, so each is compiled for the first time in the region it crosses to.
        /// </summary>
        internal async Task WearAttachments(GodRezObjectTests.Visitor visitor, int count, int scripted)
        {
            GridClient client = visitor.Viewer.Client;
            HashSet<UUID> known = new HashSet<UUID>();
            for (int i = 0; i < count; i++)
            {
                Primitive box = await RezOneBox(visitor, known);
                if (i < scripted)
                {
                    await GodRezObjectTests.InstallScriptInto(visitor, box, AttachmentScript(i));
                    await Task.Delay(1500);   // the script is running before it is attached
                }

                Simulator sim = client.Network.CurrentSim;
                // The 0x80 bit of the attachment point is the viewer's "add" (append mode).
                client.Objects.AttachObject(sim, box.LocalID, (AttachmentPoint)((byte)AttachmentPoints[i % AttachmentPoints.Length] | 0x80), Quaternion.Identity);
                await LoginTests.WaitFor(() => sim.ObjectsPrimitives.Values.Count(p => p.ParentID == client.Self.LocalID) >= i + 1, "attachment " + (i + 1) + " to be worn", 40);
                await Task.Delay(500);
            }

            await Task.Delay(2000);
        }

        private static async Task<Primitive> RezOneBox(GodRezObjectTests.Visitor visitor, HashSet<UUID> known)
        {
            Primitive found = null;
            EventHandler<PrimEventArgs> handler = (s, e) =>
            {
                lock (known)
                {
                    if (found == null && e.Prim.ParentID == 0 && !known.Contains(e.Prim.ID) && (e.Prim.OwnerID == visitor.Account.Id || (e.Prim.Flags & PrimFlags.ObjectYouOwner) != 0))
                        found = e.Prim;
                }
            };
            visitor.Viewer.Client.Objects.ObjectUpdate += handler;
            try
            {
                Simulator sim = visitor.Viewer.Client.Network.CurrentSim;
                Vector3 position = visitor.Viewer.Client.Self.SimPosition + new Vector3(0, 0, 2);
                visitor.Viewer.Client.Objects.AddPrim(sim, RegionTests.Box(), UUID.Zero, position, new Vector3(0.3f, 0.3f, 0.3f), Quaternion.Identity);
                await LoginTests.WaitFor(() => { lock (known) return found != null; }, "the rezzed box to be sent to the viewer");
                lock (known)
                {
                    known.Add(found.ID);
                    return found;
                }
            }
            finally
            {
                visitor.Viewer.Client.Objects.ObjectUpdate -= handler;
            }
        }
    }
}
