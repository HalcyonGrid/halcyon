using System;
using System.Text;

using LibreMetaverse;
using LibreMetaverse.StructuredData;

namespace Halcyon.Region.OptionalModules.Avatar.FlexiGroups
{
    /// <summary>
    /// What a group notice's binary bucket looks like in each place it travels (brief 33), in one place: the bucket a
    /// viewer sends with a notice, the bucket stored in <c>osgroupnotice.BinaryBucket</c> (as hex text), the bucket in the
    /// IM a viewer receives, and the bucket that wraps the IM for an offline message (the <c>offlines</c> table, which the
    /// website toolkit fills). No state, no interface: the module and the provider call these directly.
    /// </summary>
    public static class GroupNoticeBuckets
    {
        /// <summary>Where the item's name starts in the stored bucket of releases before the sign and notice id were added.</summary>
        public const int OldNameOffset = 34;

        /// <summary>Where the item's name starts in the stored bucket the module writes today (after the sign, version and notice id).</summary>
        public const int NameOffset = 52;

        /// <summary>The first byte of an offline message's bucket: a viewer's IM bucket starts with 00 or 01.</summary>
        public const byte OfflineSign = 0xFF;

        /// <summary>Sign, three spare bytes and the 16-byte notice id, in front of the IM bucket in an offline message.</summary>
        public const int OfflineHeaderBytes = 4 + 16;

        private const int GroupIdOffset = 2;
        private const int ItemIdOffset = 18;
        private const int SignOffset = 34;
        private const int VersionOffset = 35;
        private const int NoticeIdOffset = 36;

        #region The bucket a viewer sends

        public enum ViewerBucketKind
        {
            /// <summary>The sender attached nothing.</summary>
            NoAttachment,
            /// <summary>An attachment, and <c>itemId</c> and <c>ownerId</c> were read from it.</summary>
            Attachment,
            /// <summary>Not understood: truncated, not LLSD, or without both ids. Refuse the notice.</summary>
            Unreadable,
        }

        /// <summary>
        /// Reads the bucket of a group notice IM. A viewer sends one byte 00 for no attachment (so do some two-byte
        /// forms), a library client sends nothing at all, and an attachment is LLSD XML of a map with <c>item_id</c> and
        /// <c>owner_id</c>, with or without a header line before it, with or without trailing NULs or whitespace. The XML
        /// is found by its <c>&lt;llsd</c> start, not by counting characters. Never throws.
        /// </summary>
        public static ViewerBucketKind ParseViewerBucket(byte[] bucket, out UUID itemId, out UUID ownerId)
        {
            itemId = UUID.Zero;
            ownerId = UUID.Zero;

            if (bucket == null)
                return ViewerBucketKind.Unreadable;

            // Nothing, or only NULs and a few of them: no attachment.
            if (bucket.Length <= 2 && Array.TrueForAll(bucket, b => b == 0))
                return ViewerBucketKind.NoAttachment;

            try
            {
                string text = Encoding.UTF8.GetString(bucket);
                int start = text.IndexOf("<llsd", StringComparison.Ordinal);
                if (start < 0)
                    return ViewerBucketKind.Unreadable;

                text = text.Substring(start).TrimEnd('\0', ' ', '\t', '\r', '\n');
                OSDMap map = OSDParser.DeserializeLLSDXml(text) as OSDMap;
                if (map == null)
                    return ViewerBucketKind.Unreadable;

                UUID item = map["item_id"].AsUUID();
                UUID owner = map["owner_id"].AsUUID();
                if (item == UUID.Zero || owner == UUID.Zero)
                    return ViewerBucketKind.Unreadable;

                itemId = item;
                ownerId = owner;
                return ViewerBucketKind.Attachment;
            }
            catch (Exception)
            {
                // Whatever is wrong with it, it is not an attachment we can use; the caller refuses the notice.
                return ViewerBucketKind.Unreadable;
            }
        }

        #endregion

        #region The stored bucket (osgroupnotice.BinaryBucket, hex text)

        /// <summary>What <see cref="ReadStored"/> finds in a stored bucket.</summary>
        public struct StoredNotice
        {
            public bool HasAttachment;
            public byte AssetType;
            /// <summary>Bytes 2 to 18: the sender's id in the oldest rows, the group's id in the ones written today.</summary>
            public UUID OwnerId;
            public UUID ItemId;
            /// <summary>The notice id kept inside the bucket; zero in the old layout.</summary>
            public UUID NoticeId;
            /// <summary>The item's name, without the NUL the writer appends.</summary>
            public string Name;
        }

        /// <summary>
        /// The stored bucket of a notice without an attachment, as the module writes it for a viewer's notice: 19 bytes.
        /// </summary>
        public static byte[] FormatStoredWithoutAttachment(UUID groupId)
        {
            byte[] bucket = new byte[19];
            bucket[0] = 0;                              // HasAttachment boolean
            bucket[1] = 0;                              // attachment type
            groupId.ToBytes(bucket, GroupIdOffset);
            bucket[18] = 0;                             // attachment name
            return bucket;
        }

