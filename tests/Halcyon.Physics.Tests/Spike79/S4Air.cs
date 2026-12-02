using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using JoltPhysicsSharp;
using NUnit.Framework;

namespace Halcyon.Physics.Tests.Spike79
{
    /// <summary>
    /// Brief 79 part 1, spike S4: is one air model (<see cref="AirModel"/>) stable and cheap? Bare Jolt world, Jolt's damping off.
    /// Prints; asserts nothing.
    /// </summary>
    [TestFixture, Explicit, Category("Spike79")]
    public class S4Air
    {
        private const float G = 9.8f;

        private static AirModel.Body AddBox(SpikeWorld w, Vector3 size, float density, Vector3 at, Quaternion rot, float maxSpin = 28f)
        {
            Vector3 half = size / 2f;
            float volume = size.X * size.Y * size.Z;
            AirModel.Body b = new AirModel.Body { Mass = density * volume, Volume = volume };
            b.Id = w.Add(new BoxShape(half, Math.Min(0.05f, 0.5f * Math.Min(half.X, Math.Min(half.Y, half.Z)))), at, rot, b.Mass, maxSpin: maxSpin);
            AirModel.AddBoxFaces(b.Faces, half, Vector3.Zero);
            return b;
        }

        private static AirModel.Body AddSphere(SpikeWorld w, float r, float density, Vector3 at, bool hull, float maxSpin = 28f)
        {
            float volume = 4f / 3f * MathF.PI * r * r * r;
            AirModel.Body b = new AirModel.Body { Mass = density * volume, Volume = volume, MagnusRadius = r };
            b.Id = w.Add(new SphereShape(r), at, Quaternion.Identity, b.Mass, maxSpin: maxSpin);
            if (hull) AirModel.AddSphereHullFaces(b.Faces, r);
            else AirModel.AddBoxFaces(b.Faces, new Vector3(r, r, r), Vector3.Zero);
            return b;
        }

        private static void Run(SpikeWorld w, AirModel air, IEnumerable<AirModel.Body> bodies, int steps, Action<int> each = null)
        {
            for (int s = 0; s < steps; s++)
            {
                foreach (AirModel.Body b in bodies) air.Apply(w.Bodies, b, SpikeWorld.Dt);
                w.Step();
                each?.Invoke(s);
            }
        }

        /// <summary>The speed the body settles at falling in still air of 1.225 kg/m^3, started at the handbook's terminal velocity.</summary>
        private static float ModelTerminal(Func<SpikeWorld, AirModel.Body> make, float handbook, float cp)
        {
            // Air buoyancy is left out here, so that the drag alone is compared with the handbook's.
            using SpikeWorld w = new SpikeWorld();
            AirModel air = new AirModel { FixedDensity = 1.225f, Cp = cp };
            AirModel.Body b = make(w);
            w.Bodies.SetLinearVelocity(b.Id, new Vector3(0f, 0f, -handbook));
            float last = 0f;
            for (int s = 0; s < 2000; s++)
            {
                air.Apply(w.Bodies, b, SpikeWorld.Dt, buoyancy: false);
                w.Step();
                last = -w.Bodies.GetLinearVelocity(b.Id).Z;
            }

            return last;
        }

