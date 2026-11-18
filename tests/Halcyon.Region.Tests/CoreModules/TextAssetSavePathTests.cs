using System;
using System.Linq;
using System.Text;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.Agent.AssetTransaction;
using Halcyon.Region.Framework.Scenes;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// A script or notecard saved with CRLF line endings is stored with LF, by every save path that exists in the
    /// region (HalcyonGrid/halcyon#3 and #5): the UDP upload and its Xfer packets, and the capability that updates a
    /// script in a prim. They all end in <c>AssetStore.AddAsset</c>, which the framework tests cover on its own.
    /// The agent-inventory capability, the new-file capability and the task-inventory transaction update call the
    /// same method and need a user service the test scene does not have; they are covered by that.
    /// </summary>
    [TestFixture]
    public class TextAssetSavePathTests
    {
        private const string ScriptCrLf = "string str = \"Halo\r\nWhirld\";\r\ndefault\r\n{\r\n    state_entry()\r\n    {\r\n        llOwnerSay(str);\r\n    }\r\n}\r\n";
        private const string ScriptLf = "string str = \"Halo\nWhirld\";\ndefault\n{\n    state_entry()\n    {\n        llOwnerSay(str);\n    }\n}\n";

        private Scene m_scene;
        private AssetTransactionModule m_module;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(9161, 1000, 1000);
            // A notecard is recorded before it is stored (handoff brief 48): this scene has no database, so the record is in memory.
            m_scene.NotecardRecords = new Halcyon.Region.Framework.NotecardRecordKeeper(new MemoryNotecardRecords(), null);
            m_module = new AssetTransactionModule();
            m_module.Initialize(m_scene, new global::Halcyon.Configuration.ConfigSource());
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private static byte[] Bytes(string s) { return Encoding.UTF8.GetBytes(s); }

        private string Stored(UUID assetId)
        {
            AssetBase asset = m_scene.CommsManager.AssetCache.GetAsset(assetId, AssetRequestInfo.InternalRequest());
            Assert.That(asset, Is.Not.Null, "the asset was not stored");
            return Encoding.UTF8.GetString(asset.Data);
        }

        private static byte[] Notecard(string text)
        {
            return Bytes("Linden text version 2\n{\nLLEmbeddedItems version 1\n{\ncount 0\n}\nText length " + Encoding.UTF8.GetByteCount(text) + "\n" + text + "}\n");
        }

        [Test]
        public void AScriptUploadedInOneUdpPacketIsStoredWithLf()
        {
            UUID agent = UUID.Random();
            UUID assetId = UUID.Random();
            UUID transaction = UUID.Random();
            AgentAssetTransactions transactions = new AgentAssetTransactions(agent, m_module);
            AssetXferUploader uploader = transactions.RequestXferUploader(transaction);

            // Data in the upload request itself: no Xfer packets follow.
            uploader.Initialize(new MockClientAPI { AgentId = agent }, assetId, transaction, (sbyte)AssetType.LSLText, Bytes(ScriptCrLf), false, false);

            Assert.That(Stored(assetId), Is.EqualTo(ScriptLf));
        }

        [Test]
        public void ANotecardUploadedInXferPacketsIsStoredWithLfAndACorrectLength()
        {
            UUID agent = UUID.Random();
            UUID assetId = UUID.Random();
            UUID transaction = UUID.Random();
            AgentAssetTransactions transactions = new AgentAssetTransactions(agent, m_module);
            AssetXferUploader uploader = transactions.RequestXferUploader(transaction);
            MockClientAPI client = new MockClientAPI { AgentId = agent };

            // No data in the request; the viewer then sends the file in 1000-byte Xfer packets, the first with a length.
            uploader.Initialize(client, assetId, transaction, (sbyte)AssetType.Notecard, new byte[0], false, false);

            string text = string.Concat(Enumerable.Repeat("a line of a notecard\r\n", 120));
            byte[] data = Bytes("Linden text version 2\r\n{\r\nLLEmbeddedItems version 1\r\n{\r\ncount 0\r\n}\r\nText length " + Encoding.UTF8.GetByteCount(text) + "\r\n" + text + "}\r\n");
            const int packetSize = 1000;
            int packets = (data.Length + packetSize - 1) / packetSize;
            for (int p = 0; p < packets; p++)
            {
                byte[] chunk = data.Skip(p * packetSize).Take(packetSize).ToArray();
                if (p == 0)
                    chunk = BitConverter.GetBytes(data.Length).Concat(chunk).ToArray();
                uint packetId = (uint)p | (p == packets - 1 ? 0x80000000u : 0u);
                transactions.HandleXfer(uploader.XferID, packetId, chunk);
            }

            string expectedText = text.Replace("\r\n", "\n");
            string expected = "Linden text version 2\n{\nLLEmbeddedItems version 1\n{\ncount 0\n}\nText length " + Encoding.UTF8.GetByteCount(expectedText) + "\n" + expectedText + "}\n";
            Assert.That(Stored(assetId), Is.EqualTo(expected));
        }

        [Test]
        public void AScriptSavedInAPrimThroughTheCapabilityIsStoredWithLfAndCompiledFromThat()
        {
            UUID agent = UUID.Random();
            SceneObjectPart part = new SceneObjectPart(agent, PrimitiveBaseShape.CreateBox(), new Vector3(10, 10, 10), Quaternion.Identity, Vector3.Zero, false) { Name = "box" };
            m_scene.AddNewSceneObject(new SceneObjectGroup(part), false);
            TaskInventoryItem script = new TaskInventoryItem
            {
                ItemID = UUID.Random(), Name = "script", Type = (int)AssetType.LSLText, InvType = (int)InventoryType.LSL,
                OwnerID = agent, CreatorID = agent, AssetID = UUID.Random(),
                BasePermissions = (uint)PermissionMask.All, CurrentPermissions = (uint)PermissionMask.All,
            };
            part.Inventory.AddInventoryItem(script, false, false);

            m_scene.CapsUpdateTaskInventoryScriptAsset(new MockClientAPI { AgentId = agent }, script.ItemID, part.UUID, false, Bytes(ScriptCrLf));

            UUID newAsset = part.Inventory.GetInventoryItem(script.ItemID).AssetID;
            Assert.That(Stored(newAsset), Is.EqualTo(ScriptLf));
        }
    }
}
