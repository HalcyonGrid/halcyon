using System.Text;
using Halcyon.Framework.Names;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The characters an account name may hold (handoff brief 62, part B item 0): the UTS 39 identifier profile (<c>Identifier_Status=Allowed</c>), measured against IdentifierStatus.txt of Unicode 18.0.0, plus the additions of ADR 0044 decision 1 as amended 2026-11-22
    /// (every Unified_Ideograph and the small and historic kana). It refuses whitespace of every kind, controls, format and invisible characters, symbols and emoji, and keeps the letters, marks and digits of the living scripts.
    /// </summary>
    [TestFixture]
    public class NameCharactersTests
    {
        [TestCase(0x0027, "APOSTROPHE (O'Brien)")]
        [TestCase(0x002D, "HYPHEN-MINUS (Mary-Jane)")]
        [TestCase(0x002E, "FULL STOP (allowed by the profile; the server's own rule bars it from a first name)")]
        [TestCase(0x005F, "LOW LINE")]
        [TestCase(0x00B7, "MIDDLE DOT")]
        [TestCase(0x2010, "HYPHEN (skeleton uniqueness stops it posing as a hyphen-minus)")]
        [TestCase(0x2019, "RIGHT SINGLE QUOTATION MARK (the same)")]
        [TestCase(0x0041, "a Latin capital")]
        [TestCase(0x0039, "a digit")]
        [TestCase(0x00E9, "e with an acute accent")]
        [TestCase(0x0301, "a combining acute accent")]
        [TestCase(0x0416, "a Cyrillic letter")]
        [TestCase(0x03B1, "a Greek letter")]
        [TestCase(0x4E2D, "a CJK ideograph")]
        [TestCase(0x30B7, "a katakana letter")]
        [TestCase(0xAE40, "a Hangul syllable")]
        [TestCase(0x0627, "an Arabic letter")]
        [TestCase(0x05D3, "a Hebrew letter")]
        [TestCase(0x0930, "a Devanagari letter")]
        [TestCase(0x0E2A, "a Thai letter")]
        [TestCase(0x2070E, "one of the few CJK extension B ideographs UTS 39 lists, outside the Basic Multilingual Plane")]
        [TestCase(0x20000, "a rare CJK extension B ideograph: not in UTS 39 and added (ADR 0044 decision 1, amended 2026-11-22)")]
        [TestCase(0x20BB7, "the Yoshida surname's tall-tsuchi yoshi (added; the same name as the common one by skeleton)")]
        [TestCase(0x3400, "CJK extension A, first (added)")]
        [TestCase(0x6FF5, "a hama variant in the main block that UTS 39 refuses (added)")]
        [TestCase(0xFA11, "a compatibility ideograph that is a Unified_Ideograph with no decomposition, the Sakai and Kanzaki saki (added)")]
        [TestCase(0x31F0, "KATAKANA LETTER SMALL KU (added: the small and historic kana)")]
        [TestCase(0x1B001, "HIRAGANA LETTER ARCHAIC YE (added)")]
        [TestCase(0x1B152, "HIRAGANA LETTER SMALL WO (added)")]
        [TestCase(0x003A, "COLON: the file lists it (0030..003A, DIGIT ZERO..COLON); the server's own rule refuses it, AccountRules")]
        public void ACharacterTheProfileAllowsIsAllowed(int codePoint, string what)
        {
            Assert.That(NameCharacters.IsAllowedInAccountName(new Rune(codePoint)), Is.True, what);
        }

        [TestCase(0x0020, "SPACE")]
        [TestCase(0x00A0, "NO-BREAK SPACE")]
        [TestCase(0x3000, "IDEOGRAPHIC SPACE")]
        [TestCase(0x2003, "EM SPACE")]
        [TestCase(0x0009, "TAB")]
        [TestCase(0x000A, "LINE FEED")]
        [TestCase(0x0000, "NUL")]
        [TestCase(0x200B, "ZERO WIDTH SPACE")]
        [TestCase(0x200C, "ZERO WIDTH NON-JOINER")]
        [TestCase(0x200D, "ZERO WIDTH JOINER")]
        [TestCase(0x200E, "LEFT-TO-RIGHT MARK")]
        [TestCase(0x200F, "RIGHT-TO-LEFT MARK")]
        [TestCase(0x202E, "RIGHT-TO-LEFT OVERRIDE")]
        [TestCase(0xFEFF, "BYTE ORDER MARK")]
        [TestCase(0x0040, "COMMERCIAL AT")]
        [TestCase(0x0021, "EXCLAMATION MARK")]
        [TestCase(0x1F600, "an emoji")]
        [TestCase(0x2764, "a heart symbol")]
        [TestCase(0xE000, "a private use character")]
        [TestCase(0xFFFD, "REPLACEMENT CHARACTER")]
        [TestCase(0x1D400, "a mathematical bold capital A (a letter alike, not a character of a name)")]
        [TestCase(0xFF21, "a fullwidth letter")]
        public void ACharacterOutsideTheProfileIsNot(int codePoint, string what)
        {
            Assert.That(NameCharacters.IsAllowedInAccountName(new Rune(codePoint)), Is.False, what);
        }

        [TestCase(0x00AD)]
        [TestCase(0x034F)]
        [TestCase(0x200B)]
        [TestCase(0x200D)]
        [TestCase(0x200E)]
        [TestCase(0x2060)]
        [TestCase(0x3164)]
        [TestCase(0xFE0F)]
        [TestCase(0xFEFF)]
        [TestCase(0xFFA0)]
        [TestCase(0xE0001)]
        [TestCase(0xE0100)]
        public void TheDefaultIgnorableCharactersAreRecognised(int codePoint)
        {
            Assert.That(NameCharacters.IsDefaultIgnorable(new Rune(codePoint)), Is.True);
        }

        [TestCase(0x0041)]
        [TestCase(0x0020)]
        [TestCase(0x0301)]
        [TestCase(0x1F600)]
        public void OtherCharactersAreNotDefaultIgnorable(int codePoint)
        {
            Assert.That(NameCharacters.IsDefaultIgnorable(new Rune(codePoint)), Is.False);
        }
    }
}
