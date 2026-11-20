using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.LightShare;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>Halcyon's rule for which inventory items let an agent name a settings asset when setting an environment (docs/environment.md, "Which assets a set may name").</summary>
    [TestFixture]
    public class SettingsAssetUseTests
    {
        private readonly UUID m_agent = UUID.Random();
        private readonly UUID m_other = UUID.Random();

        private InventoryItemBase Item(UUID owner, uint current, UUID creator, int assetType = (int)AssetType.Settings, int invType = (int)InventoryType.Settings)
        {
            return new InventoryItemBase(UUID.Random(), owner)
            {
                AssetType = assetType,
                InvType = invType,
                AssetID = UUID.Random(),
                CurrentPermissions = current,
                CreatorId = creator.ToString(),
            };
        }

        private const uint Transferable = (uint)(PermissionMask.Transfer | PermissionMask.Copy | PermissionMask.Modify);
        private const uint NoTransfer = (uint)(PermissionMask.Copy | PermissionMask.Modify);

        [Test]
        public void AnItemOfTheAgentsOwnThatCanBeTransferredMayBeUsed()
        {
            Assert.That(SettingsAssetUse.ItemMayBeUsed(Item(m_agent, Transferable, m_other), m_agent), Is.True);
        }

        [Test]
        public void AnItemSomeoneElseOwnsMayNotBeUsed()
        {
            Assert.That(SettingsAssetUse.ItemMayBeUsed(Item(m_other, Transferable, m_agent), m_agent), Is.False);
            Assert.That(SettingsAssetUse.ItemMayBeUsed(null, m_agent), Is.False);
        }

        [Test]
        public void ANoTransferItemMayBeUsedOnlyByItsCreator()
        {
            Assert.That(SettingsAssetUse.ItemMayBeUsed(Item(m_agent, NoTransfer, m_other), m_agent), Is.False, "given to the agent no-transfer: not to be shown to a region");
            Assert.That(SettingsAssetUse.ItemMayBeUsed(Item(m_agent, NoTransfer, m_agent), m_agent), Is.True, "the agent made it");
        }

        [Test]
        public void OnlyASettingsItemCounts()
        {
            Assert.That(SettingsAssetUse.ItemMayBeUsed(Item(m_agent, Transferable, m_agent, (int)AssetType.Texture, (int)InventoryType.Texture), m_agent), Is.False);
            Assert.That(SettingsAssetUse.ItemMayBeUsed(Item(m_agent, Transferable, m_agent, (int)AssetType.Settings, (int)InventoryType.Notecard), m_agent), Is.False);
        }
    }
}
