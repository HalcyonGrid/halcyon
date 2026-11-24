using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using Halcyon.Configuration;
using Halcyon.Phlox.Types;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Scripting.Shared.ScriptBase;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The LSL JSON functions against what Second Life answers (ADR scripting/0001, amended 2026-11-23: forgiving of input, strict
    /// in output). Fixtures/lsl-json-secondlife.txt holds the cases on which Halcyon answers as Second Life measured on the beta grid;
    /// Fixtures/lsl-json-on-purpose.txt the cases on which it does not, each with the reason; docs/lsl-json.md explains the reasons.
    /// </summary>
    [TestFixture]
    public class LslJsonSecondLifeTests
    {
        private LSLSystemAPI api;
        private Scene world;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            var configSource = new ConfigSource();
            configSource.AddConfig("Phlox");
            world = SceneHelper.CreateScene(9004, 1000, 1000);
            api = new LSLSystemAPI(new MockScriptEngine(world, configSource), null, 0, UUID.Zero);
        }

        [OneTimeTearDown]
        public void OneTimeTearDown()
        {
            SceneHelper.TearDownScene(world);
        }

        private static readonly HashSet<string> Reasons = new HashSet<string>
        {
            "escape-bug", "half-surrogate", "bad-escape", "not-json", "set-unreadable-document", "unreadable-bracketed-element",
            "strict-output", "single-quote-text", "nan-and-infinity", "invalid-constant-in-list", "repeated-key", "control-characters",
            "literal-text-stays-string", "key-order", "empty-key-document",
        };

        private const string SecondLifeNote = "  # Second Life: ";

        private static string Short(string line)
        {
            return line.Length > 130 ? line.Substring(0, 130) + "..." : line;
        }

        public static IEnumerable<TestCaseData> SameAsSecondLife()
        {
            foreach (KeyValuePair<int, string> line in LslJsonNotation.FixtureLines("lsl-json-secondlife.txt"))
            {
                string text = line.Value;
                int space = text.IndexOf(' ');
                yield return new TestCaseData(text.Substring(space + 1)).SetName("same as Second Life: " + text.Substring(0, space) + " " + Short(text.Substring(space + 1)));
            }
        }

        public static IEnumerable<TestCaseData> DifferentOnPurpose()
        {
            foreach (KeyValuePair<int, string> line in LslJsonNotation.FixtureLines("lsl-json-on-purpose.txt"))
            {
                string text = line.Value;
                int first = text.IndexOf(' ');
                int second = text.IndexOf(' ', first + 1);
                string id = text.Substring(0, first);
                string reason = text.Substring(first + 1, second - first - 1);
                yield return new TestCaseData(reason, text.Substring(second + 1))
                    .SetName("different on purpose (" + reason + "): " + id + " " + Short(text.Substring(second + 1)));
            }
        }

        [TestCaseSource(nameof(SameAsSecondLife))]
        public void AnswersAsSecondLifeDid(string line)
        {
            int arrow = LslJsonNotation.FindArrow(line);
            string expected = line.Substring(arrow + 4);
            Assert.That(LslJsonNotation.Run(api, line.Substring(0, arrow), sixDecimals: true), Is.EqualTo(expected), line);
        }

        [TestCaseSource(nameof(DifferentOnPurpose))]
        public void AnswersDifferentlyFromSecondLifeOnPurpose(string reason, string line)
        {
            Assert.That(Reasons, Does.Contain(reason), "an unknown reason");
            int arrow = LslJsonNotation.FindArrow(line);
            string rest = line.Substring(arrow + 4);
            int note = rest.IndexOf(SecondLifeNote, StringComparison.Ordinal);
            Assert.That(note, Is.GreaterThan(0), "the Second Life answer is missing");
            string halcyon = rest.Substring(0, note);
            string secondLife = rest.Substring(note + SecondLifeNote.Length);
            string answer = LslJsonNotation.Run(api, line.Substring(0, arrow), sixDecimals: true);
            Assert.That(answer, Is.EqualTo(halcyon), reason + ": " + line);
            Assert.That(answer, Is.Not.EqualTo(secondLife), "this is on the list of differences but answers as Second Life does: " + line);
        }

        // The constants are what Second Life gives (U+FDD0 to U+FDD8; JSON_APPEND is -1).
        [Test]
        public void TheConstantsAreSecondLifes()
        {
            Assert.That(ScriptBaseClass.JSON_INVALID, Is.EqualTo("\ufdd0"));
            Assert.That(ScriptBaseClass.JSON_OBJECT, Is.EqualTo("\ufdd1"));
            Assert.That(ScriptBaseClass.JSON_ARRAY, Is.EqualTo("\ufdd2"));
            Assert.That(ScriptBaseClass.JSON_NUMBER, Is.EqualTo("\ufdd3"));
            Assert.That(ScriptBaseClass.JSON_STRING, Is.EqualTo("\ufdd4"));
            Assert.That(ScriptBaseClass.JSON_NULL, Is.EqualTo("\ufdd5"));
            Assert.That(ScriptBaseClass.JSON_TRUE, Is.EqualTo("\ufdd6"));
            Assert.That(ScriptBaseClass.JSON_FALSE, Is.EqualTo("\ufdd7"));
            Assert.That(ScriptBaseClass.JSON_DELETE, Is.EqualTo("\ufdd8"));
            Assert.That(ScriptBaseClass.JSON_APPEND, Is.EqualTo(-1));
        }

        // Every case where a text that is not strict JSON has been accepted is still written back as strict JSON, whatever the input was:
        // llList2Json, llJsonSetValue, and llJsonGetValue of a container.
        [Test]
        public void EverythingWrittenIsWellFormedJson()
        {
            var checkedCount = 0;
            foreach (string fixture in new[] { "lsl-json-secondlife.txt", "lsl-json-on-purpose.txt", "lsl-json.txt", "lsl-json-differences.txt" })
            {
                foreach (KeyValuePair<int, string> fixtureLine in LslJsonNotation.FixtureLines(fixture))
                {
                    string line = fixtureLine.Value;
                    if (fixture == "lsl-json-secondlife.txt")
                        line = line.Substring(line.IndexOf(' ') + 1); // the case id
                    else if (fixture == "lsl-json-on-purpose.txt")
                        line = line.Substring(line.IndexOf(' ', line.IndexOf(' ') + 1) + 1); // the case id and the reason
                    string call = line.Substring(0, LslJsonNotation.FindArrow(line));
                    string kind = call.Substring(0, call.IndexOf(' '));
                    if (kind != "L2J" && kind != "SET" && kind != "GET")
                        continue;

                    string result = LslJsonNotation.Run(api, call);
                    string text = Unquote(result);
                    if (text == ScriptBaseClass.JSON_INVALID || text == ScriptBaseClass.JSON_DELETE)
                        continue;
                    if (kind == "GET")
                    {
                        // only the text of a container is JSON
                        int i = call.IndexOf(' ') + 1;
                        string json = LslJsonNotation.ReadQuoted(call, ref i);
                        LSLList spec = new LSLList(LslJsonNotation.ReadSpec(call, ref i));
                        string type = api.llJsonValueType(json, spec);
                        if (type != ScriptBaseClass.JSON_ARRAY && type != ScriptBaseClass.JSON_OBJECT)
                            continue;
                    }

                    var options = new JsonDocumentOptions { MaxDepth = 2000 };
                    try
                    {
                        using JsonDocument document = JsonDocument.Parse(text, options);
                    }
                    catch (JsonException e)
                    {
                        Assert.Fail("not well-formed JSON: " + e.Message + " in the answer of " + fixture + ": " + call + " => " + result);
                    }
                    checkedCount++;
                }
            }
            Assert.That(checkedCount, Is.GreaterThan(800));
        }

        private static string Unquote(string quoted)
        {
            int i = 0;
            return LslJsonNotation.ReadQuoted(quoted, ref i);
        }

        // The float text of a list is the float's exact value, rounded half to even, as LSL prints one.
        [TestCase(0.0f, "0.000000")]
        [TestCase(-0.0f, "-0.000000")]
        [TestCase(1.0f, "1.000000")]
        [TestCase(-1.5f, "-1.500000")]
        [TestCase(0.1f, "0.100000")]
        [TestCase(123456.789f, "123456.789062")] // exactly 123456.7890625: a tie, to the even digit
        [TestCase(1e-7f, "0.000000")]
        [TestCase(1e20f, "100000002004087734272.000000")]
        [TestCase(3.4028235e38f, "340282346638528859811704183484516925440.000000")]
        [TestCase(1e-45f, "0.000000")]
        public void SixDecimalsIsTheExactValueRoundedHalfToEven(float value, string expected)
        {
            Assert.That(LslJson.SixDecimals(value), Is.EqualTo(expected));
        }

        [Test]
        public void ANumberReadForgivinglyIsWrittenAsStrictJson()
        {
            // .5, 5. and 1.e5 are read (Second Life reads them) and written back as numbers JSON allows
            Assert.That(api.llJsonGetValue("[.5,5.,1.e5,-.25]", new LSLList()), Is.EqualTo("[0.5,5.0,1.0e5,-0.25]"));
            Assert.That(api.llList2Json(ScriptBaseClass.JSON_ARRAY, new LSLList(new object[] { "[.5]" })), Is.EqualTo("[[0.5]]"));
            Assert.That(api.llJsonSetValue("{}", new LSLList(new object[] { "a" }), ".5"), Is.EqualTo("{\"a\":0.5}"));
            // a number that is JSON keeps the text it was written with, whatever its size
            Assert.That(api.llJsonGetValue("[1e5,-0,9223372036854775808,0.30000000000000004]", new LSLList()), Is.EqualTo("[1e5,-0,9223372036854775808,0.30000000000000004]"));
            Assert.That(api.llJsonGetValue("[1e5,-0]", new LSLList(new object[] { 1 })), Is.EqualTo("-0"));
        }

        // An integer beyond 32 bits is read, not refused: llJson2List gives the nearest LSL integer and the text stays as it was.
        [Test]
        public void AnIntegerBeyondThirtyTwoBitsIsClampedForTheListAndKeptInTheText()
        {
            Assert.That(api.llJson2List("[2147483648,-2147483649,99999999999999999999999]").Data, Is.EqualTo(new object[] { int.MaxValue, int.MinValue, int.MaxValue }));
            Assert.That(api.llJsonGetValue("{\"a\":99999999999999999999999}", new LSLList(new object[] { "a" })), Is.EqualTo("99999999999999999999999"));
            Assert.That(api.llJsonValueType("99999999999999999999999", new LSLList()), Is.EqualTo(ScriptBaseClass.JSON_NUMBER));
        }

        // A single-quoted string, a raw control character in a string and VT or FF as white space are read.
        [Test]
        public void TheReaderIsForgivingWhereTheReadingIsClear()
        {
            Assert.That(api.llJson2List("{'a':'b'}").Data, Is.EqualTo(new object[] { "a", "b" }));
            Assert.That(api.llJson2List("['it\\'s']").Data, Is.EqualTo(new object[] { "it's" }));
            Assert.That(api.llJson2List("[\"a\nb\tc\u0001d\"]").Data, Is.EqualTo(new object[] { "a\nb\tc\u0001d" }));
            Assert.That(api.llJson2List("\v[1,\f2]").Data, Is.EqualTo(new object[] { 1, 2 }));
            Assert.That(api.llJsonValueType("{'a':1}", new LSLList()), Is.EqualTo(ScriptBaseClass.JSON_OBJECT));
            // ... and written back strictly
            Assert.That(api.llJsonGetValue("['a\nb']", new LSLList(new object[] { 0 })), Is.EqualTo("a\nb"));
            Assert.That(api.llJsonGetValue("['a\nb',1]", new LSLList()), Is.EqualTo("[\"a\\nb\",1]"));
        }

        // What Second Life gets wrong stays wrong there: a \u escape is decoded, and half a character is refused (ADR scripting/0001).
        [Test]
        public void AUnicodeEscapeIsDecodedNotLeftAsText()
        {
            Assert.That(api.llJson2List("[\"\\u00e9\\ud83d\\ude00\"]").Data, Is.EqualTo(new object[] { "\u00e9\ud83d\ude00" }));
            Assert.That(api.llJsonGetValue("\"\\u00e9\"", new LSLList()), Is.EqualTo("\u00e9"));
            Assert.That(api.llJsonGetValue("[\"\\ud83d\"]", new LSLList()), Is.EqualTo(ScriptBaseClass.JSON_INVALID));
        }

        // llJsonSetValue on a document of the wrong kind repairs it as Second Life does: the wrong-kind node is replaced.
        [Test]
        public void SettingInADocumentOfTheWrongKindReplacesTheWrongNode()
        {
            Assert.That(api.llJsonSetValue("[1,2]", new LSLList(new object[] { "a" }), "x"), Is.EqualTo("{\"a\":\"x\"}"));
            Assert.That(api.llJsonSetValue("{\"a\":1}", new LSLList(new object[] { 0 }), "x"), Is.EqualTo("[\"x\"]"));
            Assert.That(api.llJsonSetValue("5", new LSLList(new object[] { "a", 0 }), "x"), Is.EqualTo("{\"a\":[\"x\"]}"));
            Assert.That(api.llJsonSetValue("{\"a\":1}", new LSLList(new object[] { "a", "b" }), "x"), Is.EqualTo("{\"a\":{\"b\":\"x\"}}"));
            Assert.That(api.llJsonSetValue("[0,[1]]", new LSLList(new object[] { 1, "k" }), "x"), Is.EqualTo("[0,{\"k\":\"x\"}]"));
            // text that cannot be read at all is not repaired: nothing of it is thrown away
            Assert.That(api.llJsonSetValue("[1]]", new LSLList(new object[] { "a" }), "x"), Is.EqualTo(ScriptBaseClass.JSON_INVALID));
        }

        // A document is rewritten by llJsonSetValue, so a repeated key is written once (first place, last value), where llJson2List lists both.
        [Test]
        public void ARepeatedKeyIsWrittenOnceByASetAndListedTwiceByJson2List()
        {
            Assert.That(api.llJsonSetValue("{\"a\":1,\"b\":2,\"a\":3}", new LSLList(new object[] { "c" }), "4"), Is.EqualTo("{\"a\":3,\"b\":2,\"c\":4}"));
            Assert.That(api.llJson2List("{\"a\":1,\"b\":2,\"a\":3}").Data, Is.EqualTo(new object[] { "a", 1, "b", 2, "a", 3 }));
            Assert.That(api.llJsonGetValue("{\"a\":1,\"a\":2}", new LSLList(new object[] { "a" })), Is.EqualTo("2"));
        }

        // A string of digits reads an array's element by position.
        [Test]
        public void ADigitStringIndexesAnArray()
        {
            Assert.That(api.llJsonGetValue("[10,[20,30]]", new LSLList(new object[] { "1", "0" })), Is.EqualTo("20"));
            Assert.That(api.llJsonGetValue("[10,20]", new LSLList(new object[] { "01x" })), Is.EqualTo(ScriptBaseClass.JSON_INVALID));
            Assert.That(api.llJsonGetValue("{\"1\":5}", new LSLList(new object[] { 1 })), Is.EqualTo(ScriptBaseClass.JSON_INVALID));
        }
    }
}