        [TestCase(1.17f)]
        [TestCase(1.0f)]
        public void TerminalVelocities(float cp)
        {
            const float Rho = 1.225f;
            TestContext.Out.WriteLine("Cp " + cp + ": shape | handbook Cd, terminal | model terminal, error, model's effective Cd");
            void Report(string name, float cd, float mass, float area, Func<SpikeWorld, AirModel.Body> make)
            {
                float vt = MathF.Sqrt(2f * mass * G / (Rho * cd * area));
                float model = ModelTerminal(make, vt, cp);
                float effective = 2f * mass * G / (Rho * area * model * model);
                TestContext.Out.WriteLine(string.Format("{0} | {1} {2:F2} | {3:F2} {4:+0.0;-0.0}% {5:F3}", name, cd, vt, model, 100f * (model - vt) / vt, effective));
            }

            // A dense 1 m cube face-on (stone, 2500), its rotation held level by starting level (a cube in a face-on fall has no turning moment).
            Report("cube 1 m, 2500, face-on", 1.05f, 2500f, 1f, w => AddBox(w, Vector3.One, 2500f, new Vector3(128f, 128f, 9000f), Quaternion.Identity));
            float rs = 0.25f, ms = 50f * 4f / 3f * MathF.PI * rs * rs * rs;
            Report("sphere 0.5 m, 50, as its box", 0.47f, ms, MathF.PI * rs * rs, w => AddSphere(w, rs, 50f, new Vector3(128f, 128f, 9000f), hull: false));
            Report("sphere 0.5 m, 50, as its hull", 0.47f, ms, MathF.PI * rs * rs, w => AddSphere(w, rs, 50f, new Vector3(128f, 128f, 9000f), hull: true));
            Report("sphere 0.5 m, 50, as a coarse hull (8 x 4)", 0.47f, ms, MathF.PI * rs * rs, w =>
            {
                AirModel.Body b = AddSphere(w, rs, 50f, new Vector3(128f, 128f, 9000f), hull: true);
                b.Faces.Clear();
                AirModel.AddSphereHullFaces(b.Faces, rs, 8, 4);
                return b;
            });
            Report("sheet 1 x 1 x 0.01 wood flat", 1.17f, 6f, 1f, w => AddBox(w, new Vector3(1f, 1f, 0.01f), 600f, new Vector3(128f, 128f, 9000f), Quaternion.Identity));
        }

        [Test]
        public void ADropFrom200Metres()
        {
            // Fall time from 200 m with the ISA density; against the analytic quadratic-drag fall with the handbook Cd at sea level.
            foreach ((string name, Func<SpikeWorld, AirModel.Body> make, float cd, float mass, float area) in new (string, Func<SpikeWorld, AirModel.Body>, float, float, float)[]
            {
                ("cube 1 m, 2500", w => AddBox(w, Vector3.One, 2500f, new Vector3(128f, 128f, SpikeWorld.Ground + 200.5f), Quaternion.Identity), 1.05f, 2500f, 1f),
                ("sphere 0.5 m, 50 (hull)", w => AddSphere(w, 0.25f, 50f, new Vector3(128f, 128f, SpikeWorld.Ground + 200.25f), hull: true), 0.47f, 50f * 4f / 3f * MathF.PI * 0.015625f, MathF.PI * 0.0625f),
            })
            {
                using SpikeWorld w = new SpikeWorld();
                AirModel air = new AirModel();
                AirModel.Body b = make(w);
                float z0 = w.Bodies.GetPosition(b.Id).Z;
                int steps = 0;
                while (z0 - w.Bodies.GetPosition(b.Id).Z < 200f && steps < 5000)
                {
                    air.Apply(w.Bodies, b, SpikeWorld.Dt);
                    w.Step();
                    steps++;
                }

                float vt = MathF.Sqrt(2f * mass * G / (1.225f * cd * area));
                double analytic = vt / G * Math.Acosh(Math.Exp(200.0 * G / (vt * vt)));
                TestContext.Out.WriteLine(string.Format("{0}: 200 m in {1:F2} s (analytic {2:F2}, vacuum {3:F2}), speed {4:F1}", name, steps * SpikeWorld.Dt, analytic, Math.Sqrt(400.0 / G), -w.Bodies.GetLinearVelocity(b.Id).Z));
            }
        }

