using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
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
    /// PBR material items and saving (handoff brief 17 stage c, ADR 0042 point 6, docs/pbr-materials.md "Material items and saving"): a new material item names the blank material, and
    /// <c>UpdateMaterialAgentInventory</c> and <c>UpdateMaterialTaskInventory</c> replace the asset of an item with the checked, rewritten document a viewer uploads. The inventory type of a
    /// material is 26 (<c>IT_MATERIAL</c>), its asset type 57 (<c>AT_MATERIAL</c>): llinventorytype.h, the table's "57 AT_MATERIAL" row.
    /// </summary>
    [TestFixture]
    public class PbrMaterialInventoryTests
    {
        private const sbyte MaterialInvType = 26;

        [OneTimeSetUp]
        public void StoreTheBlankMaterial()
        {
            // The test simulators leave the default asset sets out (loading them is slow): the blank material is stored from the shipped file, under the id the shipped list gives it.
            string root = HalcyonDatabase.RepositoryRoot;
            World.Assets.AddAsset(new AssetBase
            {
                FullID = GltfMaterialDocument.BlankAssetId, Name = "Blank Material", Type = (sbyte)AssetType.Material,
                Data = File.ReadAllBytes(Path.Combine(root, "bin", "assets", "MaterialsAssetSet", "blank-material.llsd")),
            }, AssetRequestInfo.InternalRequest());
        }

        /// <summary>The UDP <c>CreateInventoryItem</c> a viewer sends for a material: asset type 57, inventory type 26 (the inventory's "New Material" sends no transaction id, the editor a generated one).</summary>
        private static async Task<(UUID Item, UUID Asset)> CreateMaterialItem(ViewerSession viewer, ViewerAccount account, string name, UUID transaction, sbyte assetType = (sbyte)AssetType.Material, sbyte invType = MaterialInvType)
        {
            UUID told = UUID.Zero, toldAsset = UUID.Zero;
            viewer.Client.Network.RegisterCallback(PacketType.UpdateCreateInventoryItem, (s, e) =>
            {
                foreach (var data in ((UpdateCreateInventoryItemPacket)e.Packet).InventoryData)
                {
                    if (Utils.BytesToString(data.Name).TrimEnd('\0') == name)
                    {
                        told = data.ItemID;
                        toldAsset = data.AssetID;
                    }
                }
            });
            viewer.Client.Network.SendPacket(new CreateInventoryItemPacket
            {
                AgentData = new CreateInventoryItemPacket.AgentDataBlock { AgentID = viewer.Client.Self.AgentID, SessionID = viewer.Client.Self.SessionID },
                InventoryBlock = new CreateInventoryItemPacket.InventoryBlockBlock
                {
                    CallbackID = 11, FolderID = FolderOfType(account, FolderType.Texture), TransactionID = transaction, NextOwnerMask = Full,
                    Type = assetType, InvType = invType, WearableType = 0, Name = Utils.StringToBytes(name), Description = Utils.StringToBytes("(No Description)"),
                },
            });
            await Task.Delay(2500);
            return (told, toldAsset);
        }

        [TestCase(false, TestName = "ANewMaterialMadeWithNoTransactionNamesTheBlankMaterial")]
        [TestCase(true, TestName = "ANewMaterialMadeWithAGeneratedTransactionNamesTheBlankMaterialToo")]
        public async Task ANewMaterialItemNamesTheBlankMaterialWhateverTheTransactionSays(bool generated)
        {
            ViewerAccount alice = await World.CreateAccount();
            string name = Unique("new material");
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                (UUID told, UUID toldAsset) = await CreateMaterialItem(viewer, alice, name, generated ? UUID.Random() : UUID.Zero);

                Row made = Items(alice).SingleOrDefault(i => i.Name == name);
                Assert.That(made, Is.Not.Null, "the item was made (a generated transaction id must not wait for a UDP upload that never comes)");
                Assert.That(made.Asset, Is.EqualTo(GltfMaterialDocument.BlankAssetId), "it names the blank material");
                Assert.That(told, Is.EqualTo(made.Id), "the viewer was told of the item");
                Assert.That(toldAsset, Is.EqualTo(GltfMaterialDocument.BlankAssetId), "and of its asset");
                Assert.That(Scalar("SELECT invType FROM inventoryitems WHERE inventoryID = @i", ("@i", made.Id.ToString())), Is.EqualTo((int)MaterialInvType));
                Assert.That(Scalar("SELECT assetType FROM inventoryitems WHERE inventoryID = @i", ("@i", made.Id.ToString())), Is.EqualTo((int)AssetType.Material));
            }
        }

        [TestCase((sbyte)0, TestName = "AMaterialAssetTypeWithATextureInventoryTypeIsRefused")]
        [TestCase((sbyte)-1, TestName = "AMaterialAssetTypeWithAnUnknownInventoryTypeIsRefused")]
        [TestCase((sbyte)57, TestName = "AMaterialAssetTypeWithInventoryType57IsRefused")]
        public async Task AMaterialItemOfTheWrongInventoryTypeIsRefused(sbyte invType)
        {
            ViewerAccount alice = await World.CreateAccount();
            string name = Unique("wrong inventory type");
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                (UUID told, _) = await CreateMaterialItem(viewer, alice, name, UUID.Zero, invType: invType);

                Assert.That(Items(alice).Any(i => i.Name == name), Is.False, "no item");
                Assert.That(told, Is.EqualTo(UUID.Zero), "and the viewer was told of none");
            }
        }
    }
}
