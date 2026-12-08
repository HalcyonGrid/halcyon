/*
 * Copyright (c) InWorldz Halcyon Developers
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Physics.Manager;
using Halcyon.Physics.Manager.Vehicle;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// How a vehicle looks to a viewer (brief 123, item A7 part a). A viewer holds the last terse update it was sent for a vehicle and moves the vehicle on from it by the update's velocity and
    /// angular velocity until the next one lands. <see cref="FollowTheVehicle"/> plays that viewer against the true track: every time the physics asks for an update (what the region
    /// sends: <see cref="PhysicsActor.OnRequestTerseUpdate"/>) the viewer takes the values the region would gather, and after every step it extrapolates and measures how far it is from the body.
    /// </summary>
    public partial class JoltPrimTests
    {
        /// <summary>What a viewer saw of a vehicle over a window.</summary>
        private sealed class ViewerFollowing
        {
            public double Seconds;
            public int Updates;
            public double MaxGap;
            public double MaxPositionError;           // linear extrapolation: position + velocity * time, m
            public double MaxPositionErrorWithAcceleration;   // with the update's acceleration as well, m
            public double MaxRotationError;           // rotation turned on by the update's angular velocity, rad
            public double UpdatesPerSecond { get { return Seconds > 0 ? Updates / Seconds : 0; } }
        }

        /// <summary>
        /// Plays a viewer for <paramref name="window"/> seconds of the vehicle's motion, from <paramref name="settle"/> seconds after it is given: a step is 15 ms of the simulated clock
        /// (<paramref name="paced"/>: and 15 ms of the wall clock too, which the rules that read the real time need).
        /// </summary>
        private ViewerFollowing FollowTheVehicle(JoltPrim vehicle, float settle, float window, bool paced = false)
        {
            object gate = new object();
            double now = 0.0;
            bool have = false;
            double updateTime = 0.0;
            Vector3 up = Vector3.Zero, uv = Vector3.Zero, ua = Vector3.Zero, uw = Vector3.Zero;
            Quaternion uq = Quaternion.Identity;
            ViewerFollowing result = new ViewerFollowing();
            double lastUpdateAt = double.NaN;
            bool measuring = false;

            vehicle.OnRequestTerseUpdate += () =>
            {
                lock (gate)
                {
                    Vector3 p, v, a, w;
                    Quaternion q;
                    vehicle.GatherTerseUpdate(out p, out q, out v, out a, out w);
                    up = p; uq = q; uv = v; ua = a; uw = w;
                    updateTime = now;
                    have = true;
                    if (measuring)
                    {
                        result.Updates++;
                        if (!double.IsNaN(lastUpdateAt)) result.MaxGap = Math.Max(result.MaxGap, now - lastUpdateAt);
                        lastUpdateAt = now;
                    }
                }
            };

            int frames = (int)Math.Ceiling((settle + window) / JoltScene.TIMESTEP_IN_SECONDS);
            int first = (int)Math.Ceiling(settle / JoltScene.TIMESTEP_IN_SECONDS);
            for (int i = 0; i < frames; i++)
            {
                lock (gate)
                {
                    now = (i + 1) * (double)JoltScene.TIMESTEP_IN_SECONDS;
                    measuring = i >= first;
                    if (i == first) lastUpdateAt = have ? updateTime : double.NaN;
                }

                Step(1);
                if (paced) Thread.Sleep(15);

                Vector3 truePosition = Vector3.Zero;
                Quaternion trueRotation = Quaternion.Identity;
                RunSync(scene => { truePosition = vehicle.Position; trueRotation = vehicle.Rotation; });

                lock (gate)
                {
                    if (!measuring || !have) continue;

                    double dt = now - updateTime;
                    Vector3 linear = up + uv * (float)dt;
                    Vector3 accelerated = linear + ua * (float)(0.5 * dt * dt);
                    result.MaxPositionError = Math.Max(result.MaxPositionError, (truePosition - linear).Length());
                    result.MaxPositionErrorWithAcceleration = Math.Max(result.MaxPositionErrorWithAcceleration, (truePosition - accelerated).Length());
                    result.MaxRotationError = Math.Max(result.MaxRotationError, RotationError(trueRotation, uq, uw, dt));
                    if (!double.IsNaN(lastUpdateAt)) result.MaxGap = Math.Max(result.MaxGap, now - lastUpdateAt);
                }
            }

            result.Seconds = window;
            return result;
        }

        /// <summary>The angle, in radians, between the vehicle's rotation and what a viewer holding <paramref name="sent"/> and the world-frame angular velocity <paramref name="spin"/> for <paramref name="dt"/> seconds shows.</summary>
        private static double RotationError(Quaternion actual, Quaternion sent, Vector3 spin, double dt)
        {
            double speed = spin.Length();
            Quaternion shown = sent;
            if (speed > 1e-6)
            {
                Quaternion turn = Quaternion.CreateFromAxisAngle(spin / (float)speed, (float)(speed * dt));
                shown = turn * sent;   // the world-frame turn after the sent rotation, in LibreMetaverse's order (pinned by RotationErrorTurnsTheWorldFrameWay)
            }

            double dot = Math.Abs(actual.X * shown.X + actual.Y * shown.Y + actual.Z * shown.Z + actual.W * shown.W) / Math.Sqrt(
                (actual.X * actual.X + actual.Y * actual.Y + actual.Z * actual.Z + actual.W * actual.W) *
                (shown.X * shown.X + shown.Y * shown.Y + shown.Z * shown.Z + shown.W * shown.W));
            return 2.0 * Math.Acos(Math.Min(1.0, dot));
        }

        /// <summary>The convention of <see cref="RotationError"/>: a body turning at a steady rate about the world's z axis is shown where it is by the angular velocity the update carries.</summary>
        [Test]
        public void RotationErrorTurnsTheWorldFrameWay()
        {
            Quaternion sent = Quaternion.CreateFromAxisAngle(new Vector3(1f, 0f, 0f), 0.4f);
            Vector3 spin = new Vector3(0f, 0f, 0.7f);
            Quaternion world = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.7f);
            Quaternion expected = world * sent;
            Assert.That(RotationError(expected, sent, spin, 1.0), Is.LessThan(1e-3), "a turn about the world's z axis, composed as the viewer composes it");
            Quaternion other = sent * world;
            Assert.That(RotationError(other, sent, spin, 1.0), Is.GreaterThan(0.1), "the other order is a different rotation, so the order is pinned");
        }

        // ---- the scenarios ----

        /// <summary>The harness's hovering sled (tests/Halcyon.ViewerTests/crossing-vehicle.lsl): a sled on a held height with its rotation locked and the linear motor at <paramref name="speed"/> along x.</summary>
        private JoltPrim MakeTheSled(float speed, float motorTimescale = 1f)
        {
            m_frame = 1;
            JoltPrim sled = AddBox(new Vector3(100f, 100f, Ground + 5f), new Vector3(3f, 1.5f, 0.5f), JoltScene.AddPrimShapeFlags.Physical);
            Seconds(0.5f);
            sled.SetVehicleType(VehicleType.Sled);
            sled.SetBuoyancy(1.0f);
            sled.LockAngularMotion(new Vector3(1f, 1f, 1f));
            sled.SetVehicleFlags(VehicleFlags.HoverGlobalHeight);
            WaitFor(sled);
            sled.SetVehicleFloatParam(FloatParams.VehicleHoverHeight, PositionOf(sled).Z);
            sled.SetVehicleFloatParam(FloatParams.VehicleHoverEfficiency, 1f);
            sled.SetVehicleFloatParam(FloatParams.VehicleHoverTimescale, 0.3f);
            sled.SetVehicleVectorParam(VectorParams.VehicleLinearMotorTimescale, new Vector3(motorTimescale, motorTimescale, motorTimescale));
            sled.SetVehicleVectorParam(VectorParams.VehicleLinearMotorDecayTimescale, new Vector3(1000f, 1000f, 1000f));
            sled.SetVehicleVectorParam(VectorParams.VehicleAngularFrictionTimescale, new Vector3(0.1f, 0.1f, 0.1f));
            sled.SetVehicleVectorParam(VectorParams.VehicleLinearMotorDirection, new Vector3(speed, 0f, 0f));
            WaitFor(sled);
            return sled;
        }

        private static void Say(string scenario, ViewerFollowing seen)
        {
            TestContext.Out.WriteLine("A7U\t" + scenario + "\tupdates_per_s=" + seen.UpdatesPerSecond.ToString("F2", CultureInfo.InvariantCulture)
                + "\tmax_gap_s=" + seen.MaxGap.ToString("F3", CultureInfo.InvariantCulture)
                + "\tmax_pos_err_m=" + seen.MaxPositionError.ToString("F3", CultureInfo.InvariantCulture)
                + "\tmax_pos_err_with_accel_m=" + seen.MaxPositionErrorWithAcceleration.ToString("F3", CultureInfo.InvariantCulture)
                + "\tmax_rot_err_rad=" + seen.MaxRotationError.ToString("F4", CultureInfo.InvariantCulture));
        }

        private ViewerFollowing SteadyStraight(bool paced)
        {
            JoltPrim sled = MakeTheSled(10f);
            return FollowTheVehicle(sled, 10f, 6f, paced);
        }

        private ViewerFollowing SteadyCircle(bool paced)
        {
            JoltPrim car = MakeTheCar();
            car.SetVehicleVectorParam(VectorParams.VehicleLinearMotorDirection, new Vector3(8f, 0f, 0f));
            car.SetVehicleVectorParam(VectorParams.VehicleAngularMotorDecayTimescale, new Vector3(120f, 120f, 120f));
            car.SetVehicleVectorParam(VectorParams.VehicleAngularMotorDirection, new Vector3(0f, 0f, 1f));
            WaitFor(car);
            return FollowTheVehicle(car, 4f, 8f, paced);
        }

        private ViewerFollowing PullingAway(bool paced)
        {
            JoltPrim car = MakeTheCar();
            car.SetVehicleVectorParam(VectorParams.VehicleLinearMotorDirection, new Vector3(10f, 0f, 0f));
            WaitFor(car);
            return FollowTheVehicle(car, 0f, 3f, paced);
        }

        /// <summary>A sled that gains speed slowly: a motor timescale of 20 s toward 40 m/s, so about 1 to 2 m/s/s over the window, which the 3% of the speed the old rule allowed an acceleration to change by did not see.</summary>
        private ViewerFollowing GainingSpeedSlowly(bool paced)
        {
            JoltPrim sled = MakeTheSled(40f, 20f);
            return FollowTheVehicle(sled, 6f, 8f, paced);
        }

        private void FreshScene()
        {
            m_scene.Dispose();
            CreateScene();
        }

        /// <summary>The harness's steerable sled (crossing-vehicle.lsl with STEERABLE): free about z, a quick linear motor so that the velocity follows the heading, and the angular motor at <paramref name="turn"/> rad/s.</summary>
        private ViewerFollowing TurningGently(float speed, float turn, bool paced)
        {
            JoltPrim sled = MakeTheSled(speed, 0.3f);
            sled.LockAngularMotion(new Vector3(1f, 1f, 0f));
            sled.SetVehicleVectorParam(VectorParams.VehicleAngularMotorTimescale, new Vector3(0.2f, 0.2f, 0.2f));
            sled.SetVehicleVectorParam(VectorParams.VehicleAngularMotorDecayTimescale, new Vector3(1000f, 1000f, 1000f));
            sled.SetVehicleVectorParam(VectorParams.VehicleAngularFrictionTimescale, new Vector3(1000f, 1000f, 1000f));
            sled.SetVehicleVectorParam(VectorParams.VehicleAngularMotorDirection, new Vector3(0f, 0f, turn));
            WaitFor(sled);
            return FollowTheVehicle(sled, 4f, 8f, paced);
        }

        [Test, Explicit("A7: the figures before and after, paced on the wall clock (A7PACED=1), printed")]
        public void A7Scenarios()
        {
            bool PACED = Environment.GetEnvironmentVariable("A7PACED") == "1";
            Say("steady straight (sled, 10 m/s)", SteadyStraight(PACED));
            FreshScene();
            Say("steady circle (car, 8 m/s, 1 rad/s)", SteadyCircle(PACED));
            FreshScene();
            Say("pulling away (car, 0 to 10 m/s)", PullingAway(PACED));
            FreshScene();
            Say("gaining speed slowly (sled, to 40 m/s)", GainingSpeedSlowly(PACED));
            FreshScene();
            Say("turning gently (sled, 40 m/s, 0.1 rad/s)", TurningGently(40f, 0.1f, PACED));
            FreshScene();
            Say("turning gently (sled, 10 m/s, 0.3 rad/s)", TurningGently(10f, 0.3f, PACED));
        }

        // ---- the guards ----
        // The rule these hold (JoltPrim.updates.cs): a vehicle is sent when a viewer extrapolating the last update would be 0.1 m or 0.02 rad from it, at most every fourth step, and once a
        // second at least. They run paced on the wall clock because the rule they replace read it. The bounds have a step's slack over the rule's tolerances.

        private const double POSITION_BOUND_M = 0.15;
        private const double ROTATION_BOUND_RAD = 0.03;
        private const double MOST_UPDATES_PER_SECOND = 17.0;   // one in four of the steps (about 16.7 a second)

        [Test]
        public void ASteadyStraightVehicleIsSentOnlyAboutOnceASecond()
        {
            ViewerFollowing seen = SteadyStraight(true);
            Say("guard: steady straight", seen);
            Assert.That(seen.UpdatesPerSecond, Is.InRange(0.5, 2.0), "the once-a-second persistence tick and nothing more");
            Assert.That(seen.MaxPositionError, Is.LessThan(POSITION_BOUND_M));
        }

        [Test]
        public void AFastGentleTurnIsSentOftenEnoughForALinearViewer()
        {
            // 40 m/s turning at 0.1 rad/s: the velocity changes by 0.7% a step, below the old rule's 3%, so it was sent once a second and a viewer extrapolating in a straight line was 1.8 m off.
            ViewerFollowing seen = TurningGently(40f, 0.1f, true);
            Say("guard: turning gently 40 m/s", seen);
            Assert.That(seen.MaxPositionError, Is.LessThan(POSITION_BOUND_M), "a viewer's straight-line extrapolation stays within the bound");
            Assert.That(seen.MaxRotationError, Is.LessThan(ROTATION_BOUND_RAD));
            Assert.That(seen.UpdatesPerSecond, Is.LessThan(MOST_UPDATES_PER_SECOND));
        }

        [Test]
        public void ASlowerTurnAtTenMetresASecondStaysWithinTheBound()
        {
            ViewerFollowing seen = TurningGently(10f, 0.3f, true);
            Say("guard: turning gently 10 m/s", seen);
            Assert.That(seen.MaxPositionError, Is.LessThan(POSITION_BOUND_M));
            Assert.That(seen.MaxRotationError, Is.LessThan(ROTATION_BOUND_RAD));
            Assert.That(seen.UpdatesPerSecond, Is.LessThan(MOST_UPDATES_PER_SECOND));
        }

        [Test]
        public void AVehicleCirclingAtASteadyRateIsNotFlooded()
        {
            // The old rule sent a car going round at a steady rate 38 times a second, because the acceleration it measured moved by more than 3% of the speed whenever the wall clock's step did.
            ViewerFollowing seen = SteadyCircle(true);
            Say("guard: steady circle", seen);
            Assert.That(seen.UpdatesPerSecond, Is.LessThan(MOST_UPDATES_PER_SECOND));
            Assert.That(seen.MaxPositionError, Is.LessThan(POSITION_BOUND_M));
            Assert.That(seen.MaxRotationError, Is.LessThan(ROTATION_BOUND_RAD));
        }

        [Test]
        public void AVehiclePullingAwayIsNotSentEveryStep()
        {
            ViewerFollowing seen = PullingAway(true);
            Say("guard: pulling away", seen);
            Assert.That(seen.UpdatesPerSecond, Is.LessThan(MOST_UPDATES_PER_SECOND), "68 a second, every step, before");
            Assert.That(seen.MaxPositionError, Is.LessThan(POSITION_BOUND_M));
        }

        [Test]
        public void AVehicleGainingSpeedSlowlyIsNotSentEveryStep()
        {
            ViewerFollowing seen = GainingSpeedSlowly(true);
            Say("guard: gaining speed slowly", seen);
            Assert.That(seen.UpdatesPerSecond, Is.LessThan(MOST_UPDATES_PER_SECOND));
            Assert.That(seen.MaxPositionError, Is.LessThan(POSITION_BOUND_M));
        }

        /// <summary>The convention the guards measure by is the body's: a tilted cube spinning at a steady rate, given its rotation and spin once, is where <see cref="RotationError"/> says it is.</summary>
        [Test]
        public void ATiltedBodySpinningIsWhereTheViewerModelSaysItIs()
        {
            RecreateWeightless();
            Quaternion tilt = Quaternion.CreateFromAxisAngle(Vector3.Normalize(new Vector3(1f, 0.5f, 0f)), 0.6f);
            JoltPrim cube = AddBox(new Vector3(100f, 100f, Ground + 30f), new Vector3(1f, 1f, 1f), JoltScene.AddPrimShapeFlags.Physical, rotation: tilt);
            Seconds(0.2f);
            cube.SetAngularVelocity(new Vector3(0f, 0f, 0.7f), false);
            WaitFor(cube);
            Step(2);

            Vector3 p, v, a, w;
            Quaternion q;
            cube.GatherTerseUpdate(out p, out q, out v, out a, out w);
            Assert.That(w.Length(), Is.GreaterThan(0.5f), "it is spinning");

            Seconds(2f);
            Quaternion now = Quaternion.Identity;
            RunSync(scene => { now = cube.Rotation; });
            Assert.That(RotationError(now, q, w, 2.0), Is.LessThan(0.02), "two seconds on, the world-frame turn by the sent spin lands on the body");
        }
    }
}
