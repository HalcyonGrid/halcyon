using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Halcyon.Configuration;
using InWorldz.Testing;
using LibreMetaverse;
using NUnit.Framework;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.Agent.BotManager;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.Framework.Scenes.Serialization;

namespace OpenSim.Region.FrameworkTests.CoreModules
{
    /// <summary>
    /// Saved bot outfits made from items of a prim's inventory (brief 23 item 6; HalcyonGrid/phlox#9): what the bot manager
    /// stores for botOutfitAdd, botOutfitRemove and botOutfitSaveAs, and the limit on the outfits an owner may keep. The
    /// checks that need the script's prim (the item is in it, the owner's, copyable) are the LSL function's, and are tested
    /// with it in Halcyon.Scripting.Tests.
    /// </summary>
    [TestFixture]
    public class BotOutfitTests
    {
        private Scene m_scene;
        private TestCommunicationsManager m_comms;
        private BotManager m_manager;
        private UUID m_owner;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(9205, 1000, 1000);
            m_comms = (TestCommunicationsManager)m_scene.CommsManager;
            m_owner = UUID.Random();
            m_manager = Manager(null);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private BotManager Manager(Action<IConfig> settings)
        {
            var source = new ConfigSource();
            IConfig bots = source.AddConfig("BotSettings");
            settings?.Invoke(bots);
            var manager = new BotManager();
            manager.Initialize(m_scene, source);
            return manager;
        }

        private void SaveOutfit(string name, params AvatarAttachment[] attachments)
        {
            var outfit = new AvatarAppearance(m_owner);
            outfit.SetAttachments(attachments.ToList());
            m_comms.Outfits.AddOrUpdateBotOutfit(m_owner, name, outfit);
        }

        private AssetBase ObjectAsset(string name = "Wings", Action<SceneObjectPart> change = null)
        {
            SceneObjectPart part = SceneUtil.RandomSOP(name, 1);
            part.BaseMask = part.OwnerMask = part.NextOwnerMask = (uint)PermissionMask.All;
            change?.Invoke(part);
            var group = new SceneObjectGroup(part);
            var asset = new AssetBase(UUID.Random(), name)
            {
                Type = (sbyte)AssetType.Object,
                Data = Utils.StringToBytes(SceneObjectSerializer.ToOriginalXmlFormat(group, StopScriptReason.None)),
            };
            m_scene.CommsManager.AssetCache.AddAsset(asset, AssetRequestInfo.InternalRequest());
            return asset;
        }

        private AssetBase WearableAsset(int type, AssetType assetType = AssetType.Clothing, bool withType = true)
        {
            string text = "LLWearable version 22\nA shirt\n\n\tpermissions 0\n\t{\n\t\tbase_mask\t7fffffff\n\t}\n"
                + (withType ? "type " + type + "\n" : "")
                + "parameters 0\ntextures 0\n";
            var asset = new AssetBase(UUID.Random(), "wearable") { Type = (sbyte)assetType, Data = Encoding.UTF8.GetBytes(text) };
            m_scene.CommsManager.AssetCache.AddAsset(asset, AssetRequestInfo.InternalRequest());
            return asset;
        }

        private BotOutfitResult Add(string outfit, string item, AssetBase asset, int point, out string reason)
        {
            return m_manager.AddOutfitItem(m_owner, outfit, UUID.Random(), item, asset.FullID, point, out reason);
        }

        private List<AvatarAttachment> Attachments(string outfit)
        {
            return m_comms.Outfits.GetBotOutfit(m_owner, outfit).GetAttachments().OrderBy(a => a.AttachPoint).ToList();
        }

        [Test]
        public void AnObjectIsAddedToAnOutfitByItsAssetAndNothingIsCopied()
        {
            SaveOutfit("Guard", new AvatarAttachment(2, UUID.Random(), UUID.Random()));
            AssetBase wings = ObjectAsset();
            UUID item = UUID.Random();

            var result = m_manager.AddOutfitItem(m_owner, "Guard", item, "Wings", wings.FullID, 6, out string reason);

            Assert.That(result, Is.EqualTo(BotOutfitResult.Success), reason);
            Assert.That(reason, Is.Null);
            List<AvatarAttachment> attachments = Attachments("Guard");
            Assert.That(attachments, Has.Count.EqualTo(2), "the attachment the outfit had stays");
            Assert.That(attachments[0].Source, Is.EqualTo(AvatarAttachment.SourceOwnerInventory));
            Assert.That(attachments[1].Source, Is.EqualTo(AvatarAttachment.SourcePrimAsset));
            Assert.That(attachments[1].Name, Is.EqualTo("Wings"));
            Assert.That(attachments[1].AssetID, Is.EqualTo(wings.FullID));
            Assert.That(attachments[1].ItemID, Is.EqualTo(item));
            Assert.That(attachments[1].AttachPoint, Is.EqualTo(6));
        }

