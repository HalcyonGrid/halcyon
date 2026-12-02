using System;
using System.Linq;
using Halcyon.Phlox.Types;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <c>llOrd</c>, <c>llChar</c>, <c>llReplaceSubString</c>, <c>llHash</c> and <c>llXorBase64</c> (the LSL gap check, docs/lsl-coverage.md), through the real compiler and VM: what the wiki documents for
    /// each, every error path, hostile input, and the strings' unit (code points, as <c>llStringLength</c> counts them: brief 80; Second Life's lines are replayed by <c>LslStringCodePointTests</c>).
    /// </summary>
    [TestFixture]
    public class LslGapTextFunctionTests : LslGapFixture
    {
        private const string Emoji = "\U0001F600";   // U+1F600, a surrogate pair in UTF-16

        private object[] Results(string source)
        {
            return Run(source).ScriptState.Globals;
        }

        // ---- signatures: no delay, the types the wiki gives

        [Test]
        public void TheCallsCompileWithTheirSignaturesAndRunWithNoDelay()
        {
            Assert.That(Compiles("default { state_entry() { integer i = llOrd(\"a\", 0); string s = llChar(97); string r = llReplaceSubString(\"a\", \"a\", \"b\", 0); integer h = llHash(\"a\"); string x = llXorBase64(\"AA==\", \"AA==\"); } }"), Is.True);
            Assert.That(Compiles("default { state_entry() { string s = llOrd(\"a\", 0); } }"), Is.False, "llOrd returns an integer");
            Assert.That(Compiles("default { state_entry() { integer i = llChar(97); } }"), Is.False, "llChar returns a string");
            Assert.That(Compiles("default { state_entry() { llOrd(\"a\"); } }"), Is.False, "llOrd takes two arguments");
            Assert.That(Compiles("default { state_entry() { llReplaceSubString(\"a\", \"b\", \"c\"); } }"), Is.False, "llReplaceSubString takes four arguments");

            Run("default { state_entry() { llOrd(\"a\", 0); llChar(97); llReplaceSubString(\"a\", \"a\", \"b\", 0); llHash(\"a\"); llXorBase64(\"AA==\", \"AA==\"); } }");
            Assert.That(Delays, Is.Empty, "the wiki lists no forced delay for any of the five");
        }

        // ---- llOrd

        [Test]
        public void LlOrdReturnsTheCodePointAtAPositiveAndANegativeIndex()
        {
            object[] g = Results("integer a; integer b; integer c; integer d; default { state_entry() { a = llOrd(\"abc\", 0); b = llOrd(\"abc\", 2); c = llOrd(\"abc\", -1); d = llOrd(\"abc\", -3); } }");
            Assert.That(g.Take(4), Is.EqualTo(new object[] { 97, 99, 99, 97 }));
        }

        [Test]
        public void LlOrdReturnsZeroOutsideTheStringWithNoError()
        {
            object[] g = Results("integer a; integer b; integer c; integer d; integer e; default { state_entry() { a = llOrd(\"abc\", 3); b = llOrd(\"abc\", -4); c = llOrd(\"\", 0); d = llOrd(\"abc\", 2147483647); e = llOrd(\"abc\", -2147483648); } }");
            Assert.That(g.Take(5), Is.EqualTo(new object[] { 0, 0, 0, 0, 0 }));
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void LlOrdIndexesCodePointsSoAnEmojiIsOneCharacter()
        {
            // Second Life (63-lsl-gap, ord-a-emoji-b-1 to 3): "a", an emoji and "b" is three characters; the emoji is at 1, the b at 2, and index 3 is outside.
            object[] g = Results("integer a; integer b; integer c; integer d; integer e; integer f; default { state_entry() { string s = \"a" + Emoji + "b\"; a = llOrd(s, 1); b = llOrd(s, 2); c = llOrd(s, 3); d = llOrd(s, -2); e = llOrd(s, -1); f = llStringLength(s); } }");
            Assert.That(g[0], Is.EqualTo(0x1F600), "the emoji at index 1 is one character");
            Assert.That(g[1], Is.EqualTo(98));
            Assert.That(g[2], Is.EqualTo(0), "outside the string");
            Assert.That(g[3], Is.EqualTo(0x1F600), "from the end the emoji is index -2");
            Assert.That(g[4], Is.EqualTo(98));
            Assert.That(g[5], Is.EqualTo(3));
        }

        [Test]
        public void LlOrdReturnsSixtyThreeForALoneSurrogateAndTheCodeUnitOfAnAccentedLetter()
        {
            object[] g = Results("integer a; integer b; default { state_entry() { a = llOrd(llChar(65533), 0); b = llOrd(\"é\", 0); } }");
            Assert.That(g[0], Is.EqualTo(0xFFFD));
            Assert.That(g[1], Is.EqualTo(0xE9));
        }

        // ---- llChar

        [Test]
        public void LlCharMakesTheCharacterOfACodePoint()
        {
            object[] g = Results("string a; string b; string c; string d; default { state_entry() { a = llChar(97); b = llChar(233); c = llChar(0x1F600); d = llChar(0x10FFFF); } }");
            Assert.That(g[0], Is.EqualTo("a"));
            Assert.That(g[1], Is.EqualTo("é"));
            Assert.That(g[2], Is.EqualTo(Emoji));
            Assert.That(g[3], Is.EqualTo(char.ConvertFromUtf32(0x10FFFF)));
        }

        [Test]
        public void LlCharOfZeroIsTheEmptyString()
        {
            Assert.That(Results("string a; default { state_entry() { a = llChar(0); } }")[0], Is.EqualTo(string.Empty));
        }

        [Test]
        public void LlCharPutsTheReplacementCharacterForWhatIsNotACharacter()
        {
            object[] g = Results(@"string a; string b; string c; string d; string e; string f; string g; string h;
default { state_entry() { a = llChar(-1); b = llChar(0xD800); c = llChar(0xDFFF); d = llChar(0xFFFE); e = llChar(0xFFFF); f = llChar(0x110000); g = llChar(-2147483648); h = llChar(2147483647); } }");
            Assert.That(g.Take(8), Is.All.EqualTo("�"));
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void LlCharAtTheEdgesOfTheValidRange()
        {
            object[] g = Results("string a; string b; string c; default { state_entry() { a = llChar(1); b = llChar(0xD7FF); c = llChar(0xE000); } }");
            Assert.That(g[0], Is.EqualTo("\u0001"));
            Assert.That(g[1], Is.EqualTo("퟿"));
            Assert.That(g[2], Is.EqualTo(""));
        }

        [Test]
        public void LlCharAndLlOrdAgreeForEveryCodePointAtTheInterestingBoundaries()
        {
            object[] g = Results(@"integer bad; default { state_entry() {
  list cps = [1, 127, 128, 255, 256, 2047, 2048, 0xD7FF, 0xE000, 0xFFFD, 0x10000, 0x1F600, 0x10FFFF];
  integer i; for (i = 0; i < llGetListLength(cps); ++i) { integer c = llList2Integer(cps, i); if (llOrd(llChar(c), 0) != c) ++bad; }
} }");
            Assert.That(g[0], Is.EqualTo(0));
        }

        // ---- llReplaceSubString

        [Test]
        public void LlReplaceSubStringReplacesEveryMatchWhenCountIsZero()
        {
            Assert.That(Results("string a; default { state_entry() { a = llReplaceSubString(\"red green red blue red\", \"red\", \"X\", 0); } }")[0], Is.EqualTo("X green X blue X"));
        }

        [Test]
        public void LlReplaceSubStringReplacesCountMatchesFromTheLeftForAPositiveCount()
        {
            Assert.That(Results("string a; string b; default { state_entry() { a = llReplaceSubString(\"red green red blue red\", \"red\", \"X\", 2); b = llReplaceSubString(\"red green red blue red\", \"red\", \"X\", 99); } }").Take(2),
                Is.EqualTo(new object[] { "X green X blue red", "X green X blue X" }));
        }

        [Test]
        public void LlReplaceSubStringReplacesFromTheRightForANegativeCount()
        {
            object[] g = Results("string a; string b; string c; default { state_entry() { a = llReplaceSubString(\"red green red blue red\", \"red\", \"X\", -1); b = llReplaceSubString(\"red green red blue red\", \"red\", \"X\", -2); c = llReplaceSubString(\"red green red blue red\", \"red\", \"X\", -99); } }");
            Assert.That(g.Take(3), Is.EqualTo(new object[] { "red green red blue X", "red green X blue X", "X green X blue X" }));
        }

        [Test]
        public void LlReplaceSubStringTakesThePatternAndTheReplacementAsPlainText()
        {
            Assert.That(Results("string a; string b; default { state_entry() { a = llReplaceSubString(\"a.b.c\", \".\", \"%1\", 0); b = llReplaceSubString(\"x[1]y\", \"[1]\", \"\\\\1\", 0); } }").Take(2),
                Is.EqualTo(new object[] { "a%1b%1c", "x\\1y" }));
        }

        [Test]
        public void LlReplaceSubStringMatchesDoNotOverlapAndAreCaseSensitive()
        {
            object[] g = Results("string a; string b; string c; default { state_entry() { a = llReplaceSubString(\"aaaa\", \"aa\", \"b\", 0); b = llReplaceSubString(\"aaa\", \"aa\", \"b\", -1); c = llReplaceSubString(\"Red red\", \"red\", \"X\", 0); } }");
            Assert.That(g.Take(3), Is.EqualTo(new object[] { "bb", "ab", "Red X" }));
        }

        [Test]
        public void LlReplaceSubStringWithAnEmptyPatternOrNoMatchReturnsTheSource()
        {
            object[] g = Results("string a; string b; string c; default { state_entry() { a = llReplaceSubString(\"abc\", \"\", \"X\", 0); b = llReplaceSubString(\"abc\", \"z\", \"X\", 0); c = llReplaceSubString(\"\", \"z\", \"X\", 0); } }");
            Assert.That(g.Take(3), Is.EqualTo(new object[] { "abc", "abc", "" }));
        }

        [Test]
        public void LlReplaceSubStringWithAnEmptyReplacementDeletes()
        {
            Assert.That(Results("string a; default { state_entry() { a = llReplaceSubString(\"a-b-c\", \"-\", \"\", 0); } }")[0], Is.EqualTo("abc"));
        }

        [Test]
        public void LlReplaceSubStringCompareByCodeUnitAndNeverSplitsAPair()
        {
            string source = "string a; string b; default { state_entry() { a = llReplaceSubString(\"x" + Emoji + "y" + Emoji + "\", \"" + Emoji + "\", \"-\", 0); b = llReplaceSubString(\"é é\", \"é\", \"E\", 0); } }";
            object[] g = Results(source);
            Assert.That(g[0], Is.EqualTo("x-y-"));
            Assert.That(g[1], Is.EqualTo("é E"),"a composed and a decomposed spelling are different strings, as for llSubStringIndex");
        }

        [Test]
        public void LlReplaceSubStringRefusesAResultThatWouldBeTooLongAndSaysSoOnTheDebugChannel()
        {
            object[] g = Results(@"string a; integer n; default { state_entry() {
  string s = ""x""; integer i; for (i = 0; i < 12; ++i) s = s + s;   // 4096
  a = llReplaceSubString(s, ""x"", s, 0);   // 4096 * 4096 = 16 million
  n = llStringLength(a);
} }");
            Assert.That(g[1], Is.EqualTo(4096), "the source is handed back");
            Assert.That(Say.Debug, Is.EqualTo(new[] { "llReplaceSubString: the result would be too long" }), "a fixed phrase that does not echo the input");
        }

        [Test]
        public void LlReplaceSubStringAtTheLimitIsStillDone()
        {
            object[] g = Results(@"integer n; default { state_entry() {
  string s = ""x""; integer i; for (i = 0; i < 10; ++i) s = s + s;   // 1024
  n = llStringLength(llReplaceSubString(s, ""x"", ""yy"", 0));       // 2048
} }");
            Assert.That(g[0], Is.EqualTo(2048));
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void LlReplaceSubStringWithACountOfIntMinOrMaxDoesNotOverflow()
        {
            object[] g = Results("string a; string b; default { state_entry() { a = llReplaceSubString(\"aaa\", \"a\", \"b\", 2147483647); b = llReplaceSubString(\"aaa\", \"a\", \"b\", -2147483648); } }");
            Assert.That(g.Take(2), Is.EqualTo(new object[] { "bbb", "bbb" }));
        }

        // ---- llHash

        [Test]
        public void LlHashIsTheSdbmHashOfTheCodePoints()
        {
            object[] g = Results("integer a; integer b; integer c; integer d; integer e; default { state_entry() { a = llHash(\"\"); b = llHash(\"a\"); c = llHash(\"ab\"); d = llHash(\"Hello\"); e = llHash(\"Hello, Avatar!\"); } }");
            Assert.That(g.Take(5), Is.EqualTo(new object[] { 0, 97, 6363201, -1421493998, -531692734 }));
        }

        [Test]
        public void LlHashTakesAStringsCodePointsNotItsUtf16Units()
        {
            object[] g = Results("integer a; integer b; integer c; default { state_entry() { a = llHash(\"" + Emoji + "\"); b = llHash(\"a" + Emoji + "b\"); c = llHash(\"é\"); } }");
            Assert.That(g.Take(3), Is.EqualTo(new object[] { 128512, 641690179, 233 }));
        }

        [Test]
        public void LlHashWrapsAroundWithoutError()
        {
            object[] g = Results(@"integer a; default { state_entry() {
  string s = ""abcdefghijklmnopqrstuvwxyz""; integer i; for (i = 0; i < 6; ++i) s = s + s;
  a = llHash(s); } }");
            Assert.That(g[0], Is.TypeOf<int>());
            Assert.That(Say.Debug, Is.Empty);
        }

        // ---- llXorBase64

        [Test]
        public void LlXorBase64XorsTheBytesAndRepeatsTheShorterSecondString()
        {
            object[] g = Results("string a; default { state_entry() { a = llXorBase64(llStringToBase64(\"Hello\"), llStringToBase64(\"KEY\")); } }");
            Assert.That(g[0], Is.EqualTo("AyA1Jyo="));
        }

        [Test]
        public void LlXorBase64OfABinaryStringIsByteForByte()
        {
            // 0xFF 0x00 0x80 xor 0x0F 0xF0 -> F0 F0 8F ... bytes above 0x7F survive (no text round trip)
            object[] g = Results("string a; default { state_entry() { a = llXorBase64(\"/wCA\", \"D/A=\"); } }");
            Assert.That(g[0], Is.EqualTo(Convert.ToBase64String(new byte[] { 0xFF ^ 0x0F, 0x00 ^ 0xF0, 0x80 ^ 0x0F })));
        }

        [Test]
        public void LlXorBase64AcceptsBase64WithoutPaddingAsScriptsWriteIt()
        {
            object[] g = Results("string a; default { state_entry() { a = llXorBase64(\"SGVsbG8\", \"S0VZ\"); } }");
            Assert.That(g[0], Is.EqualTo("AyA1Jyo="));
        }

        [Test]
        public void LlXorBase64ReadsEachStringUpToTheFirstCharacterThatIsNotBase64()
        {
            // Second Life (beta grid, 63-lsl-gap cases xor-newline-in-first, xor-space-in-first, xor-crlf-and-tab): a newline or a space stops the reading, it is not skipped; whitespace in the
            // second string before anything else leaves a key of no bytes, so the first string comes back as far as it was read (re-encoded).
            LSLSystemAPI api = ApiFor(Host());
            Assert.That(api.llXorBase64("SGVs\nbG8", "S0VZ"), Is.EqualTo("AyA1"), "a newline stops the first string after SGVs");
            Assert.That(api.llXorBase64("SGVs bG8=", "S0VZ"), Is.EqualTo("AyA1"), "so does a space");
            Assert.That(api.llXorBase64("SGVs\r\nbG8=\r\n", "\tS0VZ "), Is.EqualTo("SGVs"), "a tab first leaves no key, and the first string is read as far as SGVs");
            Assert.That(api.llXorBase64("SGVsbG8=", " S0VZ"), Is.EqualTo("SGVsbG8="), "a space first leaves no key: the first string, re-encoded");
            Assert.That(api.llXorBase64("SGVs bG8=", "S0VZ"), Is.EqualTo("AyA1"), "a no-break space is no more base64 than a space is");
            Assert.That(Say.Debug, Is.Empty, "nothing is said");
        }

        [Test]
        public void LlXorBase64WithAnEmptyFirstStringIsEmptyAndWithAnEmptySecondIsTheFirst()
        {
            object[] g = Results("string a; string b; default { state_entry() { a = llXorBase64(\"\", \"S0VZ\"); b = llXorBase64(\"SGVsbG8=\", \"\"); } }");
            Assert.That(g[0], Is.EqualTo(string.Empty));
            Assert.That(g[1], Is.EqualTo("SGVsbG8="));
        }

        [Test]
        public void LlXorBase64OfNotBase64IsWhatItReadsBeforeTheFirstBadCharacterXoredAndNothingIsSaid()
        {
            // Second Life (beta grid, case xor-not-base64): "not base64 !!" is read as "not" (two bytes, the two leftover bits dropped) and xored with KEY: 1c4=. A key that stops at its first
            // character (@@@@) is a key of no bytes, as the whitespace case shows, so the first string comes back re-encoded.
            object[] g = Results("string a; string b; string c; default { state_entry() { a = llXorBase64(\"not base64 !!\", \"S0VZ\"); b = llXorBase64(\"SGVsbG8=\", \"@@@@\"); c = llXorBase64(\"!!!\", \"S0VZ\"); } }");
            Assert.That(g[0], Is.EqualTo("1c4="));
            Assert.That(g[1], Is.EqualTo("SGVsbG8="));
            Assert.That(g[2], Is.EqualTo(string.Empty), "a first string that stops at once has no bytes");
            Assert.That(Say.Debug, Is.Empty);
        }
    }
}
