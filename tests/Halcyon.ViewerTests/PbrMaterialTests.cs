using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Framework.Materials;
using LibreMetaverse;
using LibreMetaverse.Assets;
using LibreMetaverse.Packets;
using LibreMetaverse.StructuredData;
using NUnit.Framework;
using static Halcyon.IntegrationTests.Viewer.NotecardTestKit;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// Applying a PBR material to a face (handoff brief 17 stage d, ADR 0042 point 5, docs/pbr-materials.md "Applying a material: who may, and which assets"), driven as LibreMetaverse and the viewer drive it:
    /// <c>ObjectManager.ApplyMaterialAsync</c> and <c>SetMaterialOverrideAsync</c> post an LLSD XML array of <c>{ object_id, side, asset_id, gltf_json }</c> to <c>ModifyMaterialParams</c>
    /// (<c>LLGLTFMaterialList::flushUpdatesOnce</c>, <c>modifyMaterialCoro</c>), and a second viewer reads the face's material in the extra parameters of the object update (type 0x80,
    /// <c>LLRenderMaterialParams</c>). A face's override is stored by the region and sent to the other viewers as its own message (<c>PbrOverrideTests</c>); here it is read from the object the region serialises when the owner takes it into inventory (the region's own backup runs every five minutes).
    /// </summary>
    [TestFixture]
    public class PbrMaterialTests
    {
        private const sbyte MaterialInvType = 26;

        [OneTimeSetUp]
        public void StoreTheBlankMaterial()
        {
            // The test simulators leave the default asset sets out (loading them is slow): the blank material is stored from the shipped file, under the id the shipped list gives it.
            World.Assets.AddAsset(new AssetBase
            {
                FullID = GltfMaterialDocument.BlankAssetId, Name = "Blank Material", Type = (sbyte)AssetType.Material,
                Data = File.ReadAllBytes(Path.Combine(HalcyonDatabase.RepositoryRoot, "bin", "assets", "MaterialsAssetSet", "blank-material.llsd")),
            }, AssetRequestInfo.InternalRequest());
        }

        /// <summary>A viewer that records, for each object, the face materials in the extra parameters of every object update it is sent, and how many updates it was sent.</summary>
        private sealed class Watcher : IAsyncDisposable
        {
            public ViewerSession Viewer { get; private set; }
            private readonly Dictionary<UUID, List<(byte Face, UUID Asset)>> m_materials = new Dictionary<UUID, List<(byte, UUID)>>();
            private readonly Dictionary<UUID, int> m_updates = new Dictionary<UUID, int>();
            private readonly Dictionary<UUID, uint> m_local = new Dictionary<UUID, uint>();

            public static async Task<Watcher> Enter(ViewerAccount account)
            {
                Watcher watcher = new Watcher();
                watcher.Viewer = await ViewerSession.LogIn(World, account, prepare: client =>
                {
                    client.Network.RegisterCallback(PacketType.ObjectUpdate, (s, e) =>
                    {
                        foreach (ObjectUpdatePacket.ObjectDataBlock block in ((ObjectUpdatePacket)e.Packet).ObjectData)
                        {
                            PrimitiveBaseShape shape = new PrimitiveBaseShape { ExtraParams = block.ExtraParams };
                            lock (watcher.m_materials)
                            {
                                watcher.m_materials[block.FullID] = shape.GltfMaterials.Select(m => (m.Face, m.Asset)).ToList();
                                watcher.m_updates[block.FullID] = watcher.m_updates.TryGetValue(block.FullID, out int n) ? n + 1 : 1;
                                watcher.m_local[block.FullID] = block.ID;
                            }
                        }
                    });
                });
                // Arriving takes a moment: objects are sent to a viewer that has finished.
                await Task.Delay(3000);
                return watcher;
            }

            public bool HasSeen(UUID prim) { lock (m_materials) return m_materials.ContainsKey(prim); }

            public int Updates(UUID prim) { lock (m_materials) return m_updates.TryGetValue(prim, out int n) ? n : 0; }

            /// <summary>The face materials in the latest object update the viewer was sent for the prim, or null when it was sent none.</summary>
            public List<(byte Face, UUID Asset)> Materials(UUID prim) { lock (m_materials) return m_materials.TryGetValue(prim, out List<(byte, UUID)> list) ? list.ToList() : null; }

            public async Task WaitForMaterial(UUID prim, byte face, UUID asset, string what)
            {
                await LoginTests.WaitFor(() => Materials(prim)?.Any(m => m.Face == face && m.Asset == asset) == true, what);
            }

            public async ValueTask DisposeAsync() { await Viewer.DisposeAsync(); }
        }

        private static async Task<bool> Apply(ViewerSession viewer, UUID prim, int side, UUID asset, AssetMaterial gltfOverride = null)
        {
            return await viewer.Client.Objects.ApplyMaterialAsync(viewer.Client.Network.CurrentSim, prim, side, asset, gltfOverride);
        }

        /// <summary>A material the way the editor makes one: an item in the Textures folder naming a stored, checked asset of its own, with every right.</summary>
        private static async Task<(UUID Item, UUID Asset)> MakeMaterial(ViewerSession viewer, ViewerAccount account, float metallic)
        {
            AssetMaterial material = new AssetMaterial { MetallicFactor = metallic, RoughnessFactor = 0.75f };
            material.TextureIds[0] = World.AddTexture("pbr applied").FullID;
            var result = await viewer.Client.Inventory.CreateMaterialAsync(material, Unique("a material"), "test", Permissions.FullPermissions, FolderOfType(account, FolderType.Texture));
            Assert.That(result.Success, Is.True, result.Status + " " + result.Error);
            return (result.ItemID, result.AssetID);
        }

        /// <summary>Drops a material item into the object as a viewer's drag and drop does (a UDP <c>UpdateTaskInventory</c>), and waits for it to be in the contents.</summary>
        private static async Task DropIntoBox(ViewerSession viewer, Primitive box, ViewerAccount owner, UUID item, string name)
        {
            viewer.Client.Network.SendPacket(new UpdateTaskInventoryPacket
            {
                AgentData = new UpdateTaskInventoryPacket.AgentDataBlock { AgentID = viewer.Client.Self.AgentID, SessionID = viewer.Client.Self.SessionID },
                UpdateData = new UpdateTaskInventoryPacket.UpdateDataBlock { LocalID = box.LocalID, Key = 0 },
                InventoryData = new UpdateTaskInventoryPacket.InventoryDataBlock
                {
                    ItemID = item, FolderID = FolderOfType(owner, FolderType.Texture), CreatorID = owner.Id, OwnerID = owner.Id, GroupID = UUID.Zero,
                    BaseMask = Full, OwnerMask = Full, GroupMask = 0, EveryoneMask = 0, NextOwnerMask = Full, GroupOwned = false, TransactionID = UUID.Zero,
                    Type = (sbyte)AssetType.Material, InvType = MaterialInvType, Flags = 0, SaleType = 0, SalePrice = 0, Name = Utils.StringToBytes(name), Description = new byte[0], CreationDate = 0, CRC = 0,
                },
            });
            await LoginTests.WaitFor(() =>
            {
                OSDMap contents = (OSDMap)TaskContents(viewer, box.ID).GetAwaiter().GetResult().Body;
                return ((OSDArray)contents["contents"]).Cast<OSDMap>().Any(i => i["name"].AsString() == name);
            }, "the material to be in the object's contents", 15);
        }

        // ---- the owner applies a material and another viewer sees it

        [Test]
        public async Task AMaterialTheOwnerAppliesToFaceZeroReachesAnotherViewerInTheObjectUpdatesExtraParameters()
        {
            ViewerAccount alice = await World.CreateAccount();
            ViewerAccount bob = await World.CreateAccount();
            await using (Watcher observer = await Watcher.Enter(bob))
            await using (ViewerSession owner = await ViewerSession.LogIn(World, alice))
            {
                (_, UUID asset) = await MakeMaterial(owner, alice, 0.25f);
                Primitive cube = await RezBox(owner, alice);
                await LoginTests.WaitFor(() => observer.HasSeen(cube.ID), "the other viewer to be sent the cube");
                Assert.That(observer.Materials(cube.ID), Is.Empty, "a new cube has no PBR material");

                bool accepted = await Apply(owner, cube.ID, 0, asset);

                Assert.That(accepted, Is.True, World.Logs());
                await observer.WaitForMaterial(cube.ID, 0, asset, "the other viewer to be told face 0 has the material (extra parameter 0x80)");
                Assert.That(observer.Materials(cube.ID).Select(m => m.Face), Is.EqualTo(new byte[] { 0 }), "that face and no other");

                // Removing the material (the null id) takes it away from the face, in the other viewer's view too.
                Assert.That(await Apply(owner, cube.ID, 0, UUID.Zero), Is.True);
                await LoginTests.WaitFor(() => observer.Materials(cube.ID)?.Count == 0, "the other viewer to be told the face has no material");
            }
        }

        /// <summary>
        /// Takes the object into the owner's inventory, as a viewer's "Take" does, and reads it back from the asset the region stored: the region's own serialisation of the live object, so what the region holds is
        /// read without waiting for its five minute backup.
        /// </summary>
        private static async Task<Halcyon.Region.Framework.Scenes.SceneObjectGroup> TakeAndRead(ViewerSession viewer, ViewerAccount owner, Primitive prim)
        {
            UUID objects = new UUID(GodRezObjectTests.Scalar("SELECT folderID FROM inventoryfolders WHERE agentID = @a AND type = 6", owner));
            viewer.Client.Network.SendPacket(new DeRezObjectPacket
            {
                AgentData = new DeRezObjectPacket.AgentDataBlock { AgentID = viewer.Client.Self.AgentID, SessionID = viewer.Client.Self.SessionID },
                AgentBlock = new DeRezObjectPacket.AgentBlockBlock { GroupID = UUID.Zero, Destination = 4 /* take */, DestinationID = objects, TransactionID = UUID.Random(), PacketCount = 1, PacketNumber = 0 },
                ObjectData = new[] { new DeRezObjectPacket.ObjectDataBlock { ObjectLocalID = prim.LocalID } },
            });

            UUID asset = UUID.Zero;
            await LoginTests.WaitFor(() =>
            {
                string found = GodRezObjectTests.Scalar("SELECT assetID FROM inventoryitems WHERE avatarID = @a AND assetType = 6 LIMIT 1", owner);
                asset = string.IsNullOrEmpty(found) ? UUID.Zero : new UUID(found);
                return asset != UUID.Zero;
            }, "the taken cube in the owner's inventory");

            byte[] bytes = World.Assets.GetAsset(asset, AssetRequestInfo.InternalRequest()).Data;
            return new Halcyon.Region.Data.Thoosa.Engines.SerializationEngine().InventoryObjectSerializer.DeserializeGroupFromInventoryBytes(bytes);
        }

        [Test]
        public async Task TheOwnersOverrideIsStoredWithTheObjectAndReplacingAMaterialReplacesItsOverride()
        {
            ViewerAccount alice = await World.CreateAccount();
            ViewerAccount bob = await World.CreateAccount();
            await using (Watcher observer = await Watcher.Enter(bob))
            await using (ViewerSession owner = await ViewerSession.LogIn(World, alice))
            {
                (_, UUID first) = await MakeMaterial(owner, alice, 0.25f);
                (_, UUID second) = await MakeMaterial(owner, alice, 0.5f);
                Primitive cube = await RezBox(owner, alice);
                await LoginTests.WaitFor(() => observer.HasSeen(cube.ID), "the other viewer to be sent the cube");

                Assert.That(await Apply(owner, cube.ID, 1, first), Is.True);
                await observer.WaitForMaterial(cube.ID, 1, first, "the first material");

                // An override on a face that has a material: a base colour and a roughness, the way the PBR tab sends it (the face's whole override).
                AssetMaterial colour = new AssetMaterial { BaseColorFactor = new Color4(0.5f, 0.25f, 0.125f, 1f), RoughnessFactor = 0.5f };
                Assert.That(await owner.Client.Objects.SetMaterialOverrideAsync(owner.Client.Network.CurrentSim, cube.ID, 1, colour), Is.True);

                // Replacing the material replaces the override (none given): the second material is sent, and the override is gone.
                Assert.That(await Apply(owner, cube.ID, 1, second), Is.True);
                await observer.WaitForMaterial(cube.ID, 1, second, "the second material replaces the first");

                Assert.That(await owner.Client.Objects.SetMaterialOverrideAsync(owner.Client.Network.CurrentSim, cube.ID, 1, colour), Is.True);
                int sent = observer.Updates(cube.ID);
                await Task.Delay(1500);
                Assert.That(observer.Updates(cube.ID), Is.EqualTo(sent), "an override alone is not an object update (it is its own message: PbrOverrideTests)");

                Halcyon.Region.Framework.Scenes.SceneObjectGroup held = await TakeAndRead(owner, alice, cube);
                PrimitiveBaseShape shape = held.RootPart.Shape;
                Assert.That(shape.GltfMaterials.Select(m => (m.Face, m.Asset)), Is.EqualTo(new[] { ((byte)1, second) }), "the object holds the second material on face 1");
                GltfOverride record = shape.RenderMaterials.GetOverride(1);
                Assert.That(record, Is.Not.Null, "and the override the owner set after replacing it");
                Assert.That(record.BaseColor, Is.EqualTo(new[] { 0.5f, 0.25f, 0.125f, 1f }).Within(1e-6));
                Assert.That(record.Roughness, Is.EqualTo(0.5f).Within(1e-6));
                Assert.That(record.Metallic, Is.Null, "only what the viewer's override named");
                Assert.That(shape.RenderMaterials.GetOverrides().Count, Is.EqualTo(1));
            }
        }


        // ---- a stranger

        /// <summary>Returns when <paramref name="count"/> has not changed for 2 seconds (or after 30 seconds).</summary>
        private static async Task Settle(Func<int> count)
        {
            DateTime give = DateTime.UtcNow.AddSeconds(30), since = DateTime.UtcNow;
            int last = count();
            while (DateTime.UtcNow < give && DateTime.UtcNow - since < TimeSpan.FromSeconds(2))
            {
                await Task.Delay(100);
                int now = count();
                if (now != last)
                {
                    last = now;
                    since = DateTime.UtcNow;
                }
            }
        }

        [Test]
        public async Task AStrangersRequestOnAnotherCubeIsRefusedAndTheStrangersViewerIsSentTheCubeAsItIs()
        {
            ViewerAccount alice = await World.CreateAccount();
            ViewerAccount bob = await World.CreateAccount();
            ViewerAccount carol = await World.CreateAccount();
            await using (Watcher bystander = await Watcher.Enter(bob))
            await using (Watcher stranger = await Watcher.Enter(carol))
            await using (ViewerSession owner = await ViewerSession.LogIn(World, alice))
            {
                (_, UUID asset) = await MakeMaterial(owner, alice, 0.25f);
                Primitive cube = await RezBox(owner, alice);
                await LoginTests.WaitFor(() => bystander.HasSeen(cube.ID) && stranger.HasSeen(cube.ID), "both other viewers to be sent the cube");
                // A rez is followed by more updates of the cube (its properties, the owner's own edits); on a slow machine one was still on its way when the count below was taken and the
                // bystander's count rose "for a refused entry" (the second CI run). Count once nothing has arrived for a while.
                await Settle(() => bystander.Updates(cube.ID) + stranger.Updates(cube.ID));
                int bystanderBefore = bystander.Updates(cube.ID);
                int strangerBefore = stranger.Updates(cube.ID);

                bool accepted = await Apply(stranger.Viewer, cube.ID, 0, asset);

                Assert.That(accepted, Is.False, "Carol may not modify Alice's cube");
                await LoginTests.WaitFor(() => stranger.Updates(cube.ID) > strangerBefore, "the stranger's viewer to be sent the cube as it is (this puts its predicted state back)");
                await Task.Delay(1500);
                Assert.That(stranger.Materials(cube.ID), Is.Empty, "as it is: no material");
                Assert.That(bystander.Updates(cube.ID), Is.EqualTo(bystanderBefore), "no one else is sent anything for a refused entry");
                Assert.That(bystander.Materials(cube.ID), Is.Empty);
            }
        }

        [Test]
        public async Task AStrangerNamingTheOwnersMaterialIdOnTheStrangersOwnCubeIsRefused()
        {
            ViewerAccount alice = await World.CreateAccount();
            ViewerAccount carol = await World.CreateAccount();
            await using (ViewerSession owner = await ViewerSession.LogIn(World, alice))
            await using (Watcher stranger = await Watcher.Enter(carol))
            {
                (_, UUID asset) = await MakeMaterial(owner, alice, 0.25f);
                Primitive carolsCube = await RezBox(stranger.Viewer, carol);

                bool accepted = await Apply(stranger.Viewer, carolsCube.ID, 0, asset);

                Assert.That(accepted, Is.False, "an asset id alone is not a right: it is in no face of Carol's cube, no item of its contents and no item of her inventory");
                await Task.Delay(1000);
                Assert.That(stranger.Materials(carolsCube.ID) ?? new List<(byte, UUID)>(), Is.Empty);
            }
        }

        // ---- a material that is not free goes into the object first

        [Test]
        public async Task ACopyOnlyMaterialIsRefusedFromTheInventoryAndAcceptedOnceItIsInTheCubesContents()
        {
            ViewerAccount alice = await World.CreateAccount();
            // A stored, checked material and an item of Alice's that names it with copy and move but not modify and transfer: the viewer puts such an item in the object before it applies it.
            AssetMaterial material = new AssetMaterial { MetallicFactor = 0.125f, RoughnessFactor = 0.75f };
            Assert.That(GltfMaterialDocument.TryReadJson(material.ToJson(), out GltfMaterialValues values, out string reason), Is.True, reason);
            AssetBase stored = World.AddAsset(AssetType.Material, GltfMaterialDocument.ToAssetBytes(values), "copy only material");
            string name = Unique("copy only material");
            UUID item = Seed(alice, FolderType.Texture, stored.FullID, AssetType.Material, (InventoryType)MaterialInvType, name, Full, C | V, Full);
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                Primitive cube = await RezBox(viewer, alice);

                Assert.That(await Apply(viewer, cube.ID, 0, stored.FullID), Is.False, "copy and move without modify and transfer: it must go into the object first");

                await DropIntoBox(viewer, cube, alice, item, name);
                Assert.That(await Apply(viewer, cube.ID, 0, stored.FullID), Is.True, "an item of that asset is in the contents of the cube");
            }
        }

        // ---- the material stays

        [Test]
        public async Task AfterTheOwnerLogsOutAndInFaceZeroStillHasTheMaterial()
        {
            ViewerAccount alice = await World.CreateAccount();
            ViewerAccount bob = await World.CreateAccount();
            UUID asset, prim;
            await using (Watcher observer = await Watcher.Enter(bob))
            {
                await using (ViewerSession owner = await ViewerSession.LogIn(World, alice))
                {
                    (_, asset) = await MakeMaterial(owner, alice, 0.25f);
                    Primitive cube = await RezBox(owner, alice);
                    prim = cube.ID;
                    Assert.That(await Apply(owner, prim, 0, asset), Is.True);
                    await LoginTests.WaitFor(() => observer.HasSeen(prim), "the other viewer to be sent the cube");
                }

                await using (Watcher again = await Watcher.Enter(alice))
                {
                    await LoginTests.WaitFor(() => again.HasSeen(prim), "the owner, back, to be sent the cube");
                    Assert.That(again.Materials(prim).Select(m => (m.Face, m.Asset)), Is.EqualTo(new[] { ((byte)0, asset) }), "the material is still on face 0");
                }
                Assert.That(observer.Materials(prim).Select(m => (m.Face, m.Asset)), Is.EqualTo(new[] { ((byte)0, asset) }));
            }
        }
    }
}