        [Test]
        public void AddingAnItemWhoseNameIsAlreadyThereReplacesIt()
        {
            SaveOutfit("Guard");
            AssetBase first = ObjectAsset("Wings"), second = ObjectAsset("Wings");

            Add("Guard", "Wings", first, 6, out _);
            var result = Add("Guard", "Wings", second, 7, out string reason);

            Assert.That(result, Is.EqualTo(BotOutfitResult.Success), reason);
            AvatarAttachment only = Attachments("Guard").Single();
            Assert.That(only.AssetID, Is.EqualTo(second.FullID));
            Assert.That(only.AttachPoint, Is.EqualTo(7));
        }

        [Test]
        public void TwoDifferentItemsMayShareAnAttachmentPoint()
        {
            SaveOutfit("Guard");

            Add("Guard", "Wings", ObjectAsset("Wings"), 6, out _);
            Add("Guard", "Halo", ObjectAsset("Halo"), 6, out _);

            Assert.That(Attachments("Guard").Select(a => a.Name), Is.EquivalentTo(new[] { "Wings", "Halo" }));
        }

        [Test]
        public void AttachPointZeroIsKeptAndMeansTheObjectsOwnDefault()
        {
            SaveOutfit("Guard");

            Add("Guard", "Wings", ObjectAsset(), 0, out _);

            Assert.That(Attachments("Guard").Single().AttachPoint, Is.EqualTo(0));
        }

        [TestCase(-1)]
        [TestCase(31)]
        [TestCase(38)]
        [TestCase(56)]
        [TestCase(1000)]
        public void ABotCannotWearAHudAndNoOtherPointIsMadeUp(int point)
        {
            SaveOutfit("Guard");

            var result = Add("Guard", "Wings", ObjectAsset(), point, out string reason);

            Assert.That(result, Is.EqualTo(BotOutfitResult.Error));
            Assert.That(reason, Does.Contain("attachment point"));
            Assert.That(Attachments("Guard"), Is.Empty);
        }

        [Test]
        public void AnOutfitThatDoesNotExistIsNotCreatedByAddingToIt()
        {
            int writes = m_comms.Outfits.Writes;

            var result = Add("Nobody", "Wings", ObjectAsset(), 6, out string reason);

            Assert.That(result, Is.EqualTo(BotOutfitResult.NotFound));
            Assert.That(reason, Does.Contain("outfit"));
            Assert.That(m_comms.Outfits.Writes, Is.EqualTo(writes));
            Assert.That(m_comms.Outfits.GetBotOutfitsByOwner(m_owner), Is.Empty);
        }

        [Test]
        public void AnOutfitOfAnotherOwnerIsNotFoundForThisOne()
        {
            UUID other = UUID.Random();
            m_comms.Outfits.AddOrUpdateBotOutfit(other, "Guard", new AvatarAppearance(other));

            var result = Add("Guard", "Wings", ObjectAsset(), 6, out _);

            Assert.That(result, Is.EqualTo(BotOutfitResult.NotFound));
            Assert.That(m_comms.Outfits.GetBotOutfit(other, "Guard").GetAttachments(), Is.Empty);
        }

        [Test]
        public void AnAssetThatIsNeitherAnObjectNorAWearableIsRefused()
        {
            SaveOutfit("Guard");
            var texture = new AssetBase(UUID.Random(), "texture") { Type = (sbyte)AssetType.Texture, Data = new byte[] { 1, 2, 3 } };
            m_scene.CommsManager.AssetCache.AddAsset(texture, AssetRequestInfo.InternalRequest());

            var result = Add("Guard", "Picture", texture, 6, out string reason);

            Assert.That(result, Is.EqualTo(BotOutfitResult.Error));
            Assert.That(reason, Does.Contain("clothing").And.Contain("object"));
        }

        [Test]
        public void AnAssetThatIsNotInTheStoreIsRefused()
        {
            SaveOutfit("Guard");

            var result = m_manager.AddOutfitItem(m_owner, "Guard", UUID.Random(), "Wings", UUID.Random(), 6, out string reason);

            Assert.That(result, Is.EqualTo(BotOutfitResult.Error));
            Assert.That(reason, Does.Contain("asset"));
        }

