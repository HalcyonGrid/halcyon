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
    /// What a placement (llSetPos, llSetRot) does with a pose that is not one: a rotation of zero length
    /// is the identity, a rotation or a position with a NaN or an infinity in it is refused and the object keeps its pose,
    /// and a position farther than <see cref="PhysUtil.MaxPlacementCoordinate"/> from the origin on any axis is refused.
    /// The LSL paths normalise first; the physics layer cannot rely on its callers.
    /// </summary>
    public partial class JoltPrimTests
    {
        private static readonly Quaternion[] UnusableRotations =
        {
            new Quaternion(float.NaN, 0f, 0f, 1f),
            new Quaternion(0f, float.PositiveInfinity, 0f, 1f),
            new Quaternion(0f, 0f, 0f, float.NegativeInfinity),
        };

        private static readonly Vector3[] UnusablePositions =
        {
            new Vector3(float.NaN, 60f, Ground + 5f),
            new Vector3(60f, float.NaN, float.NaN),
            new Vector3(float.PositiveInfinity, 60f, Ground + 5f),
            new Vector3(60f, 60f, float.NegativeInfinity),
            new Vector3(1e30f, 60f, Ground + 5f),
            new Vector3(60f, 1e9f, Ground + 5f),
            new Vector3(60f, 60f, -1e9f),
            new Vector3(PhysUtil.MaxPlacementCoordinate * 1.01f, 60f, Ground + 5f),
        };

        /// <summary>The kinds of body a placement reaches that are not static: a prim moved once (kinematic), a free physical box, a selected one.</summary>
        private static readonly string[] PlacedKinds = { "non-physical, moved before", "free physical", "selected physical" };

        /// <summary>Where the engine's body is, which a kinematic or static prim's own field does not follow.</summary>
        private Vector3 BodyPositionOf(JoltPrim prim)
        {
            Vector3 position = Vector3.Zero;
            RunSync(scene =>
            {
                System.Numerics.Vector3 p = scene.World.Bodies.GetPosition(prim.Body);
                position = new Vector3(p.X, p.Y, p.Z);
            });
            return position;
        }

        private Quaternion BodyRotationOf(JoltPrim prim)
        {
            Quaternion rotation = Quaternion.Identity;
            RunSync(scene =>
            {
                System.Numerics.Quaternion q = scene.World.Bodies.GetRotation(prim.Body);
                rotation = new Quaternion(q.X, q.Y, q.Z, q.W);
            });
            return rotation;
        }

        private static void AssertUnit(Quaternion rotation, string what)
        {
            double length = Math.Sqrt((double)rotation.X * rotation.X + (double)rotation.Y * rotation.Y + (double)rotation.Z * rotation.Z + (double)rotation.W * rotation.W);
            Assert.That(length, Is.EqualTo(1.0).Within(0.001), what + ": " + rotation);
        }

        [Test]
        public void ARotationOfZeroLengthIsTheIdentity([ValueSource(nameof(PlacedKinds))] string kind)
        {
            RecreateWeightless();
            JoltPrim mover = AddMoverOfKind(kind, new Vector3(60f, 60f, Ground + 5f));
            Vector3 at = BodyPositionOf(mover);

            mover.Rotation = new Quaternion(0f, 0f, 0f, 0f);
            WaitFor(mover);
            Seconds(2f);

            Assert.That(BodyPositionOf(mover), Is.EqualTo(at).Using(new Vector3Close(0.01f)), "where it was, not NaN");
            AssertUnit(BodyRotationOf(mover), "after the steps");
            Assert.That(BodyRotationOf(mover).W, Is.EqualTo(1f).Within(0.001f), "the identity");
        }

        [Test]
        public void ARotationNotNormalisedIsNormalised([ValueSource(nameof(PlacedKinds))] string kind, [Values(4f, 1e20f)] float scale)
        {
            RecreateWeightless();
            JoltPrim mover = AddMoverOfKind(kind, new Vector3(60f, 60f, Ground + 5f));

            // A quarter turn about Z, times the scale.
            float s = (float)Math.Sin(Math.PI / 4);
            mover.Rotation = new Quaternion(0f, 0f, s * scale, s * scale);
            WaitFor(mover);
            Seconds(0.2f);

            AssertUnit(BodyRotationOf(mover), "scale " + scale);
            Assert.That(BodyRotationOf(mover).Z, Is.EqualTo(s).Within(0.01f), "the same turn: " + BodyRotationOf(mover));
        }

        [Test]
        public void ARotationWithANaNOrAnInfinityIsRefusedAndTheObjectKeepsItsPose([ValueSource(nameof(PlacedKinds))] string kind, [ValueSource(nameof(UnusableRotations))] Quaternion bad)
        {
            RecreateWeightless();
            JoltPrim mover = AddMoverOfKind(kind, new Vector3(60f, 60f, Ground + 5f));
            float s = (float)Math.Sin(Math.PI / 8);
            mover.Rotation = new Quaternion(0f, 0f, s, (float)Math.Cos(Math.PI / 8));
            WaitFor(mover);
            Seconds(0.2f);
            Vector3 at = BodyPositionOf(mover);

            mover.Rotation = bad;
            WaitFor(mover);
            Seconds(1f);

            Assert.That(BodyRotationOf(mover).Z, Is.EqualTo(s).Within(0.01f), "still turned as before: " + BodyRotationOf(mover));
            AssertUnit(BodyRotationOf(mover), "after the steps");
            Assert.That(BodyPositionOf(mover), Is.EqualTo(at).Using(new Vector3Close(0.01f)));
        }

        [Test]
        public void APositionThatIsNotUsableIsRefusedAndTheObjectKeepsItsPose([ValueSource(nameof(PlacedKinds))] string kind, [ValueSource(nameof(UnusablePositions))] Vector3 bad)
        {
            RecreateWeightless();
            JoltPrim mover = AddMoverOfKind(kind, new Vector3(60f, 60f, Ground + 5f));
            Vector3 at = BodyPositionOf(mover);

            mover.Position = bad;
            WaitFor(mover);
            Seconds(1f);

            Assert.That(BodyPositionOf(mover), Is.EqualTo(at).Using(new Vector3Close(0.01f)), "kept its pose, not (0, y, 0) or the far place");
        }

        [Test]
        public void APositionNearTheLimitButInsideItIsAccepted([ValueSource(nameof(PlacedKinds))] string kind)
        {
            RecreateWeightless();
            JoltPrim mover = AddMoverOfKind(kind, new Vector3(60f, 60f, Ground + 5f));

            Vector3 target = new Vector3(PhysUtil.MaxPlacementCoordinate - 1f, 60f, Ground + 5f);
            mover.Position = target;
            WaitFor(mover);
            Step(2);

            Assert.That(BodyPositionOf(mover), Is.EqualTo(target).Using(new Vector3Close(0.01f)));
        }

        [Test]
        public void AStaticPrimGivenAPoseThatIsNotUsableStaysWhereItWas()
        {
            RecreateWeightless();
            Vector3 start = new Vector3(60f, 60f, Ground + 5f);
            JoltPrim box = AddBox(start, new Vector3(1f, 1f, 1f), JoltScene.AddPrimShapeFlags.FromSceneStartup);

            box.Position = new Vector3(float.NaN, 1e9f, float.PositiveInfinity);
            box.Rotation = new Quaternion(0f, 0f, 0f, 0f);
            WaitFor(box);
            Seconds(0.5f);

            Assert.That(BodyPositionOf(box), Is.EqualTo(start).Using(new Vector3Close(0.01f)));
            AssertUnit(BodyRotationOf(box), "a static prim's rotation");
        }

        [Test]
        public void AFreePhysicalObjectPlacedByACallerThatDidNotCheckKeepsItsPose([ValueSource(nameof(UnusablePositions))] Vector3 bad)
        {
            // JoltPrim.SyncSetPos and SyncSetRotation are what the commands call, and are not behind the prim's setters.
            RecreateWeightless();
            JoltPrim box = AddPhysicalBox(new Vector3(60f, 60f, Ground + 5f), new Vector3(1f, 1f, 1f));
            Step(2);
            Vector3 at = BodyPositionOf(box);

            RunSync(scene =>
            {
                box.SyncSetPos(bad);
                box.SyncSetRotation(new Quaternion(0f, 0f, 0f, 0f));
            });
            Seconds(2f);

            Assert.That(BodyPositionOf(box), Is.EqualTo(at).Using(new Vector3Close(0.01f)));
            AssertUnit(BodyRotationOf(box), "after the steps");
        }

        [Test]
        public void AKinematicTargetThatIsNotUsableIsNotUsed([ValueSource(nameof(UnusablePositions))] Vector3 bad)
        {
            // The scene's kinematic targets are set by the prim, from its fields, which its setters keep sane; this is the scene's own guard.
            RecreateWeightless();
            JoltPrim mover = AddMoverOfKind("non-physical, moved before", new Vector3(60f, 60f, Ground + 5f));
            Vector3 at = BodyPositionOf(mover);

            RunSync(scene => scene.SetKinematicTarget(mover, bad, new Quaternion(0f, 0f, 0f, 0f)));
            Seconds(1f);

            Assert.That(BodyPositionOf(mover), Is.EqualTo(at).Using(new Vector3Close(0.01f)));
            AssertUnit(BodyRotationOf(mover), "after the steps");
        }
    }
}
