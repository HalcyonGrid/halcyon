using System.Collections.Generic;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Click-to-walk on an avatar in a region with physics: who may start one, what a request must look like, what ends one that is under way (a held movement key, the stop control) and what an idle update from the
    /// viewer must not do (undo it), and the walk's push in the right direction whatever way the avatar faces. The decoding and the arrival, stuck and time rules are in <see cref="AutoWalkTests"/>.
    /// The region of these tests has its south-west corner at global (256000, 256000).
    /// </summary>
    [TestFixture]
    public class AutoWalkPresenceTests
    {
        private Scene m_scene;
        private MockClientAPI m_client;
        private ScenePresence m_presence;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(19158, 1000, 1000);
            m_client = new MockClientAPI { AgentId = UUID.Random() };
            m_presence = new ScenePresence(m_scene, 256f, m_client) { UUID = m_client.AgentId, IsChildAgent = false };
            m_presence.AbsolutePosition = new Vector3(100f, 128f, 30f);
            m_presence.AddToPhysicalScene(false);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        // What the presence last asked of its character, the velocity a held key would set: the character's own velocity is what its last physics step made of it, which these tests do not run.
        private static Vector3 Pushed(ScenePresence presence)
        {
            presence.UpdateMovement();
            return (Vector3)typeof(ScenePresence).GetField("movementvector", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(presence);
        }

        private static List<string> Global(double x, double y, double z)
        {
            return new List<string>
            {
                (256000.0 + x).ToString(System.Globalization.CultureInfo.InvariantCulture),
                (256000.0 + y).ToString(System.Globalization.CultureInfo.InvariantCulture),
                z.ToString(System.Globalization.CultureInfo.InvariantCulture),
            };
        }

        private void Go(double x, double y, double z = 30.0)
        {
            m_presence.HandleAutopilotMessage(m_client, "autopilot", Global(x, y, z));
        }

        private void Update(AgentManager.ControlFlags flags, Quaternion? rotation = null)
        {
            AgentUpdateArgs args = new AgentUpdateArgs
            {
                AgentID = m_client.AgentId,
                BodyRotation = rotation ?? Quaternion.Identity,
                HeadRotation = rotation ?? Quaternion.Identity,
                ControlFlags = (uint)flags,
                Far = 64f,
                CameraAtAxis = Vector3.UnitX,
                CameraLeftAxis = Vector3.UnitY,
                CameraUpAxis = Vector3.UnitZ,
            };
            m_presence.HandleAgentUpdate(m_client, args);
        }

        [Test]
        public void AValidRequestFromTheAvatarsOwnClientStartsAWalk()
        {
            Go(150, 128);

            Assert.That(m_presence.AutoWalkActive, Is.True);
        }

        [Test]
        public void ARequestThatDidNotComeFromTheAvatarsOwnClientIsIgnored()
        {
            // An agent may walk only itself: the handler is the avatar's own, but the sender it is told of must be that avatar's client.
            MockClientAPI other = new MockClientAPI { AgentId = UUID.Random() };

            m_presence.HandleAutopilotMessage(other, "autopilot", Global(150, 128, 30));
            m_presence.HandleAutopilotMessage("not a client", "autopilot", Global(150, 128, 30));

            Assert.That(m_presence.AutoWalkActive, Is.False);
        }

        [Test]
        public void ANonsenseRequestIsIgnored()
        {
            m_presence.HandleAutopilotMessage(m_client, "autopilot", new List<string> { "NaN", "256100", "30" });
            Assert.That(m_presence.AutoWalkActive, Is.False, "NaN");

            m_presence.HandleAutopilotMessage(m_client, "autopilot", new List<string> { "256100" });
            Assert.That(m_presence.AutoWalkActive, Is.False, "one parameter");

            m_presence.HandleAutopilotMessage(m_client, "autopilot", Global(90000, 128, 30));
            Assert.That(m_presence.AutoWalkActive, Is.False, "90 km away");
        }

        [Test]
        public void ARequestFromAChildAgentIsIgnored()
        {
            m_presence.IsChildAgent = true;

            Go(150, 128);

            Assert.That(m_presence.AutoWalkActive, Is.False);
        }

        [Test]
        public void ARequestForWhereTheAvatarAlreadyStandsEndsAtOnce()
        {
            Go(100.4, 128.2);

            Assert.That(m_presence.AutoWalkActive, Is.False, "arrived on the first look");
        }

        [Test]
        public void AFloodOfRequestsIsCutOffAfterFive()
        {
            for (int i = 0; i < 5; i++)
                Go(150 + i, 128);
            Update(AgentManager.ControlFlags.AGENT_CONTROL_AT_POS);   // a key ends the walk
            Assert.That(m_presence.AutoWalkActive, Is.False);

            Go(150, 128);   // the sixth in the window

            Assert.That(m_presence.AutoWalkActive, Is.False, "not taken");
        }

        [Test]
        public void AMovementKeyEndsTheWalk()
        {
            Go(200, 128);
            Assert.That(m_presence.AutoWalkActive, Is.True);

            Update(AgentManager.ControlFlags.AGENT_CONTROL_AT_POS);

            Assert.That(m_presence.AutoWalkActive, Is.False);
        }

        [Test]
        public void EveryDirectionKeyEndsTheWalk([Values(
            AgentManager.ControlFlags.AGENT_CONTROL_AT_NEG,
            AgentManager.ControlFlags.AGENT_CONTROL_LEFT_POS,
            AgentManager.ControlFlags.AGENT_CONTROL_LEFT_NEG,
            AgentManager.ControlFlags.AGENT_CONTROL_UP_POS,
            AgentManager.ControlFlags.AGENT_CONTROL_NUDGE_AT_POS)] AgentManager.ControlFlags key)
        {
            Go(200, 128);

            Update(key);

            Assert.That(m_presence.AutoWalkActive, Is.False, key.ToString());
        }

        [Test]
        public void TheStopControlEndsTheWalk()
        {
            Go(200, 128);

            Update(AgentManager.ControlFlags.AGENT_CONTROL_STOP);

            Assert.That(m_presence.AutoWalkActive, Is.False);
        }

        [Test]
        public void AnIdleUpdateFromTheViewerDoesNotEndTheWalkOrUndoItsPush()
        {
            Go(200, 128);
            Assert.That(Pushed(m_presence).X, Is.GreaterThan(1f), "the walk is under way");

            // The viewer, which sends no keys during a Go here, sends an update (its camera moved): flags none.
            Update(AgentManager.ControlFlags.NONE);

            Assert.That(m_presence.AutoWalkActive, Is.True);
            Assert.That(Pushed(m_presence).X, Is.GreaterThan(1f), "still walking east");
        }

        [Test]
        public void TheWalkPushesTowardsTheTargetInTheWorldWhicheverWayTheAvatarFaces()
        {
            Go(200, 128);   // due east of (100, 128)

            // The avatar faces north (a quarter turn): the push, in the avatar's own frame, is to its right, and in the world it is still east.
            Quaternion north = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)(System.Math.PI / 2.0));
            Update(AgentManager.ControlFlags.NONE, north);

            Vector3 velocity = Pushed(m_presence);
            Assert.That(velocity.X, Is.GreaterThan(3f), "east: " + velocity);
            Assert.That(System.Math.Abs(velocity.Y), Is.LessThan(0.2f), "not north or south: " + velocity);
        }

        [Test]
        public void TheWalkPushesAtTheSpeedOfAHeldKey()
        {
            Go(200, 128);
            Vector3 walk = Pushed(m_presence);

            // The same avatar with the key held, as a viewer would send it.
            ScenePresence keyed = new ScenePresence(m_scene, 256f, new MockClientAPI { AgentId = UUID.Random() }) { IsChildAgent = false };
            keyed.AbsolutePosition = new Vector3(100f, 100f, 30f);
            keyed.AddToPhysicalScene(false);
            keyed.AddNewMovement(Vector3.UnitX, Quaternion.Identity);

            Assert.That(walk.X, Is.GreaterThan(3f));
            Assert.That(walk.X, Is.EqualTo(Pushed(keyed).X).Within(0.01f));
        }

        [Test]
        public void ANewRequestReplacesTheWalkUnderWay()
        {
            Go(200, 128);
            Go(100, 200);   // now due north

            Vector3 velocity = Pushed(m_presence);
            Assert.That(velocity.Y, Is.GreaterThan(3f), velocity.ToString());
            Assert.That(System.Math.Abs(velocity.X), Is.LessThan(0.2f), velocity.ToString());
        }

        [Test]
        public void ATargetInTheNextRegionIsWalkedTowardsAndKept()
        {
            Go(300, 128);   // 44 m beyond the east edge

            Assert.That(m_presence.AutoWalkActive, Is.True);
            Assert.That(Pushed(m_presence).X, Is.GreaterThan(3f));
        }
    }
}