        [Test]
        public void AnObjectAssetThatIsNotAnObjectIsRefusedNotThrown()
        {
            SaveOutfit("Guard");
            var junk = new AssetBase(UUID.Random(), "junk") { Type = (sbyte)AssetType.Object, Data = Encoding.UTF8.GetBytes("this is not an object") };
            m_scene.CommsManager.AssetCache.AddAsset(junk, AssetRequestInfo.InternalRequest());

            BotOutfitResult result = BotOutfitResult.Success;
            string reason = null;
            Assert.DoesNotThrow(() => result = Add("Guard", "Junk", junk, 6, out reason));

            Assert.That(result, Is.EqualTo(BotOutfitResult.Error));
            Assert.That(reason, Does.Contain("object"));
        }

        [Test]
        public void AnObjectThatCannotBeCopiedIsRefusedWhateverItsItemSaid()
        {
            SaveOutfit("Guard");
            AssetBase noCopy = ObjectAsset("Sealed", part =>
            {
                uint mask = (uint)(PermissionMask.All & ~PermissionMask.Copy);
                part.BaseMask = mask;
                part.OwnerMask = mask;
                part.NextOwnerMask = mask;
            });

            var result = Add("Guard", "Sealed", noCopy, 6, out string reason);

            Assert.That(result, Is.EqualTo(BotOutfitResult.Error));
            Assert.That(reason, Does.Contain("copied"));
            Assert.That(Attachments("Guard"), Is.Empty);
        }

        [Test]
        public void AnObjectHeavierThanTheOutfitLimitIsRefused()
        {
            m_manager = Manager(settings => settings.Set("MaxLandImpactAllowedByBotOutfitAttachments", 0));
            SaveOutfit("Guard");

            var result = Add("Guard", "Wings", ObjectAsset(), 6, out string reason);

            Assert.That(result, Is.EqualTo(BotOutfitResult.Error));
            Assert.That(reason, Does.Contain("land impact"));
        }

        [Test]
        public void AWearableReplacesTheOutfitsWearableOfItsType()
        {
            SaveOutfit("Guard");
            AssetBase shirt = WearableAsset(AvatarWearable.SHIRT);
            UUID item = UUID.Random();

            var result = m_manager.AddOutfitItem(m_owner, "Guard", item, "Shirt", shirt.FullID, 0, out string reason);

            Assert.That(result, Is.EqualTo(BotOutfitResult.Success), reason);
            AvatarWearable worn = m_comms.Outfits.GetBotOutfit(m_owner, "Guard").GetWearableOfType(AvatarWearable.SHIRT);
            Assert.That(worn.AssetID, Is.EqualTo(shirt.FullID));
            Assert.That(worn.ItemID, Is.EqualTo(item));

            AssetBase second = WearableAsset(AvatarWearable.SHIRT);
            m_manager.AddOutfitItem(m_owner, "Guard", UUID.Random(), "Other shirt", second.FullID, 0, out _);
            Assert.That(m_comms.Outfits.GetBotOutfit(m_owner, "Guard").GetWearableOfType(AvatarWearable.SHIRT).AssetID, Is.EqualTo(second.FullID));
            Assert.That(Attachments("Guard"), Is.Empty, "a wearable is not an attachment");
        }

        [Test]
        public void ABodyPartIsAWearableToo()
        {
            SaveOutfit("Guard");
            AssetBase skin = WearableAsset(AvatarWearable.SKIN, AssetType.Bodypart);

            var result = m_manager.AddOutfitItem(m_owner, "Guard", UUID.Random(), "Skin", skin.FullID, 0, out string reason);

            Assert.That(result, Is.EqualTo(BotOutfitResult.Success), reason);
            Assert.That(m_comms.Outfits.GetBotOutfit(m_owner, "Guard").GetWearableOfType(AvatarWearable.SKIN).AssetID, Is.EqualTo(skin.FullID));
        }

        [Test]
        public void AWearableAssetWithNoTypeOrAnImpossibleOneIsRefused()
        {
            SaveOutfit("Guard");

            var noType = m_manager.AddOutfitItem(m_owner, "Guard", UUID.Random(), "Odd", WearableAsset(0, withType: false).FullID, 0, out string reason1);
            var tooHigh = m_manager.AddOutfitItem(m_owner, "Guard", UUID.Random(), "Odd", WearableAsset(99).FullID, 0, out string reason2);

            Assert.That(noType, Is.EqualTo(BotOutfitResult.Error));
            Assert.That(reason1, Does.Contain("type"));
            Assert.That(tooHigh, Is.EqualTo(BotOutfitResult.Error));
            Assert.That(reason2, Does.Contain("type"));
        }