        [Test]
        public void AnArrowTurnsPointFirst()
        {
            // A 0.7 m shaft 8 mm square along +X, with two fins 0.1 x 0.05 at the tail; the centre of mass 0.1 m ahead of the middle (the point's
            // weight). 30 g. Launched at 40 m/s with its axis 30 degrees off the velocity.
            using SpikeWorld w = new SpikeWorld();
            AirModel air = new AirModel();
            StaticCompoundShapeSettings settings = new StaticCompoundShapeSettings();
            using BoxShape shaft = new BoxShape(new Vector3(0.35f, 0.004f, 0.004f), 0.001f);
            using BoxShape finY = new BoxShape(new Vector3(0.05f, 0.025f, 0.0005f), 0.0002f);
            using BoxShape finZ = new BoxShape(new Vector3(0.05f, 0.0005f, 0.025f), 0.0002f);
            settings.AddShape(Vector3.Zero, Quaternion.Identity, shaft);
            settings.AddShape(new Vector3(-0.3f, 0f, 0f), Quaternion.Identity, finY);
            settings.AddShape(new Vector3(-0.3f, 0f, 0f), Quaternion.Identity, finZ);
            StaticCompoundShape compound = new StaticCompoundShape(settings);
            OffsetCenterOfMassShape shape = new OffsetCenterOfMassShape(new Vector3(0.1f, 0f, 0f), compound);
            Quaternion rot = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 30f * MathF.PI / 180f);
            AirModel.Body arrow = new AirModel.Body { Mass = 0.03f, Volume = 0.7f * 0.008f * 0.008f + 2f * 0.1f * 0.05f * 0.001f };
            arrow.Id = w.Add(shape, new Vector3(50f, 128f, SpikeWorld.Ground + 30f), rot, arrow.Mass);
            AirModel.AddBoxFaces(arrow.Faces, new Vector3(0.35f, 0.004f, 0.004f), Vector3.Zero);
            AirModel.AddBoxFaces(arrow.Faces, new Vector3(0.05f, 0.025f, 0.0005f), new Vector3(-0.3f, 0f, 0f));
            AirModel.AddBoxFaces(arrow.Faces, new Vector3(0.05f, 0.0005f, 0.025f), new Vector3(-0.3f, 0f, 0f));
            w.Bodies.SetLinearVelocity(arrow.Id, new Vector3(40f, 0f, 0f));

            bool finite = true;
            Run(w, air, new[] { arrow }, 100, s =>
            {
                if (s % 10 == 9)
                {
                    Vector3 axis = Vector3.Transform(Vector3.UnitX, w.Bodies.GetRotation(arrow.Id));
                    Vector3 v = w.Bodies.GetLinearVelocity(arrow.Id);
                    finite &= SpikeWorld.Finite(v);
                    float angle = MathF.Acos(Math.Clamp(Vector3.Dot(axis, Vector3.Normalize(v)), -1f, 1f)) * 180f / MathF.PI;
                    TestContext.Out.WriteLine(string.Format("arrow t {0:F2} s: angle axis to velocity {1:F1} deg, speed {2:F1}, spin {3:F1}", (s + 1) * SpikeWorld.Dt, angle, v.Length(), w.Bodies.GetAngularVelocity(arrow.Id).Length()));
                }
            });
            TestContext.Out.WriteLine("finite " + finite);
        }

