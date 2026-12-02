using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Halcyon.Testing
{
    /// <summary>
    /// The one corpus of text every path a person reads or writes is tested with (handoff brief 62, <c>docs/unicode.md</c>): accented Latin in its composed and its decomposed
    /// spelling, Greek, Cyrillic, Arabic and Hebrew with direction marks, Devanagari, Thai, CJK, emoji with zero-width joiners, characters outside the Basic Multilingual Plane
    /// (mathematical letters, a historic script, a CJK extension) and a stack of combining marks. A path that stores or carries text must return each entry unchanged, or, where its
    /// design says so (names are NFC), the entry normalised to NFC.
    /// </summary>
    public static class UnicodeCorpus
    {
        public sealed class Entry
        {
            public Entry(string name, string text)
            {
                Name = name;
                Text = text;
            }

            public string Name { get; }

            public string Text { get; }

            /// <summary>True when the text is already in Unicode normalisation form C, so a path that normalises returns it unchanged.</summary>
            public bool IsNfc => Text.IsNormalized(NormalizationForm.FormC);

            public string Nfc => Text.Normalize(NormalizationForm.FormC);

            public override string ToString() => Name;
        }

        public static readonly IReadOnlyList<Entry> All = new List<Entry>
        {
            new Entry("latin-composed", "Caf\u00E9 \u00C9ric \u00D1and\u00FA Stra\u00DFe"),
            new Entry("latin-decomposed", "Cafe\u0301 E\u0301ric Nandu\u0301 Strasse\u0308"),
            new Entry("greek", "\u0393\u03B5\u03B9\u03AC \u03C3\u03BF\u03C5 \u039A\u03CC\u03C3\u03BC\u03B5"),
            new Entry("cyrillic", "\u041F\u0440\u0438\u0432\u0435\u0442, \u043C\u0438\u0440 \u0451\u0436"),
            new Entry("arabic-rtl-with-marks", "\u200F\u0645\u0631\u062D\u0628\u0627 \u0628\u0627\u0644\u0639\u0627\u0644\u0645 123\u200E"),
            new Entry("hebrew-rtl-with-marks", "\u200F\u05E9\u05DC\u05D5\u05DD \u05E2\u05D5\u05DC\u05DD\u200E"),
            new Entry("devanagari", "\u0928\u092E\u0938\u094D\u0924\u0947 \u0926\u0941\u0928\u093F\u092F\u093E"),
            new Entry("thai", "\u0E2A\u0E27\u0E31\u0E2A\u0E14\u0E35\u0E0A\u0E32\u0E27\u0E42\u0E25\u0E01"),
            new Entry("cjk", "\u4F60\u597D\uFF0C\u4E16\u754C \u3053\u3093\u306B\u3061\u306F \uC548\uB155\uD558\uC138\uC694"),
            new Entry("emoji", "\U0001F600\U0001F41F\U0001F680 ok"),
            new Entry("emoji-zwj", "\U0001F468\u200D\U0001F469\u200D\U0001F467\u200D\U0001F466 \U0001F1EF\U0001F1F5 \U0001F44D\U0001F3FD"),
            new Entry("non-bmp-math", "\U0001D400\U0001D401\U0001D402 \U0001D4B3 \U0001D7D8"),
            new Entry("non-bmp-historic", "\U00010348\U00010330\U0001033F\U00010342\U00010333 \U00010000"),
            new Entry("non-bmp-cjk-extension", "\U00020000\U00020001 \U0002A6D6"),
            new Entry("combining-stack", "a\u0301\u0302\u0303\u0304\u0305 \u0915\u094D\u0937"),
            new Entry("mixed-everything", "A\u00E9\u0393\u0416\u05D0\u0E01\u4E2D\U0001F600\U0001D400 end"),
        };

        /// <summary>
        /// Text no path is expected to keep as it is, so it is not in <see cref="All"/> (where every entry must round-trip): an embedded NUL and the two kinds of lone surrogate. A path that
        /// takes text must not throw on them and must not write anything that is not valid UTF-8 (a lone surrogate becomes U+FFFD, a NUL ends a field).
        /// </summary>
        public static readonly IReadOnlyList<Entry> Hostile = new List<Entry>
        {
            new Entry("embedded-nul", "ab\0cd"),
            new Entry("lone-high-surrogate", "x\uD83Dy"),
            new Entry("lone-low-surrogate", "x\uDE00y"),
            new Entry("lone-surrogate-at-the-end", "café \uD83D"),
        };

        /// <summary>
        /// Bytes a hostile peer sends where a field says it is UTF-8 and it is not (a viewer's string field, a tar entry's name, a base64 body): a truncated four-byte sequence, an overlong
        /// encoding, a lone continuation byte, bytes that are never UTF-8, and a surrogate encoded as three bytes. For the byte-level paths; <see cref="Hostile"/> is the same idea for strings.
        /// </summary>
        public static readonly IReadOnlyList<(string Name, byte[] Bytes)> InvalidUtf8 = new List<(string, byte[])>
        {
            ("truncated-four-byte", new byte[] { 0x61, 0xF0, 0x9F, 0x98 }),
            ("overlong-nul", new byte[] { 0x61, 0xC0, 0x80, 0x62 }),
            ("lone-continuation", new byte[] { 0x61, 0x80, 0x62 }),
            ("never-utf8", new byte[] { 0xFF, 0xFE, 0x61 }),
            ("encoded-surrogate", new byte[] { 0x61, 0xED, 0xA0, 0x80, 0x62 }),
        };

        /// <summary>The lengths, in ASCII bytes, at which a field's limit is: 254 and 255 (a 256-byte string field with its null) and 1022 and 1023 (a 1024-byte one).</summary>
        public static readonly int[] BoundaryLengths = { 254, 255, 1022, 1023 };

        /// <summary>One plain ASCII string of each <see cref="BoundaryLengths"/>.</summary>
        public static IEnumerable<Entry> Boundaries => BoundaryLengths.Select(n => new Entry("ascii-" + n, new string('a', n)));

        public static IEnumerable<Entry> NfcStable => All.Where(e => e.IsNfc);

        /// <summary>NUnit-friendly rows: the entry's name, then its text.</summary>
        public static IEnumerable<object[]> Rows() => All.Select(e => new object[] { e.Name, e.Text });

        /// <summary>The text repeated until it holds exactly this many UTF-16 characters (a cut that would split a surrogate pair gives one fewer).</summary>
        public static string RepeatedToUtf16Length(string unit, int length)
        {
            StringBuilder builder = new StringBuilder();
            while (builder.Length + unit.Length <= length)
                builder.Append(unit);
            return builder.ToString();
        }

        /// <summary>The text repeated until it holds exactly this many code points.</summary>
        public static string RepeatedToCodePoints(string unit, int codePoints)
        {
            StringBuilder builder = new StringBuilder();
            int count = 0;
            int unitPoints = CodePoints(unit);
            while (count + unitPoints <= codePoints)
            {
                builder.Append(unit);
                count += unitPoints;
            }

            return builder.ToString();
        }

        /// <summary>The text repeated until it is as long in UTF-8 as the limit allows, never more.</summary>
        public static string RepeatedToUtf8Bytes(string unit, int bytes)
        {
            StringBuilder builder = new StringBuilder();
            int size = 0;
            int unitBytes = Encoding.UTF8.GetByteCount(unit);
            while (size + unitBytes <= bytes)
            {
                builder.Append(unit);
                size += unitBytes;
            }

            return builder.ToString();
        }

        public static int CodePoints(string text)
        {
            int count = 0;
            foreach (Rune ignored in text.EnumerateRunes())
                count++;
            return count;
        }

        /// <summary>The first code points of a text, as many as fit in the limit of UTF-8 bytes, never splitting one.</summary>
        public static string PrefixWithinUtf8Bytes(string text, int bytes)
        {
            StringBuilder builder = new StringBuilder();
            int size = 0;
            foreach (Rune rune in text.EnumerateRunes())
            {
                if (size + rune.Utf8SequenceLength > bytes)
                    break;
                builder.Append(rune.ToString());
                size += rune.Utf8SequenceLength;
            }

            return builder.ToString();
        }

        public static bool HasNoReplacementCharacter(string text)
        {
            return !text.Contains('\uFFFD') && !text.Contains('?');
        }
    }
}
