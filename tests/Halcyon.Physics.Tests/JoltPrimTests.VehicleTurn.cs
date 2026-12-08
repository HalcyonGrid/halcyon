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
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Physics.Manager;
using Halcyon.Physics.Manager.Vehicle;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// The car's turn against the last release (brief 123, item A7 part b). The legacy comparison's rig (docs/legacy-comparison.md) drove the car preset on v0.9.45 and recorded a circle of 22.4 m
    /// (22.1 to 26.5 over its profiles and repeats), a yaw rate of 0.70 rad/s and, straight, 86.4 m in 10 s. The straight run is held to within 1%; the circle is a recorded known difference (Jolt turns it tighter),
    /// pinned at today's figures, with the same vehicle settings (the preset's table and the two motors, nothing retuned).
    /// </summary>
    public partial class JoltPrimTests
    {
        /// <summary>What <see cref="MeasureTheCarCircle"/> measured.</summary>
        private sealed class CarCircle
        {
            public double YawRate, HeadingTurned, Diameter;
            public List<Vector3> Path = new List<Vector3>();
            public List<float> Speeds = new List<float>();
        }

        /// <summary>
        /// A car (<see cref="MakeTheCar"/>) with the linear motor at 8 m/s and the angular motor at 1 rad/s about its up axis; after 4 s, when it is in its circle, its path is followed for 10 s. Mode 1 holds
        /// the angular motor on by setting its decay timescale to 120 s; mode 2 leaves the preset's decay and sets the direction again every seventh frame (a script's timer).
        /// </summary>
        private CarCircle MeasureTheCarCircle(int mode, Material material = null)
        {
            JoltPrim car = MakeTheCar(material);
            car.SetVehicleVectorParam(VectorParams.VehicleLinearMotorDirection, new Vector3(8f, 0f, 0f));
            if (mode == 1) car.SetVehicleVectorParam(VectorParams.VehicleAngularMotorDecayTimescale, new Vector3(120f, 120f, 120f));
            car.SetVehicleVectorParam(VectorParams.VehicleAngularMotorDirection, new Vector3(0f, 0f, 1f));
            WaitFor(car);

            for (int i = 0; i < (int)(4f / JoltScene.TIMESTEP_IN_SECONDS); i++)   // into the circle
            {
                if (mode == 2 && i % 7 == 0) car.SetVehicleVectorParam(VectorParams.VehicleAngularMotorDirection, new Vector3(0f, 0f, 1f));
                Step(1);
            }

            CarCircle circle = new CarCircle();
            List<double> headings = new List<double>();
            for (int i = 0; i < (int)(10f / JoltScene.TIMESTEP_IN_SECONDS); i++)
            {
                if (mode == 2 && i % 7 == 0) car.SetVehicleVectorParam(VectorParams.VehicleAngularMotorDirection, new Vector3(0f, 0f, 1f));
                Step(1);
                Vector3 p = Vector3.Zero, v = Vector3.Zero;
                Quaternion r = Quaternion.Identity;
                RunSync(scene => { p = car.Position; r = car.Rotation; v = car.BodyLinearVelocity; });
                circle.Path.Add(p);
                headings.Add(YawOf(r));
                circle.Speeds.Add(new Vector3(v.X, v.Y, 0f).Length());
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

            circle.HeadingTurned = turned;
            circle.YawRate = turned / ((circle.Path.Count - 1) * JoltScene.TIMESTEP_IN_SECONDS);

            // Kasa's algebraic circle fit: x^2 + y^2 + D x + E y + F = 0, so the centre is (-D/2, -E/2) and the radius sqrt(D^2/4 + E^2/4 - F).
            double mx = circle.Path.Average(p => (double)p.X), my = circle.Path.Average(p => (double)p.Y);
            double suu = 0, suv = 0, svv = 0, suuu = 0, svvv = 0, suvv = 0, svuu = 0;
            foreach (Vector3 p in circle.Path)
            {
                double u = p.X - mx, v = p.Y - my;
                suu += u * u; suv += u * v; svv += v * v; suuu += u * u * u; svvv += v * v * v; suvv += u * v * v; svuu += v * u * u;
            }

            double det = suu * svv - suv * suv;
            double uc = (0.5 * (suuu + suvv) * svv - 0.5 * (svvv + svuu) * suv) / det;
            double vc = (0.5 * (svvv + svuu) * suu - 0.5 * (suuu + suvv) * suv) / det;
            circle.Diameter = 2 * Math.Sqrt(uc * uc + vc * vc + (suu + svv) / circle.Path.Count);
            return circle;
        }

        /// <summary>
        /// A recorded known difference, not a guard of the last release's figure: the car's circle on the terrain is tighter than v0.9.45's. The last release's engine turned it in 22.4 m (22.1 to 26.5 over its
        /// profiles and repeats) at 0.70 rad/s; Jolt turns it in 19.06 to 19.36 m at 0.81 to 0.83 rad/s with the same table and motors, because Jolt's contact friction resists a turn about the vertical less than PhysX's
        /// did (the same car with no friction at all turns at 0.95 rad/s). Nothing was added to make up for it (the owner's decision: no extra factor in the physics; more realistic vehicle physics are planned and
        /// this is one of its points: docs/legacy-comparison.md, known difference 2). The bands hold today's numbers, so that a change of the engine or of the vehicle code that moves them is seen and written down.
        /// </summary>
        [Test]
        public void TheCarsCircleOnTheTerrainIsTighterThanTheLastReleasesAndIsRecordedAsSuch([Values(1, 2)] int mode)
        {
            CarCircle circle = MeasureTheCarCircle(mode);
            TestContext.Out.WriteLine("A7 car circle mode " + mode + ": diameter " + circle.Diameter.ToString("F2", CultureInfo.InvariantCulture) + " m, yaw " + circle.YawRate.ToString("F4", CultureInfo.InvariantCulture) + " rad/s, speed " + circle.Speeds.Average().ToString("F3", CultureInfo.InvariantCulture) + " m/s");

            Assert.That(circle.Diameter, Is.InRange(18.7, 19.7), "the diameter of the circle, m (recorded 19.06 and 19.36; v0.9.45: 22.4, spread 22.1 to 26.5)");
            Assert.That(circle.YawRate, Is.InRange(0.80, 0.85), "the yaw rate, rad/s (recorded 0.827 and 0.814; v0.9.45: 0.70)");
        }

        /// <summary>The straight run is the last release's within 1%: 86.4 m in 10 s at a motor of 10 m/s, 0.03 m off the line.</summary>
        [Test]
        public void TheCarsStraightRunKeepsTheLastReleasesDistance()
        {
            JoltPrim car = MakeTheCar();
            car.SetVehicleVectorParam(VectorParams.VehicleLinearMotorDirection, new Vector3(10f, 0f, 0f));
            WaitFor(car);

            Vector3 start = PositionOf(car);
            Seconds(10f);
            Vector3 end = PositionOf(car);

            Assert.That(end.X - start.X, Is.EqualTo(86.4).Within(0.864), "the distance in 10 s, m (v0.9.45: 86.4)");
            Assert.That(Math.Abs(end.Y - start.Y), Is.LessThan(0.1), "off the line, m");
        }
    }
}
