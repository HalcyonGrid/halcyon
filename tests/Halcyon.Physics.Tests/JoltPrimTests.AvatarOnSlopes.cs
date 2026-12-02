using System;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Friction holds a standing avatar on a slope, and an avatar sitting on the ground is held (brief 79d stage 3, ADR physics/0008 items 5 and 6; the spike D3's numbers). A still avatar with no
    /// key down holds on ground or a prim tilted less than atan(mu_s) of its pair (the shoes with what it stands on: the terrain 32.9 degrees, wood 30.6) and slides above it at g (sin theta - mu_k cos
    /// theta). A ground sit does not slide on any slope and is not moved by an avatar, a prim or llPushObject. A standing avatar on a prim that moves rides it from the first touch (the one-second rule
    /// of the ride-on behaviour is gone).
    /// </summary>
    public partial class JoltPrimTests
    {
        /// <summary>A scene whose terrain rises along +x at the given angle from x = 100 (flat before it), as the test scenes of the other tests are otherwise.</summary>
        private void RecreateWithGroundSlope(float degrees)
        {
            m_scene.Dispose();

            m_scene = new JoltScene();
            m_scene.Initialize(Halcyon.Testing.SceneHelper.SmallJoltLimits(new ConfigSource()), UUID.Random());
            m_scene.CharacterClock = () => (ulong)System.Threading.Interlocked.Read(ref m_clock);
            m_scene.WallClock = () => new DateTime(2026, 1, 1).AddMilliseconds(System.Threading.Interlocked.Read(ref m_clock));
            float tan = (float)Math.Tan(degrees * Math.PI / 180.0);
            float[] heights = new float[RegionSize * RegionSize];
            double[,] map = new double[RegionSize, RegionSize];
            for (int x = 0; x < RegionSize; x++)
            {
                float h = Ground + tan * Math.Clamp(x - 100, 0, 30);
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

        /// <summary>An avatar of the middle sliders placed on a slope of the given kind and angle (a terrain slope, or a wood ramp rising eastward from x = 103).</summary>
        private JoltCharacter AvatarOnSlope(bool terrain, float degrees)
        {
            float rad = degrees * (float)Math.PI / 180f;
            Vector3 spawn;
            if (terrain)
            {
                RecreateWithGroundSlope(degrees);
                spawn = new Vector3(115f, 128f, Ground + (float)Math.Tan(rad) * 15f + StandingCentre + 0.3f);
            }
            else
            {
                AddRamp(degrees);
                spawn = new Vector3(103f + 6f * (float)Math.Cos(rad), 128f, Ground + 6f * (float)Math.Sin(rad) + StandingCentre + 0.4f);
            }

            return AddAvatar(spawn, false, MiddleBody.mass, MiddleBody.hip);
        }

        /// <summary>
        /// A still avatar holds on a slope below the friction angle of its pair and slides above it (terrain 32.9 degrees, wood 30.6), at g (sin theta - mu_k cos theta). The sliding cases are watched for as
        /// long as the slope under the avatar lasts (the terrain slope is 15 m from the foot of it, the ramp 6 m from the ground).
        /// </summary>
        [TestCase(true, 10f, false, 5f)]
        [TestCase(true, 30f, false, 5f)]
        [TestCase(true, 35f, true, 5f)]
        [TestCase(true, 50f, true, 3f)]
        [TestCase(false, 20f, false, 5f)]
        [TestCase(false, 28f, false, 5f)]
        [TestCase(false, 35f, true, 1.5f)]
        [TestCase(false, 45f, true, 1.5f)]
        public void AStillAvatarHoldsBelowTheFrictionAngleAndSlidesAbove(bool terrain, float degrees, bool slides, float watched)
        {
            JoltCharacter avatar = AvatarOnSlope(terrain, degrees);
            Seconds(1f);
            Vector3 start = Where(avatar);
            Seconds(watched);

            float moved = Vector3.Distance(Where(avatar), start);
            if (!slides)
            {
                Assert.That(moved, Is.LessThan(0.1f), "it holds (it crept 0.26 m in 5 s at 10 degrees)");
                return;
            }

            Material pair = terrain ? Material.GROUND : Material.WOOD;
            float muK = Material.CombineDynamicFriction(Material.AVATAR_SHOES, pair);
            double rad = degrees * Math.PI / 180.0;
            double a = Hit79Gravity * (Math.Sin(rad) - muK * Math.Cos(rad));
            // it was sliding already during the second it was let settle
            double expected = 0.5 * a * ((1.0 + watched) * (1.0 + watched) - 1.0);
            Assert.That(moved, Is.GreaterThan((float)(expected * 0.5)), "it slides at about g (sin theta - mu_k cos theta): " + expected + " m in " + watched + " s");
            Assert.That(moved, Is.LessThan((float)(expected * 1.6)));
        }

        /// <summary>A ground sit holds at any slope: 60 degrees on the terrain and on a prim.</summary>
        [TestCase(true, 25f)]
        [TestCase(true, 60f)]
        [TestCase(false, 60f)]
        public void AnAvatarSittingOnTheGroundDoesNotSlideOnAnySlope(bool terrain, float degrees)
        {
            JoltCharacter avatar = AvatarOnSlope(terrain, degrees);
            avatar.GroundSitHeld = true;
            Seconds(1f);
            Vector3 start = Where(avatar);
            Seconds(5f);

            Assert.That(Vector3.Distance(Where(avatar), start), Is.LessThan(0.1f));
        }

        /// <summary>A ground sit is not moved by a hit of a prim or by llPushObject (the owner's decision: held against everything), and the velocity it reports stays zero.</summary>
        [Test]
        public void AnAvatarSittingOnTheGroundIsNotMovedByAPrimOrAPush()
        {
            JoltCharacter avatar = StandAvatar(MiddleBody, 100f, 128f);
            avatar.GroundSitHeld = true;
            JoltPrim box = AddPhysicalBox(new Vector3(100f - 0.2f - 0.4f - 0.05f, 128f, Ground + 0.4f), new Vector3(0.8f, 0.8f, 0.8f), Frictionless(1000f / 0.512f));
            Seconds(0.1f);
            Vector3 start = Where(avatar);
            RunSync(scene => scene.World.Bodies.SetLinearAndAngularVelocity(box.Body, new System.Numerics.Vector3(2f, 0f, 0f), System.Numerics.Vector3.Zero));
            avatar.AddForce(new Vector3(5f * MiddleBody.mass, 0f, 0f), ForceType.GlobalLinearImpulse);

            float fastest = 0f;
            for (int i = 0; i < 100; i++)
            {
                Step(1);
                fastest = Math.Max(fastest, Math.Abs(avatar.Velocity.X));
            }

            Assert.That(Where(avatar).X - start.X, Is.LessThan(0.02f), "held against a 1000 kg box at 2 m/s and a push of 5 m/s");
            Assert.That(fastest, Is.LessThan(0.1f), "llGetVel of the sitter stays zero");

            avatar.GroundSitHeld = false;
            avatar.AddForce(new Vector3(5f * MiddleBody.mass, 0f, 0f), ForceType.GlobalLinearImpulse);
            Seconds(0.3f);
            Assert.That(Where(avatar).X - start.X, Is.GreaterThan(0.5f), "standing up it is moved by a push again");
        }

        /// <summary>A ground-sitter is held against every force that is sent to it, the sitter's own attachment's (llApplyImpulse, llSetForce) included, and one that sits while it slides stops where it is.</summary>
        [Test]
        public void AGroundSitterIsHeldAgainstEveryForceAndStopsWhereItSat()
        {
            JoltCharacter avatar = StandAvatar(MiddleBody, 100f, 128f);
            avatar.AddForce(new Vector3(6f * MiddleBody.mass, 0f, 0f), ForceType.GlobalLinearImpulse);
            Seconds(0.1f);
            avatar.GroundSitHeld = true;
            Vector3 sat = Where(avatar);
            Seconds(0.5f);
            Assert.That(Where(avatar).X - sat.X, Is.LessThan(0.05f), "it stopped where it sat, not slid on");

            avatar.AddForce(new Vector3(4f * MiddleBody.mass, 0f, 0f), ForceType.LocalLinearImpulse);
            avatar.AddForce(new Vector3(600f, 0f, 0f), ForceType.ConstantGlobalLinearForce);
            Seconds(1f);
            Assert.That(Where(avatar).X - sat.X, Is.LessThan(0.05f), "no impulse and no constant force moves it");
            Assert.That(HorizontalSpeed(avatar.Velocity), Is.LessThan(0.05f));
        }

        /// <summary>A constant force set or cleared during a ground sit is recorded and does not act while it sits: the force it has when it stands is the last one set (it came back as the old one).</summary>
        [TestCase(0f, 0.3f)]
        [TestCase(300f, 99f)]
        public void AConstantForceSetDuringAGroundSitIsKeptForWhenItStands(float setDuringTheSit, float movesAtMost)
        {
            JoltCharacter avatar = StandAvatar(MiddleBody, 100f, 128f);
            avatar.AddForce(new Vector3(300f, 0f, 0f), ForceType.ConstantGlobalLinearForce);
            Seconds(0.1f);
            avatar.GroundSitHeld = true;
            Seconds(0.2f);
            Vector3 sat = Where(avatar);
            avatar.AddForce(new Vector3(setDuringTheSit, 0f, 0f), ForceType.ConstantGlobalLinearForce);
            Seconds(1f);
            Assert.That(Where(avatar).X - sat.X, Is.LessThan(0.05f), "it does not act while it sits");

            avatar.GroundSitHeld = false;
            Seconds(2f);
            Assert.That(Where(avatar).X - sat.X, Is.LessThan(movesAtMost), setDuringTheSit == 0f ? "cleared during the sit: nothing moves it when it stands" : "set during the sit: it moves when it stands");
            if (setDuringTheSit > 0f) Assert.That(Where(avatar).X - sat.X, Is.GreaterThan(1f));
        }

        /// <summary>
        /// An avatar walks up a slope that it cannot stand on (walking is allowed to 65 degrees) and slides back down it once it stops, at the real rate (the owner kept this, ADR physics/0008 "For the
        /// owner" 2): on the terrain at 40 degrees it climbs about 4 m in 3 s and slides back 2 m or more in the next 3.
        /// </summary>
        [Test]
        public void AnAvatarWalksUpASlopeItCannotStandOnAndSlidesBackOnceItStops()
        {
            RecreateWithGroundSlope(40f);
            JoltCharacter avatar = AddAvatar(new Vector3(98f, 128f, Ground + StandingCentre + 0.3f), false, MiddleBody.mass, MiddleBody.hip);
            Seconds(1f);
            float x0 = Where(avatar).X;
            avatar.Velocity = new Vector3(AvatarBody.WalkSpeed(MiddleBody.hip, Hit79Gravity), 0f, 0f);
            Seconds(3f);
            avatar.Velocity = Vector3.Zero;
            Seconds(0.1f);
            float x1 = Where(avatar).X;
            Seconds(3f);

            Assert.That(x1 - x0, Is.GreaterThan(3f), "it walked up");
            Assert.That(x1 - Where(avatar).X, Is.GreaterThan(1.5f), "and slid back");
        }

        // ---- riding from the first touch ----

        /// <summary>A platform of 1000, 50 or 2 kg moved level at 1 m/s carries a standing avatar from the first touch, within a few centimetres of the settling (the old rule carried it only after a second: it lagged 1.07 m).</summary>
        [TestCase(1000f)]
        [TestCase(50f)]
        [TestCase(2f)]
        public void AnAvatarRidesAMovingPlatformFromTheFirstTouch(float kg)
        {
            float density = kg / (6f * 6f * 0.5f);
            JoltPrim platform = AddPhysicalBox(new Vector3(128f, 60f, Ground + 5f), new Vector3(6f, 6f, 0.5f), new Material(Material.WOOD.StaticFriction, Material.WOOD.DynamicFriction, 0f, density));
            JoltCharacter avatar = AddAvatar(new Vector3(128f, 60f, Ground + 5.25f + StandingCentre + 0.05f), false, MiddleBody.mass, MiddleBody.hip);

            float startPlatform = 0f, startAvatar = Where(avatar).X;
            float lagHalf = 0f, lagEnd = 0f;
            for (int i = 0; i < 200; i++)
            {
                RunSync(scene =>
                {
                    scene.World.Bodies.SetGravityFactor(platform.Body, 0f);
                    scene.World.Bodies.SetLinearAndAngularVelocity(platform.Body, new System.Numerics.Vector3(1f, 0f, 0f), System.Numerics.Vector3.Zero);
                    if (i == 0) startPlatform = scene.World.Bodies.GetPosition(platform.Body).X;
                });
                Step(1);
                float p = 0f;
                RunSync(scene => p = scene.World.Bodies.GetPosition(platform.Body).X);
                float lag = (p - startPlatform) - (Where(avatar).X - startAvatar);
                if (i == 32) lagHalf = lag;
                if (i == 199) lagEnd = lag;
            }

            Assert.That(lagHalf, Is.LessThan(0.25f), "after half a second it is on the platform (it lagged 0.5 m)");
            Assert.That(lagEnd, Is.LessThan(0.15f), "and after three seconds");
        }
    }
}
