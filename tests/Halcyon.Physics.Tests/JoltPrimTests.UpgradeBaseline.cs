using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Physics.Manager;
using Halcyon.Physics.Manager.Vehicle;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// The simulation values a physics-engine upgrade must not move (handoff brief 123, item D1 part 2): the car's straight run and circle, an avatar walking, running, stepping up, climbing a slope
    /// and a staircase, jumping and climbing a ledge, and a few bodies at rest, falling, bouncing and sliding. Every test runs at the fixed 15 ms step on the simulated clock, so a value does not
    /// depend on the machine's speed or load, and prints its values as lines <c>D1 &lt;scenario&gt; &lt;metric&gt; &lt;value&gt;</c> (full precision, invariant culture) with <see cref="TestContext.Out"/>.
    /// <c>mise exec -- dotnet test tests/Halcyon.Physics.Tests --filter Category=UpgradeBaseline --logger "trx;LogFileName=x.trx"</c> and the values are in the trx's standard output.
    /// Each test also asserts the value against what the engine gave when the table was made, within a tolerance of about a thousandth of the value or the cadence of the step: a physics engine
    /// that moves a number past it must be looked at by a person (the owner's rule for a library upgrade, "the simulation must not change"). The table is of JoltPhysicsSharp 2.30; the 2.23 values of the
    /// ones that moved with the upgrade are in the commit that made it and in the STATUS entry of brief 123, D1 part 2.
    /// </summary>
    public partial class JoltPrimTests
    {
        /// <summary>
        /// Prints a value and holds it to what the engine gives (<see cref="UpgradeBaselineValues"/>: JoltPhysicsSharp 2.30, Jolt 5.7.0, on Linux x64), within the larger of a thousandth of the value and 5 mm
        /// (or 5 mrad, 5 ms: the unit is the metric's), or the tolerance given. On any other platform, whose native library rounds differently, the tolerance is 25 times that. A scenario with no recorded
        /// value passes and says so, so that the table can be made from a run; set <c>HALCYON_BASELINE_SOFT=1</c> to list every value that moved, instead of stopping at the first of a test.
        /// </summary>
        private static void Report(string scenario, string metric, double value, double tolerance = double.NaN)
        {
            TestContext.Out.WriteLine("D1	" + scenario + "	" + metric + "	" + value.ToString("R", CultureInfo.InvariantCulture));
            if (UpgradeBaselineValues.Table.TryGetValue(scenario + "|" + metric, out double expected))
            {
                bool measuredHere = OperatingSystem.IsLinux() && RuntimeInformation.ProcessArchitecture == Architecture.X64;
                double tol = (double.IsNaN(tolerance) ? Math.Max(0.001 * Math.Abs(expected), 0.005) : tolerance) * (measuredHere ? 1.0 : 25.0);
                string message = scenario + " " + metric + " (recorded on JoltPhysicsSharp 2.30: " + expected.ToString("R", CultureInfo.InvariantCulture) + ")";
                if (Environment.GetEnvironmentVariable("HALCYON_BASELINE_SOFT") == "1")
                    Warn.Unless(value, Is.EqualTo(expected).Within(tol), message);
                else
                    Assert.That(value, Is.EqualTo(expected).Within(tol), message);
            }
        }

        private static double YawOf(Quaternion q)
        {
            Vector3 ahead = new Vector3(1f, 0f, 0f) * q;
            return Math.Atan2(ahead.Y, ahead.X);
        }

        /// <summary>A car as the vehicle tests make one: a 3 x 1.5 x 0.5 m box on the ground facing +x, with the Car preset.</summary>
        private JoltPrim MakeTheCar()
        {
            JoltPrim car = AddBox(new Vector3(100f, 100f, Ground + 0.25f), new Vector3(3f, 1.5f, 0.5f), JoltScene.AddPrimShapeFlags.Physical);
            Seconds(0.5f);
            car.SetVehicleType(VehicleType.Car);
            WaitFor(car);
            return car;
        }

        /// <summary>
        /// A car with the linear motor at 10 m/s along its heading, for 10 s: how far it went, how far to the side, its speed and its height at the end.
        /// </summary>
        [Category("UpgradeBaseline")]
        [Test]
        public void BaselineCarStraightRun()
        {
            JoltPrim car = MakeTheCar();
            car.SetVehicleVectorParam(VectorParams.VehicleLinearMotorDirection, new Vector3(10f, 0f, 0f));
            WaitFor(car);

            Vector3 start = PositionOf(car);
            Seconds(10f);
            Vector3 end = PositionOf(car);
            Vector3 velocity = Vector3.Zero;
            Quaternion rotation = Quaternion.Identity;
            RunSync(scene => { velocity = car.BodyLinearVelocity; rotation = car.Rotation; });

            double along = end.X - start.X, side = end.Y - start.Y;
            Report("car-straight", "distance_10s_m", along);
            Report("car-straight", "lateral_m", side);
            Report("car-straight", "z_m", end.Z);
            Report("car-straight", "speed_mps", velocity.Length());
            Report("car-straight", "yaw_deg", YawOf(rotation) * 180.0 / Math.PI);

        }

        /// <summary>
        /// A car with the linear motor at 8 m/s and the angular motor at 1 rad/s about its up axis: after it settles into its circle, the yaw rate and the diameter of the circle (a least-squares fit of
        /// the path over 10 s, a full circle or more at this rate) and the speed along the path. The legacy comparison's rig measured 22.4 m and 0.70 rad/s on v0.9.45 and 19.7 m and 0.81 rad/s on Jolt.
        /// </summary>
        [Category("UpgradeBaseline")]
        [Test]
        public void BaselineCarCircle([Values(1, 2)] int mode)
        {
            JoltPrim car = MakeTheCar();
            car.SetVehicleVectorParam(VectorParams.VehicleLinearMotorDirection, new Vector3(8f, 0f, 0f));
            if (mode == 1) car.SetVehicleVectorParam(VectorParams.VehicleAngularMotorDecayTimescale, new Vector3(120f, 120f, 120f));
            car.SetVehicleVectorParam(VectorParams.VehicleAngularMotorDirection, new Vector3(0f, 0f, 1f));
            WaitFor(car);

            for (int i = 0; i < (int)(4f / JoltScene.TIMESTEP_IN_SECONDS); i++)   // into the circle
            {
                if (mode == 2 && i % 7 == 0) car.SetVehicleVectorParam(VectorParams.VehicleAngularMotorDirection, new Vector3(0f, 0f, 1f));
                Step(1);
            }

            List<Vector3> path = new List<Vector3>();
            List<double> headings = new List<double>();
            List<float> speeds = new List<float>();
            for (int i = 0; i < (int)(10f / JoltScene.TIMESTEP_IN_SECONDS); i++)
            {
                if (mode == 2 && i % 7 == 0) car.SetVehicleVectorParam(VectorParams.VehicleAngularMotorDirection, new Vector3(0f, 0f, 1f));
                Step(1);
                Vector3 p = Vector3.Zero, v = Vector3.Zero;
                Quaternion r = Quaternion.Identity;
                RunSync(scene => { p = car.Position; r = car.Rotation; v = car.BodyLinearVelocity; });
                path.Add(p);
                headings.Add(YawOf(r));
                speeds.Add(new Vector3(v.X, v.Y, 0f).Length());
            }

            // The yaw rate: the heading's total change, unwrapped, over the window.
            double turned = 0.0;
            for (int i = 1; i < headings.Count; i++)
            {
                double d = headings[i] - headings[i - 1];
                while (d > Math.PI) d -= 2 * Math.PI;
                while (d < -Math.PI) d += 2 * Math.PI;
                turned += d;
            }

            double window = (path.Count - 1) * JoltScene.TIMESTEP_IN_SECONDS;
            double yawRate = turned / window;

            // Kasa's algebraic circle fit: x^2 + y^2 + D x + E y + F = 0, so the centre is (-D/2, -E/2) and the radius sqrt(D^2/4 + E^2/4 - F).
            double mx = path.Average(p => (double)p.X), my = path.Average(p => (double)p.Y);
            double suu = 0, suv = 0, svv = 0, suuu = 0, svvv = 0, suvv = 0, svuu = 0;
            foreach (Vector3 p in path)
            {
                double u = p.X - mx, v = p.Y - my;
                suu += u * u; suv += u * v; svv += v * v; suuu += u * u * u; svvv += v * v * v; suvv += u * v * v; svuu += v * u * u;
            }

            double det = suu * svv - suv * suv;
            double uc = (0.5 * (suuu + suvv) * svv - 0.5 * (svvv + svuu) * suv) / det;
            double vc = (0.5 * (svvv + svuu) * suu - 0.5 * (suuu + suvv) * suv) / det;
            double radius = Math.Sqrt(uc * uc + vc * vc + (suu + svv) / path.Count);

            Report("car-circle-" + mode, "yaw_rate_rad_s", yawRate, 0.005);
            Report("car-circle-" + mode, "diameter_m", 2 * radius, 0.2);
            Report("car-circle-" + mode, "speed_mps_mean", speeds.Average());
            Report("car-circle-" + mode, "heading_turned_rad", turned);
            Report("car-circle-" + mode, "x_extent_m", path.Max(p => p.X) - path.Min(p => p.X));
            Report("car-circle-" + mode, "y_extent_m", path.Max(p => p.Y) - path.Min(p => p.Y));
            Report("car-circle-" + mode, "z_mean_m", path.Average(p => p.Z));
        }

        // ---- an avatar on foot ----

        /// <summary>A viewer holds the forward key (walking, or running) for 6 s on level terrain: where the avatar is after 1, 2, 3 and 6 s, the speed it reaches and the time it takes to reach 95% of it.</summary>
        [Category("UpgradeBaseline")]
        [Test]
        public void BaselineAvatarWalkAndRun([Values(false, true)] bool run)
        {
            JoltCharacter avatar = AddStandingAvatar(100f, 128f);
            avatar.SetAlwaysRun = run;
            float startX = Where(avatar).X;
            avatar.Velocity = new Vector3(WalkInput, 0f, 0f);
            List<Sample> samples = Record(avatar, 6f);
            string name = run ? "avatar-run" : "avatar-walk";

            foreach (float t in new[] { 1f, 2f, 3f, 6f })
                Report(name, "x_at_" + t.ToString("0", CultureInfo.InvariantCulture) + "s_m", samples[(int)Math.Round(t / JoltScene.TIMESTEP_IN_SECONDS) - 1].Position.X - startX);

            Vector3 speed = AchievedVelocity(samples, samples.Count - 41, 40);
            Report(name, "speed_mps", speed.X);
            Report(name, "z_m", samples.Last().Position.Z);
            int reached = samples.FindIndex(x => AchievedVelocity(samples, Math.Max(0, samples.IndexOf(x) - 8), Math.Min(8, samples.IndexOf(x))).X >= 0.95f * speed.X);
            Report(name, "seconds_to_95pct", samples[Math.Max(0, reached)].T, 0.06);
        }

        /// <summary>The avatar walks east for 3 s at a step of each height (a box 4 m wide): where it ends and how high. Up to 0.45 m is climbed, above is a wall.</summary>
        [Category("UpgradeBaseline")]
        [Test]
        public void BaselineAvatarStepUp([Values(0.15f, 0.25f, 0.35f, 0.42f, 0.5f, 0.7f)] float height)
        {
            AddBox(new Vector3(104.5f, 128f, Ground + height / 2f), new Vector3(1f, 4f, height), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            JoltCharacter avatar = AddStandingAvatar(102f, 128f);
            avatar.Velocity = new Vector3(WalkInput, 0f, 0f);
            Seconds(3f);
            string name = "avatar-step-" + height.ToString("0.00", CultureInfo.InvariantCulture);
            Report(name, "x_m", Where(avatar).X);
            Report(name, "z_m", Where(avatar).Z);
        }

        /// <summary>The avatar walks east for 4 s up a slab (a tilted box) of each angle that starts on the ground at x = 104: how far along and how high. Slopes up to 65 degrees are walked, steeper are not.</summary>
        [Category("UpgradeBaseline")]
        [Test]
        public void BaselineAvatarSlope([Values(15f, 30f, 45f, 55f, 62f, 68f, 75f)] float degrees)
        {
            float angle = degrees * (float)Math.PI / 180f;
            float length = 20f, thickness = 0.5f;
            Quaternion pitch = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -angle);
            Vector3 alongTop = new Vector3((float)Math.Cos(angle), 0f, (float)Math.Sin(angle));
            Vector3 up = new Vector3(-(float)Math.Sin(angle), 0f, (float)Math.Cos(angle));
            Vector3 centre = new Vector3(104f, 128f, Ground) + alongTop * (length / 2f) - up * (thickness / 2f);
            AddBox(centre, new Vector3(length, 6f, thickness), JoltScene.AddPrimShapeFlags.FromSceneStartup, rotation: pitch);
            JoltCharacter avatar = AddStandingAvatar(101f, 128f);
            avatar.Velocity = new Vector3(WalkInput, 0f, 0f);
            Seconds(4f);
            string name = "avatar-slope-" + degrees.ToString("0", CultureInfo.InvariantCulture);
            Report(name, "x_m", Where(avatar).X);
            Report(name, "z_m", Where(avatar).Z);
        }

        /// <summary>A staircase of eight 0.2 m risers and 0.5 m treads, walked for 8 s: where the avatar ends, and how high.</summary>
        [Category("UpgradeBaseline")]
        [Test]
        public void BaselineAvatarStaircase([Values(false, true)] bool run)
        {
            for (int i = 0; i < 8; i++)
                AddBox(new Vector3(104.25f + 0.5f * i, 128f, Ground + 0.1f * (i + 1)), new Vector3(0.5f, 3f, 0.2f * (i + 1)), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            JoltCharacter avatar = AddStandingAvatar(102f, 128f);
            avatar.SetAlwaysRun = run;
            avatar.Velocity = new Vector3(WalkInput, 0f, 0f);
            Seconds(8f);
            string name = run ? "avatar-stairs-run" : "avatar-stairs-walk";
            Report(name, "x_m", Where(avatar).X);
            Report(name, "z_m", Where(avatar).Z);
        }

        /// <summary>The mesh ramp of the walk field (10 m, 4.6 degrees) walked up for 3.3 s and down for 3.3 s, as a mesh and as a prim: the heights at the end of each.</summary>
        [Category("UpgradeBaseline")]
        [Test]
        public void BaselineAvatarGentleRamp([Values(RampKind.Prim, RampKind.Mesh)] RampKind kind)
        {
            Slope slope = AddGentleRamp(kind);
            List<Sample> up = WalkOverSlope(slope, out List<Sample> down, 0);
            string name = "avatar-ramp-" + kind;
            Report(name, "up_x_m", up.Last().Position.X);
            Report(name, "up_z_m", up.Last().Position.Z);
            Report(name, "down_x_m", down.Last().Position.X);
            Report(name, "down_z_m", down.Last().Position.Z);
        }

        /// <summary>A standing jump and a running jump of each body: the apex, the time in the air (frames off the ground) and the distance gone.</summary>
        [Category("UpgradeBaseline")]
        [Test]
        public void BaselineAvatarJump([Values(0, 1, 2)] int bodyIndex, [Values(false, true)] bool running)
        {
            var body = ClimbBodies[bodyIndex];
            JoltCharacter avatar = StandAvatar(body, 100f, 128f);
            avatar.SetAlwaysRun = false;
            Vector3 start = Where(avatar);
            if (running) avatar.Velocity = new Vector3(WalkInput, 0f, 0f);
            Seconds(1f);
            start = Where(avatar);
            avatar.Jump(JumpSpeedOf(body));
            float apex = 0f;
            int airborne = 0;
            for (int i = 0; i < 120; i++)
            {
                Step(1);
                apex = Math.Max(apex, Where(avatar).Z - start.Z);
                if (!avatar.CollidingGround) airborne++;
            }

            string name = "avatar-jump-" + bodyIndex + (running ? "-running" : "-standing");
            Report(name, "apex_m", apex);
            Report(name, "seconds_off_ground", airborne * JoltScene.TIMESTEP_IN_SECONDS, 0.04);
            Report(name, "distance_m", Where(avatar).X - start.X);
            Report(name, "z_end_m", Where(avatar).Z - start.Z);
        }

        /// <summary>A jump at a ledge for each body and each of the four heights of ADR physics/0009: where the avatar ends (x, y, z), the time of the press to the end and the time climbing.</summary>
        [Category("UpgradeBaseline")]
        [Test]
        public void BaselineLedgeClimb([Values(0, 1, 2)] int bodyIndex, [Values(0, 1, 2, 3)] int kind)
        {
            var body = ClimbBodies[bodyIndex];
            float top = TopFor(body, kind);
            Ledge(top);
            JoltCharacter avatar = ClimbAvatar(body);
            Vector3 start = Where(avatar);
            Press(avatar, body);
            ClimbRun run = RunTheClimb(avatar);
            string name = "climb-" + bodyIndex + "-" + kind;
            Report(name, "finished", run.Finished ? 1 : 0, 0);
            Report(name, "dx_m", Where(avatar).X - start.X);
            Report(name, "dy_m", Where(avatar).Y - start.Y);
            Report(name, "z_m", Where(avatar).Z);
            Report(name, "seconds_from_press", run.SecondsFromThePress, 0.04);
            Report(name, "seconds_climbing", run.SecondsClimbing, 0.04);
            Report(name, "frames", run.Path.Count, 2);
            Report(name, "max_z_m", run.Path.Max(p => p.Z));
        }

        // ---- bodies at rest, falling, bouncing, sliding ----

        /// <summary>A 0.5 m wood cube dropped from 5 m and a 0.5 m ball dropped from 3 m: the time of the first touch, the height of the first bounce and where each rests.</summary>
        [Category("UpgradeBaseline")]
        [Test]
        public void BaselineDropAndBounce()
        {
            JoltPrim cube = AddPhysicalBox(new Vector3(100f, 100f, Ground + 5.25f), new Vector3(0.5f, 0.5f, 0.5f), Material.WOOD);
            JoltPrim ball = AddPhysicalSphere(new Vector3(110f, 100f, Ground + 3.25f), 0.5f, Material.RUBBER);
            WaitFor(cube, ball);
            float cubeTouch = -1f, ballTouch = -1f, ballRise = 0f, ballLow = float.MaxValue;
            for (int i = 0; i < 400; i++)
            {
                Step(1);
                float t = (i + 1) * JoltScene.TIMESTEP_IN_SECONDS;
                float cz = PositionOf(cube).Z, bz = PositionOf(ball).Z;
                if (cubeTouch < 0 && cz <= Ground + 0.26f) cubeTouch = t;
                if (ballTouch < 0 && bz <= Ground + 0.26f) ballTouch = t;
                if (ballTouch >= 0)
                {
                    ballLow = Math.Min(ballLow, bz);
                    ballRise = Math.Max(ballRise, bz - ballLow);
                }
            }

            Report("drop", "cube_first_touch_s", cubeTouch, 0.04);
            Report("drop", "cube_rest_z_m", PositionOf(cube).Z);
            Report("drop", "ball_first_touch_s", ballTouch, 0.04);
            Report("drop", "ball_bounce_m", ballRise);
            Report("drop", "ball_x_end_m", PositionOf(ball).X);
            Report("drop", "ball_z_end_m", PositionOf(ball).Z);
        }

        /// <summary>A 1 m wood cube on a 35 degree wood slab (it slides) and on a 20 degree one (it holds): how far it has gone along the slope after 3 s.</summary>
        [Category("UpgradeBaseline")]
        [Test]
        public void BaselineSlide([Values(20f, 35f)] float degrees)
        {
            float angle = degrees * (float)Math.PI / 180f;
            Quaternion pitch = Quaternion.CreateFromAxisAngle(Vector3.UnitY, angle);   // rising toward -x: the cube slides toward +x
            Vector3 down = new Vector3((float)Math.Cos(angle), 0f, -(float)Math.Sin(angle));
            Vector3 up = new Vector3((float)Math.Sin(angle), 0f, (float)Math.Cos(angle));
            Vector3 centre = new Vector3(100f, 128f, Ground + 12f);
            AddBox(centre, new Vector3(20f, 8f, 0.5f), JoltScene.AddPrimShapeFlags.FromSceneStartup, Material.WOOD, pitch);
            Vector3 onTop = centre + up * (0.25f + 0.5f);
            JoltPrim cube = AddPhysicalBox(onTop, new Vector3(1f, 1f, 1f), Material.WOOD);
            cube.Rotation = pitch;
            WaitFor(cube);
            Vector3 start = PositionOf(cube);
            Seconds(3f);
            Vector3 end = PositionOf(cube);
            string name = "slide-" + degrees.ToString("0", CultureInfo.InvariantCulture);
            Report(name, "along_m", Vector3.Dot(end - start, down));
            Report(name, "x_m", end.X - start.X);
            Report(name, "z_m", end.Z - start.Z);
        }

        /// <summary>A stack of ten touching 0.5 m wood cubes at a fixed step for 8 s, and a pile of twenty cubes dropped one over another: the top of the stack and the pile's heights. The stack's sideways drift and the pile are chaotic (a pin of the engine, not a measurement): they are printed and held to physical bounds only; the stack's standing height is asserted.</summary>
        [Category("UpgradeBaseline")]
        [Test]
        public void BaselineStackAndPile()
        {
            List<JoltPrim> stack = new List<JoltPrim>();
            for (int i = 0; i < 10; i++)
                stack.Add(AddPhysicalBox(new Vector3(100f, 100f, Ground + 0.25f + 0.5f * i), new Vector3(0.5f, 0.5f, 0.5f), Material.WOOD));
            List<JoltPrim> pile = new List<JoltPrim>();
            for (int i = 0; i < 20; i++)
                pile.Add(AddPhysicalBox(new Vector3(120f + 0.05f * (i % 3), 100f + 0.04f * (i % 5), Ground + 0.6f + 0.6f * i), new Vector3(0.5f, 0.5f, 0.5f), Material.WOOD));
            WaitFor(stack.Concat(pile).ToArray());
            Seconds(8f);
            Report("stack", "top_z_m", stack.Max(b => PositionOf(b).Z));
            // The stack's sideways drift and the pile's heights and spread are chaotic: another native build or libm moves them by metres (Jolt 5.7.0 moved the pile's max_z by -0.50 m and its spread_x by
            // -3.06 m). They are printed for comparison and held to what physics allows, not to the recorded values.
            double drift_x = PositionOf(stack.Last()).X - 100f, drift_y = PositionOf(stack.Last()).Y - 100f;
            double sum_z = pile.Sum(b => (double)PositionOf(b).Z), max_z = pile.Max(b => PositionOf(b).Z);
            double spread_x = pile.Max(b => PositionOf(b).X) - pile.Min(b => PositionOf(b).X);
            double minPileZ = pile.Min(b => PositionOf(b).Z), minStackZ = stack.Min(b => PositionOf(b).Z);
            double fastest = 0.0;
            RunSync(scene => { foreach (JoltPrim b in stack.Concat(pile)) fastest = Math.Max(fastest, b.Velocity.Length()); });
            PrintOnly("stack", "top_x_m", drift_x);
            PrintOnly("stack", "top_y_m", drift_y);
            PrintOnly("pile", "sum_z_m", sum_z);
            PrintOnly("pile", "max_z_m", max_z);
            PrintOnly("pile", "spread_x_m", spread_x);
            PrintOnly("pile", "fastest_m_s", fastest);

            // The top cube's centre stands 4.5 m over the first's, so a toppled stack's top is at most 4.5 m (plus a cube) from where it started, sideways; the drift is within the 5 m a stack of ten can reach.
            Assert.That(Math.Abs(drift_x), Is.LessThan(5.0), "the stack's top is no further from its foot than the stack is tall");
            Assert.That(Math.Abs(drift_y), Is.LessThan(5.0), "the stack's top is no further from its foot than the stack is tall");
            // Nothing fell through the ground: a cube's centre is at least half a cube (0.25 m) over it, less a little for the contact's give.
            Assert.That(minStackZ, Is.GreaterThan(Ground + 0.2), "no cube of the stack went through the ground");
            Assert.That(minPileZ, Is.GreaterThan(Ground + 0.2), "no cube of the pile went through the ground");
            // Twenty cubes dropped from a column 12 m high cannot end higher than the same twenty perfectly stacked (the 20th's centre at 0.25 + 19 x 0.5 = 9.75 m over the ground), whatever their scatter.
            Assert.That(max_z, Is.LessThan(Ground + 9.75 + 0.1), "the pile has not stacked itself higher than twenty cubes one on another");
            Assert.That(sum_z, Is.LessThan(20 * (Ground + 0.25) + 0.5 * 190 + 0.1 * 20), "the pile's cubes are no higher together than in one column");
            Assert.That(sum_z, Is.GreaterThan(20 * (Ground + 0.2)), "the pile's cubes are no lower than lying on the ground");
            // After 8 s the stack and the pile are at rest, or sliding no faster than a settling contact does.
            Assert.That(fastest, Is.LessThan(0.5), "the stack and the pile are at rest after 8 s");
        }

        /// <summary>Prints a value as <see cref="Report"/> does, and asserts nothing: for a chaotic value that is not worth asserting.</summary>
        private static void PrintOnly(string scenario, string metric, double value)
        {
            TestContext.Out.WriteLine("D1\t" + scenario + "\t" + metric + "\t" + value.ToString("R", CultureInfo.InvariantCulture));
        }

        /// <summary>A 0.5 m wood ball sent at 3 m/s along the terrain (rolling resistance), and the avatar walking into a 0.3 m ball: where each is after 4 s.</summary>
        [Category("UpgradeBaseline")]
        [Test]
        public void BaselineRollAndPush()
        {
            JoltPrim ball = AddPhysicalSphere(new Vector3(100f, 100f, Ground + 0.25f), 0.5f, Material.WOOD);
            JoltPrim small = AddPhysicalSphere(new Vector3(103f, 128f, Ground + 0.15f), 0.3f, OfDensity(500f));
            WaitFor(ball, small);
            RunSync(scene => scene.World.Bodies.SetLinearVelocity(ball.Body, new System.Numerics.Vector3(3f, 0f, 0f)));
            JoltCharacter avatar = AddStandingAvatar(100f, 128f);
            avatar.Velocity = new Vector3(WalkInput, 0f, 0f);
            Seconds(4f);
            Report("roll", "x_m", PositionOf(ball).X - 100f);
            Report("push", "avatar_x_m", Where(avatar).X);
            Report("push", "ball_x_m", PositionOf(small).X);
            Report("push", "ball_y_m", PositionOf(small).Y - 128f);
        }
    }
}

