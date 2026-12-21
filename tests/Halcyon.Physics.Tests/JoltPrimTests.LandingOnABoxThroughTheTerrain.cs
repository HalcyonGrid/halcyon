using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// An avatar and a floor of static boxes with the terrain passing through them (brief 123). A large local grid lays its roads and pavements as boxes 0.5 to 0.6 m thick with the land through
    /// them (the top 0.2 to 0.5 m over the land, the bottom under it); its owner reported an avatar bouncing about 0.5 m on them instead of landing. These tests are the physics side of that
    /// report: **the avatar lands, stands and walks onto such a floor cleanly, whether the floor is static or kinematic (what a region that loads an archive makes of its prims), a single box or a
    /// linkset of dozens, over land that is level or rises through the top, and with the frame as long as a loaded host's.** They hold what was ruled out; the fault itself is not in the character's
    /// moves (see the brief 123 report). The one [Explicit] test shows what the region tells a viewer when an avatar flies down onto such a floor.
    /// </summary>
    public partial class JoltPrimTests
    {
        /// <summary>A scene whose terrain is flat at <paramref name="height"/>, plus <paramref name="rise"/> metres across x = 128 to 168 (0 for none).</summary>
        private void RecreateWithTerrainAt(float height, float rise = 0f)
        {
            m_scene.Dispose();

            m_scene = new JoltScene();
            m_scene.Initialize(Halcyon.Testing.SceneHelper.SmallJoltLimits(new ConfigSource()), UUID.Random());
            m_scene.CharacterClock = () => (ulong)Interlocked.Read(ref m_clock);
            m_scene.WallClock = () => new DateTime(2026, 1, 1).AddMilliseconds(Interlocked.Read(ref m_clock));
            float[] heights = new float[RegionSize * RegionSize];
            double[,] map = new double[RegionSize, RegionSize];
            for (int x = 0; x < RegionSize; x++)
            {
                float h = height + rise * Math.Clamp((x - 128f) / 40f, 0f, 1f);
                for (int y = 0; y < RegionSize; y++)
                {
                    heights[y * RegionSize + x] = h;
                    map[x, y] = h;
                }
            }

            m_scene.SetStartupTerrain(heights, 1);
            m_scene.TerrainChannel = new Halcyon.Region.Framework.Scenes.TerrainChannel(map);
            m_scene.RegionSettings = new RegionSettings { WaterHeight = Ground - 10.0 };
        }

        /// <summary>One step of a frame of <paramref name="ms"/> milliseconds (the nominal step is 15; a loaded host's frames are longer and uneven).</summary>
        private void StepOfMs(int ms)
        {
            RunSync(scene =>
            {
                Interlocked.Add(ref m_clock, ms);
                scene.Simulate(ms / 1000f, (uint)ms, m_frame++, false);
            });
        }

        /// <summary>
        /// The boxes of a linkset (the first is the root) put into the scene as a region puts a stored or a loaded object: one bulk call, the root's position the region's, each other box's its offset from
        /// the root (<c>SceneObjectPart.GenerateBulkShapeData</c>: <c>LocalPos</c>).
        /// </summary>
        private JoltPrim AddLinkset(IReadOnlyList<(Vector3 At, Vector3 Size)> boxes, JoltScene.AddPrimShapeFlags flags)
        {
            List<BulkShapeData> shapes = new List<BulkShapeData>();
            foreach ((Vector3 at, Vector3 size) in boxes)
            {
                PrimitiveBaseShape pbs = PrimitiveBaseShape.CreateBox();
                pbs.Scale = size;
                shapes.Add(new BulkShapeData { Pbs = pbs, Position = shapes.Count == 0 ? at : at - boxes[0].At, Rotation = Quaternion.Identity, Size = size, Material = Material.WOOD, PartName = "part" });
            }

            m_scene.BulkAddPrimShapes(shapes, flags);
            JoltPrim root = shapes[0].OutActor;
            WaitFor(root);
            return root;
        }

        /// <summary>
        /// The streets of a city region of the large local grid: carriageways 0.5 m thick with the top at <paramref name="road"/>, paving 0.6 m thick with the top 0.15 m higher, and kerbs, as two
        /// linksets with the land 0.5 m under the paving's top and through both.
        /// </summary>
        private void AddStreets(float road)
        {
            float[] lines = { 64f, 192f };
            List<(float, float)> spans = new List<(float, float)>();
            float from = 0f;
            foreach (float c in lines)
            {
                spans.Add((from, c - 7f));
                from = c + 7f;
            }

            spans.Add((from, 256f));

            List<(Vector3, Vector3)> asphalt = new List<(Vector3, Vector3)>();
            foreach (float line in lines)
                foreach ((float a0, float a1) in spans)
                {
                    asphalt.Add((new Vector3(line, (a0 + a1) / 2f, road - 0.25f), new Vector3(14f, a1 - a0, 0.5f)));
                    asphalt.Add((new Vector3((a0 + a1) / 2f, line, road - 0.25f), new Vector3(a1 - a0, 14f, 0.5f)));
                }

            foreach (float x in lines)
                foreach (float y in lines)
                    asphalt.Add((new Vector3(x, y, road - 0.25f), new Vector3(14f, 14f, 0.5f)));
            AddLinkset(asphalt, JoltScene.AddPrimShapeFlags.None);

            List<(Vector3, Vector3)> blocks = new List<(Vector3, Vector3)>();
            foreach ((float x0, float x1) in spans)
                foreach ((float y0, float y1) in spans)
                {
                    blocks.Add((new Vector3((x0 + x1) / 2f, (y0 + y1) / 2f, road + 0.15f - 0.3f), new Vector3(x1 - x0, y1 - y0, 0.6f)));
                    if (x0 > 0f) blocks.Add((new Vector3(x0 + 0.15f, (y0 + y1) / 2f, road + 0.17f - 0.325f), new Vector3(0.3f, y1 - y0, 0.65f)));
                    if (x1 < 256f) blocks.Add((new Vector3(x1 - 0.15f, (y0 + y1) / 2f, road + 0.17f - 0.325f), new Vector3(0.3f, y1 - y0, 0.65f)));
                }

            AddLinkset(blocks, JoltScene.AddPrimShapeFlags.None);
        }

        /// <summary>How high the feet are over <paramref name="top"/>, at each of the steps from the first that a probe looks at.</summary>
        private static List<float> FeetOver(IEnumerable<Vector3> centres, float top) => centres.Select(c => c.Z - StandingCentre - top).ToList();

        /// <summary>An avatar let fall 2 m onto a box 0.5 m thick whose top is over the land by the given height, the land flat or rising through the top (from x = 128 to 168, 0.6 m, the box spanning x = 128 to 168): it lands on the top, stays on it, never rises off it.</summary>
        [TestCase(0.2f, 0f, false, TestName = "AnAvatarLandsOnABoxThroughTheTerrain_Top02_Static")]
        [TestCase(0.2f, 0f, true, TestName = "AnAvatarLandsOnABoxThroughTheTerrain_Top02_Kinematic")]
        [TestCase(0.35f, 0f, false, TestName = "AnAvatarLandsOnABoxThroughTheTerrain_Top035_Static")]
        [TestCase(0.35f, 0f, true, TestName = "AnAvatarLandsOnABoxThroughTheTerrain_Top035_Kinematic")]
        [TestCase(0.5f, 0f, true, TestName = "AnAvatarLandsOnABoxThroughTheTerrain_Top05_Kinematic")]
        [TestCase(0.0f, 0f, true, TestName = "AnAvatarLandsOnABoxThroughTheTerrain_TopAtTheLand")]
        [TestCase(0.2f, 0.6f, true, TestName = "AnAvatarLandsOnABoxThroughTheTerrain_LandRisesThroughTheTop")]
        public void AnAvatarLandsOnABoxThroughTheTerrainAndStays(float topOverLand, float rise, bool kinematic)
        {
            const float Land = 25.8f;
            RecreateWithTerrainAt(Land, rise);
            float top = Land + topOverLand;
            AddBox(new Vector3(148f, 128f, top - 0.25f), new Vector3(40f, 40f, 0.5f), kinematic ? JoltScene.AddPrimShapeFlags.None : JoltScene.AddPrimShapeFlags.FromSceneStartup);
            JoltCharacter avatar = AddAvatar(new Vector3(132f, 128f, top + StandingCentre + 2f), false, MiddleBody.mass, MiddleBody.hip);

            List<Vector3> after = new List<Vector3>();
            List<float> vz = new List<float>();
            for (int i = 0; i < 200; i++)
            {
                Step(1);
                if (i >= 70)
                {
                    after.Add(Where(avatar));
                    vz.Add(avatar.Velocity.Z);
                }
            }

            List<float> feet = FeetOver(after, top);
            Assert.That(feet.Max(), Is.LessThan(0.01f), "never lifted off the top");
            Assert.That(feet.Min(), Is.GreaterThan(-0.01f), "nor sunk into it");
            Assert.That(vz.All(v => Math.Abs(v) < 0.01f), Is.True, "standing, it reports no vertical velocity");
            Assert.That(avatar.CollidingGround, Is.True);
            Assert.That(avatar.CollisionPlane.W, Is.EqualTo(top).Within(0.005f), "and the plane it reports is the top's, not the land's");
        }

        /// <summary>An avatar walking from the bare land onto the box, which stands 0.2 to 0.5 m over it (a step it climbs), ends standing on the top with no lift beyond a few millimetres.</summary>
        [TestCase(0.2f)]
        [TestCase(0.3f)]
        public void AnAvatarWalksOntoABoxThroughTheTerrainWithoutALift(float topOverLand)
        {
            const float Land = 25.8f;
            RecreateWithTerrainAt(Land);
            float top = Land + topOverLand;
            AddBox(new Vector3(128f, 128f, top - 0.25f), new Vector3(40f, 40f, 0.5f), JoltScene.AddPrimShapeFlags.None);
            JoltCharacter avatar = AddAvatar(new Vector3(104f, 128f, Land + StandingCentre + 0.1f), false, MiddleBody.mass, MiddleBody.hip);
            Seconds(1f);

            float walk = AvatarBody.WalkSpeed(MiddleBody.hip, Hit79Gravity);
            float highest = float.MinValue;
            for (int i = 0; i < 500; i++)
            {
                avatar.Velocity = new Vector3(walk, 0f, 0f);
                Step(1);
                if (Where(avatar).X > 112f) highest = Math.Max(highest, Where(avatar).Z - StandingCentre - top);
            }

            Assert.That(Where(avatar).X, Is.GreaterThan(112f), "it walked onto the box");
            Assert.That(Where(avatar).Z - StandingCentre, Is.EqualTo(top).Within(0.01f), "and stands on its top");
            Assert.That(highest, Is.LessThan(0.03f), "with no bounce over the top");
        }

        /// <summary>The streets of a city region, as linksets with the land through them: landing on a carriageway and on paving, and from a loaded host's longer and uneven frames.</summary>
        [TestCase(64f, 128f, 26.15f, 0, TestName = "AnAvatarLandsOnTheStreets_Carriageway")]
        [TestCase(128f, 128f, 26.30f, 0, TestName = "AnAvatarLandsOnTheStreets_Paving")]
        [TestCase(64f, 128f, 26.15f, 100, TestName = "AnAvatarLandsOnTheStreets_Carriageway_Frames100Ms")]
        [TestCase(128f, 128f, 26.30f, -1, TestName = "AnAvatarLandsOnTheStreets_Paving_UnevenFrames")]
        public void AnAvatarLandsOnTheStreetsAndStays(float x, float y, float top, int frameMs)
        {
            RecreateWithTerrainAt(25.8f);
            AddStreets(26.15f);
            JoltCharacter avatar = AddAvatar(new Vector3(x, y, top + StandingCentre + 2f), false, MiddleBody.mass, MiddleBody.hip);

            Random frames = new Random(7);
            List<Vector3> after = new List<Vector3>();
            long until = m_clock + 3000;
            while (m_clock < until)
            {
                if (frameMs == 0) Step(1);
                else StepOfMs(frameMs > 0 ? frameMs : frames.Next(4, 45));
                if (m_clock > until - 1500) after.Add(Where(avatar));
            }

            List<float> feet = FeetOver(after, top);
            Assert.That(feet.Max(), Is.LessThan(0.01f), "never lifted off the street");
            Assert.That(feet.Min(), Is.GreaterThan(-0.01f), "nor sunk into it");
            Assert.That(avatar.CollidingGround, Is.True);
        }

        /// <summary>
        /// What the region tells a viewer when an avatar flies down onto such a floor with the down control held, which is how a viewer lands until it has cleared its fly control: the avatar stops on the
        /// top at once (position, collision plane), but its velocity is still the command's, about -15 m/s, with every update until the viewer lands it. Firestorm draws an avatar between two updates
        /// by that velocity and clamps it at the land plus half its height (<c>LLViewerObject::interpolateLinearMotion</c>, <c>resolveLandHeightGlobal</c>), which knows no prim: on the land the clamp is
        /// the floor, over a floor 0.35 to 0.5 m above the land the avatar is drawn sinking that far into it until the next update puts it back. [Explicit]: it characterises, it does not guard; see
        /// the brief 123 report.
        /// </summary>
        [Test, Explicit("brief 123: characterises the velocity reported to a viewer by an avatar that flies down onto a floor above the land")]
        public void AnAvatarFlyingDownOntoAFloorAboveTheLandReportsTheCommandsVelocity()
        {
            const float Land = 25.8f, Top = Land + 0.35f;
            RecreateWithTerrainAt(Land);
            AddBox(new Vector3(100f, 128f, Top - 0.25f), new Vector3(40f, 40f, 0.5f), JoltScene.AddPrimShapeFlags.None);
            JoltCharacter avatar = AddAvatar(new Vector3(100f, 128f, Top + StandingCentre + 3f), true, MiddleBody.mass, MiddleBody.hip);
            Seconds(0.3f);
            for (int i = 0; i < 100; i++)
            {
                avatar.Velocity = new Vector3(0f, 0f, -AvatarBody.FlySpeed);
                Step(1);
            }

            TestContext.Out.WriteLine($"on the floor: feet {Where(avatar).Z - StandingCentre - Top:F3} over the top, velocity {avatar.Velocity}, plane {avatar.CollisionPlane}, flying {avatar.Flying}, ground {avatar.CollidingGround}");
            Assert.That(avatar.CollidingGround, Is.True);
            Assert.That(Where(avatar).Z - StandingCentre, Is.EqualTo(Top).Within(0.01f), "stopped on the top");
            Assert.That(avatar.Velocity.Z, Is.LessThan(-10f), "yet it still reports the command's downward velocity");
        }
    }
}
