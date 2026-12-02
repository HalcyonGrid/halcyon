using System;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// The calls that move or turn a physical object, against what Second Life did to a physical cube (0.521 x 0.581 x 0.567 m, hovering: the check of brief 72, measured on the beta grid,
    /// 2026-11-24; tests/Halcyon.Scripting.Tests/Fixtures/lsl-physical-setters.txt holds the numbers). They are the controls of that check: they show that the position and rotation setters
    /// doing nothing to such a cube (ADR physics/0005, Amendment 2026-11-24) is not a probe that cannot see motion. Second Life's readings are at about 0.2, 0.5 and 1.5 s after the call; the
    /// tolerances are the scatter of a scene against a grid (a frame of latency, the engine's damping).
    /// </summary>
    public partial class JoltPrimTests
    {
        private static readonly Vector3 SecondLifeCube = new Vector3(0.521f, 0.581f, 0.567f);

        private static float TurnDegrees(Quaternion a, Quaternion b)
        {
            Quaternion d = a * Quaternion.Inverse(b);
            float s = Math.Min(1f, Math.Abs(d.W) / (float)Math.Sqrt(d.X * d.X + d.Y * d.Y + d.Z * d.Z + d.W * d.W));
            return (float)(2.0 * Math.Acos(s) * 180.0 / Math.PI);
        }

        private JoltPrim HoveringCube(out Vector3 start, out Quaternion startRotation)
        {
            RecreateWeightless();   // buoyancy 1.0 makes gravity not decide the result; a scene without gravity is the same
            JoltPrim cube = AddPhysicalBox(new Vector3(60f, 60f, Ground + 5f), SecondLifeCube);
            Seconds(1.5f);
            start = PositionOf(cube);
            startRotation = cube.Rotation;
            return cube;
        }

        [TestCase(1f, 0.459f, 0.801f, 0.995f, 0.1f)]
        [TestCase(5f, 2.683f, 4.006f, 4.966f, 0.3f)]
        public void LlMoveToTargetMovesAHoveringCubeAsInSecondLife(float distance, float at02, float at05, float at15, float tolerance)
        {
            Vector3 start;
            Quaternion startRotation;
            JoltPrim cube = HoveringCube(out start, out startRotation);

            cube.SetMoveToTarget(start + new Vector3(distance, 0f, 0f), 0.3f);

            Seconds(0.2f);
            Assert.That((PositionOf(cube) - start).Length(), Is.EqualTo(at02).Within(tolerance), "0.2 s");
            Seconds(0.3f);
            Assert.That((PositionOf(cube) - start).Length(), Is.EqualTo(at05).Within(tolerance), "0.5 s");
            Seconds(1.0f);
            Assert.That((PositionOf(cube) - start).Length(), Is.EqualTo(at15).Within(tolerance), "1.5 s");
            Assert.That(TurnDegrees(cube.Rotation, startRotation), Is.LessThan(1f), "it does not turn");
        }

        [Test]
        public void LlApplyImpulseGivesAHoveringCubeTheSpeedTheImpulseIsWorthAsInSecondLife()
        {
            Vector3 start;
            Quaternion startRotation;
            JoltPrim cube = HoveringCube(out start, out startRotation);

            cube.AddForce(new Vector3(cube.Mass * 2f, 0f, 0f), ForceType.GlobalLinearImpulse);

            Seconds(0.2f);
            Assert.That(cube.Velocity.Length(), Is.EqualTo(2.0f).Within(0.1f), "0.2 s: 2 m/s");
            Seconds(0.3f);
            Assert.That(cube.Velocity.Length(), Is.EqualTo(2.0f).Within(0.1f), "0.5 s");
            Seconds(1.0f);
            Assert.That(cube.Velocity.Length(), Is.EqualTo(2.0f).Within(0.1f), "1.5 s");
            Assert.That((PositionOf(cube) - start).Length(), Is.EqualTo(3.022f).Within(0.15f), "1.5 s: about 3 m (Second Life: 3.022)");
        }

        [Test]
        public void LlRotLookAtTurnsAHoveringCubeNinetyDegreesAsInSecondLife()
        {
            Vector3 start;
            Quaternion startRotation;
            JoltPrim cube = HoveringCube(out start, out startRotation);

            cube.SetRotLookAtTarget(Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)Math.PI / 2f) * startRotation, 1.0f, 0.4f);

            Seconds(0.2f);
            Assert.That(TurnDegrees(cube.Rotation, startRotation), Is.EqualTo(36.1f).Within(4f), "0.2 s");
            Seconds(0.3f);
            Assert.That(TurnDegrees(cube.Rotation, startRotation), Is.EqualTo(66.3f).Within(4f), "0.5 s");
            Seconds(1.0f);
            Assert.That(TurnDegrees(cube.Rotation, startRotation), Is.EqualTo(89.9f).Within(4f), "1.5 s");
            Assert.That((PositionOf(cube) - start).Length(), Is.LessThan(0.01f), "it does not move");
        }

        /// <summary>llSetTorque is a torque that goes on acting, as llSetForce is a force that does: a hovering cube given mass * 0.1 about Z turned faster and faster (Second Life: 0.3, 1.0 and 2.9 rad/s at 0.2, 0.5 and 1.5 s; 127 degrees at 1.5 s). Halcyon's did nothing.</summary>
        [Test]
        public void ATorqueSpinsAHoveringCubeUpAsInSecondLife()
        {
            Vector3 start;
            Quaternion startRotation;
            JoltPrim cube = HoveringCube(out start, out startRotation);

            cube.Torque = new Vector3(0f, 0f, cube.Mass * 0.1f);

            Seconds(0.2f);
            Assert.That(cube.AngularVelocity.Z, Is.EqualTo(0.305f).Within(0.15f), "0.2 s");
            Seconds(0.3f);
            Assert.That(cube.AngularVelocity.Z, Is.EqualTo(0.993f).Within(0.2f), "0.5 s");
            Seconds(1.0f);
            Assert.That(cube.AngularVelocity.Z, Is.EqualTo(2.865f).Within(0.4f), "1.5 s");
            Assert.That(TurnDegrees(cube.Rotation, startRotation), Is.EqualTo(127.4f).Within(20f), "1.5 s");
            Assert.That((PositionOf(cube) - start).Length(), Is.LessThan(0.01f), "it does not move");
            Assert.That(cube.Torque.Z, Is.EqualTo(cube.Mass * 0.1f).Within(0.001f), "llGetTorque reads it back");
        }
    }
}
