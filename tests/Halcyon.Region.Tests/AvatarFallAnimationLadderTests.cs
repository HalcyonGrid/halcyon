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
    /// The sequence pinned here is what Halcyon plays <em>today</em>. It is not a statement of what Second Life plays: that is the owner's measurement, still to come.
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
        /// The sequence Halcyon plays today, by rung (the owner's card prints the same table for Second Life). A drop with no key: FALLDOWN, then STAND, or LAND (held 1.0 s) when the fall lasted over 1 s. A drop with the
        /// forward key held at touchdown: FALLDOWN, then WALK, then STAND, never LAND. STANDUP is never played. The rung where STAND gives way to LAND is derived from the code and not fitted: GetMovementAnimation
        /// returns LAND at the touchdown when the avatar has been in FALLDOWN for more than one second (TicksPerSecond), and a body falling from rest for 1 s has fallen g t^2 / 2 = 4.9 m at the region's 9.8 m/s^2; the
        /// air's drag at the 10 m/s reached is under 1% of that. So 4 m (0.90 s) stands and 6 m (1.10 s) lands; the unfitted rule is asserted below as "the fall's own height is over g / 2".
        /// (Before the character refreshed its clock on an idle move the first step after flight-off fell 2.4 m at once and the rung was about 11 m.)
        /// </summary>
        [TestCaseSource(nameof(Heights))]
        public void HalcyonsAnimationsAtThisFallHeight(float height, bool held)
        {
            Drop d = Ladder(height, held);

            TestContext.Out.WriteLine("LADDER|" + height.ToString("0.0", CultureInfo.InvariantCulture) + "|" + (held ? "held" : "still")
                + "|from " + d.StartHeight.ToString("0.00", CultureInfo.InvariantCulture) + " m|fall " + d.FallSeconds.ToString("0.00", CultureInfo.InvariantCulture) + " s|impact " + d.ImpactSpeed.ToString("0.0", CultureInfo.InvariantCulture) + " m/s|" + d.Movements + "|" + d.Timeline());

            Assert.That(d.StartHeight, Is.EqualTo(height).Within(0.2f), "the rung");
            Assert.That(d.Sets.Any(x => x.Set.Contains("STANDUP")), Is.False, "Halcyon plays STANDUP nowhere");
            float landRung = 0.5f * JoltCharacter.GravityMagnitude;   // metres fallen in 1 s from rest
            string expected = held ? "FALLDOWN > WALK > STAND" : d.StartHeight > landRung ? "FALLDOWN > LAND > STAND" : "FALLDOWN > STAND";
            Assert.That(d.FallSeconds, Is.EqualTo((float)Math.Sqrt(2.0 * d.StartHeight / JoltCharacter.GravityMagnitude)).Within(0.04f * d.FallSeconds + 0.05f), "a fall from a hover is a free fall (the drag adds a little)");
            Assert.That(d.Movements, Is.EqualTo(expected), "the movement animations, by the fall's length: " + d.FallSeconds + " s");
            if (!held && d.StartHeight > landRung)
            {
                float landStart = d.Sets.First(x => x.Set.StartsWith("LAND", StringComparison.Ordinal)).T;
                float landEnd = d.Sets.First(x => x.T > landStart && !x.Set.StartsWith("LAND", StringComparison.Ordinal)).T;
                Assert.That(landStart, Is.EqualTo(0f).Within(0.05f), "LAND starts at the touchdown");
                Assert.That(landEnd - landStart, Is.EqualTo(1.0f).Within(0.05f), "LAND is held for 1 s");
            }
        }
    }
}
