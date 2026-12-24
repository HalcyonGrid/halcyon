using System.Linq;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <c>llBase64ToInteger</c> never throws: a string shorter than the six characters it reads ends as if padded, a character outside Base64 gives 0, a string longer than eight gives 0, and every
    /// well-formed string answers what it always did (docs/lsl-coverage.md).
    /// </summary>
    [TestFixture]
    public class LslBase64ToIntegerTests : LslGapFixture
    {
        private int Decode(string literal)
        {
            object[] g = Run("integer a; default { state_entry() { a = llBase64ToInteger(\"" + literal + "\"); } }").ScriptState.Globals;
            return (int)g[0];
        }

        [TestCase("", 0)]
        [TestCase("A", 0)]
        [TestCase("/", -67108864)]
        [TestCase("//", -1048576)]
        [TestCase("AAAA", 0)]
        [TestCase("////", -256)]
        [TestCase("AAAAAA", 0)]
        [TestCase("AAAAAAAA", 0)]
        public void AStringShorterThanSixCharactersEndsAsIfPaddedAndNeverThrows(string text, int expected)
        {
            Assert.That(Decode(text), Is.EqualTo(expected));
        }

        [Test]
        public void TheEmptyStringAnswersZeroWithNoMessageOnTheDebugChannel()
        {
            Decode("");
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void ASixCharacterStringWithNoPaddingReadsAllSix()
        {
            Assert.That(Decode("/////w"), Is.EqualTo(-1));
            Assert.That(Decode("/////w=="), Is.EqualTo(-1));
        }

        [TestCase("é")]
        [TestCase("€")]
        [TestCase("/é")]
        [TestCase("/€////w==")]
        [TestCase("////Ā")]
        [TestCase("\U0001F600")]
        [TestCase("!")]
        public void ACharacterOutsideBase64GivesZeroEvenBeyondTheTable(string text)
        {
            Assert.That(Decode(text), Is.EqualTo(0));
        }

        [TestCase("/////w===")]
        [TestCase("123456789")]
        [TestCase("AAAAAAAAAAAAAAAA")]
        public void AStringLongerThanEightCharactersGivesZero(string text)
        {
            Assert.That(Decode(text), Is.EqualTo(0));
        }

        [Test]
        public void PaddingStopsTheReadWithTheValueDecodedSoFar()
        {
            Assert.That(Decode("/="), Is.EqualTo(-67108864));
            Assert.That(Decode("/=/"), Is.EqualTo(-67108864));
        }

        [Test]
        public void ARoundTripThroughllIntegerToBase64GivesTheIntegerBack()
        {
            int[] numbers = { 0, 1, -1, 2, 255, 65536, 12345678, -12345678, int.MaxValue, int.MinValue, 0x40000000, unchecked((int)0xDEADBEEF) };
            string list = string.Join(", ", numbers.Select(n => n.ToString()));
            object[] g = Run("list in = [" + list + "]; list out; default { state_entry() { integer i; for (i = 0; i < " + numbers.Length + "; ++i) out += [llBase64ToInteger(llIntegerToBase64(llList2Integer(in, i)))]; } }").ScriptState.Globals;

            Assert.That(((Halcyon.Phlox.Types.LSLList)g[1]).Data.Cast<object>().Select(o => (int)o), Is.EqualTo(numbers));
        }
    }
}
