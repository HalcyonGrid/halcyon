using System.Reflection;
using System.Runtime.CompilerServices;
using Halcyon.Region.ClientStack.LindenUDP;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using LibreMetaverse.Packets;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The identity check on the viewer's AgentFOV and AgentHeightWidth messages (handoff brief 105 batch S1-3, security review 2026-11-30): a message that names another avatar or another session
    /// changes nothing, however well-formed its numbers. The real handlers of <see cref="LLClientView"/> are called on a view that has the ids and the generation counters and nothing else (a view needs a
    /// UDP circuit to be built the usual way, which the check does not touch).
    /// </summary>
    [TestFixture]
    public class ViewerCameraPacketIdentityTests
    {
        private static readonly UUID Agent = UUID.Random();
        private static readonly UUID Session = UUID.Random();

        private LLClientView view;
        private int fovCalls;
        private float lastFov;
        private int sizeCalls;
        private uint lastHeight, lastWidth;

        [SetUp]
        public void SetUp()
        {
            view = (LLClientView)RuntimeHelpers.GetUninitializedObject(typeof(LLClientView));
            Set("m_agentId", Agent);
            Set("m_sessionId", Session);
            Set("m_agentFOVCounter", new ViewerGenCounter());
            Set("m_agentHeightWidthCounter", new ViewerGenCounter());
            fovCalls = sizeCalls = 0;
            view.OnAgentFOV += (client, fov) => { fovCalls++; lastFov = fov; };
            view.OnAgentHeightWidth += (client, height, width) => { sizeCalls++; lastHeight = height; lastWidth = width; };
        }

        private void Set(string field, object value)
        {
            typeof(LLClientView).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(view, value);
        }

        private bool Handle(string handler, Packet packet)
        {
            return (bool)typeof(LLClientView).GetMethod(handler, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(view, new object[] { view, packet });
        }

        private static AgentFOVPacket Fov(UUID agent, UUID session, float angle, uint counter = 1)
        {
            AgentFOVPacket packet = new AgentFOVPacket();
            packet.AgentData.AgentID = agent;
            packet.AgentData.SessionID = session;
            packet.AgentData.CircuitCode = 1;
            packet.FOVBlock.GenCounter = counter;
            packet.FOVBlock.VerticalAngle = angle;
            return packet;
        }

        private static AgentHeightWidthPacket Size(UUID agent, UUID session, ushort height, ushort width, uint counter = 1)
        {
            AgentHeightWidthPacket packet = new AgentHeightWidthPacket();
            packet.AgentData.AgentID = agent;
            packet.AgentData.SessionID = session;
            packet.AgentData.CircuitCode = 1;
            packet.HeightWidthBlock.GenCounter = counter;
            packet.HeightWidthBlock.Height = height;
            packet.HeightWidthBlock.Width = width;
            return packet;
        }

        [Test]
        public void AFieldOfViewFromTheRightAgentAndSessionIsDelivered()
        {
            Assert.That(Handle("HandleAgentFOV", Fov(Agent, Session, 1.25f)), Is.True);

            Assert.That(fovCalls, Is.EqualTo(1));
            Assert.That(lastFov, Is.EqualTo(1.25f));
        }

        [Test]
        public void AFieldOfViewNamingAnotherAgentOrAnotherSessionChangesNothing()
        {
            Assert.That(Handle("HandleAgentFOV", Fov(UUID.Random(), Session, 1.25f)), Is.False, "another agent");
            Assert.That(Handle("HandleAgentFOV", Fov(Agent, UUID.Random(), 1.25f)), Is.False, "another session");
            Assert.That(Handle("HandleAgentFOV", Fov(UUID.Zero, UUID.Zero, 1.25f)), Is.False, "no ids");

            Assert.That(fovCalls, Is.EqualTo(0));

            // and a refused message did not use up the generation counter: the same counter from the right agent is still the newest
            Assert.That(Handle("HandleAgentFOV", Fov(Agent, Session, 0.75f)), Is.True);
            Assert.That(fovCalls, Is.EqualTo(1));
            Assert.That(lastFov, Is.EqualTo(0.75f));
        }

        [Test]
        public void AWindowSizeFromTheRightAgentAndSessionIsDelivered()
        {
            Assert.That(Handle("HandleAgentHeightWidth", Size(Agent, Session, 1080, 1920)), Is.True);

            Assert.That(sizeCalls, Is.EqualTo(1));
            Assert.That((lastHeight, lastWidth), Is.EqualTo((1080u, 1920u)));
        }

        [Test]
        public void AWindowSizeNamingAnotherAgentOrAnotherSessionChangesNothing()
        {
            Assert.That(Handle("HandleAgentHeightWidth", Size(UUID.Random(), Session, 1080, 1920)), Is.False, "another agent");
            Assert.That(Handle("HandleAgentHeightWidth", Size(Agent, UUID.Random(), 1080, 1920)), Is.False, "another session");
            Assert.That(Handle("HandleAgentHeightWidth", Size(UUID.Zero, UUID.Zero, 1080, 1920)), Is.False, "no ids");

            Assert.That(sizeCalls, Is.EqualTo(0));

            Assert.That(Handle("HandleAgentHeightWidth", Size(Agent, Session, 600, 800)), Is.True);
            Assert.That(sizeCalls, Is.EqualTo(1));
            Assert.That((lastHeight, lastWidth), Is.EqualTo((600u, 800u)));
        }
    }
}
