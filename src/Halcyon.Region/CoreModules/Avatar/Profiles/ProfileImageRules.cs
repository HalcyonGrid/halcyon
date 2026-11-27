// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Threading;
using Halcyon.Framework;

namespace Halcyon.Region.CoreModules.Avatar.Profiles
{
    /// <summary>
    /// What a profile picture upload must be before it is stored as an asset (handoff brief 20 item 2, <c>docs/profiles.md</c>). The viewer converts the picture to JPEG 2000 at most 256 by 256
    /// pixels and posts it (<c>LLProfileImagePicker::notify</c>: <c>MAX_DIM</c> 256, content type <c>application/jp2</c>); the region does not trust that: the bytes are a
    /// JPEG 2000 codestream (the start of image marker, then the size marker), bare or in a JP2 file (the boxes are walked to the codestream box; a client's upload may be one, Halcyon's own encoder writes the bare form),
    /// within the byte limit, with sides within the pixel limit, one to four components, a tile size of at least 64 (unless the picture is smaller) and at most 256 tiles, a main header that ends
    /// in a tile-part, tile-parts that end where they say and an end-of-codestream marker after the last: all read from the header and the markers, before anything is decoded, so a small file that
    /// claims a huge picture or a huge number of tiles, or ends where it should not, is refused without paying for it. Then it must decode, within a slot of <see cref="ProfileImageDecodeGate"/>
    /// and its time budget, and be the size it says. What is kept is the bare codestream, cut at its end marker: whatever a JP2 wrapper or a sender added is dropped.
    /// </summary>
    public static class ProfileImageRules
    {
        /// <summary>The bytes of the codestream's start: SOC (<c>FF4F</c>) and SIZ (<c>FF51</c>).</summary>
        private static readonly byte[] Start = { 0xFF, 0x4F, 0xFF, 0x51 };

        /// <summary>The bytes of the SIZ marker segment this reads: from the codestream's start, the marker (2 and 2), the length (2), the capabilities (2), the reference grid (8), the image offset (8), the tiling (16) and the component count (2) at offset 40.</summary>
        private const int HeaderBytes = 42;

        /// <summary>What <see cref="TryCheck(byte[], int, int, ProfileImageDecodeGate, out byte[], out string)"/> says when the process is already decoding as many pictures as it allows: the answer is 503, the ticket is spent.</summary>
        public const string BusyReason = "busy";

        /// <summary>The smallest tile side of a picture that is itself 64 or more wide (or high), and the most tiles: a tile is state the decoder allocates, and the viewer writes few.</summary>
        private const int MinTileSide = 64;
        private const int MaxTiles = 256;

        /// <summary>The most marker segments walked in the main header and tile-parts walked after it: a picture has a handful of each.</summary>
        private const int MaxSegments = 256;
        private const int MaxTileParts = 4096;

        /// <summary>The 12 bytes a JP2 file starts with: the signature box.</summary>
        private static readonly byte[] Jp2Signature = { 0x00, 0x00, 0x00, 0x0C, 0x6A, 0x50, 0x20, 0x20, 0x0D, 0x0A, 0x87, 0x0A };

        /// <summary>The most boxes walked before the codestream box must have been found: a picture has a handful.</summary>
        private const int MaxBoxes = 32;

        /// <summary>As <see cref="TryCheck(byte[], int, int, ProfileImageDecodeGate, out byte[], out string)"/> with the process's own gate.</summary>
        public static bool TryCheck(byte[] data, int maxBytes, int maxDimension, out byte[] codestream, out string reason)
        {
            return TryCheck(data, maxBytes, maxDimension, ProfileImageDecodeGate.Shared, out codestream, out reason);
        }

        /// <summary>
        /// True when the bytes are an acceptable picture, and <paramref name="codestream"/> is what to store: the bare codestream from its start to its end marker. Otherwise <paramref name="reason"/>
        /// says why, in words that name no byte of the upload (<see cref="BusyReason"/> when no decode slot was free).
        /// </summary>
        public static bool TryCheck(byte[] data, int maxBytes, int maxDimension, ProfileImageDecodeGate gate, out byte[] codestream, out string reason)
        {
            codestream = null;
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

            if (!TryFindCodestream(data, out int at, out int limit))
            {
                reason = "not a JPEG 2000 codestream";
                return false;
            }

            long xsiz = ReadUInt32(data, at + 8), ysiz = ReadUInt32(data, at + 12), xo = ReadUInt32(data, at + 16), yo = ReadUInt32(data, at + 20);
            long width = xsiz - xo;
            long height = ysiz - yo;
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

            if (!TilingIsAcceptable(data, at, xsiz, ysiz, xo, yo, width, height, out long tiles))
            {
                reason = "wrong tiling";
                return false;
            }

            if (!TryMeasureCodestream(data, at, limit, tiles, out int length))
            {
                reason = "truncated";
                return false;
            }

            byte[] bare = new byte[length];
            Buffer.BlockCopy(data, at, bare, 0, length);

            IDisposable slot = gate.TryEnter();
            if (slot == null)
            {
                reason = BusyReason;
                return false;
            }

            using (slot)
            using (CancellationTokenSource budget = gate.NewBudget())
            {
                int decodedWidth, decodedHeight;
                try
                {
                    // What this upload may cost: no more pixels than the settings allow, and working memory in proportion (32 bytes a pixel is eight times what four components of integers need).
                    long pixels = (long)maxDimension * maxDimension;
                    if (!J2K.TryDecodeUntrusted(bare, pixels, Math.Max(16L * 1024 * 1024, pixels * 32), MaxTiles * 4L, budget.Token, out decodedWidth, out decodedHeight))
                    {
                        reason = "not decodable";
                        return false;
                    }
                }
                catch (OperationCanceledException)
                {
                    reason = "took too long";
                    return false;
                }

                if (decodedWidth != width || decodedHeight != height)
                {
                    reason = "not what its header says";
                    return false;
                }
            }

            codestream = bare;
            return true;
        }

