using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Cache;
using Halcyon.Region.CoreModules.World.LightShare;
using LibreMetaverse;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// The inventory look-up behind "an item of the agent's own names this settings asset" (<see cref="CachedUserInfo.HasItemWithAsset"/>), against a stubbed inventory storage: the settings folders are read
    /// first and the rest only when they do not hold it, another owner's item never counts, an item the rule refuses does not count, and a storage failure is a no.
    /// </summary>
    [TestFixture]
    public class SettingsItemLookupTests
    {
        private readonly UUID m_agent = UUID.Random();
        private readonly UUID m_asset = UUID.Random();
        private IInventoryStorage m_storage;
        private ICheckedInventoryStorage m_checked;
        private CachedUserInfo m_user;
        private InventoryFolderBase m_settingsFolder;
        private InventoryFolderBase m_otherFolder;

        [SetUp]
        public void SetUp()
        {
            m_items.Clear();
            m_read.Clear();
            m_storage = Substitute.For<IInventoryStorage>();
            m_checked = new CheckedInventoryStorage(m_storage);
            m_user = new CachedUserInfo(null, new UserProfileData { ID = m_agent }, new List<FriendListItem>());
            m_settingsFolder = new InventoryFolderBase(UUID.Random(), "Settings", m_agent, (short)AssetType.Settings, UUID.Random(), 1);
            m_otherFolder = new InventoryFolderBase(UUID.Random(), "Stuff", m_agent, (short)AssetType.Unknown, UUID.Random(), 1);
            m_storage.GetAllFolders(m_agent).Returns(new List<InventoryFolderBase> { m_settingsFolder, m_otherFolder });
        }

        private InventoryItemBase Item(UUID owner, UUID asset, int assetType = (int)AssetType.Settings)
        {
            return new InventoryItemBase(UUID.Random(), owner) { AssetType = assetType, InvType = (int)InventoryType.Settings, AssetID = asset, CurrentPermissions = (uint)PermissionMask.All, CreatorId = m_agent.ToString() };
        }

        private bool Has() { return m_user.HasItemWithAsset(m_checked, m_asset, (int)AssetType.Settings, item => SettingsAssetUse.ItemMayBeUsed(item, m_agent)); }

        private readonly Dictionary<UUID, List<InventoryItemBase>> m_items = new Dictionary<UUID, List<InventoryItemBase>>();
        private readonly List<UUID> m_read = new List<UUID>();

        /// <summary>What the stubbed storage holds in a folder; the folders asked for are noted in <c>m_read</c>.</summary>
        private void Holds(InventoryFolderBase folder, params InventoryItemBase[] items)
        {
            m_items[folder.ID] = items.ToList();
            m_storage.GetItemsInFolders(Arg.Any<IEnumerable<UUID>>()).Returns(call =>
            {
                List<UUID> ids = call.Arg<IEnumerable<UUID>>().ToList();
                m_read.AddRange(ids);
                return ids.SelectMany(id => m_items.TryGetValue(id, out List<InventoryItemBase> list) ? list : new List<InventoryItemBase>()).ToList();
            });
        }

        [Test]
        public void AnItemInTheSettingsFolderIsFoundWithoutReadingTheOtherFolders()
        {
            Holds(m_settingsFolder, Item(m_agent, m_asset));
            Holds(m_otherFolder, Item(m_agent, UUID.Random()));

            Assert.That(Has(), Is.True);
            Assert.That(m_read, Is.EqualTo(new[] { m_settingsFolder.ID }));
        }

        [Test]
        public void AnItemInAnyOtherFolderIsFoundToo()
        {
            Holds(m_settingsFolder);
            Holds(m_otherFolder, Item(m_agent, m_asset));

            Assert.That(Has(), Is.True);
            Assert.That(m_read, Is.EqualTo(new[] { m_settingsFolder.ID, m_otherFolder.ID }));
        }

        [Test]
        public void NoItemNamingTheAssetIsNo()
        {
            Holds(m_otherFolder, Item(m_agent, UUID.Random()));

            Assert.That(Has(), Is.False);
        }

        [Test]
        public void AnotherOwnersItemNeverCounts()
        {
            Holds(m_settingsFolder, Item(UUID.Random(), m_asset));

            Assert.That(Has(), Is.False, "the checked storage drops items the user does not own");
        }

        [Test]
        public void AnItemThatIsNotOfTheAssetTypeOrNotAllowedByTheRuleDoesNotCount()
        {
            InventoryItemBase notTransferable = Item(m_agent, m_asset);
            notTransferable.CurrentPermissions = (uint)PermissionMask.Copy;
            notTransferable.CreatorId = UUID.Random().ToString();
            Holds(m_settingsFolder, Item(m_agent, m_asset, (int)AssetType.Texture), notTransferable);

            Assert.That(Has(), Is.False);
        }

        [Test]
        public void AStorageFailureIsNoAndNotAnException()
        {
            m_storage.GetAllFolders(m_agent).Returns(_ => throw new InvalidOperationException("database down"));

            Assert.That(Has(), Is.False);
        }
    }
}
