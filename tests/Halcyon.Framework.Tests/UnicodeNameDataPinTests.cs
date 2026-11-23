using System;
using System.Linq;
using System.Text;
using Halcyon.Framework.Names;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The generated look-alike data (<c>UnicodeNameData.g.cs</c>, Unicode 18.0.0) pinned entry by entry against the values of the published files, **written out here as literals from the files** (confusables.txt,
    /// IdentifierStatus.txt, DerivedCoreProperties.txt), never computed by the code under test. <c>mise run unicode-data:build -- ... --check</c> needs the Unicode files, so CI cannot run it; this test is what fails when a
    /// regeneration has an offsets bug (a prototype read from the wrong place), a wrong parse (a range off by one, a column mixed up) or a file of another release. When Unicode 19 is regenerated on purpose, an
    /// entry here that really changed is changed here in the same commit, with the new file's line as the evidence. Code points are written as numbers, never as characters (invisible and direction characters
    /// must not be in a source file).
    /// </summary>
    [TestFixture]
    public class UnicodeNameDataPinTests
    {
        private static string Prototype(int codePoint)
        {
            string text = ConfusableSkeleton.PrototypeOf(new Rune(codePoint));
            return text == null ? null : string.Join(" ", text.EnumerateRunes().Select(r => r.Value.ToString("X4")));
        }

        // confusables.txt, the "MA" table: "source ; prototype" (the second column), as the file lists it.
        [TestCase(0x0030, "004F", TestName = "0030 DIGIT ZERO is O")]
        [TestCase(0x0031, "006C", TestName = "0031 DIGIT ONE is l")]
        [TestCase(0x0049, "006C", TestName = "0049 LATIN CAPITAL LETTER I is l")]
        [TestCase(0x006D, "0072 006E", TestName = "006D LATIN SMALL LETTER M is r n")]
        [TestCase(0x007C, "006C", TestName = "007C VERTICAL LINE is l")]
        [TestCase(0x00A0, "0020", TestName = "00A0 NO-BREAK SPACE is a space")]
        [TestCase(0x00D8, "004F 0338", TestName = "00D8 O WITH STROKE is O and a combining stroke")]
        [TestCase(0x0131, "0069", TestName = "0131 DOTLESS I is i")]
        [TestCase(0x0391, "0041", TestName = "0391 GREEK CAPITAL ALPHA is A")]
        [TestCase(0x0392, "0042", TestName = "0392 GREEK CAPITAL BETA is B")]
        [TestCase(0x0397, "0048", TestName = "0397 GREEK CAPITAL ETA is H")]
        [TestCase(0x039A, "004B", TestName = "039A GREEK CAPITAL KAPPA is K")]
        [TestCase(0x03BF, "006F", TestName = "03BF GREEK SMALL OMICRON is o")]
        [TestCase(0x041D, "0048", TestName = "041D CYRILLIC CAPITAL EN is H")]
        [TestCase(0x0430, "0061", TestName = "0430 CYRILLIC SMALL A is a")]
        [TestCase(0x043E, "006F", TestName = "043E CYRILLIC SMALL O is o")]
        [TestCase(0x0440, "0070", TestName = "0440 CYRILLIC SMALL ER is p")]
        [TestCase(0x0441, "0063", TestName = "0441 CYRILLIC SMALL ES is c")]
        [TestCase(0x0443, "0079", TestName = "0443 CYRILLIC SMALL U is y")]
        [TestCase(0x0445, "0078", TestName = "0445 CYRILLIC SMALL HA is x")]
        [TestCase(0x0455, "0073", TestName = "0455 CYRILLIC SMALL DZE is s")]
        [TestCase(0x0456, "0069", TestName = "0456 CYRILLIC SMALL BYELORUSSIAN-UKRAINIAN I is i")]
        [TestCase(0x04CF, "006C", TestName = "04CF CYRILLIC SMALL PALOCHKA is l")]
        [TestCase(0x0660, "002E", TestName = "0660 ARABIC-INDIC DIGIT ZERO is a full stop")]
        [TestCase(0x06F0, "002E", TestName = "06F0 EXTENDED ARABIC-INDIC DIGIT ZERO is a full stop")]
        [TestCase(0x0903, "003A", TestName = "0903 DEVANAGARI SIGN VISARGA is a colon")]
        [TestCase(0x0E50, "006F", TestName = "0E50 THAI DIGIT ZERO is o")]
        [TestCase(0x2010, "002D", TestName = "2010 HYPHEN is hyphen-minus")]
        [TestCase(0x2011, "002D", TestName = "2011 NON-BREAKING HYPHEN is hyphen-minus")]
        [TestCase(0x2019, "0027", TestName = "2019 RIGHT SINGLE QUOTATION MARK is apostrophe")]
        [TestCase(0x2024, "002E", TestName = "2024 ONE DOT LEADER is a full stop")]
        [TestCase(0x2113, "006C", TestName = "2113 SCRIPT SMALL L is l")]
        [TestCase(0x2160, "006C", TestName = "2160 ROMAN NUMERAL ONE is l")]
        [TestCase(0x217F, "0072 006E", TestName = "217F SMALL ROMAN NUMERAL ONE THOUSAND is r n")]
        [TestCase(0x2212, "002D", TestName = "2212 MINUS SIGN is hyphen-minus")]
        [TestCase(0x02BC, "0027", TestName = "02BC MODIFIER LETTER APOSTROPHE is apostrophe")]
        [TestCase(0x2C9F, "006F", TestName = "2C9F COPTIC SMALL O is o")]
        [TestCase(0x3007, "004F", TestName = "3007 IDEOGRAPHIC NUMBER ZERO is O")]
        [TestCase(0x4E00, "30FC", TestName = "4E00 CJK ONE is the katakana prolonged sound mark")]
        [TestCase(0xA4D0, "0042", TestName = "A4D0 LISU LETTER BA is B")]
        [TestCase(0xFB01, "0066 0069", TestName = "FB01 LATIN SMALL LIGATURE FI is f i")]
        [TestCase(0xFF10, "004F", TestName = "FF10 FULLWIDTH DIGIT ZERO is O")]
        [TestCase(0xFF21, "0041", TestName = "FF21 FULLWIDTH CAPITAL A is A")]
        [TestCase(0xFF41, "0061", TestName = "FF41 FULLWIDTH SMALL A is a")]
        [TestCase(0x10401, "0190", TestName = "10401 DESERET CAPITAL LONG E is open E (non-BMP source, BMP prototype)")]
        [TestCase(0x118A0, "0056", TestName = "118A0 WARANG CITI CAPITAL NGAA is V (non-BMP)")]
        [TestCase(0x1D400, "0041", TestName = "1D400 MATHEMATICAL BOLD CAPITAL A is A (non-BMP)")]
        [TestCase(0x1D41A, "0061", TestName = "1D41A MATHEMATICAL BOLD SMALL A is a (non-BMP)")]
        [TestCase(0x1D4D0, "0041", TestName = "1D4D0 MATHEMATICAL BOLD SCRIPT CAPITAL A is A (non-BMP)")]
        [TestCase(0x1D504, "0041", TestName = "1D504 MATHEMATICAL FRAKTUR CAPITAL A is A (non-BMP)")]
        [TestCase(0x1D5A0, "0041", TestName = "1D5A0 MATHEMATICAL SANS-SERIF CAPITAL A is A (non-BMP)")]
        [TestCase(0x1D7CE, "004F", TestName = "1D7CE MATHEMATICAL BOLD DIGIT ZERO is O (non-BMP)")]
        [TestCase(0x1D7D8, "004F", TestName = "1D7D8 MATHEMATICAL DOUBLE-STRUCK DIGIT ZERO is O (non-BMP)")]
        [TestCase(0x20BB7, "5409", TestName = "20BB7 the rare Yoshida ideograph is the common one, 5409 (non-BMP)")]
        public void AnEntryOfTheConfusablesFileHasItsPrototype(int source, string prototype)
        {
            Assert.That(Prototype(source), Is.EqualTo(prototype));
        }

        // Characters the file has no line for: they are their own prototype, so the table must not answer for them (an offsets bug shifts every answer, and shows here too).
        [TestCase(0x0061)]
        [TestCase(0x0062)]
        [TestCase(0x0041)]
        [TestCase(0x002E)]
        [TestCase(0x002D)]
        [TestCase(0x0027)]
        [TestCase(0x00E9)]
        [TestCase(0x0416)]
        [TestCase(0x3042)]
        [TestCase(0x1D00)]
        [TestCase(0x24B6)]
        [TestCase(0x3400)]
        [TestCase(0x30FC)]
        public void ACharacterTheFileHasNoLineForHasNoPrototype(int source)
        {
            Assert.That(Prototype(source), Is.Null);
        }

        // IdentifierStatus.txt: the characters listed Allowed (the profile of an account name).
        [TestCase(0x0027)]   // APOSTROPHE
        [TestCase(0x002D)]   // HYPHEN-MINUS
        [TestCase(0x002E)]   // FULL STOP
        [TestCase(0x0030)]   // DIGIT ZERO
        [TestCase(0x0039)]   // DIGIT NINE
        [TestCase(0x003A)]   // COLON (the file's range 0030..003A is DIGIT ZERO..COLON)
        [TestCase(0x0041)]
        [TestCase(0x005A)]
        [TestCase(0x005F)]   // LOW LINE
        [TestCase(0x0061)]
        [TestCase(0x007A)]
        [TestCase(0x00B7)]   // MIDDLE DOT
        [TestCase(0x00DF)]   // SHARP S
        [TestCase(0x00E9)]   // E WITH ACUTE
        [TestCase(0x0301)]   // COMBINING ACUTE ACCENT
        [TestCase(0x0416)]   // CYRILLIC ZHE
        [TestCase(0x03BF)]   // GREEK SMALL OMICRON
        [TestCase(0x05D0)]   // HEBREW ALEF
        [TestCase(0x0645)]   // ARABIC MEEM
        [TestCase(0x0660)]   // ARABIC-INDIC DIGIT ZERO
        [TestCase(0x0915)]   // DEVANAGARI KA
        [TestCase(0x0E01)]   // THAI KO KAI
        [TestCase(0x2010)]   // HYPHEN
        [TestCase(0x2019)]   // RIGHT SINGLE QUOTATION MARK
        [TestCase(0x3007)]   // IDEOGRAPHIC NUMBER ZERO
        [TestCase(0x3042)]   // HIRAGANA A
        [TestCase(0x30AB)]   // KATAKANA KA
        [TestCase(0x30FC)]   // PROLONGED SOUND MARK
        [TestCase(0x4E2D)]   // CJK MIDDLE
        [TestCase(0xAC00)]   // HANGUL GA
        [TestCase(0x2070E)]  // a rare Han character outside the BMP that the file lists
        public void ACharacterIdentifierStatusListsAllowedIsAllowed(int codePoint)
        {
            Assert.That(NameCharacters.IsAllowedInAccountName(new Rune(codePoint)), Is.True);
        }

        // Characters neither the file lists Allowed nor the additions list adds (restricted, or not listed at all). The Han and kana characters that were here until the widening of 2026-11-22 (U+3400, U+20000, U+20BB7)
        // are in the test below on purpose.
        [TestCase(0x0000)]
        [TestCase(0x0020)]
        [TestCase(0x0021)]
        [TestCase(0x0040)]
        [TestCase(0x002F)]
        [TestCase(0x007C)]
        [TestCase(0x007F)]
        [TestCase(0x00A0)]
        [TestCase(0x00AD)]   // SOFT HYPHEN
        [TestCase(0x034F)]   // COMBINING GRAPHEME JOINER
        [TestCase(0x115F)]   // HANGUL CHOSEONG FILLER
        [TestCase(0x180E)]   // MONGOLIAN VOWEL SEPARATOR
        [TestCase(0x200B)]   // ZERO WIDTH SPACE
        [TestCase(0x200C)]   // ZERO WIDTH NON-JOINER
        [TestCase(0x200D)]   // ZERO WIDTH JOINER
        [TestCase(0x200E)]   // LEFT-TO-RIGHT MARK
        [TestCase(0x2011)]   // NON-BREAKING HYPHEN
        [TestCase(0x2022)]   // BULLET
        [TestCase(0x2028)]   // LINE SEPARATOR
        [TestCase(0x202E)]   // RIGHT-TO-LEFT OVERRIDE
        [TestCase(0x2060)]   // WORD JOINER
        [TestCase(0x2160)]   // ROMAN NUMERAL ONE
        [TestCase(0x3000)]   // IDEOGRAPHIC SPACE
        [TestCase(0x3164)]   // HANGUL FILLER
        [TestCase(0xFE0F)]   // VARIATION SELECTOR-16
        [TestCase(0xFEFF)]   // ZERO WIDTH NO-BREAK SPACE
        [TestCase(0xFF21)]   // FULLWIDTH CAPITAL A
        [TestCase(0x1D400)]  // MATHEMATICAL BOLD CAPITAL A
        [TestCase(0x1F600)]  // GRINNING FACE
        [TestCase(0xE0001)]  // LANGUAGE TAG
        [TestCase(0x10FFFF)]
        public void ACharacterIdentifierStatusDoesNotListAllowedIsNotAllowed(int codePoint)
        {
            Assert.That(NameCharacters.IsAllowedInAccountName(new Rune(codePoint)), Is.False);
        }

        // The additions (tools/Halcyon.UnicodeData/identifier-additions.txt, ADR 0044 decision 1 as amended 2026-11-22), as the first and last character of each range of PropList.txt's Unified_Ideograph of Unicode 18.0.0 (written out
        // from the file's lines) and of ID_Start in DerivedCoreProperties.txt for the small and historic kana blocks. The UTS 39 profile lists none of these but U+4E00..9FFF's common part and a few of the extensions.
        [TestCase(0x3400)]   // 3400..4DBF Unified_Ideograph, Extension A, first
        [TestCase(0x4DBF)]   // Extension A, last
        [TestCase(0x4E00)]   // 4E00..9FFF, first
        [TestCase(0x6FF5)]   // a "hama" variant in the main block that the UTS 39 profile refuses
        [TestCase(0x9FA6)]   // the first of the 90 characters added after Unicode 1.1
        [TestCase(0x9FFF)]   // main block, last
        [TestCase(0xFA0E)]   // FA0E..FA0F Unified_Ideograph: a compatibility ideograph with no decomposition
        [TestCase(0xFA11)]   // the Sakai and Kanzaki "saki"
        [TestCase(0xFA29)]   // FA27..FA29, last
        [TestCase(0x20000)]  // 20000..2A6DF Extension B, first
        [TestCase(0x20BB7)]  // the rare Yoshida ideograph: its prototype is U+5409, so it is the same name as the common one
        [TestCase(0x2A6DF)]  // Extension B, last
        [TestCase(0x2A700)]  // 2A700..2B81E Extension C
        [TestCase(0x2B81E)]
        [TestCase(0x2B820)]  // 2B820..2CEAD Extension D and E
        [TestCase(0x2CEAD)]
        [TestCase(0x2CEB0)]  // 2CEB0..2EBE0 Extension F
        [TestCase(0x2EBE0)]
        [TestCase(0x2EBF0)]  // 2EBF0..2EE5D Extension I
        [TestCase(0x2EE5D)]
        [TestCase(0x30000)]  // 30000..3134A Extension G
        [TestCase(0x3134A)]
        [TestCase(0x31350)]  // 31350..33479 Extension H and J
        [TestCase(0x33479)]
        [TestCase(0x31F0)]   // KATAKANA LETTER SMALL KU, first of the Katakana Phonetic Extensions (31F0..31FF)
        [TestCase(0x31FF)]   // KATAKANA LETTER SMALL RO
        [TestCase(0x1B000)]  // KATAKANA LETTER ARCHAIC E, first of the Kana Supplement
        [TestCase(0x1B001)]  // HIRAGANA LETTER ARCHAIC YE (a hentaigana follows to U+1B0FF)
        [TestCase(0x1B0FF)]  // Kana Supplement, last
        [TestCase(0x1B100)]  // Kana Extended-A, first
        [TestCase(0x1B128)]  // KATAKANA LETTER ALTERNATE WI, the last letter of 1B000..1B128
        [TestCase(0x1B132)]  // HIRAGANA LETTER SMALL KO (Small Kana Extension)
        [TestCase(0x1B150)]  // HIRAGANA LETTER SMALL WI
        [TestCase(0x1B152)]
        [TestCase(0x1B155)]  // KATAKANA LETTER SMALL KO
        [TestCase(0x1B164)]  // KATAKANA LETTER SMALL WI
        [TestCase(0x1B168)]  // KATAKANA LETTER SMALL ARCHAIC YE
        public void AnAdditionOfTheWideningIsAllowed(int codePoint)
        {
            Assert.That(NameCharacters.IsAllowedInAccountName(new Rune(codePoint)), Is.True);
        }

        // Next to the additions and not in them: unassigned (not Unified_Ideograph, not ID_Start), a compatibility ideograph that is not a Unified_Ideograph (it has a canonical decomposition, so NFC never leaves it in a name),
        // Kana Extended-B (the Minnan tone letters are not "small or historic kana": not widened), the halfwidth katakana, symbols.
        [TestCase(0x33AF)]   // squared units
        [TestCase(0x4DC0)]   // HEXAGRAM FOR THE CREATIVE HEAVEN: a symbol next to Extension A
        [TestCase(0xFA0D)]   // CJK COMPATIBILITY IDEOGRAPH-FA0D: has a decomposition
        [TestCase(0xFA10)]   // the same
        [TestCase(0xF900)]   // the same
        [TestCase(0x2A6E0)]  // after Extension B
        [TestCase(0x2B81F)]  // between Extension C and D
        [TestCase(0x2CEAE)]  // between Extension E and F
        [TestCase(0x3134B)]  // between Extension G and H
        [TestCase(0x3347A)]  // after the last Unified_Ideograph of Unicode 18.0.0
        [TestCase(0x2F800)]  // CJK COMPATIBILITY IDEOGRAPH-2F800: has a decomposition
        [TestCase(0x1AFF0)]  // KATAKANA LETTER MINNAN TONE-2 (Kana Extended-B)
        [TestCase(0x1B129)]  // after the last letter of the Kana Extended-A
        [TestCase(0x1B131)]  // not assigned
        [TestCase(0x1B170)]  // NUSHU CHARACTER-1B170: a different script
        [TestCase(0xFF66)]   // HALFWIDTH KATAKANA LETTER WO
        [TestCase(0x31EF)]   // IDEOGRAPHIC DESCRIPTION CHARACTER SUBTRACTION: a symbol
        [TestCase(0x2F00)]   // KANGXI RADICAL ONE: a symbol that looks like 4E00 and is not a Unified_Ideograph
        public void ACharacterNextToTheAdditionsAndNotInThemIsStillNotAllowed(int codePoint)
        {
            Assert.That(NameCharacters.IsAllowedInAccountName(new Rune(codePoint)), Is.False);
        }

        // DerivedCoreProperties.txt, Default_Ignorable_Code_Point: the first and the last character of each range of the file, and the character on either side (not ignorable).
        [TestCase(0x00AD, 0x00AD)]
        [TestCase(0x034F, 0x034F)]
        [TestCase(0x061C, 0x061C)]
        [TestCase(0x115F, 0x1160)]
        [TestCase(0x17B4, 0x17B5)]
        [TestCase(0x180B, 0x180F)]
        [TestCase(0x200B, 0x200F)]
        [TestCase(0x202A, 0x202E)]
        [TestCase(0x2060, 0x206F)]
        [TestCase(0x3164, 0x3164)]
        [TestCase(0xFE00, 0xFE0F)]
        [TestCase(0xFEFF, 0xFEFF)]
        [TestCase(0xFFA0, 0xFFA0)]
        [TestCase(0xFFF0, 0xFFF8)]
        [TestCase(0x1BCA0, 0x1BCA3)]
        [TestCase(0x1D173, 0x1D17A)]
        [TestCase(0xE0000, 0xE0FFF)]
        public void ARangeOfTheDefaultIgnorableFileIsIgnorableToItsEdgesAndNotBeyond(int first, int last)
        {
            Assert.That(NameCharacters.IsDefaultIgnorable(new Rune(first)), Is.True, first.ToString("X4") + " first");
            Assert.That(NameCharacters.IsDefaultIgnorable(new Rune(last)), Is.True, last.ToString("X4") + " last");
            Assert.That(NameCharacters.IsDefaultIgnorable(new Rune((first + last) / 2)), Is.True, "and the middle");
            Assert.That(NameCharacters.IsDefaultIgnorable(new Rune(first - 1)), Is.False, (first - 1).ToString("X4") + " before");
            Assert.That(NameCharacters.IsDefaultIgnorable(new Rune(last + 1)), Is.False, (last + 1).ToString("X4") + " after");
        }

        [Test]
        public void SomeOrdinaryCharactersAreNotIgnorable()
        {
            foreach (int c in new[] { 0x0020, 0x0041, 0x00E9, 0x0416, 0x4E2D, 0x1F600 })
                Assert.That(NameCharacters.IsDefaultIgnorable(new Rune(c)), Is.False, c.ToString("X4"));
        }
    }
}
