using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Xml;
using Halcyon.Framework;
using Halcyon.Physics;
using Halcyon.Region.CoreModules.Agent.SceneView;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Owner card 37, finding 67: while the viewer's fly control is on, the avatar plays a flying animation, also when it comes down onto the ground with the down key (Hovering Down until the flight ends). The
    /// viewer ends the flight by its own rule (ADR physics/0008 item 8: the down key held, its feet within 0.25 m of what is under it, under 4 m/s across), so the avatar can be on the ground with the fly control
    /// still on for some updates; the region used to play Landing ("something standing") from the first touch. The real presence and the real character run at the physics' own step on clocks the test keeps.
    /// </summary>
    [TestFixture]
    [NonParallelizable]   // the physics gravity is one setting for the process
    public class FlightLandingAnimationTests
    {
        private const long TicksPerStep = JoltScene.TIMESTEP * TimeSpan.TicksPerMillisecond;

        /// <summary>How often the stand-in viewer sends an agent update while a key is held, in physics steps (a viewer sends one every frame or so; every update with the down key and the ground under it was a landing).</summary>
        private const int UpdateEverySteps = 3;

        private Scene m_scene;
        private MockClientAPI m_client;
        private ScenePresence m_presence;
        private long m_clock = 1000000;
        private long m_animationClock = 5000000000L;
        private uint m_frame = 1;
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
            m_scene = SceneHelper.CreateFullScene(19380, 1000, 1000);
            ((JoltScene)m_scene.PhysicsScene).CharacterClock = () => (ulong)Interlocked.Read(ref m_clock);
            m_client = new MockClientAPI { AgentId = UUID.Random() };
            m_presence = new ScenePresence(m_scene, 256f, m_client) { UUID = m_client.AgentId, IsChildAgent = false };
            // A view, as a running region gives every presence: what the presence sends to the viewers goes through it.
            new SceneViewModule().AddRegion(m_scene);
            typeof(ScenePresence).GetField("m_sceneView", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(m_presence, new SceneView(m_presence, false));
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

        private JoltCharacter Character => m_presence.PhysicsActor;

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

        /// <summary>The movement animation the viewer is told.</summary>
        private string Movement()
        {
            return NameOf(m_presence.Animations.DefaultAnimation.AnimID);
        }

        private const AgentManager.ControlFlags Fly = AgentManager.ControlFlags.AGENT_CONTROL_FLY;
        private const AgentManager.ControlFlags Down = AgentManager.ControlFlags.AGENT_CONTROL_UP_NEG;
        private const AgentManager.ControlFlags Up = AgentManager.ControlFlags.AGENT_CONTROL_UP_POS;
        private const AgentManager.ControlFlags Forward = AgentManager.ControlFlags.AGENT_CONTROL_AT_POS;

        /// <summary>Stands, then flies up with the up key to about <paramref name="height"/> metres above where it stood and hovers there with no key.</summary>
        private float TakeOffAndHover(float height)
        {
            Update(0);
            for (int i = 0; i < 120; i++)
                Step();
            Assert.That(Character.CollidingGround, Is.True, "the avatar stands on the ground before the take-off");
            float restZ = Character.Position.Z;

            int guard = 0;
            Update(Fly | Up);
            while (Character.Position.Z - restZ < height && guard++ < 2000)
                Step();
            Update(Fly);
            for (int i = 0; i < 60; i++)
                Step();
            Assert.That(Character.Flying, Is.True);
            Assert.That(Character.IsColliding, Is.False, "the avatar hovers clear of the ground");
            return restZ;
        }

        /// <summary>
        /// Holds <paramref name="flags"/> (the fly control among them) for <paramref name="steps"/> physics steps, the stand-in viewer sending the update again every few steps as a viewer does, and returns the
        /// movement animation of each step with whether the character touched the ground in it.
        /// </summary>
        private List<(string Movement, bool OnGround)> Hold(AgentManager.ControlFlags flags, int steps)
        {
            List<(string, bool)> seen = new List<(string, bool)>();
            for (int i = 0; i < steps; i++)
            {
                if (i % UpdateEverySteps == 0)
                    Update(flags);
                Step();
                seen.Add((Movement(), Character.CollidingGround));
            }

            return seen;
        }

        /// <summary>
        /// The owner's finding: fly a little above the ground and hold the down key. The avatar comes down in Hovering Down, and while the viewer's fly control stays on (the viewer has not yet landed it: here
        /// for two seconds on the ground) it stays in Hovering Down at every step, on the ground included. When the viewer ends the flight (its update without the fly control, the down key still held) the
        /// ground rules follow: the crouch while the key is held, then the stand.
        /// </summary>
        [Test]
        public void TheDownKeyNearTheGroundKeepsHoveringDownUntilTheFlightEnds()
        {
            TakeOffAndHover(1.5f);

            List<(string Movement, bool OnGround)> descent = Hold(Fly | Down, 300);
            int touchdown = descent.FindIndex(s => s.OnGround);
            TestContext.Out.WriteLine("DESCENT|touchdown at step " + touchdown + "|" + string.Join(" > ", descent.Select(s => s.Movement + (s.OnGround ? "*" : "")).Distinct()));
            Assert.That(touchdown, Is.GreaterThan(0), "the avatar comes down onto the ground with the down key");
            Assert.That(descent.Count - touchdown, Is.GreaterThan(100), "it is on the ground with the fly control on for well over a second");
            Assert.That(Character.Flying, Is.True, "the region never ends the viewer's flight (ADR physics/0008 item 8)");
            for (int i = 0; i < descent.Count; i++)
                Assert.That(descent[i].Movement, Is.EqualTo("HOVER_DOWN"), "step " + i + (descent[i].OnGround ? " (on the ground)" : " (in the air)") + ": the flying animation while the viewer flies");

            // The viewer lands the avatar: the fly control goes, the down key is still held.
            Update(Down);
            Step();
            Assert.That(Character.Flying, Is.False);
            Assert.That(Movement(), Is.EqualTo("CROUCH"), "the flight has ended on the ground with the down key held: the crouch, as on the ground");

            Update(0);
            for (int i = 0; i < 100; i++)
                Step();
            Assert.That(Movement(), Is.EqualTo("STAND"), "the key let go: the stand");
        }

        /// <summary>Down with forward near the ground (a fast skim the viewer does not land, over 4 m/s across): the flying animation, not Landing, while the fly control is on.</summary>
        [Test]
        public void DownWithForwardOnTheGroundWhileFlyingKeepsTheFlyingAnimation()
        {
            TakeOffAndHover(1.5f);

            List<(string Movement, bool OnGround)> skim = Hold(Fly | Down | Forward, 300);
            TestContext.Out.WriteLine("SKIM|" + string.Join(" > ", skim.Select(s => s.Movement + (s.OnGround ? "*" : "")).Distinct()));
            Assert.That(skim.Any(s => s.OnGround), Is.True, "the avatar reaches the ground");
            Assert.That(skim.Select(s => s.Movement).Distinct(), Is.EqualTo(new[] { "FLY" }), "the flying animation at every step, on the ground included");
        }

        /// <summary>On the ground with the fly control on, the down key let go: Hovering, not the soft landing a jump's landing plays (the avatar has not landed: it still flies).</summary>
        [Test]
        public void TheDownKeyLetGoOnTheGroundWhileFlyingHovers()
        {
            TakeOffAndHover(1.5f);
            List<(string Movement, bool OnGround)> descent = Hold(Fly | Down, 200);
            Assert.That(descent[^1].OnGround, Is.True, "the avatar is on the ground");

            List<(string Movement, bool OnGround)> after = Hold(Fly, 120);
            TestContext.Out.WriteLine("LETGO|" + string.Join(" > ", after.Select(s => s.Movement + (s.OnGround ? "*" : "")).Distinct()));
            Assert.That(after.Select(s => s.Movement).Distinct(), Is.EqualTo(new[] { "HOVER" }), "the hover while the fly control is on");
        }

        /// <summary>High above the ground the down key plays Hovering Down at every step (unchanged).</summary>
        [Test]
        public void TheDownKeyHighAboveTheGroundPlaysHoveringDown()
        {
            TakeOffAndHover(12f);
            List<(string Movement, bool OnGround)> descent = Hold(Fly | Down, 60);
            Assert.That(descent.Any(s => s.OnGround), Is.False, "still in the air");
            Assert.That(descent.Select(s => s.Movement).Distinct(), Is.EqualTo(new[] { "HOVER_DOWN" }));
        }

        /// <summary>On the ground, not flying, the down key crouches and with forward crouch-walks (unchanged).</summary>
        [Test]
        public void TheDownKeyOnTheGroundStillCrouches()
        {
            Update(0);
            for (int i = 0; i < 120; i++)
                Step();
            Assert.That(Character.CollidingGround, Is.True);

            List<(string Movement, bool OnGround)> crouch = Hold(Down, 60);
            Assert.That(crouch.Select(s => s.Movement).Distinct(), Is.EqualTo(new[] { "CROUCH" }));
            List<(string Movement, bool OnGround)> crouchWalk = Hold(Down | Forward, 60);
            Assert.That(crouchWalk.Select(s => s.Movement).Distinct(), Is.EqualTo(new[] { "CROUCHWALK" }));
        }
    }
}