namespace Halcyon.Physics.Tests
{
    /// <summary>The values <see cref="JoltPrimTests"/>' upgrade baseline gives on JoltPhysicsSharp 2.30 (Jolt 5.7.0, Linux x64), recorded 2026-12-06, key <c>scenario|metric</c>.</summary>
    internal static class UpgradeBaselineValues
    {
        public static readonly System.Collections.Generic.Dictionary<string, double> Table = new System.Collections.Generic.Dictionary<string, double>
        {
            ["avatar-jump-0-running|apex_m"] = 0.3039417266845703,
            ["avatar-jump-0-running|distance_m"] = 6.905158996582031,
            ["avatar-jump-0-running|seconds_off_ground"] = 0.4949999749660492,
            ["avatar-jump-0-running|z_end_m"] = 0.0,
            ["avatar-jump-0-standing|apex_m"] = 0.30396461486816406,
            ["avatar-jump-0-standing|distance_m"] = 0.0,
            ["avatar-jump-0-standing|seconds_off_ground"] = 0.47999998927116394,
            ["avatar-jump-0-standing|z_end_m"] = 0.0,
            ["avatar-jump-1-running|apex_m"] = 0.503662109375,
            ["avatar-jump-1-running|distance_m"] = 6.908966064453125,
            ["avatar-jump-1-running|seconds_off_ground"] = 0.675000011920929,
            ["avatar-jump-1-running|z_end_m"] = 0.0,
            ["avatar-jump-1-standing|apex_m"] = 0.5036792755126953,
            ["avatar-jump-1-standing|distance_m"] = 0.0,
            ["avatar-jump-1-standing|seconds_off_ground"] = 0.6599999666213989,
            ["avatar-jump-1-standing|z_end_m"] = 0.0,
            ["avatar-jump-2-running|apex_m"] = 0.7029762268066406,
            ["avatar-jump-2-running|distance_m"] = 6.910331726074219,
            ["avatar-jump-2-running|seconds_off_ground"] = 0.7949999570846558,
            ["avatar-jump-2-running|z_end_m"] = 0.0,
            ["avatar-jump-2-standing|apex_m"] = 0.7029857635498047,
            ["avatar-jump-2-standing|distance_m"] = 0.0,
            ["avatar-jump-2-standing|seconds_off_ground"] = 0.7799999713897705,
            ["avatar-jump-2-standing|z_end_m"] = 0.0,
            ["avatar-ramp-Mesh|down_x_m"] = 169.40985107421875,
            ["avatar-ramp-Mesh|down_z_m"] = 20.78000831604004,
            ["avatar-ramp-Mesh|up_x_m"] = 181.616943359375,
            ["avatar-ramp-Mesh|up_z_m"] = 21.470043182373047,
            ["avatar-ramp-Prim|down_x_m"] = 169.4123992919922,
            ["avatar-ramp-Prim|down_z_m"] = 20.78000831604004,
            ["avatar-ramp-Prim|up_x_m"] = 181.61947631835938,
            ["avatar-ramp-Prim|up_z_m"] = 21.470243453979492,
            ["avatar-run|seconds_to_95pct"] = 0.8849999904632568,
            ["avatar-run|speed_mps"] = 7.679749965667725,
            ["avatar-run|x_at_1s_m"] = 4.514312744140625,
            ["avatar-run|x_at_2s_m"] = 12.117515563964844,
            ["avatar-run|x_at_3s_m"] = 19.720718383789062,
            ["avatar-run|x_at_6s_m"] = 42.76023864746094,
            ["avatar-run|z_m"] = 20.780010223388672,
            ["avatar-slope-15|x_m"] = 115.10000610351562,
            ["avatar-slope-15|z_m"] = 23.761821746826172,
            ["avatar-slope-30|x_m"] = 114.9832534790039,
            ["avatar-slope-30|z_m"] = 27.154443740844727,
            ["avatar-slope-45|x_m"] = 114.84407043457031,
            ["avatar-slope-45|z_m"] = 31.7131290435791,
            ["avatar-slope-55|x_m"] = 114.85649871826172,
            ["avatar-slope-55|z_m"] = 36.44453048706055,
            ["avatar-slope-62|x_m"] = 114.90218353271484,
            ["avatar-slope-62|z_m"] = 37.78962326049805,
            ["avatar-slope-68|x_m"] = 103.85498046875,
            ["avatar-slope-68|z_m"] = 20.780010223388672,
            ["avatar-slope-75|x_m"] = 103.83502197265625,
            ["avatar-slope-75|z_m"] = 20.820451736450195,
            ["avatar-stairs-run|x_m"] = 160.14476013183594,
            ["avatar-stairs-run|z_m"] = 20.780010223388672,
            ["avatar-stairs-walk|x_m"] = 131.5588836669922,
            ["avatar-stairs-walk|z_m"] = 20.780010223388672,
            ["avatar-step-0.15|x_m"] = 112.47390747070312,
            ["avatar-step-0.15|z_m"] = 20.780010223388672,
            ["avatar-step-0.25|x_m"] = 112.47376251220703,
            ["avatar-step-0.25|z_m"] = 20.780010223388672,
            ["avatar-step-0.35|x_m"] = 112.47388458251953,
            ["avatar-step-0.35|z_m"] = 20.780010223388672,
            ["avatar-step-0.42|x_m"] = 112.4561767578125,
            ["avatar-step-0.42|z_m"] = 20.780010223388672,
            ["avatar-step-0.50|x_m"] = 103.78500366210938,
            ["avatar-step-0.50|z_m"] = 20.780010223388672,
            ["avatar-step-0.70|x_m"] = 103.78500366210938,
            ["avatar-step-0.70|z_m"] = 20.780010223388672,
            ["avatar-walk|seconds_to_95pct"] = 0.6150000095367432,
            ["avatar-walk|speed_mps"] = 3.8398749828338623,
            ["avatar-walk|x_at_1s_m"] = 2.8761215209960938,
            ["avatar-walk|x_at_2s_m"] = 6.6775970458984375,
            ["avatar-walk|x_at_3s_m"] = 10.479072570800781,
            ["avatar-walk|x_at_6s_m"] = 21.998695373535156,
            ["avatar-walk|z_m"] = 20.780010223388672,
            ["car-circle-1|diameter_m"] = 19.040882136240683,
            ["car-circle-1|heading_turned_rad"] = 8.246977253214473,
            ["car-circle-1|speed_mps_mean"] = 7.827035903930664,
            ["car-circle-1|x_extent_m"] = 19.095352172851562,
            ["car-circle-1|yaw_rate_rad_s"] = 0.8267646843401524,
            ["car-circle-1|y_extent_m"] = 19.217979431152344,
            ["car-circle-1|z_mean_m"] = 20.248355865478516,
            ["car-circle-2|diameter_m"] = 19.384681604049455,
            ["car-circle-2|heading_turned_rad"] = 8.108620100683632,
            ["car-circle-2|speed_mps_mean"] = 7.8267693519592285,
            ["car-circle-2|x_extent_m"] = 19.519432067871094,
            ["car-circle-2|yaw_rate_rad_s"] = 0.8128942923133311,
            ["car-circle-2|y_extent_m"] = 19.607872009277344,
            ["car-circle-2|z_mean_m"] = 20.248291015625,
            ["car-straight|distance_10s_m"] = 86.55355834960938,
            ["car-straight|lateral_m"] = 0.00038909912109375,
            ["car-straight|speed_mps"] = 9.811026573181152,
            ["car-straight|yaw_deg"] = -3.338507561076155e-05,
            ["car-straight|z_m"] = 20.247976303100586,
            ["climb-0-0|dx_m"] = 0.5149993896484375,
            ["climb-0-0|dy_m"] = 0.0,
            ["climb-0-0|finished"] = 1.0,
            ["climb-0-0|frames"] = 60.0,
            ["climb-0-0|max_z_m"] = 21.185983657836914,
            ["climb-0-0|seconds_climbing"] = 0.8700000643730164,
            ["climb-0-0|seconds_from_press"] = 0.9000000357627869,
            ["climb-0-0|z_m"] = 21.135984420776367,
            ["climb-0-1|dx_m"] = 0.5149993896484375,
            ["climb-0-1|dy_m"] = 0.0,
            ["climb-0-1|finished"] = 1.0,
            ["climb-0-1|frames"] = 60.0,
            ["climb-0-1|max_z_m"] = 21.19455909729004,
            ["climb-0-1|seconds_climbing"] = 0.8700000643730164,
            ["climb-0-1|seconds_from_press"] = 0.9000000357627869,
            ["climb-0-1|z_m"] = 21.144559860229492,
            ["climb-0-2|dx_m"] = 0.5149993896484375,
            ["climb-0-2|dy_m"] = 0.0,
            ["climb-0-2|finished"] = 1.0,
            ["climb-0-2|frames"] = 70.0,
            ["climb-0-2|max_z_m"] = 21.376840591430664,
            ["climb-0-2|seconds_climbing"] = 1.0200001001358032,
            ["climb-0-2|seconds_from_press"] = 1.0500000715255737,
            ["climb-0-2|z_m"] = 21.326841354370117,
            ["climb-0-3|dx_m"] = 0.5149993896484375,
            ["climb-0-3|dy_m"] = 0.0,
            ["climb-0-3|finished"] = 1.0,
            ["climb-0-3|frames"] = 80.0,
            ["climb-0-3|max_z_m"] = 21.55304527282715,
            ["climb-0-3|seconds_climbing"] = 1.1700000762939453,
            ["climb-0-3|seconds_from_press"] = 1.2000000476837158,
            ["climb-0-3|z_m"] = 21.5030460357666,
            ["climb-1-0|dx_m"] = 0.5149993896484375,
            ["climb-1-0|dy_m"] = 0.0,
            ["climb-1-0|finished"] = 1.0,
            ["climb-1-0|frames"] = 52.0,
            ["climb-1-0|max_z_m"] = 21.31745719909668,
            ["climb-1-0|seconds_climbing"] = 0.7500000596046448,
            ["climb-1-0|seconds_from_press"] = 0.7800000309944153,
            ["climb-1-0|z_m"] = 21.267457962036133,
            ["climb-1-1|dx_m"] = 0.5149993896484375,
            ["climb-1-1|dy_m"] = 0.0,
            ["climb-1-1|finished"] = 1.0,
            ["climb-1-1|frames"] = 56.0,
            ["climb-1-1|max_z_m"] = 21.43360137939453,
            ["climb-1-1|seconds_climbing"] = 0.8100000619888306,
            ["climb-1-1|seconds_from_press"] = 0.8400000333786011,
            ["climb-1-1|z_m"] = 21.38360023498535,
            ["climb-1-2|dx_m"] = 0.5149993896484375,
            ["climb-1-2|dy_m"] = 0.0,
            ["climb-1-2|finished"] = 1.0,
            ["climb-1-2|frames"] = 70.0,
            ["climb-1-2|max_z_m"] = 21.735401153564453,
            ["climb-1-2|seconds_climbing"] = 1.0200001001358032,
            ["climb-1-2|seconds_from_press"] = 1.0500000715255737,
            ["climb-1-2|z_m"] = 21.685400009155273,
            ["climb-1-3|dx_m"] = 0.5149993896484375,
            ["climb-1-3|dy_m"] = 0.0,
            ["climb-1-3|finished"] = 1.0,
            ["climb-1-3|frames"] = 82.0,
            ["climb-1-3|max_z_m"] = 22.02713966369629,
            ["climb-1-3|seconds_climbing"] = 1.2000000476837158,
            ["climb-1-3|seconds_from_press"] = 1.2300000190734863,
            ["climb-1-3|z_m"] = 21.977140426635742,
            ["climb-2-0|dx_m"] = 0.5149993896484375,
            ["climb-2-0|dy_m"] = 0.0,
            ["climb-2-0|finished"] = 1.0,
            ["climb-2-0|frames"] = 52.0,
            ["climb-2-0|max_z_m"] = 21.44879722595215,
            ["climb-2-0|seconds_climbing"] = 0.7500000596046448,
            ["climb-2-0|seconds_from_press"] = 0.7800000309944153,
            ["climb-2-0|z_m"] = 21.3987979888916,
            ["climb-2-1|dx_m"] = 0.5149993896484375,
            ["climb-2-1|dy_m"] = 0.0,
            ["climb-2-1|finished"] = 1.0,
            ["climb-2-1|frames"] = 60.0,
            ["climb-2-1|max_z_m"] = 21.672401428222656,
            ["climb-2-1|seconds_climbing"] = 0.8700000643730164,
            ["climb-2-1|seconds_from_press"] = 0.9000000357627869,
            ["climb-2-1|z_m"] = 21.622400283813477,
            ["climb-2-2|dx_m"] = 0.5149993896484375,
            ["climb-2-2|dy_m"] = 0.0,
            ["climb-2-2|finished"] = 1.0,
            ["climb-2-2|frames"] = 74.0,
            ["climb-2-2|max_z_m"] = 22.09360122680664,
            ["climb-2-2|seconds_climbing"] = 1.0800000429153442,
            ["climb-2-2|seconds_from_press"] = 1.1100000143051147,
            ["climb-2-2|z_m"] = 22.04360008239746,
            ["climb-2-3|dx_m"] = 0.5149993896484375,
            ["climb-2-3|dy_m"] = 0.0,
            ["climb-2-3|finished"] = 1.0,
            ["climb-2-3|frames"] = 88.0,
            ["climb-2-3|max_z_m"] = 22.500761032104492,
            ["climb-2-3|seconds_climbing"] = 1.290000081062317,
            ["climb-2-3|seconds_from_press"] = 1.3200000524520874,
            ["climb-2-3|z_m"] = 22.450761795043945,
            ["drop|ball_bounce_m"] = 0.7849216461181641,
            ["drop|ball_first_touch_s"] = 0.7799999713897705,
            ["drop|ball_x_end_m"] = 109.999755859375,
            ["drop|ball_z_end_m"] = 20.249862670898438,
            ["drop|cube_first_touch_s"] = 1.0049999952316284,
            ["drop|cube_rest_z_m"] = 20.25000762939453,
            ["push|avatar_x_m"] = 114.30964660644531,
            ["push|ball_x_m"] = 104.42474365234375,
            ["push|ball_y_m"] = -0.02820587158203125,
            ["roll|x_m"] = 6.233184814453125,
            ["slide-20|along_m"] = 0.19436895847320557,
            ["slide-20|x_m"] = 0.13443756103515625,
            ["slide-20|z_m"] = -0.19893264770507812,
            ["slide-35|along_m"] = 10.944048881530762,
            ["slide-35|x_m"] = 8.800834655761719,
            ["slide-35|z_m"] = -6.511472702026367,
            ["stack|top_z_m"] = 24.731861114501953,
        };
    }
}
