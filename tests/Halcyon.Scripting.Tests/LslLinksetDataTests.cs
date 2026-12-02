using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using Halcyon.Scripting.Shared;
using Halcyon.Scripting.Shared.ScriptBase;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The linkset data functions, event and constants of handoff brief 105 batch S2-1 (ADR scripting/0003 points 5, 7, 8 and 13), through the real compiler and VM: each function's rule and return code,
    /// each event with its arguments and who receives it, the patterns, the limits, persistence across a script's reset and replacement, and that a script reaches only its own linkset's store.
    /// </summary>
    [TestFixture]
    public class LslLinksetDataTests : LslLinksetFixture
    {
        private SceneObjectPart[] kit;

        [SetUp]
        public void SetUpKit()
        {
            kit = Kit(false);
            // The tests that are not about the time a match takes run on no clock: the scan's budget is frozen and a match has no time limit of its own, so that a thread the machine descheduled for ten
            // milliseconds (the budget, and the pattern's own timeout) cannot end a call over three short names as over its budget. The one test of the limits (ACatastrophicPattern...) puts the real ones back.
            Store.LinksetData.Clock = () => 0L;
            Store.LinksetData.PatternMatchTimeout = System.Text.RegularExpressions.Regex.InfiniteMatchTimeout;
            DrainPhysics();   // what the setup queued for the physics thread has run: no late command marks the group as changed in the middle of a test
        }

        private SceneObjectGroup Store { get { return kit[0].ParentGroup; } }

        private object[] Globals(string declarations, string body)
        {
            return Run(kit[0], declarations + " default { state_entry() { " + body + " } }").ScriptState.Globals;
        }

        private static string[] Names(object list)
        {
            return ((LSLList)list).Data.Cast<object>().Select(o => (string)o).ToArray();
        }

        // ---------------------------------------------------------------- the names

        [Test]
        public void TheConstantsHaveSecondLifesValuesAndTheCompilerAndTheRuntimeAgree()
        {
            object[] g = Globals("integer a; integer b; integer c; integer d; integer e; integer f; integer g; integer h; integer i; integer j;",
                "a = LINKSETDATA_OK; b = LINKSETDATA_EMEMORY; c = LINKSETDATA_ENOKEY; d = LINKSETDATA_EPROTECTED; e = LINKSETDATA_NOTFOUND; f = LINKSETDATA_NOUPDATE; g = LINKSETDATA_RESET; h = LINKSETDATA_UPDATE; i = LINKSETDATA_DELETE; j = LINKSETDATA_MULTIDELETE;");

            Assert.That(g, Is.EqualTo(new object[] { 0, 1, 2, 3, 4, 5, 0, 1, 2, 3 }));
            Assert.That(new[] { ScriptBaseClass.LINKSETDATA_OK, ScriptBaseClass.LINKSETDATA_EMEMORY, ScriptBaseClass.LINKSETDATA_ENOKEY, ScriptBaseClass.LINKSETDATA_EPROTECTED, ScriptBaseClass.LINKSETDATA_NOTFOUND,
                ScriptBaseClass.LINKSETDATA_NOUPDATE, ScriptBaseClass.LINKSETDATA_RESET, ScriptBaseClass.LINKSETDATA_UPDATE, ScriptBaseClass.LINKSETDATA_DELETE, ScriptBaseClass.LINKSETDATA_MULTIDELETE },
                Is.EqualTo(new[] { 0, 1, 2, 3, 4, 5, 0, 1, 2, 3 }));
            Assert.That(new[] { LinksetData.Ok, LinksetData.EMemory, LinksetData.ENoKey, LinksetData.EProtected, LinksetData.NotFound, LinksetData.NoUpdate, LinksetData.ActionReset, LinksetData.ActionUpdate,
                LinksetData.ActionDelete, LinksetData.ActionMultiDelete }, Is.EqualTo(new[] { 0, 1, 2, 3, 4, 5, 0, 1, 2, 3 }));
        }

        [Test]
        public void TheEventIsKnownToTheCompilerWithItsThreeArguments()
        {
            Assert.That(Compiles("default { linkset_data(integer action, string name, string value) { } }"), Is.True);
            Assert.That(Compiles("default { linkset_data(integer action, string name) { } }"), Is.False);
        }

        // ---------------------------------------------------------------- writing, reading, deleting

        [Test]
        public void WritingAndReadingFollowTheDocumentedCodes()
        {
            object[] g = Globals("integer a; integer b; integer c; integer d; integer e; integer f; string r1; string r2; string r3; integer n; integer avail;",
                "a = llLinksetDataWrite(\"\", \"v\"); b = llLinksetDataWrite(\"k\", \"\"); c = llLinksetDataWrite(\"k\", \"v\"); d = llLinksetDataWrite(\"k\", \"v\"); e = llLinksetDataWrite(\"k\", \"w\"); " +
                "r1 = llLinksetDataRead(\"k\"); r2 = llLinksetDataRead(\"missing\"); r3 = llLinksetDataRead(\"\"); f = llLinksetDataWrite(\"k\", \"\"); n = llLinksetDataCountKeys(); avail = llLinksetDataAvailable();");

            Assert.That(g, Is.EqualTo(new object[] { LinksetData.ENoKey, LinksetData.NotFound, LinksetData.Ok, LinksetData.NoUpdate, LinksetData.Ok, LinksetData.Ok, "w", "", "", 0, 131072 }));
        }

        [Test]
        public void ProtectedPairsFollowTheDocumentedCodes()
        {
            object[] g = Globals("integer a; integer b; integer c; integer d; integer e; integer f; integer h; string r1; string r2; string r3; string r4; integer avail;",
                "a = llLinksetDataWriteProtected(\"s\", \"v1\", \"pw\"); r1 = llLinksetDataRead(\"s\"); r2 = llLinksetDataReadProtected(\"s\", \"pw\"); r3 = llLinksetDataReadProtected(\"s\", \"no\"); " +
                "b = llLinksetDataWrite(\"s\", \"x\"); c = llLinksetDataWriteProtected(\"s\", \"x\", \"no\"); d = llLinksetDataDelete(\"s\"); e = llLinksetDataDeleteProtected(\"s\", \"no\"); " +
                "f = llLinksetDataWriteProtected(\"s\", \"v1\", \"pw\"); h = llLinksetDataDeleteProtected(\"s\", \"pw\"); r4 = llLinksetDataReadProtected(\"s\", \"pw\"); avail = llLinksetDataAvailable();");

            // declaration order: a b c d e f h r1 r2 r3 r4 avail
            Assert.That(g, Is.EqualTo(new object[] { LinksetData.Ok, LinksetData.EProtected, LinksetData.EProtected, LinksetData.EProtected, LinksetData.EProtected, LinksetData.NoUpdate, LinksetData.Ok,
                string.Empty, "v1", string.Empty, string.Empty, 131072 }));
        }

        [Test]
        public void AnEmptyPassPhraseIsAnOrdinaryWriteAndAnUnprotectedPairOpensWithAnyPass()
        {
            object[] g = Globals("integer a; string r1; string r2; integer b; string r3;",
                "a = llLinksetDataWriteProtected(\"k\", \"v\", \"\"); r1 = llLinksetDataRead(\"k\"); r2 = llLinksetDataReadProtected(\"k\", \"whatever\"); b = llLinksetDataDeleteProtected(\"k\", \"whatever\"); r3 = llLinksetDataRead(\"k\");");

            Assert.That(g, Is.EqualTo(new object[] { LinksetData.Ok, "v", "v", LinksetData.Ok, "" }));
        }

        [Test]
        public void StringsAreStoredInUtf8AndCountedThere()
        {
            object[] g = Globals("integer a; integer avail; string r;",
                "a = llLinksetDataWrite(\"é€\", \"\U0001F600\"); avail = llLinksetDataAvailable(); r = llLinksetDataRead(\"é€\");");

            Assert.That(g, Is.EqualTo(new object[] { LinksetData.Ok, 131072 - (2 + 3 + 4), "\U0001F600" }));
        }

        [Test]
        public void AWriteThatDoesNotFitIsEMemoryAndChangesNothing()
        {
            Store.LinksetData.Write("big", new string('x', 131072 - 3), out _);

            object[] g = Globals("integer a; integer b; string r; integer avail;",
                "a = llLinksetDataWrite(\"n\", \"v\"); b = llLinksetDataWrite(\"big\", llLinksetDataRead(\"big\") + \"x\"); r = llGetSubString(llLinksetDataRead(\"big\"), 0, 2); avail = llLinksetDataAvailable();");

            Assert.That(g[0], Is.EqualTo(LinksetData.EMemory));
            Assert.That(g[2], Is.EqualTo("xxx"));
            Assert.That(g[3], Is.EqualTo(0));
        }

        // ---------------------------------------------------------------- listing, finding, counting

        [Test]
        public void ListingAndFindingPageInKeyOrder()
        {
            Globals("integer d;", "d = 0;");
            foreach (string n in new[] { "k3", "k1", "x", "k2" })
                Store.LinksetData.Write(n, "v", out _);

            object[] g = Globals("list all; list page; list past; list neg; list found; list foundPage; integer n; integer nf;",
                "all = llLinksetDataListKeys(0, 0); page = llLinksetDataListKeys(1, 2); past = llLinksetDataListKeys(9, 2); neg = llLinksetDataListKeys(-3, 1); " +
                "found = llLinksetDataFindKeys(\"^k\", 0, -1); foundPage = llLinksetDataFindKeys(\"^k\", 1, 1); n = llLinksetDataCountKeys(); nf = llLinksetDataCountFound(\"^k\");");

            Assert.That(Names(g[0]), Is.EqualTo(new[] { "k1", "k2", "k3", "x" }));
            Assert.That(Names(g[1]), Is.EqualTo(new[] { "k2", "k3" }));
            Assert.That(Names(g[2]), Is.Empty);
            Assert.That(Names(g[3]), Is.EqualTo(new[] { "k1" }));
            Assert.That(Names(g[4]), Is.EqualTo(new[] { "k1", "k2", "k3" }));
            Assert.That(Names(g[5]), Is.EqualTo(new[] { "k2" }));
            Assert.That(g[6], Is.EqualTo(4));
            Assert.That(g[7], Is.EqualTo(3));
        }

        [Test]
        public void ProtectedNamesAreListedFoundAndCounted()
        {
            Store.LinksetData.WriteProtected("p", "v", "pw", out _);
            Store.LinksetData.Write("q", "v", out _);

            object[] g = Globals("list all; integer n; integer nf;", "all = llLinksetDataListKeys(0, 0); n = llLinksetDataCountKeys(); nf = llLinksetDataCountFound(\"^p\");");

            Assert.That(Names(g[0]), Is.EqualTo(new[] { "p", "q" }));
            Assert.That(g[1], Is.EqualTo(2));
            Assert.That(g[2], Is.EqualTo(1));
        }

        [Test]
        public void PatternsAreSearchesWithCaseInsensitiveFlagAndPosixClasses()
        {
            foreach (string n in new[] { "Apple", "apple", "a1", "b-2" })
                Store.LinksetData.Write(n, "v", out _);

            object[] g = Globals("list a; list b; list c; list d;",
                "a = llLinksetDataFindKeys(\"(?i)^APPLE$\", 0, 0); b = llLinksetDataFindKeys(\"[[:digit:]]\", 0, 0); c = llLinksetDataFindKeys(\"^[[:alpha:]]+$\", 0, 0); d = llLinksetDataFindKeys(\"pple\", 0, 0);");

            Assert.That(Names(g[0]), Is.EqualTo(new[] { "Apple", "apple" }));
            Assert.That(Names(g[1]), Is.EqualTo(new[] { "a1", "b-2" }));
            Assert.That(Names(g[2]), Is.EqualTo(new[] { "Apple", "apple" }));
            Assert.That(Names(g[3]), Is.EqualTo(new[] { "Apple", "apple" }));
        }

        [Test]
        public void AnInvalidOrTooLongPatternAnswersAsNoMatchWithoutAnError()
        {
            Store.LinksetData.Write("k", "v", out _);
            string tooLong = new string('a', 1025);

            object[] g = Globals("list a; integer b; list c; list d; integer e;",
                "a = llLinksetDataFindKeys(\"(\", 0, 0); b = llLinksetDataCountFound(\"[a\"); c = llLinksetDataDeleteFound(\"(\", \"\"); d = llLinksetDataFindKeys(\"" + tooLong + "\", 0, 0); e = llLinksetDataCountKeys();");

            Assert.That(Names(g[0]), Is.Empty);
            Assert.That(g[1], Is.EqualTo(0));
            Assert.That(((LSLList)g[2]).Data.Cast<object>().ToArray(), Is.EqualTo(new object[] { 0, 0 }));
            Assert.That(Names(g[3]), Is.Empty);
            Assert.That(g[4], Is.EqualTo(1), "nothing was deleted");
            Assert.That(Say.Debug, Is.Empty, "no error is shouted");
        }

        [Test]
        public void ACatastrophicPatternIsStoppedAndLeavesTheStoreAsItWas()
        {
            // the limits are what this test is about: the real clock and the pattern's real match timeout (null: the budget's). The pattern is catastrophic by construction, 2^48 ways to fail on a name of 48
            // letters and a bang, so it runs out of its 10 ms at any load: a faster or a slower machine changes how long the stop takes, not whether it comes.
            Store.LinksetData.Clock = null;
            Store.LinksetData.PatternMatchTimeout = null;
            Store.LinksetData.Write(new string('a', 48) + "!", "v", out _);

            object[] g = Globals("list a; list c;", "a = llLinksetDataFindKeys(\"^(a+)+$\", 0, 0); c = llLinksetDataDeleteFound(\"^(a+)+$\", \"\");");

            Assert.That(Names(g[0]), Is.Empty);
            Assert.That(((LSLList)g[1]).Data.Cast<object>().ToArray(), Is.EqualTo(new object[] { 0, 0 }));
            Assert.That(Store.LinksetData.Count, Is.EqualTo(1));
        }

        [Test]
        public void ThePatternIsCompiledOnceForAPagingLoop()
        {
            for (int i = 0; i < 50; i++)
                Store.LinksetData.Write("k" + i.ToString("D2"), "v", out _);

            LSLSystemAPI api = ApiFor(kit[0]);
            LSLList first = api.llLinksetDataFindKeys("^k", 0, 10);
            LSLList second = api.llLinksetDataFindKeys("^k", 10, 10);
            LSLList third = api.llLinksetDataFindKeys("^k", 20, 10);

            Assert.That(first.Data.Cast<object>().First(), Is.EqualTo("k00"));
            Assert.That(second.Data.Cast<object>().First(), Is.EqualTo("k10"));
            Assert.That(third.Data.Cast<object>().First(), Is.EqualTo("k20"));
            Assert.That(api.LinksetPatternCompilations, Is.EqualTo(1), "one pattern, kept per script");
        }

        [Test]
        public void DeleteFoundCountsAndDeletesAndKeepsWhatItCouldNot()
        {
            Store.LinksetData.Write("k_a", "1", out _);
            Store.LinksetData.WriteProtected("k_p", "2", "pw", out _);
            Store.LinksetData.Write("keep", "3", out _);

            object[] g = Globals("list wrong; list right; list none;",
                "wrong = llLinksetDataDeleteFound(\"^k_p\", \"no\"); right = llLinksetDataDeleteFound(\"^k_\", \"pw\"); none = llLinksetDataDeleteFound(\"zzz\", \"\");");

            Assert.That(((LSLList)g[0]).Data.Cast<object>().ToArray(), Is.EqualTo(new object[] { 0, 1 }));
            Assert.That(((LSLList)g[1]).Data.Cast<object>().ToArray(), Is.EqualTo(new object[] { 2, 0 }));
            Assert.That(((LSLList)g[2]).Data.Cast<object>().ToArray(), Is.EqualTo(new object[] { 0, 0 }));
            Assert.That(Store.LinksetData.ListKeys(0, 0), Is.EqualTo(new[] { "keep" }));
        }

        [Test]
        public void ResetRemovesEverythingProtectedPairsToo()
        {
            Store.LinksetData.Write("a", "1", out _);
            Store.LinksetData.WriteProtected("b", "2", "pw", out _);

            object[] g = Globals("integer n; integer avail;", "llLinksetDataReset(); n = llLinksetDataCountKeys(); avail = llLinksetDataAvailable();");

            Assert.That(g, Is.EqualTo(new object[] { 0, 131072 }));
        }

        [Test]
        public void ListingAFullStoreStopsTheScriptWithTheOutOfMemoryError()
        {
            for (int cp = 0x3400; cp < 0x3400 + 30000; cp++)
                Store.LinksetData.Write(char.ConvertFromUtf32(cp), "v", out _);

            // the list is built in the script's own memory accounting: a list over 128 KiB is Phlox's out-of-memory error, which stops the script (the scheduler ends a script on any exception of a tick)
            Assert.That(() => Run(kit[0], "list l; default { state_entry() { l = llLinksetDataListKeys(0, 0); } }"), Throws.Exception.With.Message.Contains("Out of memory"));
        }

        [Test]
        public void ReadingAValueTooBigForTheScriptStopsItAsAnyStringWould()
        {
            Store.LinksetData.Write("big", new string('x', 120000), out _);

            Assert.That(() => Run(kit[0], "string s; default { state_entry() { s = llLinksetDataRead(\"big\"); } }"), Throws.Exception.With.Message.Contains("Out of memory"));
        }

        // ---------------------------------------------------------------- the store belongs to the linkset

        [Test]
        public void TheStoreSurvivesAScriptsResetAndReplacement()
        {
            Globals("integer a;", "a = llLinksetDataWrite(\"k\", \"v\");");

            object[] g = Globals("string r;", "r = llLinksetDataRead(\"k\");");   // a new compile, a new script state

            Assert.That(g[0], Is.EqualTo("v"));
        }

        [Test]
        public void AnyPrimsScriptReachesTheSameStoreAndNoOtherLinksets()
        {
            SceneObjectGroup other = new SceneObjectGroup(SceneUtil.RandomSOP("Other", 50));
            other.RootPart.OwnerID = Owner;
            World.AddNewSceneObject(other, false);
            other.LinksetData.Write("theirs", "secret", out _);

            Run(kit[1], "default { state_entry() { llLinksetDataWrite(\"mine\", \"from-child\"); } }");
            object[] fromRoot = Run(kit[0], "string a; string b; list keys; default { state_entry() { a = llLinksetDataRead(\"mine\"); b = llLinksetDataRead(\"theirs\"); keys = llLinksetDataListKeys(0, 0); } }").ScriptState.Globals;

            Assert.That(fromRoot[0], Is.EqualTo("from-child"), "a child prim's script writes the linkset's store");
            Assert.That(fromRoot[1], Is.EqualTo(string.Empty), "and another linkset's pair is not visible");
            Assert.That(Names(fromRoot[2]), Is.EqualTo(new[] { "mine" }));

            object[] fromOther = Run(other.RootPart, "string a; integer n; default { state_entry() { a = llLinksetDataRead(\"mine\"); llLinksetDataReset(); n = llLinksetDataCountKeys(); } }").ScriptState.Globals;
            Assert.That(fromOther[0], Is.EqualTo(string.Empty));
            Assert.That(Store.LinksetData.Read("mine"), Is.EqualTo("from-child"), "a reset in another linkset does not touch this one");
            Assert.That(other.LinksetData.IsEmpty, Is.True);
        }

        [Test]
        public void AChangeMarksTheGroupSoItIsBackedUpAndAFailedCallDoesNot()
        {
            Store.HasGroupChanged = false;
            Globals("integer a;", "a = llLinksetDataWrite(\"\", \"v\") + llLinksetDataDelete(\"missing\") + llLinksetDataWrite(\"k\", \"\");");
            Assert.That(Store.HasGroupChanged, Is.False, "ENOKEY, NOTFOUND and NOTFOUND change nothing");

            Globals("integer a;", "a = llLinksetDataWrite(\"k\", \"v\");");
            Assert.That(Store.HasGroupChanged, Is.True);

            Store.HasGroupChanged = false;
            Globals("integer a;", "a = llLinksetDataWrite(\"k\", \"v\");");
            Assert.That(Store.HasGroupChanged, Is.False, "NOUPDATE changes nothing");
        }

        [Test]
        public void AResetOfAnEmptyStoreDoesNotTouchTheGroupsBackupSchedule()
        {
            System.Reflection.FieldInfo lastChanged = typeof(SceneObjectGroup).GetField("timeLastChanged", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            Assert.That(lastChanged, Is.Not.Null, "the setup: the field the backup schedule reads");
            Scripts(kit[0]);   // (adding an item to a prim marks the group as changed, and queues a collision-event command that marks it again when the physics thread runs it: drain, then set the sentinel)
            DrainPhysics();
            Engine.PostedScriptEvents.Clear();
            Store.HasGroupChanged = false;
            lastChanged.SetValue(Store, 12345L);

            Globals("integer a;", "llLinksetDataReset();");

            Assert.That(Events().Select(e => e.action), Is.EqualTo(new[] { LinksetData.ActionReset }), "the event is still raised");
            Assert.That(lastChanged.GetValue(Store), Is.EqualTo(12345L), "but nothing marked the group as changed, not even for a moment");
            Assert.That(Store.HasGroupChanged, Is.False);

            Store.LinksetData.Write("k", "v", out _);
            Globals("integer a;", "llLinksetDataReset();");
            Assert.That(lastChanged.GetValue(Store), Is.Not.EqualTo(12345L), "a reset that removed something does");
        }

        // ---------------------------------------------------------------- the event

        private List<UUID> Scripts(params SceneObjectPart[] parts)
        {
            List<UUID> items = new List<UUID>();
            foreach (SceneObjectPart part in parts)
            {
                UUID item = UUID.Random();
                part.Inventory.AddInventoryItem(new TaskInventoryItem { ItemID = item, Name = "s" + items.Count, Type = ScriptBaseClass.INVENTORY_SCRIPT, InvType = 10, AssetID = UUID.Random() }, false, false);
                items.Add(item);
            }
            return items;
        }

        private List<(UUID item, int action, string name, string value)> Events()
        {
            return Engine.PostedScriptEvents.Where(e => e.Event.EventName == "linkset_data")
                .Select(e => (e.ItemId, (int)e.Event.Params[0], (string)e.Event.Params[1], (string)e.Event.Params[2])).ToList();
        }

        [Test]
        public void AChangeRaisesTheEventInEveryScriptOfTheLinksetTheWriterIncludedInLinkOrder()
        {
            SceneObjectPart link2 = Store.GetLinkNumPart(2);
            SceneObjectPart link3 = Store.GetLinkNumPart(3);
            List<UUID> items = Scripts(link3, kit[0], link2, kit[0]);   // two scripts in the root, one in each child; the script of link 3 is first in the list to show the order is the link's

            Globals("integer a;", "a = llLinksetDataWrite(\"k\", \"v\");");

            List<(UUID item, int action, string name, string value)> events = Events();
            Assert.That(events, Has.Count.EqualTo(4), "one event to each script of each prim");
            Assert.That(events.Select(e => e.item).ToHashSet(), Is.EquivalentTo(items));
            Assert.That(events.Select(e => e.item).Take(2).ToHashSet(), Is.EquivalentTo(new[] { items[1], items[3] }), "the root's scripts first");
            Assert.That(events[2].item, Is.EqualTo(items[2]), "then link 2");
            Assert.That(events[3].item, Is.EqualTo(items[0]), "then link 3");
            Assert.That(events.All(e => e.action == LinksetData.ActionUpdate && e.name == "k" && e.value == "v"), Is.True);
        }

        [Test]
        public void TheEventsOfEachCallCarryTheDocumentedActionNameAndValue()
        {
            Scripts(kit[0]);
            Store.LinksetData.Write("k_a", "1", out _);
            Store.LinksetData.Write("k_b", "2", out _);
            Engine.PostedScriptEvents.Clear();

            Globals("integer a;",
                "llLinksetDataWrite(\"x\", \"1\"); llLinksetDataWrite(\"x\", \"\"); llLinksetDataWriteProtected(\"p\", \"secret\", \"pw\"); llLinksetDataDeleteProtected(\"p\", \"pw\"); " +
                "llLinksetDataWrite(\"y\", \"2\"); llLinksetDataDelete(\"y\"); llLinksetDataDeleteFound(\"^k_\", \"\"); llLinksetDataReset();");

            Assert.That(Events().Select(e => (e.action, e.name, e.value)), Is.EqualTo(new[]
            {
                (LinksetData.ActionUpdate, "x", "1"),
                (LinksetData.ActionDelete, "x", ""),
                (LinksetData.ActionUpdate, "p", ""),         // a protected pair's value is always empty
                (LinksetData.ActionDelete, "p", ""),
                (LinksetData.ActionUpdate, "y", "2"),
                (LinksetData.ActionDelete, "y", ""),
                (LinksetData.ActionMultiDelete, "k_a,k_b", ""),   // once for a whole DeleteFound, the names joined by commas
                (LinksetData.ActionReset, "", ""),
            }));
        }

        [Test]
        public void NothingThatChangesNothingRaisesAnEventExceptAResetOfAnEmptyStore()
        {
            Scripts(kit[0]);
            Store.LinksetData.Write("k", "v", out _);
            Store.LinksetData.WriteProtected("p", "v", "pw", out _);
            Engine.PostedScriptEvents.Clear();

            Globals("integer a;",
                "llLinksetDataWrite(\"k\", \"v\"); llLinksetDataWrite(\"\", \"v\"); llLinksetDataWrite(\"p\", \"x\"); llLinksetDataDelete(\"missing\"); llLinksetDataDelete(\"p\"); llLinksetDataDeleteProtected(\"p\", \"no\"); " +
                "llLinksetDataDeleteFound(\"^p\", \"no\"); llLinksetDataDeleteFound(\"zzz\", \"\"); llLinksetDataFindKeys(\".*\", 0, 0); llLinksetDataWrite(\"nothing\", \"\");");

            Assert.That(Events(), Is.Empty);

            Store.LinksetData.Reset();
            Globals("integer a;", "llLinksetDataReset();");
            Assert.That(Events().Select(e => e.action), Is.EqualTo(new[] { LinksetData.ActionReset }), "a reset raises it even on an empty store");
        }

        [Test]
        public void AnotherLinksetsScriptsGetNoEvent()
        {
            SceneObjectGroup other = new SceneObjectGroup(SceneUtil.RandomSOP("Other", 50));
            World.AddNewSceneObject(other, false);
            List<UUID> mine = Scripts(kit[0]);
            List<UUID> theirs = Scripts(other.RootPart);

            Globals("integer a;", "a = llLinksetDataWrite(\"k\", \"v\");");

            Assert.That(Events().Select(e => e.item), Is.EquivalentTo(mine));
            Assert.That(Events().Select(e => e.item), Does.Not.Contain(theirs[0]));
        }

        [Test]
        public void AScriptHandlesTheEventOnlyIfItsStateHasAHandler()
        {
            Interpreter with = Run(kit[0], "default { state_entry() { } linkset_data(integer action, string name, string value) { } }");
            Interpreter without = Run(kit[0], "default { state_entry() { } }");

            Assert.That(with.Script.FindEvent(with.ScriptState.LSLState, (int)SupportedEventList.Events.LINKSET_DATA), Is.Not.Null);
            Assert.That(without.Script.FindEvent(without.ScriptState.LSLState, (int)SupportedEventList.Events.LINKSET_DATA), Is.Null, "nothing is queued and nothing counts against its memory");
        }

        [Test]
        public void AScriptThatWritesInALoopFillsAQueueThatDropsAtSixtyFourEvents()
        {
            Interpreter script = Run(kit[0], "default { state_entry() { } linkset_data(integer action, string name, string value) { } }");

            for (int i = 0; i < 70; i++)
                script.ScriptState.QueueEvent(new PostedEvent { EventType = SupportedEventList.Events.LINKSET_DATA, Args = new object[] { 1, "k", "v" } });

            Assert.That(script.ScriptState.EventQueue.Count, Is.EqualTo(RuntimeState.MAX_EVENT_QUEUE_SIZE), "the 65th is dropped, as any event is, and linkset_data may not overflow");
        }

        [Test]
        public void LinkingTwoLinksetsRaisesNoEvent()
        {
            SceneObjectGroup other = new SceneObjectGroup(SceneUtil.RandomSOP("Other", 50));
            World.AddNewSceneObject(other, false);
            other.LinksetData.Write("theirs", "1", out _);
            Scripts(kit[0]);
            Engine.PostedScriptEvents.Clear();

            Store.LinkOtherGroupPrimsToThisGroup(other);

            Assert.That(Events(), Is.Empty);
            Assert.That(Store.LinksetData.Read("theirs"), Is.EqualTo("1"));
        }

        // ---------------------------------------------------------------- no text in the logs

        [Test]
        public void NoNameValueOrPassPhraseIsEverShouted()
        {
            Globals("integer a;", "llLinksetDataWrite(\"name-sentinel\", \"value-sentinel\"); llLinksetDataWriteProtected(\"n2\", \"v2\", \"pass-sentinel\"); llLinksetDataWriteProtected(\"n2\", \"v3\", \"wrong\"); llLinksetDataFindKeys(\"(\", 0, 0);");

            Assert.That(string.Join("\n", Say.Debug), Does.Not.Contain("sentinel"));
        }
    }
}
