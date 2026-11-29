using System;
using System.Linq;
using System.Text;
using Halcyon.Framework;
using Halcyon.Phlox.Types;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <c>llGetNotecardLineSync</c>, <c>llFindNotecardTextSync</c>, <c>llFindNotecardTextCount</c> and <c>NAK</c> of handoff brief 105 batch S1-2, through the real compiler and VM. They answer from the
    /// notecard text the script engine already holds (<c>NotecardCache</c>, filled by the dataserver reads): this adds no cache of assets.
    /// </summary>
    [TestFixture]
    public class LslNotecardSyncTests : LslGapFixture
    {
        private static readonly string Nak = "\n\u0015\n";
        private static readonly string Eof = "\n\n\n";

        private SceneObjectPart host;
        private UUID cardAsset;

        private static byte[] Notecard(string text, int embedded = 0)
        {
            return Encoding.UTF8.GetBytes("Linden text version 2\n{\nLLEmbeddedItems version 1\n{\ncount " + embedded + "\n}\nText length " + Encoding.UTF8.GetByteCount(text) + "\n" + text + "}\n");
        }

        /// <summary>A notecard in the prim; held by the engine when <paramref name="cached"/>.</summary>
        private UUID Card(string name, string text, bool cached, int embedded = 0)
        {
            UUID asset = UUID.Random();
            host.Inventory.AddInventoryItem(new TaskInventoryItem
            {
                ItemID = UUID.Random(), Name = name, Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, AssetID = asset,
            }, false, false);
            if (cached)
                NotecardCache.Cache(asset, Notecard(text, embedded));
            return asset;
        }

        [SetUp]
        public void SetUpHost()
        {
            host = SceneUtil.RandomSOP("Root", 1);
            host.OwnerID = Owner;
            World.AddNewSceneObject(new SceneObjectGroup(host), false);
        }

        private object[] Globals(string source)
        {
            return Run(host, source).ScriptState.Globals;
        }

        [Test]
        public void TheCallsCompileWithTheirSignaturesAndNakIsALineFeedTheControlCharacterAndALineFeed()
        {
            Assert.That(Compiles("default { state_entry() { string a = llGetNotecardLineSync(\"n\", 0); list b = llFindNotecardTextSync(\"n\", \"x\", 0, 5, []); key c = llFindNotecardTextCount(\"n\", \"x\", []); } }"), Is.True);
            Assert.That(Compiles("default { state_entry() { llGetNotecardLineSync(\"n\"); } }"), Is.False, "two arguments");
            Assert.That(Compiles("default { state_entry() { integer i = llFindNotecardTextSync(\"n\", \"x\", 0, 5, []); } }"), Is.False, "a list");
            Assert.That(Compiles("default { state_entry() { llFindNotecardTextCount(\"n\", \"x\"); } }"), Is.False, "three arguments");

            object[] g = Globals("string n; integer len; integer c1; integer c2; default { state_entry() { n = NAK; len = llStringLength(NAK); c1 = llOrd(NAK, 0); c2 = llOrd(NAK, 1); } }");
            Assert.That(g[0], Is.EqualTo(Nak));
            Assert.That(g.Skip(1), Is.EqualTo(new object[] { 3, 10, 21 }));
        }

        // ---- llGetNotecardLineSync

        [Test]
        public void AHeldNotecardGivesItsLinesAndEofPastTheEnd()
        {
            Card("book", "first\nsecond\nthird", cached: true);

            object[] g = Globals("string a; string b; string c; string d; default { state_entry() { a = llGetNotecardLineSync(\"book\", 0); b = llGetNotecardLineSync(\"book\", 2); " +
                "c = llGetNotecardLineSync(\"book\", 3); d = llGetNotecardLineSync(\"book\", 99); } }");

            Assert.That(g, Is.EqualTo(new object[] { "first", "third", Eof, Eof }));
            Assert.That(Say.Debug, Is.Empty);
            Assert.That(Delays, Is.Empty, "no forced delay");
        }

        [Test]
        public void ANotecardTheEngineDoesNotHoldIsNak()
        {
            Card("cold", "text", cached: false);

            Assert.That(Globals("string a; default { state_entry() { a = llGetNotecardLineSync(\"cold\", 0); } }")[0], Is.EqualTo(Nak));
            Assert.That(Say.Debug, Is.Empty, "a notecard that exists but is not held is NAK, no error");
        }

        [Test]
        public void ANotecardThatIsNotThereIsNakWithOneFixedError()
        {
            Assert.That(Globals("string a; default { state_entry() { a = llGetNotecardLineSync(\"No Such Card\", 0); } }")[0], Is.EqualTo(Nak));
            Assert.That(Say.Debug, Has.Count.EqualTo(1));
            Assert.That(Say.Debug[0], Is.EqualTo("llGetNotecardLineSync: the notecard could not be found"), "the name is not echoed");
        }

        [Test]
        public void AKeyNamesTheNotecardToo()
        {
            UUID asset = Card("book", "by key", cached: true);

            Assert.That(Globals("string a; default { state_entry() { a = llGetNotecardLineSync(\"" + asset + "\", 0); } }")[0], Is.EqualTo("by key"));
        }

        [Test]
        public void ANotecardWithEmbeddedItemsIsEofForEveryLine()
        {
            Card("rich", "line", cached: true, embedded: 1);

            Assert.That(Globals("string a; default { state_entry() { a = llGetNotecardLineSync(\"rich\", 0); } }")[0], Is.EqualTo(Eof));
        }

        [Test]
        public void ALongLineIsCutAtAThousandAndTwentyFourBytesBetweenCharacters()
        {
            Card("wide", new string('a', 2000) + "\n" + string.Concat(Enumerable.Repeat("é", 700)) + "\n" + new string('x', 1023) + "\U0001F600", cached: true);

            object[] g = Globals("string a; string b; string c; default { state_entry() { a = llGetNotecardLineSync(\"wide\", 0); b = llGetNotecardLineSync(\"wide\", 1); c = llGetNotecardLineSync(\"wide\", 2); } }");

            Assert.That(Encoding.UTF8.GetByteCount((string)g[0]), Is.EqualTo(1024));
            Assert.That(Encoding.UTF8.GetByteCount((string)g[1]), Is.EqualTo(1024), "512 two-byte characters");
            Assert.That(((string)g[1]).Length, Is.EqualTo(512));
            Assert.That(g[2], Is.EqualTo(new string('x', 1023)), "the emoji would pass 1024: it is left out, not split");
        }

        [Test]
        public void ANegativeLineIsEof()
        {
            Card("book", "first", cached: true);

            Assert.That(Globals("string a; default { state_entry() { a = llGetNotecardLineSync(\"book\", -1); } }")[0], Is.EqualTo(Eof));
        }

        // ---- llFindNotecardTextSync

        private object[] Find(string pattern, int start = 0, int count = 100)
        {
            object[] g = Globals("list r; default { state_entry() { r = llFindNotecardTextSync(\"book\", \"" + pattern + "\", " + start + ", " + count + ", []); } }");
            return ((LSLList)g[0]).Data;
        }

        [Test]
        public void EachMatchIsARowAColumnAndALength()
        {
            Card("book", "the cat sat\nno match here\ncat cat", cached: true);

            Assert.That(Find("cat"), Is.EqualTo(new object[] { 0, 4, 3, 2, 0, 3, 2, 4, 3 }), "every match, more than one to a line");
        }

        [Test]
        public void StartSkipsMatchesAndCountLimitsThem()
        {
            Card("book", "ab ab ab ab ab", cached: true);

            Assert.That(Find("ab", start: 1, count: 2), Is.EqualTo(new object[] { 0, 3, 2, 0, 6, 2 }));
            Assert.That(Find("ab", start: 10, count: 5), Is.Empty);
            Assert.That(Find("ab", start: -3, count: 1), Is.EqualTo(new object[] { 0, 0, 2 }), "a negative start is the first match");
            Assert.That(Find("ab", count: 0), Is.Empty);
        }

        [Test]
        public void NoMoreThanSixtyFourMatchesComeBack()
        {
            Card("book", string.Join("\n", Enumerable.Repeat("x x x x", 40)), cached: true);

            Assert.That(Find("x", count: 1000), Has.Length.EqualTo(64 * 3));
        }

        [Test]
        public void AColumnAndALengthAreInCodePoints()
        {
            Card("book", "\U0001F600\U0001F600 ab \U0001F600b", cached: true);

            Assert.That(Find("ab|\U0001F600b"), Is.EqualTo(new object[] { 0, 3, 2, 0, 6, 2 }));
        }

        [Test]
        public void TheCheatSheetsClassesAndEscapesWork()
        {
            Card("book", "abc 123 DEF_x\ttab\n  spaced", cached: true);

            Assert.That(Find("[[:digit:]]+"), Is.EqualTo(new object[] { 0, 4, 3 }));
            Assert.That(Find("[[:upper:]]+"), Is.EqualTo(new object[] { 0, 8, 3 }));
            Assert.That(Find("\\\\d+"), Is.EqualTo(new object[] { 0, 4, 3 }));
            Assert.That(Find("\\\\<tab\\\\>"), Is.EqualTo(new object[] { 0, 14, 3 }), "word edges");
            Assert.That(Find("\\\\t"), Is.EqualTo(new object[] { 0, 13, 1 }));
            Assert.That(Find("^ +"), Is.EqualTo(new object[] { 1, 0, 2 }));
            Assert.That(Find("(?i)def"), Is.EqualTo(new object[] { 0, 8, 3 }), "case-insensitive when it starts the pattern");
            Assert.That(Find("def"), Is.Empty);
            Assert.That(Find("\\\\u+"), Is.EqualTo(new object[] { 0, 8, 3 }));
            Assert.That(Find("[[:alpha:]\\\\d]+"), Is.EqualTo(new object[] { 0, 0, 3, 0, 4, 3, 0, 8, 3, 0, 12, 1, 0, 14, 3, 1, 2, 6 }), "a named class and a shorthand in one set");
        }

        [Test]
        public void AnInvalidPatternIsAnEmptyListAndAnErrorAndTheScriptGoesOn()
        {
            Card("book", "text", cached: true);

            Assert.That(Find("(unclosed"), Is.Empty);
            Assert.That(Say.Debug, Has.Count.EqualTo(1));
            Assert.That(Say.Debug[0], Is.EqualTo("llFindNotecardTextSync: the pattern is not a valid regular expression"));
        }

        [Test]
        public void ARunawayPatternStopsAtItsTimeLimitWithAnError()
        {
            Card("book", new string('a', 5000) + "!", cached: true);

            var clock = System.Diagnostics.Stopwatch.StartNew();
            Find("(a+)+$");
            Assert.That(clock.ElapsedMilliseconds, Is.LessThan(2000), "bounded");
        }

        [Test]
        public void ATooLongPatternIsRefused()
        {
            Card("book", "text", cached: true);

            Assert.That(Find(new string('a', 1100)), Is.Empty);
            Assert.That(Say.Debug[0], Does.Contain("too long"));
        }

        [Test]
        public void ANotecardWithEmbeddedItemsHasNoMatches()
        {
            Card("book", "cat", cached: true, embedded: 2);

            Assert.That(Find("cat"), Is.Empty);
        }

        [Test]
        public void AnUnheldNotecardIsAListOfNakAndAMissingOneToo()
        {
            Card("book", "cat", cached: false);

            Assert.That(Find("cat"), Is.EqualTo(new object[] { Nak }));
            Assert.That(Say.Debug, Is.Empty);

            object[] g = Globals("list r; default { state_entry() { r = llFindNotecardTextSync(\"nothing\", \"cat\", 0, 5, []); } }");
            Assert.That(((LSLList)g[0]).Data, Is.EqualTo(new object[] { Nak }));
            Assert.That(Say.Debug, Has.Count.EqualTo(1));
        }

        // ---- llFindNotecardTextCount

        [Test]
        public void TheCountOfAHeldNotecardComesInADataserverEventAsAString()
        {
            Card("book", "cat cat\ndog\ncat", cached: true);
            LSLSystemAPI api = ApiFor(host);

            string handle = api.llFindNotecardTextCount("book", "cat", new LSLList());

            Assert.That(handle, Is.Not.EqualTo("00000000-0000-0000-0000-000000000000"));
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void ACountOfAMissingNotecardOrABadPatternIsNullKeyAndAnError()
        {
            Card("book", "cat", cached: true);
            LSLSystemAPI api = ApiFor(host);

            Assert.That(api.llFindNotecardTextCount("nothing", "cat", new LSLList()), Is.EqualTo("00000000-0000-0000-0000-000000000000"));
            Assert.That(api.llFindNotecardTextCount("book", "(", new LSLList()), Is.EqualTo("00000000-0000-0000-0000-000000000000"));
            Assert.That(Say.Debug, Has.Count.EqualTo(2));
        }

        [Test]
        public void ThePatternTranslationRewritesOnlyWhatTheEnginesDiffer()
        {
            Assert.That(LSLSystemAPI.TranslateNotecardPattern("a.b*c+d?"), Is.EqualTo("a.b*c+d?"));
            Assert.That(LSLSystemAPI.TranslateNotecardPattern("[[:digit:][:space:]]"), Is.EqualTo("[0-9\\s]"));
            Assert.That(LSLSystemAPI.TranslateNotecardPattern("\\e"), Is.EqualTo("\\x1B"));
            Assert.That(LSLSystemAPI.TranslateNotecardPattern("(?i)x{2,3}"), Is.EqualTo("(?i)x{2,3}"));
        }
    }
}
