// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Text;

namespace Halcyon.Scripting
{
    /// <summary>
    /// The text functions of the LSL gap check (docs/lsl-coverage.md): <c>llOrd</c>, <c>llChar</c>, <c>llReplaceSubString</c>, <c>llHash</c> and <c>llXorBase64</c>. A string is UTF-16 here, as
    /// <c>llStringLength</c> counts it (docs/unicode.md "LSL"): an index is a code unit, and a surrogate pair is one character to <c>llOrd</c>, <c>llChar</c> and <c>llHash</c>. Every comparison is ordinal.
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
            long at = index < 0 ? (long)val.Length + index : index;
            if (at < 0 || at >= val.Length)
                return 0;
            return CodePointAt(val, (int)at);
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

        public string llXorBase64(string str1, string str2)
        {
            if (string.IsNullOrEmpty(str1))
                return string.Empty;
            if (string.IsNullOrEmpty(str2))
                return str1;
            if (!TryDecodeBase64(str1, out byte[] a) || !TryDecodeBase64(str2, out byte[] b))
            {
                ScriptShoutError("llXorBase64: not valid base64");
                return string.Empty;
            }
            if (b.Length == 0)
                return str1;

            for (int i = 0; i < a.Length; i++)
                a[i] ^= b[i % b.Length];
            return Convert.ToBase64String(a);
        }

        /// <summary>Base64 as scripts write it: with or without its padding, and with spaces, tabs and line breaks (ASCII whitespace only) anywhere in it, which are skipped before the padding is worked out.</summary>
        internal static bool TryDecodeBase64(string text, out byte[] bytes)
        {
            bytes = null;
            if (text.AsSpan().IndexOfAny(" \t\r\n") >= 0)
                text = string.Concat(text.Split(new[] { ' ', '\t', '\r', '\n' }));
            string padded = text;
            switch (text.Length % 4)
            {
                case 1:
                    return false;
                case 2:
                    padded = text + "==";
                    break;
                case 3:
                    padded = text + "=";
                    break;
            }
            byte[] buffer = new byte[padded.Length / 4 * 3];
            if (!Convert.TryFromBase64String(padded, buffer, out int written))
                return false;
            bytes = new byte[written];
            Array.Copy(buffer, bytes, written);
            return true;
        }
    }
}
