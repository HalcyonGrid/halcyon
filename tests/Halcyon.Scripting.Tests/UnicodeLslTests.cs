using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Phlox.Types;
using Halcyon.Region.Tests;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Scripting.Shared;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

using LSL_List = Halcyon.Phlox.Types.LSLList;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The round-trip corpus (handoff brief 62, <c>docs/unicode.md</c>) through the LSL functions that carry or compare text. What a function returns for a character outside the Basic Multilingual
    /// Plane is the .NET string's, two UTF-16 units (<c>llStringLength</c>), and is a <b>characterisation</b> here, not a claim about Second Life: the check request <c>62-unicode-lsl</c> asks what
    /// Second Life answers. What is asserted as right is what no reading of Second Life could change: text that goes in comes out, a comparison does not depend on the server's culture, and
    /// a limit does not cut a character in half.
    /// </summary>
    [TestFixture]
    public class UnicodeLslTests
    {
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

        private sealed class CompileErrors : Halcyon.Phlox.Types.ILSLListener
        {
            public readonly System.Collections.Generic.List<string> Messages = new System.Collections.Generic.List<string>();
            public void Info(string message) { Messages.Add(message); }
            public void Error(string message) { Messages.Add(message); }
            public bool HasErrors() { return Messages.Count > 0; }
            public void CompilationFinished() { }
        }

        private static CompileErrors Compile(string source, out bool compiled)
        {
            CompileErrors errors = new CompileErrors();
            compiled = new Halcyon.Phlox.Glue.CompilerFrontend(errors).Compile(source) != null;
            return errors;
        }

        [Test]
        public void AScriptWithNonAsciiTextInALiteralAndACommentCompiles()
        {
            foreach (UnicodeCorpus.Entry entry in UnicodeCorpus.All)
            {
                CompileErrors errors = Compile("default { state_entry() { llSay(0, \"" + entry.Text + "\"); } } // " + entry.Text, out bool compiled);
                Assert.That(compiled, Is.True, entry.Name + ": " + string.Join(" | ", errors.Messages));
            }
        }

        [Test]
        public void ACompileErrorNamesAnAccentedLetterOutsideAStringAsItIs()
        {
            CompileErrors errors = Compile("default { state_entry() { llSay(0, caf\u00e9); } }", out bool compiled);

            Assert.That(compiled, Is.False);
            Assert.That(string.Join(" | ", errors.Messages), Does.Contain("'\u00e9'"), "the message says which character");
        }

        [TestCase("default { state_entry() { integer \U0001F600 = 1; } }")]
        [TestCase("default { state_entry() { llSay(0, \"x\" \U0001F600); } }")]
        public void ACompileErrorNamesACharacterOutsideTheBasicPlaneAsItIsAndNotAsAnExceptionText(string source)
        {
            // The lexer sees UTF-16 units: the first half of the pair used to be turned into a character as if it were a whole one, and the error was the .NET exception's text about a UTF-32 value.
            CompileErrors errors = Compile(source, out bool compiled);

            Assert.That(compiled, Is.False);
            string text = string.Join(" | ", errors.Messages);
            Assert.That(text, Does.Not.Contain("UTF32").And.Not.Contain("utf32"), text);
            Assert.That(text, Does.Contain("\U0001F600"), "the message names the emoji");
        }

        [TestCaseSource(typeof(UnicodeCorpus), nameof(UnicodeCorpus.Rows))]
        public void Base64OfTheTextAndBackIsTheText(string name, string text)
        {
            Assert.That(api.llBase64ToString(api.llStringToBase64(text)), Is.EqualTo(text), name);
        }

        [TestCaseSource(typeof(UnicodeCorpus), nameof(UnicodeCorpus.Rows))]
        public void EscapingAUrlAndUnescapingItIsTheText(string name, string text)
        {
            string escaped = api.llEscapeURL(text);
            Assert.That(escaped, Does.Match("^[A-Za-z0-9%._~]*$"), name + ": nothing outside the unreserved characters is left, and a hyphen is %2D");
            Assert.That(api.llUnescapeURL(escaped), Is.EqualTo(text), name);
        }

        [Test]
        public void AHyphenIsEscapedAsPercent2DAndUnescapedBack()
        {
            // Second Life (beta grid, 63-lsl-gap cases replace-dot, replace-caret, replace-emoji and invdesc-note, which show their text through llEscapeURL): "a-b-c" is "a%2Db%2Dc".
            Assert.That(api.llEscapeURL("a-b-c"), Is.EqualTo("a%2Db%2Dc"));
            Assert.That(api.llEscapeURL("gap-desc"), Is.EqualTo("gap%2Ddesc"));
            Assert.That(api.llEscapeURL("-"), Is.EqualTo("%2D"));
            Assert.That(api.llUnescapeURL("a%2Db%2Dc"), Is.EqualTo("a-b-c"));
            Assert.That(api.llUnescapeURL("a-b"), Is.EqualTo("a-b"), "a hyphen that is not escaped is read as it is");
            Assert.That(api.llUnescapeURL(api.llEscapeURL("x-\U0001F600-y")), Is.EqualTo("x-\U0001F600-y"));
        }

        [Test]
        public void AnEscapedEmojiIsTheFourBytesOfItsUtf8()
        {
            Assert.That(api.llEscapeURL("\U0001F600"), Is.EqualTo("%F0%9F%98%80"));
            Assert.That(api.llUnescapeURL("%F0%9F%98%80"), Is.EqualTo("\U0001F600"));
        }

        [TestCaseSource(typeof(UnicodeCorpus), nameof(UnicodeCorpus.Rows))]
        public void AJsonStringHoldsTheTextAndGivesItBack(string name, string text)
        {
            string json = api.llJsonSetValue("{}", new LSL_List(new object[] { "k" }), text);
            Assert.That(api.llJsonGetValue(json, new LSL_List(new object[] { "k" })), Is.EqualTo(text), name);

            string asList = api.llList2Json(Halcyon.Scripting.Shared.ScriptBase.ScriptBaseClass.JSON_ARRAY, new LSL_List(new object[] { text, "x" }));
            Assert.That(api.llJson2List(asList).GetLSLStringItem(0), Is.EqualTo(text), name + " through a list");
        }

        [TestCaseSource(typeof(UnicodeCorpus), nameof(UnicodeCorpus.Rows))]
        public void ASubstringIndexIsAnOrdinalSearchOfTheUtf16Units(string name, string text)
        {
            // The index is in the same units llStringLength counts, whatever the text holds, so llGetSubString with it gives the pattern back.
            string haystack = "x" + text + "yz";
            int at = api.llSubStringIndex(haystack, text);
            Assert.That(at, Is.EqualTo(1), name);
            Assert.That(api.llGetSubString(haystack, at, at + api.llStringLength(text) - 1), Is.EqualTo(text), name);
            Assert.That(api.llSubStringIndex(haystack, "yz"), Is.EqualTo(haystack.Length - 2), name);
        }

        [Test]
        public void ASubstringSearchDoesNotIgnoreZeroWidthCharactersOrEquateSpellings()
        {
            // A culture-sensitive search treats a zero-width character as nothing and a precomposed letter as its decomposed spelling: the index it finds is then not an index into the string.
            Assert.That(api.llSubStringIndex("abc", "\u200B"), Is.EqualTo(-1), "a zero-width space is not in 'abc'");
            Assert.That(api.llSubStringIndex("a\u200Bbc", "bc"), Is.EqualTo(2));
            Assert.That(api.llSubStringIndex("Cafe\u0301 Caf\u00E9", "Caf\u00E9"), Is.EqualTo(6), "the composed spelling is not the decomposed one");
            Assert.That(api.llSubStringIndex("\u00E9", "e\u0301"), Is.EqualTo(-1));
        }

        [Test]
        public void IwMatchStringComparesByCodeUnitNotByTheServersCulture()
        {
            // include, head and tail were culture-sensitive: a zero-width character is nothing to ICU (every string "starts with", "ends with" and "includes" it) and a precomposed letter equals its decomposed spelling
            foreach (int matchType in new[] { -2, 0, 1 })
            {
                Assert.That(api.iwMatchString("abc", "\u200B", matchType), Is.EqualTo(0), "match type " + matchType + ": a zero-width space is not in 'abc'");
                Assert.That(api.iwMatchString("é", "é", matchType), Is.EqualTo(0), "match type " + matchType + ": the composed spelling is not the decomposed one");
            }

            Assert.That(api.iwMatchString("a\u200Bbc", "bc", 1), Is.EqualTo(1));
            Assert.That(api.iwMatchString("a\u200Bbc", "a\u200Bb", 0), Is.EqualTo(1));
            Assert.That(api.iwMatchString("a\u200Bbc", "a\u200Bb", -2), Is.EqualTo(1));
            Assert.That(api.iwMatchString("a\u200Bbc", "abc", -2), Is.EqualTo(0), "the search does not skip the zero-width space");
        }

        [Test]
        public void IwParseString2ListSplitsAtTheDelimiterAsTypedNotAsTheServersCultureReadsIt()
        {
            LSL_List none = new LSL_List();
            LSL_List split = api.iwParseString2List("abc", new LSL_List(new object[] { "\u200B" }), none, none);
            Assert.That(Enumerable.Range(0, split.Length).Select(i => split.GetLSLStringItem(i)).ToArray(), Is.EqualTo(new[] { "abc" }), "a zero-width space is not in 'abc'");

            split = api.iwParseString2List("aéb", new LSL_List(new object[] { "é" }), none, none);
            Assert.That(Enumerable.Range(0, split.Length).Select(i => split.GetLSLStringItem(i)).ToArray(), Is.EqualTo(new[] { "aéb" }), "the decomposed spelling is not the composed one");
        }

        [Test]
        public void IwParseString2ListCapitalizeAndItsOptionNamesDoNotDependOnTheServersCulture()
        {
            CultureInfo before = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("tr-TR");
                LSL_List none = new LSL_List();
                LSL_List comma = new LSL_List(new object[] { "," });

                // an option name in capitals: under tr-TR the I of CAPITALIZE became a dotless i and the option was ignored
                LSL_List upper = api.iwParseString2List("title i,item", comma, none, new LSL_List(new object[] { "CAPITALIZE", 1 }));
                Assert.That(Enumerable.Range(0, upper.Length).Select(i => upper.GetLSLStringItem(i)).ToArray(), Is.EqualTo(new[] { "TITLE I", "ITEM" }), "an i is an I");

                LSL_List lower = api.iwParseString2List("TITLE I,ITEM", comma, none, new LSL_List(new object[] { "capitalize", 2 }));
                Assert.That(Enumerable.Range(0, lower.Length).Select(i => lower.GetLSLStringItem(i)).ToArray(), Is.EqualTo(new[] { "title i", "item" }), "an I is an i");
            }
            finally
            {
                CultureInfo.CurrentCulture = before;
            }
        }

        [Test]
        public void AByteOrderMarkIsStrippedByItsCharactersNotByWhatTheServersCultureIgnores()
        {
            // The UTF-16 and UTF-32 marks read as Latin-1 text are U+00FF U+00FE (and NULs): a culture-sensitive StartsWith ignores the NULs, so a string that begins with just the two letters lost four characters instead of two
            LSL_List key = new LSL_List(new object[] { "k" });
            Assert.That(api.llJsonGetValue("ÿþ{\"k\":\"v\"}", key), Is.EqualTo("v"), "two characters, not four");
            Assert.That(api.llJsonGetValue("þÿ{\"k\":\"v\"}", key), Is.EqualTo("v"));
            Assert.That(api.llJsonGetValue("ï»¿{\"k\":\"v\"}", key), Is.EqualTo("v"));
            Assert.That(api.llJsonGetValue("ÿþ\0\0{\"k\":\"v\"}", key), Is.EqualTo("v"), "the four-character mark is still four");
        }

        [Test]
        public void TheCaseOfALetterDoesNotDependOnTheServersCulture()
        {
            CultureInfo before = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("tr-TR");
                Assert.That(api.llToLower("TITLE I"), Is.EqualTo("title i"), "an upper case I is an ASCII i in every culture");
                Assert.That(api.llToUpper("title i"), Is.EqualTo("TITLE I"), "and an i is an I");
            }
            finally
            {
                CultureInfo.CurrentCulture = before;
            }
        }

        [TestCaseSource(typeof(UnicodeCorpus), nameof(UnicodeCorpus.Rows))]
        public void TheCaseFunctionsKeepTheLengthAndTheCharactersThatHaveNoCase(string name, string text)
        {
            // Characterisation (what Second Life does with non-ASCII letters is in the check request): a simple case mapping, so the length does not change and no character is lost.
            Assert.That(api.llToUpper(text).Length, Is.EqualTo(text.Length), name);
            Assert.That(api.llToLower(text).Length, Is.EqualTo(text.Length), name);
            Assert.That(api.llToLower("\u4F60\u597D \U0001F600"), Is.EqualTo("\u4F60\u597D \U0001F600"), "text with no case is untouched");
        }

        // The limit of an object's name and description is in code points (brief 70, decision 3). Second Life's is in UTF-8 bytes: its answers to the four cases below, measured on the beta grid
        // (check 62), are 31 accented letters, 15 emoji, 63 plain letters and 63 accented letters (126 bytes); Halcyon's differ on purpose (docs/unicode.md, "Where Halcyon differs on purpose").

        [Test]
        public void AnObjectNameOfSeventyAccentedLettersIsCutToSixtyThreeCodePoints()   // name-70-e-acute-length: Second Life 31
        {
            api.llSetObjectName(new string('\u00E9', 70));

            Assert.That(sop.Name, Is.EqualTo(new string('\u00E9', 63)));
        }

        [Test]
        public void AnObjectNameOfFortyEmojiIsKeptWhole()   // name-40-emoji-length: Second Life 15 (60 bytes)
        {
            string forty = string.Concat(Enumerable.Repeat("\U0001F600", 40));

            api.llSetObjectName(forty);

            Assert.That(sop.Name, Is.EqualTo(forty));
        }

        [Test]
        public void AnObjectNameOfSeventyPlainLettersIsCutToSixtyThree()   // name-70-a-length: Second Life 63
        {
            api.llSetObjectName(new string('a', 70));

            Assert.That(sop.Name, Is.EqualTo(new string('a', 63)));
        }

        [Test]
        public void AnObjectDescriptionOfTwoHundredAccentedLettersIsCutToOneHundredTwentySevenCodePoints()   // desc-200-e-acute-length: Second Life 63 (126 bytes)
        {
            api.llSetObjectDesc(new string('\u00E9', 200));

            Assert.That(sop.Description, Is.EqualTo(new string('\u00E9', 127)));
        }

        [Test]
        public void AnObjectNameCutAtItsLimitKeepsAnEmojiWholeOrDropsIt()
        {
            // 62 letters, an emoji (the 63rd code point: kept whole), then more.
            api.llSetObjectName(new string('a', 62) + "\U0001F600" + "tail");

            Assert.That(sop.Name, Is.EqualTo(new string('a', 62) + "\U0001F600"));

            // 63 letters, then an emoji: the emoji is the 64th and goes whole, not as half a pair.
            api.llSetObjectName(new string('a', 63) + "\U0001F600");

            Assert.That(sop.Name, Is.EqualTo(new string('a', 63)));
            Assert.That(sop.Name.All(c => !char.IsSurrogate(c)), Is.True, "no half of a pair");
        }

        [Test]
        public void AnObjectDescriptionCutAtItsLimitKeepsAnEmojiWholeOrDropsIt()
        {
            api.llSetObjectDesc(new string('a', 126) + "\U0001F600" + "tail");

            Assert.That(sop.Description, Is.EqualTo(new string('a', 126) + "\U0001F600"));

            api.llSetObjectDesc(new string('a', 127) + "\U0001F600");

            Assert.That(sop.Description, Is.EqualTo(new string('a', 127)));
        }

        [TestCaseSource(typeof(UnicodeCorpus), nameof(UnicodeCorpus.Rows))]
        public void AnObjectNameIsKeptAsItWasSentWhenItFits(string name, string text)
        {
            api.llSetObjectName(text);
            Assert.That(sop.Name, Is.EqualTo(text), name);
        }

        [Test]
        public void SaidTextCutAtTheChatLimitKeepsAnEmojiWholeOrDropsIt()
        {
            RecordingWorldComm comm = new RecordingWorldComm();
            world.RegisterModuleInterface<Halcyon.Region.Framework.Interfaces.IWorldComm>(comm);

            // 1022 letters, then an emoji whose two halves straddle the limit of 1023.
            LSLSystemAPI.ChatFromObject(0, new string('a', 1022) + "\U0001F600", ChatTypeEnum.Say, world, sop, UUID.Zero);

            string heard = comm.Heard;
            Assert.That(heard, Is.Not.Null);
            Assert.That(heard.All(c => !char.IsSurrogate(c)), Is.True, "no half of a pair");
            Assert.That(heard, Is.EqualTo(new string('a', 1022)));
        }

        private sealed class RecordingWorldComm : Halcyon.Region.Framework.Interfaces.IWorldComm
        {
            public string Heard;

            public void SetWorkArrivedDelegate(Halcyon.Region.Framework.Interfaces.WorkArrivedDelegate workArrived) { }
            public int Listen(uint LocalID, UUID itemID, UUID hostID, int channel, string name, UUID id, string msg) { return 0; }
            public void DeliverMessage(ChatTypeEnum type, int channel, string name, UUID id, string msg, UUID DestID) { Heard = msg; }
            public bool HasMessages() { return false; }
            public Halcyon.Region.Framework.Interfaces.IWorldCommListenerInfo GetNextMessage() { return null; }
            public void ListenControl(UUID itemID, int handle, int active) { }
            public void ListenRemove(UUID itemID, int handle) { }
            public void DeleteListener(UUID itemID) { }
            public object[] GetSerializationData(UUID itemID) { return null; }
            public void CreateFromData(uint localID, UUID itemID, UUID hostID, object[] data) { }
            public bool UUIDIsPrim(UUID id) { return false; }
        }

        [TestCaseSource(typeof(UnicodeCorpus), nameof(UnicodeCorpus.Rows))]
        public void SortingAListOfTheCorpusIsByCodeUnitAndNeverThrows(string name, string text)
        {
            LSL_List list = new LSL_List(new object[] { text, "b", "A", "a", "\u00E9", "\U0001F600" });
            LSL_List sorted = api.llListSort(list, 1, 1);

            string[] expected = new[] { text, "b", "A", "a", "\u00E9", "\U0001F600" }.OrderBy(s => s, StringComparer.Ordinal).ToArray();
            Assert.That(Enumerable.Range(0, sorted.Length).Select(i => sorted.GetLSLStringItem(i)).ToArray(), Is.EqualTo(expected), name);
        }

        [Test]
        public void TheLengthOfAnEmojiIsTwoUtf16UnitsAsTheStringHoldsThem()
        {
            // Characterisation, not a claim about Second Life (the check request 62-unicode-lsl asks): the unit llStringLength, llGetSubString and llDeleteSubString share.
            Assert.That(api.llStringLength("\U0001F600"), Is.EqualTo(2));
            Assert.That(api.llStringLength("\u00E9"), Is.EqualTo(1));
            Assert.That(api.llStringLength("e\u0301"), Is.EqualTo(2));
        }
    }
}
