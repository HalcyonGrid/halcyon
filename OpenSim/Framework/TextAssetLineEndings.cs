/*
 * Copyright (c) InWorldz Halcyon Developers
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Globalization;
using System.Text;
using LibreMetaverse;

namespace OpenSim.Framework
{
    /// <summary>
    /// Scripts and notecards are stored with "\n" line endings, as in Second Life (HalcyonGrid/halcyon#3 and #5).
    /// A viewer or an old Windows-hosted region could hand over "\r\n"; a script with a string literal that spans
    /// lines then held a carriage return that Second Life's does not (a two-character newline).
    /// <see cref="AssetStore.AddAsset"/> calls <see cref="Normalise"/> on every asset it is given, so every save path
    /// (UDP and Xfer upload, the upload and update capabilities, task inventory updates, archive loads) shares it.
    /// Only a line break is changed: carriage returns directly before a line feed are dropped, and a lone "\r" (an old
    /// Mac line ending) becomes "\n". An escape written as the two characters backslash and r in a string literal is not
    /// a carriage return and is left alone. Assets already stored are not touched: nothing converts on read.
    /// </summary>
    public static class TextAssetLineEndings
    {
        private static readonly byte[] TextLengthMarker = Encoding.ASCII.GetBytes("Text length ");

        public static bool AppliesTo(sbyte assetType)
        {
            return assetType == (sbyte)AssetType.LSLText || assetType == (sbyte)AssetType.Notecard;
        }

        /// <summary>
        /// The data with every "\r\n" and every lone "\r" replaced by "\n" when the asset is a script or a notecard; for a notecard the
        /// "Text length" header is rewritten to the new byte count of the text. Returns the same array when nothing
        /// changes, and the array unchanged when a notecard cannot be parsed.
        /// </summary>
        public static byte[] Normalise(sbyte assetType, byte[] data)
        {
            if (data == null || !AppliesTo(assetType) || IndexOfCarriageReturn(data) < 0)
                return data;

            if (assetType == (sbyte)AssetType.LSLText)
                return Collapse(data, 0, data.Length);

            return NormaliseNotecard(data);
        }

        /// <summary>
        /// A notecard is a header, "Text length N", a newline, N bytes of text, then "}". The count includes the text's
        /// own line endings, so changing them changes the count. The count is trusted only when "}" follows that many
        /// bytes; otherwise the text runs to the last "}" in the file.
        /// </summary>
        private static byte[] NormaliseNotecard(byte[] data)
        {
            int marker = IndexOf(data, TextLengthMarker, 1);
            while (marker >= 0 && data[marker - 1] != (byte)'\n' && data[marker - 1] != (byte)'\r')
                marker = IndexOf(data, TextLengthMarker, marker + 1);
            if (marker < 0)
                return data;

            int digits = marker + TextLengthMarker.Length;
            int cursor = digits;
            long declared = 0;
            while (cursor < data.Length && data[cursor] >= (byte)'0' && data[cursor] <= (byte)'9' && declared < int.MaxValue)
            {
                declared = declared * 10 + (data[cursor] - (byte)'0');
                cursor++;
            }

            if (cursor == digits)
                return data;

            // The header's line break is "\r\n", "\n" or a lone "\r".
            int bodyStart = cursor;
            bool brokeWithCr = false;
            if (bodyStart < data.Length && data[bodyStart] == (byte)'\r')
            {
                bodyStart++;
                brokeWithCr = true;
            }
            if (bodyStart < data.Length && data[bodyStart] == (byte)'\n')
                bodyStart++;
            else if (!brokeWithCr)
                return data;

            int bodyEnd;
            if (declared <= data.Length - bodyStart && IsClosingBrace(data, bodyStart + (int)declared))
            {
                bodyEnd = bodyStart + (int)declared;
            }
            else
            {
                bodyEnd = Array.LastIndexOf(data, (byte)'}');
                if (bodyEnd < bodyStart)
                    return data;
            }

            byte[] header = Collapse(data, 0, digits);
            byte[] body = Collapse(data, bodyStart, bodyEnd);
            byte[] tail = Collapse(data, bodyEnd, data.Length);
            byte[] length = Encoding.ASCII.GetBytes(body.Length.ToString(CultureInfo.InvariantCulture) + "\n");

            byte[] result = new byte[header.Length + length.Length + body.Length + tail.Length];
            Buffer.BlockCopy(header, 0, result, 0, header.Length);
            Buffer.BlockCopy(length, 0, result, header.Length, length.Length);
            Buffer.BlockCopy(body, 0, result, header.Length + length.Length, body.Length);
            Buffer.BlockCopy(tail, 0, result, header.Length + length.Length + body.Length, tail.Length);
            return result;
        }

        private static bool IsClosingBrace(byte[] data, int from)
        {
            int i = from;
            while (i < data.Length && IsSpace(data[i]))
                i++;
            if (i >= data.Length || data[i] != (byte)'}')
                return false;
            i++;
            while (i < data.Length && (IsSpace(data[i]) || data[i] == 0))
                i++;
            return i == data.Length;
        }

        private static bool IsSpace(byte b)
        {
            return b == (byte)' ' || b == (byte)'\t' || b == (byte)'\r' || b == (byte)'\n';
        }

        private static byte[] Collapse(byte[] data, int start, int end)
        {
            byte[] result = new byte[end - start];
            int written = 0;
            for (int i = start; i < end; i++)
            {
                if (data[i] == (byte)'\r')
                {
                    // Every carriage return in a run that ends at a line feed goes ("\r\r\n" is a line break twice
                    // converted); a run that does not end at one is old Mac line endings, one "\n" per "\r". Either
                    // way the result has no "\r" left and normalising it again changes nothing.
                    int run = i;
                    while (run < end && data[run] == (byte)'\r')
                        run++;
                    if (run < end && data[run] == (byte)'\n')
                    {
                        i = run - 1;
                        continue;
                    }
                    for (; i < run; i++)
                        result[written++] = (byte)'\n';
                    i = run - 1;
                    continue;
                }
                result[written++] = data[i];
            }

            if (written == result.Length)
                return result;

            byte[] shorter = new byte[written];
            Buffer.BlockCopy(result, 0, shorter, 0, written);
            return shorter;
        }

        private static int IndexOfCarriageReturn(byte[] data)
        {
            return Array.IndexOf(data, (byte)'\r');
        }

        private static int IndexOf(byte[] data, byte[] pattern, int start)
        {
            for (int i = start; i <= data.Length - pattern.Length; i++)
            {
                int j = 0;
                while (j < pattern.Length && data[i + j] == pattern[j])
                    j++;
                if (j == pattern.Length)
                    return i;
            }
            return -1;
        }
    }
}
