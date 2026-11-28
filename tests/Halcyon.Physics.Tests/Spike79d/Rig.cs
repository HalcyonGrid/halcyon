using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using JoltPhysicsSharp;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Brief 79d part 1: the shared rig of the spikes D1 to D6 (category Spike79d, all [Explicit]). No production code changes: a candidate
    /// rule is put on the production <see cref="JoltCharacter"/> from the test only, through the physics system's contact callbacks (a second
    /// subscriber runs after the scene's own) and through the character's private fields between frames. Each spike prints its numbers.
    /// </summary>
    public partial class JoltPrimTests
    {
        // ---- the three bodies of the brief: the lightest, the middle and the heaviest sliders (ADR physics/0007 item 7: 22.7, 67.8 and 166.3 kg; the brief's middle case is 70 kg) ----

        private struct Body79d
        {
            public string Name;
            public float Mass;
            public float Hip;
        }

        private static readonly Body79d Light79d = new Body79d { Name = "light", Mass = 22.7f, Hip = 0.6076f };
        private static readonly Body79d Middle79d = new Body79d { Name = "middle", Mass = 70f, Hip = 1.006f };
        private static readonly Body79d Heavy79d = new Body79d { Name = "heavy", Mass = 166.3f, Hip = 1.404f };
        private static readonly Body79d[] Bodies79d = { Light79d, Middle79d, Heavy79d };

        private const float G79d = 9.8f;
        private const float Mu79dStatic = 0.7f, Mu79dDynamic = 0.6f;     // Material.AVATAR_SHOES

        private static readonly FieldInfo s79dCharacter = typeof(JoltCharacter).GetField("_character", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo s79dVForces = typeof(JoltCharacter).GetField("_vForces", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo s79dVGravity = typeof(JoltCharacter).GetField("_vGravity", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo s79dVTarget = typeof(JoltCharacter).GetField("_vTarget", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo s79dFlying = typeof(JoltCharacter).GetField("_flying", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo s79dLastSync = typeof(JoltCharacter).GetField("_lastSync", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo s79dCollidingGround = typeof(JoltCharacter).GetField("_collidingGround", BindingFlags.NonPublic | BindingFlags.Instance);

        private static Vector3 Get79d(FieldInfo field, JoltCharacter avatar) { return (Vector3)field.GetValue(avatar); }
        private static void Set79d(FieldInfo field, JoltCharacter avatar, Vector3 value) { field.SetValue(avatar, value); }

        /// <summary>Called on the simulation thread after every physics step of <see cref="Step79d"/>, with the frame number of the step just simulated.</summary>
        private Action<JoltScene, uint> m79dAfterStep;

        /// <summary>Called on the simulation thread before every step of <see cref="Step79d"/>, with the frame number about to be simulated (the avatars move in it when it is even).</summary>
        private Action<JoltScene, uint> m79dBeforeStep;

        /// <summary>Steps the scene frame by frame, with the spike's hooks around each step.</summary>
        private void Step79d(int frames)
        {
            RunSync(scene =>
            {
                for (int i = 0; i < frames; i++)
                {
                    uint frame = m_frame++;
                    m79dBeforeStep?.Invoke(scene, frame);
                    Interlocked.Add(ref m_clock, JoltScene.TIMESTEP);
                    scene.Simulate(JoltScene.TIMESTEP_IN_SECONDS, JoltScene.TIMESTEP, frame, false);
                    m79dAfterStep?.Invoke(scene, frame);
                }
            });
        }

        private void Seconds79d(float seconds)
        {
            Step79d((int)Math.Ceiling(seconds / JoltScene.TIMESTEP_IN_SECONDS));
        }

        private JoltCharacter AddStanding79d(float x, float y, Body79d body, float groundZ = Ground)
        {
            JoltCharacter avatar = AddAvatar(new Vector3(x, y, groundZ + StandingCentre + 0.3f), false, body.Mass, body.Hip);
            Seconds79d(1.5f);
            return avatar;
        }

        private static Material Frictionless79d(float density, float restitution = 0.5f)
        {
            return new Material(0f, 0f, restitution, density);
        }

        // ---- D1 option (a): the contact callback gives the avatar the two-body impulse and corrects the prim ----

        /// <summary>What the callback saw of one prim pressing on one avatar's inner body in one step.</summary>
        private struct Hit79d
        {
            public JoltCharacter Avatar;
            public JoltPrim Prim;
            /// <summary>The contact normal, from the prim into the avatar.</summary>
            public System.Numerics.Vector3 Normal;
            /// <summary>The prim's speed along the normal before the step (its velocity less the step's gravity, at the touching point).</summary>
            public float PrimSpeed;
            /// <summary>The avatar's speed along the normal (its velocity, with the impulses not yet moved with).</summary>
            public float AvatarSpeed;
        }

        private sealed class ContactPush79d
        {
            public bool Enabled = true;

            /// <summary>The rule of no feedback: a contact the avatar's own move caused gets no reaction (brief 79d D1). Off only to show what it prevents.</summary>
            public bool NoFeedback = true;

            /// <summary>
            /// The inner body moves with the avatar's velocity during the step (a kinematic body's velocity, the placement at each move correcting any drift), and a touch the avatar's own move drives
            /// into a prim is a sensor contact (no response: the shove is KickOrRideOnPrim's alone). Without it the inner body stands still between the avatar's moves, a prim carried along with the avatar
            /// overlaps it, and the controller's penetration recovery moves the avatar out of the prim with no momentum exchanged.
            /// </summary>
            public bool InnerBodyMoves;

            /// <summary>The avatar's speed in the exchange is its reported velocity and the pending impulses (see <see cref="OwnVelocity79d"/>).</summary>
            public bool UseReportedVelocity;

            /// <summary>The prim's speed along n is set to its speed before the step less J / m_p (the first form), which also takes away the friction the solver gave it on the ground in the step.</summary>
            public bool Absolute;

            /// <summary>A press is reduced by the prim's own friction on the ground (see <see cref="AfterStep79d"/>).</summary>
            public bool PrimFriction = true;

            /// <summary>The avatars whose inner bodies the rig watches, by inner body id.</summary>
            public readonly Dictionary<uint, JoltCharacter> Avatars = new Dictionary<uint, JoltCharacter>();

            /// <summary>Impulse velocity given since each avatar last moved: its next move has not carried it yet.</summary>
            public readonly Dictionary<JoltCharacter, Vector3> Pending = new Dictionary<JoltCharacter, Vector3>();

            public readonly ConcurrentQueue<Hit79d> Hits = new ConcurrentQueue<Hit79d>();

            /// <summary>Every exchange made, for the spike's report.</summary>
            public readonly List<string> Log = new List<string>();
            public int Held, Pushed, Corrected;
            public float LargestDv;

            public JoltScene Scene;

            /// <summary>The scene's own map of body user data to actors, read as its contact callbacks read it.</summary>
            public Dictionary<ulong, PhysicsActor> Owners;
        }

        private static readonly FieldInfo s79dBodyOwners = typeof(JoltScene).GetField("_bodyOwners", BindingFlags.NonPublic | BindingFlags.Instance);

        private ContactPush79d m79dPush;

        /// <summary>Puts option (a) on the scene for the given avatars.</summary>
        private ContactPush79d UseContactPush79d(params JoltCharacter[] avatars)
        {
            ContactPush79d push = new ContactPush79d { Scene = m_scene, Owners = (Dictionary<ulong, PhysicsActor>)s79dBodyOwners.GetValue(m_scene) };
            foreach (JoltCharacter a in avatars) push.Avatars[a.InnerBody.ID] = a;
            m79dPush = push;

            RunSync(scene =>
            {
                scene.World.System.OnContactAdded += OnContact79d;
                scene.World.System.OnContactPersisted += OnContact79d;
            });

            m79dAfterStep = (scene, frame) => AfterStep79d(scene, frame);
            m79dBeforeStep = (scene, frame) =>
            {
                if (!push.InnerBodyMoves) return;
                foreach (JoltCharacter a in push.Avatars.Values)
                {
                    if (a.Disposed) continue;
                    scene.World.Bodies.SetLinearVelocity(a.InnerBody, PhysUtil.OmvVectorToJolt(OwnVelocity79d(a, push)));
                }
            };
            return push;
        }

        /// <summary>
        /// The velocity the avatar will move at: its own (pushed) velocity, the fall and the command (the run doubles it; the walk's ramp is left out), which the impulses given since it last moved are
        /// already in (AddForceSync adds them to <c>_vForces</c>). Not the reported velocity: that carries what the move achieved beyond the command, and a prim pressed into the controller is
        /// pushed out of it by Jolt's penetration recovery, which reads as speed the avatar has, so the prim would give it less than the exchange and push it along for nothing.
        /// When <see cref="ContactPush79d.UseReportedVelocity"/> is set, the reported velocity and the pending impulses instead (the first form the spike tried).
        /// </summary>
        private static Vector3 OwnVelocity79d(JoltCharacter avatar, ContactPush79d push)
        {
            if (push.UseReportedVelocity)
            {
                Vector3 pending;
                lock (push.Pending) push.Pending.TryGetValue(avatar, out pending);
                return avatar.Velocity + pending;
            }

            Vector3 target = Get79d(s79dVTarget, avatar);
            if (avatar.SetAlwaysRun && !avatar.Flying) target *= 2f;
            return Get79d(s79dVForces, avatar) + Get79d(s79dVGravity, avatar) + target;
        }

        private void OnContact79d(PhysicsSystem system, in JoltPhysicsSharp.Body body1, in JoltPhysicsSharp.Body body2, in ContactManifold manifold, ref ContactSettings settings)
        {
            ContactPush79d push = m79dPush;
            if (push == null || !push.Enabled) return;

            JoltCharacter avatar;
            bool avatarIs2;
            if (push.Avatars.TryGetValue(body2.ID.ID, out avatar)) avatarIs2 = true;
            else if (push.Avatars.TryGetValue(body1.ID.ID, out avatar)) avatarIs2 = false;
            else return;

            JoltPhysicsSharp.Body primBody = avatarIs2 ? body1 : body2;
            if (primBody.MotionType != MotionType.Dynamic) return;
            // Not the scene's ActorForBody: it asks Jolt's locking body interface, which deadlocks inside a contact callback.
            push.Owners.TryGetValue(primBody.GetUserData(), out PhysicsActor owner);
            JoltPrim prim = owner as JoltPrim;
            if (prim == null || manifold.PointCount == 0) return;

            // Jolt's normal points from body 1 into body 2: from the prim into the avatar when the avatar is body 2.
            System.Numerics.Vector3 n = avatarIs2 ? manifold.WorldSpaceNormal : -manifold.WorldSpaceNormal;

            System.Numerics.Vector3 p = System.Numerics.Vector3.Zero;
            for (uint i = 0; i < manifold.PointCount; i++) p += avatarIs2 ? manifold.GetWorldSpaceContactPointOn1(i) : manifold.GetWorldSpaceContactPointOn2(i);
            p /= manifold.PointCount;

            // The callback runs after Jolt has added the step's gravity (ADR physics/0007 S3's trap): it is taken out.
            System.Numerics.Vector3 vp = primBody.GetPointVelocity(p) - system.Gravity * JoltScene.TIMESTEP_IN_SECONDS * prim.GravityFactor;

            Vector3 va = OwnVelocity79d(avatar, push);

            float primSpeed = System.Numerics.Vector3.Dot(vp, n), avatarSpeed = System.Numerics.Vector3.Dot(PhysUtil.OmvVectorToJolt(va), n);
            if (push.InnerBodyMoves && avatarSpeed < 0f && primSpeed <= -avatarSpeed) settings.IsSensor = true;     // the avatar's own move into the prim

            push.Hits.Enqueue(new Hit79d
            {
                Avatar = avatar,
                Prim = prim,
                Normal = n,
                PrimSpeed = System.Numerics.Vector3.Dot(vp, n),
                AvatarSpeed = System.Numerics.Vector3.Dot(PhysUtil.OmvVectorToJolt(va), n),
            });
        }

        /// <summary>
        /// After the step: one exchange per avatar and prim (the strongest touch of the step), by option (a)'s rule.
        /// - The closing speed the prim brings, delta = (prim's speed along n) - max(avatar's speed along n, 0): the avatar's own move into the prim adds nothing (no feedback).
        /// - A touch from above or below (the normal steeper than the walkable slope, |n.z| at least cos 65 degrees) of an avatar on the ground goes into what it stands on: the avatar is not moved, and the
        ///   prim keeps the solver's result (it bounced off the avatar as off the ground).
        /// - On the ground, the avatar holds while the impulse an anchored avatar takes, (1 + e) m_p delta along the ground, is within its grip over the step, mu_s m_a g dt. The prim keeps the solver's result.
        /// - Otherwise the two-body impulse J = (1 + e) m_p m_a delta / (m_p + m_a) goes to the avatar (on the ground its horizontal part; in the air all of it) through AddForceSync (the 500 m/s bound), and the
        ///   prim's speed along n is set to the finite-mass result, its speed less J / m_p (also when J is 0: the solver stopped it on an inner body that does not move during the step), but no faster
        ///   than the avatar's own speed along n after the impulse.
        /// e is the pair's restitution above Jolt's 1 m/s threshold for restitution, else 0, as Jolt itself does.
        /// </summary>
        private void AfterStep79d(JoltScene scene, uint frame)
        {
            ContactPush79d push = m79dPush;
            if (push == null) return;

            // The avatars moved in an even frame: what was pending is in their velocity now.
            if (frame % 2 == 0) lock (push.Pending) push.Pending.Clear();

            Dictionary<(JoltCharacter, JoltPrim), Hit79d> strongest = new Dictionary<(JoltCharacter, JoltPrim), Hit79d>();
            while (push.Hits.TryDequeue(out Hit79d hit))
            {
                (JoltCharacter, JoltPrim) key = (hit.Avatar, hit.Prim);
                if (!strongest.TryGetValue(key, out Hit79d best) || hit.PrimSpeed - hit.AvatarSpeed > best.PrimSpeed - best.AvatarSpeed) strongest[key] = hit;
            }

            if (!push.Enabled) return;

            float cosSlope = (float)Math.Cos(65.0 * Math.PI / 180.0);
            foreach (Hit79d hit in strongest.Values)
            {
                JoltCharacter avatar = hit.Avatar;
                JoltPrim prim = hit.Prim;
                if (avatar.Disposed || prim.Disposed) continue;

                float delta = push.NoFeedback ? hit.PrimSpeed - Math.Max(hit.AvatarSpeed, 0f) : hit.PrimSpeed - hit.AvatarSpeed;
                bool onGround = avatar.CollidingGround && !avatar.Flying;
                System.Numerics.Vector3 n = hit.Normal;

                if (onGround && Math.Abs(n.Z) >= cosSlope) continue;     // from above or below: into the ground

                float mp = prim.Mass, ma = avatar.Mass;
                Material primMaterial = prim.JoltProperties.MaterialImpl ?? Material.WOOD;

                // A press (under Jolt's 1 m/s restitution threshold): the prim's speed in the callback has the step's forces in it but not its own friction on what it rests on, which the solver applies
                // after; that much of the press never reaches the avatar. Taken out with the prim's pair against the terrain (static while the avatar is still, sliding once it moves), for a prim on the ground.
                if (push.PrimFriction && delta > 0f && delta < 1f && prim.Position.Z - prim.WorldExtents.Z < Ground + 0.05f)
                {
                    bool still = Get79d(s79dVForces, avatar).WithZ(0f).Length() < 0.05f;
                    float mu = still ? Material.CombineStaticFriction(primMaterial, Material.GROUND) : Material.CombineDynamicFriction(primMaterial, Material.GROUND);
                    delta = Math.Max(delta - mu * G79d * JoltScene.TIMESTEP_IN_SECONDS, 0f);
                }
                float e = delta >= 1f ? Material.CombineRestitution(primMaterial, Material.AVATAR_SHOES) : 0f;
                float j = delta > 0f ? (1f + e) * mp * ma * delta / (mp + ma) : 0f;

                System.Numerics.Vector3 dir = onGround ? new System.Numerics.Vector3(n.X, n.Y, 0f) : n;
                float along = dir.Length();

                if (onGround)
                {
                    Vector3 own = Get79d(s79dVForces, avatar).WithZ(0f);
                    float anchored = (1f + e) * mp * Math.Max(delta, 0f) * along;
                    if (own.Length() < 0.05f && anchored <= Mu79dStatic * ma * G79d * JoltScene.TIMESTEP_IN_SECONDS)
                    {
                        if (delta > 0f) push.Held++;
                        continue;
                    }
                }

                if (j > 0f)
                {
                    System.Numerics.Vector3 impulse = dir * j;
                    avatar.AddForceSync(PhysUtil.JoltVectorToOmv(impulse), Vector3.Zero, ForceType.GlobalLinearImpulse);
                    Vector3 dv = PhysUtil.JoltVectorToOmv(impulse / ma);
                    lock (push.Pending)
                    {
                        push.Pending.TryGetValue(avatar, out Vector3 before);
                        push.Pending[avatar] = before + dv;
                    }
                    push.Pushed++;
                    push.LargestDv = Math.Max(push.LargestDv, dv.Length());
                    if (push.Log.Count < 40) push.Log.Add(string.Format("frame {0}: m_p {1:F1} delta {2:F3} e {3:F3} J {4:F2} -> dv {5:F4}", frame, mp, delta, e, j, dv.Length()));
                }

                // The prim's speed along n: the finite-mass result, and never faster into the avatar than the avatar now moves away (the inner body stands still until the avatar's next move, so a
                // prim given more would overlap it and be pushed out sideways, or push the avatar by the controller's penetration recovery, for nothing).
                System.Numerics.Vector3 v = scene.World.Bodies.GetLinearVelocity(prim.Body);
                float avatarAfter = hit.AvatarSpeed + (j / ma) * System.Numerics.Vector3.Dot(dir, n);
                float now = System.Numerics.Vector3.Dot(v, n);
                // Additive: the solver met an inner body standing still and gave the prim (1 + e_wall) u_p back (e_wall Jolt's own, the pair's above 1 m/s); what it did besides (the prim's friction on
                // the ground acts along the same line) is kept, and only the difference from the finite-mass exchange is put back.
                float up = Math.Max(hit.PrimSpeed, 0f);
                float wall = (1f + (up >= 1f ? Material.CombineRestitution(primMaterial, Material.AVATAR_SHOES) : 0f)) * up;
                float wanted = push.Absolute ? hit.PrimSpeed - j / mp : now + wall - j / mp;
                wanted = Math.Min(wanted, Math.Max(avatarAfter, 0f));
                if (wanted > now)
                {
                    scene.World.Bodies.SetLinearVelocity(prim.Body, v + (wanted - now) * n);
                    push.Corrected++;
                }
            }
        }

        // ---- option (c): Jolt's own CharacterVirtual handling, prims allowed to push the controller ----

        /// <summary>Lets Jolt's controller be pushed by dynamic bodies (CanPushCharacter) and push them (CanReceiveImpulses): the class's own handler, which runs first, turns both off.</summary>
        private void UseJoltsOwnPush79d(JoltCharacter avatar, float controllerMass)
        {
            RunSync(scene =>
            {
                CharacterVirtual controller = (CharacterVirtual)s79dCharacter.GetValue(avatar);
                controller.Mass = controllerMass;
                CharacterVirtual.ContactAddedPersistedHandler handler = (CharacterVirtual character, in CharacterContact contact, ref CharacterContactSettings settings) =>
                {
                    if (contact.MotionTypeB != MotionType.Dynamic) return;
                    settings.CanPushCharacter = true;
                };
                controller.OnContactAdded += handler;
                controller.OnContactPersisted += handler;
            });
        }

        private static float Horizontal79d(Vector3 v) { return (float)Math.Sqrt(v.X * v.X + v.Y * v.Y); }
    }
}
