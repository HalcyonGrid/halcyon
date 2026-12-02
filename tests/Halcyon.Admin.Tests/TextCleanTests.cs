using System.Linq;
using NUnit.Framework;

namespace Halcyon.Admin.Tests
{
    /// <summary>
    /// What the tool prints of the server's text (brief 62 review): a terminal escape or a bidirectional override is replaced by a question mark, and the four harmless format characters that real text
    /// needs (zero-width joiner and non-joiner, the left-to-right and right-to-left marks) pass, so an emoji family and an Arabic line with a number in it are printed as they were sent.
    /// </summary>
    [TestFixture]
    public sealed class TextCleanTests
    {
        [Test]
        public void AnEmojiFamilyIsPrintedWithItsJoinersAndNotWithQuestionMarks()
        {
            string family = "\U0001F468\u200D\U0001F469\u200D\U0001F467\u200D\U0001F466";

            Assert.That(Text.Clean(family), Is.EqualTo(family));
            Assert.That(Text.Clean("a " + family + " b"), Is.EqualTo("a " + family + " b"));
        }

        [Test]
        public void AnArabicLineWithDirectionMarksAndAPersianWordWithANonJoinerAreKept()
        {
            string arabic = "\u200F\u0645\u0631\u062D\u0628\u0627 \u0628\u0627\u0644\u0639\u0627\u0644\u0645 123\u200E";
            string persian = "\u0645\u06CC\u200C\u062E\u0648\u0627\u0647\u0645";

            Assert.That(Text.Clean(arabic), Is.EqualTo(arabic));
            Assert.That(Text.Clean(persian), Is.EqualTo(persian));
        }

        [TestCase('\u200C', "zero-width non-joiner")]
        [TestCase('\u200D', "zero-width joiner")]
        [TestCase('\u200E', "left-to-right mark")]
        [TestCase('\u200F', "right-to-left mark")]
        public void TheFourHarmlessFormatCharactersPassWithTheLineBreakRuleToo(char mark, string name)
        {
            Assert.That(Text.Clean("a" + mark + "b"), Is.EqualTo("a" + mark + "b"), name);
            Assert.That(Text.Clean("a" + mark + "b", keepLineBreaks: true), Is.EqualTo("a" + mark + "b"), name);
        }

        [TestCase('\u202A', "left-to-right embedding")]
        [TestCase('\u202B', "right-to-left embedding")]
        [TestCase('\u202C', "pop directional formatting")]
        [TestCase('\u202D', "left-to-right override")]
        [TestCase('\u202E', "right-to-left override")]
        [TestCase('\u2066', "left-to-right isolate")]
        [TestCase('\u2067', "right-to-left isolate")]
        [TestCase('\u2068', "first strong isolate")]
        [TestCase('\u2069', "pop directional isolate")]
        [TestCase('\u200B', "zero-width space")]
        [TestCase('\u2060', "word joiner")]
        [TestCase('\u2062', "invisible times")]
        [TestCase('\u2064', "invisible plus")]
        [TestCase('\u061C', "arabic letter mark")]
        [TestCase('\u180E', "mongolian vowel separator")]
        [TestCase('\u00AD', "soft hyphen")]
        [TestCase('\uFEFF', "zero-width no-break space")]
        [TestCase('\u2028', "line separator")]
        [TestCase('\u001B', "escape")]
        public void TheDangerousAndTheInvisibleCharactersAreStillReplacedByAQuestionMark(char bad, string name)
        {
            Assert.That(Text.Clean("a" + bad + "b"), Is.EqualTo("a?b"), name);
        }

        [Test]
        public void ATagCharacterOutsideTheBasicPlaneIsStillReplaced()
        {
            // The tag characters (U+E0020 to U+E007F) are invisible and have been used to hide text in a line.
            Assert.That(Text.Clean("a\U000E0041b"), Is.EqualTo("a?b"));
        }

        [Test]
        public void AnOverrideNextToAJoinerIsReplacedAndTheJoinerKept()
        {
            Assert.That(Text.Clean("x\u200D\u202Ey\u200F"), Is.EqualTo("x\u200D?y\u200F"));
            Assert.That(Text.Clean("x\u202Ey\u200D\u202C").Any(c => c == '\u202E' || c == '\u202C'), Is.False);
        }
    }
}
