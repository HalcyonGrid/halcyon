using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// The ground is solid: below the terrain's surface is inside the ground, at any depth, and a body that collides with the ground is never left there, whatever its shape, thickness, speed or angle. One that
    /// gets there is put back on the surface and goes on along it.
    /// </summary>
    public partial class JoltPrimTests
    {
        private const float GentleSlope = 0.07f;

        /// <summary>Land that falls to the east, as a slope a slippery plate slides down.</summary>
        private static float FallingEast(float x)
        {
            return 60f - GentleSlope * x;
        }

        /// <summary>A surface so slippery that a plate goes on sliding down <see cref="FallingEast"/>.</summary>
        private static Material Slippery(float density)
        {
            return new Material(0.001f, 0.001f, 0f, density);
        }

        private JoltPrim AddPlate(Vector3 centre, Vector3 size, Material material, Quaternion? rotation = null)
        {
            return AddShapedPrim(PrimitiveBaseShape.CreateBox(), centre, size, true, material, rotation);
        }

        /// <summary>The lowest point of a box against the land under it, sampled over the box (m): negative is in the ground.</summary>
        private float ClearanceOf(JoltPrim box, Vector3 size, Func<float, float, float> land)
        {
            Vector3 at = Vector3.Zero;
            Quaternion rotation = Quaternion.Identity;
            RunSync(scene =>
            {
                at = PhysUtil.JoltVectorToOmv(scene.World.Bodies.GetPosition(box.Body));
                System.Numerics.Quaternion q = scene.World.Bodies.GetRotation(box.Body);
                rotation = new Quaternion(q.X, q.Y, q.Z, q.W);
            });

            float least = float.MaxValue;
            for (int i = 0; i <= 8; i++)
                for (int j = 0; j <= 8; j++)
                    for (int k = -1; k <= 1; k += 2)
                    {
                        Vector3 p = at + new Vector3(size.X * (i / 8f - 0.5f), size.Y * (j / 8f - 0.5f), size.Z * 0.5f * k) * rotation;
                        least = Math.Min(least, p.Z - land(p.X, p.Y));
                    }

            return least;
        }

        /// <summary>Slippery plates of five densities, dropped half a metre on a long slope, followed to its foot: those that were under the ground, and those that stopped on the way.</summary>
        private void SlidePlates(float thick, out List<string> under, out List<string> stopped)
        {
            RecreateWithHeightmap((x, y) => FallingEast(x));
            float[] densities = { 30f, 600f, 1150f, 2700f, 7850f };
            Vector3 size = new Vector3(0.5f, 0.5f, thick);

            List<JoltPrim> plates = new List<JoltPrim>();
            for (int i = 0; i < 150; i++)
            {
                float x = 10f + i % 3 * 3f + i * 0.0131f, y = 45f + i * 1.1193f;
                plates.Add(AddPlate(new Vector3(x, y, FallingEast(x) + 0.5f), size, Slippery(densities[i % 5])));
            }

            WaitFor(plates.ToArray());
            Vector3[] last = plates.Select(PositionOf).ToArray();
            under = new List<string>();
            stopped = new List<string>();
            for (int second = 0; second < 30; second++)
            {
                Seconds(1f);
                for (int i = 0; i < plates.Count; i++)
                {
                    if (plates[i] == null) continue;

                    Vector3 at = PositionOf(plates[i]);
                    if (at.Y < 2f || at.Y > 254f) { }   // pushed aside out of the region: the land ends there
                    else if (at.Z - FallingEast(at.X) < 0f) under.Add("plate " + i + " at " + at);
                    else if (second > 5 && at.X - last[i].X < 0.5f) stopped.Add("plate " + i + " at " + at);
                    else if (at.X < 235f) { last[i] = at; continue; }

                    m_scene.RemovePrim(plates[i]);
                    plates[i] = null;
                }
            }
        }

        /// <summary>No plate goes through the ground, however thin. Where a plate's edge is half the plate's thickness in the surface, a triangle's shortest way out is by the plate's top, which is down.</summary>
        [Test]
        public void APlateThatSlidesDownALongSlopeStaysOnTheGround([Values(0.01f, 0.02f, 0.05f)] float thick)
        {
            List<string> under, stopped;
            SlidePlates(thick, out under, out stopped);

            Assert.That(under, Is.Empty);
        }

        /// <summary>No plate is stopped by the edge between two triangles of one slope, which is no edge to it.</summary>
        [Test]
        public void APlateSlidesOnOverTheEdgesInsideASlope([Values(0.01f, 0.02f, 0.05f)] float thick)
        {
            List<string> under, stopped;
            SlidePlates(thick, out under, out stopped);

            Assert.That(stopped, Is.Empty);
        }

        /// <summary>
        /// Heavy plates just made, half a metre over a slope, on it, half in it and wholly in it, some of them with Jolt's swept collision off (as it is for five seconds for an object made in contact with
        /// another): none is under the ground at any step of its first five seconds.
        /// </summary>
        [Test]
        public void AHeavyPlateJustMadeStaysOnTheGround([Values(0.01f, 0.02f, 0.05f)] float thick, [Values] bool swept)
        {
            RecreateWithHeightmap((x, y) => FallingEast(x));
            float[] densities = { 1150f, 2700f, 7850f };
            Vector3 size = new Vector3(0.5f, 0.5f, thick);
            float[] over = { 0.5f, 3f, thick / 2f + 0.001f, 0f, -thick };

            List<JoltPrim> plates = new List<JoltPrim>();
            for (int i = 0; i < 150; i++)
            {
                float x = 20f + i % 4 * 3f + i * 0.0131f, y = 45f + i * 1.1193f;
                Quaternion turn = i % 2 == 0 ? Quaternion.Identity : Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan(GentleSlope));
                JoltPrim plate = AddPlate(new Vector3(x, y, FallingEast(x) + over[i % 5]), size, Slippery(densities[i % 3]), turn);
                if (!swept) RunSync(scene => scene.World.Bodies.SetMotionQuality(plate.Body, JoltPhysicsSharp.MotionQuality.Discrete));
                plates.Add(plate);
            }

            List<string> under = new List<string>();
            for (int step = 0; step < 330; step += 3)
            {
                Step(3);
                foreach (JoltPrim plate in plates)
                {
                    Vector3 at = PositionOf(plate);
                    if (at.Z < FallingEast(at.X)) under.Add("step " + step + ": plate " + plates.IndexOf(plate) + " at " + at);
                }
            }

            Assert.That(under, Is.Empty);
        }

        /// <summary>Thin things thrown at the ground at every angle and speed, spinning: none is ever under it.</summary>
        [Test]
        public void NothingThrownAtTheGroundGoesThroughIt([Values] bool slope)
        {
            Func<float, float, float> land = (x, y) => slope ? 60f + 12f * MathF.Sin(x * 0.35f) * MathF.Cos(y * 0.3f) : Ground;
            RecreateWithHeightmap((x, y) => land(x, y));
            Random random = new Random(79);
            float Next(float from, float to) => from + (to - from) * (float)random.NextDouble();

            List<JoltPrim> thrown = new List<JoltPrim>();
            for (int i = 0; i < 150; i++)
            {
                float x = 30f + i % 15 * 13.1f, y = 40f + i / 15 * 17.3f;
                Vector3 size = i % 3 == 0 ? new Vector3(0.5f, 0.5f, 0.02f) : i % 3 == 1 ? new Vector3(2f, 0.05f, 0.05f) : new Vector3(3f, 2f, 0.01f);
                Quaternion turn = Quaternion.Normalize(new Quaternion(Next(-1f, 1f), Next(-1f, 1f), Next(-1f, 1f), Next(-1f, 1f)));
                thrown.Add(AddPlate(new Vector3(x, y, 76f), size, Dense(new[] { 100f, 1000f, 7850f }[i % 7 % 3]), turn));
            }

            WaitFor(thrown.ToArray());
            foreach (JoltPrim each in thrown) SetVelocities(each, new Vector3(Next(-10f, 10f), Next(-10f, 10f), Next(-80f, 0f)), new Vector3(Next(-60f, 60f), Next(-60f, 60f), Next(-60f, 60f)));

            List<string> wrong = new List<string>();
            for (int i = 0; i < 100; i++)
            {
                Step(4);
                foreach (JoltPrim each in thrown)
                {
                    Vector3 at = PositionOf(each);
                    // The heights between the whole metres are the triangles', a little off the function's: half a metre of the hills' curve
                    if (at.X > 1f && at.X < 254f && at.Y > 1f && at.Y < 254f && at.Z < land(at.X, at.Y) - (slope ? 0.6f : 0.03f)) wrong.Add("step " + i * 4 + " " + at);
                }
            }

            Assert.That(wrong, Is.Empty);
        }

        /// <summary>A plate that is under the ground and slides along it is put on the surface, to a contact's depth, with its motion along the slope whole and none into it, and slides on.</summary>
        [TestCase(0.03f)]
        [TestCase(0.5f)]
        [TestCase(20f)]
        public void WhatIsUnderTheGroundIsPutOnItAndKeepsItsMotionAlongIt(float deep)
        {
            RecreateWithHeightmap((x, y) => FallingEast(x));
            Vector3 size = new Vector3(0.5f, 0.5f, 0.02f), up = Vector3.Normalize(new Vector3(GentleSlope, 0f, 1f)), down = Vector3.Normalize(new Vector3(1f, 0f, -GentleSlope));
            Quaternion lying = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan(GentleSlope));
            JoltPrim plate = AddPlate(new Vector3(50.3f, 100.2f, 70f), size, Slippery(600f), lying);
            WaitFor(plate);

            RunSync(scene =>
            {
                scene.World.Bodies.SetPositionAndRotation(plate.Body, new System.Numerics.Vector3(50.3f, 100.2f, FallingEast(50.3f) - deep), PhysUtil.OmvRotationToJolt(lying), JoltPhysicsSharp.Activation.Activate);
                scene.World.Bodies.SetLinearVelocity(plate.Body, PhysUtil.OmvVectorToJolt(down * 3f - up * 4f));
            });
            Step(1);

            Assert.That(ClearanceOf(plate, size, (x, y) => FallingEast(x)), Is.InRange(-0.004f, 0.001f), "on the surface, neither in it nor over it");
            Vector3 velocity = plate.Velocity;
            Assert.That(Vector3.Dot(velocity, down), Is.EqualTo(3f).Within(0.05f), "along the ground");
            Assert.That(Vector3.Dot(velocity, up), Is.EqualTo(0f).Within(0.05f), "into the ground");

            float highest = 0f;
            for (int i = 0; i < 60; i++)
            {
                Step(1);
                highest = Math.Max(highest, ClearanceOf(plate, size, (x, y) => FallingEast(x)));
            }

            Assert.That(highest, Is.LessThan(0.003f), "no hop");
            Assert.That(Vector3.Dot(plate.Velocity, down), Is.GreaterThan(3f), "and it slides on");
        }

        /// <summary>Land raised over a sleeping body carries it up: it lies on the new land.</summary>
        [Test]
        public void ABodyTheLandIsRaisedOverIsOnTheNewLand()
        {
            JoltPrim box = AddPhysicalBox(new Vector3(60.5f, 60.5f, Ground + 0.6f), new Vector3(1f, 1f, 1f));
            JoltPrim plate = AddPlate(new Vector3(80.5f, 60.5f, Ground + 0.2f), new Vector3(1f, 1f, 0.02f), Material.WOOD);
            WaitFor(box, plate);
            Seconds(3f);

            float[] heights = new float[RegionSize * RegionSize];
            double[,] map = new double[RegionSize, RegionSize];
            for (int i = 0; i < heights.Length; i++)
            {
                heights[i] = Ground + 7f;
                map[i % RegionSize, i / RegionSize] = Ground + 7f;
            }

            m_scene.TerrainChannel = new Halcyon.Region.Framework.Scenes.TerrainChannel(map);
            m_scene.SetTerrain(heights, 2);
            Seconds(1f);

            Assert.That(PositionOf(box).Z, Is.EqualTo(Ground + 7.5f).Within(0.01f));
            Assert.That(PositionOf(plate).Z, Is.EqualTo(Ground + 7.01f).Within(0.01f));
        }

        /// <summary>
        /// A linkset of two plates 4 m apart on a slope of 0.5: with its root's middle over the ground and the other plate wholly under it, and the other way round, it is put where neither is.
        /// </summary>
        [Test]
        public void NoPartOfALinksetIsLeftUnderTheGround([Values] bool rootUnder)
        {
            RecreateWithHeightmap((x, y) => 20f + 0.5f * x);
            Vector3 size = new Vector3(0.5f, 0.5f, 0.02f);
            float side = rootUnder ? -4f : 4f;
            JoltPrim root = AddPlate(new Vector3(100.3f, 100.3f, 90f), size, Dense(600f));
            JoltPrim child = AddPlate(new Vector3(100.3f + side, 100.3f, 90f), size, Dense(600f));
            WaitFor(root, child);
            child.LinkToNewParent(root, new Vector3(side, 0f, 0f), Quaternion.Identity);
            WaitForLink(root, child);

            // level, with the plate downhill 1 m over the ground and the one uphill 1 m under it
            float z = 20f + 0.5f * (100.3f + side / 2f);
            RunSync(scene =>
            {
                scene.World.Bodies.SetPositionAndRotation(root.Body, new System.Numerics.Vector3(100.3f, 100.3f, z), System.Numerics.Quaternion.Identity, JoltPhysicsSharp.Activation.Activate);
                scene.World.Bodies.SetLinearAndAngularVelocity(root.Body, System.Numerics.Vector3.Zero, System.Numerics.Vector3.Zero);
            });
            Step(1);

            Vector3 at = PositionOf(root);
            float uphill = Math.Max(at.X, at.X + side) + size.X / 2f;
            Assert.That(at.Z - size.Z / 2f - (20f + 0.5f * uphill), Is.InRange(-0.02f, 0.02f), "the uphill edge is on the ground");
        }

        /// <summary>A plate of 6 m over a ridge: its middle is over the ridge's foot and an edge in the ridge, or its middle in the ridge and its edges over the land beside it. Both ways it is put on top.</summary>
        [Test]
        public void ALargePlateWithTheGroundInItIsPutOnTheHighestOfIt([Values(0f, 2.5f)] float aside)
        {
            Func<float, float, float> land = (x, y) => Ground + Math.Max(0f, 2f - Math.Abs(MathF.Round(x) - 100f));
            RecreateWithHeightmap((x, y) => land(x, y));
            Vector3 size = new Vector3(6f, 6f, 0.05f);
            JoltPrim plate = AddPlate(new Vector3(100f + aside, 100f, 60f), size, Dense(600f));
            WaitFor(plate);

            RunSync(scene => scene.World.Bodies.SetPositionAndRotation(plate.Body, new System.Numerics.Vector3(100f + aside, 100f, Ground + 1f), System.Numerics.Quaternion.Identity, JoltPhysicsSharp.Activation.Activate));
            Step(1);

            Assert.That(PositionOf(plate).Z, Is.EqualTo(Ground + 2f + 0.025f).Within(0.02f));
        }

        /// <summary>What does not collide with the ground passes through it, and what is not physical stays in it.</summary>
        [Test]
        public void WhatDoesNotCollideWithTheGroundIsLeftWhereItIs()
        {
            JoltPrim still = AddBox(new Vector3(50.5f, 50.5f, Ground - 3f), new Vector3(1f, 1f, 1f), JoltScene.AddPrimShapeFlags.None);
            JoltPrim volume = AddBox(new Vector3(60.5f, 50.5f, Ground - 3f), new Vector3(1f, 1f, 1f), JoltScene.AddPrimShapeFlags.None);
            volume.SetVolumeDetect(true);
            JoltPrim held = AddPhysicalBox(new Vector3(70.5f, 50.5f, Ground + 3f), new Vector3(1f, 1f, 1f));
            WaitFor(still, volume, held);
            held.Suspend();
            RunSync(scene => scene.World.Bodies.SetPosition(held.Body, new System.Numerics.Vector3(70.5f, 50.5f, Ground - 3f), JoltPhysicsSharp.Activation.Activate));
            Seconds(1f);

            foreach (JoltPrim each in new[] { still, volume, held }) Assert.That(BodyPositionOf(each).Z, Is.EqualTo(Ground - 3f).Within(0.001f));
        }

        /// <summary>A physical phantom passes through prims and avatars but not the ground: it is held up by it as any other.</summary>
        [Test]
        public void APhysicalPhantomIsHeldByTheGround()
        {
            JoltPrim plate = AddPlate(new Vector3(50.5f, 50.5f, Ground + 1f), new Vector3(1f, 1f, 0.02f), Dense(600f));
            plate.SetPhantom(true);
            WaitFor(plate);
            RunSync(scene => scene.World.Bodies.SetPosition(plate.Body, new System.Numerics.Vector3(50.5f, 50.5f, Ground - 0.5f), JoltPhysicsSharp.Activation.Activate));
            Seconds(1f);

            Assert.That(PositionOf(plate).Z, Is.EqualTo(Ground + 0.01f).Within(0.005f));
        }

        /// <summary>The ground goes on for 2 m outside the region and ends: a body over that strip is held, and one past its end falls.</summary>
        [Test]
        public void TheGroundEndsTwoMetresOutsideTheRegion()
        {
            JoltPrim near = AddPhysicalBox(new Vector3(100.5f, 100.5f, Ground + 3f), new Vector3(0.5f, 0.5f, 0.5f));
            JoltPrim far = AddPhysicalBox(new Vector3(110.5f, 100.5f, Ground + 3f), new Vector3(0.5f, 0.5f, 0.5f));
            WaitFor(near, far);
            RunSync(scene =>
            {
                scene.World.Bodies.SetPosition(near.Body, new System.Numerics.Vector3(-1f, 100.5f, Ground - 1f), JoltPhysicsSharp.Activation.Activate);
                scene.World.Bodies.SetPosition(far.Body, new System.Numerics.Vector3(-4f, 100.5f, Ground - 1f), JoltPhysicsSharp.Activation.Activate);
            });
            Step(2);

            Assert.That(BodyPositionOf(near).Z, Is.EqualTo(Ground + 0.25f).Within(0.01f));
            Assert.That(BodyPositionOf(far).Z, Is.LessThan(Ground - 1f));
        }

        /// <summary>
        /// What rests, rolls, slides, lands, is stacked or drives on the ground is the contact solver's alone: nothing is put back, on level ground, on slopes, at the foot of a cliff and on its edge.
        /// </summary>
        [Test]
        public void OrdinaryMotionOnTheGroundIsNotTouched()
        {
            // level to x = 60, a slope of 0.3 to 140, a cliff of 15 m, level, then hills
            RecreateWithHeightmap((x, y) => x <= 60 ? 20f : x <= 140 ? 20f + 0.3f * (x - 60) : x <= 180 ? 59f : 59f + 1.5f * MathF.Sin(x * 0.5f) * MathF.Cos(y * 0.4f));
            Func<float, float> land = x => x <= 60f ? 20f : x <= 140f ? 20f + 0.3f * (x - 60f) : 61f;

            List<JoltPrim> all = new List<JoltPrim>();
            for (int i = 0; i < 24; i++)
            {
                float x = 10f + i * 10f, z = land(x);
                all.Add(AddPhysicalBox(new Vector3(x, 40f, z + 2f), new Vector3(1f, 1f, 1f)));
                all.Add(AddPhysicalBox(new Vector3(x, 40.1f, z + 3.2f), new Vector3(1f, 1f, 1f)));
                all.Add(AddPhysicalSphere(new Vector3(x, 60f, z + 8f), 0.5f, Material.RUBBER));
                all.Add(AddPhysicalBox(new Vector3(x, 80f, z + 1f), new Vector3(4f, 2f, 0.5f)));
                all.Add(AddPlate(new Vector3(x, 100f, z + 5f), new Vector3(1f, 1f, 0.5f), Slippery(600f)));
                all.Add(AddShapedPrim(PrimitiveBaseShape.CreateCylinder(), new Vector3(x, 120f, z + 2f), new Vector3(0.4f, 0.4f, 2f), true));
            }

            JoltPrim ram = AddPhysicalSphere(new Vector3(200f, 200f, 62f), 1f, Material.WOOD);   // rolls against the hills
            JoltPrim wall = AddPhysicalSphere(new Vector3(130f, 200f, 45f), 1f, Material.WOOD);  // and at the cliff
            all.Add(ram);
            all.Add(wall);
            WaitFor(all.ToArray());
            SetVelocities(ram, new Vector3(15f, 5f, 0f), Vector3.Zero);
            SetVelocities(wall, new Vector3(20f, 0f, 0f), Vector3.Zero);
            Seconds(10f);

            int times = -1;
            RunSync(scene => times = scene.PutBackOnTheGround);
            Assert.That(times, Is.Zero);
        }

        /// <summary>The managed surface is the one the engine collides with: the same height as a ray finds, on steep and gentle cells, over both halves of a cell and in the strip outside the region.</summary>
        [Test]
        public void TheSurfaceIsTheHeightFieldsOwn()
        {
            Random random = new Random(7);
            float[] map = new float[RegionSize * RegionSize];
            for (int i = 0; i < map.Length; i++) map[i] = 20f + (float)random.NextDouble() * (i / RegionSize < 128 ? 1f : 30f);
            RecreateWithHeightmap((x, y) => map[y * RegionSize + x]);

            Step(1);
            float worst = 0f;
            RunSync(scene =>
            {
                for (int i = 0; i < 20000; i++)
                {
                    float x = -1.9f + 258.8f * (float)random.NextDouble(), y = -1.9f + 258.8f * (float)random.NextDouble();
                    JoltPhysicsSharp.BodyID body;
                    System.Numerics.Vector3 point;
                    if (!scene.World.RayCast(new System.Numerics.Vector3(x, y, 100f), new System.Numerics.Vector3(0f, 0f, -200f), out body, out point)) { worst = float.MaxValue; return; }

                    float height;
                    if (!scene.World.Ground.TryGetHeight(x, y, out height)) { worst = float.MaxValue; return; }
                    worst = Math.Max(worst, Math.Abs(height - point.Z));
                }

                float none;
                if (scene.World.Ground.TryGetHeight(-2.1f, 100f, out none) || scene.World.Ground.TryGetHeight(100f, 257.1f, out none)) worst = float.MaxValue;
            });

            Assert.That(worst, Is.LessThan(0.001f));
        }

        /// <summary>What the look at the ground costs a step with 1000 bodies awake on it, and what the sea's lift costs one with 400 balls rolling under water. Figures to read, not to pass.</summary>
        [Test, Explicit]
        public void TheCostOfTheGroundAndOfTheSeasLift([Values("level", "slope", "hills")] string land)
        {
            RecreateWithHeightmap((x, y) => land == "level" ? 20f : land == "slope" ? FallingEast(x) : 30f + 3f * MathF.Sin(x * 0.9f) * MathF.Cos(y * 0.8f));
            m_scene.RegionSettings.WaterHeight = 100.0;
            List<JoltPrim> bodies = new List<JoltPrim>();
            for (int i = 0; i < 1000; i++)
            {
                Vector3 at = new Vector3(10f + i % 40 * 5.7f, 10f + i / 40 * 9f, land == "level" ? 20.6f : land == "slope" ? FallingEast(10f + i % 40 * 5.7f) + 0.6f : 34f);
                bodies.Add(i % 5 < 2 ? AddPhysicalSphere(at, 1f, Dense(3000f)) : AddPhysicalBox(at, new Vector3(1f, 1f, i % 5 == 2 ? 0.1f : 1f), Dense(3000f)));
            }

            WaitFor(bodies.ToArray());
            Seconds(1f);
            double look = 0, lift = 0, engine = 0;
            int put = 0;
            RunSync(scene =>
            {
                for (int round = 0; round < 60; round++)
                {
                    long from = System.Diagnostics.Stopwatch.GetTimestamp();
                    foreach (JoltPrim body in bodies) put += body.KeepOutOfTheGround() ? 1 : 0;
                    if (round >= 10) look += System.Diagnostics.Stopwatch.GetElapsedTime(from).TotalMilliseconds / 50;

                    from = System.Diagnostics.Stopwatch.GetTimestamp();
                    for (int i = 0; i < bodies.Count; i++) if (i % 5 < 2) bodies[i].SeaLift();
                    if (round >= 10) lift += System.Diagnostics.Stopwatch.GetElapsedTime(from).TotalMilliseconds / 50;

                    foreach (JoltPrim body in bodies) scene.World.Bodies.ActivateBody(body.Body);
                    from = System.Diagnostics.Stopwatch.GetTimestamp();
                    scene.World.Step(JoltScene.TIMESTEP_IN_SECONDS);
                    if (round >= 10) engine += System.Diagnostics.Stopwatch.GetElapsedTime(from).TotalMilliseconds / 50;
                }
            });

            TestContext.Out.WriteLine(land + ": the ground " + look.ToString("F3") + " ms a step for 1000 bodies (" + put + " put back), the sea's lift " + lift.ToString("F3") + " ms for 400 balls, the engine's step with its contact callbacks "
                + engine.ToString("F3") + " ms");
        }
    }
}
