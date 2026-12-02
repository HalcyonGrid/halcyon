using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using JoltPhysicsSharp;
using NUnit.Framework;

namespace Halcyon.Physics.Tests.Spike79
{
    /// <summary>
    /// Brief 79 part 1, spike S6: can wind be on everywhere at low cost? The S4 air model with the wind as the air's velocity (Zephyr's ground
    /// zone over flat terrain is the aloft value turned by the terrain, the same speed: one uniform field here), a sleep rule (a resting body
    /// stays asleep while the wind's largest possible push on it, 1/2 rho Cp A_max |w|^2, is under what holds it, mu m g, or C_rr m g for a ball;
    /// checked again after 2 s or when the wind there changes by 0.25 m/s), and the air forces updated every 1, 2, 4 or 8 steps. Bare world.
    /// Prints; asserts nothing.
    /// </summary>
    [TestFixture, Explicit, Category("Spike79")]
    public class S6Wind
    {
        private const float G = 9.8f, Friction = 0.8f, TerrainFriction = 0.2f, RollingResistance = 0.01f;

        private sealed class Thing
        {
            public string Kind;
            public AirModel.Body Air;
            public Vector3 Start;
            public float Hold;
            public float MaxFaceArea;
            public int NextCheck;
            public Vector3 WindAtCheck = new Vector3(float.NaN);
        }

        private static Thing Box(SpikeWorld w, string kind, Vector3 size, float density, Vector3 at, bool ball = false)
        {
            Thing t = new Thing { Kind = kind, Start = at };
            float volume = ball ? 4f / 3f * MathF.PI * size.X * size.X * size.X : size.X * size.Y * size.Z;
            t.Air = new AirModel.Body { Mass = density * volume, Volume = volume, MagnusRadius = ball ? size.X : 0f };
            Shape shape = ball ? new SphereShape(size.X) : new BoxShape(size / 2f, Math.Min(0.05f, 0.25f * Math.Min(size.X, Math.Min(size.Y, size.Z))));
            t.Air.Id = w.Add(shape, at, Quaternion.Identity, t.Air.Mass, friction: Friction);
            if (ball) AirModel.AddSphereHullFaces(t.Air.Faces, size.X, 8, 4);
            else AirModel.AddBoxFaces(t.Air.Faces, size / 2f, Vector3.Zero);
            t.MaxFaceArea = ball ? MathF.PI * size.X * size.X : t.Air.Faces.Max(f => f.Area);
            float mu = MathF.Sqrt(Friction * TerrainFriction);
            t.Hold = (ball ? RollingResistance : mu) * t.Air.Mass * G;
            return t;
        }

        private static List<Thing> Populate(SpikeWorld w)
        {
            List<Thing> things = new List<Thing>();
            for (int i = 0; i < 1000; i++)
            {
                bool light = i % 2 == 1;
                things.Add(Box(w, light ? "box 0.5 m, density 50" : "box 0.5 m, wood 600", new Vector3(0.5f), light ? 50f : 600f,
                    new Vector3(8f + 4f * (i % 32), 8f + 4f * (i / 32), SpikeWorld.Ground + 0.25f)));
            }

            for (int i = 0; i < 100; i++)
            {
                things.Add(Box(w, "sheet 1 x 1 x 0.01 wood, resting", new Vector3(1f, 1f, 0.01f), 600f, new Vector3(10f + 4f * (i % 32), 140f + 4f * (i / 32), SpikeWorld.Ground + 0.005f)));
            }

            for (int i = 0; i < 100; i++)
            {
                things.Add(Box(w, "ball 0.2 m wood, resting", new Vector3(0.1f), 600f, new Vector3(10f + 4f * (i % 32), 160f + 4f * (i / 32), SpikeWorld.Ground + 0.1f), ball: true));
            }

            for (int i = 0; i < 50; i++)
            {
                things.Add(Box(w, "balloon 0.6 m, density 1.22, in the air", new Vector3(0.3f), 1.22f, new Vector3(10f + 4f * (i % 25), 200f + 4f * (i / 25), SpikeWorld.Ground + 5f), ball: true));
            }

            return things;
        }

        private sealed class Result
        {
            public double JoltMs, ModelMs;
            public int Updated, Asleep;
            public Dictionary<string, (float mean, float max, int moved)> Moves = new Dictionary<string, (float, float, int)>();
        }

