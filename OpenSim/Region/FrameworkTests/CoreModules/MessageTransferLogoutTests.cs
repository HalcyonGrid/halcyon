using System.Collections.Generic;
using InWorldz.Testing;
using LibreMetaverse;
using NUnit.Framework;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.Avatar.InstantMessage;
using OpenSim.Region.Framework.Scenes;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// An instant message to an avatar whose client is closing is not handed to that client (it would be dropped and reported delivered): it is undelivered, so that the
    /// offline store keeps it (brief 38 review, item 12). The region marks an agent offline in the grid before it takes the presence out of its scene, and a message sent
    /// in between found the closing presence.
    /// </summary>
    [TestFixture]
    public class MessageTransferLogoutTests
    {
        private sealed class Probe : MessageTransferModule
        {
            public void Use(Scene scene) { m_Scenes.Add(scene); }
        }

        private const ushort ScenePort = 9394;
        private uint m_nextLocalId = 7000;
        private Scene m_scene;
        private Probe m_transfer;
        private List<GridInstantMessage> m_undelivered;

        [SetUp]
        public void Scene()
        {
            m_scene = SceneHelper.CreateFullScene(ScenePort, 1000, 1000);
            m_transfer = new Probe();
            m_transfer.Use(m_scene);
            m_undelivered = new List<GridInstantMessage>();
            m_transfer.OnUndeliveredMessage += im => m_undelivered.Add(im);
        }

        [TearDown]
        public void Gone()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private MockClientAPI Present(bool active)
        {
            MockClientAPI client = new MockClientAPI { AgentId = UUID.Random(), Scene = m_scene, IsActiveOverride = active };
            ScenePresence presence = new ScenePresence(m_scene, 256f, client) { UUID = client.AgentId, LocalId = m_nextLocalId++ };
            m_scene.Entities.Add(presence);
            return client;
        }

        private static GridInstantMessage To(MockClientAPI client)
        {
            return new GridInstantMessage { fromAgentID = UUID.Random().Guid, toAgentID = client.AgentId.Guid, message = "hello", dialog = (byte)InstantMessageDialog.MessageFromAgent, offline = 1 };
        }

        [Test]
        public void AnActiveClientIsHandedTheMessageDirectly()
        {
            MockClientAPI client = Present(true);

            m_transfer.SendInstantMessage(To(client), _ => { });

            Assert.That(client.InstantMessages, Has.Count.EqualTo(1));
            Assert.That(m_undelivered, Is.Empty);
        }

        [Test]
        public void AClosingClientIsNotHandedTheMessageAndItGoesToTheOfflineStore()
        {
            MockClientAPI client = Present(false);

            m_transfer.SendInstantMessage(To(client), _ => { });

            Assert.That(client.InstantMessages, Is.Empty, "a closing client would drop it");
            Assert.That(m_undelivered, Has.Count.EqualTo(1), "it is undelivered, which is what the offline store listens for");
        }
    }
}
