using System;
using System.Collections.Generic;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Brief 79d part 1, spike D3: a still avatar, and one sitting on the ground, on ground and prim slopes of 10 to 60 degrees (items 5 and 6). Today's avatar against the candidate, put on it from the
    /// test before each of its moves: while it stands still (no command, no push of its own) on a slope of tan(theta) at most mu_s of its pair, the step of gravity it would move by is taken back, so it does
    /// not move; above that it slides down the slope at g (sin theta - mu_k cos theta), which is set as its own velocity along the slope's fall line. A ground sit holds at any angle.
    /// </summary>
    public partial class JoltPrimTests
    {
        /// <summary>A scene whose terrain rises along +x at the given angle from x = 100 (flat before), with the ground of the other tests elsewhere.</summary>
        private void RecreateWithGroundSlope79d(float degrees)
        {
            m79dPush = null;
            m79dAfterStep = null;
            m79dBeforeStep = null;
            m_scene.Dispose();

            m_scene = new JoltScene();
            m_scene.Initialize(new ConfigSource(), UUID.Random());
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

        private enum Hold79d { Today, Standing, GroundSit }

        /// <summary>The candidate's hold and slide, before each move of the avatar (see the class comment). <paramref name="pair"/> is the material of what it stands on.</summary>
        private void UseSlopeRule79d(JoltCharacter avatar, Material pair, Hold79d hold)
        {
            float muS = Material.CombineStaticFriction(Material.AVATAR_SHOES, pair), muK = Material.CombineDynamicFriction(Material.AVATAR_SHOES, pair);
            float slide = 0f;
            m79dBeforeStep = (scene, frame) =>
            {
                if (frame % 2 != 0 || avatar.Disposed || hold == Hold79d.Today) return;
                if (!avatar.CollidingGround || Get79d(s79dVTarget, avatar) != Vector3.Zero) { slide = 0f; return; }
                ulong last = (ulong)s79dLastSync.GetValue(avatar);
                float seconds = Math.Max(Math.Min((m_clock + JoltScene.TIMESTEP - (long)last) * 0.001f, 0.5f), 0.0156f);
                Vector4 plane = avatar.CollisionPlane;
                Vector3 n = new Vector3(plane.X, plane.Y, plane.Z);
                float cos = Math.Clamp(n.Z, 0f, 1f), sin = (float)Math.Sqrt(Math.Max(0f, 1f - cos * cos));
                Set79d(s79dVGravity, avatar, new Vector3(0f, 0f, G79d * seconds));     // gravity's step taken back
                if (hold == Hold79d.GroundSit || sin <= muS * cos || sin < 1e-3f) { Set79d(s79dVForces, avatar, Vector3.Zero); slide = 0f; return; }
                slide += G79d * (sin - muK * cos) * seconds;
                Vector3 down = new Vector3(n.X, n.Y, 0f);
                down /= down.Length();
                // horizontal along the fall line (the controller's floor sticking follows the slope down); the decay of a pushed avatar on the ground (mu_k g) is given back first
                Set79d(s79dVForces, avatar, down * (slide * cos + Mu79dDynamic * G79d * seconds));
            };
        }

        private struct SlopeResult79d
        {
            public float Moved;
            public int GroundLost;
            public bool Settled;
        }

        private SlopeResult79d StandOnSlope79d(bool ground, float degrees, Hold79d hold, float seconds = 5f)
        {
            float rad = degrees * (float)Math.PI / 180f;
            Vector3 spawn;
            Material material;
            if (ground)
            {
                RecreateWithGroundSlope79d(degrees);
                spawn = new Vector3(115f, 128f, Ground + (float)Math.Tan(rad) * 15f + StandingCentre + 0.3f);
                material = Material.GROUND;
            }
            else
            {
                Recreate79d();
                AddRamp(degrees);
                spawn = new Vector3(103f + 6f * (float)Math.Cos(rad), 128f, Ground + 6f * (float)Math.Sin(rad) + StandingCentre + 0.4f);
                material = Material.WOOD;
            }

            JoltCharacter avatar = AddAvatar(spawn, false, Middle79d.Mass, Middle79d.Hip);
            UseSlopeRule79d(avatar, material, hold);
            Seconds79d(1f);
            Vector3 start = Where(avatar);
            SlopeResult79d r = new SlopeResult79d();
            bool was = avatar.CollidingGround;
            for (int i = 0; i < (int)(seconds / JoltScene.TIMESTEP_IN_SECONDS); i++)
            {
                Step79d(1);
                bool now = avatar.CollidingGround;
                if (was && !now) r.GroundLost++;
                was = now;
            }
            r.Moved = Vector3.Distance(Where(avatar), start);
            return r;
        }

        [Test, Explicit, Category("Spike79d")]
        public void Spike79d_D3_StandingAndSittingOnSlopes()
        {
            foreach (bool ground in new[] { true, false })
            {
                Material pair = ground ? Material.GROUND : Material.WOOD;
                float muS = Material.CombineStaticFriction(Material.AVATAR_SHOES, pair), muK = Material.CombineDynamicFriction(Material.AVATAR_SHOES, pair);
                TestContext.Out.WriteLine(string.Format("{0}: mu_s {1:F3} (atan {2:F1} deg), mu_k {3:F3}", ground ? "terrain" : "wood ramp", muS, Math.Atan(muS) * 180.0 / Math.PI, muK));
                TestContext.Out.WriteLine("deg | today: moved in 5 s, ground lost | candidate standing: moved, ground lost (rule's 1/2 a t^2) | ground sit: moved");
                for (float deg = 10f; deg <= 60f; deg += 5f)
                {
                    SlopeResult79d today = StandOnSlope79d(ground, deg, Hold79d.Today);
                    SlopeResult79d standing = StandOnSlope79d(ground, deg, Hold79d.Standing);
                    SlopeResult79d sit = StandOnSlope79d(ground, deg, Hold79d.GroundSit);
                    double rad = deg * Math.PI / 180.0;
                    double a = Math.Max(0.0, G79d * (Math.Sin(rad) - muK * Math.Cos(rad)));
                    bool slides = Math.Tan(rad) > muS;
                    TestContext.Out.WriteLine(string.Format("{0} | {1:F3} {2} | {3:F3} {4} ({5:F2}) | {6:F3}", deg, today.Moved, today.GroundLost, standing.Moved, standing.GroundLost, slides ? 0.5 * a * 25.0 : 0.0, sit.Moved));
                }
            }
        }

        /// <summary>Whether an avatar walks up a slope it would slide down once still: walk 3 s up, stop, watch 3 s.</summary>
        [Test, Explicit, Category("Spike79d")]
        public void Spike79d_D3_WalkUpThenStop()
        {
            float walk = AvatarBody.WalkSpeed(Middle79d.Hip, G79d);
            TestContext.Out.WriteLine("surface deg mode | climbed in 3 s (m along x) | then moved back in 3 s");
            foreach (bool ground in new[] { true, false })
            {
                foreach (float deg in new[] { 25f, 40f, 50f, 60f })
                {
                    foreach (Hold79d hold in new[] { Hold79d.Today, Hold79d.Standing })
                    {
                        float rad = deg * (float)Math.PI / 180f;
                        Vector3 spawn;
                        if (ground) { RecreateWithGroundSlope79d(deg); spawn = new Vector3(98f, 128f, Ground + StandingCentre + 0.3f); }
                        else { Recreate79d(); AddRamp(deg); spawn = new Vector3(101f, 128f, Ground + StandingCentre + 0.3f); }
                        JoltCharacter avatar = AddAvatar(spawn, false, Middle79d.Mass, Middle79d.Hip);
                        UseSlopeRule79d(avatar, ground ? Material.GROUND : Material.WOOD, hold);
                        Seconds79d(1f);
                        float x0 = Where(avatar).X;
                        avatar.Velocity = new Vector3(walk, 0f, 0f);
                        Seconds79d(3f);
                        avatar.Velocity = Vector3.Zero;
                        Seconds79d(0.1f);
                        float x1 = Where(avatar).X;
                        Seconds79d(3f);
                        TestContext.Out.WriteLine(string.Format("{0} {1} {2} | {3:F2} | {4:F2}", ground ? "terrain" : "wood", deg, hold, x1 - x0, x1 - Where(avatar).X));
                    }
                }
            }
        }
    }
}
