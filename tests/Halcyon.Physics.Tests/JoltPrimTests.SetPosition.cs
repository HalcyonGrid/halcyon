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
    /// llSetPos is a placement, never a sweep (ADR physics/0005, Amendment 2026-11-18): the object is at the position
    /// at once and what lies between the two points is not touched; what overlaps the destination is
    /// resolved by the engine's depenetration, not thrown by a body that crossed the gap in one step.
    /// </summary>
    public partial class JoltPrimTests
    {
        /// <summary>The four kinds of body llSetPos meets: a prim that is not physical (never moved, so static; and already moved, so kinematic), a free physical object, a selected one.</summary>
        private JoltPrim AddMoverOfKind(string kind, Vector3 position)
        {
            JoltPrim mover = kind.StartsWith("non-physical")
                ? AddBox(position, new Vector3(1f, 1f, 1f), JoltScene.AddPrimShapeFlags.FromSceneStartup)
                : AddPhysicalBox(position, new Vector3(1f, 1f, 1f));

            if (kind == "selected physical")
            {
                mover.Selected = true;
                WaitFor(mover);
                Step(2);
            }

            if (kind == "non-physical, moved before")
            {
                // The first move makes the static body kinematic; this one is the second.
                mover.Position = position + new Vector3(0f, 0f, 0.2f);
                Step(3);
            }

            return mover;
        }

        private static readonly string[] MoverKinds = { "non-physical", "non-physical, moved before", "free physical", "selected physical" };

        [Test]
        public void ASetPositionDoesNotTouchWhatLiesBetweenThePoints([ValueSource(nameof(MoverKinds))] string kind, [Values(3f, 5f, 10f)] float distance)
        {
            RecreateWeightless();
            Vector3 start = new Vector3(60f, 60f, Ground + 5f);
            JoltPrim mover = AddMoverOfKind(kind, start);
            start = PositionOf(mover);

            // A light ball in the line, and a heavy pole in it.
            JoltPrim ball = AddPhysicalBox(start + new Vector3(distance / 2f, 0f, 0f), new Vector3(0.3f, 0.3f, 0.3f));
            JoltPrim pole = AddPhysicalBox(start + new Vector3(distance / 2f + 0.3f, 0f, 0f), new Vector3(0.2f, 0.2f, 3f), Heavy);
            // And one right in front of it, a hand's breadth away, in the way of the first of the move.
            JoltPrim near = AddPhysicalBox(start + new Vector3(0.7f, 0f, 0f), new Vector3(0.1f, 0.1f, 0.1f));
            Seconds(0.2f);
            Vector3 nearAt = PositionOf(near);
            Vector3 ballAt = PositionOf(ball);
            Vector3 poleAt = PositionOf(pole);

            Vector3 target = start + new Vector3(distance, 0f, 0f);
            mover.Position = target;
            WaitFor(mover);

            float fastest = 0f;
            for (int i = 0; i < 8; i++)
            {
                Step(1);
                fastest = Math.Max(fastest, Math.Max(near.Velocity.Length(), Math.Max(ball.Velocity.Length(), pole.Velocity.Length())));
            }

            Assert.That(PositionOf(mover), Is.EqualTo(target).Using(new Vector3Close(0.02f)), "it is there at once");
            Assert.That(fastest, Is.LessThan(0.01f), "nothing in between was moved");
            Assert.That(PositionOf(ball), Is.EqualTo(ballAt).Using(new Vector3Close(0.001f)));
            Assert.That(PositionOf(pole), Is.EqualTo(poleAt).Using(new Vector3Close(0.001f)));
            Assert.That(PositionOf(near), Is.EqualTo(nearAt).Using(new Vector3Close(0.001f)));
        }

        [Test]
        public void ASetPositionOntoAnObjectIsResolvedByTheEngineNotByAThrow([ValueSource(nameof(MoverKinds))] string kind)
        {
            RecreateWeightless();
            Vector3 start = new Vector3(60f, 60f, Ground + 5f);
            JoltPrim mover = AddMoverOfKind(kind, start);
            start = PositionOf(mover);

            // A light ball at the destination, half inside it.
            Vector3 target = start + new Vector3(1f, 0f, 0f);
            JoltPrim ball = AddPhysicalBox(target + new Vector3(0.5f, 0f, 0f), new Vector3(0.3f, 0.3f, 0.3f));
            Seconds(0.2f);

            mover.Position = target;
            WaitFor(mover);

            float fastest = 0f;
            for (int i = 0; i < 90; i++)
            {
                Step(1);
                fastest = Math.Max(fastest, ball.Velocity.Length());
            }

            Assert.That(PositionOf(mover), Is.EqualTo(target).Using(new Vector3Close(0.02f)));
            Assert.That(fastest, Is.LessThan(8f), "pushed out as the engine does, not kicked by a body that crossed the gap in one step");
            Assert.That(PositionOf(ball).X - target.X, Is.GreaterThanOrEqualTo(0.5f + 0.15f - 0.05f), "and it is out of the mover");
        }

        [Test]
        public void ASetPositionIsInTheTerseUpdateAtOnceWithNoVelocity([ValueSource(nameof(MoverKinds))] string kind)
        {
            RecreateWeightless();
            Vector3 start = new Vector3(60f, 60f, Ground + 5f);
            JoltPrim mover = AddMoverOfKind(kind, start);
            start = PositionOf(mover);

            Vector3 target = start + new Vector3(5f, 0f, 0f);
            mover.Position = target;
            WaitFor(mover);
            Step(1);

            // What the region sends a viewer: one terse update with the new position and no velocity; the
            // viewer is left to show the move.
            Vector3 position, velocity, acceleration, angular;
            Quaternion rotation;
            mover.GatherTerseUpdate(out position, out rotation, out velocity, out acceleration, out angular);
            Assert.That(position, Is.EqualTo(target).Using(new Vector3Close(0.02f)));
            Assert.That(velocity.Length(), Is.LessThan(0.01f));
        }

        [Test]
        public void AnObjectOverlappingTheOldPlaceIsLeftWhereItWasNotThrown([ValueSource(nameof(MoverKinds))] string kind)
        {
            RecreateWeightless();
            Vector3 start = new Vector3(60f, 60f, Ground + 5f);
            JoltPrim mover = AddMoverOfKind(kind, start);
            start = PositionOf(mover);

            // A ball half a hand inside the mover's side.
            JoltPrim ball = AddPhysicalBox(start + new Vector3(0.5f, 0f, 0f), new Vector3(0.3f, 0.3f, 0.3f));
            Seconds(0.1f);
            Vector3 ballAt = PositionOf(ball);

            mover.Position = start + new Vector3(5f, 0f, 0f);
            WaitFor(mover);

            float fastest = 0f;
            for (int i = 0; i < 30; i++)
            {
                Step(1);
                fastest = Math.Max(fastest, ball.Velocity.Length());
            }

            Assert.That(fastest, Is.LessThan(3f), "the mover is gone from there; nothing swept the ball along");
        }

        [Test]
        public void AnObjectLyingOnAMovedPlatformIsNotFlungByTheMove([Values("non-physical, moved before", "selected physical")] string kind, [Values(1f, 5f)] float distance)
        {
            Vector3 start = new Vector3(100f, 100f, Ground + 5f);
            JoltPrim platform;
            if (kind == "selected physical")
            {
                platform = AddPhysicalBox(start, new Vector3(4f, 4f, 0.5f), Heavy);
                platform.Selected = true;
                WaitFor(platform);
                Step(2);
            }
            else
            {
                platform = AddBox(start, new Vector3(4f, 4f, 0.5f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
                platform.Position = start + new Vector3(0f, 0f, 0.01f);
                Step(3);
                start = PositionOf(platform);
            }

            JoltPrim ball = AddPhysicalBox(start + new Vector3(0f, 0f, 0.25f + 0.15f + 0.01f), new Vector3(0.3f, 0.3f, 0.3f));
            Seconds(1f);
            Assert.That(ball.Velocity.Length(), Is.LessThan(0.05f), "it lies on the platform");

            platform.Position = start + new Vector3(distance, 0f, 0f);
            WaitFor(platform);

            float sideways = 0f;
            for (int i = 0; i < 60; i++)
            {
                Step(1);
                Vector3 v = ball.Velocity;
                sideways = Math.Max(sideways, new Vector3(v.X, v.Y, 0f).Length());
            }

            Assert.That(sideways, Is.LessThan(2f), "left behind, not thrown by a body that crossed the gap in one step");
            Assert.That(Math.Abs(PositionOf(ball).X - (start.X)), Is.LessThan(1.5f), "still about where it was: " + PositionOf(ball));
        }

        [Test]
        public void AnAvatarStandingOnANonPhysicalPrimIsLiftedWhenItIsMovedUp([Values(0.3f, 1f)] float step)
        {
            // The elevator of the test grid: a platform the avatar stands on, moved up by llSetPos steps.
            Vector3 platformAt = new Vector3(128f, 60f, Ground + 2f);
            JoltPrim platform = AddBox(platformAt, new Vector3(6f, 6f, 0.5f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            platform.Position = platformAt + new Vector3(0f, 0f, 0.01f);   // static to kinematic
            Step(3);

            JoltCharacter avatar = AddAvatar(new Vector3(128f, 60f, Ground + 2f + 0.25f + StandingCentre + 0.1f));
            Seconds(1.5f);
            float standing = Where(avatar).Z;
            Assert.That(standing, Is.EqualTo(Ground + 2f + 0.26f + StandingCentre).Within(0.2f), "it stands on the platform");

            float rise = 3f;
            for (float done = 0f; done < rise - 0.001f; done += step)
            {
                platform.Position = platformAt + new Vector3(0f, 0f, 0.01f + done + step);
                Seconds(0.25f);
            }
            Seconds(1f);

            Assert.That(Where(avatar).Z, Is.EqualTo(standing + rise).Within(0.3f), "carried up with it");
            Assert.That(Where(avatar).X, Is.EqualTo(128f).Within(0.3f));
        }

        /// <summary>Within a distance, for Is.EqualTo(...).Using(...).</summary>
        private sealed class Vector3Close : System.Collections.Generic.IEqualityComparer<Vector3>
        {
            private readonly float _tolerance;
            public Vector3Close(float tolerance) { _tolerance = tolerance; }
            public bool Equals(Vector3 a, Vector3 b) { return (a - b).Length() <= _tolerance; }
            public int GetHashCode(Vector3 v) { return 0; }
        }
    }
}
