using Halcyon.Framework;
using Halcyon.Phlox.Types;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>A script that rezzes an object whose asset cannot be read gets an empty key, and the debug channel names the item and the asset.</summary>
    [TestFixture]
    public class LslRezDamagedAssetTests : LslGapFixture
    {
        [Test]
        public void TheKeyIsEmptyAndTheDebugChannelNamesTheItemAndTheAsset()
        {
            SceneObjectPart host = Host();
            host.ParentGroup.AbsolutePosition = new Vector3(100f, 100f, 40f);
            World.AddNewSceneObject(host.ParentGroup, false);

            AssetBase asset = new AssetBase { FullID = UUID.Random(), Name = "a", Description = "", Type = (sbyte)AssetType.Object, Data = new byte[] { 0x91, 0x12, 0xF3, 0x07 } };
            World.CommsManager.AssetCache.AddAsset(asset, AssetRequestInfo.InternalRequest());
            uint all = (uint)PermissionMask.All;
            host.Inventory.AddInventoryItem(new TaskInventoryItem
            {
                ItemID = UUID.Random(), AssetID = asset.FullID, Name = "Broken Chair", OwnerID = Owner, CreatorID = Owner, ParentID = host.UUID, ParentPartID = host.UUID,
                Type = (int)AssetType.Object, InvType = (int)InventoryType.Object, BasePermissions = all, CurrentPermissions = all, NextPermissions = all,
            }, false, false);

            ApiFor(host).llRezObjectWithParams("Broken Chair", new LSLList(new object[0]));

            Assert.That(Engine.SysReturns, Has.Count.EqualTo(1), "the script is let go once");
            Assert.That(Engine.SysReturns[0].Value, Is.EqualTo(string.Empty));
            Assert.That(Say.Debug, Has.Some.Contains("Broken Chair").And.Contains(asset.FullID.ToString()).And.Contains("damaged"));
        }
    }
}
