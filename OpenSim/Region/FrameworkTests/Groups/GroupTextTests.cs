using System.Linq;
using NUnit.Framework;
using OpenSim.Region.OptionalModules.Avatar.FlexiGroups;

namespace Halcyon.Region.Tests.Groups
{
    /// <summary>
    /// The text a resident types into a group's names, roles, titles, notice subjects and charters is written without control, format (bidi, zero width), surrogate,
    /// private-use and unassigned characters (brief 38 review, item 10); only a notice's body and a charter keep their newlines.
    /// </summary>
    [TestFixture]
    public class GroupTextTests
    {
        [Test]
        public void OrdinaryTextIsKeptWhateverTheScript()
        {
            const string text = "Caf\u00E9 \u00FCber \u4E2D\u6587 \u0434\u0430 \u05E9\u05DC\u05D5\u05DD 100% & <more> \U0001F41F";
            Assert.That(GroupText.Name(text), Is.EqualTo(text));
            Assert.That(GroupText.Body(text), Is.EqualTo(text));
        }

        [TestCase("a\u0000b", "ab", Description = "NUL")]
        [TestCase("a\u0007b", "ab", Description = "bell")]
        [TestCase("a\tb", "ab", Description = "tab")]
        [TestCase("a\nb", "ab", Description = "newline in a name")]
        [TestCase("a\r\nb", "ab", Description = "CR LF in a name")]
        [TestCase("Sale\u202E!dne", "Sale!dne", Description = "right-to-left override (Cf)")]
        [TestCase("a\u200Bb", "ab", Description = "zero width space (Cf)")]
        [TestCase("\uFEFFa", "a", Description = "byte order mark (Cf)")]
        [TestCase("a\uE000b", "ab", Description = "private use (Co)")]
        [TestCase("a\u0378b", "ab", Description = "unassigned (Cn)")]
        [TestCase("a\u2028b", "ab", Description = "line separator")]
        public void ANameLosesControlFormatPrivateUseAndUnassignedCharacters(string typed, string stored)
        {
            Assert.That(GroupText.Name(typed), Is.EqualTo(stored));
        }

        [Test]
        public void AZeroWidthJoinerBetweenTwoCharactersKeepsAnEmojiSequenceWhole()
        {
            const string family = "\U0001F468\u200D\U0001F469\u200D\U0001F467";      // man, woman, girl
            const string heartOnFire = "\u2764\uFE0F\u200D\U0001F525";                // heart, variation selector, joiner, fire
            const string flagged = "\U0001F3F3\uFE0F\u200D\U0001F308";                // white flag, joiner, rainbow
            foreach (string sequence in new[] { family, heartOnFire, flagged })
            {
                Assert.That(GroupText.Name("Team " + sequence + "!"), Is.EqualTo("Team " + sequence + "!"), "in a name");
                Assert.That(GroupText.Body("one\n" + sequence + "\ntwo"), Is.EqualTo("one\n" + sequence + "\ntwo"), "in a body");
            }
        }

        [TestCase("\u200Da", "a", Description = "at the start: nothing before it")]
        [TestCase("a\u200D", "a", Description = "at the end: nothing after it")]
        [TestCase("a\u200D\u200Db", "ab", Description = "two in a row: each has a format character beside it")]
        [TestCase("a\u200B\u200Db", "ab", Description = "after a zero width space")]
        [TestCase("a\u200D\u200Bb", "ab", Description = "before a zero width space")]
        [TestCase("a\u202E\u200Db", "ab", Description = "after a bidi override")]
        [TestCase("a\u200D\u0007b", "ab", Description = "before a control character")]
        [TestCase("a\u200D\uE000b", "ab", Description = "before a private use character")]
        [TestCase("a\u200D\u2028b", "ab", Description = "before a line separator")]
        public void AZeroWidthJoinerWithoutTwoOrdinaryCharactersAroundItIsStillDropped(string typed, string stored)
        {
            Assert.That(GroupText.Name(typed), Is.EqualTo(stored));
            Assert.That(GroupText.Body(typed), Is.EqualTo(stored));
        }

        // Review F1: a joiner between two letters is invisible, so "Adm" + joiner + "ins" would read as "Admins" and not be the same name.
        [TestCase("Adm\u200Dins", "Admins", Description = "Latin")]
        [TestCase("\u0410\u0434\u200D\u043C\u0438\u043D", "\u0410\u0434\u043C\u0438\u043D", Description = "Cyrillic")]
        [TestCase("\u0391\u200D\u0392", "\u0391\u0392", Description = "Greek")]
        [TestCase("a1\u200D2b", "a12b", Description = "between digits")]
        [TestCase("a\u200D1", "a1", Description = "letter and digit")]
        [TestCase("\u4E2D\u200D\u6587", "\u4E2D\u6587", Description = "Han")]
        [TestCase("a \u200D b", "a  b", Description = "spaces")]
        public void AZeroWidthJoinerBetweenLettersAndDigitsIsDropped(string typed, string stored)
        {
            Assert.That(GroupText.Name(typed), Is.EqualTo(stored));
            Assert.That(GroupText.Body(typed), Is.EqualTo(stored));
        }

