// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Text;

namespace Halcyon.Scripting
{
    /// <summary>
    /// The text functions of the LSL gap check (docs/lsl-coverage.md): <c>llOrd</c>, <c>llChar</c>, <c>llReplaceSubString</c>, <c>llHash</c> and <c>llXorBase64</c>. A string is counted in code points, as
    /// <c>llStringLength</c> counts it (docs/unicode.md "LSL"): <c>llOrd</c>'s index is a code point, <c>llChar</c> of a code point above U+FFFF is one character, and <c>llHash</c> hashes code points.
    /// Every comparison is ordinal.
    /// </summary>
    public partial class LSLSystemAPI
    {
        /// <summary>The longest string <c>llReplaceSubString</c> will make. A script that wants more has only to concatenate; this is the bound on one call that grows a string by a product of two lengths.</summary>
        internal const int ReplaceSubStringMaxResultLength = 1 << 20;

        /// <summary>What the wiki says the surrogate range gives (<c>llOrd</c>) and what <c>llHash</c> hashes for one: a question mark.</summary>
        private const int LoneSurrogateOrdinal = 63;

        public int llOrd(string val, int index)
        {
            if (string.IsNullOrEmpty(val))
                return 0;
            // The index is in code points, as in Second Life (brief 80; measured: llOrd of an emoji at 1 is 0, at -1 is the emoji's code point).
            int length = LslText.Length(val);
            long at = index < 0 ? (long)length + index : index;
            if (at < 0 || at >= length)
                return 0;
            return CodePointAt(val, LslText.UnitIndex(val, (int)at));
        }

        /// <summary>The character at a UTF-16 index as a code point: a pair is its code point, a half of one is 63.</summary>
        private static int CodePointAt(string s, int at)
        {
            char c = s[at];
            if (char.IsHighSurrogate(c))
                return at + 1 < s.Length && char.IsLowSurrogate(s[at + 1]) ? char.ConvertToUtf32(c, s[at + 1]) : LoneSurrogateOrdinal;
            return char.IsLowSurrogate(c) ? LoneSurrogateOrdinal : c;
        }

        public string llChar(int val)
        {
            if (val == 0)
                return string.Empty;
            if (val < 0 || val > 0x10FFFF || (val >= 0xD800 && val <= 0xDFFF) || val == 0xFFFE || val == 0xFFFF)
                return "�";
            return char.ConvertFromUtf32(val);
        }

        public string llReplaceSubString(string src, string pattern, string replacement_pattern, int count)
        {
            if (string.IsNullOrEmpty(src) || string.IsNullOrEmpty(pattern))
                return src ?? string.Empty;
            replacement_pattern ??= string.Empty;

            // The matches, never overlapping: from the left for a count of zero or more (zero is all of them), from the right for a negative count (-count of them).
            long limit = count == 0 ? long.MaxValue : Math.Abs((long)count);
            List<int> found = new List<int>();
            if (count >= 0)
            {
                int from = 0;
                while (found.Count < limit)
                {
                    int at = src.IndexOf(pattern, from, StringComparison.Ordinal);
                    if (at < 0)
                        break;
                    found.Add(at);
                    from = at + pattern.Length;
                }
            }
            else
            {
                int end = src.Length - 1;
                while (found.Count < limit && end >= 0)
                {
                    int at = src.LastIndexOf(pattern, end, StringComparison.Ordinal);
                    if (at < 0)
                        break;
                    found.Add(at);
                    end = at - 1;
                }
                found.Reverse();
            }
            if (found.Count == 0)
                return src;

            long length = src.Length + (long)found.Count * (replacement_pattern.Length - pattern.Length);
            if (length > ReplaceSubStringMaxResultLength && length > src.Length)
            {
                ScriptShoutError("llReplaceSubString: the result would be too long");
                return src;
            }

            StringBuilder result = new StringBuilder((int)length);
            int copied = 0;
            foreach (int at in found)
            {
                result.Append(src, copied, at - copied).Append(replacement_pattern);
                copied = at + pattern.Length;
            }
            return result.Append(src, copied, src.Length - copied).ToString();
        }

        public int llHash(string val)
        {
            // SDBM over the code points, in 32 bits that wrap (the wiki's algorithm and its llOrd-based LSL version).
            uint hash = 0;
            if (!string.IsNullOrEmpty(val))
            {
                unchecked
                {
                    for (int i = 0; i < val.Length; i++)
                    {
                        int c = CodePointAt(val, i);
                        if (c > 0xFFFF)
                            i++;
                        hash = (uint)c + (hash << 6) + (hash << 16) - hash;
                    }
                }
            }
            return unchecked((int)hash);
        }

        /// <summary>
        /// Each string is read as base64 up to its first character that is not one (a space, a newline, an equals sign and any other stops it: nothing is skipped, and nothing is said), as Second Life reads
        /// them (measured on the beta grid, 63-lsl-gap cases xor-not-base64, xor-newline-in-first, xor-space-in-first and xor-crlf-and-tab); the bits of a last, partial byte are dropped. The first
        /// string's bytes are xored with the second's, repeated; a second string that gave no bytes leaves the first's alone; the result is written with its padding.
        /// </summary>
        public string llXorBase64(string str1, string str2)
        {
            if (string.IsNullOrEmpty(str1))
                return string.Empty;
            byte[] a = DecodeBase64Prefix(str1);
            byte[] b = string.IsNullOrEmpty(str2) ? new byte[0] : DecodeBase64Prefix(str2);
            if (b.Length > 0)
            {
                for (int i = 0; i < a.Length; i++)
                    a[i] ^= b[i % b.Length];
            }
            return Convert.ToBase64String(a);
        }

        /// <summary>The bytes of the base64 alphabet characters at the start of the text (A-Z, a-z, 0-9, + and /), the leftover bits of an incomplete last byte dropped.</summary>
        internal static byte[] DecodeBase64Prefix(string text)
        {
            List<byte> bytes = new List<byte>(text.Length * 3 / 4);
            int accumulated = 0;
            int bits = 0;
            foreach (char c in text)
            {
                int value;
                if (c >= 'A' && c <= 'Z') value = c - 'A';
                else if (c >= 'a' && c <= 'z') value = c - 'a' + 26;
                else if (c >= '0' && c <= '9') value = c - '0' + 52;
                else if (c == '+') value = 62;
                else if (c == '/') value = 63;
                else break;

                accumulated = (accumulated << 6) | value;
                bits += 6;
                if (bits >= 8)
                {
                    bits -= 8;
                    bytes.Add((byte)(accumulated >> bits));
                    accumulated &= (1 << bits) - 1;
                }
            }
            return bytes.ToArray();
        }
    }
}