        [Test]
        public void RemovingAnAttachmentByNameLeavesTheRest()
        {
            SaveOutfit("Guard");
            Add("Guard", "Wings", ObjectAsset("Wings"), 6, out _);
            Add("Guard", "Halo", ObjectAsset("Halo"), 6, out _);

            var result = m_manager.RemoveOutfitItem(m_owner, "Guard", "Wings", out string reason);

            Assert.That(result, Is.EqualTo(BotOutfitResult.Success), reason);
            Assert.That(Attachments("Guard").Single().Name, Is.EqualTo("Halo"));
        }

        [Test]
        public void RemovingWhatIsNotThereIsNotFoundAndWritesNothing()
        {
            SaveOutfit("Guard", new AvatarAttachment(2, UUID.Random(), UUID.Random()));
            int writes = m_comms.Outfits.Writes;

            var missing = m_manager.RemoveOutfitItem(m_owner, "Guard", "Wings", out string reason);
            var noOutfit = m_manager.RemoveOutfitItem(m_owner, "Nobody", "Wings", out string reason2);

            Assert.That(missing, Is.EqualTo(BotOutfitResult.NotFound));
            Assert.That(reason, Does.Contain("Wings"));
            Assert.That(noOutfit, Is.EqualTo(BotOutfitResult.NotFound));
            Assert.That(reason2, Does.Contain("outfit"));
            Assert.That(m_comms.Outfits.Writes, Is.EqualTo(writes));
            Assert.That(Attachments("Guard"), Has.Count.EqualTo(1));
        }

        [Test]
        public void AnAttachmentSavedWithoutANameCannotBeRemovedByOne()
        {
            SaveOutfit("Guard", new AvatarAttachment(2, UUID.Random(), UUID.Random()));

            var result = m_manager.RemoveOutfitItem(m_owner, "Guard", "", out _);

            Assert.That(result, Is.EqualTo(BotOutfitResult.Error), "an empty name matches nothing: it is refused, not a wildcard");
            Assert.That(Attachments("Guard"), Has.Count.EqualTo(1));
        }

        [Test]
        public void AWearableCannotBeRemovedOnlyReplaced()
        {
            SaveOutfit("Guard");
            AssetBase shirt = WearableAsset(AvatarWearable.SHIRT);
            m_manager.AddOutfitItem(m_owner, "Guard", UUID.Random(), "Shirt", shirt.FullID, 0, out _);

            var result = m_manager.RemoveOutfitItem(m_owner, "Guard", "Shirt", out _);

            Assert.That(result, Is.EqualTo(BotOutfitResult.NotFound));
            Assert.That(m_comms.Outfits.GetBotOutfit(m_owner, "Guard").GetWearableOfType(AvatarWearable.SHIRT).AssetID, Is.EqualTo(shirt.FullID));
        }

        [Test]
        public void TheLimitStopsANewNameAndNotAnOverwrite()
        {
            m_manager = Manager(settings => settings.Set("MaximumNumberOfBotOutfits", 2));
            SaveOutfit("One");
            SaveOutfit("Two");

            Assert.That(m_manager.CheckOutfitLimit(m_owner, "Three", out string reason), Is.False);
            Assert.That(reason, Does.Contain("2"));
            Assert.That(m_manager.CheckOutfitLimit(m_owner, "Two", out string reason2), Is.True, "replacing an outfit adds none");
            Assert.That(reason2, Is.Null);
        }

        [Test]
        public void TheLimitIsPerOwnerAndFortyByDefault()
        {
            UUID other = UUID.Random();
            for (int i = 0; i < 40; i++)
                m_comms.Outfits.AddOrUpdateBotOutfit(other, "Outfit " + i, new AvatarAppearance(other));

            Assert.That(m_manager.CheckOutfitLimit(other, "One more", out string reason), Is.False);
            Assert.That(reason, Does.Contain("40"));
            Assert.That(m_manager.CheckOutfitLimit(m_owner, "First", out _), Is.True, "another owner's outfits do not count");
        }

        [Test]
        public void ACaseVariantOfAnExistingNameReplacesItAsTheDatabaseDoesSoItAddsNone()
        {
            m_manager = Manager(settings => settings.Set("MaximumNumberOfBotOutfits", 1));
            SaveOutfit("guard");

            Assert.That(m_manager.CheckOutfitLimit(m_owner, "Guard", out _), Is.True);
            Assert.That(m_manager.CheckOutfitLimit(m_owner, "Other", out _), Is.False);
        }

