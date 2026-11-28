using System;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Brief 79d part 1, spike D6: flying ends on a landing, not on a touch (item 8). The viewer (Firestorm, <c>llagent.cpp</c>'s auto-land) clears its fly control itself when the down control is
    /// held, its feet are within 0.25 m of what is under its pelvis (<c>FOOT_GROUND_COLLISION_TOLERANCE</c>, terrain or object) and it moves at under 4 m/s across (<c>MAX_VELOCITY_AUTO_LAND_SQUARED</c>);
    /// the region sets the character's flying from that control at each agent update (<c>ScenePresence.HandleAgentUpdate</c>), and gives a character that starts flying while on the ground a launch
    /// impulse of 2 m/s (<c>FLY_LAUNCH_FORCE</c>). The test stands in for both at every move of the avatar.
    /// - "today": the character ends flight itself on any touch below it; the viewer's control is applied again at every move (a viewer that repeats it), with the launch impulse.
    /// - "today, no repeat": the same, the control not applied again until it changes (a region that skips an unchanged agent update).
    /// - "candidate": the character never ends flight itself; flying is the viewer's control alone.
    /// </summary>
    public partial class JoltPrimTests
    {
        private enum Fly79d { Today, TodayNoRepeat, Candidate }

        private struct FlyResult79d
        {
            public int TouchesEnded;        // moves in which the character's own code ended flight while the viewer's control said fly
            public int FramesNotFlying;     // moves after which the character was not flying while the viewer's control said fly (what the animation follows)
            public float HighestFeet;
            public int Launches;
            public bool Landed;
            public float LowestFeet, EndZ;
        }

        /// <summary>Flies the avatar with the given command for the given time; <paramref name="downKey"/> is the viewer's down control (it lands by its own rule).</summary>
        private FlyResult79d Fly79dCase(Fly79d mode, JoltCharacter avatar, Vector3 command, bool downKey, float seconds, Func<float> groundUnder)
        {
            FlyResult79d r = new FlyResult79d { LowestFeet = float.MaxValue };
            bool flag = true;
            avatar.Velocity = command;
            m79dAfterStep = (scene, frame) =>
            {
                if (frame % 2 != 0) return;
                Vector3 at = avatar.Position;
                float feet = at.Z - StandingCentre - groundUnder();
                r.LowestFeet = Math.Min(r.LowestFeet, feet);
                r.HighestFeet = Math.Max(r.HighestFeet, feet);
                // the viewer's auto-land
                if (flag && downKey && feet < 0.25f && Horizontal79d(avatar.Velocity) < 4f) { flag = false; r.Landed = true; avatar.Velocity = Vector3.Zero; }
                if (flag && !avatar.Flying) r.TouchesEnded++;
                switch (mode)
                {
                    case Fly79d.Today:
                        if (avatar.Flying != flag)
                        {
                            if (flag && avatar.CollidingGround) { avatar.AddForceSync(new Vector3(0f, 0f, 2f * avatar.Mass), Vector3.Zero, ForceType.GlobalLinearImpulse); r.Launches++; }
                            avatar.Flying = flag;
                        }
                        break;
                    case Fly79d.TodayNoRepeat:
                        if (!flag) avatar.Flying = false;
                        break;
                    case Fly79d.Candidate:
                        s79dFlying.SetValue(avatar, flag);
                        break;
                }
                if (flag && !avatar.Flying) r.FramesNotFlying++;
            };
            Seconds79d(seconds);
            r.EndZ = avatar.Position.Z - StandingCentre - groundUnder();
            m79dAfterStep = null;
            return r;
        }

        [Test, Explicit, Category("Spike79d")]
        public void Spike79d_D6_FlyingAndLanding()
        {
            float fly = AvatarBody.FlySpeed;
            TestContext.Out.WriteLine("mode case | touches that ended flight, moves left not flying while the viewer flies | launches | landed | lowest, highest feet above what is under | feet at the end");
            foreach (Fly79d mode in new[] { Fly79d.Today, Fly79d.TodayNoRepeat, Fly79d.Candidate })
            {
                // skimming the terrain: level at its standing height, then a little lower
                foreach (float vz in new[] { 0f, -0.5f })
                {
                    Recreate79d();
                    JoltCharacter a = AddAvatar(new Vector3(40f, 128f, Ground + StandingCentre + 0.01f), true, Middle79d.Mass, Middle79d.Hip);
                    Seconds79d(0.5f);
                    FlyResult79d r = Fly79dCase(mode, a, new Vector3(fly, 0f, vz), false, 3f, () => Ground);
                    Report79d(mode, "skim the terrain vz " + vz, r);
                }

                // brushing a low prim (0.5 m) while flying level just above its top
                {
                    Recreate79d();
                    AddBox(new Vector3(80f, 128f, Ground + 0.25f), new Vector3(10f, 4f, 0.5f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
                    JoltCharacter a = AddAvatar(new Vector3(60f, 128f, Ground + 0.5f + StandingCentre + 0.01f), true, Middle79d.Mass, Middle79d.Hip);
                    Seconds79d(0.5f);
                    FlyResult79d r = Fly79dCase(mode, a, new Vector3(fly, 0f, -0.3f), false, 3f, () => Ground + 0.5f);
                    Report79d(mode, "brush a low prim", r);
                }

                // a wall touched in flight: flying along it, pressed into it
                {
                    Recreate79d();
                    AddBox(new Vector3(100f, 130.25f, Ground + 10f), new Vector3(100f, 0.5f, 20f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
                    JoltCharacter a = AddAvatar(new Vector3(60f, 129.7f, Ground + 6f), true, Middle79d.Mass, Middle79d.Hip);
                    Seconds79d(0.5f);
                    FlyResult79d r = Fly79dCase(mode, a, new Vector3(fly, 1f, 0f), false, 3f, () => Ground);
                    Report79d(mode, "along a wall", r);
                }

                // coming down onto the terrain and onto a prim with the down control
                foreach (bool prim in new[] { false, true })
                {
                    Recreate79d();
                    float floor = prim ? Ground + 5f : Ground;
                    if (prim) AddBox(new Vector3(128f, 128f, Ground + 2.5f), new Vector3(6f, 6f, 5f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
                    JoltCharacter a = AddAvatar(new Vector3(128f, 128f, floor + StandingCentre + 3f), true, Middle79d.Mass, Middle79d.Hip);
                    Seconds79d(0.5f);
                    FlyResult79d r = Fly79dCase(mode, a, new Vector3(0f, 0f, -fly / 4f), true, 3f, () => floor);
                    Report79d(mode, prim ? "come down onto a prim" : "come down onto the terrain", r);
                }
            }
        }

        private static void Report79d(Fly79d mode, string name, FlyResult79d r)
        {
            TestContext.Out.WriteLine(string.Format("{0} {1} | {2}, {3} | {4} | {5} | {6:F3}, {7:F3} | {8:F3}", mode, name, r.TouchesEnded, r.FramesNotFlying, r.Launches, r.Landed, r.LowestFeet, r.HighestFeet, r.EndZ));
        }
    }
}
