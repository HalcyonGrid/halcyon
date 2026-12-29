using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Linq;
using Halcyon.Framework;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// ADR physics/0007 item 6, spike S6: the friction sleep rule (a body at rest stays asleep while the wind's largest push on it is under what holds it, and is woken, checked again after
    /// 2 s or at once when the local wind changes by 0.25 m/s, when it is not), the load cadence (the air forces applied every 1, 2, 4 or 8 steps as an impulse of that many) and its gauge.
    /// </summary>
    public partial class JoltPrimTests
    {
        private bool IsAsleep(JoltPrim prim)
        {
            bool asleep = false;
            RunSync(scene => asleep = prim.IsSleeping);
            return asleep;
        }

        private JoltPrim RestingBox(float density, float x = 100f, float y = 100f)
        {
            JoltPrim box = AddBox(new Vector3(x, y, Ground + 0.25f), new Vector3(0.5f, 0.5f, 0.5f), JoltScene.AddPrimShapeFlags.Physical, Dense(density));
            WaitFor(box);
            return box;
        }

        /// <summary>A box at rest falls asleep, and a wind under what holds it does not wake it: it neither moves nor stirs in six seconds.</summary>
        [Test]
        public void ARestingBoxStaysAsleepInAWindUnderWhatHoldsIt()
        {
            JoltPrim box = RestingBox(600f);
            Seconds(4f);
            Assert.That(IsAsleep(box), Is.True, "it fell asleep in still air");
            Vector3 at = PositionOf(box);

            SetWind(2f, 0f);
            for (int i = 0; i < 6; i++)
            {
                Seconds(1f);
                Assert.That(IsAsleep(box), Is.True, "asleep at " + i);
            }

            Assert.That((PositionOf(box) - at).Length(), Is.EqualTo(0f).Within(1e-4f));
        }

        /// <summary>
        /// A body that comes to rest while the wind blows falls asleep and stays asleep as it does in still air, when the wind is under what holds it: the wind's push is not given to a body that has just
        /// fallen asleep, which would wake it at once.
        /// </summary>
        [Test]
        public void ABodyThatComesToRestInAWindFallsAsleep([Values("box", "plate", "ball")] string kind)
        {
            SetWind(2f, 0f);
            Vector3 at = new Vector3(100.3f, 100.4f, Ground + 0.6f);
            JoltPrim body = kind == "ball" ? AddPhysicalSphere(at, 0.5f, Material.WOOD)
                : AddPhysicalBox(at, kind == "box" ? new Vector3(0.5f, 0.5f, 0.5f) : new Vector3(1f, 1f, 0.02f));
            WaitFor(body);
            Seconds(15f);

            int awake = 0;
            for (int i = 0; i < 200; i++)
            {
                Step(1);
                if (!IsAsleep(body)) awake++;
            }

            Assert.That(awake, Is.Zero, "awake for " + awake + " of 200 steps");
        }

        /// <summary>
        /// A gale of 20 m/s pushes a light box (6 kg: the push 1/2 rho Cp A v^2 is 72 N against the 34 N that hold it) and not a wooden one (75 kg, 400 N held): the light one wakes and slides or tips, the wooden
        /// one sleeps on.
        /// </summary>
        [Test]
        public void AGaleWakesALightBoxAndNotAWoodenOne()
        {
            JoltPrim light = RestingBox(50f, 100f);
            JoltPrim wood = RestingBox(600f, 100f, 120f);
            Seconds(4f);
            Assert.That(IsAsleep(light) && IsAsleep(wood), Is.True);
            Vector3 lightAt = PositionOf(light), woodAt = PositionOf(wood);

            SetWind(20f, 0f);
            Seconds(4f);

            TestContext.Out.WriteLine("gale: light box moved " + (PositionOf(light) - lightAt).Length() + " m, wood box " + (PositionOf(wood) - woodAt).Length() + " m");
            Assert.That(PositionOf(light).X - lightAt.X, Is.GreaterThan(0.5f), "the light box went downwind");
            Assert.That(IsAsleep(wood), Is.True, "the wooden one was held");
            Assert.That((PositionOf(wood) - woodAt).Length(), Is.LessThan(0.01f));
        }

        /// <summary>A body the wind woke sleeps again when the wind drops: it is in the model like any other until Jolt puts it to sleep.</summary>
        [Test]
        public void ABodyTheWindWokeSleepsAgain()
        {
            JoltPrim light = RestingBox(50f);
            Seconds(4f);
            SetWind(20f, 0f);
            Seconds(2f);
            Assert.That(IsAsleep(light), Is.False, "awake in the gale");

            SetWind(0f, 0f);
            Seconds(8f);
            Assert.That(IsAsleep(light), Is.True, "asleep when it was over");
        }

        /// <summary>The rule is checked again at once when the wind at the body changes by 0.25 m/s: a gale that begins is felt in a step or two, not after the 2 s of the periodic check.</summary>
        [Test]
        public void AChangeOfTheLocalWindWakesTheBodyAtOnce()
        {
            JoltPrim light = RestingBox(50f);
            Seconds(4f);
            Assert.That(IsAsleep(light), Is.True);

            SetWind(20f, 0f);
            Step(3);

            Assert.That(IsAsleep(light), Is.False, "woken within three steps, well inside the 2 s of the periodic check");
        }

        /// <summary>Without a change in the wind the check is made again after 2 s: a body whose weight changes is looked at again then.</summary>
        [Test]
        public void TheRuleIsCheckedAgainAfterTwoSeconds()
        {
            JoltPrim box = RestingBox(50f);
            Seconds(4f);
            SetWind(8f, 0f);   // 1/2 x 1.225 x 1.17 x 0.25 x 64 = 11.5 N: under the 34 N that hold the box
            Seconds(2.5f);
            Assert.That(IsAsleep(box), Is.True, "held at 8 m/s");

            // the weight trim is changed under it: nothing holds a body that has no weight, and the wind did not change, so only the periodic check can find out
            box.SetMaterial(new Manager.MaterialDesc { MaterialPreset = Manager.MaterialDesc.NO_PRESET, Density = 50f, StaticFriction = 0.5f, DynamicFriction = 0.4f, Restitution = 0.3f, GravityMultiplier = 0f }, false, Manager.MaterialChanges.GravityMultiplier);
            WaitFor(box);
            Step(10);
            Seconds(2.2f);

            Assert.That(IsAsleep(box), Is.False, "woken by the periodic check");
        }

        // ---- the cadence ----

        /// <summary>A sheet falls and drifts as far with the air forces applied every 8 steps as every step, within 15% (spike S6: 13% at 8).</summary>
        [Test]
        public void TheAirForcesEveryEightStepsDriftASheetAsEveryStepDoes()
        {
            float[] drift = new float[2];
            int[] intervals = { 1, 8 };
            for (int k = 0; k < 2; k++)
            {
                if (k > 0) RecreateScene();
                m_scene.AirCadence.Pin(intervals[k]);
                SetWind(5f, 0f);
                Quaternion tilt = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.1f);
                JoltPrim sheet = AddBox(new Vector3(100f, 100f, Ground + 30f), new Vector3(1f, 1f, 0.01f), JoltScene.AddPrimShapeFlags.Physical, Dense(600f), tilt);
                WaitFor(sheet);
                Seconds(5f);
                drift[k] = PositionOf(sheet).X - 100f;
            }

            TestContext.Out.WriteLine("sheet dropped from 30 m in 5 m/s: drift every step " + drift[0] + " m, every 8 steps " + drift[1] + " m");
            Assert.That(drift[0], Is.GreaterThan(0.2f));
            Assert.That(drift[1], Is.EqualTo(drift[0]).Within(0.15f * Math.Abs(drift[0]) + 0.05f));
        }

        /// <summary>
        /// The balloon drifts the same at 8 as at 1 (spike S6: 2.7% at most).
        /// </summary>
        [Test]
        public void TheAirForcesEveryEightStepsDriftABalloonAsEveryStepDoes()
        {
            float[] drift = new float[2];
            int[] intervals = { 1, 8 };
            for (int k = 0; k < 2; k++)
            {
                if (k > 0) RecreateScene();
                m_scene.AirCadence.Pin(intervals[k]);
                SetWind(2f, 0f);
                Vector3 start = new Vector3(100f, 100f, Ground + 40f);
                JoltPrim balloon = AddShapedPrim(PrimitiveBaseShape.CreateBox(), start, new Vector3(1f, 1f, 1f), true, Dense(1.2f));
                WaitFor(balloon);
                balloon.Buoyancy = 1.0f;
                WaitFor(balloon);
                Seconds(6f);
                drift[k] = PositionOf(balloon).X - start.X;
            }

            TestContext.Out.WriteLine("balloon in 2 m/s for 6 s: every step " + drift[0] + " m, every 8 steps " + drift[1] + " m");
            Assert.That(drift[1], Is.EqualTo(drift[0]).Within(0.05f * drift[0]));
        }

        /// <summary>The interval in use is an observable gauge of the physics metrics, by region.</summary>
        [Test]
        public void TheIntervalInUseIsAGauge()
        {
            m_scene.AirCadence.Pin(4);
            List<(int Value, string Region)> seen = new List<(int, string)>();
            using MeterListener listener = new MeterListener();
            listener.InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == PhysicsMetrics.MeterName && instrument.Name == "halcyon.physics.air.interval") l.EnableMeasurementEvents(instrument);
            };
            listener.SetMeasurementEventCallback<int>((instrument, value, tags, state) =>
            {
                string region = null;
                foreach (KeyValuePair<string, object> tag in tags)
                    if (tag.Key == "halcyon.region.id") region = (string)tag.Value;
                lock (seen) seen.Add((value, region));
            });
            listener.Start();
            listener.RecordObservableInstruments();

            Assert.That(seen.Any(s => s.Value == 4 && s.Region == m_scene.RegionID.ToString()), Is.True, "this scene's interval, under its region's id");
        }

        // ---- the cost (spike S6, in the scene the simulator runs) ----

        private sealed class Crowd
        {
            public readonly List<JoltPrim> Boxes = new List<JoltPrim>();
            public readonly List<JoltPrim> Sheets = new List<JoltPrim>();
            public readonly List<JoltPrim> Balloons = new List<JoltPrim>();
            public readonly Dictionary<JoltPrim, Vector3> Start = new Dictionary<JoltPrim, Vector3>();
        }

        /// <summary>1000 resting boxes (half wood, half of density 50), 100 resting sheets, 50 balloons hanging in the air, as S6 had them.</summary>
        private Crowd PopulateCrowd()
        {
            Crowd crowd = new Crowd();
            for (int i = 0; i < 1000; i++)
            {
                float density = i % 2 == 1 ? 50f : 600f;
                JoltPrim box = AddBox(new Vector3(8f + 4f * (i % 32), 8f + 4f * (i / 32), Ground + 0.25f), new Vector3(0.5f, 0.5f, 0.5f), JoltScene.AddPrimShapeFlags.Physical, Dense(density));
                crowd.Boxes.Add(box);
            }

            for (int i = 0; i < 100; i++)
                crowd.Sheets.Add(AddBox(new Vector3(10f + 4f * (i % 32), 140f + 4f * (i / 32), Ground + 0.005f), new Vector3(1f, 1f, 0.01f), JoltScene.AddPrimShapeFlags.Physical, Dense(600f)));

            for (int i = 0; i < 50; i++)
            {
                JoltPrim balloon = AddShapedPrim(PrimitiveBaseShape.CreateBox(), new Vector3(10f + 4f * (i % 25), 200f + 4f * (i / 25), Ground + 5f), new Vector3(0.6f, 0.6f, 0.6f), true, Dense(1.22f));
                crowd.Balloons.Add(balloon);
            }

            WaitFor(crowd.Boxes.Concat(crowd.Sheets).Concat(crowd.Balloons).ToArray());
            foreach (JoltPrim balloon in crowd.Balloons) balloon.Buoyancy = 1.0f;
            WaitFor(crowd.Balloons.ToArray());

            // the bodies settle on the ground first; where they are then is where they start
            Seconds(3f);
            foreach (JoltPrim prim in crowd.Boxes.Concat(crowd.Sheets).Concat(crowd.Balloons)) crowd.Start[prim] = PositionOf(prim);
            return crowd;
        }

        private double Measure(int steps, out double perStep)
        {
            Stopwatch watch = Stopwatch.StartNew();
            Step(steps);
            watch.Stop();
            perStep = watch.Elapsed.TotalMilliseconds / steps;
            return perStep;
        }

        private static float Sideways(Vector3 move)
        {
            return new System.Numerics.Vector2(move.X, move.Y).Length();
        }

        private static float MeanMove(IEnumerable<JoltPrim> prims, Crowd crowd, Func<JoltPrim, Vector3> where)
        {
            return prims.Select(p => Sideways(where(p) - crowd.Start[p])).Average();
        }

        /// <summary>
        /// What the sleep rule saves (spike S6: 0.53 ms against 3.29 ms of the air alone at 2 m/s, every body woken): the whole step for 1250 bodies at 2 m/s with the rule and with every body kept awake by the
        /// wind. The time is reported; what is asserted is the work the rule thins out, which does not move with the machine (as in <see cref="TheCadenceCutsTheCostOfAThousandFallingBodies"/>): the air forces
        /// worked out in 200 steps, which a body asleep gets none of.
        /// </summary>
        [Test]
        public void TheSleepRuleCutsTheCostOfTheDefaultWind()
        {
            double[] cost = new double[2];
            long[] applications = new long[2];
            for (int k = 0; k < 2; k++)
            {
                if (k > 0) RecreateScene();
                m_scene.WindSleepRule = k == 0;
                Crowd crowd = PopulateCrowd();
                Seconds(2f);
                SetWind(2f, 0f);
                Seconds(2f);
                long before = m_scene.AirApplications;
                Measure(200, out cost[k]);
                applications[k] = m_scene.AirApplications - before;
            }

            TestContext.Out.WriteLine("1250 bodies at 2 m/s: " + cost[0].ToString("F2") + " ms a step with the sleep rule, " + cost[1].ToString("F2") + " ms with the wind keeping every body awake; air forces worked out " + applications[0] + " and " + applications[1] + " times");
            Assert.That(applications[0], Is.LessThan(applications[1]), "the rule saves: the bodies it leaves asleep get no air forces");
        }

        /// <summary>
        /// The cadence's saving on the load it is for: 1000 boxes falling at once (spike S6: 0.53, 0.26, 0.14, 0.07 ms for the air at 1, 2, 4 and 8 steps; 79a measured 1.8 ms at 1 in this scene). The whole step's
        /// time is reported; what is asserted is the work the cadence thins out, which does not move with the machine: the air forces are worked out for every body every 1, 2, 4 or 8 steps, so in 200 steps
        /// 1000 bodies are 200,000, 100,000, 50,000 and 25,000 applications (a body's phase can move each by a body's worth).
        /// </summary>
        [Test]
        public void TheCadenceCutsTheCostOfAThousandFallingBodies()
        {
            double[] cost = new double[4];
            long[] applications = new long[4];
            int[] intervals = { 1, 2, 4, 8 };
            for (int k = 0; k < 4; k++)
            {
                if (k > 0) RecreateScene();
                m_scene.AirCadence.Pin(intervals[k]);
                SetWind(2f, 0f);
                for (int i = 0; i < 1000; i++)
                    AddBox(new Vector3(10f + 7f * (i % 32), 10f + 7f * (i / 32), 5000f), new Vector3(0.5f, 0.5f, 0.5f), JoltScene.AddPrimShapeFlags.Physical, Dense(600f));
                Step(20);
                long before = m_scene.AirApplications;
                Measure(200, out cost[k]);
                applications[k] = m_scene.AirApplications - before;
            }

            TestContext.Out.WriteLine("1000 falling boxes, the whole step with the air forces every 1, 2, 4, 8 steps: " + string.Join(", ", cost.Select(c => c.ToString("F2") + " ms")) + "; applications " + string.Join(", ", applications));
            for (int k = 0; k < 4; k++)
                Assert.That(applications[k], Is.EqualTo(200_000L / intervals[k]).Within(1000), "every " + intervals[k] + " steps: one application a body in that many");
            Assert.That(applications[3], Is.LessThan(applications[0] / 4), "every 8 is the cheaper, by the work");
        }

        /// <summary>
        /// 1250 bodies at the default wind (2 m/s: spike S6's): nothing resting moves (not a box, not a resting sheet), the balloons drift, and what a step costs is reported and bounded. At a gale of 20 m/s the
        /// light boxes slide and tumble, the wooden ones stay, the resting sheets stay (the wind meets only their edge) and the balloons go far.
        /// </summary>
        [Test]
        public void ACrowdAtTheDefaultWindAndInAGale()
        {
            Crowd crowd = PopulateCrowd();
            Seconds(2f);
            int asleep = 0;
            foreach (JoltPrim box in crowd.Boxes) if (IsAsleep(box)) asleep++;
            TestContext.Out.WriteLine(asleep + " of the 1000 boxes asleep before any wind");

            double still;
            Measure(100, out still);

            SetWind(2f, 0f);
            double wind2;
            Measure(100, out wind2);
            Seconds(6f);

            Func<JoltPrim, Vector3> where = PositionOf;
            float boxesMoved = crowd.Boxes.Max(b => Sideways(PositionOf(b) - crowd.Start[b]));
            float sheetsMoved = crowd.Sheets.Max(b => Sideways(PositionOf(b) - crowd.Start[b]));
            float drift = MeanMove(crowd.Balloons, crowd, where);
            TestContext.Out.WriteLine("2 m/s: boxes moved at most " + boxesMoved + " m, sheets " + sheetsMoved + " m, balloons drifted " + drift + " m; a step costs " + still.ToString("F2") + " ms still, " + wind2.ToString("F2") + " ms in the wind");
            Assert.That(boxesMoved, Is.LessThan(0.05f), "nothing resting moved");
            Assert.That(sheetsMoved, Is.LessThan(0.05f));
            Assert.That(drift, Is.GreaterThan(3f), "the balloons drifted");

            SetWind(20f, 0f);
            Seconds(6f);
            float lightMean = MeanMove(crowd.Boxes.Where((b, i) => i % 2 == 1), crowd, where);
            float woodMean = MeanMove(crowd.Boxes.Where((b, i) => i % 2 == 0), crowd, where);
            float gale = MeanMove(crowd.Balloons, crowd, where);
            TestContext.Out.WriteLine("20 m/s: light boxes moved " + lightMean + " m on average, wooden " + woodMean + " m, balloons " + gale + " m");
            Assert.That(lightMean, Is.GreaterThan(0.5f), "the light boxes slid or tipped");
            Assert.That(woodMean, Is.LessThan(0.05f), "the wooden ones stayed");
            Assert.That(gale, Is.GreaterThan(30f), "the balloons went far");

            Assert.That(wind2, Is.LessThan(8.0), "the whole step at the default wind stays under half its 15 ms budget");
        }
    }
}
