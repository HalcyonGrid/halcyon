using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Halcyon.Configuration;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The LSL string functions count and cut in code points, as Second Life does (handoff brief 80; measured on the beta grid, checks 62-unicode-lsl and 63-lsl-gap): an emoji is one character, e and a
    /// combining accent are two, and no cut can fall inside a character. <c>tests/Fixtures/sl-unicode-lsl.txt</c> holds Second Life's lines as the probes said them; <see cref="Calls"/> has the call each
    /// line is the answer to, and <see cref="EveryLineHasACallAndEveryCallALine"/> keeps the two together. The cases the probes did not ask (negative indexes, a lone surrogate that only a host string can
    /// hold) are the tests below the replay: Halcyon's rule applied to code points, said in each test.
    /// </summary>
    [TestFixture]
    public class LslStringCodePointTests
    {
        private const string Fixture = "sl-unicode-lsl.txt";

        private const string E = "é";
        private const string D = "é";
        private const string G = "\U0001F600";
        private const string C = "你好";
        private const string Zwsp = "​";
        private const string Nbsp = " ";
        private const string Ideographic = "　";

        private Scene world;
        private MockScriptEngine engine;
        private SceneObjectPart sop;
        private LSLSystemAPI api;

        private static ushort FreePort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                return (ushort)((IPEndPoint)listener.LocalEndpoint).Port;
            }
            finally
            {
                listener.Stop();
            }
        }

        [SetUp]
        public void Setup()
        {
            var configSource = new ConfigSource();
            configSource.AddConfig("Phlox");
            world = SceneHelper.CreateFullScene(FreePort(), 1000, 1000);
            engine = new MockScriptEngine(world, configSource);
            sop = SceneUtil.RandomSOP("Root", 1);
            new SceneObjectGroup(sop);
            api = new LSLSystemAPI(engine, sop, 0, UUID.Zero);
        }

        [TearDown]
        public void Teardown()
        {
            SceneHelper.TearDownScene(world);
        }

        /// <summary>The call each fixture line answers: an integer or a string, as the probe returned it. (The probe's arguments are in its source; the same ones are written here.)</summary>
        private static readonly Dictionary<string, Func<LSLSystemAPI, object>> Calls = new Dictionary<string, Func<LSLSystemAPI, object>>
        {
            ["length-e-acute"] = a => a.llStringLength(E),
            ["length-e-combining"] = a => a.llStringLength(D),
            ["length-emoji"] = a => a.llStringLength(G),
            ["length-two-emoji"] = a => a.llStringLength(G + G),
            ["length-cjk"] = a => a.llStringLength(C),
            ["sub-emoji-0-0"] = a => a.llGetSubString(G, 0, 0),
            ["sub-emoji-1-1"] = a => a.llGetSubString(G, 1, 1),
            ["sub-emoji-0-1"] = a => a.llGetSubString(G, 0, 1),
            ["sub-ab-emoji-cd-2-3"] = a => a.llGetSubString("ab" + G + "cd", 2, 3),
            ["delete-emoji-first-unit"] = a => a.llDeleteSubString(G + "x", 0, 0),
            ["insert-inside-emoji"] = a => a.llInsertString(G, 1, "-"),
            ["index-zwsp-in-abc"] = a => a.llSubStringIndex("abc", Zwsp),
            ["index-b-after-zwsp"] = a => a.llSubStringIndex("a" + Zwsp + "bc", "bc"),
            ["index-composed-in-decomposed"] = a => a.llSubStringIndex("x" + D, E),
            ["index-decomposed-in-composed"] = a => a.llSubStringIndex("x" + E, D),
            ["index-emoji"] = a => a.llSubStringIndex("ab" + G + "cd", "cd"),
            ["trim-nbsp"] = a => a.llStringTrim(Nbsp + "x" + Nbsp, 3),
            ["trim-ideographic-space"] = a => a.llStringTrim(Ideographic + "x" + Ideographic, 3),
            ["trim-zwsp"] = a => a.llStringTrim(Zwsp + "x" + Zwsp, 3),
            ["trim-tab-newline"] = a => a.llStringTrim("\t\n x \n\t", 3),
            ["unescape-invalid-byte"] = a => a.llUnescapeURL("%E9"),
            ["unescape-truncated-emoji"] = a => a.llUnescapeURL("%F0%9F%98"),
            ["ord-emoji-length"] = a => a.llStringLength(G),
            ["ord-emoji-0"] = a => a.llOrd(G, 0),
            ["ord-emoji-1"] = a => a.llOrd(G, 1),
            ["ord-emoji-neg1"] = a => a.llOrd(G, -1),
            ["ord-a-emoji-b-1"] = a => a.llOrd("a" + G + "b", 1),
            ["ord-a-emoji-b-2"] = a => a.llOrd("a" + G + "b", 2),
            ["ord-a-emoji-b-3"] = a => a.llOrd("a" + G + "b", 3),
            ["ord-e-acute"] = a => a.llOrd(E, 0),
            ["ord-out-of-range"] = a => a.llOrd("abc", 3) + "," + a.llOrd("abc", -4) + "," + a.llOrd(string.Empty, 0),
            ["char-0-length"] = a => a.llStringLength(a.llChar(0)),
            ["char-97"] = a => a.llChar(97),
            ["char-neg1"] = a => a.llChar(-1),
            ["char-d800"] = a => a.llChar(0xD800),
            ["char-fffe"] = a => a.llChar(0xFFFE),
            ["char-110000"] = a => a.llChar(0x110000),
            ["char-1f600"] = a => a.llChar(0x1F600),
            ["ord-of-d800"] = a => a.llOrd(a.llChar(0xD800), 0),
        };

        public sealed class Line
        {
            public string Id;
            public string Raw;
            public object Expected;
            public int? Length;
            public override string ToString() => Id;
        }

        private static List<Line> Lines()
        {
            List<Line> lines = new List<Line>();
            foreach (string raw in File.ReadAllLines(Path.Combine(SecondLifeResultLines.RepositoryRoot(), "tests", "Fixtures", Fixture), Encoding.UTF8))
            {
                if (raw.Length == 0 || raw[0] == '#')
                    continue;
                string[] pieces = raw.Split(new[] { '|' }, 3);
                Assert.That(pieces[0], Is.AnyOf("U", "G"), raw);
                Line line = new Line { Id = pieces[1], Raw = raw };
                string value = pieces[2];
                int bytesAt = value.IndexOf("] bytes=", StringComparison.Ordinal);
                if (value.StartsWith("[", StringComparison.Ordinal) && bytesAt >= 0)
                {
                    string bytes = value.Substring(bytesAt + "] bytes=".Length);
                    int lengthAt = bytes.IndexOf(" length=", StringComparison.Ordinal);
                    if (lengthAt >= 0)
                    {
                        line.Length = int.Parse(bytes.Substring(lengthAt + " length=".Length));
                        bytes = bytes.Substring(0, lengthAt);
                    }
                    line.Expected = Uri.UnescapeDataString(bytes);
                }
                else
                {
                    line.Expected = value;
                }
                lines.Add(line);
            }
            return lines;
        }

        public static IEnumerable<TestCaseData> Cases()
        {
            foreach (Line line in Lines())
                yield return new TestCaseData(line).SetName("SecondLife " + line.Id);
        }

        [TestCaseSource(nameof(Cases))]
        public void AnswerIsSecondLifes(Line line)
        {
            Assert.That(Calls.ContainsKey(line.Id), Is.True, "no call for " + line.Raw);
            object got = Calls[line.Id](api);
            Assert.That(got is int ? got.ToString() : got, Is.EqualTo(line.Expected), line.Raw);
            if (line.Length.HasValue)
                Assert.That(api.llStringLength((string)got), Is.EqualTo(line.Length.Value), line.Raw + ": the length of the answer");
        }

        [Test]
        public void EveryLineHasACallAndEveryCallALine()
        {
            string[] ids = Lines().Select(l => l.Id).ToArray();
            Assert.That(ids.Except(Calls.Keys), Is.Empty, "lines without a call");
            Assert.That(Calls.Keys.Except(ids), Is.Empty, "calls without a line");
        }

        // What the probes did not ask. Negative indexes and out-of-range indexes keep Halcyon's rule, applied to code points.

        [Test]
        public void ANegativeIndexCountsBackInCodePoints()
        {
            string s = "a" + G + "b" + G + "c";   // five characters, seven UTF-16 units

            Assert.That(api.llStringLength(s), Is.EqualTo(5));
            Assert.That(api.llGetSubString(s, -2, -1), Is.EqualTo(G + "c"));
            Assert.That(api.llGetSubString(s, -4, -3), Is.EqualTo(G + "b"));
            Assert.That(api.llDeleteSubString(s, -2, -1), Is.EqualTo("a" + G + "b"));
            Assert.That(api.llDeleteSubString(s, 0, -4), Is.EqualTo("b" + G + "c"), "start 0, end -4 is characters 0 to 1");
            Assert.That(api.llInsertString(s, -1, "-"), Is.EqualTo("a" + G + "b" + G + "-c"));
            Assert.That(api.llInsertString(s, -5, "-"), Is.EqualTo("-" + s));
            Assert.That(api.llInsertString(s, -6, "-"), Is.EqualTo("-" + s), "before the start: a prefix");
            Assert.That(api.llInsertString(s, 5, "-"), Is.EqualTo(s + "-"), "at or after the end: a suffix");
            Assert.That(api.llInsertString(s, 99, "-"), Is.EqualTo(s + "-"));
        }

        [Test]
        public void AnEndPastTheStringIsClampedAndAnInvertedRangeKeepsTheEnds()
        {
            string s = "a" + G + "b" + G + "c";

            Assert.That(api.llGetSubString(s, 3, 99), Is.EqualTo(G + "c"));
            Assert.That(api.llGetSubString(s, 99, 100), Is.EqualTo(string.Empty));
            // inverted (end < start): the two ends are kept, as the existing rule says
            Assert.That(api.llGetSubString(s, 3, 1), Is.EqualTo("a" + G + G + "c"));
            Assert.That(api.llDeleteSubString(s, 3, 1), Is.EqualTo("b"), "inverted: only what lies between the two indexes is kept");
            Assert.That(api.llDeleteSubString(s, 3, 99), Is.EqualTo("a" + G + "b"));
        }

        [Test]
        public void SearchingFindsACodePointIndexAndNeverStartsInsideACharacter()
        {
            string s = G + G + "x";

            Assert.That(api.llSubStringIndex(s, "x"), Is.EqualTo(2));
            Assert.That(api.llSubStringIndex(s, G), Is.EqualTo(0));
            Assert.That(api.llSubStringIndex(s, G + "x"), Is.EqualTo(1));
            Assert.That(api.llSubStringIndex(s, string.Empty), Is.EqualTo(0));
            Assert.That(api.llSubStringIndex(s, "y"), Is.EqualTo(-1));
            // The index found is an index llGetSubString takes: the text comes out whole.
            Assert.That(api.llGetSubString(s, api.llSubStringIndex(s, "x"), -1), Is.EqualTo("x"));
        }

        [Test]
        public void IwSubStringIndexTakesAndGivesCodePointsLikeLlSubStringIndex()
        {
            // The iw function shares llSubStringIndex's unit: an offset and a result a script can hand to llGetSubString, case sensitive or not.
            string s = G + "ab" + G + "AB";

            Assert.That(api.iwSubStringIndex(s, "ab", 0, 1), Is.EqualTo(1));
            Assert.That(api.iwSubStringIndex(s, "AB", 0, 1), Is.EqualTo(4));
            Assert.That(api.iwSubStringIndex(s, "ab", 2, 0), Is.EqualTo(4), "from character 2, not from unit 2 (which is inside the emoji)");
            Assert.That(api.iwSubStringIndex(s, "ab", 5, 0), Is.EqualTo(-1));
            Assert.That(api.iwSubStringIndex(s, "ab", 6, 0), Is.EqualTo(-1), "an offset at the end finds nothing");
            Assert.That(api.llGetSubString(s, api.iwSubStringIndex(s, "AB", 0, 1), -1), Is.EqualTo("AB"));
            Assert.Throws<ArgumentOutOfRangeException>(() => api.iwSubStringIndex(s, "ab", 7, 0), "an offset past the end throws, as string.IndexOf did");
            Assert.Throws<ArgumentOutOfRangeException>(() => api.iwSubStringIndex(s, "ab", -1, 0));
        }

        [Test]
        public void ANotecardSegmentIsCutInCodePointsAndNeverInsideAnEmoji()
        {
            // iwGetNotecardSegment's offset and length, and llGetNotecardLine's read limit (NotecardLineReadCharsMax), count what llStringLength counts.
            string line = "a" + G + "b" + G + "c";
            UUID id = UUID.Random();
            NotecardCache.Cache(id, Encoding.UTF8.GetBytes("Linden text version 2\n{\nLLEmbeddedItems version 1\n{\ncount 0\n}\nText length "
                + Encoding.UTF8.GetByteCount(line) + "\n" + line + "}\n"));

            Assert.That(NotecardCache.GetLine(id, 0, 0, 3), Is.EqualTo("a" + G + "b"));
            Assert.That(NotecardCache.GetLine(id, 0, 1, 1), Is.EqualTo(G));
            Assert.That(NotecardCache.GetLine(id, 0, 3, 99), Is.EqualTo(G + "c"));
            Assert.That(NotecardCache.GetLine(id, 0, 5, 1), Is.EqualTo(string.Empty), "no more data on the line");
            Assert.That(NotecardCache.GetLine(id, 0, 0, 255), Is.EqualTo(line));
        }

        [Test]
        public void LlStringTrimRemovesAsciiWhiteSpaceAndNothingElse()
        {
            // The probe showed a tab and a newline go and a no-break, an ideographic and a zero-width space stay (the replay). The other ASCII white space is C's isspace set (space, tab, newline, vertical
            // tab, form feed, carriage return): not measured, Halcyon's reading of "ASCII white space". What .NET calls white space outside ASCII, and the ASCII control characters that are not
            // white space, stay.
            const string Ascii = " \t\n\v\f\r";
            Assert.That(api.llStringTrim(Ascii + "x" + Ascii, 3), Is.EqualTo("x"));
            Assert.That(api.llStringTrim(Ascii + "x" + Ascii, 1), Is.EqualTo("x" + Ascii), "head only");
            Assert.That(api.llStringTrim(Ascii + "x" + Ascii, 2), Is.EqualTo(Ascii + "x"), "tail only");
            Assert.That(api.llStringTrim(Ascii + "x" + Ascii, 0), Is.EqualTo(Ascii + "x" + Ascii), "no trim type: unchanged");
            Assert.That(api.llStringTrim(Ascii + "x" + Ascii, 4), Is.EqualTo(Ascii + "x" + Ascii), "an unknown trim type: unchanged");
            Assert.That(api.llStringTrim(Ascii, 3), Is.EqualTo(string.Empty));
            Assert.That(api.llStringTrim(string.Empty, 3), Is.EqualTo(string.Empty));
            Assert.That(api.llStringTrim("a b", 3), Is.EqualTo("a b"), "inside is kept");

            foreach (string kept in new[] { "\u00A0", "\u2003", "\u2028", "\u3000", "\u0085", "\u1680", "\u200B", "\uFEFF", "\u001F", "\0", "\U0001F600" })
                Assert.That(api.llStringTrim(kept + "x" + kept, 3), Is.EqualTo(kept + "x" + kept), "U+" + ((int)kept[0]).ToString("X4"));
        }

        [TestCase("%C3%A9", "\u00E9")]
        [TestCase("%F0%9F%98%80", "\U0001F600")]
        [TestCase("%e9", "?", TestName = "LlUnescapeURL lower-case hex, a bad byte")]
        [TestCase("a%E9b", "a?b", TestName = "LlUnescapeURL a bad byte between letters")]
        [TestCase("%F0%9F%98%80%F0%9F%98", "\U0001F600???", TestName = "LlUnescapeURL a whole emoji then a cut one")]
        [TestCase("%F0%9F%41", "??A", TestName = "LlUnescapeURL a sequence cut short by a letter: one ? for each byte read")]
        [TestCase("%C0%80", "??", TestName = "LlUnescapeURL an overlong NUL: both bytes are bad")]
        [TestCase("%ED%A0%80", "???", TestName = "LlUnescapeURL a surrogate written as three bytes: all three are bad")]
        [TestCase("%FF%FE%41", "??A", TestName = "LlUnescapeURL bytes that are never UTF-8")]
        [TestCase("%80", "?", TestName = "LlUnescapeURL a lone continuation byte")]
        [TestCase("\u00E9%C3%A9", "\u00E9\u00E9", TestName = "LlUnescapeURL literal text is kept as it is")]
        [TestCase("%C3x%A9", "?x?", TestName = "LlUnescapeURL a literal character breaks a sequence: Halcyon's reading, not asked")]
        [TestCase("%zz%4", "%zz%4", TestName = "LlUnescapeURL a percent sign that is not an escape stays")]
        [TestCase("100%", "100%", TestName = "LlUnescapeURL a trailing percent sign stays")]
        [TestCase("a-b+c", "a-b+c", TestName = "LlUnescapeURL a hyphen and a plus sign stay")]
        [TestCase("%41%42", "AB")]
        [TestCase("", "")]
        public void LlUnescapeUrlTurnsEachByteThatIsNotUtf8IntoAQuestionMark(string escaped, string expected)
        {
            // Second Life (the replay above): %E9 gives ?, a cut emoji %F0%9F%98 gives ???. The other cases are the same rule for other bytes: every byte that is not part of a valid UTF-8 sequence is one ?.
            Assert.That(api.llUnescapeURL(escaped), Is.EqualTo(expected));
        }

        [Test]
        public void LlUnescapeUrlOfWhatLlEscapeUrlWroteIsTheTextAndNeverAQuestionMarkForText()
        {
            foreach (UnicodeCorpus.Entry entry in UnicodeCorpus.All)
                Assert.That(api.llUnescapeURL(api.llEscapeURL(entry.Text)), Is.EqualTo(entry.Text), entry.Name);
        }

        [Test]
        public void LlOrdIndexesCodePointsAndReadsALoneSurrogateAsAQuestionMark()
        {
            // Second Life's lines are the replay above. Not asked by the probes: a lone surrogate in a host string is one character whose llOrd is 63 (what the wiki says the surrogate range gives, and what
            // llHash hashes for it); llOrd of the empty string is 0; an index below the start is 0 (as before).
            string s = "a" + G + "\uD83D" + "b";   // four characters

            Assert.That(api.llOrd(s, 1), Is.EqualTo(0x1F600));
            Assert.That(api.llOrd(s, 2), Is.EqualTo(63));
            Assert.That(api.llOrd(s, 3), Is.EqualTo(98));
            Assert.That(api.llOrd(s, -3), Is.EqualTo(0x1F600));
            Assert.That(api.llOrd(s, -5), Is.EqualTo(0));
            Assert.That(api.llOrd(s, int.MinValue), Is.EqualTo(0));
            Assert.That(api.llOrd(s, int.MaxValue), Is.EqualTo(0));
            Assert.That(api.llOrd(string.Empty, 0), Is.EqualTo(0));
        }

        [Test]
        public void LlCharOfAnEmojiIsOneCharacterAndRoundTripsThroughLlOrd()
        {
            foreach (int code in new[] { 0x41, 0xE9, 0x4F60, 0xFFFD, 0x10000, 0x1F600, 0x10FFFF })
            {
                string c = api.llChar(code);
                Assert.That(api.llStringLength(c), Is.EqualTo(1), code.ToString("X"));
                Assert.That(api.llOrd(c, 0), Is.EqualTo(code), code.ToString("X"));
            }
        }

        [Test]
        public void IwChar2IntFollowsLlOrdsIndexAndIsNoLongerAnExceptionBelowTheStart()
        {
            // iwChar2Int shares llOrd's index (code points; brief 80). Below the start it used to throw (an index of -(length + 1) became -1 and was read as a position); it answers 0 as llOrd does.
            string s = "a" + G + "b";

            Assert.That(api.iwChar2Int(s, 0), Is.EqualTo(97));
            Assert.That(api.iwChar2Int(s, 1), Is.EqualTo(0x1F600));
            Assert.That(api.iwChar2Int(s, 2), Is.EqualTo(98));
            Assert.That(api.iwChar2Int(s, 3), Is.EqualTo(0));
            Assert.That(api.iwChar2Int(s, -1), Is.EqualTo(98));
            Assert.That(api.iwChar2Int(s, -2), Is.EqualTo(0x1F600));
            Assert.That(api.iwChar2Int(s, -4), Is.EqualTo(0));
            Assert.That(api.iwChar2Int(string.Empty, 0), Is.EqualTo(0));
        }

        [Test]
        public void ALoneSurrogateInAHostStringIsOneCharacterAndIsNotFoundInsideAPair()
        {
            // A script cannot make a lone surrogate (llUnescapeURL and llChar never give one), a host string may hold one (an old stored value, a name from outside). One rule: it is one code point,
            // as Halcyon.Framework.TextLimits.CodePointCount counts it, cut and indexed like any character, and a search never starts or ends in the middle of a pair.
            string s = "a\uD83Db\uDE00c";

            Assert.That(api.llStringLength(s), Is.EqualTo(5));
            Assert.That(api.llGetSubString(s, 1, 1), Is.EqualTo("\uD83D"));
            Assert.That(api.llGetSubString(s, 2, 3), Is.EqualTo("b\uDE00"));
            Assert.That(api.llDeleteSubString(s, 1, 3), Is.EqualTo("ac"));
            Assert.That(api.llInsertString(s, 2, "-"), Is.EqualTo("a\uD83D-b\uDE00c"));
            Assert.That(api.llSubStringIndex(s, "\uDE00"), Is.EqualTo(3));

            string pair = "a" + G + "b";
            Assert.That(api.llSubStringIndex(pair, "\uDE00"), Is.EqualTo(-1), "the second half of a pair is not found in the pair");
            Assert.That(api.llSubStringIndex(pair, "\uD83D"), Is.EqualTo(-1), "nor is the first half");
            Assert.That(api.llStringLength(pair), Is.EqualTo(3));
        }

        [Test]
        public void ACutOfAnyStringNeverLeavesHalfAPair()
        {
            foreach (UnicodeCorpus.Entry entry in UnicodeCorpus.All)
            {
                int length = api.llStringLength(entry.Text);
                for (int i = 0; i < length; i++)
                {
                    string head = api.llGetSubString(entry.Text, 0, i);
                    string tail = i + 1 < length ? api.llGetSubString(entry.Text, i + 1, -1) : string.Empty;   // (length, -1) is an inverted range: the whole string
                    Assert.That(head + tail, Is.EqualTo(entry.Text), entry.Name + " cut after character " + i);
                    Assert.That(api.llStringLength(head), Is.EqualTo(i + 1), entry.Name);
                    Assert.That(HasOnlyPairs(head) && HasOnlyPairs(tail), Is.True, entry.Name + ": no half of a pair");
                    Assert.That(api.llDeleteSubString(entry.Text, 0, i), i + 1 < length ? Is.EqualTo(tail) : Is.EqualTo(string.Empty), entry.Name);
                    Assert.That(api.llInsertString(head, i + 1, tail), Is.EqualTo(entry.Text), entry.Name);
                }
            }
        }

        private static bool HasOnlyPairs(string text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                    i++;
                else if (char.IsSurrogate(text[i]))
                    return false;
            }
            return true;
        }
    }
}
