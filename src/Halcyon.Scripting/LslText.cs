// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Text;

namespace Halcyon.Scripting
{
    /// <summary>
    /// An LSL string is counted and cut in code points, as in Second Life (handoff brief 80, docs/unicode.md "LSL"): an emoji is one character, e and a combining accent are two, and no cut falls inside a
    /// character. A .NET string is UTF-16, so the index a script uses is not the index of the string; these turn one into the other. A string with no surrogate, which is nearly every string, is its own
    /// answer (the two indexes are the same). <b>A lone surrogate</b> (a script cannot make one; a host string may hold one) <b>is one code point</b>, as <c>TextLimits.CodePointCount</c> counts it, and
    /// is cut and indexed like any character.
    /// </summary>
    internal static class LslText
    {
        private static bool HasSurrogate(string text)
        {
            return text.AsSpan().IndexOfAnyInRange('\uD800', '\uDFFF') >= 0;
        }

        private static bool IsPair(string text, int unit)
        {
            return char.IsHighSurrogate(text[unit]) && unit + 1 < text.Length && char.IsLowSurrogate(text[unit + 1]);
        }

        /// <summary>The number of code points: what <c>llStringLength</c> answers.</summary>
        internal static int Length(string text)
        {
            if (!HasSurrogate(text))
                return text.Length;

            int count = 0;
            for (int i = 0; i < text.Length; i++)
            {
                if (IsPair(text, i))
                    i++;
                count++;
            }
            return count;
        }

        private static void CheckRange(string text, int start, long count)
        {
            if (start < 0 || count < 0 || start + count > Length(text))
                throw new ArgumentOutOfRangeException(nameof(start));
        }

        /// <summary>The UTF-16 index of the code point at this code point index; the length of the text for the index one past the last. The index is in 0..<c>Length(text)</c>.</summary>
        internal static int UnitIndex(string text, int codePoint)
        {
            if (!HasSurrogate(text))
                return codePoint;

            int unit = 0;
            for (int n = 0; n < codePoint && unit < text.Length; n++)
                unit += IsPair(text, unit) ? 2 : 1;
            return unit;
        }

        /// <summary>The number of code points before this UTF-16 index (which is on a character boundary).</summary>
        internal static int CodePointsBefore(string text, int unit)
        {
            if (!HasSurrogate(text))
                return unit;

            int count = 0;
            for (int i = 0; i < unit; i++)
            {
                if (IsPair(text, i))
                    i++;
                count++;
            }
            return count;
        }

        /// <summary><c>text.Substring(start, length)</c> in code points; the range is inside the text.</summary>
        internal static string Substring(string text, int start, int length)
        {
            if (!HasSurrogate(text))
                return text.Substring(start, length);

            CheckRange(text, start, length);
            int from = UnitIndex(text, start);
            return text.Substring(from, UnitIndex(text, start + length) - from);
        }

        /// <summary><c>text.Substring(start)</c> in code points.</summary>
        internal static string Substring(string text, int start)
        {
            if (HasSurrogate(text))
                CheckRange(text, start, 0);
            return text.Substring(UnitIndex(text, start));
        }

        /// <summary><c>text.Remove(start, count)</c> in code points; the range is inside the text.</summary>
        internal static string Remove(string text, int start, int count)
        {
            if (!HasSurrogate(text))
                return text.Remove(start, count);

            CheckRange(text, start, count);
            int from = UnitIndex(text, start);
            return text.Remove(from, UnitIndex(text, start + count) - from);
        }

        /// <summary><c>text.Remove(start)</c> in code points.</summary>
        internal static string Remove(string text, int start)
        {
            if (HasSurrogate(text))
                CheckRange(text, start, 0);
            return text.Remove(UnitIndex(text, start));
        }

        /// <summary>ASCII white space: a space, a tab, a newline, a vertical tab, a form feed and a carriage return (C's <c>isspace</c>). What <c>llStringTrim</c> removes, and nothing else.</summary>
        internal static bool IsAsciiWhiteSpace(char c)
        {
            return c == ' ' || (c >= '\t' && c <= '\r');
        }

