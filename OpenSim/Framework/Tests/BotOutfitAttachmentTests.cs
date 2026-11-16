using System.Collections;
using System.Linq;

using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace OpenSim.Framework.Tests
{
    /// <summary>
    /// What a saved bot outfit remembers about each attachment beyond its point, item and asset (brief 23 item 6): where the
    /// object comes from (the owner's inventory, as before, or the asset of an item in a prim's inventory) and the item's
    /// name, which is what botOutfitRemove matches. Both travel in the OSD form and in the XML-RPC form the regions use to
    /// reach the user server, and an appearance with neither looks exactly as it did before.
    /// </summary>
    [TestFixture]
    public class BotOutfitAttachmentTests
    {
        private static AvatarAppearance AppearanceWith(params AvatarAttachment[] attachments)
        {
            var appearance = new AvatarAppearance(UUID.Random());
            appearance.SetAttachments(attachments.ToList());
            return appearance;
        }

        [Test]
        public void AnAttachmentIsFromTheOwnersInventoryUnlessSaidOtherwise()
        {
            var attachment = new AvatarAttachment(6, UUID.Random(), UUID.Random());

            Assert.That(attachment.Source, Is.EqualTo(AvatarAttachment.SourceOwnerInventory));
            Assert.That(attachment.Name, Is.EqualTo(string.Empty));
        }

        [Test]
        public void SourceAndNameSurviveThePackedForm()
        {
            var attachment = new AvatarAttachment(6, UUID.Random(), UUID.Random()) { Source = AvatarAttachment.SourcePrimAsset, Name = "Wings, large" };

            var unpacked = new AvatarAttachment(attachment.Pack());

            Assert.That(unpacked.Source, Is.EqualTo(AvatarAttachment.SourcePrimAsset));
            Assert.That(unpacked.Name, Is.EqualTo("Wings, large"));
            Assert.That(unpacked.AttachPoint, Is.EqualTo(6));
            Assert.That(unpacked.ItemID, Is.EqualTo(attachment.ItemID));
            Assert.That(unpacked.AssetID, Is.EqualTo(attachment.AssetID));
        }

        [Test]
        public void ThePackedFormOfAnOlderRegionStillReads()
        {
            var old = new OSDMap { ["point"] = OSD.FromInteger(3), ["item"] = OSD.FromUUID(UUID.Random()), ["asset"] = OSD.FromUUID(UUID.Random()) };

            var attachment = new AvatarAttachment(old);

            Assert.That(attachment.Source, Is.EqualTo(AvatarAttachment.SourceOwnerInventory));
            Assert.That(attachment.Name, Is.EqualTo(string.Empty));
        }

        [Test]
        public void TheCopyConstructorKeepsSourceAndName()
        {
            var attachment = new AvatarAttachment(6, UUID.Random(), UUID.Random()) { Source = AvatarAttachment.SourcePrimAsset, Name = "Wings" };

            var copy = new AvatarAttachment(attachment);

            Assert.That(copy.Source, Is.EqualTo(AvatarAttachment.SourcePrimAsset));
            Assert.That(copy.Name, Is.EqualTo("Wings"));
        }

        [Test]
        public void SourceAndNameSurviveTheXmlRpcForm()
        {
            UUID item = UUID.Random(), asset = UUID.Random();
            var appearance = AppearanceWith(
                new AvatarAttachment(2, UUID.Random(), UUID.Random()),
                new AvatarAttachment(6, item, asset) { Source = AvatarAttachment.SourcePrimAsset, Name = "Wings, large" });

            Hashtable wire = appearance.ToHashTable();
            var read = new AvatarAppearance(wire);

            var attachments = read.GetAttachments().OrderBy(a => a.AttachPoint).ToList();
            Assert.That(attachments, Has.Count.EqualTo(2));
            Assert.That(attachments[0].Source, Is.EqualTo(AvatarAttachment.SourceOwnerInventory));
            Assert.That(attachments[1].Source, Is.EqualTo(AvatarAttachment.SourcePrimAsset));
            Assert.That(attachments[1].Name, Is.EqualTo("Wings, large"), "a name may hold the comma the old list form separates fields with");
            Assert.That(attachments[1].ItemID, Is.EqualTo(item));
            Assert.That(attachments[1].AssetID, Is.EqualTo(asset));
        }

        [Test]
        public void AnAppearanceWithNoSourceOrNameLooksAsItDidBefore()
        {
            var appearance = AppearanceWith(new AvatarAttachment(2, UUID.Random(), UUID.Random()));

            Hashtable wire = appearance.ToHashTable();

            Assert.That(wire.ContainsKey("attachments"), Is.True);
            Assert.That(wire.ContainsKey("attachments_ex"), Is.False, "the old list form is all a region without this feature needs to see");
        }

        [Test]
        public void ANameAloneIsEnoughToUseTheExtendedForm()
        {
            var appearance = AppearanceWith(new AvatarAttachment(2, UUID.Random(), UUID.Random()) { Name = "Hat" });

            var read = new AvatarAppearance(appearance.ToHashTable());

            Assert.That(read.GetAttachments().Single().Name, Is.EqualTo("Hat"));
        }

        [Test]
        public void TheAppearanceCopyKeepsSourceAndName()
        {
            var appearance = AppearanceWith(new AvatarAttachment(6, UUID.Random(), UUID.Random()) { Source = AvatarAttachment.SourcePrimAsset, Name = "Wings" });

            var copy = new AvatarAppearance(appearance);

            Assert.That(copy.GetAttachments().Single().Source, Is.EqualTo(AvatarAttachment.SourcePrimAsset));
            Assert.That(copy.GetAttachments().Single().Name, Is.EqualTo("Wings"));
        }
    }
}