        [Test]
        public void ASheetFlatAndOnEdgeAndAGramSheet()
        {
            foreach ((string name, Vector3 size, float density, Quaternion rot) in new[]
            {
                ("wood sheet 1 x 1 x 0.01 flat", new Vector3(1f, 1f, 0.01f), 600f, Quaternion.Identity),
                ("wood sheet on edge", new Vector3(1f, 1f, 0.01f), 600f, Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2f)),
                ("wood sheet tilted 10 deg", new Vector3(1f, 1f, 0.01f), 600f, Quaternion.CreateFromAxisAngle(Vector3.UnitX, 10f * MathF.PI / 180f)),
                ("1 g sheet 0.25 x 0.25 x 0.002", new Vector3(0.25f, 0.25f, 0.002f), 8f, Quaternion.CreateFromAxisAngle(Vector3.UnitX, 20f * MathF.PI / 180f)),
                ("1 m cube 2500 (control)", Vector3.One, 2500f, Quaternion.Identity),
            })
            {
                foreach (bool guard in new[] { true, false })
                {
                    using SpikeWorld w = new SpikeWorld();
                    AirModel air = new AirModel { Guard = guard };
                    AirModel.Body b = AddBox(w, size, density, new Vector3(128f, 128f, SpikeWorld.Ground + 50f), rot, maxSpin: 200f);
                    float peakSpin = 0f, peakSpeed = 0f;
                    bool finite = true;
                    int steps = 0;
                    while (w.Bodies.GetPosition(b.Id).Z > SpikeWorld.Ground + 1f && steps < 6000)
                    {
                        air.Apply(w.Bodies, b, SpikeWorld.Dt);
                        w.Step();
                        steps++;
                        Vector3 v = w.Bodies.GetLinearVelocity(b.Id), om = w.Bodies.GetAngularVelocity(b.Id);
                        finite &= SpikeWorld.Finite(v) && SpikeWorld.Finite(om);
                        if (!finite) break;
                        peakSpin = Math.Max(peakSpin, om.Length());
                        peakSpeed = Math.Max(peakSpeed, v.Length());
                    }

                    Vector3 p = w.Bodies.GetPosition(b.Id);
                    TestContext.Out.WriteLine(string.Format("{0}, guard {1}: 49 m in {2:F1} s, peak speed {3:F1}, peak spin {4:F1}, drift {5:F1} m, finite {6}", name, guard, steps * SpikeWorld.Dt, peakSpeed, peakSpin,
                        new Vector2(p.X - 128f, p.Y - 128f).Length(), finite));
                }
            }
        }

        [Test]
        public void ASpunBallCurves()
        {
            // 0.22 m across, density 40 (0.22 kg), thrown at 20 m/s along +X, spun about +Z: the Magnus force pushes it to +Y.
            const float R = 0.11f, Density = 40f, V0 = 20f;
            float mass = Density * 4f / 3f * MathF.PI * R * R * R;
            foreach (float spin in new[] { 0f, 10f, 30f, 60f })
            {
                using SpikeWorld w = new SpikeWorld();
                AirModel air = new AirModel();
                AirModel.Body b = AddSphere(w, R, Density, new Vector3(50f, 128f, SpikeWorld.Ground + 30f), hull: true, maxSpin: 200f);
                w.Bodies.SetLinearAndAngularVelocity(b.Id, new Vector3(V0, 0f, 0f), new Vector3(0f, 0f, spin));
                Run(w, air, new[] { b }, 67);
                Vector3 p = w.Bodies.GetPosition(b.Id);

                // Reference: a point mass integrated finely with the handbook sphere Cd 0.47, the same lift law and the spin held.
                Vector3 rp = Vector3.Zero, rv = new Vector3(V0, 0f, 0f);
                double area = Math.PI * R * R;
                for (int i = 0; i < 1005; i++)
                {
                    const float h = 0.001f;
                    float speed = rv.Length();
                    Vector3 drag = -0.5f * 1.225f * 0.47f * (float)area * speed * rv;
                    Vector3 axis = Vector3.Cross(new Vector3(0f, 0f, spin), rv);
                    Vector3 lift = Vector3.Zero;
                    if (spin > 0f)
                    {
                        float s = R * spin / speed;
                        float cl = s < 0.1f ? 1.5f * s : 0.09f + 0.6f * s;
                        lift = 0.5f * 1.225f * (float)area * cl * speed * speed * Vector3.Normalize(axis);
                    }

                    // The air's buoyancy is left out of the reference; the model has it (0.0306 of g at this density).
                    rv += ((drag + lift) / mass + new Vector3(0f, 0f, -G)) * h;
                    rp += rv * h;
                }

                TestContext.Out.WriteLine(string.Format("spin {0} rad/s: after 1.0 s sideways {1:F3} m (reference {2:F3}), along {3:F2} (reference {4:F2}), spin left {5:F1}",
                    spin, p.Y - 128f, rp.Y, p.X - 50f, rp.X, w.Bodies.GetAngularVelocity(b.Id).Z));
            }
        }

        [Test]
        public void ADensityOneBodyFindsItsHeight()
        {
            // A 1 m cube of 1 kg: neutral where the ISA density is 1.0, about 2064 m above sea level.
            foreach (float start in new[] { 0f, 2000f, 8000f })
            {
                using SpikeWorld w = new SpikeWorld(gravity: -G);
                AirModel air = new AirModel();
                AirModel.Body b = AddBox(w, Vector3.One, 1f, new Vector3(128f, 128f, SpikeWorld.Ground + 1f + start), Quaternion.Identity);
                List<string> trace = new List<string>();
                Run(w, air, new[] { b }, 80000, s =>
                {
                    if ((s + 1) % 8000 == 0) trace.Add(string.Format("{0:F0}", w.Bodies.GetPosition(b.Id).Z - SpikeWorld.Ground));
                });
                TestContext.Out.WriteLine(string.Format("density 1 from {0} m: height every 120 s {1}; speed at 1200 s {2:F3}", start, string.Join(" ", trace), w.Bodies.GetLinearVelocity(b.Id).Length()));
            }
        }

        [Test]
        public void AFallingAvatar()
        {
            // The physics character does not turn: a 70 kg box 0.45 x 0.6 x 1.8, upright, its rotation locked, from 1000 m.
            using SpikeWorld w = new SpikeWorld();
            AirModel air = new AirModel();
            Vector3 half = new Vector3(0.225f, 0.3f, 0.9f);
            AirModel.Body b = new AirModel.Body { Mass = 70f, Volume = 0.45f * 0.6f * 1.8f };
            using (BodyCreationSettings s = new BodyCreationSettings(new BoxShape(half, 0.05f), new Vector3(128f, 128f, SpikeWorld.Ground + 1000f), Quaternion.Identity, MotionType.Dynamic, JoltWorld.MovingLayer))
            {
                s.LinearDamping = 0f;
                s.AllowedDOFs = AllowedDOFs.TranslationX | AllowedDOFs.TranslationY | AllowedDOFs.TranslationZ;
                s.OverrideMassProperties = OverrideMassProperties.CalculateInertia;
                s.MassPropertiesOverride = new MassProperties { Mass = 70f };
                b.Id = w.Bodies.CreateAndAddBody(s, Activation.Activate);
            }

            AirModel.AddBoxFaces(b.Faces, half, Vector3.Zero);
            List<string> trace = new List<string>();
            int steps = 0;
            while (w.Bodies.GetPosition(b.Id).Z > SpikeWorld.Ground + 2f && steps < 10000)
            {
                air.Apply(w.Bodies, b, SpikeWorld.Dt);
                w.Step();
                steps++;
                if (steps % 333 == 0) trace.Add(string.Format("{0:F1}", -w.Bodies.GetLinearVelocity(b.Id).Z));
            }

            TestContext.Out.WriteLine(string.Format("avatar from 1000 m: ground in {0:F1} s, speed every 5 s {1}; at the ground {2:F1} m/s; (upright frontal 0.27 m^2, Cp 1.17: {3:F1})",
                steps * SpikeWorld.Dt, string.Join(" ", trace), -w.Bodies.GetLinearVelocity(b.Id).Z, MathF.Sqrt(2f * 70f * G / (1.225f * 1.17f * 0.27f))));
        }

        [Test]
        public void Cost()
        {
            // 1000 cubes of 0.5 m spread out high up, all falling (active, no contacts): the time a step takes without the model, with it,
            // and without it at two collision steps.
            foreach ((string name, bool model, int collisionSteps, int sphereSlices) in new[] { ("no air", false, 1, 0), ("air model, boxes", true, 1, 0), ("no air, 2 collision steps", false, 2, 0),
                ("air model, spheres as a hull of 8 x 4", true, 1, 8), ("air model, spheres as a hull of 16 x 8", true, 1, 16) })
            {
                using SpikeWorld w = new SpikeWorld { CollisionSteps = collisionSteps };
                AirModel air = new AirModel();
                List<AirModel.Body> bodies = new List<AirModel.Body>();
                for (int i = 0; i < 1000; i++)
                {
                    Vector3 at = new Vector3(10f + 7f * (i % 32), 10f + 7f * (i / 32), 5000f);
                    if (sphereSlices == 0)
                    {
                        bodies.Add(AddBox(w, new Vector3(0.5f, 0.5f, 0.5f), 600f, at, Quaternion.Identity));
                    }
                    else
                    {
                        AirModel.Body b = AddSphere(w, 0.25f, 600f, at, hull: true);
                        b.Faces.Clear();
                        AirModel.AddSphereHullFaces(b.Faces, 0.25f, sphereSlices, sphereSlices / 2);
                        bodies.Add(b);
                    }
                }

                for (int s = 0; s < 20; s++) { if (model) foreach (var b in bodies) air.Apply(w.Bodies, b, SpikeWorld.Dt); w.Step(); }
                Stopwatch modelTime = new Stopwatch(), stepTime = new Stopwatch();
                for (int s = 0; s < 200; s++)
                {
                    modelTime.Start();
                    if (model) foreach (var b in bodies) air.Apply(w.Bodies, b, SpikeWorld.Dt);
                    modelTime.Stop();
                    stepTime.Start();
                    w.Step();
                    stepTime.Stop();
                }

                TestContext.Out.WriteLine(string.Format("{0}: Jolt step {1:F3} ms, model {2:F3} ms a step for 1000 bodies ({3:F2} us a body)", name, stepTime.Elapsed.TotalMilliseconds / 200, modelTime.Elapsed.TotalMilliseconds / 200,
                    modelTime.Elapsed.TotalMilliseconds * 1000 / 200 / 1000));
            }
        }
    }
}
