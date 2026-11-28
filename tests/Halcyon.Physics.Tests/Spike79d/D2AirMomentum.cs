using System;
using System.Collections.Generic;
using JoltPhysicsSharp;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Brief 79d part 1, spike D2: momentum in the air (items 3 and 4). Today's avatar against the candidate, which is put on the production avatar from the test: at every way into falling the
    /// avatar's whole velocity goes into its own velocity (<c>_vForces</c>, the upward part included, and <c>_vGravity</c>, the downward part), and the command is set to nothing, so that
    /// only gravity, the drag of ADR physics/0007 item 3 and, on landing, the foot's friction act on it. The path is compared with a point mass falling with the same drag, integrated finely.
    /// </summary>
    public partial class JoltPrimTests
    {
        /// <summary>The avatar's box in the air (llGetAgentSize's 0.45 x 0.6 x height, upright and unturned) as the face model sees it: the drag force at velocity u relative to still air.</summary>
        private static System.Numerics.Vector3 AvatarDrag79d(System.Numerics.Vector3 u, float z)
        {
            float hx = 0.45f / 2f, hy = 0.6f / 2f, hz = AvatarHeight / 2f;
            float rho = Atmosphere.AirDensity(z - (Ground - 10f));
            System.Numerics.Vector3 force = System.Numerics.Vector3.Zero;
            (System.Numerics.Vector3 n, float area)[] faces =
            {
                (System.Numerics.Vector3.UnitX, 4f * hy * hz), (-System.Numerics.Vector3.UnitX, 4f * hy * hz),
                (System.Numerics.Vector3.UnitY, 4f * hx * hz), (-System.Numerics.Vector3.UnitY, 4f * hx * hz),
                (System.Numerics.Vector3.UnitZ, 4f * hx * hy), (-System.Numerics.Vector3.UnitZ, 4f * hx * hy),
            };
            foreach (var f in faces)
            {
                float un = System.Numerics.Vector3.Dot(u, f.n);
                if (un > 0f) force -= 0.5f * rho * JoltPrim.AIR_CP * f.area * un * un * f.n;
                System.Numerics.Vector3 ut = u - un * f.n;
                force -= 0.5f * rho * JoltPrim.AIR_CF * f.area * ut.Length() * ut;
            }
            return force;
        }

        /// <summary>A point of the avatar's mass from p0 at v0, under gravity and the avatar's drag, at time t (1 ms steps); it stops at the ground.</summary>
        private static Vector3 Ballistic79d(Vector3 p0, Vector3 v0, float mass, float t)
        {
            System.Numerics.Vector3 p = PhysUtil.OmvVectorToJolt(p0), v = PhysUtil.OmvVectorToJolt(v0);
            const float dt = 0.001f;
            for (float s = 0f; s < t; s += dt)
            {
                System.Numerics.Vector3 a = new System.Numerics.Vector3(0f, 0f, -G79d) + AvatarDrag79d(v, p.Z) / mass;
                v += a * dt;
                p += v * dt;
                if (p.Z < Ground + StandingCentre) { p.Z = Ground + StandingCentre; break; }
            }
            return PhysUtil.JoltVectorToOmv(p);
        }

        /// <summary>The candidate: the avatar's whole velocity becomes its own, and the command goes (the rule a key held in the air keeps is in the ADR).</summary>
        private static void CarryMomentum79d(JoltCharacter avatar, Vector3 velocity)
        {
            Set79d(s79dVForces, avatar, new Vector3(velocity.X, velocity.Y, Math.Max(velocity.Z, 0f)));
            Set79d(s79dVGravity, avatar, new Vector3(0f, 0f, Math.Min(velocity.Z, 0f)));
            Set79d(s79dVTarget, avatar, Vector3.Zero);
        }

        [Test, Explicit, Category("Spike79d")]
        public void Spike79d_D2_FlightTurnedOffAtSpeed()
        {
            float fly = AvatarBody.FlySpeed, c = (float)Math.Cos(Math.PI / 4.0) * fly;
            var cases = new (string name, Vector3 v)[]
            {
                ("level", new Vector3(fly, 0f, 0f)), ("climb45", new Vector3(c, 0f, c)), ("dive45", new Vector3(c, 0f, -c)),
                ("up", new Vector3(0f, 0f, fly)), ("down", new Vector3(0f, 0f, -fly)),
            };
            TestContext.Out.WriteLine("mode case key | v at flight off | displacement at 0.5 s, 1 s, 2 s: measured (ballistic with drag) | landed at x | slid after landing (v_h^2 / 2 mu_k g)");
            foreach (bool candidate in new[] { false, true })
            {
                foreach (var k in cases)
                {
                    foreach (bool keyHeld in new[] { false, true })
                    {
                        Recreate79d();
                        JoltCharacter avatar = AddAvatar(new Vector3(60f, 128f, Ground + 40f), true, Middle79d.Mass, Middle79d.Hip);
                        avatar.Velocity = k.v;
                        Seconds79d(1.5f);
                        Vector3 v0 = Vector3.Zero, p0 = Vector3.Zero;
                        RunSync(scene =>
                        {
                            v0 = avatar.Velocity;
                            p0 = avatar.Position;
                            avatar.Flying = false;
                            // the viewer sends the walk along the heading for a forward key held as flight goes off, nothing otherwise
                            avatar.Velocity = keyHeld && (k.v.X != 0f) ? new Vector3(AvatarBody.WalkSpeed(Middle79d.Hip, G79d), 0f, 0f) : Vector3.Zero;
                            if (candidate) CarryMomentum79d(avatar, v0);
                        });

                        var at = new List<string>();
                        float t = 0f, landedX = float.NaN, landSpeed = 0f;
                        bool landed = false;
                        foreach (float mark in new[] { 0.5f, 1f, 2f })
                        {
                            while (t < mark - 1e-4f)
                            {
                                Step79d(1);
                                t += JoltScene.TIMESTEP_IN_SECONDS;
                                if (!landed && avatar.CollidingGround) { landed = true; landedX = Where(avatar).X - p0.X; landSpeed = Horizontal79d(avatar.Velocity); }
                            }
                            Vector3 d = Where(avatar) - p0, r = Ballistic79d(p0, v0, Middle79d.Mass, mark) - p0;
                            at.Add(string.Format("({0:F2},{1:F2}) ({2:F2},{3:F2})", d.X, d.Z, r.X, r.Z));
                        }
                        for (int i = 0; i < 600 && !landed; i++)
                        {
                            Step79d(1);
                            if (avatar.CollidingGround) { landed = true; landedX = Where(avatar).X - p0.X; landSpeed = Horizontal79d(avatar.Velocity); }
                        }
                        Seconds79d(4f);
                        float slid = Where(avatar).X - p0.X - landedX;
                        TestContext.Out.WriteLine(string.Format("{0} {1} {2} | {3:F2},{4:F2} | {5} | {6:F2} | {7:F2} ({8:F2}) end speed {9:F2}",
                            candidate ? "candidate" : "today", k.name, keyHeld ? "held" : "none", v0.X, v0.Z, string.Join("  ", at), landedX, slid,
                            landSpeed * landSpeed / (2f * Mu79dDynamic * G79d), avatar.Velocity.Length()));
                    }
                }
            }
        }

        /// <summary>Running off a 3 m ledge with the key held, with it let go at the edge, and walking off and letting go during the fall.</summary>
        [Test, Explicit, Category("Spike79d")]
        public void Spike79d_D2_OffALedge()
        {
            float walk = AvatarBody.WalkSpeed(Middle79d.Hip, G79d);
            TestContext.Out.WriteLine("mode case | speed at the edge | landed beyond the edge (ballistic v sqrt(2 h / g)) | stopped beyond the edge");
            foreach (bool candidate in new[] { false, true })
            {
                foreach (string kase in new[] { "run-held", "run-let-go-at-edge", "walk-let-go-in-fall" })
                {
                    Recreate79d();
                    AddBox(new Vector3(110f, 128f, Ground + 1.5f), new Vector3(20f, 20f, 3f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
                    JoltCharacter avatar = AddStanding79d(117f, 128f, Middle79d, Ground + 3f);
                    avatar.SetAlwaysRun = kase.StartsWith("run");
                    avatar.Velocity = new Vector3(walk, 0f, 0f);
                    float edgeSpeed = 0f, landedX = float.NaN;
                    bool off = false, landed = false;
                    float offTime = 0f;
                    for (int i = 0; i < 800; i++)
                    {
                        Step79d(1);
                        Vector3 p = Where(avatar);
                        if (!off && !avatar.CollidingGround && p.X > 120f)
                        {
                            off = true;
                            Vector3 v = avatar.Velocity;
                            edgeSpeed = Horizontal79d(v);
                            RunSync(scene =>
                            {
                                if (kase == "run-let-go-at-edge") avatar.Velocity = Vector3.Zero;
                                if (candidate) CarryMomentum79d(avatar, v);
                            });
                        }
                        if (off) offTime += JoltScene.TIMESTEP_IN_SECONDS;
                        if (off && kase == "walk-let-go-in-fall" && Math.Abs(offTime - 0.3f) < 0.008f) avatar.Velocity = Vector3.Zero;
                        if (off && !landed && avatar.CollidingGround && p.Z < Ground + 1f) { landed = true; landedX = p.X - 120f; }
                        if (landed && kase == "run-held" && p.X > 130f) break;
                    }
                    if (kase == "run-held") avatar.Velocity = Vector3.Zero;
                    Seconds79d(3f);
                    TestContext.Out.WriteLine(string.Format("{0} {1} | {2:F2} | {3:F2} ({4:F2}) | {5:F2}", candidate ? "candidate" : "today", kase, edgeSpeed, landedX,
                        edgeSpeed * Math.Sqrt(2.0 * 3.0 / G79d), Where(avatar).X - 120f));
                }
            }
        }

        // ---- the box stacks of the seed world: region A (140, 106) five 1 m boxes of wood one on the other; the walk field (B 199, 127) four 0.8 m crates of wood ----

        private List<JoltPrim> AddStack79d(float x, float y, float size, int count)
        {
            var boxes = new List<JoltPrim>();
            for (int i = 0; i < count; i++) boxes.Add(AddPhysicalBox(new Vector3(x, y, Ground + size / 2f + size * i), new Vector3(size, size, size), Material.WOOD));
            Seconds79d(2f);
            return boxes;
        }

        /// <summary>
        /// The airborne shove's candidate (item 4), put on today's shove from the test: at the first move in which the avatar's controller meets a box while not on the ground, the box is given the rest of
        /// min(m_p, m_a) times the avatar's speed into it (the shove still brings a prim no faster than the avatar, and the avatar has only its momentum to give), less what today's shove gave (mu_s m g dt).
        /// </summary>
        private void AirborneShove79d(JoltCharacter avatar)
        {
            bool done = false;
            RunSync(scene =>
            {
                CharacterVirtual controller = (CharacterVirtual)s79dCharacter.GetValue(avatar);
                CharacterVirtual.ContactAddedPersistedHandler handler = (CharacterVirtual character, in CharacterContact contact, ref CharacterContactSettings settings) =>
                {
                    if (done || contact.MotionTypeB != MotionType.Dynamic || avatar.CollidingGround) return;
                    JoltPrim prim = scene.ActorForBody(contact.BodyB) as JoltPrim;
                    if (prim == null) return;
                    done = true;
                    Vector3 v = avatar.Velocity;
                    float speed = Horizontal79d(v);
                    if (speed < 0.1f) return;
                    Vector3 dir = new Vector3(v.X, v.Y, 0f) / speed;
                    float j = Math.Min(prim.Mass, avatar.Mass) * speed - Mu79dStatic * avatar.Mass * G79d * 0.03f;
                    if (j > 0f) prim.AddForce(dir * j, ForceType.GlobalLinearImpulse);
                };
                controller.OnContactAdded += handler;
            });
        }

        [Test, Explicit, Category("Spike79d")]
        public void Spike79d_D2_IntoTheBoxStacks()
        {
            float walk = AvatarBody.WalkSpeed(Middle79d.Hip, G79d);
            TestContext.Out.WriteLine("stack mode approach | each box moved (m) and dropped (m) | boxes that fell");
            foreach ((string name, float size, int count) stack in new[] { ("A 5 x 1 m", 1f, 5), ("B 4 x 0.8 m", 0.8f, 4) })
            {
                foreach (bool candidate in new[] { false, true })
                {
                    foreach (string approach in new[] { "walk", "run", "fly" })
                    {
                        Recreate79d();
                        List<JoltPrim> boxes = AddStack79d(128f, 128f, stack.size, stack.count);
                        var starts = new List<Vector3>();
                        foreach (JoltPrim b in boxes) starts.Add(PositionOf(b));
                        JoltCharacter avatar = approach == "fly"
                            ? AddAvatar(new Vector3(118f, 128f, Ground + 1.4f), true, Middle79d.Mass, Middle79d.Hip)
                            : AddStanding79d(124f, 128f, Middle79d);
                        if (candidate) AirborneShove79d(avatar);
                        avatar.SetAlwaysRun = approach == "run";
                        avatar.Velocity = new Vector3(approach == "fly" ? AvatarBody.FlySpeed : walk, 0f, 0f);
                        Seconds79d(2.5f);
                        avatar.Velocity = Vector3.Zero;
                        Seconds79d(4f);
                        var moved = new List<string>();
                        int fell = 0;
                        for (int i = 0; i < boxes.Count; i++)
                        {
                            Vector3 d = PositionOf(boxes[i]) - starts[i];
                            moved.Add(string.Format("{0:F2}/{1:F2}", Horizontal79d(d), -d.Z));
                            if (-d.Z > stack.size / 2f) fell++;
                        }
                        TestContext.Out.WriteLine(string.Format("{0} (each {1:F0} kg) {2} {3} | {4} | {5}", stack.name, boxes[0].Mass, candidate ? "candidate" : "today", approach, string.Join(" ", moved), fell));
                    }
                }
            }
        }
    }
}
