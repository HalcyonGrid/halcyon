using System;
using JoltPhysicsSharp;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Brief 79d part 1, spike D1: how the impulse of a prim that hits an avatar reaches the avatar. Option (a), the contact callback (<see cref="UseContactPush79d"/>), against today and
    /// against option (c), Jolt's own controller push. The prims are frictionless (so that they reach the avatar at the speed they were given and the exchange is the normal one alone) with wood's
    /// restitution (0.5: the pair's e with the avatar's shoes, 0.15, is the geometric mean, 0.274). Nothing is asserted: the numbers are printed for ADR physics/0008.
    /// </summary>
    public partial class JoltPrimTests
    {
        private void Recreate79d()
        {
            m79dPush = null;
            m79dAfterStep = null;
            m79dBeforeStep = null;
            m_scene.Dispose();
            CreateScene(new ConfigSource());
        }

        private enum Push79d { Today, OptionA, OptionAWithFeedback, OptionC, OptionAMoving, OptionAReported }

        private struct HitResult79d
        {
            public float PeakAvatarSpeed;     // the most the avatar's own (pushed) velocity reached, horizontal
            public float AvatarMoved;         // horizontal, metres, after the run
            public float PrimAfter;           // the prim's velocity along the hit's line when it left the avatar
            public float ApproachSpeed;
            public float AvatarAirZ;
        }

        /// <summary>
        /// A prim of the given mass, frictionless, launched at a standing avatar of the given body along +x (or at 45 degrees to its face's normal), from just out of touch. The avatar walks at
        /// <paramref name="walk"/> along x (negative: towards the prim) or jumps first when <paramref name="jump"/>.
        /// </summary>
        private HitResult79d HitAvatar79d(Push79d mode, Body79d body, bool ball, float mass, float speed, float angleDeg, float walk = 0f, bool jump = false, float seconds = 3f)
        {
            Recreate79d();
            JoltCharacter avatar = AddStanding79d(100f, 128f, body);
            if (mode == Push79d.OptionA || mode == Push79d.OptionAWithFeedback || mode == Push79d.OptionAMoving || mode == Push79d.OptionAReported)
            {
                ContactPush79d push = UseContactPush79d(avatar);
                push.NoFeedback = mode != Push79d.OptionAWithFeedback;
                push.InnerBodyMoves = mode == Push79d.OptionAMoving;
                push.UseReportedVelocity = mode == Push79d.OptionAReported;
            }
            if (mode == Push79d.OptionC) UseJoltsOwnPush79d(avatar, mass > 0f ? body.Mass : 0.001f);

            float size = ball ? 0.22f * (float)Math.Pow(mass, 1.0 / 3.0) : (mass <= 10f ? 0.5f : mass <= 100f ? 0.8f : 1f);
            float volume = ball ? (float)(Math.PI / 6.0 * size * size * size) : size * size * size;
            Material material = ball ? new Material(Material.WOOD.StaticFriction, Material.WOOD.DynamicFriction, 0.5f, mass / volume) : Frictionless79d(mass / volume);

            float angle = angleDeg * (float)Math.PI / 180f;
            Vector3 velocity = new Vector3((float)Math.Cos(angle), (float)Math.Sin(angle), 0f) * speed;
            float gap = 0.05f;
            // A ball at 45 degrees: its path is off the avatar's axis so that the normal at the touch is 45 degrees from it; a box keeps its face square to the avatar and moves at 45 degrees.
            float startY = ball && angleDeg != 0f ? 128f - (0.2f + size / 2f) * (float)Math.Sin(angle) : 128f - (angleDeg != 0f ? (gap + 0.2f) : 0f);
            Vector3 start = new Vector3(90f, startY, Ground + size / 2f);
            if (ball && angleDeg != 0f) velocity = new Vector3(speed, 0f, 0f);

            JoltPrim prim = ball ? AddPhysicalSphere(start, size, material) : AddPhysicalBox(start, new Vector3(size, size, size), material);
            Seconds79d(0.1f);

            if (jump) { avatar.Jump(Halcyon.Framework.AvatarBody.JumpSpeed(body.Hip, G79d)); Seconds79d(0.15f); }
            if (walk != 0f) { avatar.Velocity = new Vector3(walk, 0f, 0f); Seconds79d(0.7f); }

            // the prim follows: put it just behind the avatar again and launch it
            Vector3 at = Where(avatar);
            Vector3 place = new Vector3(at.X - 0.2f - size / 2f - gap, start.Y, start.Z);
            HitResult79d r = new HitResult79d { ApproachSpeed = speed };
            RunSync(scene =>
            {
                scene.World.Bodies.SetPosition(prim.Body, PhysUtil.OmvVectorToJolt(place), Activation.Activate);
                scene.World.Bodies.SetLinearAndAngularVelocity(prim.Body, PhysUtil.OmvVectorToJolt(velocity + (walk > 0f ? new Vector3(walk, 0f, 0f) : Vector3.Zero)), System.Numerics.Vector3.Zero);
            });
            if (walk > 0f) velocity += new Vector3(walk, 0f, 0f);

            Vector3 avatarStart = Where(avatar);
            bool left = false;
            for (int i = 0; i < (int)(seconds / JoltScene.TIMESTEP_IN_SECONDS); i++)
            {
                Step79d(1);
                Vector3 own = Vector3.Zero, pv = Vector3.Zero;
                RunSync(scene => { own = Get79d(s79dVForces, avatar); pv = prim.BodyLinearVelocity; });
                r.PeakAvatarSpeed = Math.Max(r.PeakAvatarSpeed, Horizontal79d(own));
                r.AvatarAirZ = Math.Max(r.AvatarAirZ, Where(avatar).Z - Ground - StandingCentre);
                float apart = Vector3.Distance(PositionOf(prim).WithZ(0f), Where(avatar).WithZ(0f));
                if (!left && i > 4 && apart > 0.2f + size / 2f + 0.15f)
                {
                    left = true;
                    Vector3 line = velocity / velocity.Length();
                    r.PrimAfter = Vector3.Dot(pv, line);
                }
            }

            if (!left) r.PrimAfter = Vector3.Dot(prim.BodyLinearVelocity, velocity / velocity.Length());
            Vector3 moved = Where(avatar) - avatarStart;
            r.AvatarMoved = walk != 0f ? moved.X - walk * seconds : Horizontal79d(moved);
            return r;
        }

        private static float ExpectedDv79d(float mp, float ma, float v, float e)
        {
            return (1f + e) * mp * v / (mp + ma);
        }

        [Test, Explicit, Category("Spike79d")]
        public void Spike79d_D1_HitsOnAStandingAvatar()
        {
            float e = Material.CombineRestitution(new Material(0f, 0f, 0.5f, 600f), Material.AVATAR_SHOES);
            TestContext.Out.WriteLine("pair e " + e.ToString("F3") + "; grip of the middle avatar " + (Mu79dStatic * 70f * G79d).ToString("F0") + " N");
            TestContext.Out.WriteLine("mode body kind kg v deg | expected dv, measured peak dv | prim after (expected) | momentum before, after | avatar moved (slide v^2/2 mu_k g)");

            var cases = new (bool ball, float kg, float v)[] { (true, 1f, 10f), (false, 10f, 5f), (false, 100f, 2f), (false, 1000f, 1f) };
            Push79d[] modes = Environment.GetEnvironmentVariable("SPIKE79D_MODES") is string m && m.Length > 0
                ? Array.ConvertAll(m.Split(','), x => Enum.Parse<Push79d>(x))
                : new[] { Push79d.Today, Push79d.OptionAReported, Push79d.OptionA, Push79d.OptionAMoving, Push79d.OptionC };
            foreach (Push79d mode in modes)
            {
                foreach (Body79d body in mode == Push79d.OptionA || mode == Push79d.OptionAMoving || mode == Push79d.OptionAReported ? Bodies79d : new[] { Middle79d })
                {
                    foreach (var c in cases)
                    {
                        foreach (float deg in body.Name == "middle" ? new[] { 0f, 45f } : new[] { 0f })
                        {
                            HitResult79d r = HitAvatar79d(mode, body, c.ball, c.kg, c.v, deg);
                            float vn = c.v * (float)Math.Cos(deg * Math.PI / 180.0);
                            float ee = vn >= 1f ? e : 0f;
                            float dv = ExpectedDv79d(c.kg, body.Mass, vn, ee);
                            float primAfter = c.v - dv * body.Mass / c.kg * (float)Math.Cos(deg * Math.PI / 180.0);
                            float slide = r.PeakAvatarSpeed * r.PeakAvatarSpeed / (2f * Mu79dDynamic * G79d);
                            TestContext.Out.WriteLine(string.Format("{0} {1} {2} {3} {4} {5} | {6:F3}, {7:F3} | {8:F3} ({9:F3}) | {10:F1}, {11:F1} | {12:F3} ({13:F3})",
                                mode, body.Name, c.ball ? "ball" : "box", c.kg, c.v, deg, dv, r.PeakAvatarSpeed, r.PrimAfter, primAfter,
                                c.kg * c.v, c.kg * r.PrimAfter + body.Mass * r.PeakAvatarSpeed * (float)Math.Cos(deg * Math.PI / 180.0), r.AvatarMoved, slide));
                        }
                    }
                }
            }
        }

        [Test, Explicit, Category("Spike79d")]
        public void Spike79d_D1_HitsWhileWalkingAndJumping()
        {
            float walk = Halcyon.Framework.AvatarBody.WalkSpeed(Middle79d.Hip, G79d);
            TestContext.Out.WriteLine("walk " + walk.ToString("F2") + " m/s. mode case kind kg v | peak own dv | avatar moved beyond its walk | peak rise of the jump");
            var cases = new (bool ball, float kg, float v)[] { (true, 1f, 10f), (false, 100f, 2f), (false, 1000f, 1f) };
            foreach (Push79d mode in new[] { Push79d.Today, Push79d.OptionA, Push79d.OptionAWithFeedback })
            {
                foreach (var c in cases)
                {
                    HitResult79d towards = HitAvatar79d(mode, Middle79d, c.ball, c.kg, c.v, 0f, walk: -walk);
                    HitResult79d away = HitAvatar79d(mode, Middle79d, c.ball, c.kg, c.v, 0f, walk: walk);
                    HitResult79d jump = HitAvatar79d(mode, Middle79d, c.ball, c.kg, c.v, 0f, jump: true);
                    TestContext.Out.WriteLine(string.Format("{0} towards {1} {2} {3} | {4:F3} | {5:F3}", mode, c.ball ? "ball" : "box", c.kg, c.v, towards.PeakAvatarSpeed, towards.AvatarMoved));
                    TestContext.Out.WriteLine(string.Format("{0} away {1} {2} {3} | {4:F3} | {5:F3}", mode, c.ball ? "ball" : "box", c.kg, c.v, away.PeakAvatarSpeed, away.AvatarMoved));
                    TestContext.Out.WriteLine(string.Format("{0} jump {1} {2} {3} | {4:F3} | {5:F3} | {6:F3}", mode, c.ball ? "ball" : "box", c.kg, c.v, jump.PeakAvatarSpeed, jump.AvatarMoved, jump.AvatarAirZ));
                }
            }
        }

        /// <summary>The rule of no feedback: an avatar walking into a resting crate gets no kick backwards, with option (a) and with the rule off.</summary>
        [Test, Explicit, Category("Spike79d")]
        public void Spike79d_D1_WalkingIntoACrateGivesNoKickBack()
        {
            float walk = Halcyon.Framework.AvatarBody.WalkSpeed(Middle79d.Hip, G79d);
            TestContext.Out.WriteLine("mode crate kg | avatar's most backward own velocity | crate moved | avatar walked");
            foreach (Push79d mode in new[] { Push79d.Today, Push79d.OptionA, Push79d.OptionAWithFeedback })
            {
                foreach (float kg in new[] { 10f, 32f, 300f })
                {
                    Recreate79d();
                    JoltPrim crate = AddPhysicalBox(new Vector3(102f, 128f, Ground + 0.3f), new Vector3(0.6f, 0.6f, 0.6f), OfDensity(kg / 0.216f));
                    JoltCharacter avatar = AddStanding79d(100f, 128f, Middle79d);
                    if (mode != Push79d.Today)
                    {
                        ContactPush79d push = UseContactPush79d(avatar);
                        push.NoFeedback = mode != Push79d.OptionAWithFeedback;
                    }
                    float crateStart = PositionOf(crate).X, avatarStart = Where(avatar).X;
                    avatar.Velocity = new Vector3(walk, 0f, 0f);
                    float back = 0f;
                    for (int i = 0; i < 200; i++)
                    {
                        Step79d(1);
                        Vector3 own = Vector3.Zero;
                        RunSync(scene => own = Get79d(s79dVForces, avatar));
                        back = Math.Min(back, own.X);
                    }
                    TestContext.Out.WriteLine(string.Format("{0} {1} | {2:F3} | {3:F2} | {4:F2}", mode, kg, back, PositionOf(crate).X - crateStart, Where(avatar).X - avatarStart));
                }
            }
        }

        /// <summary>A prim pressed into a standing avatar by a script's constant force, and a heavy ball rolling into it.</summary>
        [Test, Explicit, Category("Spike79d")]
        public void Spike79d_D1_PressedByAForceAndAHeavyBall()
        {
            TestContext.Out.WriteLine("mode body force N | avatar moved in 2 s | expected if pushed: (F - mu_k m_a g) / (m_p + m_a) t^2 / 2");
            foreach (Push79d mode in new[] { Push79d.Today, Push79d.OptionA, Push79d.OptionAMoving })
            {
                foreach (Body79d body in Bodies79d)
                {
                    foreach (float force in new[] { 300f, 600f, 1500f })
                    {
                        Recreate79d();
                        JoltCharacter avatar = AddStanding79d(100f, 128f, body);
                        if (mode != Push79d.Today) UseContactPush79d(avatar).InnerBodyMoves = Environment.GetEnvironmentVariable("SPIKE79D_INNERMOVES") == "1";
                        // "OptionAMoving" here: option (a) without the zeroing guard of a slow own velocity (MIN_FORCE_MAG_BEFORE_ZEROING_SQUARED, 0.079 m/s), which the test undoes after each move
                        if (mode == Push79d.OptionAMoving) UndoSlowZeroing79d(avatar);
                        JoltPrim box = AddPhysicalBox(new Vector3(100f - 0.2f - 0.25f - 0.01f, 128f, Ground + 0.25f), new Vector3(0.5f, 0.5f, 0.5f), Frictionless79d(80f));
                        Seconds79d(0.2f);
                        float start = Where(avatar).X;
                        box.AddForce(new Vector3(force, 0f, 0f), ForceType.ConstantGlobalLinearForce);
                        Seconds79d(2f);
                        float a = (force - Mu79dDynamic * body.Mass * G79d) / (box.Mass + body.Mass);
                        TestContext.Out.WriteLine(string.Format("{0} {1} {2} | {3:F3} | {4:F3} (grip {5:F0} N)", mode, body.Name, force, Where(avatar).X - start, a > 0f ? a * 2f : 0f, Mu79dStatic * body.Mass * G79d));
                    }
                }
            }

            TestContext.Out.WriteLine("mode | a 100 kg wooden ball of 0.6 m rolled in at 2 m/s: peak own dv, avatar moved, ball after");
            foreach (Push79d mode in new[] { Push79d.Today, Push79d.OptionA })
            {
                Recreate79d();
                JoltCharacter avatar = AddStanding79d(100f, 128f, Middle79d);
                if (mode == Push79d.OptionA) UseContactPush79d(avatar);
                float volume = (float)(Math.PI / 6.0 * 0.6 * 0.6 * 0.6);
                JoltPrim ball = AddPhysicalSphere(new Vector3(98f, 128f, Ground + 0.3f), 0.6f, OfDensity(100f / volume));
                Seconds79d(0.3f);
                RunSync(scene => scene.World.Bodies.SetLinearAndAngularVelocity(ball.Body, new System.Numerics.Vector3(2f, 0f, 0f), new System.Numerics.Vector3(0f, 2f / 0.3f, 0f)));
                float start = Where(avatar).X, peak = 0f;
                for (int i = 0; i < 200; i++)
                {
                    Step79d(1);
                    Vector3 own = Vector3.Zero;
                    RunSync(scene => own = Get79d(s79dVForces, avatar));
                    peak = Math.Max(peak, Horizontal79d(own));
                }
                TestContext.Out.WriteLine(string.Format("{0} | {1:F3} {2:F3} {3:F3}", mode, peak, Where(avatar).X - start, ball.BodyLinearVelocity.X));
            }
        }

        /// <summary>
        /// Undoes, after each move, the character's zeroing of an own velocity under 0.079 m/s (<c>DecayForces</c>): what the move's friction (mu_k g over the move) would have left is put back.
        /// </summary>
        private void UndoSlowZeroing79d(JoltCharacter avatar)
        {
            Vector3 before = Vector3.Zero;
            Action<JoltScene, uint> after = m79dAfterStep;
            m79dBeforeStep = (scene, frame) => { if (frame % 2 == 0) before = Get79d(s79dVForces, avatar); };
            m79dAfterStep = (scene, frame) =>
            {
                if (frame % 2 == 0 && avatar.CollidingGround && Get79d(s79dVForces, avatar) == Vector3.Zero && before != Vector3.Zero)
                {
                    Vector3 along = before.WithZ(0f);
                    float slow = Mu79dDynamic * G79d * 0.03f;
                    if (along.Length() > slow) Set79d(s79dVForces, avatar, along * (1f - slow / along.Length()));
                }
                after?.Invoke(scene, frame);
            };
        }

        /// <summary>The press of 600 N on the middle avatar, frame by frame: what the exchange does.</summary>
        [Test, Explicit, Category("Spike79d")]
        public void Spike79d_D1_PressTrace()
        {
            Recreate79d();
            JoltCharacter avatar = AddStanding79d(100f, 128f, Middle79d);
            ContactPush79d push = UseContactPush79d(avatar);
            push.Absolute = Environment.GetEnvironmentVariable("SPIKE79D_ABSOLUTE") == "1";
            JoltPrim box = AddPhysicalBox(new Vector3(100f - 0.2f - 0.25f - 0.01f, 128f, Ground + 0.25f), new Vector3(0.5f, 0.5f, 0.5f), Frictionless79d(80f));
            Seconds79d(0.2f);
            float force = float.Parse(Environment.GetEnvironmentVariable("SPIKE79D_FORCE") ?? "600", System.Globalization.CultureInfo.InvariantCulture);
            if (Environment.GetEnvironmentVariable("SPIKE79D_WOOD") == "1")
            {
                // a 50 kg box of wood's friction instead (density 400): the free acceleration of a pressed prim is then (F - mu m g) / m, not F / 10
                m_scene.RemovePrimSync(box);
                box = AddPhysicalBox(new Vector3(100f - 0.2f - 0.25f - 0.01f, 128f, Ground + 0.25f), new Vector3(0.5f, 0.5f, 0.5f), OfDensity(400f));
                Seconds79d(0.2f);
            }
            float start = Where(avatar).X;
            box.AddForce(new Vector3(force, 0f, 0f), ForceType.ConstantGlobalLinearForce);
            for (int i = 0; i < 133; i++)
            {
                int held = push.Held, pushed = push.Pushed;
                Step79d(1);
                Vector3 own = Vector3.Zero, bv = Vector3.Zero, bp = Vector3.Zero, ap = Vector3.Zero;
                RunSync(scene => { own = Get79d(s79dVForces, avatar); bv = box.BodyLinearVelocity; bp = box.Position; ap = avatar.Position; });
                TestContext.Out.WriteLine(string.Format("{0} own {1:F3} box v {2:F3} gap {3:F3} held+{4} pushed+{5} ground {6}", i, own.X, bv.X, ap.X - bp.X - 0.25f - 0.2f, push.Held - held, push.Pushed - pushed, avatar.CollidingGround));
            }
            TestContext.Out.WriteLine(string.Format("force {0} N: avatar moved {1:F3} m in 2 s, box {2:F3} m", force, Where(avatar).X - start, PositionOf(box).X - (100f - 0.46f)));
        }

        /// <summary>A 50 kg box dropped onto the head from 2 m, a little off the avatar's axis.</summary>
        [Test, Explicit, Category("Spike79d")]
        public void Spike79d_D1_ABoxDroppedOnTheHead()
        {
            TestContext.Out.WriteLine("mode offset | avatar moved sideways | avatar's lowest z less its standing z | box at the end (off the head?)");
            foreach (Push79d mode in new[] { Push79d.Today, Push79d.OptionA })
            {
                foreach (float offset in new[] { 0.04f, 0.15f })
                {
                    Recreate79d();
                    JoltCharacter avatar = AddStanding79d(100f, 128f, Middle79d);
                    if (mode == Push79d.OptionA) UseContactPush79d(avatar);
                    Vector3 start = Where(avatar);
                    JoltPrim box = AddPhysicalBox(new Vector3(100f + offset, 128f, Ground + AvatarHeight + 2f + 0.25f), new Vector3(0.5f, 0.5f, 0.5f), OfDensity(400f));
                    float lowest = 0f;
                    for (int i = 0; i < 200; i++)
                    {
                        Step79d(1);
                        lowest = Math.Min(lowest, Where(avatar).Z - start.Z);
                    }
                    Vector3 end = PositionOf(box);
                    TestContext.Out.WriteLine(string.Format("{0} {1} | {2:F3} | {3:F3} | {4:F2} {5:F2} {6:F2}", mode, offset, Horizontal79d(Where(avatar) - start), lowest, end.X - 100f, end.Y - 128f, end.Z - Ground));
                }
            }
        }
    }
}
