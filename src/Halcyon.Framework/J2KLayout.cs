// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;

namespace Halcyon.Framework
{
    /// <summary>The order in which a JPEG 2000 codestream lists its packets (the progression order of the COD marker segment).</summary>
    public enum J2KProgression
    {
        LRCP = 0,
        RLCP = 1,
        RPCL = 2,
        PCRL = 3,
        CPRL = 4,
    }

    /// <summary>
    /// What the main header of a JPEG 2000 file says about how it is built: the facts a viewer's decoder and its byte-range fetching depend on (docs/aperture/api.md, "The JPEG 2000 layout a viewer reads").
    /// Read from the bytes alone, with no decoder, so that a test or a start-up check can say what a file is without decoding it.
    /// </summary>
    public sealed class J2KLayout
    {
        /// <summary>True when the file is wrapped in JP2 boxes; false for a raw codestream, which starts with the marker bytes FF4F FF51.</summary>
        public bool Wrapped { get; private set; }

        public int Width { get; private set; }

        public int Height { get; private set; }

        public int Components { get; private set; }

        public int TileWidth { get; private set; }

        public int TileHeight { get; private set; }

        public J2KProgression Progression { get; private set; }

        /// <summary>Quality layers.</summary>
        public int Layers { get; private set; }

        /// <summary>Decomposition levels: one fewer than the resolutions the file holds.</summary>
        public int DecompositionLevels { get; private set; }

        public int CodeBlockWidth { get; private set; }

        public int CodeBlockHeight { get; private set; }

        /// <summary>True for the reversible 5/3 filter (lossless), false for the irreversible 9/7.</summary>
        public bool Reversible { get; private set; }

        /// <summary>Reads the layout of <paramref name="data"/>, a raw codestream or a JP2 file; false when it is neither, or its main header is cut short or has no SIZ or COD segment.</summary>
        public static bool TryRead(byte[] data, out J2KLayout layout)
        {
            layout = null;
            if (data == null)
                return false;

            int start;
            bool wrapped;
            if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0x4F)
            {
                start = 0;
                wrapped = false;
            }
            else if (!TryFindCodestream(data, out start))
            {
                return false;
            }
            else
            {
                wrapped = true;
            }

            J2KLayout found = new J2KLayout { Wrapped = wrapped };
            bool haveSiz = false, haveCod = false;
            int pos = start + 2;
            while (pos + 4 <= data.Length)
            {
                int marker = (data[pos] << 8) | data[pos + 1];
                if (marker == 0xFF90 || marker == 0xFF93)   // the first tile-part or the start of data: the main header is over
                    break;

                int length = (data[pos + 2] << 8) | data[pos + 3];
                int body = pos + 4;
                if (length < 2 || pos + 2 + length > data.Length)
                    return false;

                if (marker == 0xFF51 && length >= 41)
                {
                    long xsiz = U32(data, body + 2), ysiz = U32(data, body + 6), xo = U32(data, body + 10), yo = U32(data, body + 14);
                    long xt = U32(data, body + 18), yt = U32(data, body + 22);
                    found.Width = (int)(xsiz - xo);
                    found.Height = (int)(ysiz - yo);
                    found.TileWidth = (int)xt;
                    found.TileHeight = (int)yt;
                    found.Components = (data[body + 34] << 8) | data[body + 35];
                    haveSiz = true;
                }
                else if (marker == 0xFF52 && length >= 12)
                {
                    int progression = data[body + 1];
                    if (progression > 4)
                        return false;
                    found.Progression = (J2KProgression)progression;
                    found.Layers = (data[body + 2] << 8) | data[body + 3];
                    found.DecompositionLevels = data[body + 5];
                    found.CodeBlockWidth = 1 << ((data[body + 6] & 15) + 2);
                    found.CodeBlockHeight = 1 << ((data[body + 7] & 15) + 2);
                    found.Reversible = data[body + 9] == 1;
                    haveCod = true;
                }

                pos += 2 + length;
            }

            if (!haveSiz || !haveCod)
                return false;

            layout = found;
            return true;
        }

        private static long U32(byte[] data, int at)
        {
            return ((long)data[at] << 24) | ((long)data[at + 1] << 16) | ((long)data[at + 2] << 8) | data[at + 3];
        }

        /// <summary>Walks the top-level boxes of a JP2 file to the contiguous codestream box (<c>jp2c</c>), whose payload is a raw codestream.</summary>
        private static bool TryFindCodestream(byte[] data, out int start)
        {
            start = 0;
            long pos = 0;
            while (pos + 8 <= data.Length)
            {
                long length = U32(data, (int)pos);
                string type = new string(new[] { (char)data[pos + 4], (char)data[pos + 5], (char)data[pos + 6], (char)data[pos + 7] });
                int header = 8;
                if (length == 1)
                {
                    if (pos + 16 > data.Length)
                        return false;
                    length = (U32(data, (int)pos + 8) << 32) | U32(data, (int)pos + 12);
                    header = 16;
                }

                if (type == "jp2c")
                {
                    long payload = pos + header;
                    if (payload + 2 > data.Length || data[payload] != 0xFF || data[payload + 1] != 0x4F)
                        return false;
                    start = (int)payload;
                    return true;
                }

                if (length == 0 || length < header)
                    return false;
                pos += length;
            }

            return false;
        }
    }
}
