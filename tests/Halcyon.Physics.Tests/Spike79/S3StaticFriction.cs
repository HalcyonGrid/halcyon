using System;
using System.Numerics;
using JoltPhysicsSharp;
using NUnit.Framework;

namespace Halcyon.Physics.Tests.Spike79
{
    /// <summary>
    /// Brief 79 part 1, spike S3: can static and dynamic friction be emulated per contact? The contact callback sets the static coefficient
    /// while the contact's tangential slip speed is below a threshold and the dynamic one above it. A box on a ramp tilted a degree at a
    /// time finds the angle it starts to slide at; a box sent sliding on the flat gives the deceleration; a resting stack is watched for
    /// chatter. Prints; asserts nothing.
    /// </summary>
    [TestFixture, Explicit, Category("Spike79")]
    public class S3StaticFriction
    {
        private const float MuS = 0.6f, MuK = 0.4f, G = 9.8f;

        /// <summary>The callback under test: <paramref name="threshold"/> 0 means the dynamic coefficient always (today's rule).</summary>
        private static void UseTwoCoefficients(SpikeWorld w, float threshold)
        {
            TwoCoefficients rule = new TwoCoefficients { Threshold = threshold };
            w.World.System.OnContactAdded += rule.Apply;
            w.World.System.OnContactPersisted += rule.Apply;
        }

        private sealed class TwoCoefficients
        {
            public float Threshold;
            public bool SubtractGravity = s_subtractGravity;

            public void Apply(PhysicsSystem system, in Body body1, in Body body2, in ContactManifold manifold, ref ContactSettings settings)
            {
                if (Threshold <= 0f)
                {
                    settings.CombinedFriction = MuK;
                    return;
                }

                Vector3 n = manifold.WorldSpaceNormal;
                float slip = 0f;

                // Jolt has already added this step's gravity to the velocities when it calls back (gravity, then the narrow phase,
                // then the solver), so a body at rest reads g dt; the slip that decides is the one before it.
                Vector3 gravityStep = system.Gravity * SpikeWorld.Dt;
                Vector3 gravity1 = body1.MotionType == MotionType.Dynamic && SubtractGravity ? gravityStep : Vector3.Zero;
                Vector3 gravity2 = body2.MotionType == MotionType.Dynamic && SubtractGravity ? gravityStep : Vector3.Zero;
                for (uint i = 0; i < manifold.PointCount; i++)
                {
                    Vector3 p = manifold.GetWorldSpaceContactPointOn1(i);
                    Vector3 rel = (body1.GetPointVelocity(p) - gravity1) - (body2.GetPointVelocity(p) - gravity2);
                    Vector3 tangential = rel - Vector3.Dot(rel, n) * n;
                    slip = Math.Max(slip, tangential.Length());
                }

                settings.CombinedFriction = slip < Threshold ? MuS : MuK;
            }
        }

        /// <summary>The first run measured the slip with this step's gravity in it: the static coefficient never held (see the progress file).</summary>
        private static bool s_subtractGravity = true;

        [Test]
        public void TheAngleABoxStartsToSlideWhenTheSlipIncludesThisStepsGravity()
        {
            s_subtractGravity = false;
            try
            {
                TheAngleABoxStartsToSlide();
            }
            finally
            {
                s_subtractGravity = true;
            }
        }

        [Test]
        public void TheAngleABoxStartsToSlide()
        {
            TestContext.Out.WriteLine("expected: static atan(" + MuS + ") = " + (Math.Atan(MuS) * 180 / Math.PI).ToString("F1") + " deg, dynamic only atan(" + MuK + ") = " + (Math.Atan(MuK) * 180 / Math.PI).ToString("F1"));
            foreach (float threshold in new[] { 0f, 0.01f, 0.03f, 0.05f })
            {
                int firstSlide = -1;
                for (int degrees = 15; degrees <= 40 && firstSlide < 0; degrees++)
                {
                    if (Slides(threshold, degrees)) firstSlide = degrees;
                }

                TestContext.Out.WriteLine(string.Format("threshold {0} m/s: first slides at {1} deg", threshold, firstSlide));
            }
        }

