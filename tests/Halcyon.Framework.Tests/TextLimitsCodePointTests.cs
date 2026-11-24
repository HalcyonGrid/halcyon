using System;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Testing;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// <c>TextLimits.TruncateCodePoints</c>: the limit of an object's name (63) and description (127) is in code points, not UTF-8 bytes as Second Life's is and not UTF-16 units as it was
    /// (brief 70, decision 3; <c>docs/unicode.md</c>, "Where Halcyon differs on purpose").
    /// </summary>
    [TestFixture]
    public class TextLimitsCodePointTests
    {
        private const string Emoji = "\U0001F600";

        [Test]
        public void TheLimitsOfAnObjectsNameAndDescriptionAreSixtyThreeAndOneHundredTwentySevenCodePoints()
        {
            Assert.That(TextLimits.ObjectNameCodePoints, Is.EqualTo(63));
            Assert.That(TextLimits.ObjectDescriptionCodePoints, Is.EqualTo(127));
        }

        [Test]
        public void TextThatFitsIsReturnedAsItIs()
        {
            string text = new string('a', 62) + Emoji;   // 63 code points, 64 UTF-16 units, 66 bytes
            Assert.That(TextLimits.TruncateCodePoints(text, 63), Is.SameAs(text));
            Assert.That(TextLimits.TruncateCodePoints(null, 63), Is.Null);
            Assert.That(TextLimits.TruncateCodePoints(string.Empty, 63), Is.Empty);
        }

        [Test]
        public void SeventyAccentedLettersAreCutToSixtyThreeNotToThirtyOne()
        {
            // Second Life: 31 (62 bytes). Halcyon: the characters, not the bytes.
            string cut = TextLimits.TruncateCodePoints(new string('é', 70), 63);
            Assert.That(cut, Is.EqualTo(new string('é', 63)));
        }

        [Test]
        public void FortyEmojiFitWhereSecondLifeKeepsFifteen()
        {
            string forty = string.Concat(Enumerable.Repeat(Emoji, 40));
            Assert.That(TextLimits.TruncateCodePoints(forty, 63), Is.SameAs(forty));

            string seventy = string.Concat(Enumerable.Repeat(Emoji, 70));
            Assert.That(TextLimits.TruncateCodePoints(seventy, 63), Is.EqualTo(string.Concat(Enumerable.Repeat(Emoji, 63))));
        }

        [Test]
        public void ALimitInTheMiddleOfAPairKeepsTheWholePairOrNone()
        {
            string text = new string('a', 62) + Emoji + "tail";
            Assert.That(TextLimits.TruncateCodePoints(text, 63), Is.EqualTo(new string('a', 62) + Emoji), "the emoji is the 63rd code point");
            Assert.That(TextLimits.TruncateCodePoints(text, 62), Is.EqualTo(new string('a', 62)), "and is dropped whole when it would be the 63rd of 62");
        }

        [TestCaseSource(typeof(UnicodeCorpus), nameof(UnicodeCorpus.Rows))]
        public void CuttingToALimitInCodePointsNeverLeavesHalfOfACharacter(string name, string text)
        {
            int total = TextLimits.CodePointCount(text);
            for (int limit = 1; limit <= total; limit++)
            {
                string cut = TextLimits.TruncateCodePoints(text, limit);
                Assert.That(TextLimits.CodePointCount(cut), Is.EqualTo(limit), name + " at " + limit);
                Assert.That(text.StartsWith(cut, StringComparison.Ordinal), Is.True, name + " at " + limit);
                // Never between the halves of a pair: if the cut ends in a high surrogate, the text goes on with something that is not its low half.
                if (cut.Length > 0 && cut.Length < text.Length && char.IsHighSurrogate(cut[cut.Length - 1]))
                    Assert.That(char.IsLowSurrogate(text[cut.Length]), Is.False, name + ": half of a pair at " + limit);
            }
        }

        [Test]
        public void ALoneSurrogateCountsAsOneCodePoint()
        {
            Assert.That(TextLimits.TruncateCodePoints("\uD83Dx\uD83Dy", 3), Is.EqualTo("\uD83Dx\uD83D"));
        }

        [Test]
        public void ALimitOfZeroOrLessGivesTheEmptyString()
        {
            Assert.That(TextLimits.TruncateCodePoints("abc", 0), Is.Empty);
            Assert.That(TextLimits.TruncateCodePoints("abc", -1), Is.Empty);
        }
    }
}
