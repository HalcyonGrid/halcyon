using System;
using System.Collections;
using System.Collections.Generic;
using InWorldz.Testing;
using LibreMetaverse;
using NUnit.Framework;
using XmlRpcCore;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.Agent.BotManager;
using OpenSim.Region.CoreModules.Avatar.InstantMessage;
using OpenSim.Region.Framework.Interfaces;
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

            /// <summary>
            /// A region is always a grid region (ADR 0040): a message its own scene cannot hand to a client takes the grid route. The route is
            /// run here on the caller's thread (the module starts it on a pool thread), so the test sees where it ends.
            /// </summary>
            protected override void SendGridInstantMessageViaXMLRPC(GridInstantMessage im, MessageResultNotification result)
            {
                SendGridInstantMessageViaXMLRPCAsync(im, result, 0, 0);
            }

            /// <summary>What another region's grid_instant_message call reaches: the handler the HTTP server registers.</summary>
            public XmlRpcResponse Receive(Hashtable data)
            {
                return processXMLRPCGridInstantMessage(new XmlRpcRequest("grid_instant_message", new ArrayList { data }), null);
            }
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

        private MockClientAPI Present(bool active, bool root = false)
        {
            MockClientAPI client = new MockClientAPI { AgentId = UUID.Random(), Scene = m_scene, IsActiveOverride = active };
            ScenePresence presence = new ScenePresence(m_scene, 256f, client) { UUID = client.AgentId, LocalId = m_nextLocalId++, IsChildAgent = !root };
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

        private static Hashtable FromAnotherRegion(MockClientAPI client)
        {
            return new Hashtable
            {
                ["from_agent_id"] = UUID.Random().ToString(), ["to_agent_id"] = client.AgentId.ToString(), ["im_session_id"] = UUID.Random().ToString(),
                ["timestamp"] = "0", ["from_agent_name"] = "Sender Resident", ["message"] = "hello", ["dialog"] = Convert.ToBase64String(new[] { (byte)InstantMessageDialog.MessageFromAgent }),
                ["from_group"] = "FALSE", ["offline"] = Convert.ToBase64String(new byte[] { 1 }), ["parent_estate_id"] = "1", ["position_x"] = "1", ["position_y"] = "1", ["position_z"] = "1",
                ["region_id"] = UUID.Random().ToString(), ["binary_bucket"] = "",
            };
        }

        [Test]
        public void AMessageArrivingFromAnotherRegionIsHandedOnForAnActiveClient()
        {
            MockClientAPI client = Present(true, root: true);
            List<GridInstantMessage> incoming = new List<GridInstantMessage>();
            m_scene.EventManager.OnIncomingInstantMessage += incoming.Add;

            Hashtable answer = (Hashtable)m_transfer.Receive(FromAnotherRegion(client)).Value;

            Assert.That(answer["success"], Is.EqualTo("TRUE"));
            Assert.That(incoming, Has.Count.EqualTo(1));
        }

        [Test]
        public void AMessageArrivingFromAnotherRegionForAClosingClientIsAnsweredFalseAndNotHandedOn()
        {
            MockClientAPI client = Present(false, root: true);
            List<GridInstantMessage> incoming = new List<GridInstantMessage>();
            m_scene.EventManager.OnIncomingInstantMessage += incoming.Add;

            Hashtable answer = (Hashtable)m_transfer.Receive(FromAnotherRegion(client)).Value;

            Assert.That(answer["success"], Is.EqualTo("FALSE"), "the sending region then looks the agent up again, and the message goes to the offline store if nobody has them");
            Assert.That(incoming, Is.Empty, "no module is handed a message for a client that is closing");
            Assert.That(client.InstantMessages, Is.Empty);
        }

        private BotClient PresentBot()
        {
            BotClient bot = new BotClient("Test", "Bot", m_scene, new Vector3(128, 128, 30), UUID.Random());
            ScenePresence presence = new ScenePresence(m_scene, 256f, bot) { UUID = bot.AgentID, LocalId = m_nextLocalId++, IsChildAgent = false };
            m_scene.Entities.Add(presence);
            return bot;
        }

        [Test]
        public void AnInstantMessageToABotIsHandedToItAsBeforeAndNotStoredOffline()
        {
            BotClient bot = PresentBot();
            bool? result = null;

            m_transfer.SendInstantMessage(new GridInstantMessage { fromAgentID = UUID.Random().Guid, toAgentID = bot.AgentID.Guid, message = "hello bot", dialog = (byte)InstantMessageDialog.MessageFromAgent, offline = 1 }, ok => result = ok);

            Assert.That(bot.IsActive, Is.True, "a bot's client is active while it is open");
            Assert.That(m_undelivered, Is.Empty, "not sent on to the offline store");
            Assert.That(result, Is.True, "delivered, as it was when nothing looked at IsActive");
        }

        [Test]
        public void ABotClientIsNotActiveOnceClosed()
        {
            BotClient bot = PresentBot();
            Assert.That(bot.IsActive, Is.True);

            bot.Close();

            Assert.That(bot.IsActive, Is.False);
        }
    }
}
