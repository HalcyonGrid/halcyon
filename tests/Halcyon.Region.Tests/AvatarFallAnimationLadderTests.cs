using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Xml;
using Halcyon.Framework;
using Halcyon.Physics;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Brief 114: which animations Halcyon plays at which fall height, so that a later change to the fall and landing rules shows, and so that the Second Life measurement of the same ladder (the owner's card) has
    /// something to be compared with. The avatar does what the owner's ladder does: it takes off from the ground, climbs to the height with the up key, hovers, and turns flight off with no key held (the "still"
    /// drops), or with the forward key pressed a quarter of a second before touchdown and held 1.5 s (the "held" drops). The real presence and the real character run at the physics' own 15 ms step on clocks the
    /// test keeps (the character's and the presence's timed animations), so the 1 s rule of LAND is timed by the steps run and never by how fast the test ran them. The sequence is the movement animation the
    /// presence set at each step and the whole set the viewer is told, relative to the touchdown.
    /// Brief 115: the sequence pinned here is what Second Life plays, measured on its beta grid by the owner (card 39, 46 drops): LAND about 0.45 s after a fall of up to about 6 m, SOFT_LAND about 1.16 s
    /// after about 8 to 12 m, STANDUP about 2.47 s after about 16 m and more; a key held at touchdown cuts LAND short at once and does not cut SOFT_LAND or STANDUP short. The bands are by the fall's duration,
    /// derived below from the free fall of each rung and never fitted to a rung.
    /// </summary>
    [TestFixture]
    [NonParallelizable]   // the physics gravity is one setting for the process
    public class AvatarFallAnimationLadderTests
    {
        private const float HoldSeconds = 1.5f;
        private const float PressBeforeTouchdown = 0.25f;
        private const float AfterTouchdownSeconds = 4.0f;
        private const long TicksPerStep = JoltScene.TIMESTEP * TimeSpan.TicksPerMillisecond;

        private Scene m_scene;
        private MockClientAPI m_client;
        private ScenePresence m_presence;
        private long m_clock = 1000000;
        private long m_animationClock = 5000000000L;
        private uint m_frame = 1;
        private float m_restZ;
        private readonly List<string> m_addedAnimations = new List<string>();

        /// <summary>The viewer's built-in animations are read from data/avataranimations.xml in the working directory, which a test run does not have: the table is put there from the repository's file for this fixture and taken out again.</summary>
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
                }
            }
        }

        [SetUp]
        public void SetUp()
        {
            LoadAnimationTable();
            m_scene = SceneHelper.CreateFullScene(19370, 1000, 1000);
            ((JoltScene)m_scene.PhysicsScene).CharacterClock = () => (ulong)Interlocked.Read(ref m_clock);
            m_client = new MockClientAPI { AgentId = UUID.Random() };
            m_presence = new ScenePresence(m_scene, 256f, m_client) { UUID = m_client.AgentId, IsChildAgent = false };
            m_presence.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
            m_presence.AnimationClock = () => Interlocked.Read(ref m_animationClock);
            float ground = (float)m_scene.Heightmap[128, 128];
            m_presence.AbsolutePosition = new Vector3(128f, 128f, ground + 1.5f);
            m_presence.AddToPhysicalScene(false);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
            foreach (string name in m_addedAnimations)
            {
                if (AnimationSet.Animations.AnimsUUID.Remove(name, out UUID id))
                    AnimationSet.Animations.AnimsNames.Remove(id);
            }

            m_addedAnimations.Clear();
        }

        /// <summary>One physics step, then the presence's reading of its movement animation (what a collision or a key change makes it do in the running region).</summary>
        private void Step()
        {
            using (ManualResetEventSlim done = new ManualResetEventSlim())
            {
                ((JoltScene)m_scene.PhysicsScene).QueueCommand(new Halcyon.Physics.Commands.GenericSyncCmd(scene =>
                {
                    Interlocked.Add(ref m_clock, JoltScene.TIMESTEP);
                    Interlocked.Add(ref m_animationClock, TicksPerStep);
                    scene.Simulate(JoltScene.TIMESTEP_IN_SECONDS, JoltScene.TIMESTEP, m_frame++, false);
                    done.Set();
                }));
                Assert.That(done.Wait(30000), Is.True, "the physics step did not run");
            }

            m_presence.UpdateMovement();
            m_presence.UpdateMovementAnimations();
        }

        private void Update(AgentManager.ControlFlags flags)
        {
            Quaternion rotation = Quaternion.Identity;
            m_presence.HandleAgentUpdate(m_client, new AgentUpdateArgs
            {
                AgentID = m_client.AgentId,
                BodyRotation = rotation,
                HeadRotation = rotation,
                ControlFlags = (uint)flags,
                Far = 64f,
                CameraAtAxis = Vector3.UnitX,
                CameraLeftAxis = Vector3.UnitY,
                CameraUpAxis = Vector3.UnitZ,
            });
            m_presence.UpdateMovement();
        }

        private static string NameOf(UUID id)
        {
            return AnimationSet.Animations.AnimsNames.TryGetValue(id, out string name) ? name : "(" + id + ")";
        }

        /// <summary>The animations the viewer is told, the movement animation first.</summary>
        private string Playing()
        {
            return string.Join("+", m_presence.GetAnimationArray().Where(id => id != UUID.Zero).Select(NameOf));
        }

        private string Movement()
        {
            return NameOf(m_presence.Animations.DefaultAnimation.AnimID);
        }

        private sealed class Drop
        {
            public float Height;
            public bool Held;
            public float FallSeconds;
            public float ImpactSpeed;
            public float StartHeight;

            /// <summary>The set of animations the viewer is told, at each change, with the seconds relative to touchdown.</summary>
            public List<(float T, string Set)> Sets = new List<(float, string)>();

            public string Movements
            {
                get
                {
                    List<string> names = new List<string>();
                    foreach ((float _, string set) in Sets)
                    {
                        string first = set.Split('+')[0];
                        if (names.Count == 0 || names[^1] != first)
                            names.Add(first);
                    }

                    return string.Join(" > ", names);
                }
            }

            public string Timeline()
            {
                StringBuilder s = new StringBuilder();
                foreach ((float t, string set) in Sets)
                {
                    if (s.Length > 0)
                        s.Append("; ");
                    s.Append(t.ToString("+0.00;-0.00", CultureInfo.InvariantCulture)).Append(' ').Append(set);
                }

                return s.ToString();
            }
        }

        /// <summary>
        /// Stands, takes off, climbs to the height and hovers, then turns flight off. Without a key the fall runs until 4 s after touchdown; with <paramref name="pressAt"/> (seconds from flight-off) the forward key goes
        /// down then and up 1.5 s later. Returns the sequence, with the seconds relative to touchdown, and sets <paramref name="touchdown"/> to the seconds from flight-off to touchdown.
        /// </summary>
        private Drop Run(float height, float? pressAt, out float touchdown)
        {
            Update(0);
            for (int i = 0; i < 120; i++)
                Step();
            JoltCharacter pa = m_presence.PhysicsActor;
            Assert.That(pa.CollidingGround, Is.True, "the avatar stands on the ground before the climb");
            m_restZ = pa.Position.Z;

            // The owner's take-off: fly, climb with the up key (the launch alone lifts the avatar about 3 m), then up or down with the keys until the probe reads the rung, let go and hover.
            Update(AgentManager.ControlFlags.AGENT_CONTROL_FLY | AgentManager.ControlFlags.AGENT_CONTROL_UP_POS);
            for (int i = 0; i < 20; i++)
                Step();
            int guard = 0;
            while (Math.Abs(pa.Position.Z - m_restZ - height) > 0.15f && guard++ < 3000)
            {
                bool below = pa.Position.Z - m_restZ < height;
                Update(AgentManager.ControlFlags.AGENT_CONTROL_FLY | (below ? AgentManager.ControlFlags.AGENT_CONTROL_UP_POS : AgentManager.ControlFlags.AGENT_CONTROL_UP_NEG));
                Step();
            }

            Update(AgentManager.ControlFlags.AGENT_CONTROL_FLY);
            // The hover is long enough (0.6 s or more) for the character to have been idle, as an owner's is.
            for (int i = 0; i < 60; i++)
                Step();

            Drop drop = new Drop { Height = height, Held = pressAt.HasValue, StartHeight = pa.Position.Z - m_restZ };
            List<(float T, string Set)> raw = new List<(float, string)>();
            string last = null;
            void Note(float now)
            {
                string set = Playing();
                if (set != last)
                {
                    raw.Add((now, set));
                    last = set;
                }
            }

            float time = 0f;
            Update(0);   // flight off, no key
            Note(time);
            float? touched = null;
            bool pressed = false, released = false;
            float lastSpeed = 0f;
            int steps = 0;
            while (steps++ < 4000)
            {
                if (pressAt.HasValue && !pressed && time >= pressAt.Value)
                {
                    Update(AgentManager.ControlFlags.AGENT_CONTROL_AT_POS);
                    pressed = true;
                }
                if (pressed && !released && time >= pressAt.Value + HoldSeconds)
                {
                    Update(0);
                    released = true;
                }

                lastSpeed = -pa.Velocity.Z;
                Step();
                time += JoltScene.TIMESTEP_IN_SECONDS;
                Note(time);
                if (touched == null && pa.CollidingGround)
                {
                    touched = time;
                    drop.ImpactSpeed = lastSpeed;
                }

                if (touched.HasValue && time >= touched.Value + AfterTouchdownSeconds)
                    break;
            }

            Assert.That(touched.HasValue, Is.True, "the avatar landed");
            touchdown = touched.Value;
            drop.FallSeconds = touched.Value;
            foreach ((float t, string set) in raw)
                drop.Sets.Add((t - touched.Value, set));
            return drop;
        }

        private Drop Ladder(float height, bool held)
        {
            Drop first = Run(height, null, out float touchdown);
            if (!held)
                return first;

            // The held drop is the same fall with the key pressed a quarter of a second before the touchdown the still drop had.
            TearDown();
            SetUp();
            return Run(height, Math.Max(0f, touchdown - PressBeforeTouchdown), out _);
        }

        public static IEnumerable<TestCaseData> Heights()
        {
            foreach (float h in new[] { 0.5f, 1f, 1.5f, 2f, 3f, 4f, 6f, 8f, 12f, 16f, 20f, 30f, 45f })
                foreach (bool held in new[] { false, true })
                    yield return new TestCaseData(h, held).SetName("Fall_" + h.ToString("0.0", CultureInfo.InvariantCulture).Replace('.', 'p') + (held ? "_held" : "_still"));
        }

        /// <summary>
        /// The sequence Halcyon plays after a fall, by the fall's duration (brief 115; Second Life's measured table, ADR physics/0008 amendment of brief 115). The band is chosen from the FALLDOWN the presence
        /// itself plays (its own duration, read from the sequence), and that duration is checked against the free fall of the rung (g t^2 / 2 = h, the drag adding a little), so no rung is fitted. A drop with no
        /// key: FALLDOWN, then LAND (0.45 s) below <see cref="ScenePresence.SOFT_LAND_FALL"/>, SOFT_LAND (1.16 s) below <see cref="ScenePresence.STANDUP_FALL"/>, STANDUP (2.47 s) above, then STAND. A drop with
        /// the forward key down at touchdown (down 0.25 s before it, up 1.25 s after it): LAND is cut short at once (WALK); SOFT_LAND and STANDUP run their holds whatever the key does (the key is up again
        /// before STANDUP has ended, so no WALK follows it).
        /// </summary>
        [TestCaseSource(nameof(Heights))]
        public void HalcyonsAnimationsAtThisFallHeight(float height, bool held)
        {
            Drop d = Ladder(height, held);

            TestContext.Out.WriteLine("LADDER|" + height.ToString("0.0", CultureInfo.InvariantCulture) + "|" + (held ? "held" : "still")
                + "|from " + d.StartHeight.ToString("0.00", CultureInfo.InvariantCulture) + " m|fall " + d.FallSeconds.ToString("0.00", CultureInfo.InvariantCulture) + " s|impact " + d.ImpactSpeed.ToString("0.0", CultureInfo.InvariantCulture) + " m/s|" + d.Movements + "|" + d.Timeline());

            Assert.That(d.StartHeight, Is.EqualTo(height).Within(0.2f), "the rung");
            Assert.That(d.FallSeconds, Is.EqualTo((float)Math.Sqrt(2.0 * d.StartHeight / JoltCharacter.GravityMagnitude)).Within(0.04f * d.FallSeconds + 0.05f), "a fall from a hover is a free fall (the drag adds a little)");

            // The fall as the presence saw it: the time it played FALLDOWN.
            float fallStart = d.Sets.First(x => x.Set.StartsWith("FALLDOWN", StringComparison.Ordinal)).T;
            float fallSeconds = -fallStart;
            Assert.That(Math.Abs(fallSeconds - ScenePresence.SOFT_LAND_FALL), Is.GreaterThan(0.03f), "no rung falls within two steps of the LAND/SOFT_LAND threshold (the test would be a coin toss)");
            Assert.That(Math.Abs(fallSeconds - ScenePresence.STANDUP_FALL), Is.GreaterThan(0.03f), "no rung falls within two steps of the SOFT_LAND/STANDUP threshold (the test would be a coin toss)");

            string landing;
            float hold;
            if (fallSeconds < ScenePresence.SOFT_LAND_FALL)
            {
                landing = "LAND";
                hold = ScenePresence.LAND_HOLD;
            }
            else if (fallSeconds < ScenePresence.STANDUP_FALL)
            {
                landing = "SOFT_LAND";
                hold = ScenePresence.SOFT_LAND_HOLD;
            }
            else
            {
                landing = "STANDUP";
                hold = ScenePresence.STANDUP_HOLD;
            }

            // The key is up again 1.25 s after the touchdown: a SOFT_LAND (1.16 s) is followed by the walk for the last 0.09 s, a STANDUP (2.47 s) by nothing but the stand.
            string expected;
            if (!held)
                expected = "FALLDOWN > " + landing + " > STAND";
            else if (landing == "LAND")
                expected = "FALLDOWN > WALK > STAND";
            else if (landing == "SOFT_LAND")
                expected = "FALLDOWN > SOFT_LAND > WALK > STAND";
            else
                expected = "FALLDOWN > STANDUP > STAND";
            Assert.That(d.Movements, Is.EqualTo(expected), "the movement animations, by the fall's length: " + fallSeconds + " s");

            if (!held || landing != "LAND")
            {
                float landStart = d.Sets.First(x => x.Set.StartsWith(landing, StringComparison.Ordinal)).T;
                float landEnd = d.Sets.First(x => x.T > landStart && !x.Set.StartsWith(landing, StringComparison.Ordinal)).T;
                Assert.That(landStart, Is.EqualTo(0f).Within(0.05f), landing + " starts at the touchdown");
                Assert.That(landEnd - landStart, Is.EqualTo(hold).Within(0.05f), landing + " is held for " + hold + " s");
            }
            else
            {
                float walkStart = d.Sets.First(x => x.Set.StartsWith("WALK", StringComparison.Ordinal)).T;
                Assert.That(walkStart, Is.EqualTo(0f).Within(0.05f), "a key held at touchdown cuts LAND short at once: the walk starts at the touchdown");
            }
        }

        /// <summary>The rungs of the ladder fall on both sides of each threshold (6 m below 1.2 s, 8 m above; 12 m below 1.7 s, 16 m above): the three bands are all played by some rung, so the test above covers each.</summary>
        [Test]
        public void TheLadderHasARungInEveryBand()
        {
            float Free(float h) { return (float)Math.Sqrt(2.0 * h / JoltCharacter.GravityMagnitude); }
            Assert.That(Free(5.98f), Is.LessThan(ScenePresence.SOFT_LAND_FALL));
            Assert.That(Free(7.82f), Is.GreaterThan(ScenePresence.SOFT_LAND_FALL));
            Assert.That(Free(11.97f), Is.LessThan(ScenePresence.STANDUP_FALL));
            Assert.That(Free(16.12f), Is.GreaterThan(ScenePresence.STANDUP_FALL));
        }

        [TestCase(0.0f, null, 0f)]
        [TestCase(0.1f, null, 0f)]
        [TestCase(0.249f, null, 0f)]
        [TestCase(0.25f, "LAND", 0.45f)]
        [TestCase(0.31f, "LAND", 0.45f)]
        [TestCase(1.16f, "LAND", 0.45f)]
        [TestCase(1.199f, "LAND", 0.45f)]
        [TestCase(1.2f, "SOFT_LAND", 1.16f)]
        [TestCase(1.60f, "SOFT_LAND", 1.16f)]
        [TestCase(1.699f, "SOFT_LAND", 1.16f)]
        [TestCase(1.7f, "STANDUP", 2.47f)]
        [TestCase(3.15f, "STANDUP", 2.47f)]
        [TestCase(30f, "STANDUP", 2.47f)]
        public void TheBandsAreChosenByTheFallsDuration(float seconds, string expected, float expectedHold)
        {
            string landing = ScenePresence.LandingAfterFall((long)(seconds * TimeSpan.TicksPerSecond), out float hold);
            Assert.That(landing, Is.EqualTo(expected));
            Assert.That(hold, Is.EqualTo(expectedHold));
        }

        [Test]
        public void TheConstantsAreSecondLifesMeasuredNumbers()
        {
            Assert.That(ScenePresence.LAND_HOLD, Is.EqualTo(0.45f));
            Assert.That(ScenePresence.SOFT_LAND_HOLD, Is.EqualTo(1.16f));
            Assert.That(ScenePresence.STANDUP_HOLD, Is.EqualTo(2.47f));
            Assert.That(ScenePresence.SOFT_LAND_FALL, Is.EqualTo(1.2f));
            Assert.That(ScenePresence.STANDUP_FALL, Is.EqualTo(1.7f));
            Assert.That(ScenePresence.CLIMB_ENDING_ANIMATION, Is.EqualTo("LAND"), "the climb ends with Landing (owner card 40, 2026-11-30)");
            Assert.That(ScenePresence.CLIMB_ENDING_HOLD, Is.EqualTo(ScenePresence.LAND_HOLD), "held as a short fall's Landing is");
        }

        /// <summary>
        /// The jump's own landing is not part of the measured ladder and is not changed by brief 115: a jump with the up key pressed and let go lands in SOFT_LAND, held for 1.0 s (the older rule, from the jump,
        /// not from the fall's duration: a jump is a short fall and the fall's bands would not give it SOFT_LAND).
        /// </summary>
        [Test]
        public void TheJumpsLandingIsStillSoftLandHeldForOneSecond()
        {
            Update(0);
            for (int i = 0; i < 120; i++)
                Step();
            Assert.That(m_presence.PhysicsActor.CollidingGround, Is.True);

            List<(float T, string Name)> seen = new List<(float, string)>();
            string last = null;
            float time = 0f;
            void Note()
            {
                string name = Movement();
                if (name != last)
                {
                    seen.Add((time, name));
                    last = name;
                }
            }

            Update(AgentManager.ControlFlags.AGENT_CONTROL_UP_POS);
            for (int i = 0; i < 4; i++)
            {
                Step();
                time += JoltScene.TIMESTEP_IN_SECONDS;
                Note();
            }

            Update(0);
            for (int i = 0; i < 400; i++)
            {
                Step();
                time += JoltScene.TIMESTEP_IN_SECONDS;
                Note();
            }

            TestContext.Out.WriteLine("JUMP|" + string.Join(" > ", seen.Select(x => x.Name + " " + x.T.ToString("0.00", CultureInfo.InvariantCulture))));
            Assert.That(seen.Select(x => x.Name), Does.Contain("JUMP"));
            int softLand = seen.FindIndex(x => x.Name == "SOFT_LAND");
            Assert.That(softLand, Is.GreaterThan(0), "the jump lands in SOFT_LAND");
            Assert.That(seen[softLand + 1].Name, Is.EqualTo("STAND"));
            Assert.That(seen[softLand + 1].T - seen[softLand].T, Is.EqualTo(1.0f).Within(0.05f), "held for 1 s");
        }
    }
}
