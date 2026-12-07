using System;
using System.IO;
using System.Linq;
using System.Text;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Framework.Materials;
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
    /// <c>UpdateMaterialAgentInventory</c> and <c>UpdateMaterialTaskInventory</c> (handoff brief 17 stage c, docs/pbr-materials.md "Material items and saving"), on a scene with a stubbed inventory storage:
    /// who may be given an uploader, what the uploader takes, and what is stored and pointed at when it does. The permission rule is the test's own (a handler on the scene: the owner edits an object's
    /// contents, nobody else); the real permissions module is in the viewer fixtures.
    /// </summary>
    [TestFixture]
    public class MaterialCapsTests
    {
        private const int MaterialInvType = 26;

        private Scene m_scene;
        private BaseHttpServer m_server;
        private IInventoryStorage m_storage;
        private readonly UUID m_agent = UUID.Random();
        private readonly UUID m_stranger = UUID.Random();
        private MockClientAPI m_client, m_strangerClient;
        private SceneObjectPart m_part;
        private InventoryProvidersSwap m_swap;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(9370, 1000, 1000);
            m_server = (BaseHttpServer)m_scene.CommsManager.HttpServer;
            m_server.HostName = "127.0.0.1";
            m_storage = Substitute.For<IInventoryStorage>();
            m_swap = new InventoryProvidersSwap(new InventoryProviders(m_storage));   // the registry keeps the first one registered: this puts ours in place for the test

            UUID owner = m_agent;
            m_scene.Permissions.OnEditObjectInventory += (objectId, editor, scene) => editor == owner;

            TestCommunicationsManager comms = (TestCommunicationsManager)m_scene.CommsManager;
            foreach (UUID id in new[] { m_agent, m_stranger })
            {
                comms.Profiles.Set(id, 0);
                comms.Profiles.SetFriendRights(id, UUID.Random(), 0);   // gives the account a cached user info, whose items are the stubbed storage's
            }
            m_client = Present(m_agent);
            m_strangerClient = Present(m_stranger);

            m_part = new SceneObjectPart(m_agent, PrimitiveBaseShape.CreateBox(), new Vector3(10, 10, 10), Quaternion.Identity, Vector3.Zero, false) { Name = "box" };
            m_scene.AddNewSceneObject(new SceneObjectGroup(m_part), false);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
            m_swap.Dispose();
        }

        private MockClientAPI Present(UUID id)
        {
            MockClientAPI client = new MockClientAPI { AgentId = id, Scene = m_scene };
            m_scene.SceneContents.AddScenePresence(new ScenePresence(m_scene, 256f, client) { UUID = id, LocalId = (uint)(900 + m_scene.SceneContents.GetRootAgentCount()), IsChildAgent = false });
            return client;
        }

        private Caps NewCaps(UUID agent)
        {
            Caps caps = new Caps(m_server, "agentcaps" + Guid.NewGuid().ToString("N"), agent, "localhost");
            MaterialCapsModule.RegisterCaps(m_scene, agent, caps);
            return caps;
        }

        // ---- documents

        /// <summary>The viewer's wrapper (an LLSD binary map of version, type and the glTF JSON as a string) around the given JSON.</summary>
        private static byte[] Wrapper(string json)
        {
            using (MemoryStream s = new MemoryStream())
            {
                s.Write(Encoding.ASCII.GetBytes("<? LLSD/Binary ?>\n{"));
                s.Write(new byte[] { 0, 0, 0, 3 });
                foreach ((string k, string v) in new[] { ("version", "1.1"), ("type", "GLTF 2.0"), ("data", json) })
                {
                    byte[] kb = Encoding.UTF8.GetBytes(k);
                    byte[] vb = Encoding.UTF8.GetBytes(v);
                    s.WriteByte((byte)'k'); s.Write(new byte[] { 0, 0, (byte)(kb.Length >> 8), (byte)kb.Length }); s.Write(kb);
                    s.WriteByte((byte)'s'); s.Write(new byte[] { 0, 0, (byte)(vb.Length >> 8), (byte)vb.Length }); s.Write(vb);
                }
                s.WriteByte((byte)'}');
                return s.ToArray();
            }
        }

        /// <summary>A valid document that is not Halcyon's canonical form: a name and a generator string, which the rewrite drops.</summary>
        private static byte[] GoodUpload() { return Wrapper("{\"asset\":{\"version\":\"2.0\",\"generator\":\"a viewer\"},\"materials\":[{\"name\":\"mine\",\"pbrMetallicRoughness\":{\"metallicFactor\":0.25}}]}"); }

        private static byte[] HostileUpload() { return Wrapper("{\"asset\":{\"version\":\"2.0\"},\"images\":[{\"uri\":\"data:image/png;base64,AAAA\"}],\"textures\":[{\"source\":0}],\"materials\":[{\"normalTexture\":{\"index\":0}}]}"); }

        // ---- items

        private InventoryItemBase AgentItem(UUID owner, int assetType = (int)AssetType.Material, int invType = MaterialInvType, uint current = (uint)PermissionMask.All)
        {
            InventoryItemBase item = new InventoryItemBase(UUID.Random(), owner)
            {
                Name = "a material", Description = "d", AssetType = assetType, InvType = invType, AssetID = UUID.Random(), CurrentPermissions = current, CreatorId = owner.ToString(),
            };
            m_storage.GetItem(item.ID, Arg.Any<UUID>()).Returns(item);
            m_storage.RunsModifyItemOn(item);
            return item;
        }

        private TaskInventoryItem TaskItem(int assetType = (int)AssetType.Material, int invType = MaterialInvType, uint current = (uint)PermissionMask.All)
        {
            TaskInventoryItem item = new TaskInventoryItem
            {
                ItemID = UUID.Random(), Name = "a task material", Description = "d", Type = assetType, InvType = invType, OwnerID = m_agent, CreatorID = m_agent, AssetID = UUID.Random(),
                BasePermissions = (uint)PermissionMask.All, CurrentPermissions = current,
            };
            m_part.Inventory.AddInventoryItem(item, false, false);
            return item;
        }

        // ---- the two steps of a viewer's save

        /// <summary>The first step, <c>POST { item_id [, task_id] }</c>: the answer as a map.</summary>
        private static OSDMap Ask(Caps caps, string capability, UUID item, UUID task = default)
        {
            OSDMap body = new OSDMap { ["item_id"] = OSD.FromUUID(item) };
            if (task != UUID.Zero)
                body["task_id"] = OSD.FromUUID(task);
            RestStreamHandler handler = (RestStreamHandler)caps.CapsHandlers[capability].RequestHandler;
            return (OSDMap)OSDParser.DeserializeLLSDXml(handler.Method(OSDParser.SerializeLLSDXmlString(body), "/CAPS/x/", string.Empty, null, null));
        }

        private string PathOf(OSDMap offer)
        {
            Assert.That(offer["state"].AsString(), Is.EqualTo("upload"), offer.ToString());
            string url = offer["uploader"].AsString();
            Assert.That(url, Does.StartWith(m_server.PublicServerURI));
            return url.Substring(m_server.PublicServerURI.Length);
        }

        /// <summary>The second step: the bytes to the uploader the server finds for the path.</summary>
        private OSDMap Post(string path, byte[] data)
        {
            Assert.That(m_server.TryFindStreamHandler("POST", path, out IRequestHandler handler), Is.True, "the server finds the uploader");
            return (OSDMap)OSDParser.DeserializeLLSDXml(Encoding.UTF8.GetString(((BaseStreamHandler)handler).Handle(path, new MemoryStream(data), new FakeRequest(data.Length), new FakeResponse())));
        }

        /// <summary>A request whose declared length the test chooses and a response that only keeps its status (the handlers read the length and set the status).</summary>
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

        private static void AssertError(OSDMap answer)
        {
            Assert.That(answer["state"].AsString(), Is.EqualTo("error"), answer.ToString());
            Assert.That(answer["uploader"].AsString(), Is.Empty, "no uploader");
        }

        private AssetBase Stored(UUID id) { return m_scene.CommsManager.AssetCache.GetAsset(id, AssetRequestInfo.InternalRequest()); }

        // ==== the ask, agent item

        [Test]
        public void AnItemOfTheAgentsOwnWithModifyGetsAnUploader()
        {
            InventoryItemBase item = AgentItem(m_agent);

            Assert.That(PathOf(Ask(NewCaps(m_agent), "UpdateMaterialAgentInventory", item.ID)), Does.Match(@"^/CAPS/UL/[0-9a-f]{32}$"));
        }

        [Test]
        public void AnItemThatIsNotTheAgentsIsRefused()
        {
            InventoryItemBase theirs = AgentItem(m_stranger);

            AssertError(Ask(NewCaps(m_agent), "UpdateMaterialAgentInventory", theirs.ID));
            AssertError(Ask(NewCaps(m_agent), "UpdateMaterialAgentInventory", UUID.Random()));   // and one that does not exist
        }

        [TestCase((int)AssetType.Texture, (int)InventoryType.Texture, TestName = "AnItemOfAnotherTypeIsRefused")]
        [TestCase((int)AssetType.Material, 57, TestName = "AMaterialAssetWithInventoryType57IsRefused")]
        [TestCase((int)AssetType.Settings, (int)InventoryType.Settings, TestName = "ASettingsItemIsRefused")]
        public void AnItemThatIsNotAMaterialIsRefusedAndTheViewerIsTold(int assetType, int invType)
        {
            InventoryItemBase item = AgentItem(m_agent, assetType, invType);

            AssertError(Ask(NewCaps(m_agent), "UpdateMaterialAgentInventory", item.ID));
            Assert.That(m_client.Alerts, Is.EqualTo(new[] { "That item is not a material." }));
        }

        [Test]
        public void AnItemWithoutModifyIsRefusedAndTheViewerIsTold()
        {
            InventoryItemBase item = AgentItem(m_agent, current: (uint)(PermissionMask.Copy | PermissionMask.Transfer));

            AssertError(Ask(NewCaps(m_agent), "UpdateMaterialAgentInventory", item.ID));
            Assert.That(m_client.Alerts, Is.EqualTo(new[] { "You may not modify that material." }));
        }

        [Test]
        public void AnAgentWhoIsNotInTheRegionOrAnAskWithNoItemIsRefused()
        {
            InventoryItemBase item = AgentItem(m_agent);
            UUID elsewhere = UUID.Random();

            AssertError(Ask(NewCaps(elsewhere), "UpdateMaterialAgentInventory", item.ID));
            AssertError(Ask(NewCaps(m_agent), "UpdateMaterialAgentInventory", UUID.Zero));
        }

        // ==== the ask, task item

        [Test]
        public void AnItemInAnObjectTheAgentMayEditGetsAnUploaderFromTheTaskCapability()
        {
            TaskInventoryItem item = TaskItem();

            Assert.That(PathOf(Ask(NewCaps(m_agent), "UpdateMaterialTaskInventory", item.ItemID, m_part.UUID)), Does.StartWith("/CAPS/UL/"));
        }

        [Test]
        public void TheAgentCapabilityAcceptsATaskIdToo()
        {
            TaskInventoryItem item = TaskItem();

            Assert.That(PathOf(Ask(NewCaps(m_agent), "UpdateMaterialAgentInventory", item.ItemID, m_part.UUID)), Does.StartWith("/CAPS/UL/"), "as the settings capabilities do; the viewer itself uses the task one");
        }

        [Test]
        public void TheTaskCapabilityRequiresAnObject()
        {
            InventoryItemBase item = AgentItem(m_agent);

            AssertError(Ask(NewCaps(m_agent), "UpdateMaterialTaskInventory", item.ID));
        }

        [Test]
        public void AnUnknownObjectOrAnUnknownItemInItIsRefused()
        {
            TaskInventoryItem item = TaskItem();
            Caps caps = NewCaps(m_agent);

            AssertError(Ask(caps, "UpdateMaterialTaskInventory", item.ItemID, UUID.Random()));
            AssertError(Ask(caps, "UpdateMaterialTaskInventory", UUID.Random(), m_part.UUID));
        }

        [Test]
        public void AVisitorWhoMayNotEditTheObjectsContentsIsRefusedAndTold()
        {
            TaskInventoryItem item = TaskItem();

            AssertError(Ask(NewCaps(m_stranger), "UpdateMaterialTaskInventory", item.ItemID, m_part.UUID));
            Assert.That(m_strangerClient.Alerts, Is.EqualTo(new[] { "You may not modify that material." }));
        }

        [Test]
        public void ATaskItemWithoutModifyOrOfAnotherTypeIsRefused()
        {
            TaskInventoryItem noModify = TaskItem(current: (uint)(PermissionMask.Copy | PermissionMask.Transfer));
            TaskInventoryItem notAMaterial = TaskItem((int)AssetType.Notecard, (int)InventoryType.Notecard);
            Caps caps = NewCaps(m_agent);

            AssertError(Ask(caps, "UpdateMaterialTaskInventory", noModify.ItemID, m_part.UUID));
            AssertError(Ask(caps, "UpdateMaterialTaskInventory", notAMaterial.ItemID, m_part.UUID));
            Assert.That(m_client.Alerts, Is.EqualTo(new[] { "You may not modify that material.", "That item is not a material." }));
        }

        // ==== the bounds

        [Test]
        public void TheAskIsBoundedToASmallMapAndTheUploadToTheDocumentLimit()
        {
            Caps caps = NewCaps(m_agent);
            foreach (string name in new[] { "UpdateMaterialAgentInventory", "UpdateMaterialTaskInventory" })
                Assert.That(((RestStreamHandler)caps.CapsHandlers[name].RequestHandler).MaxRequestBytes, Is.EqualTo(16 * 1024), name + ": a body over it is 413, unread");
            Assert.That(caps.CapsHandlers["UpdateMaterialAgentInventory"].RequestHandler.HttpMethod, Is.EqualTo("POST"));
            Assert.That(caps.CapsHandlers["UpdateMaterialTaskInventory"].RequestHandler.HttpMethod, Is.EqualTo("POST"));

            string path = PathOf(Ask(caps, "UpdateMaterialAgentInventory", AgentItem(m_agent).ID));

            Assert.That(m_server.TryFindStreamHandler("POST", path, out IRequestHandler uploader), Is.True);
            Assert.That(((BinaryStreamHandler)uploader).MaxRequestBytes, Is.EqualTo(GltfMaterialDocument.MaxAssetBytes), "more than 16 KiB is 413, unread");
        }

        [TestCase("UpdateMaterialAgentInventory")]
        [TestCase("UpdateMaterialTaskInventory")]
        public void AnAskOver16KiBIsRefusedWith413AndNeverRead(string capability)
        {
            Caps caps = NewCaps(m_agent);
            FakeResponse response = new FakeResponse();
            byte[] body = new byte[16 * 1024 + 1];

            byte[] answer = ((BaseStreamHandler)caps.CapsHandlers[capability].RequestHandler).Handle("/CAPS/x/", new MemoryStream(body), new FakeRequest(body.Length), response);

            Assert.That(response.StatusCode, Is.EqualTo(413));
            Assert.That(answer, Is.Empty);
        }

        [Test]
        public void AnUploadOver16KiBIsRefusedWith413AndNothingIsStoredOrChanged()
        {
            InventoryItemBase item = AgentItem(m_agent);
            string path = PathOf(Ask(NewCaps(m_agent), "UpdateMaterialAgentInventory", item.ID));
            Assert.That(m_server.TryFindStreamHandler("POST", path, out IRequestHandler uploader), Is.True);
            FakeResponse response = new FakeResponse();
            byte[] body = new byte[GltfMaterialDocument.MaxAssetBytes + 1];

            byte[] answer = ((BaseStreamHandler)uploader).Handle(path, new MemoryStream(body), new FakeRequest(body.Length), response);

            Assert.That(response.StatusCode, Is.EqualTo(413));
            Assert.That(answer, Is.Empty);
            m_storage.DidNotReceive().ModifyItem(Arg.Any<UUID>(), Arg.Any<Func<InventoryItemBase, bool>>());
        }

        // ==== the upload

        [Test]
        public void AnUploaderTakesOnePost()
        {
            InventoryItemBase item = AgentItem(m_agent);
            string path = PathOf(Ask(NewCaps(m_agent), "UpdateMaterialAgentInventory", item.ID));

            Assert.That(Post(path, GoodUpload())["state"].AsString(), Is.EqualTo("complete"));

            Assert.That(m_server.TryFindStreamHandler("POST", path, out _), Is.False, "a second post finds nothing");
        }

        [Test]
        public void AGoodMaterialForAnAgentItemIsStoredRewrittenAsANewAssetAndTheItemNamesIt()
        {
            InventoryItemBase item = AgentItem(m_agent);
            UUID before = item.AssetID;
            byte[] upload = GoodUpload();
            Assert.That(GltfMaterialDocument.TryReadAsset(upload, out GltfMaterialValues values, out string reason), Is.True, reason);
            byte[] canonical = GltfMaterialDocument.ToAssetBytes(values);
            Assert.That(canonical, Is.Not.EqualTo(upload), "the premise: what the viewer sent is not Halcyon's own form");

            OSDMap done = Post(PathOf(Ask(NewCaps(m_agent), "UpdateMaterialAgentInventory", item.ID)), upload);

            Assert.That(done["state"].AsString(), Is.EqualTo("complete"));
            UUID saved = new UUID(done["new_asset"].AsString());
            Assert.That(done["new_inventory_item"].AsUUID(), Is.EqualTo(item.ID));
            Assert.That(saved, Is.Not.EqualTo(before), "a new asset: an asset never changes");
            AssetBase asset = Stored(saved);
            Assert.That(asset.Type, Is.EqualTo((sbyte)AssetType.Material));
            Assert.That(asset.Data, Is.EqualTo(canonical), "stored as the rewrite, not as the bytes that came");
            m_storage.Received(1).ModifyItem(item.ID, Arg.Any<Func<InventoryItemBase, bool>>());
            Assert.That(item.AssetID, Is.EqualTo(saved), "the item names the new asset");
        }

        [Test]
        public void ARenameStoredWhileTheUploadIsCheckedAndStoredIsKept()
        {
            // The viewer renames a new material through the inventory service while it uploads it here. The region read the item, stored the asset and wrote
            // its whole copy back, so the rename was lost (or, the other way round, the upload). It now writes only the asset, onto the item as stored then.
            InventoryItemBase item = AgentItem(m_agent);
            m_storage.GetItem(item.ID, Arg.Any<UUID>()).Returns(_ =>
            {
                InventoryItemBase read = (InventoryItemBase)item.Clone();
                item.Name = "Polished brass";   // the inventory service's write, landing just after the region's read
                return read;
            });

            OSDMap done = Post(PathOf(Ask(NewCaps(m_agent), "UpdateMaterialAgentInventory", item.ID)), GoodUpload());

            Assert.That(done["state"].AsString(), Is.EqualTo("complete"));
            Assert.That(item.AssetID, Is.EqualTo(new UUID(done["new_asset"].AsString())), "the upload is stored");
            Assert.That(item.Name, Is.EqualTo("Polished brass"), "and the rename is kept");
        }

        [Test]
        public void ABodyAStock725ViewerPostsEndsInANulAndIsStoredAsTheSameRewriteAsTheBodyWithout()
        {
            // Firestorm 7.2.5 writes length() + 1 bytes of a buffered upload (brief 91): the NUL after the map. The new empty material is {"asset":{"version":"2.0"},"materials":[{}]}.
            byte[] without = Wrapper("{\"asset\":{\"version\":\"2.0\"},\"materials\":[{}]}");
            byte[] with725 = without.Concat(new byte[] { 0 }).ToArray();
            InventoryItemBase agentItem = AgentItem(m_agent);
            TaskInventoryItem taskItem = TaskItem();

            OSDMap done = Post(PathOf(Ask(NewCaps(m_agent), "UpdateMaterialAgentInventory", agentItem.ID)), with725);
            Assert.That(done["state"].AsString(), Is.EqualTo("complete"));
            byte[] storedFor725 = Stored(new UUID(done["new_asset"].AsString())).Data;

            OSDMap doneTask = Post(PathOf(Ask(NewCaps(m_agent), "UpdateMaterialTaskInventory", taskItem.ItemID, m_part.UUID)), with725);
            Assert.That(doneTask["state"].AsString(), Is.EqualTo("complete"));

            OSDMap doneWithout = Post(PathOf(Ask(NewCaps(m_agent), "UpdateMaterialAgentInventory", agentItem.ID)), without);
            Assert.That(doneWithout["state"].AsString(), Is.EqualTo("complete"));
            Assert.That(Stored(new UUID(doneWithout["new_asset"].AsString())).Data, Is.EqualTo(storedFor725));
            Assert.That(storedFor725[^1], Is.EqualTo((byte)'}'), "the NUL is not stored");
        }

        [Test]
        public void AMaterialItemUpdatedThroughTheNotecardCapabilitysPathStoresTheRewriteToo()
        {
            // UpdateNotecardAgentInventory is the one capability a viewer can post a material item to without the material uploader: Scene.CapsUpdateInventoryItemAsset, whose asset goes through the store.
            InventoryItemBase item = AgentItem(m_agent);
            byte[] upload = GoodUpload();
            Assert.That(GltfMaterialDocument.TryReadAsset(upload, out GltfMaterialValues values, out string reason), Is.True, reason);
            Assert.That(GltfMaterialDocument.ToAssetBytes(values), Is.Not.EqualTo(upload), "the premise");

            UpdateItemResponse response = m_scene.CapsUpdateInventoryItemAsset(m_client, item.ID, upload);

            Assert.That(response.AssetId, Is.Not.EqualTo(UUID.Zero), "the update was accepted");
            Assert.That(Stored(response.AssetId).Data, Is.EqualTo(GltfMaterialDocument.ToAssetBytes(values)), "stored as the rewrite, whichever path posted it");
        }

        [Test]
        public void AGoodMaterialForATaskItemIsStoredRewrittenAndTheObjectsItemNamesIt()
        {
            TaskInventoryItem item = TaskItem();
            UUID before = item.AssetID;
            uint serial = m_part.InventorySerial;
            byte[] upload = GoodUpload();
            GltfMaterialDocument.TryReadAsset(upload, out GltfMaterialValues values, out _);

            OSDMap done = Post(PathOf(Ask(NewCaps(m_agent), "UpdateMaterialTaskInventory", item.ItemID, m_part.UUID)), upload);

            Assert.That(done["state"].AsString(), Is.EqualTo("complete"), done.ToString());
            UUID saved = new UUID(done["new_asset"].AsString());
            Assert.That(saved, Is.Not.EqualTo(before));
            Assert.That(Stored(saved).Data, Is.EqualTo(GltfMaterialDocument.ToAssetBytes(values)));
            Assert.That(m_part.Inventory.GetInventoryItem(item.ItemID).AssetID, Is.EqualTo(saved), "the item in the object names it");
            Assert.That(m_part.InventorySerial, Is.GreaterThan(serial), "and the object's contents changed");
        }

        [Test]
        public void EachSaveIsANewAssetAndTheEarlierOneIsLeftAlone()
        {
            InventoryItemBase item = AgentItem(m_agent);
            Caps caps = NewCaps(m_agent);

            UUID first = new UUID(Post(PathOf(Ask(caps, "UpdateMaterialAgentInventory", item.ID)), GoodUpload())["new_asset"].AsString());
            UUID second = new UUID(Post(PathOf(Ask(caps, "UpdateMaterialAgentInventory", item.ID)), GoodUpload())["new_asset"].AsString());

            Assert.That(second, Is.Not.EqualTo(first));
            Assert.That(Stored(first), Is.Not.Null, "faces that named it keep it");
        }

        [Test]
        public void AHostileDocumentForAnAgentItemIsAnErrorAndNothingChanges()
        {
            InventoryItemBase item = AgentItem(m_agent);
            UUID before = item.AssetID;

            OSDMap answer = Post(PathOf(Ask(NewCaps(m_agent), "UpdateMaterialAgentInventory", item.ID)), HostileUpload());

            AssertError(answer);
            Assert.That(item.AssetID, Is.EqualTo(before));
            m_storage.DidNotReceive().ModifyItem(Arg.Any<UUID>(), Arg.Any<Func<InventoryItemBase, bool>>());
            Assert.That(m_client.Alerts.Single(), Does.StartWith("That material cannot be saved"));
        }

        [Test]
        public void AHostileDocumentForATaskItemIsAnErrorAndTheItemKeepsItsAsset()
        {
            TaskInventoryItem item = TaskItem();
            UUID before = item.AssetID;

            AssertError(Post(PathOf(Ask(NewCaps(m_agent), "UpdateMaterialTaskInventory", item.ItemID, m_part.UUID)), HostileUpload()));

            Assert.That(m_part.Inventory.GetInventoryItem(item.ItemID).AssetID, Is.EqualTo(before));
        }

        [Test]
        public void ABareGltfDocumentIsRefusedBecauseNoViewerCouldReadItBack()
        {
            // LibreMetaverse 3.3's AssetMaterial.Encode() writes bare glTF JSON with no LLSD wrapper; the viewer's decodeAsset needs the wrapper. Its two upload methods send the wrapper (their documentation), so a bare
            // document is not what a viewer sends.
            InventoryItemBase item = AgentItem(m_agent);
            byte[] bare = Encoding.UTF8.GetBytes("{\"asset\":{\"version\":\"2.0\"},\"materials\":[{\"pbrMetallicRoughness\":{\"metallicFactor\":0.25}}]}");

            AssertError(Post(PathOf(Ask(NewCaps(m_agent), "UpdateMaterialAgentInventory", item.ID)), bare));

            m_storage.DidNotReceive().ModifyItem(Arg.Any<UUID>(), Arg.Any<Func<InventoryItemBase, bool>>());
        }

        [Test]
        public void ARightTheAgentLostBetweenTheAskAndTheBytesIsAnError()
        {
            // The tests run again when the bytes arrive: the item lost its modify right after the uploader was given.
            InventoryItemBase item = AgentItem(m_agent);
            string path = PathOf(Ask(NewCaps(m_agent), "UpdateMaterialAgentInventory", item.ID));
            item.CurrentPermissions = (uint)PermissionMask.Copy;

            AssertError(Post(path, GoodUpload()));

            m_storage.DidNotReceive().ModifyItem(Arg.Any<UUID>(), Arg.Any<Func<InventoryItemBase, bool>>());
        }

        [Test]
        public void ATaskItemThatLeftTheObjectBetweenTheAskAndTheBytesIsAnError()
        {
            TaskInventoryItem item = TaskItem();
            string path = PathOf(Ask(NewCaps(m_agent), "UpdateMaterialTaskInventory", item.ItemID, m_part.UUID));
            m_part.Inventory.RemoveInventoryItem(item.ItemID);

            AssertError(Post(path, GoodUpload()));
        }

        [Test]
        public void ASaveThatTheInventoryStoreDidNotCompleteIsAnErrorNotAComplete()
        {
            InventoryItemBase item = AgentItem(m_agent);
            m_storage.ModifyItem(item.ID, Arg.Any<Func<InventoryItemBase, bool>>()).Returns(_ => throw new InventoryStorageException("down"));

            AssertError(Post(PathOf(Ask(NewCaps(m_agent), "UpdateMaterialAgentInventory", item.ID)), GoodUpload()));
        }

        // ==== the paths that are not the capabilities: the store's refusal is an alert, never a crash

        [Test]
        public void AMaterialItemSavedThroughTheGenericCapabilityPathWithAHostileDocumentIsRefusedWithAnAlert()
        {
            // UpdateNotecardAgentInventory and UpdateScriptAgent end in CapsUpdateInventoryItemAsset, which stores for the item's own asset type: for a material item the store's check refuses a hostile document.
            InventoryItemBase item = AgentItem(m_agent);
            UUID before = item.AssetID;

            UpdateItemResponse response = m_scene.CapsUpdateInventoryItemAsset(m_agent, item.ID, HostileUpload());

            Assert.That(response.AssetId, Is.EqualTo(UUID.Zero), "an empty response: nothing was stored");
            Assert.That(item.AssetID, Is.EqualTo(before));
            Assert.That(m_client.Alerts, Is.EqualTo(new[] { "Unable to update the item." }));
            m_storage.DidNotReceive().ModifyItem(Arg.Any<UUID>(), Arg.Any<Func<InventoryItemBase, bool>>());
        }

        [TestCase((sbyte)58, (sbyte)27, TestName = "ANewGltfSceneItemIsRefusedWithAnAlert")]
        [TestCase((sbyte)59, (sbyte)28, TestName = "ANewGltfBinaryItemIsRefusedWithAnAlert")]
        public void ANewItemOfAnAssetTypeTheStoreRefusesIsRefusedWithAnAlertAndMakesNoItem(sbyte assetType, sbyte invType)
        {
            // CreateInventoryItem with no transaction stores an empty asset of the type; the store takes no glTF scene or binary (ADR 0042 point 3): a refusal, not a failure of the session.
            m_scene.CreateNewInventoryItem(m_client, UUID.Zero, UUID.Random(), 5, "d", "a gltf", invType, assetType, 0, (uint)PermissionMask.All, 1);

            Assert.That(m_client.Alerts, Is.EqualTo(new[] { "Unable to create the item." }));
            m_storage.DidNotReceive().CreateItem(Arg.Any<InventoryItemBase>());
        }

        // ==== a new material item

        [TestCase(false)]
        [TestCase(true)]
        public void ANewMaterialItemNamesTheBlankMaterialWithOrWithoutATransaction(bool generated)
        {
            UUID folder = UUID.Random();

            m_scene.CreateNewInventoryItem(m_client, generated ? UUID.Random() : UUID.Zero, folder, 5, "d", "New Material", MaterialInvType, (sbyte)AssetType.Material, 0, (uint)PermissionMask.All, 1);

            m_storage.Received(1).CreateItem(Arg.Is<InventoryItemBase>(i => i.AssetID == GltfMaterialDocument.BlankAssetId && i.AssetType == (int)AssetType.Material && i.InvType == MaterialInvType && i.Folder == folder && i.Name == "New Material"));
            Assert.That(m_client.Alerts, Is.Empty);
        }

        [TestCase((sbyte)0)]
        [TestCase((sbyte)-1)]
        [TestCase((sbyte)57)]
        public void ANewMaterialItemOfAnotherInventoryTypeIsRefused(sbyte invType)
        {
            m_scene.CreateNewInventoryItem(m_client, UUID.Zero, UUID.Random(), 5, "d", "New Material", invType, (sbyte)AssetType.Material, 0, (uint)PermissionMask.All, 1);

            m_storage.DidNotReceive().CreateItem(Arg.Any<InventoryItemBase>());
        }
    }
}
