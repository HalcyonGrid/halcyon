// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using Halcyon.Framework;
using SkiaSharp;

namespace Halcyon.Region.CoreModules.Avatar.Profiles
{
    /// <summary>
    /// What a profile picture upload must be before it is stored as an asset (handoff brief 20 item 2, <c>docs/profiles.md</c>). The viewer converts the picture to JPEG 2000 at most 256 by 256
    /// pixels and posts it (<c>post_profile_image</c>, <c>LLProfileImagePicker</c>: <c>MAX_DIM</c> 256, content type <c>application/jp2</c>); the region does not trust that: the bytes are a
    /// JPEG 2000 codestream (the start of image marker, then the size marker), bare or in a JP2 file (the boxes are walked to the codestream box; the file Halcyon's own encoder writes is one),
    /// within the byte limit, with sides within the pixel limit and one to four components, and they must decode and be the size they say.
    /// The size marker is read before anything is decoded, so a small file that claims a huge picture is refused without paying for it.
    /// </summary>
    public static class ProfileImageRules
    {
        /// <summary>The bytes of the codestream's start: SOC (<c>FF4F</c>) and SIZ (<c>FF51</c>).</summary>
        private static readonly byte[] Start = { 0xFF, 0x4F, 0xFF, 0x51 };

        /// <summary>The bytes of the SIZ marker segment this reads: from the codestream's start, the marker (2 and 2), the length (2), the capabilities (2), the reference grid (8), the image offset (8), the tiling (16) and the component count (2) at offset 40.</summary>
        private const int HeaderBytes = 42;

        /// <summary>The 12 bytes a JP2 file starts with: the signature box.</summary>
        private static readonly byte[] Jp2Signature = { 0x00, 0x00, 0x00, 0x0C, 0x6A, 0x50, 0x20, 0x20, 0x0D, 0x0A, 0x87, 0x0A };

        /// <summary>The most boxes walked before the codestream box must have been found: a picture has a handful.</summary>
        private const int MaxBoxes = 32;

        /// <summary>True when the bytes are an acceptable picture; otherwise <paramref name="reason"/> says why, in words that name no byte of the upload.</summary>
        public static bool TryCheck(byte[] data, int maxBytes, int maxDimension, out string reason)
        {
            reason = null;
            if (data == null || data.Length == 0)
            {
                reason = "empty";
                return false;
            }

            if (data.Length > maxBytes)
            {
                reason = "too large";
                return false;
            }

            if (!TryFindCodestream(data, out int at))
            {
                reason = "not a JPEG 2000 codestream";
                return false;
            }

            long width = (long)ReadUInt32(data, at + 8) - ReadUInt32(data, at + 16);
            long height = (long)ReadUInt32(data, at + 12) - ReadUInt32(data, at + 20);
            int components = (data[at + 40] << 8) | data[at + 41];
            if (width < 1 || height < 1 || width > maxDimension || height > maxDimension)
            {
                reason = "wrong size";
                return false;
            }

            if (components < 1 || components > 4)
            {
                reason = "wrong number of components";
                return false;
            }

            if (!J2K.TryDecode(data, out SKBitmap bitmap))
            {
                reason = "not decodable";
                return false;
            }

            using (bitmap)
            {
                if (bitmap.Width != width || bitmap.Height != height)
                {
                    reason = "not what its header says";
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Where the codestream starts: 0 for a bare one, else (a JP2 file) the first byte of the payload of its <c>jp2c</c> box, which must begin with the codestream's markers and be long enough
        /// to hold the size marker. The boxes are walked by their declared lengths, never past the end of the data and at most <see cref="MaxBoxes"/>.
        /// </summary>
        private static bool TryFindCodestream(byte[] data, out int at)
        {
            at = 0;
            if (HasStartAt(data, 0))
                return true;

            if (data.Length < Jp2Signature.Length)
                return false;
            for (int i = 0; i < Jp2Signature.Length; i++)
                if (data[i] != Jp2Signature[i])
                    return false;

            long position = 0;
            for (int boxes = 0; boxes < MaxBoxes && position + 8 <= data.Length; boxes++)
            {
                long length = ReadUInt32(data, (int)position);
                long headerSize = 8;
                bool codestream = data[position + 4] == (byte)'j' && data[position + 5] == (byte)'p' && data[position + 6] == (byte)'2' && data[position + 7] == (byte)'c';

                if (length == 1)
                {
                    if (position + 16 > data.Length)
                        return false;
                    ulong large = ((ulong)ReadUInt32(data, (int)position + 8) << 32) | ReadUInt32(data, (int)position + 12);
                    if (large > (ulong)data.Length)
                        return false;
                    length = (long)large;
                    headerSize = 16;
                }
                else if (length == 0)
                {
                    length = data.Length - position;   // the last box runs to the end
                }

                if (length < headerSize || position + length > data.Length)
                    return false;

                if (codestream)
                {
                    at = (int)(position + headerSize);
                    return HasStartAt(data, at);
                }

                position += length;
            }

            return false;
        }

        private static bool HasStartAt(byte[] data, int at)
        {
            if (at < 0 || at + HeaderBytes > data.Length)
                return false;
            return data[at] == Start[0] && data[at + 1] == Start[1] && data[at + 2] == Start[2] && data[at + 3] == Start[3];
        }

        private static uint ReadUInt32(byte[] data, int at)
        {
            return ((uint)data[at] << 24) | ((uint)data[at + 1] << 16) | ((uint)data[at + 2] << 8) | data[at + 3];
        }
    }
}