        /// <summary>
        /// The tile grid the header declares (offsets 24 to 39 of the codestream: tile size, then the tile grid's origin): a tile of 64 or more on a side (unless the picture is smaller than that in that
        /// direction), a first tile that holds the picture's own first pixel, and at most <see cref="MaxTiles"/> tiles.
        /// </summary>
        private static bool TilingIsAcceptable(byte[] data, int at, long xsiz, long ysiz, long xo, long yo, long width, long height, out long tiles)
        {
            tiles = 0;
            long tileWidth = ReadUInt32(data, at + 24), tileHeight = ReadUInt32(data, at + 28);
            long tileX = ReadUInt32(data, at + 32), tileY = ReadUInt32(data, at + 36);
            if (tileWidth < 1 || tileHeight < 1)
                return false;
            if (tileX > xo || tileY > yo || tileX + tileWidth <= xo || tileY + tileHeight <= yo)
                return false;
            if ((tileWidth < MinTileSide && width >= MinTileSide) || (tileHeight < MinTileSide && height >= MinTileSide))
                return false;

            tiles = ((xsiz - tileX + tileWidth - 1) / tileWidth) * ((ysiz - tileY + tileHeight - 1) / tileHeight);
            return tiles >= 1 && tiles <= MaxTiles;
        }

        /// <summary>
        /// Walks the markers of the codestream that starts at <paramref name="at"/> and ends at or before <paramref name="limit"/>: the size marker segment (whose length must match the component count), the rest of
        /// the main header up to the first tile-part, then each tile-part by its declared length, then the end-of-codestream marker. <paramref name="length"/> is the codestream's length through that marker.
        /// False for a stream that has no tile-part, has a tile-part that is not all there, or does not end with the marker: such a body is not decoded.
        /// </summary>
        private static bool TryMeasureCodestream(byte[] data, int at, int limit, long tiles, out int length)
        {
            length = 0;
            int components = (data[at + 40] << 8) | data[at + 41];
            int sizLength = (data[at + 4] << 8) | data[at + 5];
            if (sizLength != 38 + 3 * components)
                return false;

            long position = (long)at + 4 + sizLength;
            int segments = 0;
            while (true)
            {
                if (position + 2 > limit || segments++ > MaxSegments)
                    return false;
                int marker = (data[position] << 8) | data[position + 1];
                if (marker == 0xFF90)
                    break;   // SOT: the main header is over
                if (marker < 0xFF4F || (marker >= 0xFF30 && marker <= 0xFF3F) || position + 4 > limit)
                    return false;
                int segment = (data[position + 2] << 8) | data[position + 3];
                if (segment < 2)
                    return false;
                position += 2 + segment;
            }

            int parts = 0, tilesSeen = 0;
            bool[] seen = new bool[tiles];
            while (position + 2 <= limit && data[position] == 0xFF && data[position + 1] == 0x90)
            {
                if (position + 12 > limit || parts++ > MaxTileParts)
                    return false;
                int lsot = (data[position + 2] << 8) | data[position + 3];
                int tile = (data[position + 4] << 8) | data[position + 5];
                long psot = ReadUInt32(data, (int)position + 6);
                if (lsot != 10 || tile >= tiles)
                    return false;
                if (!seen[tile])
                {
                    seen[tile] = true;
                    tilesSeen++;
                }

                if (psot == 0)
                {
                    // The last tile-part runs to the end marker, which must be the last two bytes there are.
                    if (limit - position < 14 || data[limit - 2] != 0xFF || data[limit - 1] != 0xD9 || tilesSeen != tiles)
                        return false;
                    length = limit - at;
                    return true;
                }

                if (psot < 14 || position + psot > limit)
                    return false;   // shorter than an SOT and an SOD, or longer than what was sent
                position += psot;
            }

            // Every tile the header declares has at least one tile-part, and the end marker follows the last.
            if (tilesSeen != tiles || position + 2 > limit || data[position] != 0xFF || data[position + 1] != 0xD9)
                return false;
            length = (int)(position + 2 - at);
            return true;
        }

        /// <summary>
        /// Where the codestream starts: 0 for a bare one, else (a JP2 file) the first byte of the payload of its <c>jp2c</c> box, which must begin with the codestream's markers and be long enough
        /// to hold the size marker; <paramref name="limit"/> is the end of what the codestream may use (the end of its box, or of the data). The boxes are walked by their declared lengths, never past the end of the data and at most <see cref="MaxBoxes"/>.
        /// </summary>
        private static bool TryFindCodestream(byte[] data, out int at, out int limit)
        {
            at = 0;
            limit = data.Length;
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
                    limit = (int)(position + length);   // the codestream is the box's payload: what follows the box is not part of it
                    return at + HeaderBytes <= limit && HasStartAt(data, at);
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
