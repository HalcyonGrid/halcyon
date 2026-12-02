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
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// llSetStatus(STATUS_ROTATE_X, Y, Z, FALSE): an axis of a physical object's own that it never
    /// turns about, not for one frame either.
    /// </summary>
    public partial class JoltPrimTests
    {
        /// <summary>The turn from one pose to the next, about the body's own axes (a rotation vector, radians).</summary>
        private static Vector3 LocalTurn(Quaternion before, Quaternion after)
        {
            Quaternion turn = Quaternion.Inverse(before) * after;
            if (turn.W < 0f) turn = new Quaternion(-turn.X, -turn.Y, -turn.Z, -turn.W);

            float sinHalf = (float)Math.Sqrt(turn.X * turn.X + turn.Y * turn.Y + turn.Z * turn.Z);
            if (sinHalf < 1e-9f) return Vector3.Zero;

            float angle = 2f * (float)Math.Atan2(sinHalf, turn.W);
            return new Vector3(turn.X, turn.Y, turn.Z) * (angle / sinHalf);
        }

        private Quaternion RotationOf(JoltPrim prim)
        {
            Quaternion rotation = Quaternion.Identity;
            RunSync(scene => rotation = prim.Rotation);
            return rotation;
        }

        private static readonly Quaternion Tilted = Quaternion.Normalize(
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.6f) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 1.1f));

        [TestCase(true)]
        [TestCase(false)]
        public void ALockedAxisNeverTurnsEvenForTheFirstStep(bool tilted)
        {
            RecreateWeightless();

            JoltPrim box = AddBox(new Vector3(40f, 40f, Ground + 10f), new Vector3(1f, 1f, 1f), JoltScene.AddPrimShapeFlags.Physical,
                rotation: tilted ? Tilted : Quaternion.Identity);
            box.LockAngularMotion(new Vector3(1f, 0f, 1f));

            // The first step after being spun about every axis, and then a new torque about every axis at every step.
            box.SetAngularVelocity(new Vector3(1f, 1f, 1f), false);
            WaitFor(box);

            Quaternion start = RotationOf(box);
            Quaternion previous = start;
            float turnedAboutY = 0f;

            for (int step = 0; step < 150; step++)
            {
                if (step % 3 == 0)
                {
                    // A new spin about every axis, in the world's frame and in its own, as torques would give it.
                    box.SetAngularVelocity(new Vector3(1f, 0.7f, 1.3f) * (step % 2 == 0 ? 1f : -1f), step % 2 == 0 ? false : true);
                    WaitFor(box);
                }

                Step(1);

                Quaternion now = RotationOf(box);
                Vector3 turn = LocalTurn(previous, now);
                Assert.That(Math.Abs(turn.X), Is.LessThan(1e-4f), "step " + step + ": turned about its own X");
                Assert.That(Math.Abs(turn.Z), Is.LessThan(1e-4f), "step " + step + ": turned about its own Z");
                turnedAboutY += Math.Abs(turn.Y);
                previous = now;
            }

            Assert.That(turnedAboutY, Is.GreaterThan(0.5f), "and the free axis does turn");

            // From where it began it has turned about Y alone.
            Vector3 overall = LocalTurn(start, previous);
            Assert.That(Math.Abs(overall.X), Is.LessThan(1e-3f));
            Assert.That(Math.Abs(overall.Z), Is.LessThan(1e-3f));
        }

        [Test]
        public void AnObjectWithOneAxisLockedTurnsAboutNeitherOfItsOwnLockedAxisNorStopsOnTheOthers()
        {
            RecreateWeightless();

            JoltPrim box = AddBox(new Vector3(40f, 40f, Ground + 10f), new Vector3(1f, 2f, 3f), JoltScene.AddPrimShapeFlags.Physical, rotation: Tilted);
            box.LockAngularMotion(new Vector3(0f, 0f, 1f));
            WaitFor(box);

            Quaternion previous = RotationOf(box);
            float turnedAboutX = 0f, turnedAboutY = 0f;

            for (int step = 0; step < 150; step++)
            {
                if (step % 2 == 0)
                {
                    box.SetAngularVelocity(new Vector3(0.9f, -0.6f, 1.4f) * (step % 4 == 0 ? 1f : -1f), step % 4 != 0);
                    WaitFor(box);
                }

                Step(1);

                Quaternion now = RotationOf(box);
                Vector3 turn = LocalTurn(previous, now);
                Assert.That(Math.Abs(turn.Z), Is.LessThan(1e-4f), "step " + step + ": turned about its own Z, " + turn);
                turnedAboutX += Math.Abs(turn.X);
                turnedAboutY += Math.Abs(turn.Y);
                previous = now;
            }

            Assert.That(turnedAboutX, Is.GreaterThan(0.3f), "X is free");
            Assert.That(turnedAboutY, Is.GreaterThan(0.3f), "Y is free");
        }

        [Test]
        public void AnAxisLockedWhileTheObjectIsSpinningStopsAtOnce()
        {
            RecreateWeightless();

            JoltPrim box = AddBox(new Vector3(40f, 40f, Ground + 10f), new Vector3(1f, 1f, 1f), JoltScene.AddPrimShapeFlags.Physical);
            box.SetAngularVelocity(new Vector3(2f, 0f, 0f), false);
            WaitFor(box);
            Seconds(0.5f);
            Assert.That(Math.Abs(LocalTurn(Quaternion.Identity, RotationOf(box)).X), Is.GreaterThan(0.5f), "it was turning about X");

            box.LockAngularMotion(new Vector3(1f, 0f, 0f));
            WaitFor(box);

            Quaternion previous = RotationOf(box);
            Step(1);
            Assert.That(Math.Abs(LocalTurn(previous, RotationOf(box)).X), Is.LessThan(1e-4f), "no turn about X in the first step after the lock");

            Seconds(1f);
            Assert.That(Math.Abs(LocalTurn(previous, RotationOf(box)).X), Is.LessThan(1e-3f));
        }

        [Test]
        public void UnlockingAnAxisLetsTheObjectTurnAboutItAgain()
        {
            RecreateWeightless();

            JoltPrim box = AddBox(new Vector3(40f, 40f, Ground + 10f), new Vector3(1f, 1f, 1f), JoltScene.AddPrimShapeFlags.Physical);
            box.LockAngularMotion(new Vector3(1f, 1f, 1f));
            box.SetAngularVelocity(new Vector3(1f, 1f, 1f), false);
            WaitFor(box);
            Seconds(1f);
            Assert.That(LocalTurn(Quaternion.Identity, RotationOf(box)).Length(), Is.LessThan(1e-3f), "all three locked: it does not turn");

            box.LockAngularMotion(Vector3.Zero);
            box.SetAngularVelocity(new Vector3(0f, 0f, 1f), false);
            WaitFor(box);
            Seconds(1f);

            Assert.That(Math.Abs(LocalTurn(Quaternion.Identity, RotationOf(box)).Z), Is.GreaterThan(0.5f), "unlocked, it turns about Z");
        }

        /// <summary>
        /// A heavy ball strikes the edge of a free box well off its centre, in the box's own frame, and what the box
        /// turns about each of its axes in any one step is recorded. The solver, not a command, turns it about Z in the
        /// step the ball lands, which the scene's clearing of the spin before the step cannot prevent.
        /// </summary>
        private Vector3 WorstTurnInOneStepOfABoxStruckAtItsCorner(Vector3 locked)
        {
            RecreateWeightless();
            JoltPrim box = AddBox(new Vector3(60f, 60f, Ground + 10f), new Vector3(1f, 1f, 1f), JoltScene.AddPrimShapeFlags.Physical, OfDensity(50f));
            if (locked != Vector3.Zero) box.LockAngularMotion(locked);
            WaitFor(box);

            // Hits the -Y face 0.4 m to the side of its middle and 0.4 m above it: a lever about X and Z.
            JoltPrim ball = AddPhysicalSphere(new Vector3(60.4f, 58.9f, Ground + 10.4f), 0.4f, OfDensity(4000f));
            ball.SetVelocity(new Vector3(0f, 8f, 0f), false);
            WaitFor(ball);

            Quaternion previous = RotationOf(box);
            Vector3 worst = Vector3.Zero;
            for (int step = 0; step < 60; step++)
            {
                Step(1);
                Quaternion now = RotationOf(box);
                Vector3 turn = LocalTurn(previous, now);
                worst = new Vector3(Math.Max(worst.X, Math.Abs(turn.X)), Math.Max(worst.Y, Math.Abs(turn.Y)), Math.Max(worst.Z, Math.Abs(turn.Z)));
                previous = now;
            }

            return worst;
        }

        [Test]
        public void TheStepInWhichABoxIsStruckDoesNotTurnItAboutALockedAxis()
        {
            // The control: with nothing locked the same blow (along Y, at the end of a lever in X and Z) turns the box about X and Z
            // in a single step, which is what the lock has to take back after the step.
            Vector3 free = WorstTurnInOneStepOfABoxStruckAtItsCorner(Vector3.Zero);
            Assert.That(free.X, Is.GreaterThan(0.01f), "the blow turns an unlocked box about X");
            Assert.That(free.Z, Is.GreaterThan(0.01f), "and about Z");

            Vector3 locked = WorstTurnInOneStepOfABoxStruckAtItsCorner(new Vector3(1f, 0f, 1f));
            Assert.That(locked.X, Is.LessThan(1e-4f), "X is locked: not in the step the ball lands either");
            Assert.That(locked.Z, Is.LessThan(1e-4f), "Z is locked: not in the step the ball lands either");
        }

        [Test]
        public void ABodyHitSquareOnAndOffCentreTurnsAboutItsFreeAxisOnly()
        {
            // A door, 2 m wide, free to swing about its own Z; a heavy ball strikes it at its edge, which
            // would turn it about every axis (the contact is at the end of a lever and above the middle).
            RecreateWeightless();
            JoltPrim door = AddBox(new Vector3(60f, 60f, Ground + 10f), new Vector3(2f, 0.1f, 2f), JoltScene.AddPrimShapeFlags.Physical, OfDensity(50f));
            door.LockAngularMotion(new Vector3(1f, 1f, 0f));
            WaitFor(door);

            JoltPrim ball = AddPhysicalSphere(new Vector3(60.8f, 59f, Ground + 10.5f), 0.6f, OfDensity(2000f));
            ball.SetVelocity(new Vector3(0f, 6f, 0f), false);
            WaitFor(ball);

            Quaternion previous = RotationOf(door);
            float turnedAboutZ = 0f;
            for (int step = 0; step < 150; step++)
            {
                Step(1);

                Quaternion now = RotationOf(door);
                Vector3 turn = LocalTurn(previous, now);
                Assert.That(Math.Abs(turn.X), Is.LessThan(1e-4f), "step " + step + ": turned about its own X");
                Assert.That(Math.Abs(turn.Y), Is.LessThan(1e-4f), "step " + step + ": turned about its own Y");
                turnedAboutZ += Math.Abs(turn.Z);
                previous = now;
            }

            Assert.That(turnedAboutZ, Is.GreaterThan(0.2f), "the door swung");
        }
    }
}
