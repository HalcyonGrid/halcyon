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
using NUnit.Framework.Constraints;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// A rider on the seed world's ride platform across the border (the fixture is <see cref="CrossingPlatformTests"/>, the platform is <c>tools/Halcyon.SeedBuilder/RidePlatform.cs</c> and its script
    /// <c>deploy/compose/seed/scripts/ride-platform.lsl</c>, docs/crossings.md "Riding a platform across a border"). One session logs a viewer in to region A, seated on the platform, standing on it or beside it, starts the platform,
    /// and records the whole round trip: the border is crossed east and, a minute later, west. A crossing is the first of a session of its own in the other fixtures (the harness's client does not always send the new region its
    /// CompleteAgentMovement after the second or third crossing of one session); here the west crossing is the second of the session, and a run that comes out "disconnected" or "never sent an update" on it says so.
    /// <para>What is recorded: the platform's series and the avatar's, as the other fixtures record them (<see cref="Recorder"/>), and <b>every message the rider's viewer gets</b> about them (<see cref="CrossingWire"/>), written for each
    /// crossing from a second before the border to three after it to <c>artifacts/crossing/&lt;time&gt;/&lt;fixture&gt;/messages/</c>. From the regions' debug lines: when the platform's script stopped in the region it left, when it was running in the region
    /// entered, and when its first timer event and its first <c>llMoveToTarget</c> there came.</para>
    /// </summary>
    public abstract partial class CrossingMeasurement
    {
        /// <summary>How the rider is on the platform.</summary>
        internal enum PlatformRide { Seated, Standing, Alone, Moving }

        /// <summary>
        /// How a rider moves on the deck during the crossing (<see cref="PlatformRide.Moving"/>): its keys held from 0.6 s before the platform reaches the border for <see cref="HeldSeconds"/> (a walk or a run, no jump), facing
        /// <paramref name="Yaw"/> radians (0 is east, towards the line on the east crossing, and the platform's way), or <paramref name="WalkOff"/>: on the default 2 m deck, walking north off its edge.
        /// </summary>
        internal sealed record RiderMotion(string Name, double Yaw, bool Run, bool WalkOff)
        {
            public double HeldSeconds { get { return WalkOff ? 2.5 : Run ? 0.6 : 0.8; } }   // the walk-off keeps walking: 1 m of deck, then the far side

            public static readonly RiderMotion[] All =
            {
                new RiderMotion("walk-towards", 0.0, false, false), new RiderMotion("walk-away", Math.PI, false, false), new RiderMotion("walk-along", Math.PI / 2, false, false),
                new RiderMotion("run-towards", 0.0, true, false), new RiderMotion("run-away", Math.PI, true, false), new RiderMotion("run-along", Math.PI / 2, true, false),
                new RiderMotion("walk-off", Math.PI / 2, false, true),
            };

            public static RiderMotion Named(string name) { return All.Single(m => m.Name == name); }
        }

        private const int PlatformChannel = 7062;

        /// <summary>The height of the middle of a standing avatar over what it stands on, m (its centre: 0.88 m for the default shape).</summary>
        private const double StandingHeight = 0.88;

        /// <summary>The height of the middle of a rider standing on the deck: the deck's centre at 25.2 m (<see cref="RezPlatform"/>), half its 0.4 m thickness, and <see cref="StandingHeight"/>.</summary>
        private const double OnTheDeckZ = 25.2 + 0.2 + StandingHeight;
        /// <summary>The platform's lane (the frame's Y). The west side of region A has the beach: at the lane 80 the ground is 24.75 m and slopes, and a standing rider teleported 2.75 m over it stayed in the air where it arrived, with no update for 25 s (on the lane 100, beyond the beach's 95 m, the ground is the level 25 m and the rider lands on the deck as it does on every other side). The cause is a known limit of the region's physics (a still avatar's hold on a slope keeps the ground of its last move: ADR physics/0008, note of 2026-12-18, left for the avatar rebuild of 10.2); the west keeps the lane 100.</summary>
        private double PlatformLane { get { return Frame == CrossingFrame.West ? 100.0 : 80.0; } }
        private const double PlatformHomeX = 226.0;   // the harness's own platform: 24 m south of the seed world's (see RezPlatform)

        private static readonly Regex StoppedLine = new Regex(@"\[CROSSING\]: [0-9a-f-]{36} object scripts stopped for the crossing at (?<at>[0-9]+)", RegexOptions.Compiled);
        private static readonly Regex RunningLine = new Regex(@"\[CROSSING\]: [0-9a-f-]{36} script running [0-9.]+ ms after its start was requested \(at (?<at>[0-9]+)\)", RegexOptions.Compiled);
        private static readonly Regex FirstTimerLine = new Regex(@"\[CROSSING\]: [0-9a-f-]{36} first timer event after the crossing at (?<at>[0-9]+)", RegexOptions.Compiled);
        private static readonly Regex FirstMoveLine = new Regex(@"\[CROSSING\]: [0-9a-f-]{36} first llMoveToTarget after the crossing at (?<at>[0-9]+)", RegexOptions.Compiled);

        /// <summary>What a crossing of the platform came to beyond the table's columns.</summary>
        internal sealed record PlatformStats(double CruiseSpeed, double MinSpeedInWindow, double SecondsBelowThreeQuarters, double LastOldSpeed, double FirstNewSpeed,
            double StoppedToRunningMs, double StoppedToTimerMs, double StoppedToMoveMs, string Rider);

        private readonly Dictionary<CrossingRun, PlatformStats> m_platformStats = new Dictionary<CrossingRun, PlatformStats>();

        /// <summary>What a standing rider's own track says of a crossing: where it is on the deck against where it stood (<see cref="RiderOnDeck"/>), and its own pop, dip and order of updates (<see cref="CrossingAnalysis"/> of its track; null when it was told nothing).</summary>
        internal sealed record StandingStats(RiderOnDeck OnTheDeck, CrossingAnalysis Rider, (double X, double Y) Control = default, double WalkError = double.NaN);

        private readonly Dictionary<CrossingRun, StandingStats> m_standing = new Dictionary<CrossingRun, StandingStats>();

        /// <summary>
        /// The platform ride, <paramref name="repetitions"/> sessions of it (<c>HALCYON_CROSSING_LATENCY_REPETITIONS</c>, 3), each giving an east and a west crossing. Waits for a quiet machine before each session and retries one
        /// the harness could not make once, saying so.
        /// </summary>
        internal async Task<List<CrossingRun>> MeasurePlatform(PlatformRide ride, int repetitions = 0, double speed = PlatformSpeed, RiderMotion motion = null)
        {
            List<CrossingRun> all = new List<CrossingRun>();
            if (repetitions <= 0)
                repetitions = CharacterisationRepetitions;

            for (int i = 1; i <= repetitions; i++)
            {
                await WaitForQuietMachine();
                CrossingRun[] pair = await RideOrFail(ride, i, speed, motion);
                if (pair.Any(r => r.Outcome.StartsWith("harness failed", StringComparison.Ordinal)))
                {
                    TestContext.Out.WriteLine(string.Join("\n", pair.Select(Line)));
                    pair = await RideOrFail(ride, i, speed, motion);
                    foreach (CrossingRun again in pair)
                        again.Notes = "retried after a session the harness could not make; " + again.Notes;
                }

                foreach (CrossingRun run in pair)
                {
                    all.Add(run);
                    lock (m_runs)
                        m_runs.Add(run);
                    TestContext.Out.WriteLine(Line(run));
                }
            }

            TestContext.Out.WriteLine(Table(all));
            TestContext.Out.WriteLine(PlatformTable(all));
            WriteArtifacts();
            return all;
        }

        /// <summary>A session that the harness could not make: what <see cref="Require"/> throws, and what <see cref="RideOrFail"/> reports as <c>harness failed</c>.</summary>
        private sealed class HarnessFailure : Exception
        {
            public HarnessFailure(string message) : base(message) { }
        }

        /// <summary>
        /// A check inside a session that may be tried again. <c>Assert.That</c> is not for it: NUnit records a failed assertion on the test's result before it throws, so a failure that the retry caught (<see cref="MeasurePlatform"/>)
        /// still ended the test <c>Failed</c> when the retry's session was clean. This throws a <see cref="HarnessFailure"/>, which only the retry and the report see.
        /// </summary>
        private static void Require<T>(T actual, IResolveConstraint constraint, string message)
        {
            ConstraintResult result = constraint.Resolve().ApplyTo(actual);
            if (!result.IsSuccess)
                throw new HarnessFailure(message + "\n  Expected: " + result.Description + "\n  But was:  " + result.ActualValue);
        }

        private async Task<CrossingRun[]> RideOrFail(PlatformRide ride, int repetition, double speed, RiderMotion motion)
        {
            try
            {
                return await RideOnce(ride, repetition, speed, motion);
            }
            catch (Exception e)
            {
                string name = ScenarioName(ride, speed, motion);
                return new[] { true, false }.Select(east => new CrossingRun { Scenario = name, East = east, Pair = PairLabel, Repetition = repetition, Outcome = "harness failed: " + e.GetType().Name, Notes = e.Message, Load = LoadNow(), LatencyMilliseconds = m_latency.OneWayMilliseconds }).ToArray();
            }
        }

        /// <summary>
        /// The visitor rezzes the platform itself, with the script of the seed world's platform (<c>ride-platform.lsl</c>) and its description, 2 m by 2 m by 0.4 m at its home on the lane y = 80. The seed world's own platform cannot be used
        /// here: its owner is the seed's test account, which the harness's grid does not have, and a region refuses an object whose owner it does not know when it crosses a border ("the object's owner is not an account the grid knows"):
        /// every crossing of it failed in 2 ms and rolled back. The lane is 24 m south of the seed platform's so that the two do not overlap.
        /// </summary>
        private async Task<LibreMetaverse.Primitive> RezPlatform(GodRezObjectTests.Visitor visitor, double speed, Vector3? scale = null)
        {
            GridClient client = visitor.Viewer.Client;
            string script = File.ReadAllText(Path.Combine(HalcyonDatabase.RepositoryRoot, "deploy", "compose", "seed", "scripts", "ride-platform.lsl"));
            const string entry = "        Idle();\n    }\n\n    on_rez";
            script = script.Replace("\r\n", "\n");
            Require(script, Does.Contain(entry), "the platform script's state_entry is not the one this fixture adds its ready line to");
            script = script.Replace(entry, "        Idle();\n        llSay(0, \"ready\");\n    }\n\n    on_rez");

            // "bye" on its channel removes the platform at the end of a session (RemovePlatform): a platform left at its home overlaps the next session's, and the rider stands on the old one.
            const string go = "        if (message == \"go\")\n        {";
            Require(script, Does.Contain(go), "the platform script's listen is not the one this fixture adds its bye command to");
            script = script.Replace(go, "        if (message == \"bye\")\n        {\n            llDie();\n        }\n        else if (message == \"go\")\n        {");

            if (Frame.Side != CrossingSide.East)
            {
                // The script travels along +x of the world; on another side it travels along the frame's +X (towards the neighbour).
                const string along = "Chase(homeGlobal + <offset, 0.0, 0.0>);";
                Require(script, Does.Contain(along), "the platform script's travel is not the line this fixture changes the direction of");
                (double dx, double dy) = Frame.ToGlobal(CrossingFrame.RegionSize + 1.0, 0.0);
                (double ox, double oy) = Frame.ToGlobal(CrossingFrame.RegionSize, 0.0);
                script = script.Replace(along, "Chase(homeGlobal + <offset * " + (dx - ox).ToString("0.0", CultureInfo.InvariantCulture) + ", offset * " + (dy - oy).ToString("0.0", CultureInfo.InvariantCulture) + ", 0.0>);");
            }

            LibreMetaverse.Primitive box = await GodRezObjectTests.RezBox(visitor.Viewer, visitor.Account);
            Simulator sim = client.Network.CurrentSim;
            client.Objects.SetScale(sim, box.LocalID, scale ?? new Vector3(2f, 2f, 0.4f), false, false);
            (double homeX, double homeY) = Frame.Local(false, PlatformHomeX, PlatformLane);
            client.Objects.SetPosition(sim, box.LocalID, new Vector3((float)homeX, (float)homeY, 25.2f));
            // <speed, travel, trips>: 30 m into region B and back, once, at the speed; far enough that the rider's place 2 s after the border (RiderOnDeck.SettleSeconds) is read while the platform still runs: 2.5 s past the border and 5 m more
            double travel = Math.Max(60.0, 30.0 + 2.5 * speed + 5.0);
            client.Objects.SetDescription(sim, box.LocalID, "<" + speed.ToString("0.0", CultureInfo.InvariantCulture) + ", " + travel.ToString("0.0", CultureInfo.InvariantCulture) + ", 1.0>");
            await Task.Delay(1000);
            await GodRezObjectTests.InstallScriptInto(visitor, box, script);   // its home is where it is when it starts
            return box;
        }

        /// <summary>The platform's speed of the characterisations of the stages before C5, and of the seated and the lone platform: its description's <c>&lt;speed, travel, trips&gt;</c> (m/s).</summary>
        internal const double PlatformSpeed = 2.0;

        /// <summary>The scenario of a platform ride: a standing rider's names its speed (the guards measure 2, 10 and 20 m/s).</summary>
        private string ScenarioName(PlatformRide ride, double speed, RiderMotion motion = null)
        {
            bool onDeck = ride == PlatformRide.Standing || ride == PlatformRide.Moving;
            return "platform " + ride.ToString().ToLowerInvariant() + (onDeck ? " " + speed.ToString("0", CultureInfo.InvariantCulture) + " m/s" : "") + (ride == PlatformRide.Moving ? " " + motion.Name : "") + m_latency.Label;
        }

        private async Task<CrossingRun[]> RideOnce(PlatformRide ride, int repetition, double speed, RiderMotion motion)
        {
            string name = ScenarioName(ride, speed, motion);
            bool onDeck = ride == PlatformRide.Standing || ride == PlatformRide.Moving;
            bool bigDeck = ride == PlatformRide.Moving && !motion.WalkOff;   // a deck 10 m by 8 m: a rider that walks and runs on it for a second stays on it
            double originX = m_blockX * 256.0, originY = 1000 * 256.0;
            CrossingRun[] runs = new[] { true, false }.Select(east => new CrossingRun { Scenario = name, East = east, Pair = PairLabel, Repetition = repetition, Load = LoadNow(), LatencyMilliseconds = m_latency.OneWayMilliseconds, LogMarks = LogMarks() }).ToArray();
            CrossingRun eastRun = runs[0], westRun = runs[1];

            // Seated: 4 m west of the platform's middle, where a rider arrives. Standing: over its middle (it falls the 1.5 m onto it). Alone: well clear of it, 6 m south.
            (double startX, double startY) = ride == PlatformRide.Seated ? Frame.Local(false, 222, PlatformLane) : onDeck ? Frame.Local(false, 221, PlatformLane) : Frame.Local(false, 232, 74);
            string start = string.Format(CultureInfo.InvariantCulture, "{0:0}&{1:0}&27", startX, startY);
            ViewerAccount account = await World.CreateReturningAccount();
            GodRezObjectTests.Visitor visitor = await GodRezObjectTests.Visitor.Enter(account, m_nameA, start, client =>
            {
                EventQueueTap.Attach(client, connectNeighbours: true);
                HoldCrossings(client);
            });

            CrossingSample[] platformSeries, avatarSeries;
            (double X, double Y) control = (double.NaN, double.NaN);
            (double T, string Region)[] avatarTimes;
            CrossingWire.Message[] messages;
            string disconnected;
            UUID platformId;
            try
            {
                GridClient client = visitor.Viewer.Client;
                Require(await EventQueueTap.WaitForSimulator(client, m_nameB), Is.Not.Null, "the viewer did not connect to " + m_nameB + "\n" + World.Logs(m_regionB));
                await Task.Delay(3000);   // the avatar has landed (on the platform, when standing)

                await ClearTheHome(visitor);   // a platform of an earlier session that was not told to go (or not heard) is told now, before this session's own is made
                LibreMetaverse.Primitive platform = await RezPlatform(visitor, speed, bigDeck ? new Vector3(10f, 8f, 0.4f) : (Vector3?)null);
                platformId = platform.ID;
                Require(PrimsNearHome(client).Where(p => p.ID != platform.ID), Is.Empty, "a platform of an earlier session is still at the home of this one, and the rider would stand on it:\n" + PrimsNearHomeText(client));
                using (Recorder recorder = new Recorder(client, originX, originY, Frame, m_latency) { KeepAvatarSamples = onDeck })
                using (CrossingWire wire = new CrossingWire(client, recorder.Arrival))
                {
                    wire.TrackPlatform(platform.ID);
                    wire.Learn(client.Network.CurrentSim, platform.LocalID, "platform");
                    wire.Learn(client.Network.CurrentSim, client.Self.LocalID, "avatar");
                    recorder.TrackVehicle(platform.ID, client.Network.CurrentSim.Handle, platform.LocalID);

                    if (ride == PlatformRide.Seated)
                    {
                        client.Self.RequestSit(platform.ID, Vector3.Zero);
                        client.Self.Sit();
                        await LoginTests.WaitFor(() => visitor.HeardStartingWith("Ride platform: a rider sat") != null, "the platform's script to see the avatar sit");
                    }
                    else
                    {
                        if (onDeck)
                        {
                            // A viewer's avatar that is teleported to a place over the deck falls the 1.5 m onto it and stands in the middle (a landmark, a map click). This fixture used to walk the avatar onto the deck from 5 m
                            // west, over the 0.4 m step; a bot that walks into a step with its key held did not always get onto it (it stood at the face of the deck, or short of it, in 2 of the 5 sessions that were watched),
                            // and a rider that never boarded was counted as a rider that was left behind (docs/crossings.md, "Why the standing rider was left behind").
                            Simulator sim = client.Network.CurrentSim;
                            (double deckX, double deckY) = Frame.Local(false, PlatformHomeX, PlatformLane);
                            Require(await client.Self.TeleportAsync(sim.Handle, new Vector3((float)deckX, (float)deckY, 27.5f)), Is.True, "the teleport onto the deck: " + client.Self.TeleportMessage);
                            double landing = recorder.Now;
                            CrossingSample at = default;
                            while (recorder.Now - landing < 8)
                            {
                                at = recorder.LastAvatar;
                                if (at.Region != null && Math.Abs(at.X - PlatformHomeX) < 0.4 && Math.Abs(at.Z - OnTheDeckZ) < 0.15 && Math.Abs(at.Vz) < 0.2)
                                    break;
                                await Task.Delay(100);
                            }

                            Require(at.Region != null && Math.Abs(at.X - PlatformHomeX) < 0.4 && Math.Abs(at.Z - OnTheDeckZ) < 0.15,
                                Is.True, "the rider is not standing on the middle of the deck after the teleport: the rider at " + F(at.X) + ", " + F(at.Y) + ", " + F(at.Z) + ", vertical speed " + F(at.Vz) + ", " + recorder.Avatar.Length + " samples, the last " + F(recorder.Now - at.T) + " s ago "
                                + "(on the deck: " + F(OnTheDeckZ) + "); prims within 4 m of the home:\n" + PrimsNearHomeText(client));
                            await Task.Delay(2500);
                            if (bigDeck)
                                control = await ControlWalk(recorder, motion);
                        }
                        await visitor.Say("go", PlatformChannel);
                    }
                    await LoginTests.WaitFor(() => visitor.HeardStartingWith("Ride platform: off at") != null, "the platform to start");

                    // Until the platform has been out to the far end (25 m into region B) and back west of 20 m before the border (a trip of 60 m each way at 2 m/s is 60 s), or two and a half minutes.
                    double began = recorder.Now, lastIdle = recorder.Now, keysOn = -1.0;
                    bool far = false, keysOver = false;
                    while (recorder.Now - began < 150)
                    {
                        CrossingSample p = recorder.LastVehicle;
                        if (p.Region != null)
                        {
                            far |= p.X > Border + 25;
                            if (far && p.X < Border - 20)
                                break;
                        }
                        if (ride == PlatformRide.Moving && !keysOver && p.Region != null && !far && (keysOn >= 0.0 || p.X >= Border - speed * KeyLeadSeconds))
                        {
                            // the rider's keys, from 0.6 s before the platform reaches the border (the first, east crossing) for the motion's time, resent every 0.1 s as a viewer's are
                            if (keysOn < 0.0)
                                keysOn = recorder.Now;
                            if (recorder.Now - keysOn < motion.HeldSeconds)
                            {
                                recorder.Send(true, false, false, motion.Yaw, motion.Run);
                                lastIdle = recorder.Now;
                            }
                            else
                            {
                                recorder.Send(false, false, false, 0.0, false);
                                keysOver = true;
                                lastIdle = recorder.Now;
                            }
                        }
                        else if (onDeck && (ride != PlatformRide.Moving || keysOver || keysOn < 0.0) && recorder.Now - lastIdle >= 1.0)
                        {
                            recorder.Send(false, false, false, 0.0, false);   // a viewer's idle AgentUpdate, standing still
                            lastIdle = recorder.Now;
                        }
                        await Task.Delay(100);
                    }
                    Require(far, Is.True, "the platform never got 25 m into " + m_nameB + "\n--- region A ---\n" + World.Logs(m_regionA) + "\n--- region B ---\n" + World.Logs(m_regionB));
                    await Task.Delay(3500);   // the three seconds after the west crossing

                    platformSeries = recorder.Vehicle;
                    avatarSeries = recorder.Avatar;
                    if (onDeck)
                        TestContext.Out.WriteLine(RiderTrack(name + " #" + repetition, platformSeries, avatarSeries));
                    avatarTimes = recorder.AvatarTimes;
                    messages = wire.Messages;
                    disconnected = recorder.DisconnectedBecause;
                }

                await Task.Delay(500);
                UUID self = client.Self.AgentID;
                foreach (CrossingRun run in runs)
                    run.Subjects = new[] { platformId, self };
                ReadServerTimings(eastRun, eastRun.LogMarks, platformId, self);   // the server's phases of both crossings of the session are on the A to B row
            }
            finally
            {
                await RemovePlatform(visitor);
                await visitor.DisposeAsync();
            }

            // The turning point: the platform's furthest sample east. Before it is the east crossing, after it the west one.
            int turn = 0;
            for (int i = 1; i < platformSeries.Length; i++)
                if (platformSeries[i].X > platformSeries[turn].X)
                    turn = i;
            double turnT = platformSeries.Length == 0 ? 0.0 : platformSeries[turn].T;

            List<(string Region, string What, long At)> timeline = ReadScriptTimeline(eastRun.LogMarks);
            string[] regionsOf = { m_nameA, m_nameB };
            for (int leg = 0; leg < 2; leg++)
            {
                bool east = leg == 0;
                CrossingRun run = runs[leg];
                string old = east ? m_nameA : m_nameB, other = east ? m_nameB : m_nameA;
                CrossingSample[] platformLeg = platformSeries.Where(s => east ? s.T <= turnT : s.T > turnT).ToArray();
                CrossingSample[] avatarLeg = avatarSeries.Where(s => east ? s.T <= turnT : s.T > turnT).ToArray();
                run.VehicleSeries = platformLeg;
                run.AvatarSeries = avatarLeg;
                run.Avatar = CrossingAnalysis.Analyse(platformLeg, east, old, other);

                (double T, string Region)[] times = avatarTimes.Where(t => east ? t.T <= turnT : t.T > turnT).ToArray();
                string rider = RiderOutcome(ride, east, run.Avatar, platformLeg, avatarLeg, times, other, motion);
                run.Outcome = disconnected != null ? "disconnected" : rider == "clean" ? "clean" : rider;
                if (disconnected != null)
                    run.Notes += "disconnected: " + disconnected + "; ";
                if (!east)
                    run.Notes += "the second crossing of the session (see the note in CrossingMeasurement.Platform.cs); ";

                if (onDeck)
                {
                    RiderOnDeck onTheDeck = RiderOnDeck.Analyse(platformLeg, avatarLeg, run.Avatar.BorderTime);
                    double error = double.NaN;
                    if (ride == PlatformRide.Moving && east && !double.IsNaN(control.X) && !double.IsNaN(onTheDeck.PlaceError))
                        error = Math.Sqrt(Math.Pow(onTheDeck.OffsetAfter.X - onTheDeck.OffsetBefore.X - control.X, 2) + Math.Pow(onTheDeck.OffsetAfter.Y - onTheDeck.OffsetBefore.Y - control.Y, 2));
                    m_standing[run] = new StandingStats(onTheDeck, avatarLeg.Length == 0 ? null : CrossingAnalysis.Analyse(avatarLeg, east, old, other), control, error);
                }

                PlatformStats stats = StatsOf(run, platformLeg, east, timeline, leg, old, other, rider);
                m_platformStats[run] = stats;
                run.Extra = DescribeStats(stats) + (m_standing.TryGetValue(run, out StandingStats standing) ? "; " + DescribeStanding(standing) : "");

                if (!double.IsNaN(run.Avatar.BorderTime))
                    WriteMessages(name, east, repetition, messages, run.Avatar.BorderTime);
            }

            return runs;
        }

        /// <summary>The prims the viewer knows in the region it is in within 4 m of the platform's home (it forgets the ones that were removed).</summary>
        private List<LibreMetaverse.Primitive> PrimsNearHome(GridClient client)
        {
            Simulator sim = client.Network.CurrentSim;
            (double homeX, double homeY) = Frame.Local(false, PlatformHomeX, PlatformLane);
            return sim.ObjectsPrimitives.Values.Where(p => p != null && Math.Abs(p.Position.X - homeX) < 4 && Math.Abs(p.Position.Y - homeY) < 4).ToList();
        }

        private string PrimsNearHomeText(GridClient client)
        {
            return string.Join("\n", PrimsNearHome(client).Select(p => "  " + p.ID + " local " + p.LocalID + " owner " + p.OwnerID + " at " + p.Position + " scale " + p.Scale + " flags " + p.Flags));
        }

        /// <summary>Tells any platform at the home to go, as the end of a session does: the start of a session finds the home clear, whatever the earlier session left (a failed attempt, a "bye" that was not heard).</summary>
        private static async Task ClearTheHome(GodRezObjectTests.Visitor visitor)
        {
            await RemovePlatform(visitor);
        }

        /// <summary>
        /// The platform is removed when its session ends, by the script's "bye" (shouted: the platform may be 100 m away, in the other region, when a session that went wrong ends). The next session's account is another one and
        /// cannot take it, and a platform left at the home is where the next rider is put: the two overlap, and the rider that "stays where it stood" is standing on the old one.
        /// </summary>
        private static async Task RemovePlatform(GodRezObjectTests.Visitor visitor)
        {
            try
            {
                visitor.Viewer.Client.Self.Chat("bye", PlatformChannel, ChatType.Shout);
                await Task.Delay(2000);
            }
            catch (Exception e)
            {
                TestContext.Out.WriteLine("the platform could not be told to go: " + e.Message);
            }
        }

        /// <summary>The standing rider's track and the platform's, each second until the platform is 30 m past its home (the landing on the deck, the start and the first metres): where the rider is, where the deck is, and the rider's last reported velocity.</summary>
        private static string RiderTrack(string name, CrossingSample[] platform, CrossingSample[] avatar)
        {
            StringBuilder text = new StringBuilder("RIDER TRACK " + name + " (t s | rider x z vx | deck x z | rider minus deck x)\n");
            if (avatar.Length == 0 || platform.Length == 0)
                return text.Append("  no samples\n").ToString();

            double t0 = avatar[0].T, next = t0;
            foreach (CrossingSample a in avatar)
            {
                if (a.T < next)
                    continue;
                next = a.T + 1.0;
                CrossingSample p = platform.OrderBy(q => Math.Abs(q.T - a.T)).First();
                text.Append("  " + F(a.T - t0) + " | " + F(a.X) + " " + F(a.Z) + " " + F(a.Vx) + " | " + F(p.X) + " " + F(p.Z) + " | " + F(a.X - p.X) + "\n");
                if (p.X > PlatformHomeX + 30)
                    break;
            }

            // the first seconds of the platform's move, every update: the moment the platform leaves its home and what the rider is told
            CrossingSample leaving = platform.FirstOrDefault(q => Math.Abs(q.X - PlatformHomeX) > 0.05 && q.T > t0 + 1.0);
            if (leaving.Region != null)
            {
                text.Append("  every update from 0.5 s before the platform moves (t " + F(leaving.T - t0) + " s) to 2 s after:\n");
                foreach (CrossingSample a in avatar.Where(a => a.T >= leaving.T - 0.5 && a.T <= leaving.T + 2.0))
                {
                    CrossingSample p = platform.OrderBy(q => Math.Abs(q.T - a.T)).First();
                    text.Append("    " + F(a.T - t0) + " | rider " + F(a.X) + " " + F(a.Z) + " v " + F(a.Vx) + " " + F(a.Vz) + " | deck " + F(p.X) + " " + F(p.Z) + " v " + F(p.Vx) + "\n");
                }
            }

            // and around the border: every update of the rider from 0.3 s before the platform passes it to 1.5 s after
            CrossingSample passing = platform.FirstOrDefault(q => q.X >= Border && q.T > t0 + 1.0);
            if (passing.Region != null)
            {
                text.Append("  every update from 0.3 s before the platform passes the border (t " + F(passing.T - t0) + " s) to 1.5 s after:\n");
                foreach (CrossingSample a in avatar.Where(a => a.T >= passing.T - 0.3 && a.T <= passing.T + 1.5))
                {
                    CrossingSample p = platform.OrderBy(q => Math.Abs(q.T - a.T)).First();
                    text.Append("    " + F(a.T - t0) + " | rider " + a.Region + " " + F(a.X) + " " + F(a.Z) + " v " + F(a.Vx) + " " + F(a.Vz) + " | deck " + p.Region + " " + F(p.X) + " " + F(p.Z) + " v " + F(p.Vx) + "\n");
                }
            }

            return text.ToString();
        }

        /// <summary>Seconds before the platform reaches the border at which a moving rider's keys go down.</summary>
        private const double KeyLeadSeconds = 0.6;

        /// <summary>
        /// What the walk is on a deck that stands still: the keys held for the motion's time, the rider let come to rest, its place read; then the same walk back, so that the rider starts the crossing in the middle of the deck.
        /// The east and north metres it walked, which the walk during the crossing is compared with (the same keys, and the deck's frame the same).
        /// </summary>
        private static async Task<(double X, double Y)> ControlWalk(Recorder recorder, RiderMotion motion)
        {
            async Task Hold(double yaw)
            {
                double from = recorder.Now;
                while (recorder.Now - from < motion.HeldSeconds)
                {
                    recorder.Send(true, false, false, yaw, motion.Run);
                    await Task.Delay(100);
                }
                recorder.Send(false, false, false, 0.0, false);
                await Task.Delay(2000);
            }

            CrossingSample before = recorder.LastAvatar;
            await Hold(motion.Yaw);
            CrossingSample after = recorder.LastAvatar;
            await Hold(motion.Yaw + Math.PI);
            return (after.X - before.X, after.Y - before.Y);
        }

        /// <summary>How the rider came out of one crossing, from the platform's and the avatar's tracks in the crossing's leg of the session.</summary>
        private string RiderOutcome(PlatformRide ride, bool east, CrossingAnalysis platform, CrossingSample[] platformLeg, CrossingSample[] avatarLeg, (double T, string Region)[] avatarTimes, string other, RiderMotion motion = null)
        {
            if (platform.Updates == 0)
                return "no updates";
            if (platform.BorderPasses == 0)
                return "stuck at the border";
            if (platform.BorderPasses >= 2)
                return "bounced back";
            if (double.IsNaN(platform.BorderToFirstUpdate))
                return "crossed but the new region never sent an update";

            switch (ride)
            {
                case PlatformRide.Alone:
                    return "clean";

                case PlatformRide.Seated:
                    return avatarTimes.Any(t => t.Region == other) ? "clean" : "platform crossed, rider left behind (no update of it from " + other + ")";

                default:
                    if (avatarLeg.Length == 0)
                        return "rider: no updates";
                    CrossingSample rider = avatarLeg[^1], carrier = platformLeg[^1];
                    double apart = Math.Sqrt((rider.X - carrier.X) * (rider.X - carrier.X) + (rider.Y - carrier.Y) * (rider.Y - carrier.Y));
                    if (motion != null && motion.WalkOff)
                        return Math.Abs(rider.Y - carrier.Y) > 1.3 && apart > 2.5 ? "clean" : "rider did not walk off the deck (" + F(apart) + " m apart)";   // a walker on the far side that the deck did not carry: its own walk took it off
                    if (avatarLeg.Min(s => s.Z) < 23.5)
                        return "rider fell (lowest z " + F(avatarLeg.Min(s => s.Z)) + " m)";
                    if (apart <= (ride == PlatformRide.Moving ? 6.0 : 2.5))
                        return "clean";
                    if (Math.Abs(rider.X - Border) <= 3.0)
                        return "rider stopped at the line (x " + F(rider.X) + " m; platform at " + F(carrier.X) + " m)";
                    return "rider left behind (x " + F(rider.X) + " m; platform at " + F(carrier.X) + " m)";
            }
        }

        private static double Speed(CrossingSample s)
        {
            return Math.Sqrt(s.Vx * s.Vx + s.Vy * s.Vy);
        }

        // The numbers that read h1 (the move target freezing): the platform's reported speed around the border against its cruise, and the script's times from the lines of the regions.
        private static PlatformStats StatsOf(CrossingRun run, CrossingSample[] leg, bool east, List<(string Region, string What, long At)> timeline, int index, string old, string other, string rider)
        {
            double cruise = double.NaN, min = double.NaN, below = 0.0, lastOld = double.NaN, firstNew = double.NaN;
            CrossingSample[] steady = leg.Where(s => Math.Abs(s.X - Border) > 8.0 && Speed(s) > 0.2).ToArray();
            if (steady.Length > 0)
                cruise = CrossingAnalysis.Spread(steady.Select(Speed)).Median;

            double bt = run.Avatar.BorderTime;
            if (!double.IsNaN(bt) && !double.IsNaN(cruise))
            {
                CrossingSample[] window = leg.Where(s => s.T >= bt - 0.5 && s.T <= bt + 2.0).ToArray();
                if (window.Length > 0)
                    min = window.Min(Speed);
                for (int i = 0; i < leg.Length; i++)
                {
                    double from = Math.Max(leg[i].T, bt - 0.5);
                    double to = Math.Min(i + 1 < leg.Length ? leg[i + 1].T : leg[i].T, bt + 2.0);
                    if (to > from && Speed(leg[i]) < 0.75 * cruise)
                        below += to - from;
                }
            }

            CrossingSample[] fromOld = leg.Where(s => s.Region == old).ToArray(), fromNew = leg.Where(s => s.Region == other).ToArray();
            if (fromOld.Length > 0)
                lastOld = Speed(fromOld[^1]);
            if (fromNew.Length > 0)
                firstNew = Speed(fromNew[0]);

            // The script's lines of this crossing: from its stop in the region left to the next stop (the next crossing).
            double running = double.NaN, timer = double.NaN, move = double.NaN;
            List<(string Region, string What, long At)> stops = timeline.Where(t => t.What == "stopped").OrderBy(t => t.At).ToList();
            if (index < stops.Count)
            {
                long stopped = stops[index].At;
                long until = index + 1 < stops.Count ? stops[index + 1].At : long.MaxValue;
                double First(string what)
                {
                    long[] found = timeline.Where(t => t.What == what && t.At >= stopped && t.At < until).Select(t => t.At).OrderBy(t => t).ToArray();
                    return found.Length == 0 ? double.NaN : found[0] - stopped;
                }
                running = First("running");
                timer = First("first timer event");
                move = First("first llMoveToTarget");
            }

            return new PlatformStats(cruise, min, below, lastOld, firstNew, running, timer, move, rider);
        }

        private static string DescribeStanding(StandingStats s)
        {
            return string.Format(CultureInfo.InvariantCulture,
                "standing rider: {0} m from its place on the deck 2 s after the border (place before {1}, {2}; after {3}, {4} m east, north), {5} m apart at the end, its own dip {6} m, {7} updates out of order, {8} updates in the window",
                F(s.OnTheDeck.PlaceError), F(s.OnTheDeck.OffsetBefore.X), F(s.OnTheDeck.OffsetBefore.Y), F(s.OnTheDeck.OffsetAfter.X), F(s.OnTheDeck.OffsetAfter.Y), F(s.OnTheDeck.Apart),
                s.Rider == null ? "n/a" : F(s.Rider.Dip), s.Rider == null ? "n/a" : s.Rider.OutOfOrder.ToString(CultureInfo.InvariantCulture), s.Rider == null ? "n/a" : s.Rider.UpdatesInWindow.ToString(CultureInfo.InvariantCulture));
        }

        private static string DescribeStats(PlatformStats s)
        {
            return string.Format(CultureInfo.InvariantCulture,
                "platform speed: cruise {0} m/s, lowest within 0.5 s before to 2 s after the border {1} m/s, below three quarters of cruise for {2} s; last update of the region left {3} m/s, first of the region entered {4} m/s; script: from stopped to running {5} ms, to its first timer event {6} ms, to its first llMoveToTarget {7} ms; rider: {8}",
                F(s.CruiseSpeed), F(s.MinSpeedInWindow), F(s.SecondsBelowThreeQuarters), F(s.LastOldSpeed), F(s.FirstNewSpeed), F(s.StoppedToRunningMs, "0"), F(s.StoppedToTimerMs, "0"), F(s.StoppedToMoveMs, "0"), s.Rider);
        }

        /// <summary>The script lines of the regions since <paramref name="from"/>: where, what and when (Unix milliseconds on the machine's clock, which both regions and the harness share).</summary>
        private List<(string Region, string What, long At)> ReadScriptTimeline((int A, int B) from)
        {
            List<(string, string, long)> found = new List<(string, string, long)>();
            foreach ((ChildProcess process, string region, int start) in new[] { (m_regionA, m_nameA, from.A), (m_regionB, m_nameB, from.B) })
            {
                string output = process.Output();
                foreach (string line in output.Substring(Math.Min(start, output.Length)).Split('\n'))
                {
                    if (!line.Contains("[CROSSING]", StringComparison.Ordinal))
                        continue;
                    foreach ((Regex pattern, string what) in new[] { (StoppedLine, "stopped"), (RunningLine, "running"), (FirstTimerLine, "first timer event"), (FirstMoveLine, "first llMoveToTarget") })
                    {
                        Match match = pattern.Match(line);
                        if (match.Success)
                        {
                            found.Add((region, what, long.Parse(match.Groups["at"].Value, CultureInfo.InvariantCulture)));
                            break;
                        }
                    }
                }
            }
            return found;
        }

        private void WriteMessages(string scenario, bool east, int repetition, CrossingWire.Message[] messages, double borderTime)
        {
            if (HalcyonDatabase.RepositoryRoot == null)
                return;

            try
            {
                string directory = Path.Combine(HalcyonDatabase.RepositoryRoot, "artifacts", "crossing", s_stamp, ArtifactName, "messages");
                Directory.CreateDirectory(directory);
                string file = (scenario + "-" + (east ? "east" : "west") + "-" + repetition).Replace(' ', '_').Replace('/', '_').Replace('@', '_') + ".txt";
                StringBuilder text = new StringBuilder();
                text.AppendLine("What the rider's viewer was told, from 1 s before the platform passed the border to 3 s after it (time 0 is the platform passing it, on the viewer's clock). Regions: " + m_nameA + " is A, " + m_nameB + " is B.");
                text.Append(CrossingWire.Format(messages, borderTime - CrossingAnalysis.WindowBefore, borderTime + CrossingAnalysis.WindowAfter, borderTime));
                File.WriteAllText(Path.Combine(directory, file), text.ToString());
            }
            catch (IOException)
            {
                // The artifact is for reading; a run is not failed because it could not be written.
            }
        }

        /// <summary>A standing rider's numbers per scenario and direction: its distance from its place on the deck 2 s after the border, its own dip, updates out of order and how many were in the window (min / median / max).</summary>
        internal string StandingTable(IEnumerable<CrossingRun> runs)
        {
            StringBuilder text = new StringBuilder();
            text.AppendLine("| scenario | direction | runs | outcomes | metres from its place 2 s after the border | its own dip m | its updates out of order | its updates in the window | its pop m | its speed before m/s | its speed change m/s | its mean speed change m/s | its border to first update s | its longest gap s | the platform's pop m | the platform's border to first update s | load |");
            text.AppendLine("| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |");
            foreach (IGrouping<(string, bool), CrossingRun> group in runs.Where(r => m_standing.ContainsKey(r)).GroupBy(r => (r.Scenario, r.East)))
            {
                StandingStats[] stats = group.Select(r => m_standing[r]).ToArray();
                text.AppendFormat(CultureInfo.InvariantCulture, "| {0} | {1} | {2} | {3} | {4} | {5} | {6} | {7} | {8} | {9} | {10} | {11} | {12} | {13} | {14} | {15} | {16} |\n", group.Key.Item1, group.First().Direction, group.Count(),
                    string.Join(", ", group.GroupBy(r => r.Outcome).Select(o => o.Count() + " " + o.Key)),
                    Cell(CrossingAnalysis.Spread(stats.Select(s => s.OnTheDeck.PlaceError))),
                    Cell(CrossingAnalysis.Spread(stats.Where(s => s.Rider != null).Select(s => s.Rider.Dip))),
                    Cell(CrossingAnalysis.Spread(stats.Where(s => s.Rider != null).Select(s => (double)s.Rider.OutOfOrder)), "0"),
                    Cell(CrossingAnalysis.Spread(stats.Where(s => s.Rider != null).Select(s => (double)s.Rider.UpdatesInWindow)), "0"),
                    Cell(CrossingAnalysis.Spread(stats.Where(s => s.Rider != null).Select(s => s.Rider.MaxPop))),
                    Cell(CrossingAnalysis.Spread(stats.Where(s => s.Rider != null).Select(s => s.Rider.SpeedBefore))),
                    Cell(CrossingAnalysis.Spread(stats.Where(s => s.Rider != null).Select(s => s.Rider.SpeedChange))),
                    Cell(CrossingAnalysis.Spread(stats.Where(s => s.Rider != null).Select(s => s.Rider.MeanSpeedChange))),
                    Cell(CrossingAnalysis.Spread(stats.Where(s => s.Rider != null).Select(s => s.Rider.BorderToFirstUpdate)), "0.000"),
                    Cell(CrossingAnalysis.Spread(stats.Where(s => s.Rider != null).Select(s => s.Rider.LongestGapInWindow)), "0.000"),
                    Cell(CrossingAnalysis.Spread(group.Where(r => r.Avatar != null).Select(r => r.Avatar.MaxPop))),
                    Cell(CrossingAnalysis.Spread(group.Where(r => r.Avatar != null).Select(r => r.Avatar.BorderToFirstUpdate)), "0.000"),
                    Cell(CrossingAnalysis.Spread(group.Select(r => r.Load)), "0.00"));
            }
            return text.ToString();
        }

        /// <summary>
        /// A moving rider's numbers per scenario and direction: where its walk took it on the stopped deck (the control), where it went during the crossing (its place on the deck 2 s after the border less the place before it),
        /// how far apart the two are (<c>walk error</c>: the one the acceptance reads, east crossing only), its own dip, updates out of order, and how far it is from the deck at the end of the track (min / median / max).
        /// </summary>
        internal string MovingTable(IEnumerable<CrossingRun> runs)
        {
            StringBuilder text = new StringBuilder();
            text.AppendLine("| scenario | direction | runs | outcomes | control walk east m | control walk north m | walked during the crossing east m | walked north m | walk error m (from its control) | its own dip m | its updates out of order | metres apart at the end | its border to first update s | load |");
            text.AppendLine("| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |");
            foreach (IGrouping<(string, bool), CrossingRun> group in runs.Where(r => m_standing.ContainsKey(r)).GroupBy(r => (r.Scenario, r.East)))
            {
                StandingStats[] stats = group.Select(r => m_standing[r]).ToArray();
                text.AppendFormat(CultureInfo.InvariantCulture, "| {0} | {1} | {2} | {3} | {4} | {5} | {6} | {7} | {8} | {9} | {10} | {11} | {12} | {13} |\n", group.Key.Item1, group.First().Direction, group.Count(),
                    string.Join(", ", group.GroupBy(r => r.Outcome).Select(o => o.Count() + " " + o.Key)),
                    Cell(CrossingAnalysis.Spread(stats.Select(s => s.Control.X))),
                    Cell(CrossingAnalysis.Spread(stats.Select(s => s.Control.Y))),
                    Cell(CrossingAnalysis.Spread(stats.Select(s => s.OnTheDeck.OffsetAfter.X - s.OnTheDeck.OffsetBefore.X))),
                    Cell(CrossingAnalysis.Spread(stats.Select(s => s.OnTheDeck.OffsetAfter.Y - s.OnTheDeck.OffsetBefore.Y))),
                    Cell(CrossingAnalysis.Spread(stats.Select(s => s.WalkError))),
                    Cell(CrossingAnalysis.Spread(stats.Where(s => s.Rider != null).Select(s => s.Rider.Dip))),
                    Cell(CrossingAnalysis.Spread(stats.Where(s => s.Rider != null).Select(s => (double)s.Rider.OutOfOrder)), "0"),
                    Cell(CrossingAnalysis.Spread(stats.Select(s => s.OnTheDeck.Apart))),
                    Cell(CrossingAnalysis.Spread(stats.Where(s => s.Rider != null).Select(s => s.Rider.BorderToFirstUpdate)), "0.000"),
                    Cell(CrossingAnalysis.Spread(group.Select(r => r.Load)), "0.00"));
            }
            return text.ToString();
        }

        /// <summary>The platform's own numbers per scenario and direction: the lowest speed it reported around the border against its cruise, how long it was under three quarters of it, and the script's times.</summary>
        internal string PlatformTable(IEnumerable<CrossingRun> runs)
        {
            StringBuilder text = new StringBuilder();
            text.AppendLine("| scenario | direction | runs | outcomes | cruise m/s | lowest speed around the border m/s | seconds below 3/4 of cruise | script stopped to running ms | stopped to first timer ms | stopped to first llMoveToTarget ms |");
            text.AppendLine("| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |");
            foreach (IGrouping<(string, bool), CrossingRun> group in runs.GroupBy(r => (r.Scenario, r.East)))
            {
                PlatformStats[] stats = group.Where(r => m_platformStats.ContainsKey(r)).Select(r => m_platformStats[r]).ToArray();
                text.AppendFormat(CultureInfo.InvariantCulture, "| {0} | {1} | {2} | {3} | {4} | {5} | {6} | {7} | {8} | {9} |\n", group.Key.Item1, group.First().Direction, group.Count(),
                    string.Join(", ", group.GroupBy(r => r.Outcome).Select(o => o.Count() + " " + o.Key)),
                    Cell(CrossingAnalysis.Spread(stats.Select(s => s.CruiseSpeed))),
                    Cell(CrossingAnalysis.Spread(stats.Select(s => s.MinSpeedInWindow))),
                    Cell(CrossingAnalysis.Spread(stats.Select(s => s.SecondsBelowThreeQuarters))),
                    Cell(CrossingAnalysis.Spread(stats.Select(s => s.StoppedToRunningMs)), "0"),
                    Cell(CrossingAnalysis.Spread(stats.Select(s => s.StoppedToTimerMs)), "0"),
                    Cell(CrossingAnalysis.Spread(stats.Select(s => s.StoppedToMoveMs)), "0"));
            }
            return text.ToString();
        }
    }
}
