using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.Capabilities;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NSubstitute;
using NUnit.Framework;
using Caps = Halcyon.Framework.Communications.Capabilities.Caps;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// The one-shot URL a viewer is given to send an upload to (the notecard, script and settings saves, a new file, a baked texture) is a bearer secret: whoever posts to it first
    /// supplies the content. It must be unguessable on its own (not derived from the agent's capability path, and not a few thousand possibilities), used once, and gone when the agent's
    /// capabilities are. These run the real capability handlers of the inventory module and read what the server would find for a post.
    /// </summary>
    [TestFixture]
    public class UploaderUrlTests
    {
        private Scene m_scene;
        private BaseHttpServer m_server;
        private InventoryCapsModule m_module;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(9362, 1000, 1000);
            m_server = (BaseHttpServer)m_scene.CommsManager.HttpServer;
            m_server.HostName = "127.0.0.1";
            // The module's per-agent handler takes the inventory storage from the registry; nothing here reads or writes an inventory.
            ProviderRegistry.Instance.RegisterInterface<InventoryProviders>(new InventoryProviders(Substitute.For<IInventoryStorage>()));
            m_module = new InventoryCapsModule();
            m_module.AddRegion(m_scene);
            m_module.RegionLoaded(m_scene);
        }

        [TearDown]
        public void TearDown()
        {
            m_module.RemoveRegion(m_scene);
            SceneHelper.TearDownScene(m_scene);
        }

        private Caps NewAgent(string capsPath)
        {
            Caps caps = new Caps(m_server, capsPath, UUID.Random(), "localhost");
            m_scene.EventManager.TriggerOnRegisterCaps(caps.AgentID, caps);
            return caps;
        }

        private static string Request(string capability)
        {
            OSDMap map = new OSDMap { ["item_id"] = OSD.FromUUID(UUID.Random()) };
            if (capability == "UpdateScriptTask")
            {
                map["task_id"] = OSD.FromUUID(UUID.Random());
                map["is_script_running"] = OSD.FromInteger(1);
                map["target"] = OSD.FromString("mono");
            }
            return OSDParser.SerializeLLSDXmlString(map);
        }

        /// <summary>Asks the capability for an uploader and returns the path of the URL it answered, the way the server will see it.</summary>
        private string Ticket(Caps caps, string capability)
        {
            RestStreamHandler handler = (RestStreamHandler)caps.CapsHandlers[capability].RequestHandler;
            string reply = handler.Method(Request(capability), "/CAPS/" + caps.CapsObjectPath + "0004/", String.Empty, null, null);
            Assert.That(reply, Is.Not.Null, capability + " answered");
            OSDMap answer = (OSDMap)OSDParser.DeserializeLLSDXml(reply);
            Assert.That(answer["state"].AsString(), Is.EqualTo("upload"), reply);
            string url = answer["uploader"].AsString();
            Assert.That(url, Does.StartWith(m_server.PublicServerURI), "the viewer is given the server's public address");
            return url.Substring(m_server.PublicServerURI.Length);
        }

        private static readonly string[] Capabilities = { "UpdateNotecardAgentInventory", "UpdateScriptAgent", "UpdateScriptTask" };

        [Test]
        public void EveryUploaderPathIsLongRandomAndNotDerivedFromTheAgentsCapabilityPath()
        {
            Caps caps = NewAgent("agent-caps-secret");
            List<string> paths = new List<string>();
            foreach (string capability in Capabilities)
                for (int i = 0; i < 20; i++)
                    paths.Add(Ticket(caps, capability));

            Assert.That(paths.Distinct().Count(), Is.EqualTo(paths.Count), "no two uploaders share a path");
            foreach (string path in paths)
            {
                Assert.That(path, Does.Not.Contain("agent-caps-secret"), "a leaked uploader URL must not hand over the agent's capabilities");
                Assert.That(Regex.IsMatch(path, @"^/CAPS/agent-caps-secret\d{4}$"), Is.False, "not the old four-digit form");
                Assert.That(Regex.IsMatch(path, @"^/CAPS/UL/[0-9a-f]{32}$"), Is.True, path + ": 128 random bits, nothing else");
            }
        }

        [Test]
        public void APostToAGuessedPathFindsNoHandler()
        {
            Caps caps = NewAgent("agent-caps-secret");
            foreach (string capability in Capabilities)
                Ticket(caps, capability);

            IRequestHandler found;
            for (int n = 5000; n < 8000; n++)
                Assert.That(m_server.TryFindStreamHandler("POST", "/CAPS/agent-caps-secret" + n.ToString("0000"), out found), Is.False, "the old guessable form " + n);
            Assert.That(m_server.TryFindStreamHandler("POST", "/CAPS/UL/" + new string('0', 32), out found), Is.False);
            Assert.That(m_server.TryFindStreamHandler("POST", "/CAPS/UL/", out found), Is.False);
        }

        [Test]
        public void AnUploaderTakesOnePostAndThenFindsNothing()
        {
            Caps caps = NewAgent("agent-caps-secret");
            string path = Ticket(caps, "UpdateNotecardAgentInventory");

            IRequestHandler handler;
            Assert.That(m_server.TryFindStreamHandler("POST", path, out handler), Is.True, "found before the post");
            Assert.That(handler.HttpMethod, Is.EqualTo("POST"));
            byte[] answer = ((BaseStreamHandler)handler).Handle(path, new MemoryStream(new byte[] { 1, 2, 3 }), null, null);
            Assert.That(answer, Is.Not.Empty, "the post is answered");

            Assert.That(m_server.TryFindStreamHandler("POST", path, out handler), Is.False, "a second post to the same URL finds nothing");
        }

        [Test]
        public void AnAgentsPendingUploadersAreGoneWhenItsCapabilitiesAre()
        {
            Caps leaving = NewAgent("leaving-caps");
            Caps staying = NewAgent("staying-caps");
            string gone = Ticket(leaving, "UpdateNotecardAgentInventory");
            string kept = Ticket(staying, "UpdateNotecardAgentInventory");

            leaving.DeregisterHandlers();

            IRequestHandler handler;
            Assert.That(m_server.TryFindStreamHandler("POST", gone, out handler), Is.False, "an uploader that was never posted to does not outlive the agent's session");
            Assert.That(m_server.TryFindStreamHandler("POST", kept, out handler), Is.True, "another agent's uploader is untouched");
        }

        [Test]
        public void OneAgentCannotReachAnotherAgentsPendingUploaderFromItsOwnCapabilityPath()
        {
            Caps victim = NewAgent("victim-caps");
            Caps attacker = NewAgent("attacker-caps");
            string path = Ticket(victim, "UpdateNotecardAgentInventory");

            IRequestHandler handler;
            for (int n = 0; n < 10000; n++)
                Assert.That(m_server.TryFindStreamHandler("POST", "/CAPS/attacker-caps" + n.ToString("0000"), out handler), Is.False, "nothing of the victim's is under the attacker's own capability path");
            Assert.That(path, Does.Not.Contain("victim-caps"));
            Assert.That(path, Does.Not.Contain(attacker.CapsObjectPath));
        }
    }
}
