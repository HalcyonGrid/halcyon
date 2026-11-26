using System;
using LibreMetaverse;

namespace Halcyon.Framework
{
    /// <summary>
    /// The one byte a stock Firestorm 7.2.5 viewer (and every Second Life viewer before Linden's 2026-11-02 fix) adds to a buffered upload: <c>LLBufferedAssetUploadInfo::prepareUpload</c> writes
    /// <c>mContents.length() + 1</c> bytes, the std::string's terminator, so a notecard, a script, a gesture, a setting or a material arrives with one 0x00 after the content. Second Life's own
    /// readers ignore it. A script or a notecard is text a person wrote, so the byte is the transport's and not part of it: exactly one trailing NUL of a text asset (script, notecard, gesture) is dropped where the body becomes the
    /// asset that is stored (and recorded, for a notecard). A NUL inside the text, a second trailing one and any NUL on a binary asset are the content's and stay.
    /// </summary>
    public static class BufferedUploadNul
    {
        /// <summary>Whether the asset type is one this applies to: a script, a notecard or a gesture (text a person wrote or a viewer wrote as text).</summary>
        public static bool AppliesTo(sbyte assetType)
        {
            return assetType == (sbyte)AssetType.LSLText || assetType == (sbyte)AssetType.Notecard || assetType == (sbyte)AssetType.Gesture;
        }

        /// <summary>
        /// The body of a script, a notecard or a gesture without the one NUL that ends it, when it ends in one; the same array when it does not, and for any other asset type. Exactly one is removed, so a body
        /// that ends in two keeps the first.
        /// </summary>
        public static byte[] StripOne(sbyte assetType, byte[] data)
        {
            if (data == null || data.Length == 0 || !AppliesTo(assetType) || data[data.Length - 1] != 0)
                return data;

            byte[] stripped = new byte[data.Length - 1];
            Buffer.BlockCopy(data, 0, stripped, 0, stripped.Length);
            return stripped;
        }
    }
}