        [Test]
        public void ALiveBotsAppearanceBecomesAnOutfitWithItsOwnItemIdsBack()
        {
            UUID bot = UUID.Random(), item = UUID.Random(), primItem = UUID.Random(), primAsset = UUID.Random(), liveObject = UUID.Random();
            var live = new AvatarAppearance(bot) { IsBotAppearance = true };
            live.SetWearable(new AvatarWearable(AvatarWearable.SHIRT, item ^ bot, UUID.Random()));
            live.SetAttachments(new List<AvatarAttachment>
            {
                new AvatarAttachment(2, item ^ bot, liveObject) { Name = "Hat" },
                new AvatarAttachment(6, primItem ^ bot, primAsset) { Source = AvatarAttachment.SourcePrimAsset, Name = "Wings" },
            });

            AvatarAppearance outfit = BotManager.OutfitFromLiveAppearance(live, bot, m_owner);

            Assert.That(outfit.Owner, Is.EqualTo(m_owner));
            Assert.That(outfit.IsBotAppearance, Is.False);
            Assert.That(outfit.GetWearableOfType(AvatarWearable.SHIRT).ItemID, Is.EqualTo(item), "the bot's temporary id is turned back");
            List<AvatarAttachment> attachments = outfit.GetAttachments().OrderBy(a => a.AttachPoint).ToList();
            Assert.That(attachments[0].ItemID, Is.EqualTo(item));
            Assert.That(attachments[0].Name, Is.EqualTo("Hat"));
            Assert.That(attachments[1].ItemID, Is.EqualTo(primItem));
            Assert.That(attachments[1].AssetID, Is.EqualTo(primAsset), "a prim attachment keeps the asset it is rezzed from");
            Assert.That(attachments[1].Source, Is.EqualTo(AvatarAttachment.SourcePrimAsset));
            Assert.That(attachments[1].Name, Is.EqualTo("Wings"));
            Assert.That(live.GetAttachments().First().ItemID, Is.EqualTo(item ^ bot), "the live appearance is not changed");
        }

        [Test]
        public void AnOutfitMadeFromALiveBotCanBeAppliedAgainAndKeepsItsPrimAttachments()
        {
            // the round trip botOutfitSaveAs then botChangeOutfit/botCreateBot makes: save, read back, remap for a bot
            UUID bot = UUID.Random(), primItem = UUID.Random(), primAsset = UUID.Random();
            var live = new AvatarAppearance(bot) { IsBotAppearance = true };
            live.SetAttachments(new List<AvatarAttachment>
            {
                new AvatarAttachment(6, primItem ^ bot, primAsset) { Source = AvatarAttachment.SourcePrimAsset, Name = "Wings" },
            });
            m_comms.Outfits.AddOrUpdateBotOutfit(m_owner, "Copy", BotManager.OutfitFromLiveAppearance(live, bot, m_owner));

            AvatarAppearance read = m_comms.Outfits.GetBotOutfit(m_owner, "Copy");
            UUID anotherBot = UUID.Random();
            BotManager.RemapWornItems(anotherBot, read);

            AvatarAttachment attachment = read.GetAttachments().Single();
            Assert.That(attachment.ItemID ^ anotherBot, Is.EqualTo(primItem), "the stored item id is what the new bot's remap reverses");
            Assert.That(attachment.Source, Is.EqualTo(AvatarAttachment.SourcePrimAsset));
            Assert.That(attachment.AssetID, Is.EqualTo(primAsset));
            Assert.That(attachment.Name, Is.EqualTo("Wings"));
        }

        [Test]
        public void TheRemapKeepsTheWayAnOwnersInventoryAttachmentWasDroppedAtPointZero()
        {
            // as before this feature: an owner's attachment at point 0 has been dropped by the remap (SetAttachment refuses it)
            UUID bot = UUID.Random();
            var appearance = new AvatarAppearance(m_owner);
            appearance.SetAttachments(new List<AvatarAttachment>
            {
                new AvatarAttachment(0, UUID.Random(), UUID.Random()),
                new AvatarAttachment(2, UUID.Random(), UUID.Random()),
            });

            BotManager.RemapWornItems(bot, appearance);

            Assert.That(appearance.GetAttachments().Select(a => a.AttachPoint), Is.EqualTo(new[] { 2 }));
        }
    }
}
