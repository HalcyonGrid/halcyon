using System;
using System.IO;
using System.Linq;
using System.Text;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.Capabilities;
using Halcyon.Region.CoreModules.World.LightShare;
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
    /// A stock Firestorm 7.2.5 viewer posts every buffered upload (<c>LLBufferedAssetUploadInfo::prepareUpload</c> writes <c>length() + 1</c> bytes) with one 0x00 after the content: a notecard,
    /// a script, a gesture, a setting, a material. These run the real capability handlers, the way a viewer uses them (ask for an uploader, post the bytes to it), with each body in both shapes
    /// (the one a 7.3.0 viewer and the test clients send, and the one 7.2.5 sends) and read what was stored. A text asset (script, notecard) holds exactly what the person wrote, so exactly one
    /// trailing NUL is the transport's and is not stored; a NUL anywhere else in a text, a second one, and any NUL on a binary asset are the content's and are kept. A settings or material asset is
    /// stored as Halcyon's rewrite of the checked values, so a NUL could never be stored there.
    /// </summary>
    [TestFixture]
    public class BufferedUploadNulTests
    {
        private const string Script = "default\n{\n    state_entry()\n    {\n        llOwnerSay(\"Hello\");\n    }\n}\n";

        private Scene m_scene;
        private BaseHttpServer m_server;
        private IInventoryStorage m_storage;
        private InventoryProvidersSwap m_swap;
        private InventoryCapsModule m_module;
        private MemoryNotecardRecords m_records;
        private readonly UUID m_agent = UUID.Random();
        private MockClientAPI m_client;
        private SceneObjectPart m_part;
        private Caps m_caps;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(9371, 1000, 1000);
            m_server = (BaseHttpServer)m_scene.CommsManager.HttpServer;
            m_server.HostName = "127.0.0.1";
            m_records = new MemoryNotecardRecords();
            m_scene.NotecardRecords = new Halcyon.Region.Framework.NotecardRecordKeeper(m_records, null);
            m_storage = Substitute.For<IInventoryStorage>();
            m_swap = new InventoryProvidersSwap(new InventoryProviders(m_storage));

            TestCommunicationsManager comms = (TestCommunicationsManager)m_scene.CommsManager;
            comms.Profiles.Set(m_agent, 0);
            comms.Profiles.SetFriendRights(m_agent, UUID.Random(), 0);   // gives the account a cached user info, whose items are the stubbed storage's

            m_client = new MockClientAPI { AgentId = m_agent, Scene = m_scene };
            m_scene.SceneContents.AddScenePresence(new ScenePresence(m_scene, 256f, m_client) { UUID = m_agent, LocalId = 901, IsChildAgent = false });

            m_part = new SceneObjectPart(m_agent, PrimitiveBaseShape.CreateBox(), new Vector3(10, 10, 10), Quaternion.Identity, Vector3.Zero, false) { Name = "box" };
            m_scene.AddNewSceneObject(new SceneObjectGroup(m_part), false);

            m_module = new InventoryCapsModule();
            m_module.AddRegion(m_scene);
            m_module.RegionLoaded(m_scene);
            m_caps = new Caps(m_server, "agentcaps" + Guid.NewGuid().ToString("N"), m_agent, "localhost");
            m_scene.EventManager.TriggerOnRegisterCaps(m_agent, m_caps);
            SettingsCapsModule.RegisterCaps(m_scene, m_agent, m_caps);
        }

        [TearDown]
        public void TearDown()
        {
            m_module.RemoveRegion(m_scene);
            SceneHelper.TearDownScene(m_scene);
            m_swap.Dispose();
        }

        // ---- bodies

        private static byte[] Bytes(string s) { return Encoding.UTF8.GetBytes(s); }

        private static byte[] WithNul(byte[] body, int count = 1) { return body.Concat(new byte[count]).ToArray(); }

        private static byte[] Notecard(string text)
        {
            return Bytes("Linden text version 2\n{\nLLEmbeddedItems version 1\n{\ncount 0\n}\nText length " + Encoding.UTF8.GetByteCount(text) + "\n" + text + "}\n");
        }

        private static byte[] SettingsBody(bool header = true)
        {
            // what LLSDSerialize::serialize(..., LLSD_NOTATION) writes for the viewer's settings, which the viewer's buffer then carries with its NUL
            return Bytes((header ? "<? llsd/notation ?>\n" : string.Empty) + OSDParser.SerializeLLSDNotation(DefaultEnvironments.CalmWater()));
        }

        // ---- items

        private InventoryItemBase AgentItem(AssetType assetType, InventoryType invType, uint flags = 0)
        {
            InventoryItemBase item = new InventoryItemBase(UUID.Random(), m_agent)
            {
                Name = "an item", Description = "d", AssetType = (int)assetType, InvType = (int)invType, AssetID = UUID.Random(), Flags = flags,
                CurrentPermissions = (uint)PermissionMask.All, CreatorId = m_agent.ToString(),
            };
            m_storage.GetItem(item.ID, Arg.Any<UUID>()).Returns(item);
            m_storage.RunsModifyItemOn(item);
            return item;
        }

        private TaskInventoryItem TaskItem(AssetType assetType, InventoryType invType, uint flags = 0)
        {
            TaskInventoryItem item = new TaskInventoryItem
            {
                ItemID = UUID.Random(), Name = "a task item", Description = "d", Type = (int)assetType, InvType = (int)invType, OwnerID = m_agent, CreatorID = m_agent, AssetID = UUID.Random(), Flags = flags,
                BasePermissions = (uint)PermissionMask.All, CurrentPermissions = (uint)PermissionMask.All,
            };
            m_part.Inventory.AddInventoryItem(item, false, false);
            return item;
        }

        // ---- the two steps of a viewer's save

        private string AskFor(string capability, UUID item, UUID task = default)
        {
            OSDMap body = new OSDMap { ["item_id"] = OSD.FromUUID(item) };
            if (task != UUID.Zero)
            {
                body["task_id"] = OSD.FromUUID(task);
                body["is_script_running"] = OSD.FromInteger(1);
                body["target"] = OSD.FromString("mono");
            }
            RestStreamHandler handler = (RestStreamHandler)m_caps.CapsHandlers[capability].RequestHandler;
            OSDMap offer = (OSDMap)OSDParser.DeserializeLLSDXml(handler.Method(OSDParser.SerializeLLSDXmlString(body), "/CAPS/x/", string.Empty, null, null));
            Assert.That(offer["state"].AsString(), Is.EqualTo("upload"), capability + ": " + offer);
            string url = offer["uploader"].AsString();
            Assert.That(url, Does.StartWith(m_server.PublicServerURI));
            return url.Substring(m_server.PublicServerURI.Length);
        }

        private OSDMap Post(string path, byte[] data)
        {
            Assert.That(m_server.TryFindStreamHandler("POST", path, out IRequestHandler handler), Is.True, "the server finds the uploader");
            string answer = Encoding.UTF8.GetString(((BaseStreamHandler)handler).Handle(path, new MemoryStream(data), new FakeRequest(data.Length), new FakeResponse()));
            return (OSDMap)OSDParser.DeserializeLLSDXml(answer);
        }

        private sealed class FakeRequest : OSHttpRequest
        {
            private readonly long m_declared;
            public FakeRequest(long declared) { m_declared = declared; }
            public override long ContentLength { get { return m_declared; } }
        }

        private sealed class FakeResponse : OSHttpResponse
        {
            private int m_status = 200;
            public override int StatusCode { get { return m_status; } set { m_status = value; } }
        }

        private byte[] StoredBytes(UUID assetId)
        {
            AssetBase asset = m_scene.CommsManager.AssetCache.GetAsset(assetId, AssetRequestInfo.InternalRequest());
            Assert.That(asset, Is.Not.Null, "the asset was stored");
            return asset.Data;
        }

        /// <summary>The full save of an agent's item through the capability: the bytes of the asset the item names afterwards.</summary>
        private byte[] SaveAgentItem(string capability, InventoryItemBase item, byte[] body)
        {
            UUID before = item.AssetID;
            OSDMap done = Post(AskFor(capability, item.ID), body);
            Assert.That(done["state"].AsString(), Is.EqualTo("complete"), done.ToString());
            Assert.That(item.AssetID, Is.Not.EqualTo(before), "the item names a new asset");
            return StoredBytes(item.AssetID);
        }

        /// <summary>The full save of an item in the object through the capability: the bytes of the asset the item names afterwards.</summary>
        private byte[] SaveTaskItem(string capability, TaskInventoryItem item, byte[] body)
        {
            UUID before = item.AssetID;
            OSDMap done = Post(AskFor(capability, item.ItemID, m_part.UUID), body);
            Assert.That(done["state"].AsString(), Is.EqualTo("complete"), done.ToString());
            UUID after = m_part.Inventory.GetInventoryItem(item.ItemID).AssetID;
            Assert.That(after, Is.Not.EqualTo(before), "the item names a new asset");
            return StoredBytes(after);
        }

        // ==== script

        [Test]
        public void AScriptSavedFromTheAgentsInventoryIsStoredWithoutTheViewersNul()
        {
            InventoryItemBase item = AgentItem(AssetType.LSLText, InventoryType.LSL);

            Assert.That(SaveAgentItem("UpdateScriptAgent", item, Bytes(Script)), Is.EqualTo(Bytes(Script)), "the shape a 7.3.0 viewer sends");
            Assert.That(SaveAgentItem("UpdateScriptAgent", item, WithNul(Bytes(Script))), Is.EqualTo(Bytes(Script)), "the shape a 7.2.5 viewer sends");
        }

        [Test]
        public void AScriptSavedInAnObjectIsStoredWithoutTheViewersNul()
        {
            TaskInventoryItem item = TaskItem(AssetType.LSLText, InventoryType.LSL);

            Assert.That(SaveTaskItem("UpdateScriptTask", item, Bytes(Script)), Is.EqualTo(Bytes(Script)), "the shape a 7.3.0 viewer sends");
            Assert.That(SaveTaskItem("UpdateScriptTask", item, WithNul(Bytes(Script))), Is.EqualTo(Bytes(Script)), "the shape a 7.2.5 viewer sends");
        }

        [Test]
        public void OnlyTheOneTrailingNulOfAScriptIsTheViewersAndAnyOtherIsKept()
        {
            InventoryItemBase item = AgentItem(AssetType.LSLText, InventoryType.LSL);
            string inside = Script.Replace("Hello", "He\0llo");

            Assert.That(SaveAgentItem("UpdateScriptAgent", item, WithNul(Bytes(inside))), Is.EqualTo(Bytes(inside)), "a NUL inside the text stays");
            Assert.That(SaveAgentItem("UpdateScriptAgent", item, WithNul(Bytes(Script), 2)), Is.EqualTo(WithNul(Bytes(Script))), "of two, one is the viewer's");
            Assert.That(SaveAgentItem("UpdateScriptAgent", item, WithNul(Bytes(Script), 1).Concat(Bytes("\n")).ToArray()), Is.EqualTo(WithNul(Bytes(Script)).Concat(Bytes("\n")).ToArray()), "a NUL that is not last stays");
        }

        // ==== notecard

        [Test]
        public void ANotecardSavedFromTheAgentsInventoryIsStoredWithoutTheViewersNul()
        {
            InventoryItemBase item = AgentItem(AssetType.Notecard, InventoryType.Notecard);

            Assert.That(SaveAgentItem("UpdateNotecardAgentInventory", item, Notecard("hello")), Is.EqualTo(Notecard("hello")), "the shape a 7.3.0 viewer sends");
            Assert.That(SaveAgentItem("UpdateNotecardAgentInventory", item, WithNul(Notecard("hello"))), Is.EqualTo(Notecard("hello")), "the shape a 7.2.5 viewer sends");
        }

        [Test]
        public void ANotecardSavedInAnObjectIsStoredWithoutTheViewersNul()
        {
            TaskInventoryItem item = TaskItem(AssetType.Notecard, InventoryType.Notecard);

            Assert.That(SaveTaskItem("UpdateNotecardTaskInventory", item, Notecard("hello")), Is.EqualTo(Notecard("hello")), "the shape a 7.3.0 viewer sends");
            Assert.That(SaveTaskItem("UpdateNotecardTaskInventory", item, WithNul(Notecard("hello"))), Is.EqualTo(Notecard("hello")), "the shape a 7.2.5 viewer sends");
        }

        [Test]
        public void ANotecardRecordIsMadeOfTheBytesThatAreStored()
        {
            InventoryItemBase item = AgentItem(AssetType.Notecard, InventoryType.Notecard);

            SaveAgentItem("UpdateNotecardAgentInventory", item, WithNul(Notecard("hello")));

            Assert.That(m_records.Checked.ContainsKey(item.AssetID), Is.True, "the notecard the item names is recorded");
        }

        // ==== a binary asset

        [Test]
        public void ANulAtTheEndOfABinaryAssetIsTheContentsAndIsKept()
        {
            // The one-shot uploader of UpdateNotecardAgentInventory takes whatever item it is given: a sound is not text, so nothing is stripped.
            InventoryItemBase item = AgentItem(AssetType.Sound, InventoryType.Sound);
            byte[] sound = new byte[] { (byte)'O', (byte)'g', (byte)'g', (byte)'S', 0, 2, 0, 0 };

            Assert.That(SaveAgentItem("UpdateNotecardAgentInventory", item, sound), Is.EqualTo(sound));
        }

        // ==== settings and gestures

        [Test]
        public void ASettingSavedFromTheAgentsInventoryIsStoredAsTheSameRewriteWithOrWithoutTheViewersNul()
        {
            InventoryItemBase item = AgentItem(AssetType.Settings, InventoryType.Settings, (uint)SettingsKind.Water);

            byte[] without = SaveAgentItem("UpdateSettingsAgentInventory", item, SettingsBody());
            byte[] with725 = SaveAgentItem("UpdateSettingsAgentInventory", item, WithNul(SettingsBody()));

            Assert.That(with725, Is.EqualTo(without));
            Assert.That(with725[^1], Is.Not.EqualTo((byte)0), "the NUL is not stored");
            Assert.That(SaveAgentItem("UpdateSettingsAgentInventory", item, WithNul(SettingsBody(header: false))), Is.EqualTo(without), "and with no header line");
        }

        [Test]
        public void ASettingSavedInAnObjectIsStoredAsTheSameRewriteWithOrWithoutTheViewersNul()
        {
            TaskInventoryItem item = TaskItem(AssetType.Settings, InventoryType.Settings, (uint)SettingsKind.Water);

            byte[] without = SaveTaskItem("UpdateSettingsTaskInventory", item, SettingsBody());
            byte[] with725 = SaveTaskItem("UpdateSettingsTaskInventory", item, WithNul(SettingsBody()));

            Assert.That(with725, Is.EqualTo(without));
            Assert.That(with725[^1], Is.Not.EqualTo((byte)0), "the NUL is not stored");
        }

        [Test]
        public void ASettingInXmlIsStoredAsTheSameRewriteWithOrWithoutTheNulToo()
        {
            InventoryItemBase item = AgentItem(AssetType.Settings, InventoryType.Settings, (uint)SettingsKind.Water);
            byte[] xml = Bytes(OSDParser.SerializeLLSDXmlString(DefaultEnvironments.CalmWater()));

            Assert.That(SaveAgentItem("UpdateSettingsAgentInventory", item, WithNul(xml)), Is.EqualTo(SaveAgentItem("UpdateSettingsAgentInventory", item, SettingsBody())));
        }

        [Test]
        public void TheServerOffersNoGestureUploadCapabilitySoAViewerSavesAGestureOverUdpWhichHasNoExtraByte()
        {
            // LLPreviewGesture::saveIfNeeded uses the buffered upload only when the region offers both UpdateGestureAgentInventory and UpdateGestureTaskInventory;
            // otherwise it writes dp.getCurrentSize() bytes and sends them as an Xfer.
            Assert.That(m_caps.CapsHandlers.ContainsCap("UpdateGestureAgentInventory"), Is.False);
            Assert.That(m_caps.CapsHandlers.ContainsCap("UpdateGestureTaskInventory"), Is.False);
        }
    }
}