        /// <summary>The longer stored format: flag, type, [2] group id, [18] item id, [34] 01, [35] 00, [36] notice id, [52] name.</summary>
        public static byte[] FormatStored(bool hasAttachment, byte assetType, UUID groupId, UUID itemId, UUID noticeId, string attachmentName)
        {
            byte[] bucket;
            if (hasAttachment)
            {
                byte[] nameBytes = Utils.StringToBytes(attachmentName);
                if (nameBytes.Length == 0)
                    nameBytes = new byte[1];            // StringToBytes gives nothing for "" or null: still end the name with its NUL
                bucket = new byte[NameOffset + nameBytes.Length];
                bucket[0] = 1;                          // HasAttachment boolean
                bucket[1] = assetType;                  // attachment asset/inventory type
                groupId.ToBytes(bucket, GroupIdOffset);
                itemId.ToBytes(bucket, ItemIdOffset);
                Array.Copy(nameBytes, 0, bucket, NameOffset, nameBytes.Length);
            }
            else
            {
                bucket = new byte[NameOffset + 1];      // name: one NUL
            }
            bucket[SignOffset] = 1;                     // sign of the extended format
            bucket[VersionOffset] = 0;                  // its version
            noticeId.ToBytes(bucket, NoticeIdOffset);
            return bucket;
        }

        /// <summary>
        /// Reads a stored bucket in either layout. A bucket of 52 bytes or more with 01 00 at bytes 34 and 35 is the
        /// longer layout (the name at 52; 52 bytes is a row written before an empty name got its NUL); a longer-than-34 bucket that has an attachment and no such sign is the old
        /// layout (the name at 34); anything else has no attachment. Never throws.
        /// </summary>
        public static StoredNotice ReadStored(byte[] bucket)
        {
            StoredNotice notice = new StoredNotice { Name = string.Empty };
            if (bucket == null || bucket.Length <= OldNameOffset)
                return notice;

            int nameOffset = OldNameOffset;
            if (bucket.Length >= NameOffset && bucket[SignOffset] == 1 && bucket[VersionOffset] == 0)
            {
                nameOffset = NameOffset;
                notice.NoticeId = new UUID(bucket, NoticeIdOffset);
            }

            if (bucket[0] == 0)
                return notice;

            notice.HasAttachment = true;
            notice.AssetType = bucket[1];
            notice.OwnerId = new UUID(bucket, GroupIdOffset);
            notice.ItemId = new UUID(bucket, ItemIdOffset);
            notice.Name = Utils.BytesToString(bucket, nameOffset, bucket.Length - nameOffset).TrimEnd('\0');
            return notice;
        }

        #endregion

        #region The bucket in the IM a viewer receives

        /// <summary>Flag, type, group id, then a space, the name and a NUL: the notice IM's bucket.</summary>
        public static byte[] FormatForIM(bool hasAttachment, byte assetType, UUID groupId, string attachmentName)
        {
            byte[] nameBytes = Utils.StringToBytes(" " + (attachmentName ?? string.Empty).TrimEnd('\0'));
            byte[] bucket = new byte[18 + nameBytes.Length];
            bucket[0] = hasAttachment ? (byte)0x01 : (byte)0x00;
            bucket[1] = assetType;
            groupId.ToBytes(bucket, GroupIdOffset);
            Array.Copy(nameBytes, 0, bucket, 18, nameBytes.Length);
            return bucket;
        }

        #endregion

        #region The offline bucket (offlines.binaryBucket, base64 text in the toolkit's table)

        /// <summary>FF 00 00 00, the notice id, then the IM bucket.</summary>
        public static byte[] WrapOffline(UUID noticeId, byte[] imBucket)
        {
            imBucket = imBucket ?? new byte[0];
            byte[] bucket = new byte[OfflineHeaderBytes + imBucket.Length];
            bucket[0] = OfflineSign;
            noticeId.ToBytes(bucket, 4);
            imBucket.CopyTo(bucket, OfflineHeaderBytes);
            return bucket;
        }

        /// <summary>
        /// Reads the notice id and the IM bucket from an offline bucket. Only the header is needed: a bucket cut short
        /// after the notice id (a grid whose column was too narrow kept 33 bytes) still yields the id. False when the
        /// bucket is not an offline notice bucket (a viewer's own IM bucket, which is delivered as it is).
        /// </summary>
        public static bool TryUnwrapOffline(byte[] bucket, out UUID noticeId, out byte[] imBucket)
        {
            noticeId = UUID.Zero;
            imBucket = new byte[0];
            if (bucket == null || bucket.Length < OfflineHeaderBytes || bucket[0] != OfflineSign)
                return false;

            noticeId = new UUID(bucket, 4);
            imBucket = new byte[bucket.Length - OfflineHeaderBytes];
            Array.Copy(bucket, OfflineHeaderBytes, imBucket, 0, imBucket.Length);
            return true;
        }

        #endregion
    }
}
