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
            new Entry("latin-composed", "Café Éric Ñandú Straße"),
            new Entry("latin-decomposed", "Café Éric Nandú Strassë"),
            new Entry("greek", "Γειά σου Κόσμε"),
            new Entry("cyrillic", "Привет, мир ёж"),
            new Entry("arabic-rtl-with-marks", "‏مرحبا بالعالم 123‎"),
            new Entry("hebrew-rtl-with-marks", "‏שלום עולם‎"),
            new Entry("devanagari", "नमस्ते दुनिया"),
            new Entry("thai", "สวัสดีชาวโลก"),
            new Entry("cjk", "你好，世界 こんにちは 안녕하세요"),
            new Entry("emoji", "\U0001F600\U0001F41F\U0001F680 ok"),
            new Entry("emoji-zwj", "\U0001F468‍\U0001F469‍\U0001F467‍\U0001F466 \U0001F1EF\U0001F1F5 \U0001F44D\U0001F3FD"),
            new Entry("non-bmp-math", "\U0001D400\U0001D401\U0001D402 \U0001D4B3 \U0001D7D8"),
            new Entry("non-bmp-historic", "\U00010348\U00010330\U0001033F\U00010342\U00010333 \U00010000"),
            new Entry("non-bmp-cjk-extension", "\U00020000\U00020001 \U0002A6D6"),
            new Entry("combining-stack", "á̂̃̄̅ क्ष"),
            new Entry("mixed-everything", "AéΓЖאก中\U0001F600\U0001D400 end"),
        };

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
            return !text.Contains('�') && !text.Contains('?');
        }
    }
}
