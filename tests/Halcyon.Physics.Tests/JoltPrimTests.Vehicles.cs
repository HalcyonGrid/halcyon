/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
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
using LibreMetaverse;
using NUnit.Framework;
using OpenSim.Region.Physics.Manager;
using OpenSim.Region.Physics.Manager.Vehicle;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Vehicles through the abstract API (brief 01, phase 7). The vehicle model is the PhysX
    /// engine's, untuned; these check only that it drives the Jolt body the right way.
    /// </summary>
    public partial class JoltPrimTests
    {
        [Test]
        public void AVehicleLinearMotorMovesItInTheMotorsDirection()
        {
            // A car on the ground, turned to face north: its local X is world +Y.
            Quaternion facingNorth = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)Math.PI / 2f);
            JoltPrim car = AddBox(new Vector3(100f, 100f, Ground + 0.25f), new Vector3(3f, 1.5f, 0.5f), PhysicsScene.AddPrimShapeFlags.Physical, rotation: facingNorth);
            Seconds(0.5f);

            car.SetVehicleType(VehicleType.Car);
            car.SetVehicleVectorParam(VectorParams.VehicleLinearMotorDirection, new Vector3(5f, 0f, 0f));
            WaitFor(car);

            Vector3 start = PositionOf(car);
            Seconds(3f);
            Vector3 end = PositionOf(car);

            Assert.That(end.Y - start.Y, Is.GreaterThan(3f), "driven forward, north");
            Assert.That(Math.Abs(end.X - start.X), Is.LessThan(0.5f), "not sideways");
            Assert.That(end.Z, Is.EqualTo(Ground + 0.25f).Within(0.1f), "on its wheels, on the ground");
        }

        [Test]
        public void AVehicleHoverHoldsItsHeight()
        {
            JoltPrim balloon = AddPhysicalBox(new Vector3(60f, 100f, Ground + 1f), new Vector3(1f, 1f, 1f));
            Seconds(0.5f);

            balloon.SetVehicleType(VehicleType.Balloon);
            balloon.SetVehicleFloatParam(FloatParams.VehicleHoverHeight, 4f);
            balloon.SetVehicleFloatParam(FloatParams.VehicleHoverTimescale, 1f);
            WaitFor(balloon);

            Seconds(10f);

            // Over the next seconds it stays within a band around four metres above the ground.
            float lowest = float.MaxValue, highest = float.MinValue;
            for (int i = 0; i < 20; i++)
            {
                Seconds(0.25f);
                float z = PositionOf(balloon).Z - Ground;
                lowest = Math.Min(lowest, z);
                highest = Math.Max(highest, z);
            }

            Assert.That(lowest, Is.GreaterThan(3f), "risen to its hover height");
            Assert.That(highest, Is.LessThan(5f), "and not past it");
        }
    }
}