        /// <summary>The text without its leading ASCII white space.</summary>
        internal static string TrimStart(string text)
        {
            int start = 0;
            while (start < text.Length && IsAsciiWhiteSpace(text[start]))
                start++;
            return start == 0 ? text : text.Substring(start);
        }

        /// <summary>The text without its trailing ASCII white space.</summary>
        internal static string TrimEnd(string text)
        {
            int end = text.Length;
            while (end > 0 && IsAsciiWhiteSpace(text[end - 1]))
                end--;
            return end == text.Length ? text : text.Substring(0, end);
        }

        private static int HexValue(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'A' && c <= 'F') return c - 'A' + 10;
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            return -1;
        }

        /// <summary>
        /// <c>llUnescapeURL</c>: each run of <c>%XX</c> escapes is read as UTF-8, and <b>each byte that is not part of a valid sequence is one <c>?</c></b> (Second Life, measured: <c>%E9</c> gives <c>?</c>, an emoji cut
        /// after three of its four bytes gives <c>???</c>). Any other character, and a percent sign that is not followed by two hexadecimal digits, is kept as it is. A character that is not an escape ends a
        /// run, so a sequence has to be contiguous (not asked of Second Life).
        /// </summary>
        internal static string UnescapeUrl(string url)
        {
            if (url.IndexOf('%') < 0)
                return url;

            StringBuilder result = new StringBuilder(url.Length);
            List<byte> run = new List<byte>();
            for (int i = 0; i < url.Length; i++)
            {
                int high;
                int low;
                if (url[i] == '%' && i + 2 < url.Length && (high = HexValue(url[i + 1])) >= 0 && (low = HexValue(url[i + 2])) >= 0)
                {
                    run.Add((byte)(high * 16 + low));
                    i += 2;
                    continue;
                }

                AppendDecoded(result, run);
                result.Append(url[i]);
            }
            AppendDecoded(result, run);
            return result.ToString();
        }

        private static void AppendDecoded(StringBuilder result, List<byte> bytes)
        {
            if (bytes.Count == 0)
                return;

            ReadOnlySpan<byte> span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(bytes);
            while (!span.IsEmpty)
            {
                OperationStatus status = Rune.DecodeFromUtf8(span, out Rune rune, out int consumed);
                if (status == OperationStatus.Done)
                    result.Append(rune.ToString());
                else
                    result.Append('?', Math.Max(consumed, 1));
                span = span.Slice(Math.Max(consumed, 1));
            }
            bytes.Clear();
        }

        /// <summary>
        /// The code point index of the first ordinal match of <paramref name="pattern"/> at or after the code point index <paramref name="offset"/>, or -1. A match never starts or ends in the middle of a
        /// surrogate pair of the text (a lone half is not found inside a pair). An offset outside 0..length throws, as <c>string.IndexOf</c> did.
        /// </summary>
        internal static int IndexOf(string text, string pattern, int offset)
        {
            if (!HasSurrogate(text) && !HasSurrogate(pattern))
                return text.IndexOf(pattern, offset, StringComparison.Ordinal);

            if (offset < 0 || offset > Length(text))
                throw new ArgumentOutOfRangeException(nameof(offset));

            int from = UnitIndex(text, offset);

            while (from <= text.Length)
            {
                int at = text.IndexOf(pattern, from, StringComparison.Ordinal);
                if (at < 0)
                    return -1;

                int end = at + pattern.Length;
                bool startsInside = at > 0 && at < text.Length && char.IsLowSurrogate(text[at]) && char.IsHighSurrogate(text[at - 1]);
                bool endsInside = end > at && end < text.Length && char.IsLowSurrogate(text[end]) && char.IsHighSurrogate(text[end - 1]);
                if (!startsInside && !endsInside)
                    return CodePointsBefore(text, at);

                from = at + 1;
            }
            return -1;
        }
    }
}