        [Test]
        public void ANameWithAJoinerBetweenLettersIsTheSameNameAsWithout()
        {
            Assert.That(GroupText.Name("Adm\u200Dins"), Is.EqualTo(GroupText.Name("Admins")));
        }

        [TestCase("\u0915\u094D\u200D\u0937", Description = "Devanagari: ka, virama, joiner, ssa (a combining mark before it)")]
        [TestCase("\u0D2F\u200D\u0D3E", Description = "a combining spacing mark after it")]
        [TestCase("a\uFE0F\u200D\U0001F525", Description = "a variation selector before it")]
        [TestCase("a\u200D\U0001F468", Description = "a pictograph after it")]
        [TestCase("\U0001F468\u200D b", Description = "a pictograph before it")]
        [TestCase("\U0001F466\U0001F3FB\u200D\U0001F467", Description = "an emoji modifier before it")]
        [TestCase("\U0001F1E6\u200D\U0001F1E7", Description = "regional indicators")]
        [TestCase("\u2764\u200D\U0001F525", Description = "a dingbat heart")]
        public void AZeroWidthJoinerBesideAnEmojiAVariationSelectorOrACombiningMarkIsKept(string typed)
        {
            Assert.That(GroupText.Name(typed), Is.EqualTo(typed));
        }

        [Test]
        public void NoMoreThanTenJoinersAreKeptInOneString()
        {
            string person = "\U0001F468";
            string text = string.Concat(Enumerable.Repeat(person + "\u200D", 12)) + person;

            string stored = GroupText.Name(text);

            Assert.That(stored.Count(c => c == '\u200D'), Is.EqualTo(10), "twelve typed, ten kept");
            Assert.That(stored.Replace("\u200D", ""), Is.EqualTo(string.Concat(Enumerable.Repeat(person, 13))), "everything else stays");
            Assert.That(GroupText.Body(text).Count(c => c == '\u200D'), Is.EqualTo(10));
        }

        [Test]
        public void AZeroWidthJoinerBesideAnUnpairedSurrogateIsDropped()
        {
            // Not a TestCase: the test adapter mangles a lone surrogate in an attribute.
            Assert.That(GroupText.Name("a\u200D\uD800b"), Is.EqualTo("ab"), "before one");
            Assert.That(GroupText.Name("\uD800\u200Db"), Is.EqualTo("b"), "after one");
            Assert.That(GroupText.Name("a\uDC00\u200Db"), Is.EqualTo("ab"), "after a lone low surrogate");
        }

        [Test]
        public void AJoinerNextToANewlineInABodyIsDropped()
        {
            Assert.That(GroupText.Body("a\u200D\nb"), Is.EqualTo("a\nb"));
            Assert.That(GroupText.Body("a\n\u200Db"), Is.EqualTo("a\nb"));
        }

        [TestCase("a\u200Cb", "ab", Description = "zero width non-joiner")]
        [TestCase("a\u200Eb", "ab", Description = "left-to-right mark")]
        [TestCase("a\u2060b", "ab", Description = "word joiner")]
        [TestCase("a\u00ADb", "ab", Description = "soft hyphen")]
        [TestCase("a\u2066b", "ab", Description = "left-to-right isolate")]
        [TestCase("a\u061Cb", "ab", Description = "Arabic letter mark")]
        public void EveryOtherFormatCharacterIsStillDroppedBetweenOrdinaryOnes(string typed, string stored)
        {
            Assert.That(GroupText.Name(typed), Is.EqualTo(stored));
        }

        [Test]
        public void ALoneSurrogateIsDroppedAndAnEmojiPairIsKept()
        {
            Assert.That(GroupText.Name("a\uD800b"), Is.EqualTo("ab"), "a high surrogate with no low one");
            Assert.That(GroupText.Name("a\uDC00b"), Is.EqualTo("ab"), "a low one with no high");
            Assert.That(GroupText.Name("fish \U0001F41F"), Is.EqualTo("fish \U0001F41F"));
        }

        [Test]
        public void ABodyKeepsItsNewlinesAndLosesTheRest()
        {
            Assert.That(GroupText.Body("one\ntwo\r\nthree\u0007\u202E\u0000"), Is.EqualTo("one\ntwo\r\nthree"));
        }

        [Test]
        public void NullIsEmpty()
        {
            Assert.That(GroupText.Name(null), Is.EqualTo(string.Empty));
            Assert.That(GroupText.Body(null), Is.EqualTo(string.Empty));
        }
    }
}
