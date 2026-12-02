using System;
using System.Linq;
using System.Text;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Region.OptionalModules.Avatar.FlexiGroups;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// The layouts of a group notice's binary bucket (brief 33, stage 2): the viewer's, the stored one in both of its
    /// layouts, the one in the IM a viewer receives and the offline wrapper. No scene, no database.
    /// </summary>
    [TestFixture]
    public class GroupNoticeBucketsTests
    {
        private static readonly UUID Group = UUID.Parse("11111111-2222-3333-4444-555555555555");
        private static readonly UUID Item = UUID.Parse("66666666-7777-8888-9999-aaaaaaaaaaaa");
        private static readonly UUID Notice = UUID.Parse("bbbbbbbb-cccc-dddd-eeee-ffffffffffff");
        private static readonly UUID Owner = UUID.Parse("01010101-0202-0303-0404-050505050505");

        private static string LlsdXml(UUID item, UUID owner)
        {
            return "<llsd><map><key>item_id</key><uuid>" + item + "</uuid><key>owner_id</key><uuid>" + owner + "</uuid></map></llsd>";
        }

        private static byte[] Bytes(string s) { return Encoding.UTF8.GetBytes(s); }

        // ---- (a) the stored layout round trip ------------------------------------------------------------------

        [TestCase("a")]
        [TestCase("An item with a 63-letter name, which is the longest a viewer lets it be")]
        [TestCase("Café 中文 notecard")]
        public void TheStoredBucketReadsBackWhatWasWritten(string name)
        {
            byte[] stored = GroupNoticeBuckets.FormatStored(true, 7, Group, Item, Notice, name);

            var read = GroupNoticeBuckets.ReadStored(stored);

            Assert.That(read.HasAttachment, Is.True);
            Assert.That(read.AssetType, Is.EqualTo((byte)7));
            Assert.That(read.OwnerId, Is.EqualTo(Group));
            Assert.That(read.ItemId, Is.EqualTo(Item));
            Assert.That(read.NoticeId, Is.EqualTo(Notice));
            Assert.That(read.Name, Is.EqualTo(name));
        }

        [TestCase("")]
        [TestCase(null)]
        public void AnAttachmentWithAnEmptyOrNullNameStaysAnAttachmentWithAnEmptyName(string name)
        {
            // Review of brief 33, finding 2: StringToBytes of "" or null gives no bytes, so the stored bucket was 52
            // bytes and the reader took it for the old layout with the name read out of the sign and the notice id.
            byte[] stored = GroupNoticeBuckets.FormatStored(true, 7, Group, Item, Notice, name);

            var read = GroupNoticeBuckets.ReadStored(stored);

            Assert.That(stored, Has.Length.EqualTo(GroupNoticeBuckets.NameOffset + 1), "the writer always ends the name with a NUL");
            Assert.That(read.HasAttachment, Is.True);
            Assert.That(read.AssetType, Is.EqualTo((byte)7));
            Assert.That(read.OwnerId, Is.EqualTo(Group));
            Assert.That(read.ItemId, Is.EqualTo(Item));
            Assert.That(read.NoticeId, Is.EqualTo(Notice));
            Assert.That(read.Name, Is.EqualTo(string.Empty));
        }

        [Test]
        public void AStoredRowOfFiftyTwoBytesWrittenBeforeThatFixStillReadsWithAnEmptyName()
        {
            // Rows already in osgroupnotice: the layout with the sign and the notice id and no name bytes at all.
            byte[] stored = new byte[GroupNoticeBuckets.NameOffset];
            stored[0] = 1;
            stored[1] = 7;
            Group.ToBytes(stored, 2);
            Item.ToBytes(stored, 18);
            stored[34] = 1;
            stored[35] = 0;
            Notice.ToBytes(stored, 36);

            var read = GroupNoticeBuckets.ReadStored(stored);

            Assert.That(read.HasAttachment, Is.True);
            Assert.That(read.ItemId, Is.EqualTo(Item));
            Assert.That(read.NoticeId, Is.EqualTo(Notice));
            Assert.That(read.Name, Is.EqualTo(string.Empty));
        }

        [Test]
        public void AnOldLayoutBucketWithAnEmptyNameIsStillReadAsNoAttachment()
        {
            // The old writer's empty name: 34 bytes, nothing after the item id. Unchanged by the fix.
            var read = GroupNoticeBuckets.ReadStored(OldLayout(string.Empty).Take(34).ToArray());

            Assert.That(read.HasAttachment, Is.False);
        }

        [Test]
        public void AWrittenNameKeepsTheNulTheWriterAppendsButTheReaderRemovesIt()
        {
            // Hypothesis 2 of brief 33: LibreMetaverse's StringToBytes appends a NUL and BytesToString keeps it.
            byte[] stored = GroupNoticeBuckets.FormatStored(true, 7, Group, Item, Notice, "abc");

            Assert.That(stored[stored.Length - 1], Is.EqualTo((byte)0));
            Assert.That(Utils.BytesToString(stored, GroupNoticeBuckets.NameOffset, stored.Length - GroupNoticeBuckets.NameOffset), Is.EqualTo("abc\0"));
            Assert.That(GroupNoticeBuckets.ReadStored(stored).Name, Is.EqualTo("abc"));
        }

        [Test]
        public void TheIMBucketHasTheNameOnceAndOneNulWhetherOrNotTheStoredNameHadOne()
        {
            byte[] fromNamed = GroupNoticeBuckets.FormatForIM(true, 7, Group, "abc");
            byte[] fromNamedWithNul = GroupNoticeBuckets.FormatForIM(true, 7, Group, "abc\0");

            Assert.That(fromNamedWithNul, Is.EqualTo(fromNamed));
            Assert.That(fromNamed.Skip(18).ToArray(), Is.EqualTo(new byte[] { (byte)' ', (byte)'a', (byte)'b', (byte)'c', 0 }));
            Assert.That(fromNamed[0], Is.EqualTo((byte)1));
            Assert.That(fromNamed[1], Is.EqualTo((byte)7));
            Assert.That(new UUID(fromNamed, 2), Is.EqualTo(Group));
        }

        [Test]
        public void TheIMBucketOfANoticeWithoutAnAttachmentIsTheOneTheViewersAlwaysGot()
        {
            byte[] bucket = GroupNoticeBuckets.FormatForIM(false, 0, Group, string.Empty);

            Assert.That(bucket, Has.Length.EqualTo(20));
            Assert.That(bucket[0], Is.EqualTo((byte)0));
            Assert.That(bucket.Skip(18).ToArray(), Is.EqualTo(new byte[] { (byte)' ', 0 }));
        }

        // ---- (b) the old layout and the no-attachment forms ----------------------------------------------------

        private static byte[] OldLayout(string name)
        {
            byte[] nameBytes = Utils.StringToBytes(name);
            byte[] bucket = new byte[34 + nameBytes.Length];
            bucket[0] = 1;
            bucket[1] = 6;
            Owner.ToBytes(bucket, 2);
            Item.ToBytes(bucket, 18);
            nameBytes.CopyTo(bucket, 34);
            return bucket;
        }

        [TestCase("short")]
        [TestCase("An item whose name has forty letters ok")]
        public void AnOldLayoutBucketReadsItsNameAtThirtyFour(string name)
        {
            var read = GroupNoticeBuckets.ReadStored(OldLayout(name));

            Assert.That(read.HasAttachment, Is.True);
            Assert.That(read.AssetType, Is.EqualTo((byte)6));
            Assert.That(read.OwnerId, Is.EqualTo(Owner));
            Assert.That(read.ItemId, Is.EqualTo(Item));
            Assert.That(read.NoticeId, Is.EqualTo(UUID.Zero));
            Assert.That(read.Name, Is.EqualTo(name));
        }

        [Test]
        public void ANineteenByteAndAFiftyThreeByteNoAttachmentRowReadAsNone()
        {
            var nineteen = GroupNoticeBuckets.ReadStored(GroupNoticeBuckets.FormatStoredWithoutAttachment(Group));
            var fiftyThree = GroupNoticeBuckets.ReadStored(GroupNoticeBuckets.FormatStored(false, 0, Group, UUID.Zero, Notice, null));

            Assert.That(GroupNoticeBuckets.FormatStoredWithoutAttachment(Group), Has.Length.EqualTo(19));
            Assert.That(GroupNoticeBuckets.FormatStored(false, 0, Group, UUID.Zero, Notice, null), Has.Length.EqualTo(53));
            foreach (var read in new[] { nineteen, fiftyThree })
            {
                Assert.That(read.HasAttachment, Is.False);
                Assert.That(read.Name, Is.EqualTo(string.Empty));
                Assert.That(read.ItemId, Is.EqualTo(UUID.Zero));
            }
            Assert.That(fiftyThree.NoticeId, Is.EqualTo(Notice));
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(19)]
        [TestCase(34)]
        public void ATruncatedOrEmptyStoredBucketReadsAsNoAttachmentAndDoesNotThrow(int length)
        {
            byte[] bucket = new byte[length];
            for (int i = 0; i < length; i++)
                bucket[i] = 1;

            Assert.That(GroupNoticeBuckets.ReadStored(bucket).HasAttachment, Is.False);
            Assert.That(GroupNoticeBuckets.ReadStored(null).HasAttachment, Is.False);
        }

        // ---- (c) the offline wrapper ---------------------------------------------------------------------------

        [Test]
        public void TheOfflineWrapperRoundTrips()
        {
            byte[] im = GroupNoticeBuckets.FormatForIM(true, 7, Group, "name");

            byte[] wrapped = GroupNoticeBuckets.WrapOffline(Notice, im);

            Assert.That(wrapped, Has.Length.EqualTo(20 + im.Length));
            Assert.That(wrapped.Take(4).ToArray(), Is.EqualTo(new byte[] { 0xFF, 0, 0, 0 }));
            Assert.That(GroupNoticeBuckets.TryUnwrapOffline(wrapped, out UUID notice, out byte[] unwrapped), Is.True);
            Assert.That(notice, Is.EqualTo(Notice));
            Assert.That(unwrapped, Is.EqualTo(im));
        }

        [Test]
        public void ATruncatedOfflineBucketOfThirtyThreeBytesStillYieldsTheNoticeId()
        {
            // What a non-strict MySQL kept of the first 45 base64 characters: 33 bytes.
            byte[] wrapped = GroupNoticeBuckets.WrapOffline(Notice, GroupNoticeBuckets.FormatForIM(true, 7, Group, "name of the item"));
            byte[] truncated = Convert.FromBase64String(Convert.ToBase64String(wrapped).Substring(0, 44));
            Assert.That(truncated, Has.Length.EqualTo(33));

            Assert.That(GroupNoticeBuckets.TryUnwrapOffline(truncated, out UUID notice, out byte[] rest), Is.True);
            Assert.That(notice, Is.EqualTo(Notice));
            Assert.That(rest, Has.Length.EqualTo(13));
        }

        [Test]
        public void AViewersOwnIMBucketAndAShortOneAreNotOfflineBuckets()
        {
            Assert.That(GroupNoticeBuckets.TryUnwrapOffline(GroupNoticeBuckets.FormatForIM(true, 7, Group, "x"), out _, out _), Is.False);
            Assert.That(GroupNoticeBuckets.TryUnwrapOffline(new byte[19], out _, out _), Is.False);
            Assert.That(GroupNoticeBuckets.TryUnwrapOffline(null, out _, out _), Is.False);
            Assert.That(GroupNoticeBuckets.TryUnwrapOffline(new byte[] { 0xFF, 0, 0, 0 }, out _, out _), Is.False);
        }

        [Test]
        public void AnOfflineBucketOfAGroupNoticeIsLongerThanFortyFiveBase64Characters()
        {
            // The arithmetic of brief 33: with no attachment at all, 40 bytes, 56 characters, which varchar(45) refused.
            byte[] wrapped = GroupNoticeBuckets.WrapOffline(Notice, GroupNoticeBuckets.FormatForIM(false, 0, Group, string.Empty));

            Assert.That(wrapped, Has.Length.EqualTo(40));
            Assert.That(Convert.ToBase64String(wrapped), Has.Length.EqualTo(56));
        }

        // ---- (d) the bucket a viewer sends ---------------------------------------------------------------------

        private static GroupNoticeBuckets.ViewerBucketKind Parse(byte[] bucket, out UUID item, out UUID owner)
        {
            return GroupNoticeBuckets.ParseViewerBucket(bucket, out item, out owner);
        }

        [Test]
        public void TheBucketLibreMetaverseSendsIsReadAndHasNoHeaderLine()
        {
            // The real bytes of a library client's notice (GroupNotice.SerializeAttachment): LLSD XML from "<llsd>", no
            // header, no NUL. The code before brief 33 cut the first 14 characters off every attachment bucket, which for
            // these bytes leaves "ey>item_id</key>..." and throws.
            var notice = new GroupNotice { Subject = "s", Message = "m", OwnerID = Owner, AttachmentID = Item };
            byte[] bucket = notice.SerializeAttachment();
            Assert.That(Encoding.UTF8.GetString(bucket), Does.StartWith("<llsd>"));

            Assert.That(Parse(bucket, out UUID item, out UUID owner), Is.EqualTo(GroupNoticeBuckets.ViewerBucketKind.Attachment));
            Assert.That(item, Is.EqualTo(Item));
            Assert.That(owner, Is.EqualTo(Owner));
        }

        [Test]
        public void TheBucketLibreMetaverseSendsForNoAttachmentIsEmptyAndMeansNoAttachment()
        {
            // Brief 33 expected "empty" to be a failure; the library sends it for a notice with nothing attached
            // (see GroupNotice.SerializeAttachment), and the code before this change threw on it.
            byte[] bucket = new GroupNotice { Subject = "s", Message = "m" }.SerializeAttachment();
            Assert.That(bucket, Is.Empty);

            Assert.That(Parse(bucket, out _, out _), Is.EqualTo(GroupNoticeBuckets.ViewerBucketKind.NoAttachment));
        }

        private static readonly string[] Prefixes =
        {
            "",                                  // none
            "<? LLSD/XML ?>\n",                  // the 14 characters and a newline the code assumed
            "<? LLSD/XML ?>",                    // without the newline
            "<?xml version=\"1.0\" ?>\n",        // an XML declaration (22 characters)
            "\n  ",                              // white space
            "﻿",                            // a byte order mark
        };

        [Test]
        public void TheXmlIsFoundWhateverComesBeforeItAndWhateverFollows([ValueSource(nameof(Prefixes))] string prefix,
            [Values("", "\0", "\n", "\0\0", " \r\n\0")] string suffix)
        {
            byte[] bucket = Bytes(prefix + LlsdXml(Item, Owner) + suffix);

            Assert.That(Parse(bucket, out UUID item, out UUID owner), Is.EqualTo(GroupNoticeBuckets.ViewerBucketKind.Attachment));
            Assert.That(item, Is.EqualTo(Item));
            Assert.That(owner, Is.EqualTo(Owner));
        }

        [Test]
        public void XmlWithWhitespaceExtraKeysAndAnUpperCaseUuidIsStillRead()
        {
            string xml = "<llsd>\n <map>\n  <key>owner_id</key><uuid> " + Owner.ToString().ToUpperInvariant() + " </uuid>\n" +
                         "  <key>extra</key><integer>4</integer>\n  <key>item_id</key><uuid>" + Item + "</uuid>\n </map>\n</llsd>\n";

            Assert.That(Parse(Bytes(xml), out UUID item, out UUID owner), Is.EqualTo(GroupNoticeBuckets.ViewerBucketKind.Attachment));
            Assert.That(item, Is.EqualTo(Item));
            Assert.That(owner, Is.EqualTo(Owner));
        }

        [TestCase(new byte[] { 0 })]
        [TestCase(new byte[] { 0, 0 })]
        [TestCase(new byte[0])]
        public void NoAttachmentIsOneOrTwoNulBytesOrNothing(byte[] bucket)
        {
            Assert.That(Parse(bucket, out UUID item, out UUID owner), Is.EqualTo(GroupNoticeBuckets.ViewerBucketKind.NoAttachment));
            Assert.That(item, Is.EqualTo(UUID.Zero));
            Assert.That(owner, Is.EqualTo(UUID.Zero));
        }

        private static readonly byte[][] Unreadable =
        {
            null,
            new byte[] { 1 },
            new byte[] { 0, 0, 0 },
            Bytes("not llsd at all"),
            Bytes("<llsd>"),
            Bytes("<llsd><map><key>item_id</key><uuid>66666666-7777-8888-9999-aaaaaaaaaaaa</uuid>"),         // cut off
            Bytes("<llsd><map></map></llsd>"),                                                                 // no ids
            Bytes("<llsd><map><key>item_id</key><uuid>66666666-7777-8888-9999-aaaaaaaaaaaa</uuid></map></llsd>"),   // no owner
            Bytes("<llsd><string>hello</string></llsd>"),                                                      // not a map
            Bytes("<llsd><map><key>item_id</key><uuid>00000000-0000-0000-0000-000000000000</uuid><key>owner_id</key><uuid>00000000-0000-0000-0000-000000000000</uuid></map></llsd>"),
            new byte[] { 0xFF, 0xFE, 0x3C, 0x00, 0x6C, 0x00 },                                                // not UTF-8
            Enumerable.Range(0, 300).Select(i => (byte)(i * 7)).ToArray(),                                     // noise
        };

        // ---- a DOCTYPE (review of brief 33, finding 9) ---------------------------------------------------------

        [Test]
        public void ADoctypeBeforeAMapWithBothIdsIsIgnoredAndTheAttachmentIsRead()
        {
            // The text is cut to start at "<llsd", so a DOCTYPE in front never reaches the parser.
            byte[] bucket = Bytes("<?xml version=\"1.0\"?><!DOCTYPE llsd [<!ENTITY a \"b\">]>" + LlsdXml(Item, Owner));

            var kind = GroupNoticeBuckets.ParseViewerBucket(bucket, out UUID item, out UUID owner);

            Assert.That(kind, Is.EqualTo(GroupNoticeBuckets.ViewerBucketKind.Attachment));
            Assert.That(item, Is.EqualTo(Item));
            Assert.That(owner, Is.EqualTo(Owner));
        }

        [Test]
        public void AnEntityADoctypeDefinesIsNeverExpandedIntoAnId()
        {
            // An id given as an entity the DOCTYPE defines: no entity is expanded, so the ids are not there and the notice is refused.
            string xml = "<!DOCTYPE llsd [<!ENTITY id \"" + Item + "\">]><llsd><map><key>item_id</key><uuid>&id;</uuid><key>owner_id</key><uuid>" + Owner + "</uuid></map></llsd>";

            var kind = GroupNoticeBuckets.ParseViewerBucket(Bytes(xml), out UUID item, out UUID owner);

            Assert.That(kind, Is.EqualTo(GroupNoticeBuckets.ViewerBucketKind.Unreadable));
            Assert.That(item, Is.EqualTo(UUID.Zero));
            Assert.That(owner, Is.EqualTo(UUID.Zero));
        }

        [Test]
        public void ADoctypeInsideTheLlsdElementIsRefusedWithoutThrowing()
        {
            // A DOCTYPE the parser does see (after the start of the llsd element) is not allowed there: Unreadable, no throw.
            string xml = "<llsd><!DOCTYPE x [<!ENTITY a \"b\">]><map><key>item_id</key><uuid>" + Item + "</uuid><key>owner_id</key><uuid>" + Owner + "</uuid></map></llsd>";

            var kind = GroupNoticeBuckets.ParseViewerBucket(Bytes(xml), out UUID item, out UUID owner);

            Assert.That(kind, Is.EqualTo(GroupNoticeBuckets.ViewerBucketKind.Unreadable));
            Assert.That(item, Is.EqualTo(UUID.Zero));
        }

        [Test]
        public void AnUnreadableBucketIsReportedAndNeverThrows([ValueSource(nameof(Unreadable))] byte[] bucket)
        {
            UUID item = UUID.Random(), owner = UUID.Random();

            GroupNoticeBuckets.ViewerBucketKind kind = GroupNoticeBuckets.ParseViewerBucket(bucket, out item, out owner);

            Assert.That(kind, Is.EqualTo(GroupNoticeBuckets.ViewerBucketKind.Unreadable));
            Assert.That(item, Is.EqualTo(UUID.Zero));
            Assert.That(owner, Is.EqualTo(UUID.Zero));
        }

        // ---- the old arithmetic, pinned so it is not forgotten --------------------------------------------------

        [Test]
        public void TheFixedFourteenCharacterCutOfTheOldCodeFailsOnTheLibraryBucket()
        {
            // What OnInstantMessage did before: Utils.BytesToString(bucket).Remove(0, 14).Trim() then LLSD. Kept here as the
            // evidence for hypothesis 1 of brief 33; the module no longer does this.
            byte[] bucket = new GroupNotice { Subject = "s", Message = "m", OwnerID = Owner, AttachmentID = Item }.SerializeAttachment();
            string cut = Utils.BytesToString(bucket).Remove(0, 14).Trim();

            UUID recovered = UUID.Zero;
            try { recovered = ((LibreMetaverse.StructuredData.OSDMap)LibreMetaverse.StructuredData.OSDParser.DeserializeLLSDXml(cut))["item_id"].AsUUID(); }
            catch (Exception) { }
            Assert.That(recovered, Is.Not.EqualTo(Item), "the old cut does not recover the item id");
            Assert.That(() => Utils.BytesToString(new byte[0]).Remove(0, 14), Throws.TypeOf<ArgumentOutOfRangeException>());
        }
    }
}
