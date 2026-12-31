using System;
using System.Collections.Generic;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Framework;
using Halcyon.Physics.Manager;
using Halcyon.Physics.Manager.Vehicle;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// A physical object that arrives from a neighbour goes on from the pose it arrived with: it rested on the ground there, or rolled or slid along it, a contact's depth in it, and does the same here. One that
    /// arrives in the ground, because the regions' land differs, is put on the surface and no higher.
    /// </summary>
    public partial class JoltPrimTests
    {
        public enum Arriving
        {
            Ball,
            Plate,
            Linkset,
            Vehicle,
        }

        private const JoltScene.AddPrimShapeFlags ArrivingFlags = JoltScene.AddPrimShapeFlags.Physical | JoltScene.AddPrimShapeFlags.FromCrossing;

        /// <summary>The object as the region adds one that a neighbour sent: its pose on the ground's plane with its lowest point <paramref name="over"/> over it (negative: in it), and its velocity along the ground.</summary>
        private JoltPrim Arrive(Arriving kind, float slope, float over, float speed, JoltScene.AddPrimShapeFlags flags, out Vector3 at)
        {
            Quaternion lying = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan(slope));
            Vector3 up = Vector3.UnitZ * lying, down = Vector3.UnitX * lying;
            Vector3 size = kind == Arriving.Plate ? new Vector3(0.5f, 0.5f, 0.02f) : kind == Arriving.Vehicle ? new Vector3(3f, 1.5f, 0.5f) : new Vector3(0.5f, 0.5f, 0.5f);
            bool round = kind == Arriving.Ball || kind == Arriving.Linkset;
            Material material = kind == Arriving.Plate ? Slippery(600f) : Material.WOOD;

            // A neighbour sends the root's physics properties with it: a car's are those of one made here
            byte[] properties = null;
            if (kind == Arriving.Vehicle)
            {
                JoltPrim made = AddPhysicalBox(new Vector3(20f, 20f, 90f), size);
                made.SetVehicleType(VehicleType.Car);
                WaitFor(made);
                properties = made.GetSerializedPhysicsProperties();
                m_scene.RemovePrim(made);
            }

            at = new Vector3(60.3f, 100.2f, 60f - slope * 60.3f) + up * (size.Z / 2f + over);
            List<BulkShapeData> shapes = new List<BulkShapeData>();
            for (int i = 0; i < (kind == Arriving.Linkset ? 3 : 1); i++)
            {
                PrimitiveBaseShape pbs = round ? PrimitiveBaseShape.CreateSphere() : PrimitiveBaseShape.CreateBox();
                pbs.Scale = size;
                shapes.Add(new BulkShapeData
                {
                    Pbs = pbs,
                    Position = i == 0 ? at : new Vector3(0f, i == 1 ? 0.6f : -0.6f, 0f),
                    Rotation = i == 0 ? lying : Quaternion.Identity,
                    Size = size,
                    Material = material,
                    PhysicsProperties = i == 0 ? properties : null,
                    Velocity = i == 0 ? down * speed : Vector3.Zero,
                    AngularVelocity = i == 0 && round ? new Vector3(0f, speed / (size.Z / 2f), 0f) : Vector3.Zero,
                    PartName = "part",
                    ObjectReceivedOn = Util.GetLongTickCount(),
                });
            }

            System.Threading.Tasks.Task add = System.Threading.Tasks.Task.Run(() => m_scene.BulkAddPrimShapes(shapes, flags));
            Assert.That(add.Wait(10000), Is.True, "BulkAddPrimShapes did not finish");
            return shapes[0].OutActor;
        }

        /// <summary>Over the ground's plane by its lowest point, along the ground's normal.</summary>
        private static float OverTheSlope(Arriving kind, Vector3 position, float slope)
        {
            float half = kind == Arriving.Plate ? 0.01f : 0.25f;
            return (position.Z - (60f - slope * position.X)) / MathF.Sqrt(1f + slope * slope) - half;
        }

        /// <summary>Where the object is after each of the next 60 steps.</summary>
        private List<Vector3> Follow(JoltPrim prim)
        {
            List<Vector3> path = new List<Vector3>();
            for (int i = 0; i < 60; i++)
            {
                Step(1);
                path.Add(PositionOf(prim));
            }

            return path;
        }

        /// <summary>
        /// On the ground, 2 mm in it and 2 mm over it, on three slopes: an object that arrives is where it was, and moves as the same object does that was in this region all along, in the same pose and at the
        /// same speed. (A ball hops a little on the land's seams either way.)
        /// </summary>
        [Test]
        public void WhatArrivesOnTheGroundGoesOnFromWhereItIs([Values] Arriving kind, [Values(0f, 0.07f, 0.3f)] float slope, [Values(0f, -0.002f, 0.002f)] float over)
        {
            const float speed = 3f;
            RecreateWithHeightmap((x, y) => 60f - slope * x);
            Vector3 at, elsewhere;
            JoltPrim arrived = Arrive(kind, slope, over, speed, ArrivingFlags, out at);
            Assert.That(BodyPositionOf(arrived).Z, Is.EqualTo(at.Z).Within(0.0005f), "where it was");
            List<Vector3> path = Follow(arrived);

            RecreateWithHeightmap((x, y) => 60f - slope * x);
            JoltPrim here = Arrive(kind, slope, over + 5f, speed, JoltScene.AddPrimShapeFlags.Physical, out elsewhere);
            RunSync(scene => scene.World.Bodies.SetPosition(here.Body, PhysUtil.OmvVectorToJolt(at), JoltPhysicsSharp.Activation.Activate));
            List<Vector3> expected = Follow(here);

            for (int i = 0; i < path.Count; i++) Assert.That(Vector3.Distance(path[i], expected[i]), Is.LessThan(0.01f), "step " + i + ": " + path[i] + ", not " + expected[i]);
            if (kind != Arriving.Vehicle) Assert.That(path[59].X, Is.GreaterThan(at.X + 1.5f), "it goes on");
        }

        [Test]
        public void WhatArrivesInTheGroundIsPutOnIt([Values] Arriving kind, [Values(0f, 0.07f)] float slope, [Values(-0.3f, -4f)] float over)
        {
            RecreateWithHeightmap((x, y) => 60f - slope * x);
            Vector3 at;
            JoltPrim arrived = Arrive(kind, slope, over, 3f, ArrivingFlags, out at);

            Assert.That(OverTheSlope(kind, BodyPositionOf(arrived), slope), Is.InRange(-0.004f, 0.001f), "on the surface and no higher");
        }

        /// <summary>Rezzing and loading are as they were: what touches the ground is made 0.1 m over it.</summary>
        [Test]
        public void WhatIsRezzedOnTheGroundIsStillLiftedOverIt()
        {
            RecreateWithHeightmap((x, y) => 60f);
            Vector3 at;
            JoltPrim rezzed = Arrive(Arriving.Ball, 0f, 0f, 0f, JoltScene.AddPrimShapeFlags.Physical, out at);

            Assert.That(BodyPositionOf(rezzed).Z, Is.EqualTo(at.Z + 0.1f).Within(0.01f));
        }

        /// <summary>Slippery plates that arrive lying on a long slope, at the places and speeds of a day's traffic, all slide on to its foot.</summary>
        [Test]
        public void PlatesThatArriveOnASlopeStayOnTheGround([Values(0.01f, 0.02f, 0.05f)] float thick)
        {
            RecreateWithHeightmap((x, y) => FallingEast(x));
            Quaternion lying = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan(GentleSlope));
            Vector3 size = new Vector3(0.5f, 0.5f, thick);
            List<JoltPrim> plates = new List<JoltPrim>();
            for (int i = 0; i < 100; i++)
            {
                float x = 0.1f + i % 2 * 3f + i * 0.0131f;
                PrimitiveBaseShape pbs = PrimitiveBaseShape.CreateBox();
                pbs.Scale = size;
                BulkShapeData data = new BulkShapeData
                {
                    Pbs = pbs,
                    Position = new Vector3(x, 45f + i * 1.6193f, FallingEast(x) + thick / 2f - 0.001f),
                    Rotation = lying,
                    Size = size,
                    Material = Slippery(new[] { 30f, 600f, 1150f, 2700f, 7850f }[i % 5]),
                    Velocity = new Vector3(1f, 0f, -GentleSlope) * (1f + i % 7),
                };
                plates.Add(System.Threading.Tasks.Task.Run(() => m_scene.AddPrimShape("plate", ArrivingFlags, data)).Result);
            }

            WaitFor(plates.ToArray());
            List<string> wrong = new List<string>();
            for (int second = 0; second < 25; second++)
            {
                Seconds(1f);
                for (int i = 0; i < plates.Count; i++)
                {
                    if (plates[i] == null) continue;

                    Vector3 at = PositionOf(plates[i]);
                    if (at.Z < FallingEast(at.X)) wrong.Add("plate " + i + " under the ground at " + at);
                    else if (plates[i].Velocity.X < 0.5f) wrong.Add("plate " + i + " stopped at " + at);
                    else if (at.X < 235f) continue;

                    m_scene.RemovePrim(plates[i]);
                    plates[i] = null;
                }
            }

            Assert.That(wrong, Is.Empty);
        }
    }
}
