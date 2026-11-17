using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Halcyon.Configuration;
using InWorldz.Testing;
using LibreMetaverse;
using NSubstitute;
using NUnit.Framework;
using OpenSim.Data;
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
        private Dictionary<UUID, InventoryItemBase> m_inventory;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(9205, 1000, 1000);
            // the owner's inventory, which an attachment of an outfit that is not from a prim is read from: empty
            m_inventory = new Dictionary<UUID, InventoryItemBase>();
            var storage = Substitute.For<IInventoryStorage>();
            storage.GetItem(Arg.Any<UUID>(), Arg.Any<UUID>()).Returns(call => m_inventory.TryGetValue(call.ArgAt<UUID>(0), out var item) ? item : null);
            ProviderRegistry.Instance.RegisterInterface<InventoryProviders>(new InventoryProviders(storage));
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

        private AssetBase WearableAsset(int type, AssetType assetType = AssetType.Clothing)
        {
            string text = "LLWearable version 22\nA shirt\n\n\tpermissions 0\n\t{\n\t\tbase_mask\t7fffffff\n\t}\n"
                + "type " + type + "\n"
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
        public void AnAssetThatIsNotAnObjectIsRefused()
        {
            SaveOutfit("Guard");
            var texture = new AssetBase(UUID.Random(), "texture") { Type = (sbyte)AssetType.Texture, Data = new byte[] { 1, 2, 3 } };
            m_scene.CommsManager.AssetCache.AddAsset(texture, AssetRequestInfo.InternalRequest());

            var result = Add("Guard", "Picture", texture, 6, out string reason);

            Assert.That(result, Is.EqualTo(BotOutfitResult.Error));
            Assert.That(reason, Does.Contain("not an object"));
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

        // The limits of a whole outfit (finding 2 of the review): one object under the limit says nothing about fifty.

        private AssetBase NoCopyObjectAsset()
        {
            return ObjectAsset("Sealed", part =>
            {
                uint mask = (uint)(PermissionMask.All & ~PermissionMask.Copy);
                part.BaseMask = mask;
                part.OwnerMask = mask;
                part.NextOwnerMask = mask;
            });
        }

        private static AvatarAttachment PrimRow(AssetBase asset, string name, int point = 6)
        {
            return new AvatarAttachment(point, UUID.Random(), asset.FullID) { Source = AvatarAttachment.SourcePrimAsset, Name = name };
        }

        /// <summary>An appearance for a bot as botCreateBot makes it: the outfit read from the store and remapped to the bot's item ids.</summary>
        private AvatarAppearance WornBy(UUID bot, string outfit)
        {
            AvatarAppearance appearance = m_comms.Outfits.GetBotOutfit(m_owner, outfit);
            BotManager.RemapWornItems(bot, appearance);
            return appearance;
        }

        private ILandObject Parcel()
        {
            var parcel = new OpenSim.Region.CoreModules.World.Land.LandObject(m_owner, false, m_scene);
            parcel.setSimulatorObjectMaxOverride(_ => 100000);
            return parcel;
        }

        [Test]
        public void AnOutfitCannotHoldMoreAttachmentsThanTheSettingAllows()
        {
            m_manager = Manager(settings => settings.Set("MaximumNumberOfBotOutfitAttachments", 2));
            SaveOutfit("Guard");
            Add("Guard", "Wings", ObjectAsset("Wings"), 6, out _);
            Add("Guard", "Halo", ObjectAsset("Halo"), 7, out _);
            int writes = m_comms.Outfits.Writes;

            var third = Add("Guard", "Cape", ObjectAsset("Cape"), 8, out string reason);
            var replace = Add("Guard", "Halo", ObjectAsset("Halo"), 7, out string replaceReason);

            Assert.That(third, Is.EqualTo(BotOutfitResult.Error));
            Assert.That(reason, Does.Contain("2").And.Contain("attachments"));
            Assert.That(replace, Is.EqualTo(BotOutfitResult.Success), "replacing an attachment of the same name adds none: " + replaceReason);
            Assert.That(m_comms.Outfits.Writes, Is.EqualTo(writes + 1), "the refusal wrote nothing");
            Assert.That(Attachments("Guard").Select(a => a.Name), Is.EquivalentTo(new[] { "Wings", "Halo" }));
        }

        [Test]
        public void TheAttachmentCountDefaultsToWhatAnAvatarCanWear()
        {
            SaveOutfit("Guard", Enumerable.Range(0, 38).Select(i => new AvatarAttachment(1 + i % 30, UUID.Random(), UUID.Random()) { Name = "Item " + i }).ToArray());

            var result = Add("Guard", "One more", ObjectAsset(), 6, out string reason);

            Assert.That(result, Is.EqualTo(BotOutfitResult.Error));
            Assert.That(reason, Does.Contain("38"));
        }

        [Test]
        public void TheLandImpactOfAnOutfitIsTheTotalOfItsAttachmentsNotTheLargestOne()
        {
            // one of these objects weighs 2; with a limit of 3 an object alone is under it (it must be below), two together are not
            m_manager = Manager(settings => settings.Set("MaxLandImpactAllowedByBotOutfitAttachments", 3));
            SaveOutfit("Guard");
            var first = Add("Guard", "Wings", ObjectAsset("Wings"), 6, out string firstReason);
            int writes = m_comms.Outfits.Writes;

            var second = Add("Guard", "Halo", ObjectAsset("Halo"), 7, out string reason);

            Assert.That(first, Is.EqualTo(BotOutfitResult.Success), firstReason);
            Assert.That(second, Is.EqualTo(BotOutfitResult.Error));
            Assert.That(reason, Does.Contain("land impact").And.Contain("outfit"));
            Assert.That(m_comms.Outfits.Writes, Is.EqualTo(writes));
        }

        [Test]
        public void ReplacingAnAttachmentCountsTheNewOneNotTheOldOneToo()
        {
            m_manager = Manager(settings => settings.Set("MaxLandImpactAllowedByBotOutfitAttachments", 3));
            SaveOutfit("Guard");
            Add("Guard", "Wings", ObjectAsset("Wings"), 6, out _);

            var again = Add("Guard", "Wings", ObjectAsset("Wings"), 6, out string reason);

            Assert.That(again, Is.EqualTo(BotOutfitResult.Success), reason);
        }

        [Test]
        public void AnOutfitAlreadyStoredOverTheCountIsRefusedWhenABotWearsIt()
        {
            // what AddOutfitItem refuses a row for it cannot be tricked into by a row written another way
            m_manager = Manager(settings => settings.Set("MaximumNumberOfBotOutfitAttachments", 2));
            SaveOutfit("Guard", PrimRow(ObjectAsset("A"), "A"), PrimRow(ObjectAsset("B"), "B"), PrimRow(ObjectAsset("C"), "C"));
            UUID bot = UUID.Random();

            bool ok = m_manager.CheckAttachmentCount(bot, WornBy(bot, "Guard"), Parcel(), m_owner, out string reason);

            Assert.That(ok, Is.False);
            Assert.That(reason, Does.Contain("attachments"));
        }

        [Test]
        public void AnOutfitAlreadyStoredOverTheLandImpactIsRefusedWhenABotWearsIt()
        {
            m_manager = Manager(settings => settings.Set("MaxLandImpactAllowedByBotOutfitAttachments", 3));
            SaveOutfit("Guard", PrimRow(ObjectAsset("A"), "A"), PrimRow(ObjectAsset("B"), "B"));
            UUID bot = UUID.Random();

            bool ok = m_manager.CheckAttachmentCount(bot, WornBy(bot, "Guard"), Parcel(), m_owner, out string reason);

            Assert.That(ok, Is.False);
            Assert.That(reason, Does.Contain("land impact"));
        }

        [Test]
        public void AStoredPrimAttachmentThatCannotBeCopiedFailsTheCheckInsteadOfBeingLeftOut()
        {
            SaveOutfit("Guard", PrimRow(ObjectAsset("A"), "A"), PrimRow(NoCopyObjectAsset(), "Sealed"));
            UUID bot = UUID.Random();

            bool ok = m_manager.CheckAttachmentCount(bot, WornBy(bot, "Guard"), Parcel(), m_owner, out string reason);

            Assert.That(ok, Is.False);
            Assert.That(reason, Does.Contain("Sealed").And.Contain("copied"));
        }

        [Test]
        public void AnOutfitWithinTheLimitsPassesTheCheck()
        {
            SaveOutfit("Guard", PrimRow(ObjectAsset("A"), "A"), PrimRow(ObjectAsset("B"), "B", 7));
            UUID bot = UUID.Random();

            bool ok = m_manager.CheckAttachmentCount(bot, WornBy(bot, "Guard"), Parcel(), m_owner, out string reason);

            Assert.That(ok, Is.True, reason);
            Assert.That(reason, Is.Null);
        }

        // What a bot may wear is decided again when it wears it (finding 3): a stored row may not have come from botOutfitAdd.

        [Test]
        public void ARowFromAPrimGivesAnItemWithEveryPermissionOnlyForAnObjectThatPassesTheAddTimeChecks()
        {
            AssetBase wings = ObjectAsset("Wings");
            var row = PrimRow(wings, "Wings");

            InventoryItemBase item = m_manager.GetAttachmentItem(row, row.ItemID, m_owner, out string refusal);

            Assert.That(refusal, Is.Null);
            Assert.That(item, Is.Not.Null);
            Assert.That(item.AssetID, Is.EqualTo(wings.FullID));
            Assert.That(item.Name, Is.EqualTo("Wings"));
            Assert.That(item.Owner, Is.EqualTo(m_owner));
            Assert.That(item.CurrentPermissions & (uint)PermissionMask.Copy, Is.EqualTo((uint)PermissionMask.Copy));
        }

        [Test]
        public void ARowFromAPrimWhoseObjectCannotBeCopiedGivesNoItemWhateverTheRowSays()
        {
            var row = PrimRow(NoCopyObjectAsset(), "Sealed");

            InventoryItemBase item = m_manager.GetAttachmentItem(row, row.ItemID, m_owner, out string refusal);

            Assert.That(item, Is.Null, "the item the row makes would say Copy; the object does not");
            Assert.That(refusal, Does.Contain("Sealed").And.Contain("copied"));
        }

        [Test]
        public void ARowFromAPrimThatIsNotAnObjectOrNotThereGivesNoItem()
        {
            var junk = new AssetBase(UUID.Random(), "junk") { Type = (sbyte)AssetType.Object, Data = Encoding.UTF8.GetBytes("this is not an object") };
            m_scene.CommsManager.AssetCache.AddAsset(junk, AssetRequestInfo.InternalRequest());

            var damaged = m_manager.GetAttachmentItem(PrimRow(junk, "Junk"), UUID.Random(), m_owner, out string damagedRefusal);
            var missing = m_manager.GetAttachmentItem(new AvatarAttachment(6, UUID.Random(), UUID.Random()) { Source = AvatarAttachment.SourcePrimAsset, Name = "Gone" }, UUID.Random(), m_owner, out string missingRefusal);

            Assert.That(damaged, Is.Null);
            Assert.That(damagedRefusal, Does.Contain("object"));
            Assert.That(missing, Is.Null);
            Assert.That(missingRefusal, Does.Contain("Gone"));
        }

        [Test]
        public void ARowFromAPrimWhoseObjectIsTooHeavyGivesNoItem()
        {
            m_manager = Manager(settings => settings.Set("MaxLandImpactAllowedByBotOutfitAttachments", 0));

            InventoryItemBase item = m_manager.GetAttachmentItem(PrimRow(ObjectAsset(), "Wings"), UUID.Random(), m_owner, out string refusal);

            Assert.That(item, Is.Null);
            Assert.That(refusal, Does.Contain("land impact"));
        }

        [Test]
        public void AnAttachmentFromTheOwnersInventoryIsTheInventoryItemAndAMissingOneIsNullWithNoRefusal()
        {
            var kept = new InventoryItemBase(UUID.Random(), m_owner) { Name = "Hat" };
            m_inventory[kept.ID] = kept;

            var found = m_manager.GetAttachmentItem(new AvatarAttachment(2, kept.ID, UUID.Random()), kept.ID, m_owner, out string foundRefusal);
            var gone = m_manager.GetAttachmentItem(new AvatarAttachment(2, UUID.Random(), UUID.Random()), UUID.Random(), m_owner, out string goneRefusal);

            Assert.That(found, Is.SameAs(kept));
            Assert.That(foundRefusal, Is.Null);
            Assert.That(gone, Is.Null);
            Assert.That(goneRefusal, Is.Null, "a deleted inventory item is not a refusal: it is skipped, as it always was");
        }

        /// <summary>A bot manager whose rez only records what reaches it: the unit scene has no avatar to attach anything to.</summary>
        private sealed class RecordingBotManager : BotManager
        {
            public List<AvatarAttachment> Rezzed { get; } = new List<AvatarAttachment>();
            public List<InventoryItemBase> Items { get; } = new List<InventoryItemBase>();

            protected override void RezAndAttach(ScenePresence sp, IClientAPI remoteClient, AvatarAttachment attachment, UUID origItemID, InventoryItemBase item)
            {
                Rezzed.Add(attachment);
                Items.Add(item);
            }
        }

        private RecordingBotManager RecordingManager(Action<IConfig> settings = null)
        {
            var source = new ConfigSource();
            IConfig bots = source.AddConfig("BotSettings");
            settings?.Invoke(bots);
            var manager = new RecordingBotManager();
            manager.Initialize(m_scene, source);
            return manager;
        }

        /// <summary>A bot's presence as far as the attachment rez needs one.</summary>
        private static ScenePresence BotPresence(Scene scene, UUID bot)
        {
            return new ScenePresence(scene, 256f, new MockClientAPI { AgentId = bot }) { Appearance = new AvatarAppearance(bot) { IsBotAppearance = true } };
        }

        private static void WearStored(RecordingBotManager manager, ScenePresence presence, UUID owner, params AvatarAttachment[] stored)
        {
            // what botCreateBot hands the rez: the outfit as read, with every item id remapped to the bot's own
            var appearance = new AvatarAppearance(owner);
            appearance.SetAttachments(stored.Select(a => new AvatarAttachment(a)).ToList());
            BotManager.RemapWornItems(presence.UUID, appearance);
            manager.InitialAttachmentRez(presence, appearance.GetAttachments(), owner, true);
        }

        [Test]
        public void TheRezAttachesAStoredPrimAttachmentFromItsAsset()
        {
            RecordingBotManager manager = RecordingManager();
            ScenePresence bot = BotPresence(m_scene, UUID.Random());
            AssetBase wings = ObjectAsset("Wings");

            WearStored(manager, bot, m_owner, PrimRow(wings, "Wings"));

            Assert.That(manager.Rezzed.Select(a => a.Name), Is.EqualTo(new[] { "Wings" }));
            Assert.That(manager.Items.Single().AssetID, Is.EqualTo(wings.FullID), "the object is rezzed from the stored asset");
        }

        [Test]
        public void AnAttachmentWhoseInventoryItemIsGoneIsSkippedAndTheRestAreStillWorn()
        {
            RecordingBotManager manager = RecordingManager();
            ScenePresence bot = BotPresence(m_scene, UUID.Random());
            var kept = new InventoryItemBase(UUID.Random(), m_owner) { Name = "Hat", CurrentPermissions = (uint)PermissionMask.All };
            m_inventory[kept.ID] = kept;

            WearStored(manager, bot, m_owner,
                new AvatarAttachment(2, UUID.Random(), UUID.Random()) { Name = "Deleted" },   // an inventory item that has been deleted
                PrimRow(ObjectAsset("Wings"), "Wings"),
                new AvatarAttachment(3, kept.ID, UUID.Random()) { Name = "Hat" });

            Assert.That(manager.Rezzed.Select(a => a.Name), Is.EquivalentTo(new[] { "Wings", "Hat" }), "it used to throw and stop the rest");
        }

        [Test]
        public void ARowThatWasNotWrittenByBotOutfitAddRezzesNothingItsChecksWouldRefuse()
        {
            RecordingBotManager manager = RecordingManager();
            ScenePresence bot = BotPresence(m_scene, UUID.Random());
            var junk = new AssetBase(UUID.Random(), "junk") { Type = (sbyte)AssetType.Object, Data = Encoding.UTF8.GetBytes("this is not an object") };
            m_scene.CommsManager.AssetCache.AddAsset(junk, AssetRequestInfo.InternalRequest());

            WearStored(manager, bot, m_owner,
                PrimRow(NoCopyObjectAsset(), "Sealed"),     // another account's no-copy object, written by hand
                PrimRow(junk, "Junk"),
                PrimRow(ObjectAsset("Wings"), "Wings"));

            Assert.That(manager.Rezzed.Select(a => a.Name), Is.EqualTo(new[] { "Wings" }));
        }

        [Test]
        public void ARowHeavierThanTheLimitIsNotRezzedEither()
        {
            RecordingBotManager manager = RecordingManager(settings => settings.Set("MaxLandImpactAllowedByBotOutfitAttachments", 0));
            ScenePresence bot = BotPresence(m_scene, UUID.Random());

            WearStored(manager, bot, m_owner, PrimRow(ObjectAsset("Wings"), "Wings"));

            Assert.That(manager.Rezzed, Is.Empty);
        }

        [Test]
        public void AnAttachmentFromTheOwnersInventoryThatCannotBeCopiedIsStillRefusedAtTheRez()
        {
            RecordingBotManager manager = RecordingManager();
            ScenePresence bot = BotPresence(m_scene, UUID.Random());
            var sealedItem = new InventoryItemBase(UUID.Random(), m_owner) { Name = "Sealed", CurrentPermissions = (uint)(PermissionMask.All & ~PermissionMask.Copy) };
            m_inventory[sealedItem.ID] = sealedItem;

            WearStored(manager, bot, m_owner, new AvatarAttachment(3, sealedItem.ID, UUID.Random()) { Name = "Sealed" });

            Assert.That(manager.Rezzed, Is.Empty);
        }

        [Test]
        public void AnAttachmentThatFailsToRezDoesNotEndTheThreadThatRezzesTheOthers()
        {
            // the thread body CreateBot and ChangeBotOutfit start must not let anything escape: it would end the simulator
            ScenePresence bot = BotPresence(m_scene, UUID.Random());
            var throwing = new ThrowingBotManager();
            throwing.Initialize(m_scene, new ConfigSource());

            var row = PrimRow(ObjectAsset("Wings"), "Wings");
            row.ItemID ^= bot.UUID;

            Assert.DoesNotThrow(() => throwing.RunAttachmentRezAsTheThreadDoes(bot, new List<AvatarAttachment> { row }, m_owner));
            Assert.That(throwing.Reached, Is.True, "the rez was reached, and threw");
        }

        private sealed class ThrowingBotManager : BotManager
        {
            public bool Reached { get; private set; }

            public void RunAttachmentRezAsTheThreadDoes(ScenePresence sp, List<AvatarAttachment> attachments, UUID owner)
            {
                RunAttachmentRez(sp, attachments, owner, true);
            }

            protected override void RezAndAttach(ScenePresence sp, IClientAPI remoteClient, AvatarAttachment attachment, UUID origItemID, InventoryItemBase item)
            {
                Reached = true;
                throw new InvalidOperationException("the asset store is down");
            }
        }

        [TestCase(AssetType.Clothing)]
        [TestCase(AssetType.Bodypart)]
        public void AWearableIsRefusedBecauseABotsLooksAreItsBakedTexturesAndNothingBakesForABot(AssetType type)
        {
            // Recording it in the outfit would say success for something no viewer shows, and store an asset id whose own
            // permissions nobody checked (owner's decision, 2026-11-16). It can come back when something bakes for bots.
            SaveOutfit("Guard");
            AssetBase wearable = WearableAsset(AvatarWearable.SHIRT, type);
            int writes = m_comms.Outfits.Writes;

            var result = m_manager.AddOutfitItem(m_owner, "Guard", UUID.Random(), "Shirt", wearable.FullID, 0, out string reason);

            Assert.That(result, Is.EqualTo(BotOutfitResult.Error));
            Assert.That(reason, Does.Contain("baked textures").And.Contain("not supported"));
            Assert.That(m_comms.Outfits.Writes, Is.EqualTo(writes));
            Assert.That(m_comms.Outfits.GetBotOutfit(m_owner, "Guard").GetWearableOfType(AvatarWearable.SHIRT).AssetID, Is.Not.EqualTo(wearable.FullID), "the outfit's shirt is not the one refused");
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
        public void AddingAnItemTheStoreRefusesIsAnErrorWithAReasonAndTheOutfitIsAsItWas()
        {
            SaveOutfit("Guard");
            Add("Guard", "Wings", ObjectAsset("Wings"), 6, out _);
            m_comms.Outfits.FailNextWrites = 1;

            var result = Add("Guard", "Halo", ObjectAsset("Halo"), 7, out string reason);

            Assert.That(result, Is.EqualTo(BotOutfitResult.Error));
            Assert.That(reason, Does.Contain("Guard").And.Contain("could not be stored"));
            Assert.That(Attachments("Guard").Select(a => a.Name), Is.EqualTo(new[] { "Wings" }));
        }

        [Test]
        public void RemovingAnItemTheStoreCannotRewriteIsAnErrorNotSuccess()
        {
            SaveOutfit("Guard");
            Add("Guard", "Wings", ObjectAsset("Wings"), 6, out _);
            m_comms.Outfits.FailNextWrites = 1;

            var result = m_manager.RemoveOutfitItem(m_owner, "Guard", "Wings", out string reason);

            Assert.That(result, Is.EqualTo(BotOutfitResult.Error));
            Assert.That(reason, Does.Contain("could not be stored"));
            Assert.That(Attachments("Guard"), Has.Count.EqualTo(1));
        }

        [TestCase("Wings \U0001F98B")]
        [TestCase("Wings\U00010000")]
        public void AnItemNameWithAnEmojiIsStoredWhole(string name)
        {
            // The name columns are utf8mb4 since core upgrade 5 (brief 42): a viewer lets an item be named with an emoji, and it is kept.
            SaveOutfit("Guard");

            var result = Add("Guard", name, ObjectAsset("Wings"), 6, out string reason);

            Assert.That(result, Is.EqualTo(BotOutfitResult.Success), reason);
            Assert.That(Attachments("Guard").Single().Name, Is.EqualTo(name));
        }

        [Test]
        public void AnOutfitNamedWithAnEmojiCanBeAddedToAndIsStoredWhole()
        {
            SaveOutfit("Guard \U0001F600");

            var result = Add("Guard \U0001F600", "Wings", ObjectAsset("Wings"), 6, out string reason);

            Assert.That(result, Is.EqualTo(BotOutfitResult.Success), reason);
            Assert.That(Attachments("Guard \U0001F600").Single().Name, Is.EqualTo("Wings"));
        }

        [Test]
        public void AnItemNameWithALoneSurrogateIsRefusedNotCutAndNotStored()
        {
            // MySqlConnector cannot encode an unpaired surrogate (it writes U+FFFD), so such a name is not stored.
            SaveOutfit("Guard");
            int writes = m_comms.Outfits.Writes;

            var result = Add("Guard", "Wings\uD83D", ObjectAsset("Wings"), 6, out string reason);

            Assert.That(result, Is.EqualTo(BotOutfitResult.Error));
            Assert.That(reason, Does.Contain("cannot be stored").And.Not.Contain("no emoji"));
            Assert.That(m_comms.Outfits.Writes, Is.EqualTo(writes));
        }

        [Test]
        public void TheNameShownInARefusalIsCutOnACharacterBoundaryNeverInTheMiddleOfAnEmoji()
        {
            // 'a' then 300 emoji: the 40th UTF-16 unit is the first half of a pair, so cutting at 40 units would leave a lone surrogate in the
            // text said on the debug channel.
            SaveOutfit("Guard");
            string name = "a" + String.Concat(Enumerable.Repeat("\U0001F600", 300));

            var result = Add("Guard", name, ObjectAsset("Wings"), 6, out string reason);

            Assert.That(result, Is.EqualTo(BotOutfitResult.Error));
            Assert.That(reason, Does.Contain("cannot be stored"));
            for (int i = 0; i < reason.Length; i++)
            {
                if (Char.IsHighSurrogate(reason[i]))
                {
                    Assert.That(i + 1 < reason.Length && Char.IsLowSurrogate(reason[i + 1]), Is.True, "a high surrogate at " + i + " has no low half");
                    i++;
                }
                else
                {
                    Assert.That(Char.IsLowSurrogate(reason[i]), Is.False, "a lone low surrogate at " + i);
                }
            }
        }

        [Test]
        public void TheLimitOf255IsCountedInCharactersAsMySqlDoesAndNotInUtf16Units()
        {
            // 255 emoji are 510 UTF-16 units and 255 characters: stored; 256 are refused.
            SaveOutfit("Guard");

            var longest = Add("Guard", String.Concat(Enumerable.Repeat("\U0001F600", 255)), ObjectAsset("Wings"), 6, out string longestReason);
            var tooLong = Add("Guard", String.Concat(Enumerable.Repeat("\U0001F600", 256)), ObjectAsset("Wings"), 6, out string reason);

            Assert.That(longest, Is.EqualTo(BotOutfitResult.Success), longestReason);
            Assert.That(tooLong, Is.EqualTo(BotOutfitResult.Error));
            Assert.That(reason, Does.Contain("255"));
        }

        [Test]
        public void AnItemNameOfMoreThan255CharactersIsRefusedAndOneOf255IsStored()
        {
            SaveOutfit("Guard");

            var tooLong = Add("Guard", new string('x', 256), ObjectAsset("Wings"), 6, out string reason);
            var longest = Add("Guard", new string('y', 255), ObjectAsset("Wings"), 6, out string longestReason);

            Assert.That(tooLong, Is.EqualTo(BotOutfitResult.Error));
            Assert.That(reason, Does.Contain("255"));
            Assert.That(longest, Is.EqualTo(BotOutfitResult.Success), longestReason);
        }

        [Test]
        public void AStoreThatThrowsIsAnErrorToo()
        {
            SaveOutfit("Guard");
            m_comms.Outfits.ThrowOnNextWrite = true;

            var result = Add("Guard", "Wings", ObjectAsset("Wings"), 6, out string reason);

            Assert.That(result, Is.EqualTo(BotOutfitResult.Error));
            Assert.That(reason, Does.Contain("could not be stored"));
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
        public void TheLimitIsNotPassedWhenTheOutfitsCannotBeListed()
        {
            SaveOutfit("One");
            m_comms.Outfits.ListingFails = true;

            Assert.That(m_manager.CheckOutfitLimit(m_owner, "Two", out string reason), Is.False, "the store could not answer: it is not a yes");
            Assert.That(reason, Does.Contain("could not be listed"));
        }

        [Test]
        public void AStoreThatRefusesForTheLimitIsAnErrorThatSaysSo()
        {
            // the early check is only a convenience; the store holds the limit, and its answer is what the script is told
            SaveOutfit("Guard");
            m_comms.Outfits.NextWriteAnswers = BotOutfitStoreResult.LimitReached;

            var result = Add("Guard", "Wings", ObjectAsset("Wings"), 6, out string reason);

            Assert.That(result, Is.EqualTo(BotOutfitResult.Error));
            Assert.That(reason, Does.Contain("most bot outfits allowed").And.Contain("40"));
        }

        [Test]
        public void ACaseVariantOfAnExistingNameReplacesItAsTheDatabaseDoesSoItAddsNone()
        {
            m_manager = Manager(settings => settings.Set("MaximumNumberOfBotOutfits", 1));
            SaveOutfit("guard");

            Assert.That(m_manager.CheckOutfitLimit(m_owner, "Guard", out _), Is.True);
            Assert.That(m_manager.CheckOutfitLimit(m_owner, "Other", out _), Is.False);
        }

        /// <summary>A bot the manager knows, with an owner (the unit scene cannot make one: it has no circuits).</summary>
        private static UUID KnownBot(BotManager manager, UUID owner)
        {
            var bot = Substitute.For<IBot>();
            bot.AgentID.Returns(UUID.Random());
            bot.OwnerID.Returns(owner);
            var bots = (Dictionary<UUID, IBot>)typeof(BotManager).GetField("m_bots", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(manager);
            bots[bot.AgentID] = bot;
            return bot.AgentID;
        }

        [Test]
        public void SavingABotAsAnOutfitIsRefusedForAUserWhoDoesNotOwnTheBot()
        {
            UUID stranger = UUID.Random();
            UUID bot = KnownBot(m_manager, m_owner);
            int writes = m_comms.Outfits.Writes;

            var result = m_manager.SaveBotOutfitAs(bot, "Stolen", stranger, out string reason);

            Assert.That(m_manager.CheckPermission(bot, m_owner), Is.True, "the owner may command the bot");
            Assert.That(m_manager.CheckPermission(bot, stranger), Is.False, "a stranger may not");
            Assert.That(result, Is.EqualTo(BotOutfitResult.NotFound), "refused exactly as an unknown bot is: the bot's existence is not told");
            Assert.That(reason, Does.Contain("bot"));
            Assert.That(m_comms.Outfits.Writes, Is.EqualTo(writes));
            Assert.That(m_comms.Outfits.GetBotOutfitsByOwner(stranger), Is.Empty);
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
