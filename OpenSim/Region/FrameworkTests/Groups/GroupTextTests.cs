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
