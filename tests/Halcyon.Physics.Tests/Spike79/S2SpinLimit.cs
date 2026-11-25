using System;
using System.Numerics;
using JoltPhysicsSharp;
using NUnit.Framework;

namespace Halcyon.Physics.Tests.Spike79
{
    /// <summary>
    /// Brief 79 part 1, spike S2: is a spin limit above today's 28 rad/s stable? Rolling balls measure the slip v - w r the limit forces;
    /// a 20-box stack, a fast-spinning rod and ball against a thin wall look for jitter, tunnelling and NaN at 62.8, 100 and 200 rad/s with
    /// 1, 2 and 4 collision steps. Prints; asserts nothing.
    /// </summary>
    [TestFixture, Explicit, Category("Spike79")]
    public class S2SpinLimit
    {
        private static readonly float[] Limits = { 28f, 62.8f, 100f, 200f };

        [Test]
        public void RollingSlip()
        {
            TestContext.Out.WriteLine("r v limit | needs w | w after 0.5 s, v, slip v - w r");
            foreach (float r in new[] { 0.05f, 0.15f, 0.3f })
            {
                foreach (float v in new[] { 1f, 2f, 5f, 10f })
                {
                    foreach (float limit in Limits)
                    {
                        using SpikeWorld w = new SpikeWorld();
                        float mass = 600f * 4f / 3f * MathF.PI * r * r * r;
                        BodyID ball = w.Add(new SphereShape(r), new Vector3(100f, 128f, SpikeWorld.Ground + r), Quaternion.Identity, mass, maxSpin: limit, friction: 1f);
                        w.Bodies.SetLinearAndAngularVelocity(ball, new Vector3(v, 0f, 0f), new Vector3(0f, v / r, 0f));
                        w.Step(33);
                        Vector3 lv = w.Bodies.GetLinearVelocity(ball), av = w.Bodies.GetAngularVelocity(ball);
                        TestContext.Out.WriteLine(string.Format("{0} {1} {2} | {3:F1} | {4:F1} {5:F2} {6:F2}", r, v, limit, v / r, av.Y, lv.X, lv.X - av.Y * r));
                    }
                }
            }
        }

        [Test]
        public void RollingSlipOnABoxFloor()
        {
            // The same roll on a static box instead of the height field, to tell the limit's slip from the terrain's own losses.
            TestContext.Out.WriteLine("floor r v limit | w after 0.5 s, v, slip");
            foreach (bool boxFloor in new[] { false, true })
            {
                foreach ((float r, float v) in new[] { (0.05f, 2f), (0.15f, 5f), (0.05f, 5f), (0.3f, 10f) })
                {
                    using SpikeWorld w = new SpikeWorld();
                    float floor = SpikeWorld.Ground;
                    if (boxFloor)
                    {
                        floor += 1f;
                        w.Add(new BoxShape(new Vector3(50f, 50f, 0.5f), 0.05f), new Vector3(128f, 128f, SpikeWorld.Ground + 0.5f), Quaternion.Identity, 0f, motion: MotionType.Static);
                    }

                    BodyID ball = w.Add(new SphereShape(r), new Vector3(100f, 128.5f, floor + r), Quaternion.Identity, 600f * 4f / 3f * MathF.PI * r * r * r, maxSpin: 200f, friction: 1f);
                    w.Bodies.SetLinearAndAngularVelocity(ball, new Vector3(v, 0f, 0f), new Vector3(0f, v / r, 0f));
                    w.Step(33);
                    Vector3 lv = w.Bodies.GetLinearVelocity(ball), av = w.Bodies.GetAngularVelocity(ball);
                    TestContext.Out.WriteLine(string.Format("{0} {1} {2} 200 | {3:F1} {4:F2} {5:F2}", boxFloor ? "box" : "terrain", r, v, av.Y, lv.X, lv.X - av.Y * r));
                }
            }
        }

        [Test]
        public void TunnellingByPhase()
        {
            // The rod of SpinningIntoAThinWall from eight start positions 2 cm apart.
            TestContext.Out.WriteLine("limit steps | passed of 8");
            foreach (float limit in Limits)
            {
                foreach (int steps in new[] { 1, 2 })
                {
                    int passed = 0;
                    for (int k = 0; k < 8; k++)
                    {
                        using SpikeWorld w = new SpikeWorld { CollisionSteps = steps };
                        w.Add(new BoxShape(new Vector3(0.05f, 2f, 1f), 0.01f), new Vector3(105.05f, 128f, SpikeWorld.Ground + 1f), Quaternion.Identity, 0f, motion: MotionType.Static);
                        BodyID rod = w.Add(new BoxShape(new Vector3(0.5f, 0.01f, 0.01f), 0.005f), new Vector3(104.3f + 0.02f * k, 128f, SpikeWorld.Ground + 0.5f), Quaternion.Identity,
                            600f * 0.02f * 0.02f, maxSpin: limit, friction: 0.5f);
                        w.Bodies.SetLinearAndAngularVelocity(rod, new Vector3(1f, 0f, 0f), Vector3.UnitZ * limit);
                        w.Step(133);
                        if (w.Bodies.GetPosition(rod).X > 105.1f) passed++;
                    }

                    TestContext.Out.WriteLine(limit + " " + steps + " | " + passed);
                }
            }
        }