        /// <summary>A 0.5 m box placed at rest on a ramp at this angle: has it moved more than 1 cm down it after 2 s?</summary>
        private static bool Slides(float threshold, int degrees)
        {
            using SpikeWorld w = new SpikeWorld();
            UseTwoCoefficients(w, threshold);
            Quaternion tilt = Quaternion.CreateFromAxisAngle(Vector3.UnitY, degrees * MathF.PI / 180f);
            Vector3 rampCentre = new Vector3(128f, 128f, SpikeWorld.Ground + 6f);
            w.Add(new BoxShape(new Vector3(6f, 2f, 0.25f), 0.05f), rampCentre, tilt, 0f, motion: MotionType.Static);
            Vector3 up = Vector3.Transform(Vector3.UnitZ, tilt);
            Vector3 start = rampCentre + up * (0.25f + 0.25f);
            BodyID box = w.Add(new BoxShape(new Vector3(0.25f, 0.25f, 0.25f), 0.025f), start, tilt, 2500f * 0.125f);
            w.Step(133);
            return Vector3.Distance(w.Bodies.GetPosition(box), start) > 0.01f;
        }

        [Test]
        public void TheDecelerationOfASlide()
        {
            TestContext.Out.WriteLine("expected mu_k g = " + (MuK * G));
            foreach (float threshold in new[] { 0f, 0.01f, 0.03f, 0.05f })
            {
                using SpikeWorld w = new SpikeWorld();
                UseTwoCoefficients(w, threshold);
                w.Add(new BoxShape(new Vector3(50f, 50f, 0.5f), 0.05f), new Vector3(128f, 128f, SpikeWorld.Ground + 0.5f), Quaternion.Identity, 0f, motion: MotionType.Static);
                Vector3 start = new Vector3(100f, 128f, SpikeWorld.Ground + 1.25f);
                BodyID box = w.Add(new BoxShape(new Vector3(0.25f, 0.25f, 0.25f), 0.025f), start, Quaternion.Identity, 2500f * 0.125f);
                w.Step(10);
                const float V0 = 3f;
                w.Bodies.SetLinearVelocity(box, new Vector3(V0, 0f, 0f));
                Vector3 from = w.Bodies.GetPosition(box);
                int steps = 0;
                while (w.Bodies.GetLinearVelocity(box).X > 0.001f && steps < 1000)
                {
                    w.Step();
                    steps++;
                }

                float d = w.Bodies.GetPosition(box).X - from.X;
                TestContext.Out.WriteLine(string.Format("threshold {0}: stopped in {1:F3} s over {2:F3} m: deceleration {3:F2} (from time {4:F2})", threshold, steps * SpikeWorld.Dt, d, V0 * V0 / (2f * d), V0 / (steps * SpikeWorld.Dt)));
            }
        }

        [Test]
        public void AStackAtRest()
        {
            foreach (float threshold in new[] { 0f, 0.01f, 0.03f, 0.05f })
            {
                using SpikeWorld w = new SpikeWorld();
                UseTwoCoefficients(w, threshold);
                w.Add(new BoxShape(new Vector3(50f, 50f, 0.5f), 0.05f), new Vector3(128f, 128f, SpikeWorld.Ground + 0.5f), Quaternion.Identity, 0f, motion: MotionType.Static);
                BodyID[] boxes = new BodyID[8];
                for (int i = 0; i < boxes.Length; i++)
                {
                    boxes[i] = w.Add(new BoxShape(new Vector3(0.25f, 0.25f, 0.25f), 0.025f), new Vector3(128f, 128f, SpikeWorld.Ground + 1.25f + 0.5f * i), Quaternion.Identity, 2500f * 0.125f);
                }

                w.Step(133);
                float peak = 0f;
                for (int s = 0; s < 200; s++)
                {
                    w.Step();
                    foreach (BodyID b in boxes) peak = Math.Max(peak, w.Bodies.GetLinearVelocity(b).Length() + 0.25f * w.Bodies.GetAngularVelocity(b).Length());
                }

                Vector3 top = w.Bodies.GetPosition(boxes[7]);
                TestContext.Out.WriteLine(string.Format("stack of 8, threshold {0}: peak point speed 2 to 5 s {1:F4}, top drift {2:F4}", threshold, peak, new Vector2(top.X - 128f, top.Y - 128f).Length()));
            }
        }
    }
}
