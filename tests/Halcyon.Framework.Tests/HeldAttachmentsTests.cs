using System.Collections;
using System.Linq;

using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// Attachments a login holds while it rezzes the stored list item by item (<c>AvatarAppearance.HoldAttachments</c>, issue #62): part of what is stored and sent on, never of the live list.
    /// </summary>
    [TestFixture]
    public class HeldAttachmentsTests
    {
        private static AvatarAttachment Attachment(int point) { return new AvatarAttachment(point, UUID.Random(), UUID.Random()); }

        [Test]
        public void AHeldAttachmentIsInTheSavedListAndNotInTheLiveOne()
        {
            var appearance = new AvatarAppearance(UUID.Random());
            AvatarAttachment live = Attachment(1), held = Attachment(2);
            appearance.SetAttachment(live, true);
            appearance.HoldAttachments(new[] { held });

            Assert.That(appearance.GetAttachments().Select(a => a.ItemID), Is.EqualTo(new[] { live.ItemID }));
            Assert.That(appearance.GetAttachmentsForSave().Select(a => a.ItemID), Is.EquivalentTo(new[] { live.ItemID, held.ItemID }));
            Assert.That(appearance.ToHashTable()["attachments"].ToString(), Does.Contain(held.ItemID.ToString()), "the stored form of the appearance holds it");
            Assert.That(new AvatarAppearance(appearance).GetAttachments().Select(a => a.ItemID), Is.EquivalentTo(new[] { live.ItemID, held.ItemID }), "and so does a copy");
        }

        [Test]
        public void AnItemInTheLiveListIsNotListedTwiceWhileItIsStillHeld()
        {
            var appearance = new AvatarAppearance(UUID.Random());
            AvatarAttachment item = Attachment(1);
            appearance.HoldAttachments(new[] { item });
            appearance.SetAttachment(new AvatarAttachment(7, item.ItemID, UUID.Random()), true);   // rezzed at another point

            AvatarAttachment only = appearance.GetAttachmentsForSave().Single();

            Assert.That(only.AttachPoint, Is.EqualTo(7), "the live entry wins");
        }

        [Test]
        public void AReleasedItemIsNoLongerSaved()
        {
            var appearance = new AvatarAppearance(UUID.Random());
            AvatarAttachment a = Attachment(1), b = Attachment(2);
            appearance.HoldAttachments(new[] { a, b });

            appearance.ReleaseHeldAttachment(a.ItemID);

            Assert.That(appearance.GetAttachmentsForSave().Select(x => x.ItemID), Is.EqualTo(new[] { b.ItemID }));
        }

        [Test]
        public void ReleasingTheRestPutsWhatIsLeftBackInTheLiveList()
        {
            var appearance = new AvatarAppearance(UUID.Random());
            AvatarAttachment a = Attachment(1), b = Attachment(2);
            appearance.HoldAttachments(new[] { a, b });
            appearance.SetAttachment(a, true);
            appearance.ReleaseHeldAttachment(a.ItemID);

            appearance.ReleaseHeldAttachments();

            Assert.That(appearance.GetAttachments().Select(x => x.ItemID), Is.EquivalentTo(new[] { a.ItemID, b.ItemID }));
            appearance.ReleaseHeldAttachments();
            Assert.That(appearance.GetAttachments(), Has.Count.EqualTo(2), "a second release adds nothing");
        }
    }
}