        [Test]
        public void StackAtRest()
        {
            TestContext.Out.WriteLine("limit steps | peak speed in 2 to 5 s, top box drift xy, top z error, finite");
            foreach (float limit in new[] { 28f, 62.8f, 100f, 200f })
            {
                foreach (int steps in new[] { 1, 2, 4 })
                {
                    using SpikeWorld w = new SpikeWorld { CollisionSteps = steps };
                    BodyID[] boxes = new BodyID[20];
                    for (int i = 0; i < boxes.Length; i++)
                    {
                        boxes[i] = w.Add(new BoxShape(new Vector3(0.25f, 0.25f, 0.25f), 0.025f), new Vector3(128f, 128f, SpikeWorld.Ground + 0.25f + 0.5f * i), Quaternion.Identity,
                            2500f * 0.125f, maxSpin: limit, friction: 0.6f);
                    }

                    w.Step(133);
                    float peak = 0f;
                    bool finite = true;
                    for (int s = 0; s < 200; s++)
                    {
                        w.Step();
                        foreach (BodyID b in boxes)
                        {
                            Vector3 v = w.Bodies.GetLinearVelocity(b);
                            finite &= SpikeWorld.Finite(v);
                            peak = Math.Max(peak, v.Length());
                        }
                    }

                    Vector3 top = w.Bodies.GetPosition(boxes[19]);
                    TestContext.Out.WriteLine(string.Format("{0} {1} | {2:F4} {3:F4} {4:F4} {5}", limit, steps, peak,
                        new Vector2(top.X - 128f, top.Y - 128f).Length(), top.Z - (SpikeWorld.Ground + 0.25f + 0.5f * 19), finite));
                }
            }
        }

        [Test]
        public void SpinningIntoAThinWall()
        {
            // A static wall 0.1 m thick whose near face is at x = 105; a body moving at 1 m/s towards it, spinning at the limit.
            TestContext.Out.WriteLine("body limit steps | ended at x (wall 105 to 105.1), passed, finite");
            foreach ((string name, Func<Shape> shape, float mass, Vector3 spinAxis, float startX, float z) in new (string, Func<Shape>, float, Vector3, float, float)[]
            {
                ("rod 1 m", () => new BoxShape(new Vector3(0.5f, 0.01f, 0.01f), 0.005f), 600f * 1f * 0.02f * 0.02f, Vector3.UnitZ, 104.3f, 0.5f),
                ("ball r 0.05", () => new SphereShape(0.05f), 600f * 4f / 3f * MathF.PI * 0.05f * 0.05f * 0.05f, Vector3.UnitY, 104.5f, 0.05f),
            })
            {
                foreach (float limit in Limits)
                {
                    foreach (int steps in new[] { 1, 2, 4 })
                    {
                        using SpikeWorld w = new SpikeWorld { CollisionSteps = steps };
                        w.Add(new BoxShape(new Vector3(0.05f, 2f, 1f), 0.01f), new Vector3(105.05f, 128f, SpikeWorld.Ground + 1f), Quaternion.Identity, 0f, motion: MotionType.Static);
                        BodyID body = w.Add(shape(), new Vector3(startX, 128f, SpikeWorld.Ground + z), Quaternion.Identity, mass, maxSpin: limit, friction: 0.5f);
                        w.Bodies.SetLinearAndAngularVelocity(body, new Vector3(1f, 0f, 0f), spinAxis * limit);
                        bool finite = true;
                        for (int s = 0; s < 133; s++)
                        {
                            w.Step();
                            finite &= SpikeWorld.Finite(w.Bodies.GetPosition(body));
                        }

                        Vector3 p = w.Bodies.GetPosition(body);
                        TestContext.Out.WriteLine(string.Format("{0} {1} {2} | {3:F3} {4} {5}", name, limit, steps, p.X, p.X > 105.1f ? "PASSED" : "-", finite));
                    }
                }
            }
        }
    }
}
