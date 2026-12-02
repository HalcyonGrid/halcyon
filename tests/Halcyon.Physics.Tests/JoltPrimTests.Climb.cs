using System;
using System.Diagnostics;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Brief 113 session 1 (ADR physics/0009 sections 2 and 3): the PROBE of a climb, through the real character in a real scene. The probe is a query: it says where a jump at a ledge would take the
    /// avatar, or why not, and moves nothing. The motion is session 2's. The avatar faces +X at (100, 128) with its surface 0.05 m from a face at x = 100.25; the three bodies are the lightest, the
    /// middle and the heaviest sliders' (hip heights 0.608, 1.006 and 1.404 m).
    /// </summary>
    public partial class JoltPrimTests
    {
        private static readonly LibreMetaverse.Vector3 East = new LibreMetaverse.Vector3(1f, 0f, 0f);

        private static readonly (float mass, float hip)[] ClimbBodies = { LightBody, MiddleBody, HeavyBody };

        /// <summary>Where the face of the test ledges is, in x: the avatar's surface (r = 0.2) at x = 100.2 is 0.05 m from it.</summary>
        private const float FaceX = 100.25f;

        /// <summary>The distance, along the heading, from the avatar's axis to the destination's: the face's (0.25), the capsule's radius, the controller's padding and the gap of 0.05 m.</summary>
        private const float Over = 0.25f + 0.2f + 0.015f + 0.05f;

        private ClimbProbe Probe(JoltCharacter avatar)
        {
            return ProbeToward(avatar, East);
        }

        private ClimbProbe ProbeToward(JoltCharacter avatar, LibreMetaverse.Vector3 heading)
        {
            ClimbProbe probe = default(ClimbProbe);
            RunSync(scene => probe = avatar.ProbeClimb(heading));
            return probe;
        }

        /// <summary>A static ledge: a box 2 m wide whose top is <paramref name="top"/> above the ground and whose face is at <paramref name="faceX"/>.</summary>
        private JoltPrim Ledge(float top, float depth = 2f, float faceX = FaceX, float y = 128f, float width = 2f)
        {
            return AddBox(new Vector3(faceX + depth / 2f, y, Ground + top / 2f), new Vector3(depth, width, top), JoltScene.AddPrimShapeFlags.FromSceneStartup);
        }

        private JoltCharacter ClimbAvatar((float mass, float hip) body, float x = 100f, float y = 128f)
        {
            return StandAvatar(body, x, y);
        }

        private static float FeetOf(JoltCharacter avatar)
        {
            return avatar.Position.Z - AvatarHeight / 2f;
        }

        private static float MinimumFor((float mass, float hip) body)
        {
            return AvatarBody.ClimbMinimum(body.hip, 0.2f);
        }

        private static float ReachFor((float mass, float hip) body)
        {
            return AvatarBody.ClimbReach(body.hip);
        }

        /// <summary>The tops of the positive rows of ADR section 7: just above what the avatar walks up, 0.6 L, 0.9 L and 1.19 L.</summary>
        private static float TopFor((float mass, float hip) body, int kind)
        {
            switch (kind)
            {
                case 0: return MinimumFor(body) + 0.04f;
                case 1: return 0.6f * body.hip;
                case 2: return 0.9f * body.hip;
                default: return 1.19f * body.hip;
            }
        }

        private void AssertRefusedWith(ClimbProbe probe, ClimbRefusal reason, string because)
        {
            Assert.That(probe.Climbable, Is.False, because + ": " + probe.Refusal);
            Assert.That(probe.Refusal, Is.EqualTo(reason), because + " (the probe said " + probe.Refusal + ")");
        }

        // ---- the positive rows ----

        /// <summary>
        /// Static boxes 2 m wide with tops at just above the walked edge, 0.6 L, 0.9 L and 1.19 L, the avatar standing 0.05 m from the face, for each of the three bodies: the probe finds the top at its
        /// height above the feet, the destination 0.05 m over it and x_d = 0.515 m ahead of the axis, and moves nothing.
        /// </summary>
        [Category("Climb")]
        [Test]
        public void ATopWithinTheReachHasADestinationOverIt([Values(0, 1, 2)] int bodyIndex, [Values(0, 1, 2, 3)] int kind)
        {
            var body = ClimbBodies[bodyIndex];
            float top = TopFor(body, kind);
            Ledge(top);
            JoltCharacter avatar = ClimbAvatar(body);
            Vector3 before = Where(avatar);
            float feet = FeetOf(avatar);

            ClimbProbe probe = Probe(avatar);

            Assert.That(probe.Climbable, Is.True, probe.Refusal.ToString());
            Assert.That(probe.TopHeight, Is.EqualTo(Ground + top - feet).Within(0.03f), "the top's height above the feet");
            Assert.That(probe.FaceDistance, Is.EqualTo(0.25f).Within(0.03f), "the face from the axis");
            Assert.That(probe.Over, Is.EqualTo(Over).Within(0.05f), "x_d");
            Assert.That(probe.Destination.X - before.X, Is.EqualTo(Over).Within(0.05f));
            Assert.That(probe.Destination.Y, Is.EqualTo(before.Y).Within(0.001f));
            Assert.That(probe.Destination.Z - AvatarHeight / 2f, Is.EqualTo(Ground + top + 0.05f).Within(0.04f), "the feet 0.05 m over the top");

            Seconds(0.5f);
            Assert.That(Vector3.Distance(Where(avatar), before), Is.LessThan(0.001f), "the probe moved nothing");
            Assert.That(avatar.CollidingGround, Is.True);
        }

        [Category("Climb")]
        [Test]
        public void TheProbeMovesNothingAndCanBeAskedAgain()
        {
            Ledge(0.9f);
            JoltCharacter avatar = ClimbAvatar(MiddleBody);
            Vector3 before = Where(avatar);

            ClimbProbe first = Probe(avatar), second = Probe(avatar);

            Assert.That(first.Climbable, Is.True, first.Refusal.ToString());
            Assert.That(second.Destination == first.Destination, Is.True);
            Assert.That(second.TopHeight, Is.EqualTo(first.TopHeight));
            Assert.That(Where(avatar) == before, Is.True);
            Assert.That(avatar.Velocity.Length(), Is.LessThan(0.05f));
        }

        /// <summary>A face turned 30 degrees off the heading is climbed; at 50 degrees it is not a face the avatar faces (45 degrees is the limit).</summary>
        [Category("Climb")]
        [TestCase(30f, true)]
        [TestCase(40f, true)]
        [TestCase(50f, false)]
        [TestCase(60f, false)]
        public void AFaceIsClimbedWithin45DegreesOfTheHeading(float degrees, bool climbed)
        {
            float top = 0.9f;
            // A square pillar turned by the angle, its face centred 0.25 m ahead of the avatar's surface
            Quaternion turn = Quaternion.CreateFromAxisAngle(new Vector3(0f, 0f, 1f), degrees * (float)Math.PI / 180f);
            float half = 3f;
            Vector3 centre = new Vector3(FaceX + half * (float)Math.Cos(degrees * Math.PI / 180.0), 128f + half * (float)Math.Sin(degrees * Math.PI / 180.0), Ground + top / 2f);
            AddBox(centre, new Vector3(2f * half, 2f * half, top), JoltScene.AddPrimShapeFlags.FromSceneStartup, null, turn);
            JoltCharacter avatar = ClimbAvatar(MiddleBody);

            ClimbProbe probe = Probe(avatar);

            if (climbed) Assert.That(probe.Climbable, Is.True, probe.Refusal.ToString());
            else AssertRefusedWith(probe, ClimbRefusal.NoLedge, "a face turned " + degrees + " degrees");
        }

        /// <summary>The probe looks along the heading it is given, not along +X: a ledge to the north is found facing north and not facing east.</summary>
        [Category("Climb")]
        [Test]
        public void TheProbeLooksAlongTheHeadingItIsGiven()
        {
            float top = 0.9f * MiddleBody.hip;
            AddBox(new Vector3(128f, 128f + 0.25f + 1f, Ground + top / 2f), new Vector3(2f, 2f, top), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            JoltCharacter avatar = ClimbAvatar(MiddleBody, 128f, 128f);
            Vector3 at = Where(avatar);

            ClimbProbe north = ProbeToward(avatar, new LibreMetaverse.Vector3(0f, 1f, 0f));
            Assert.That(north.Climbable, Is.True, north.Refusal.ToString());
            Assert.That(north.Destination.X, Is.EqualTo(at.X).Within(0.001f));
            Assert.That(north.Destination.Y - at.Y, Is.EqualTo(Over).Within(0.05f));

            AssertRefusedWith(ProbeToward(avatar, East), ClimbRefusal.NoLedge, "facing east, nothing is ahead");
            AssertRefusedWith(ProbeToward(avatar, new LibreMetaverse.Vector3(0f, -1f, 0f)), ClimbRefusal.NoLedge, "facing south");
            AssertRefusedWith(ProbeToward(avatar, LibreMetaverse.Vector3.Zero), ClimbRefusal.NoLedge, "no heading");
        }

        [Category("Climb")]
        [Test]
        public void ATerrainStepIsAWalkableSlopeNotAFace()
        {
            // The terrain's samples are a metre apart, so a step of 0.9 L is a ramp of about 42 degrees: walkable (and slid down, ADR physics/0008 item 5), never a wall for the face rays.
            // ADR physics/0009's row "a terrain cliff is climbed" cannot be built from a height field: it needs a slope of 65 degrees, 2.1 m in the metre, which is above the reach.
            m_scene.Dispose();
            m_scene = new JoltScene();
            m_scene.Initialize(Halcyon.Testing.SceneHelper.SmallJoltLimits(new ConfigSource()), UUID.Random());
            m_scene.CharacterClock = () => (ulong)System.Threading.Interlocked.Read(ref m_clock);
            m_scene.WallClock = () => new DateTime(2026, 1, 1).AddMilliseconds(System.Threading.Interlocked.Read(ref m_clock));
            float[] heights = new float[RegionSize * RegionSize];
            double[,] map = new double[RegionSize, RegionSize];
            for (int x = 0; x < RegionSize; x++)
            {
                float h = Ground + (x >= 101 ? 0.9f : 0f);
                for (int y = 0; y < RegionSize; y++)
                {
                    heights[y * RegionSize + x] = h;
                    map[x, y] = h;
                }
            }

            m_scene.SetStartupTerrain(heights, 1);
            m_scene.TerrainChannel = new Halcyon.Region.Framework.Scenes.TerrainChannel(map);
            m_scene.RegionSettings = new RegionSettings { WaterHeight = Ground - 10.0 };

            JoltCharacter avatar = ClimbAvatar(MiddleBody, 100f);

            AssertRefusedWith(Probe(avatar), ClimbRefusal.NoLedge, "a terrain step is a slope");
        }

        /// <summary>A physical crate of 300 kg (more than the avatar's 70) with a top of 0.9 L is a ledge.</summary>
        [Category("Climb")]
        [Test]
        public void AHeavyCrateIsClimbed()
        {
            float top = 0.9f * MiddleBody.hip;
            JoltPrim crate = AddPhysicalBox(new Vector3(FaceX + 0.5f, 128f, Ground + top / 2f + 0.01f), new Vector3(1f, 1f, top), OfDensity(300f / top));
            JoltCharacter avatar = ClimbAvatar(MiddleBody);
            Seconds(1f);

            Assert.That(crate.Mass, Is.EqualTo(300f).Within(5f));
            ClimbProbe probe = Probe(avatar);

            Assert.That(probe.Climbable, Is.True, probe.Refusal.ToString());
        }

        // ---- the refusals ----

        [Category("Climb")]
        [Test]
        public void ATopAboveTheReachIsTooHigh([Values(0, 1, 2)] int bodyIndex)
        {
            var body = ClimbBodies[bodyIndex];
            Ledge(1.25f * body.hip);
            JoltCharacter avatar = ClimbAvatar(body);

            AssertRefusedWith(Probe(avatar), ClimbRefusal.TooHigh, "a top at 1.25 L (the reach is 1.2 L above the feet)");
        }

        [Category("Climb")]
        [Test]
        public void ATallWallIsTooHigh()
        {
            Ledge(3f);
            JoltCharacter avatar = ClimbAvatar(MiddleBody);

            AssertRefusedWith(Probe(avatar), ClimbRefusal.TooHigh, "a 3 m wall");
        }

        /// <summary>A curb the avatar walks up by itself (0.25 L, and one just under what its foot climbs of a sharp edge): no face in the band, so the key is a jump.</summary>
        [Category("Climb")]
        [TestCase(0.25f)]
        [TestCase(0.9f)]
        public void AnEdgeBelowWhatTheAvatarWalksUpIsNotALedge(float shareOfTheMinimum)
        {
            float top = shareOfTheMinimum * MinimumFor(MiddleBody) - 0.02f;
            if (shareOfTheMinimum < 0.5f) top = 0.25f * MiddleBody.hip;
            Ledge(top);
            JoltCharacter avatar = ClimbAvatar(MiddleBody);

            AssertRefusedWith(Probe(avatar), ClimbRefusal.NoLedge, "a curb of " + top + " m");
        }

        [Category("Climb")]
        [Test]
        public void ANarrowRailIsNotAFootprint()
        {
            // 0.3 m deep, 0.05 m wide, at 0.8 L: the top ray finds it, the cross of rays beside it does not
            float top = 0.8f * MiddleBody.hip;
            AddBox(new Vector3(FaceX + 0.15f, 128f, Ground + top / 2f), new Vector3(0.3f, 0.05f, top), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            JoltCharacter avatar = ClimbAvatar(MiddleBody);

            AssertRefusedWith(Probe(avatar), ClimbRefusal.NoFootprint, "a rail 0.05 m wide");
        }

        [Category("Climb")]
        [Test]
        public void AThinBoardSeenEdgeOnHasNoTopAtTheDestination()
        {
            float top = 0.8f * MiddleBody.hip;
            AddBox(new Vector3(FaceX + 0.025f, 128f, Ground + top / 2f), new Vector3(0.05f, 2f, top), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            JoltCharacter avatar = ClimbAvatar(MiddleBody);

            AssertRefusedWith(Probe(avatar), ClimbRefusal.NoTop, "a fence board 0.05 m thick");
        }

        [Category("Climb")]
        [Test]
        public void ADropBehindTheFaceHasNoTop()
        {
            // A 0.4 m deep step: the destination is past its back edge, over the ground
            Ledge(0.9f, 0.4f);
            JoltCharacter avatar = ClimbAvatar(MiddleBody);

            Assert.That(Probe(avatar).Climbable, Is.False, "the footprint cross is over the drop");
        }

        /// <summary>A face leaning back at 70 degrees: its top is steeper than the 65 degrees the controller walks (and the lowest of the three face rays is at the foot of it).</summary>
        [Category("Climb")]
        [Test]
        public void ATopSteeperThanTheControllerWalksIsTooSteep()
        {
            float angle = -70f * (float)Math.PI / 180f;
            Quaternion lean = Quaternion.CreateFromAxisAngle(new Vector3(0f, 1f, 0f), angle);
            float length = 3f, thickness = 0.2f, foot = 100.12f;
            // The slab's surface runs from (foot, Ground) up and away at 70 degrees; its centre is half its length along that line and half its thickness under it
            Vector3 along = new Vector3((float)Math.Cos(-angle), 0f, (float)Math.Sin(-angle));
            Vector3 normal = new Vector3(-(float)Math.Sin(-angle), 0f, (float)Math.Cos(-angle));
            Vector3 centre = new Vector3(foot, 128f, Ground) + along * (length / 2f) - normal * (thickness / 2f);
            AddBox(centre, new Vector3(length, 3f, thickness), JoltScene.AddPrimShapeFlags.FromSceneStartup, null, lean);
            JoltCharacter avatar = ClimbAvatar(HeavyBody, 99.95f);

            AssertRefusedWith(Probe(avatar), ClimbRefusal.TooSteep, "a surface at 70 degrees");
        }

        /// <summary>A slab over the top that leaves the avatar's height less 0.1 m: the avatar would not stand up there.</summary>
        [Category("Climb")]
        [Test]
        public void ASlabOverTheTopLeavesNoHeadroom()
        {
            float top = 0.9f * MiddleBody.hip;
            Ledge(top);
            AddBox(new Vector3(FaceX + 1.5f, 128f, Ground + top + (AvatarHeight - 0.1f) + 0.05f), new Vector3(3f, 3f, 0.1f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            JoltCharacter avatar = ClimbAvatar(MiddleBody);

            AssertRefusedWith(Probe(avatar), ClimbRefusal.NoHeadroom, "a slab 0.1 m lower than the avatar is tall");
        }

        /// <summary>A ceiling over the avatar, under the height the climb rises to.</summary>
        [Category("Climb")]
        [Test]
        public void ACeilingOverTheAvatarStopsTheWayUp()
        {
            float top = 0.9f * MiddleBody.hip;
            Ledge(top);
            JoltCharacter avatar = ClimbAvatar(MiddleBody);
            AddBox(new Vector3(99.7f, 128f, Ground + AvatarHeight + 0.3f), new Vector3(1f, 2f, 0.1f), JoltScene.AddPrimShapeFlags.FromSceneStartup);     // after it has settled: it spawns 0.3 m up

            AssertRefusedWith(Probe(avatar), ClimbRefusal.NoHeadroom, "a ceiling 0.3 m over the avatar's head");
        }

        /// <summary>A wall standing on the top just behind the edge with a slot of 0.3 m, narrower than the body (0.4 m): swept, so a wall of any thickness is met.</summary>
        [Category("Climb")]
        [Test]
        public void ASlotNarrowerThanTheBodyBlocksTheWay()
        {
            float top = 0.9f * MiddleBody.hip;
            Ledge(top);
            float wallHeight = 0.25f;
            // The wall is 0.2 m thick, right behind the edge; its slot is 0.3 m wide at y = 128 (two pieces, each 0.85 m wide)
            AddBox(new Vector3(FaceX + 0.1f, 128f - 0.15f - 0.425f, Ground + top + wallHeight / 2f), new Vector3(0.2f, 0.85f, wallHeight), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            AddBox(new Vector3(FaceX + 0.1f, 128f + 0.15f + 0.425f, Ground + top + wallHeight / 2f), new Vector3(0.2f, 0.85f, wallHeight), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            JoltCharacter avatar = ClimbAvatar(MiddleBody);

            AssertRefusedWith(Probe(avatar), ClimbRefusal.WayBlocked, "a slot of 0.3 m");
        }

        /// <summary>A wall 0.01 m thick on the top at the destination: nothing is tested only at its ends.</summary>
        [Category("Climb")]
        [Test]
        public void AThinWallOnTheTopIsMetBySweep()
        {
            float top = 0.9f * MiddleBody.hip;
            Ledge(top);
            AddBox(new Vector3(100f + Over - 0.1f, 128f, Ground + top + 0.15f), new Vector3(0.01f, 2f, 0.3f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            JoltCharacter avatar = ClimbAvatar(MiddleBody);

            AssertRefusedWith(Probe(avatar), ClimbRefusal.WayBlocked, "a wall of 0.01 m the capsule would have to pass through");
        }

        /// <summary>Phantom and volume-detect boxes are not ledges: the avatar passes through them as it does when it walks.</summary>
        [Category("Climb")]
        [Test]
        public void APhantomBoxIsNotALedge()
        {
            float top = 0.8f * MiddleBody.hip;
            AddBox(new Vector3(FaceX + 1f, 128f, Ground + top / 2f), new Vector3(2f, 2f, top), JoltScene.AddPrimShapeFlags.FromSceneStartup | JoltScene.AddPrimShapeFlags.Phantom);
            JoltCharacter avatar = ClimbAvatar(MiddleBody);

            AssertRefusedWith(Probe(avatar), ClimbRefusal.NoLedge, "a phantom box");
        }

        [Category("Climb")]
        [Test]
        public void APhysicalPhantomBoxIsNotALedge()
        {
            float top = 0.8f * MiddleBody.hip;
            JoltPrim phantom = AddBox(new Vector3(FaceX + 1f, 128f, Ground + top / 2f), new Vector3(2f, 2f, top), JoltScene.AddPrimShapeFlags.Physical);
            phantom.SetPhantom(true);
            WaitFor(phantom);
            JoltCharacter avatar = ClimbAvatar(MiddleBody);

            AssertRefusedWith(Probe(avatar), ClimbRefusal.NoLedge, "a physical phantom box");
        }

        [Category("Climb")]
        [Test]
        public void AVolumeDetectBoxIsNotALedge()
        {
            float top = 0.8f * MiddleBody.hip;
            JoltPrim sensor = Ledge(top);
            sensor.SetVolumeDetect(true);
            WaitFor(sensor);
            JoltCharacter avatar = ClimbAvatar(MiddleBody);

            AssertRefusedWith(Probe(avatar), ClimbRefusal.NoLedge, "a volume-detect box");
        }

        /// <summary>What is not a surface does not hide one: a phantom in front of a real ledge is passed by every ray and sweep.</summary>
        [Category("Climb")]
        [Test]
        public void APhantomInFrontOfARealLedgeHidesNothing()
        {
            float top = 0.9f * MiddleBody.hip;
            Ledge(top, 2f, FaceX + 0.1f);
            AddBox(new Vector3(FaceX + 0.05f, 128f, Ground + 1.5f), new Vector3(0.1f, 2f, 3f), JoltScene.AddPrimShapeFlags.FromSceneStartup | JoltScene.AddPrimShapeFlags.Phantom);
            JoltCharacter avatar = ClimbAvatar(MiddleBody);

            ClimbProbe seen = Probe(avatar);
            Assert.That(seen.Climbable, Is.True, seen.Refusal.ToString());
        }

        /// <summary>Another avatar standing on the top is in the destination's place, and one standing between the avatar and the face is in the rays': neither is climbed onto, over or through.</summary>
        [Category("Climb")]
        [Test]
        public void AnotherAvatarOnTheTopBlocksTheClimb()
        {
            float top = 0.9f * MiddleBody.hip;
            Ledge(top);
            JoltCharacter other = AddAvatar(new Vector3(FaceX + 0.55f, 128f, Ground + top + StandingCentre + 0.3f), false, 70f, 1.006f);
            JoltCharacter avatar = ClimbAvatar(MiddleBody);
            Seconds(1.5f);

            AssertRefusedWith(Probe(avatar), ClimbRefusal.AvatarInTheWay, "an avatar on the top");
        }

        [Category("Climb")]
        [Test]
        public void AnotherAvatarBetweenTheAvatarAndTheFaceBlocksTheClimb()
        {
            float top = 0.9f * MiddleBody.hip;
            Ledge(top, 2f, 100.7f);
            JoltCharacter other = AddAvatar(new Vector3(100.46f, 128f, Ground + StandingCentre + 0.3f), false, 70f, 1.006f);
            JoltCharacter avatar = ClimbAvatar(MiddleBody);
            Seconds(1f);

            AssertRefusedWith(Probe(avatar), ClimbRefusal.AvatarInTheWay, "an avatar between the avatar and the face");
        }

        /// <summary>A free body lighter than the avatar would be pulled over: 10 kg at 0.8 L is refused (a 300 kg crate is climbed: <see cref="AHeavyCrateIsClimbed"/>).</summary>
        [Category("Climb")]
        [Test]
        public void ALightPhysicalBoxIsRefused()
        {
            float top = 0.8f * MiddleBody.hip;
            AddPhysicalBox(new Vector3(FaceX + 0.5f, 128f, Ground + top / 2f + 0.01f), new Vector3(1f, 1f, top), OfDensity(10f / top));
            JoltCharacter avatar = ClimbAvatar(MiddleBody);
            Seconds(1f);

            AssertRefusedWith(Probe(avatar), ClimbRefusal.LightTop, "a 10 kg box");
        }

        /// <summary>A platform sliding past at 1 m/s, the avatar on the terrain: its top moves relative to the floor the avatar stands on.</summary>
        [Category("Climb")]
        [Test]
        public void ATopThatMovesIsRefused()
        {
            float top = 0.9f * MiddleBody.hip;
            JoltPrim platform = AddPhysicalBox(new Vector3(FaceX + 1f, 128f, Ground + top / 2f + 0.01f), new Vector3(2f, 4f, top), Heavy);
            JoltCharacter avatar = ClimbAvatar(MiddleBody);
            Seconds(1f);
            ClimbProbe atRest = Probe(avatar);
            Assert.That(atRest.Climbable, Is.True, "at rest it is a ledge: " + atRest.Refusal);

            RunSync(scene => scene.World.Bodies.SetLinearAndAngularVelocity(platform.Body, new System.Numerics.Vector3(0f, 1f, 0f), System.Numerics.Vector3.Zero));

            AssertRefusedWith(Probe(avatar), ClimbRefusal.MovingTop, "a platform sliding past at 1 m/s");
        }

        /// <summary>
        /// The speed is relative to the floor the avatar stands on: a box that moves with the deck the avatar rides is at rest (climbed), one that does not is moving (refused).
        /// </summary>
        [Category("Climb")]
        [Test]
        public void ATopIsMovingRelativeToTheFloorTheAvatarRides()
        {
            Material deck = new Material(Material.WOOD.StaticFriction, Material.WOOD.DynamicFriction, 0f, 1000f / (12f * 6f * 0.5f));
            JoltPrim platform = AddPhysicalBox(new Vector3(128f, 60f, Ground + 5f), new Vector3(12f, 6f, 0.5f), deck);
            float top = 0.8f * MiddleBody.hip;
            JoltPrim cargo = AddPhysicalBox(new Vector3(124.25f + 0.5f, 60f, Ground + 5.25f + top / 2f + 0.02f), new Vector3(1f, 2f, top), Heavy);
            JoltCharacter avatar = AddAvatar(new Vector3(124f, 60f, Ground + 5.25f + StandingCentre + 0.05f), false, MiddleBody.mass, MiddleBody.hip);

            void Drive(float cargoSpeed, int frames)
            {
                for (int i = 0; i < frames; i++)
                {
                    RunSync(scene =>
                    {
                        scene.World.Bodies.SetGravityFactor(platform.Body, 0f);
                        scene.World.Bodies.SetGravityFactor(cargo.Body, 0f);
                        scene.World.Bodies.SetLinearAndAngularVelocity(platform.Body, new System.Numerics.Vector3(1f, 0f, 0f), System.Numerics.Vector3.Zero);
                        scene.World.Bodies.SetLinearAndAngularVelocity(cargo.Body, new System.Numerics.Vector3(cargoSpeed, 0f, 0f), System.Numerics.Vector3.Zero);
                    });
                    Step(1);
                }
            }

            Drive(1f, 120);
            Assert.That(avatar.CollidingGround, Is.True, "the avatar rides the deck");
            Vector3 rel = Where(avatar) - PositionOf(cargo);
            ClimbProbe withTheDeck = Probe(avatar);

            Assert.That(withTheDeck.Climbable, Is.True, "a box that moves with the deck is at rest for the avatar: " + withTheDeck.Refusal + " (the cargo is " + rel + " from the avatar)");

            RunSync(scene => scene.World.Bodies.SetLinearAndAngularVelocity(cargo.Body, new System.Numerics.Vector3(0f, 0f, 0f), System.Numerics.Vector3.Zero));
            AssertRefusedWith(Probe(avatar), ClimbRefusal.MovingTop, "a box at rest while the deck moves under the avatar");
        }

        /// <summary>The band's own limits: a top at the reach is a climb and a hair over it is not, for the lightest and the heaviest body.</summary>
        [Category("Climb")]
        [TestCase(0)]
        [TestCase(2)]
        public void TheReachIsWhereTheNumbersSayItIs(int bodyIndex)
        {
            var body = ClimbBodies[bodyIndex];
            float reach = ReachFor(body);
            JoltPrim ledge = Ledge(reach - 0.03f);
            JoltCharacter avatar = ClimbAvatar(body);
            float feet = FeetOf(avatar) - Ground;

            ClimbProbe under = Probe(avatar);
            Assert.That(under.Climbable, Is.True, "0.03 m under the reach (plus the feet's " + feet + " m): " + under.Refusal);

            m_scene.Dispose();
            CreateScene();
            Ledge(reach + 0.08f);
            JoltCharacter avatar2 = ClimbAvatar(body);
            AssertRefusedWith(Probe(avatar2), ClimbRefusal.TooHigh, "0.08 m over the reach");
        }

        // ---- the cost ----

        /// <summary>A scene of a few thousand prims, an avatar at a ledge; the probe is timed over a thousand runs.</summary>
        private (double ledge, double nothing) MeasureTheProbe(int prims, int runs)
        {
            for (int i = 0; i < prims; i++)
            {
                float x = 20f + (i % 50) * 3f, y = 150f + (i / 50) * 2f;
                AddBox(new Vector3(x, y, Ground + 0.5f + (i % 7) * 0.2f), new Vector3(1f, 1f, 1f + (i % 7) * 0.4f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            }

            Ledge(0.9f);
            JoltCharacter avatar = ClimbAvatar(MiddleBody);
            JoltCharacter empty = ClimbAvatar(MiddleBody, 60f, 60f);

            double at = 0, away = 0;
            RunSync(scene =>
            {
                for (int i = 0; i < 100; i++) { avatar.ProbeClimb(East); empty.ProbeClimb(East); }

                Stopwatch watch = Stopwatch.StartNew();
                for (int i = 0; i < runs; i++) avatar.ProbeClimb(East);
                at = watch.Elapsed.TotalMilliseconds / runs;

                watch.Restart();
                for (int i = 0; i < runs; i++) empty.ProbeClimb(East);
                away = watch.Elapsed.TotalMilliseconds / runs;
            });
            return (at, away);
        }

        /// <summary>The measurement of the ADR's budget of 0.2 ms a probe: prints the cost of a thousand probes at a climbable ledge and at open ground in a scene of 2000 prims.</summary>
        [Category("Climb")]
        [Test, Explicit("a measurement: prints the cost of the probe against the ADR's 0.2 ms budget")]
        public void TheProbeCostIsPrinted()
        {
            var cost = MeasureTheProbe(2000, 1000);
            TestContext.Out.WriteLine("climb probe, 2000 prims, 1000 runs: " + cost.ledge.ToString("F4") + " ms at a climbable ledge, " + cost.nothing.ToString("F4") + " ms with no ledge in reach (budget 0.2 ms)");
        }

        /// <summary>A loose bound on the same measurement, for a loaded machine: five times the budget.</summary>
        [Category("Climb")]
        [Test]
        public void TheProbeStaysWithinAFewTimesItsBudget()
        {
            var cost = MeasureTheProbe(2000, 1000);
            TestContext.Out.WriteLine("climb probe: " + cost.ledge.ToString("F4") + " ms at a ledge, " + cost.nothing.ToString("F4") + " ms in the open");
            Assert.That(cost.ledge, Is.LessThan(1.0), "ms a probe (the budget is 0.2)");
            Assert.That(cost.nothing, Is.LessThan(1.0), "ms a probe (the budget is 0.2)");
        }
    }
}
