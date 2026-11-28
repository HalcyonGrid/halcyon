using System;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Brief 79d part 1, spike D4: avatars push avatars by mass (item 7). Today the pushed avatar is displaced by the walker's overrun (<c>_pushedBy</c>), whatever the masses. The candidates take that
    /// displacement away after each frame (the stander is added first, so it moves before the walker and the walker's push waits for its next move) and give the stander the walker's shove as its own
    /// velocity instead: the shove brings it up to the walker's speed and no faster, by at most the walker's grip mu_s m_w g over the move; it holds while that is within its own resistance over the move,
    /// and once moving it slows by its foot's friction (the pushed-avatar rule, mu_k g).
    /// - "grip": the stander resists with its static grip, mu_s m_s g, as the prim rule of item 2 does.
    /// - "passive": a stander with no keys down is not braced and resists with its sliding grip, mu_k m_s g (the least unreal rule that keeps check 18, if grip against grip cannot).
    /// A ground-sitter is held whatever pushes.
    /// </summary>
    public partial class JoltPrimTests
    {
        private static readonly System.Reflection.FieldInfo s79dPushedBy = typeof(JoltCharacter).GetField("_pushedBy", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

        private enum AvatarRule79d { Today, Grip, Passive }

        private void UseAvatarPushRule79d(JoltCharacter walker, JoltCharacter stander, AvatarRule79d rule, bool standerSits)
        {
            m79dAfterStep = (scene, frame) =>
            {
                if (frame % 2 != 0 || rule == AvatarRule79d.Today) return;
                Vector3 pushed = Get79d(s79dPushedBy, stander);
                if (pushed == Vector3.Zero) return;
                Set79d(s79dPushedBy, stander, Vector3.Zero);
                if (standerSits) return;

                Vector3 dir = pushed.WithZ(0f);
                float len = dir.Length();
                if (len < 1e-6f) return;
                dir /= len;
                const float move = 0.03f;
                float walkerSpeed = Vector3.Dot(walker.Velocity - Get79d(s79dVForces, walker), dir);     // its commanded speed along the push
                walkerSpeed = Math.Max(walkerSpeed, Vector3.Dot(Get79d(s79dVTarget, walker) * (walker.SetAlwaysRun ? 2f : 1f), dir));
                Vector3 own = Get79d(s79dVForces, stander);
                float standerSpeed = Vector3.Dot(own, dir);
                float wanted = stander.Mass * Math.Max(walkerSpeed - standerSpeed, 0f);
                float shove = Math.Min(wanted, Mu79dStatic * walker.Mass * G79d * move);
                float resist = (rule == AvatarRule79d.Grip ? Mu79dStatic : Mu79dDynamic) * stander.Mass * G79d * move;
                if (own.WithZ(0f).Length() < 0.05f && shove <= resist) return;     // held
                // its own friction slows it by mu_k g on its next move (DecayForces), so the whole shove is given here
                Set79d(s79dVForces, stander, own + dir * (shove / stander.Mass));
            };
        }

        [Test, Explicit, Category("Spike79d")]
        public void Spike79d_D4_AvatarsPushAvatars()
        {
            TestContext.Out.WriteLine("rule walker -> stander gait | stander moved in 4 s | walker moved | stander's top speed");
            var pairs = new (Body79d walker, Body79d stander, bool run, bool sits)[]
            {
                (Middle79d, Middle79d, false, false), (Middle79d, Middle79d, true, false), (Light79d, Heavy79d, false, false), (Heavy79d, Light79d, false, false),
                (Light79d, Light79d, false, false), (Heavy79d, Heavy79d, false, false), (Middle79d, Middle79d, true, true), (Heavy79d, Light79d, true, true),
            };
            foreach (AvatarRule79d rule in new[] { AvatarRule79d.Today, AvatarRule79d.Grip, AvatarRule79d.Passive })
            {
                foreach (var p in pairs)
                {
                    Recreate79d();
                    JoltCharacter stander = AddAvatar(new Vector3(102f, 128f, Ground + StandingCentre + 0.3f), false, p.stander.Mass, p.stander.Hip);
                    JoltCharacter walker = AddAvatar(new Vector3(100f, 128f, Ground + StandingCentre + 0.3f), false, p.walker.Mass, p.walker.Hip);
                    Seconds79d(1.5f);
                    UseAvatarPushRule79d(walker, stander, rule, p.sits);
                    // the character zeroes an own velocity under 0.079 m/s after each move's friction: a push whose net gain in a move is less never builds up (undone here when asked)
                    if (rule != AvatarRule79d.Today && Environment.GetEnvironmentVariable("SPIKE79D_NOZERO") == "1") UndoSlowZeroing79d(stander);
                    float s0 = Where(stander).X, w0 = Where(walker).X, top = 0f;
                    walker.SetAlwaysRun = p.run;
                    walker.Velocity = new Vector3(AvatarBody.WalkSpeed(p.walker.Hip, G79d), 0f, 0f);
                    for (int i = 0; i < (int)(4f / JoltScene.TIMESTEP_IN_SECONDS); i++)
                    {
                        Step79d(1);
                        top = Math.Max(top, Horizontal79d(stander.Velocity));
                    }
                    TestContext.Out.WriteLine(string.Format("{0} {1} -> {2}{3} {4} | {5:F2} | {6:F2} | {7:F2}", rule, p.walker.Name, p.stander.Name, p.sits ? " (sitting)" : "", p.run ? "run" : "walk",
                        Where(stander).X - s0, Where(walker).X - w0, top));
                }
            }
        }
    }
}