        private static Result Run(Vector3 wind, bool model, bool sleepRule, int cadence, int steps = 400)
        {
            using SpikeWorld w = new SpikeWorld();
            AirModel air = new AirModel { Wind = wind };
            List<Thing> things = Populate(w);
            w.Step(200);

            Result r = new Result();
            Stopwatch jolt = new Stopwatch(), modelTime = new Stopwatch();
            for (int s = 0; s < steps; s++)
            {
                modelTime.Start();
                if (model && s % cadence == 0)
                {
                    foreach (Thing t in things)
                    {
                        if (sleepRule && !w.Bodies.IsActive(t.Air.Id))
                        {
                            if (s < t.NextCheck && Vector3.Distance(wind, t.WindAtCheck) < 0.25f) continue;
                            t.NextCheck = s + 133;
                            t.WindAtCheck = wind;
                            if (0.5f * 1.225f * air.Cp * t.MaxFaceArea * wind.LengthSquared() < t.Hold) continue;
                        }

                        air.Apply(w.Bodies, t.Air, SpikeWorld.Dt * cadence);
                        r.Updated++;
                    }
                }

                modelTime.Stop();
                jolt.Start();
                w.Step();
                jolt.Stop();
            }

            r.JoltMs = jolt.Elapsed.TotalMilliseconds / steps;
            r.ModelMs = modelTime.Elapsed.TotalMilliseconds / steps;
            foreach (IGrouping<string, Thing> g in things.GroupBy(t => t.Kind))
            {
                List<float> d = g.Select(t => { Vector3 p = w.Bodies.GetPosition(t.Air.Id); return new Vector2(p.X - t.Start.X, p.Y - t.Start.Y).Length(); }).ToList();
                r.Moves[g.Key] = (d.Average(), d.Max(), d.Count(x => x > 0.01f));
            }

            r.Asleep = things.Count(t => !w.Bodies.IsActive(t.Air.Id));
            return r;
        }

        private static void Print(string name, Result r)
        {
            TestContext.Out.WriteLine(string.Format("{0}: Jolt {1:F3} ms a step, air {2:F3} ms a step, {3:F0} bodies updated a step, {4} of 1250 asleep at the end", name, r.JoltMs, r.ModelMs, r.Updated / 400.0, r.Asleep));
            foreach (var kv in r.Moves) TestContext.Out.WriteLine(string.Format("    {0}: moved in 6 s mean {1:F3} m, most {2:F3} m, {3} moved more than 1 cm", kv.Key, kv.Value.mean, kv.Value.max, kv.Value.moved));
        }

        [Test]
        public void DefaultAndGale()
        {
            Print("no air model", Run(Vector3.Zero, false, false, 1));
            Print("still air, air model, sleep rule", Run(Vector3.Zero, true, true, 1));
            Print("wind 2 m/s, air model, sleep rule", Run(new Vector3(2f, 0f, 0f), true, true, 1));
            Print("wind 2 m/s, air model, no sleep rule", Run(new Vector3(2f, 0f, 0f), true, false, 1));
            Print("gale 20 m/s, air model, sleep rule", Run(new Vector3(20f, 0f, 0f), true, true, 1));
        }

        [Test]
        public void Cadence()
        {
            foreach (int cadence in new[] { 1, 2, 4, 8 })
            {
                Print("wind 2 m/s, sleep rule, air every " + cadence + " steps", Run(new Vector3(2f, 0f, 0f), true, true, cadence));
            }
        }

        [Test]
        public void AFallingSheetDrifts()
        {
            foreach (float speed in new[] { 0f, 1f, 2f, 5f })
            {
                foreach (int cadence in new[] { 1, 8 })
                {
                    using SpikeWorld w = new SpikeWorld();
                    AirModel air = new AirModel { Wind = new Vector3(speed, 0f, 0f) };
                    Thing sheet = Box(w, "sheet", new Vector3(1f, 1f, 0.01f), 600f, new Vector3(128f, 128f, SpikeWorld.Ground + 30f));
                    w.Bodies.SetRotation(sheet.Air.Id, Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.1f), Activation.Activate);
                    int s = 0;
                    while (w.Bodies.GetPosition(sheet.Air.Id).Z > SpikeWorld.Ground + 0.5f && s < 4000)
                    {
                        if (s % cadence == 0) air.Apply(w.Bodies, sheet.Air, SpikeWorld.Dt * cadence);
                        w.Step();
                        s++;
                    }

                    Vector3 p = w.Bodies.GetPosition(sheet.Air.Id);
                    TestContext.Out.WriteLine(string.Format("wood sheet dropped from 30 m, tilted 6 deg, wind {0} m/s, air every {1}: lands in {2:F1} s, {3:F2} m downwind, {4:F2} m across",
                        speed, cadence, s * SpikeWorld.Dt, p.X - 128f, p.Y - 128f));
                }
            }
        }
    }
}
