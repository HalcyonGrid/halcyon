using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Xml;
using Halcyon.Framework;
using Halcyon.Physics;
using Halcyon.Physics.Manager;
using Halcyon.Region.CoreModules.World.Land;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Brief 113 session 3 (ADR physics/0009 sections 1, 5 and 6): the climb in the presence. A real <see cref="ScenePresence"/> and the real character in a real scene, driven by <c>HandleAgentUpdate</c> with the
    /// physics stepped at its own 15 ms step on clocks the test keeps (the character's and the presence's timed animations). The presence asks the character for a climb on the jump key's edge when it may
    /// (a root agent that is not a bot, not held by a script, not flying or sitting, with land it may enter under the climb and clear of a region's edge), plays the jump's animation while it lasts and the landing
    /// (the ending is one constant, ScenePresence.CLIMB_ENDING_ANIMATION) on arrival, and every refusal is brief 112's jump, bit for bit: the avatar's rise is half the hip height, the character was never asked (no probe was made).
    /// </summary>
    [TestFixture]
    [NonParallelizable]   // the region gravity of the physics is one setting for the process
    public class AvatarClimbTests
    {
        private const long TicksPerStep = JoltScene.TIMESTEP * TimeSpan.TicksPerMillisecond;
        private const float RegionX = 1000f;

        /// <summary>The face of the test ledges: the avatar's surface (r = 0.2) at x = 128.2 is 0.05 m from it.</summary>
        private const float FaceX = 128.25f;

        /// <summary>The distance, along the heading, from the avatar's axis to the destination's: the face's (0.25), the capsule's radius, the controller's padding and the gap of 0.05 m.</summary>
        private const float Over = 0.25f + 0.2f + 0.015f + 0.05f;

        private Scene m_scene;
        private Parcels m_parcels;
        private MockClientAPI m_client;
        private ScenePresence m_presence;
        private UUID m_owner = UUID.Random();
        private long m_clock = 1000000;
        private long m_animationClock = 5000000000L;
        private uint m_frame = 1;
        private float m_ground;
        private readonly List<string> m_addedAnimations = new List<string>();

        /// <summary>One parcel per rectangle of the region, as a test sets them out; the rest of the region has none (the avatar may go anywhere).</summary>
        private sealed class Parcels : NoParcelsLandChannel
        {
            public Func<float, float, ILandObject> At = (x, y) => null;
            public override ILandObject GetLandObject(float x, float y) { return At(x, y); }
            public override float GetBanHeight(bool isBanned) { return 5000f; }
        }

        /// <summary>The viewer's built-in animations are read from data/avataranimations.xml in the working directory, which a test run does not have: the table is put there from the repository's file and taken out again.</summary>
        private void LoadAnimationTable([CallerFilePath] string thisFile = "")
        {
            XmlDocument doc = new XmlDocument();
            using (XmlTextReader reader = new XmlTextReader(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile), "..", "..", "bin", "data", "avataranimations.xml"))))
                doc.Load(reader);
            foreach (XmlNode node in doc.DocumentElement.ChildNodes)
            {
                if (node.Attributes?["name"] == null)
                    continue;
                string name = node.Attributes["name"].Value;
                UUID id = new UUID(node.InnerText);
                if (AnimationSet.Animations.AnimsUUID.TryAdd(name, id))
                {
                    m_addedAnimations.Add(name);
                    AnimationSet.Animations.AnimsNames.TryAdd(id, name);
                    string state = node.Attributes["state"]?.Value;
                    if (!string.IsNullOrEmpty(state))
                        AnimationSet.Animations.AnimStateNames.TryAdd(id, state);
                }
            }
        }

        [SetUp]
        public void SetUp()
        {
            LoadAnimationTable();
            m_scene = SceneHelper.CreateFullScene(19163, 1000, 1000);
            m_parcels = new Parcels();
            m_scene.LandChannel = m_parcels;
            m_scene.Permissions.OnBypassPermissions += () => false;   // the test scene bypasses every permission; a ban and an access list count
            FlattenTheTerrain();
            ((JoltScene)m_scene.PhysicsScene).CharacterClock = () => (ulong)Interlocked.Read(ref m_clock);
            ((JoltScene)m_scene.PhysicsScene).WallClock = () => new DateTime(2026, 1, 1).AddMilliseconds(Interlocked.Read(ref m_clock));   // the collision events of a prim are batched on the wall clock
            m_client = new MockClientAPI { AgentId = UUID.Random(), Scene = m_scene };
            m_presence = new ScenePresence(m_scene, 256f, m_client) { UUID = m_client.AgentId, IsChildAgent = false };
            m_presence.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
            m_presence.AnimationClock = () => Interlocked.Read(ref m_animationClock);
            m_ground = (float)m_scene.Heightmap[128, 128];
            m_presence.AbsolutePosition = new Vector3(128f, 128f, m_ground + 1.5f);
            m_presence.AddToPhysicalScene(false);
        }

        /// <summary>The test region's own terrain is a hill; the ledges are measured from a level ground, so it is made one (25 m) for the region and for the physics.</summary>
        private void FlattenTheTerrain()
        {
            const int size = 256;
            double[,] map = new double[size, size];
            float[] heights = new float[size * size];
            for (int x = 0; x < size; x++)
            {
                for (int y = 0; y < size; y++)
                {
                    map[x, y] = 25.0;
                    heights[y * size + x] = 25f;
                }
            }

            m_scene.Heightmap = new TerrainChannel(map);
            m_scene.PhysicsScene.TerrainChannel = m_scene.Heightmap;
            ((JoltScene)m_scene.PhysicsScene).SetTerrain(heights, 2);
        }

        [TearDown]
        public void TearDown()
        {
            Halcyon.Physics.Settings.Instance.Gravity = -9.8f;
            SceneHelper.TearDownScene(m_scene);
            foreach (string name in m_addedAnimations)
            {
                if (AnimationSet.Animations.AnimsUUID.Remove(name, out UUID id))
                {
                    AnimationSet.Animations.AnimsNames.Remove(id);
                    AnimationSet.Animations.AnimStateNames.Remove(id);
                }
            }

            m_addedAnimations.Clear();
        }

        private JoltScene Physics { get { return (JoltScene)m_scene.PhysicsScene; } }

        private JoltCharacter Character { get { return m_presence.PhysicsActor; } }

        private float Hip { get { return m_presence.AvatarHipHeight; } }

        /// <summary>One physics step, then the presence's reading of its movement animation (what a collision or a key change makes it do in the running region).</summary>
        private void Step(int frames = 1)
        {
            for (int i = 0; i < frames; i++)
            {
                using (ManualResetEventSlim done = new ManualResetEventSlim())
                {
                    Physics.QueueCommand(new Halcyon.Physics.Commands.GenericSyncCmd(scene =>
                    {
                        Interlocked.Add(ref m_clock, JoltScene.TIMESTEP);
                        Interlocked.Add(ref m_animationClock, TicksPerStep);
                        scene.Simulate(JoltScene.TIMESTEP_IN_SECONDS, JoltScene.TIMESTEP, m_frame++, false);
                        done.Set();
                    }));
                    Assert.That(done.Wait(30000), Is.True, "the physics step did not run");
                }

                if (m_presence.PhysicsActor != null)
                {
                    m_presence.UpdateMovement();
                    m_presence.UpdateMovementAnimations();
                }
            }
        }

        private static Quaternion Facing(float yawDegrees)
        {
            double y = yawDegrees * Math.PI / 180.0;
            Vector3 at = new Vector3((float)Math.Cos(y), (float)Math.Sin(y), 0f);
            Vector3 left = new Vector3((float)-Math.Sin(y), (float)Math.Cos(y), 0f);
            return Util.Axes2Rot(at, left, Vector3.Cross(at, left));
        }

        private void Update(AgentManager.ControlFlags flags, float yawDegrees = 0f)
        {
            Quaternion rotation = Facing(yawDegrees);
            m_presence.HandleAgentUpdate(m_client, new AgentUpdateArgs
            {
                AgentID = m_client.AgentId,
                BodyRotation = rotation,
                HeadRotation = rotation,
                ControlFlags = (uint)flags,
                Far = 64f,
                CameraAtAxis = Vector3.UnitX * rotation,
                CameraLeftAxis = Vector3.UnitY * rotation,
                CameraUpAxis = Vector3.UnitZ * rotation,
            });
            m_presence.UpdateMovement();
        }

        private const AgentManager.ControlFlags JumpKey = AgentManager.ControlFlags.AGENT_CONTROL_UP_POS;

        /// <summary>A static box (a ledge, a wall, a slab): <paramref name="x"/> and <paramref name="y"/> the centre, <paramref name="bottom"/> and <paramref name="height"/> from the ground.</summary>
        private SceneObjectGroup Box(float x, float y, float bottom, float depth, float width, float height, string name = "box", float yawDegrees = 0f)
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.Scale = new Vector3(depth, width, height);
            SceneObjectPart root = new SceneObjectPart(m_owner, shape, new Vector3(x, y, m_ground + bottom + height / 2f), Facing(yawDegrees), Vector3.Zero, false);
            root.Name = name;
            root.OwnerID = m_owner;
            SceneObjectGroup group = new SceneObjectGroup(root);
            m_scene.AddNewSceneObject(group, false);
            return group;
        }

        /// <summary>A ledge 2 m wide and deep whose top is <paramref name="top"/> above the ground and whose face is at <paramref name="faceX"/>.</summary>
        private SceneObjectGroup Ledge(float top, float faceX = FaceX, float y = 128f, float depth = 2f, string name = "ledge")
        {
            return Box(faceX + depth / 2f, y, 0f, depth, 2f, top, name);
        }

        /// <summary>A ledge 2 m deep and wide in front of the avatar at (128, 128) along <paramref name="yawDegrees"/>, its face 0.25 m from the axis, as <see cref="Ledge"/> is for yaw 0.</summary>
        private SceneObjectGroup LedgeAlong(float yawDegrees, float top, float fromX = 128f, float fromY = 128f, float depth = 2f)
        {
            double a = yawDegrees * Math.PI / 180.0;
            float d = 0.25f + depth / 2f;
            return Box(fromX + (float)Math.Cos(a) * d, fromY + (float)Math.Sin(a) * d, 0f, depth, 2f, top, "ledge", yawDegrees);
        }

        private void Stand(float yaw = 0f)
        {
            Update(0, yaw);
            Step(120);
            Assert.That(Character.CollidingGround, Is.True, "the avatar stands on the ground before the key");
        }

        private static string NameOf(UUID id)
        {
            return AnimationSet.Animations.AnimsNames.TryGetValue(id, out string name) ? name : "(" + id + ")";
        }

        private string Movement()
        {
            return NameOf(m_presence.Animations.DefaultAnimation.AnimID);
        }

        /// <summary>The character's height coordinate (the capsule's centre): only the differences are meaningful.</summary>
        private float Feet { get { return Character.Position.Z; } }

        private sealed class Flight
        {
            public readonly List<string> Names = new List<string>();
            public readonly List<(float Seconds, string Name)> Timeline = new List<(float, string)>();
            public float Apex;
            public bool EverClimbing;
            public int ClimbingSteps;
            public bool ClimbingAndColliding;
            public Vector3 Start;
            public Vector3 End;
            public float ArrivedAt = -1f;
        }

        /// <summary>
        /// The key goes down (an update of the viewer: the edge), is let go after 0.1 s, and the avatar is followed for <paramref name="seconds"/>: the movement animation at every step (the changes of it), the highest
        /// the feet got above where they started, whether the character ever reported a climb and whether, while it did, it reported a contact with the ground.
        /// </summary>
        private Flight PressAndFollow(float seconds, AgentManager.ControlFlags keys = JumpKey, float yaw = 0f, Action<int, Flight> each = null)
        {
            JoltCharacter pa = Character;
            Flight f = new Flight { Start = pa.Position };
            float startFeet = Feet;
            Update(keys, yaw);
            int steps = (int)Math.Round(seconds * 1000f / JoltScene.TIMESTEP);
            string last = null;
            bool wasClimbing = false;
            for (int i = 0; i < steps; i++)
            {
                if (i == 6) Update(0, yaw);   // the key released after about 0.1 s
                Step();
                bool climbing = pa.IsClimbing;
                if (climbing) { f.EverClimbing = true; f.ClimbingSteps++; if (pa.IsColliding) f.ClimbingAndColliding = true; }
                if (wasClimbing && !climbing && f.ArrivedAt < 0f && pa.CollidingGround) f.ArrivedAt = (i + 1) * JoltScene.TIMESTEP_IN_SECONDS;
                wasClimbing = climbing;
                string name = Movement();
                if (name != last)
                {
                    f.Names.Add(name);
                    f.Timeline.Add(((i + 1) * JoltScene.TIMESTEP_IN_SECONDS, name));
                    last = name;
                }

                f.Apex = Math.Max(f.Apex, Feet - startFeet);
                each?.Invoke(i, f);
            }

            f.End = pa.Position;
            return f;
        }

        private static string Names(Flight f)
        {
            return string.Join(" > ", f.Names);
        }

        private float DesignedRise { get { return 0.5f * Hip; } }

        private long Climbs(ClimbOutcome outcome) { return Physics.ClimbCount(outcome); }

        private void AssertAPlainJump(Flight f, string because)
        {
            Assert.That(f.Apex, Is.EqualTo(DesignedRise).Within(0.01f), "brief 112's jump, half the hip height: " + because);
            Assert.That(f.EverClimbing, Is.False, "no climb was under way: " + because);
            Assert.That(Climbs(ClimbOutcome.Climbed) + Climbs(ClimbOutcome.Aborted), Is.Zero, "no climb counted: " + because);
            Assert.That(f.End.X, Is.EqualTo(f.Start.X).Within(0.05f), "it did not go over the ledge: " + because);
        }

        // ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------
        // the climb through the presence, end to end

        [Test]
        public void AJumpAtALedgeClimbsItThroughTheKeysEdge()
        {
            float top = 0.9f * Hip;
            Ledge(top);
            Stand();

            Flight f = PressAndFollow(3f);

            TestContext.Out.WriteLine("CLIMB " + Names(f) + " | " + string.Join("; ", f.Timeline.Select(t => t.Seconds.ToString("0.00") + " " + t.Name)) + " | arrived " + f.ArrivedAt + " | at " + f.End + " from " + f.Start);
            Assert.That(f.EverClimbing, Is.True, "the character climbed");
            Assert.That(Climbs(ClimbOutcome.Climbed), Is.EqualTo(1));
            Assert.That(f.End.Z - f.Start.Z, Is.EqualTo(top).Within(0.03f), "standing on the top: the feet rose the ledge's height (the avatar stood on the ground, its feet 0.015 m over it, and stands on the top the same way)");
            Assert.That(f.End.X - f.Start.X, Is.EqualTo(Over).Within(0.05f), "over the edge by the destination's distance");
            Assert.That(f.End.Y, Is.EqualTo(f.Start.Y).Within(0.05f), "straight ahead");
            Assert.That(Character.CollidingGround, Is.True);
            Assert.That(Character.IsClimbing, Is.False);
            Assert.That(f.Apex, Is.GreaterThan(top - 0.02f), "it rose the ledge's height and not the jump's");
        }

        [Test]
        public void TheClimbShowsTheJumpThenTheLandingThenStanding()
        {
            Ledge(0.9f * Hip);
            Stand();

            Flight f = PressAndFollow(3f);

            TestContext.Out.WriteLine("ANIMATIONS " + string.Join("; ", f.Timeline.Select(t => t.Seconds.ToString("0.00") + " " + t.Name)) + " | arrived " + f.ArrivedAt);
            Assert.That(Names(f), Is.EqualTo("JUMP > LAND > STAND"), "the jump's pose held through the rise and the move over, the landing on arrival, then standing (a key was let go)");
            (float standUpAt, string _) = f.Timeline.First(t => t.Name == "LAND");
            (float standAt, string _) = f.Timeline.First(t => t.Name == "STAND");
            Assert.That(standAt - standUpAt, Is.EqualTo(ScenePresence.CLIMB_ENDING_HOLD).Within(0.05f), "the landing is held a short fall's 0.45 s (CLIMB_ENDING_HOLD)");
            Assert.That(ScenePresence.CLIMB_ENDING_ANIMATION, Is.EqualTo("LAND"));
            Assert.That(ScenePresence.CLIMB_ENDING_HOLD, Is.EqualTo(0.45f));
        }

        [Test]
        public void AKeyPressedDuringTheLandingDoesNotCutItShort()
        {
            Ledge(0.9f * Hip);
            Stand();
            Flight f = PressAndFollow(1.2f);   // the climb takes about a second; the landing begins at its end
            Assert.That(f.EverClimbing, Is.True);
            Assert.That(Movement(), Is.EqualTo("LAND").Or.EqualTo("JUMP"), "the climb has ended or is about to; the landing is playing or is about to");
            int guard = 0;
            while (Movement() != "LAND" && guard++ < 200) Step();
            Assert.That(Movement(), Is.EqualTo("LAND"));

            Update(AgentManager.ControlFlags.AGENT_CONTROL_AT_POS);   // the forward key, 0.1 s into the landing
            Step(6);
            Assert.That(Movement(), Is.EqualTo("LAND"), "a key pressed during the 0.45 s does not cut the climb's landing short (a short fall's LAND is cut by a key; the climb's ending is held, as before)");

            Step(70);
            Assert.That(Movement(), Is.EqualTo("WALK"), "then the ordinary rules: the forward key is held, so WALK");
        }

        [Test]
        public void TheClimbIsInTheAirForAScript()
        {
            Ledge(0.9f * Hip);
            Stand();

            bool airborneEverySteps = true;
            int duringClimb = 0;
            PressAndFollow(3f, each: (i, f) =>
            {
                if (Character.IsClimbing)
                {
                    duringClimb++;
                    // llGetAgentInfo reports AGENT_IN_AIR for a character that is not colliding and is not walking or crouching: the climb is neither
                    string movement = Movement();
                    if (Character.IsColliding || movement == "WALK" || movement == "CROUCH") airborneEverySteps = false;
                }
            });

            Assert.That(duringClimb, Is.GreaterThan(30), "a climb of about a second was followed");
            Assert.That(airborneEverySteps, Is.True, "the character is not colliding with the ground and the animation is the jump's: AGENT_IN_AIR, as for a jump");
        }

        [Test]
        public void TheLedgeIsAnOrdinaryCollision()
        {
            // The ledge is the face and the top (one prim). A script's collision_start on it is made from the prim's collision update (the avatar as the collider) and the avatar's own from its update (the prim):
            // both come through as a walker's touch does, once, with the avatar's local id.
            SceneObjectGroup ledge = Ledge(0.9f * Hip);
            ledge.RootPart.SetScriptEvents(UUID.Random(), (int)ScriptEvents.collision_start);
            List<CollisionEventUpdate> prim = new List<CollisionEventUpdate>(), avatar = new List<CollisionEventUpdate>();
            ledge.RootPart.PhysActor.OnCollisionUpdate += e => { lock (prim) prim.Add((CollisionEventUpdate)e); };
            Character.OnCollisionUpdate += e => { lock (avatar) avatar.Add((CollisionEventUpdate)e); };
            Stand();
            lock (prim) prim.Clear();
            lock (avatar) avatar.Clear();

            PressAndFollow(3f);

            Assert.That(Climbs(ClimbOutcome.Climbed), Is.EqualTo(1));
            lock (prim)
                Assert.That(prim.Count(u => u.Type == CollisionEventUpdateType.CharacterCollisionBegan && u.OtherColliderLocalId == Character.LocalID), Is.EqualTo(1), "the ledge's script hears the avatar once (collision_start)");
            lock (avatar)
            {
                Assert.That(avatar.Count(u => u.Type == CollisionEventUpdateType.CollisionBegan && u.OtherColliderLocalId == ledge.RootPart.LocalId), Is.EqualTo(1), "the avatar is told of the ledge once");
                Assert.That(avatar.Count(u => u.Type == CollisionEventUpdateType.CollisionContinues && u.OtherColliderLocalId == ledge.RootPart.LocalId), Is.GreaterThan(10), "and of its standing on it");
            }
        }

        [Test]
        public void AnAbandonedClimbEndsWithoutTheClimbLanding()
        {
            float top = 0.9f * Hip;
            Ledge(top);
            Stand();

            // a slab arrives over the avatar's head (not over the ledge) after the climb begins
            bool placed = false;
            Flight f = PressAndFollow(4f, each: (i, fl) =>
            {
                if (!placed && Character.IsClimbing && Feet - fl.Start.Z > 0.1f)
                {
                    placed = true;
                    Box(127.8f, 128f, m_presence.Appearance.AvatarHeight + 0.2f, 1.2f, 1.2f, 0.3f, "slab");
                }
            });

            TestContext.Out.WriteLine("ABANDONED " + Names(f));
            Assert.That(placed, Is.True, "the climb began");
            Assert.That(Climbs(ClimbOutcome.Aborted), Is.EqualTo(1), "the climb was abandoned");
            Assert.That(Climbs(ClimbOutcome.Climbed), Is.Zero);
            Assert.That(f.Names, Does.Not.Contain("STANDUP"), "an abandoned climb is a fall and ends as falls do");
            Assert.That(Names(f), Does.Not.Contain("JUMP > LAND"), "an abandoned climb has no ending of its own: a landing, if any, is the fall's, after a FALLDOWN");
            Assert.That(f.End.X, Is.LessThan(128.3f), "it let go beside the face and never went over");
            Assert.That(Movement(), Is.EqualTo("STAND").Or.EqualTo("SOFT_LAND").Or.EqualTo("LAND"));
        }

        // ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------
        // what the presence refuses: every one of these is brief 112's jump, and the character is never asked

        [Test]
        public void ALedgeWithNothingTheKeyAsksForIsAJumpAtAnyHeightTheWalkReaches()
        {
            // control for the rows below: the same ledge, the same key, and nothing refusing: climbed
            Ledge(0.9f * Hip);
            Stand();
            PressAndFollow(3f);
            Assert.That(Climbs(ClimbOutcome.Climbed), Is.EqualTo(1));
        }

        private ILandObject Parcel(Action<LandData> configure)
        {
            LandObject land = new LandObject(UUID.Random(), false, m_scene);
            configure(land.landData);
            return land;
        }

        private void AssertLandRefuses(Action<LandData> configure, string what)
        {
            // the ledge's top and everything the climb's footprint touches lies in the parcel; the avatar's own cell is another
            ILandObject refusing = Parcel(configure);
            m_parcels.At = (x, y) => x >= 128.5f ? refusing : null;
            Ledge(0.9f * Hip);
            Stand();

            Flight f = PressAndFollow(3f);

            AssertAPlainJump(f, what);
            Assert.That(Physics.ClimbProbesTotal, Is.Zero, "the presence did not ask the character for a climb: " + what);
        }

        [Test]
        public void ALedgeInLandTheAvatarIsBannedFromIsAJump()
        {
            AssertLandRefuses(d => d.ParcelAccessList.Add(new ParcelAccessEntry { AgentID = m_presence.UUID, Flags = AccessList.Ban, Time = new DateTime() }), "banned");
        }

        [Test]
        public void ALedgeInLandOnAnAccessListTheAvatarIsNotOnIsAJump()
        {
            AssertLandRefuses(d => d.Flags |= (uint)ParcelFlags.UseAccessList, "an access list without the avatar");
        }

        [Test]
        public void ALedgeInGroupOnlyLandTheAvatarIsNotInIsAJump()
        {
            AssertLandRefuses(d => { d.Flags |= (uint)(ParcelFlags.UseAccessList | ParcelFlags.UseAccessGroup); d.GroupID = UUID.Random(); }, "group-only land");
        }

        [Test]
        public void ALedgeInLandTheAvatarMayEnterIsClimbed()
        {
            ILandObject open = Parcel(d => d.ParcelAccessList.Add(new ParcelAccessEntry { AgentID = UUID.Random(), Flags = AccessList.Ban, Time = new DateTime() }));   // somebody else is banned
            m_parcels.At = (x, y) => x >= 128.5f ? open : null;
            Ledge(0.9f * Hip);
            Stand();

            PressAndFollow(3f);

            Assert.That(Climbs(ClimbOutcome.Climbed), Is.EqualTo(1));
        }

        [Test]
        public void ALedgeWithABannedCellAMetreBeyondTheFootprintIsClimbed()
        {
            ILandObject banned = Parcel(d => d.ParcelAccessList.Add(new ParcelAccessEntry { AgentID = m_presence.UUID, Flags = AccessList.Ban, Time = new DateTime() }));
            m_parcels.At = (x, y) => x >= 129.5f ? banned : null;   // the footprint ends 0.87 m ahead of the axis, at 128.87
            Ledge(0.9f * Hip);
            Stand();

            PressAndFollow(3f);

            Assert.That(Climbs(ClimbOutcome.Climbed), Is.EqualTo(1), "land that is not under the footprint is no reason");
        }

        private void PlaceAt(float x, float y)
        {
            m_presence.AbsolutePosition = new Vector3(x, y, m_ground + 1.5f);
        }

        [Test]
        public void ALedgeWithinHalfAMetreOfTheRegionsEdgeIsAJump()
        {
            // the avatar's axis at 255.0: the footprint reaches 255.87, 0.13 m from the edge at 256
            PlaceAt(255f, 128f);
            Ledge(0.9f * Hip, faceX: 255.25f, depth: 0.7f);
            Stand();

            Flight f = PressAndFollow(3f);

            AssertAPlainJump(f, "the region's edge");
            Assert.That(Physics.ClimbProbesTotal, Is.Zero);
            Assert.That(m_presence.IsInTransit, Is.False, "no crossing began");
        }

        [Test]
        public void ALedgeAMetreFromTheRegionsEdgeIsClimbedAndNoCrossingBegins()
        {
            // the avatar's axis at 254.5: the footprint reaches 255.37, 0.63 m from the edge
            PlaceAt(254.5f, 128f);
            Ledge(0.9f * Hip, faceX: 254.75f, depth: 0.9f);
            Stand();

            bool everInTransit = false;
            PressAndFollow(3f, each: (i, f) => everInTransit |= m_presence.IsInTransit);

            Assert.That(Climbs(ClimbOutcome.Climbed), Is.EqualTo(1));
            Assert.That(everInTransit, Is.False, "no crossing began");
        }

        [Test]
        public void ALedgeAtTheWestEdgeIsAJumpToo()
        {
            // facing west (yaw 180): the footprint reaches 0.13 m from the edge at 0
            PlaceAt(1f, 128f);
            Box(0.75f - 0.35f, 128f, 0f, 0.7f, 2f, 0.9f * Hip, "west ledge");
            Update(0, 180f);
            Step(120);

            Flight f = PressAndFollow(3f, yaw: 180f);

            Assert.That(f.Apex, Is.EqualTo(DesignedRise).Within(0.01f), "brief 112's jump");
            Assert.That(f.EverClimbing, Is.False);
            Assert.That(Physics.ClimbProbesTotal, Is.Zero);
        }

        [Test]
        public void ABotsJumpIsAJump()
        {
            m_presence.IsBot = true;
            Ledge(0.9f * Hip);
            Stand();

            Flight f = PressAndFollow(3f);

            AssertAPlainJump(f, "a bot");
            Assert.That(Physics.ClimbProbesTotal, Is.Zero);
        }

        [Test]
        public void AnAvatarHeldByAScriptsMoveToTargetJumps()
        {
            Ledge(0.9f * Hip);
            Stand();
            Utils.LongToUInts(m_scene.RegionInfo.RegionHandle, out uint regionX, out uint regionY);
            m_presence.DoMoveToPosition(m_presence, string.Empty, new List<string> { (regionX + 120f).ToString(System.Globalization.CultureInfo.InvariantCulture), (regionY + 128f).ToString(System.Globalization.CultureInfo.InvariantCulture), (m_ground + 1f).ToString(System.Globalization.CultureInfo.InvariantCulture) });

            Flight f = PressAndFollow(3f);

            AssertAPlainJump(f, "an llMoveToTarget under way");
            Assert.That(Physics.ClimbProbesTotal, Is.Zero);
        }

        [Test]
        public void AnAvatarWithAConstantForceOnItJumps()
        {
            Ledge(0.9f * Hip);
            Stand();
            Character.AddForce(new Vector3(-1f, 0f, 0f), ForceType.ConstantGlobalLinearForce);   // a script's llSetForce on an attachment: it takes the next move to arrive
            Step(3);
            Assert.That(Character.ConstantForce, Is.Not.EqualTo(Vector3.Zero), "the force is on the avatar");

            Flight f = PressAndFollow(3f);

            Assert.That(f.Apex, Is.EqualTo(DesignedRise).Within(0.01f), "brief 112's jump");
            Assert.That(f.EverClimbing, Is.False);
            Assert.That(Physics.ClimbProbesTotal, Is.Zero);
        }

        [Test]
        public void AFlyingAvatarDoesNotClimb()
        {
            Ledge(0.9f * Hip);
            Stand();

            Flight f = PressAndFollow(3f, AgentManager.ControlFlags.AGENT_CONTROL_FLY | JumpKey);

            Assert.That(f.EverClimbing, Is.False, "the up key in flight is flight's");
            Assert.That(Physics.ClimbProbesTotal, Is.Zero);
            Assert.That(f.End.X, Is.EqualTo(f.Start.X).Within(0.1f), "it rose where it was");
        }

        [Test]
        public void AnAvatarSittingOnTheGroundDoesNotClimb()
        {
            Ledge(0.9f * Hip);
            Stand();
            Update(AgentManager.ControlFlags.AGENT_CONTROL_SIT_ON_GROUND);
            Step(10);

            Flight f = PressAndFollow(2f, AgentManager.ControlFlags.AGENT_CONTROL_SIT_ON_GROUND | JumpKey);

            Assert.That(f.EverClimbing, Is.False);
            Assert.That(Physics.ClimbProbesTotal, Is.Zero);
            Assert.That(f.End.X, Is.EqualTo(f.Start.X).Within(0.05f));
        }

        [Test]
        public void AKeyHeldFromBeforeIsNotAnEdge()
        {
            // the key goes down far from the ledge (the edge, a jump), stays down, and a turn of the body at the ledge makes another movement update: not an edge, so a jump
            Ledge(0.9f * Hip, faceX: 135.25f);
            Stand();
            Update(JumpKey);
            Step(100);   // the jump and its landing (the key stays down)
            m_presence.AbsolutePosition = new Vector3(135f, 128f, m_ground + 1.5f);
            Step(120);
            Assert.That(Character.CollidingGround, Is.True);
            Vector3 start = Character.Position;
            float startFeet = Feet;
            float apex = 0f;
            long probes = Physics.ClimbProbesTotal;   // the first jump asked once, as every key edge does

            Update(JumpKey, 3f);   // a turn of three degrees, the key still down
            for (int i = 0; i < 120; i++)
            {
                Step();
                apex = Math.Max(apex, Feet - startFeet);
            }

            Assert.That(Climbs(ClimbOutcome.Climbed), Is.Zero, "no climb from a key that was already down");
            Assert.That(Physics.ClimbProbesTotal, Is.EqualTo(probes), "and the character was not asked");
            Assert.That(Character.Position.X, Is.EqualTo(start.X).Within(0.1f));
            Assert.That(apex, Is.EqualTo(DesignedRise).Within(0.01f), "it jumped");
        }

        // ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------
        // the independent review: what the presence tested must still be true when the character resolves the request

        [Test]
        public void ARelocationBetweenTheKeyAndTheNextMoveIsNotClimbedIntoBannedLand()
        {
            ILandObject banned = Parcel(d => d.ParcelAccessList.Add(new ParcelAccessEntry { AgentID = m_presence.UUID, Flags = AccessList.Ban, Time = new DateTime() }));
            m_parcels.At = (x, y) => x >= 200.5f ? banned : null;
            Ledge(0.9f * Hip, faceX: 200.25f);
            Stand();
            float standZ = Character.Position.Z;

            Update(JumpKey);   // the key's edge at 128: the footprint is open land
            m_presence.AbsolutePosition = new Vector3(200f, 128f, standZ);   // a relocation before the character's next move
            Update(0);
            bool climbed = false;
            for (int i = 0; i < 200; i++) { Step(); climbed |= Character.IsClimbing; }

            Assert.That(climbed, Is.False, "no climb into land the avatar may not enter, whatever moved it there");
            Assert.That(Climbs(ClimbOutcome.Climbed) + Climbs(ClimbOutcome.Aborted), Is.Zero);
            Assert.That(Character.Position.X, Is.LessThan(200.3f), "it did not go over the ledge");
        }

        [Test]
        public void ARelocationBetweenTheKeyAndTheNextMoveIsNotClimbedAcrossTheRegionsEdge()
        {
            Ledge(0.9f * Hip, faceX: 255.75f, depth: 0.5f);
            Stand();
            float standZ = Character.Position.Z;

            Update(JumpKey);
            m_presence.AbsolutePosition = new Vector3(255.5f, 128f, standZ);
            Update(0);
            bool climbed = false, transit = false;
            for (int i = 0; i < 200; i++) { Step(); climbed |= Character.IsClimbing; transit |= m_presence.IsInTransit; }

            Assert.That(climbed, Is.False, "no climb 0.25 m from the edge");
            Assert.That(Character.Position.X, Is.LessThan(256f), "and nothing carried it past the edge");
        }

        [Test]
        public void AKeyHeldThroughAGroundSitIsNoEdgeAfterStandingUp()
        {
            Ledge(0.9f * Hip);
            Stand();
            Update(AgentManager.ControlFlags.AGENT_CONTROL_SIT_ON_GROUND);
            Step(10);
            Update(AgentManager.ControlFlags.AGENT_CONTROL_SIT_ON_GROUND | JumpKey);   // the key goes down while sitting: no movement call follows
            Step(10);
            Update(AgentManager.ControlFlags.AGENT_CONTROL_STAND_UP | JumpKey);   // stands, the key still held
            Step(60);
            Update(JumpKey, 2f);   // a turn of the body with the key still down

            bool climbed = false;
            for (int i = 0; i < 200; i++) { Step(); climbed |= Character.IsClimbing; }

            Assert.That(climbed, Is.False, "a key that went down while sitting is not an edge now");
        }

        // ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------
        // the presence's own refusals, asserted on the presence (the character refuses most of them too, so "the character was not asked" cannot tell)

        private Vector3 Ahead { get { return new Vector3(1f, 0f, 0f); } }

        [Test]
        public void TheControlOfThePresencesRefusalsAllowsTheClimb()
        {
            Ledge(0.9f * Hip);
            Stand();

            Assert.That(m_presence.MayClimb(Character, Ahead, false), Is.True);
        }

        [Test]
        public void ThePresenceRefusesAFlyingAvatar()
        {
            Stand();
            Character.Flying = true;

            Assert.That(m_presence.MayClimb(Character, Ahead, false), Is.False);
        }

        [Test]
        public void ThePresenceRefusesAForcedFlight()
        {
            Stand();
            m_presence.ForceFly = true;

            Assert.That(m_presence.MayClimb(Character, Ahead, false), Is.False);
        }

        [Test]
        public void ThePresenceRefusesAConstantForceOnTheAvatar()
        {
            Stand();
            Character.AddForce(new Vector3(-1f, 0f, 0f), ForceType.ConstantGlobalLinearForce);
            Step(3);
            Assert.That(Character.ConstantForce, Is.Not.EqualTo(Vector3.Zero));

            Assert.That(m_presence.MayClimb(Character, Ahead, false), Is.False);
        }

        [Test]
        public void ThePresenceRefusesAScriptsAutopilot()
        {
            Stand();

            Assert.That(m_presence.MayClimb(Character, Ahead, true), Is.False, "an autopilot seen at the key's edge");
        }

        [Test]
        public void ThePresenceRefusesAFrozenAvatar()
        {
            Stand();
            m_presence.AllowMovement = false;

            Assert.That(m_presence.MayClimb(Character, Ahead, false), Is.False);
        }

        [Test]
        public void ThePresenceRefusesAnAvatarSittingOnTheGround()
        {
            Stand();
            Update(AgentManager.ControlFlags.AGENT_CONTROL_SIT_ON_GROUND);

            Assert.That(m_presence.MayClimb(Character, Ahead, false), Is.False);
        }

        [Test]
        public void ThePresenceRefusesAnAvatarSittingOnAnObject()
        {
            SceneObjectGroup seat = Box(120f, 128f, 0f, 1f, 1f, 0.5f, "seat");
            Stand();
            object info = typeof(EntityBase).GetField("m_posInfo", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance).GetValue(m_presence);
            info.GetType().GetField("m_parent").SetValue(info, seat.RootPart);

            Assert.That(m_presence.MayClimb(Character, Ahead, false), Is.False);
        }

        [Test]
        public void ThePresenceRefusesABotAndAChildAgent()
        {
            Stand();
            m_presence.IsBot = true;
            Assert.That(m_presence.MayClimb(Character, Ahead, false), Is.False, "a bot");
            m_presence.IsBot = false;
            Assert.That(m_presence.MayClimb(Character, Ahead, false), Is.True);
            m_presence.IsChildAgent = true;
            Assert.That(m_presence.MayClimb(Character, Ahead, false), Is.False, "a child agent");
        }

        // ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------
        // the heading is the avatar's, in every direction, and so are the region's four edges

        [TestCase(90f)]
        [TestCase(180f)]
        [TestCase(200f)]
        [TestCase(270f)]
        public void AJumpAtALedgeClimbsItAlongAnyHeading(float yaw)
        {
            float top = 0.9f * Hip;
            LedgeAlong(yaw, top);
            Stand();

            Flight f = PressAndFollow(3f, yaw: yaw);

            double a = yaw * Math.PI / 180.0;
            Vector3 moved = f.End - f.Start;
            Assert.That(Climbs(ClimbOutcome.Climbed), Is.EqualTo(1), "a climb at yaw " + yaw);
            Assert.That(moved.X * (float)Math.Cos(a) + moved.Y * (float)Math.Sin(a), Is.EqualTo(Over).Within(0.06f), "over the edge along the heading");
            Assert.That(Math.Abs(moved.X * (float)Math.Sin(a) - moved.Y * (float)Math.Cos(a)), Is.LessThan(0.06f), "and straight");
            Assert.That(moved.Z, Is.EqualTo(top).Within(0.03f));
            Assert.That(Names(f), Is.EqualTo("JUMP > LAND > STAND"));
        }

        [TestCase(90f, 128f, 254.95f)]
        [TestCase(270f, 128f, 1.05f)]
        public void ALedgeWithinHalfAMetreOfTheNorthOrSouthEdgeIsAJump(float yaw, float x, float y)
        {
            PlaceAt(x, y);
            LedgeAlong(yaw, 0.9f * Hip, x, y, depth: 0.45f);
            Stand(yaw);

            Flight f = PressAndFollow(3f, yaw: yaw);

            Assert.That(f.Apex, Is.EqualTo(DesignedRise).Within(0.01f), "brief 112's jump");
            Assert.That(f.EverClimbing, Is.False);
            Assert.That(Physics.ClimbProbesTotal, Is.Zero, "the presence did not ask");
            Assert.That(m_presence.IsInTransit, Is.False);
        }

        [TestCase(90f, 128f, 253.9f)]
        [TestCase(270f, 128f, 2.1f)]
        public void ALedgeFartherThanHalfAMetreFromTheNorthOrSouthEdgeIsClimbed(float yaw, float x, float y)
        {
            PlaceAt(x, y);
            LedgeAlong(yaw, 0.9f * Hip, x, y, depth: 0.9f);
            Stand(yaw);

            PressAndFollow(3f, yaw: yaw);

            Assert.That(Climbs(ClimbOutcome.Climbed), Is.EqualTo(1));
        }

        // ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------
        // the animation, down to what a script reads

        [Test]
        public void TheJumpIsHeldWhateverTheCharacterReportsWhileItClimbs()
        {
            Ledge(0.9f * Hip);
            Stand();
            Update(JumpKey);
            Step(6);
            Update(0);   // the key is let go: the jump's own rules would end in SOFT_LAND at any touch
            Step(10);
            Assert.That(Character.IsClimbing, Is.True, "in the climb");
            System.Reflection.BindingFlags any = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            typeof(JoltCharacter).GetField("_colliding", any).SetValue(Character, true);   // a touch of what is climbed, as the settle reports one
            typeof(JoltCharacter).GetField("_collidingGround", any).SetValue(Character, true);

            Assert.That(m_presence.GetMovementAnimation(), Is.EqualTo("JUMP"), "a contact during the climb does not end the jump's pose");
        }

        [Test]
        public void ScriptsReadLandingDuringTheHold()
        {
            Ledge(0.9f * Hip);
            Stand();

            string stateAtHold = null, stateAfter = null;
            Flight f = PressAndFollow(3f, each: (i, fl) =>
            {
                // llGetAnimation: the state name of the avatar's default animation
                AnimationSet.Animations.AnimStateNames.TryGetValue(m_presence.Animations.DefaultAnimation.AnimID, out string state);
                if (Movement() == "LAND") stateAtHold = state;
                if (Movement() == "STAND" && fl.Names.Contains("LAND")) stateAfter = state;
            });

            Assert.That(f.Names, Does.Contain("LAND"));
            Assert.That(stateAtHold, Is.EqualTo("Landing"), "llGetAnimation during the hold");
            Assert.That(stateAfter, Is.EqualTo("Standing"));
        }

        [Test]
        public void ASmallRelocationTowardsTheEdgeBetweenTheKeyAndTheNextMoveIsAJump()
        {
            // 0.4 m is under the 0.5 m that ends a climb already under way and over the drift a request allows: the footprint was open at 254.4 (0.73 m from the edge) and is not at 254.8 (0.33 m)
            PlaceAt(254.4f, 128f);
            Ledge(0.9f * Hip, faceX: 255.05f, depth: 0.9f);
            Stand();
            float standZ = Character.Position.Z;

            Update(JumpKey);
            m_presence.AbsolutePosition = new Vector3(254.8f, 128f, standZ);
            Update(0);
            bool climbed = false;
            for (int i = 0; i < 200; i++) { Step(); climbed |= Character.IsClimbing; }

            Assert.That(climbed, Is.False, "the request was tested 0.4 m from where the avatar is");
        }
    }
}
