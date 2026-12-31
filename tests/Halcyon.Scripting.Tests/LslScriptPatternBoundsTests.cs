// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Phlox.Types;
using Halcyon.Region.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using LibreMetaverse;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The bounds of a script's own regular expression (<c>IW_MATCH_REGEX</c> and <c>IW_MATCH_COUNT_REGEX</c>): one match gets at most 50 ms, one call at most 250 ms, a search over many names is one
    /// call, the owner is charged the time, the pattern has a longest length, and the answer of a call that runs out is that of no match. And the size bound of <c>iwReplaceString</c>.
    /// Every call that could run away is made on a thread of its own with a time limit, so that a broken bound fails the test and does not hang the run.
    /// </summary>
    [TestFixture]
    public class LslScriptPatternBoundsTests : LslGapFixture
    {
        private const int Regex = 2;
        private const int CountRegex = 4;

        /// <summary>A pattern whose failure takes twice as long for each character of <see cref="Slow"/>.</summary>
        private const string Nested = "(a+)+";

        /// <summary>A pattern whose every match reads the rest of the text: quick each, slow all together.</summary>
        private const string QuickEach = "(?:.*q)?.";

        /// <summary>How long a call may take before the test says it is not bounded: far above the budget, so that a loaded machine does not fail it.</summary>
        private const int LimitMs = 10_000;

        private static readonly string Slow = new string('a', 62) + "!";

        private SceneObjectPart host;

        [SetUp]
        public void SetUpHost()
        {
            host = NewPart("Root");
            World.AddNewSceneObject(new SceneObjectGroup(host), false);
        }

        private SceneObjectPart NewPart(string name, UUID? owner = null)
        {
            SceneObjectPart part = SceneUtil.RandomSOP(name, 1);
            part.OwnerID = owner ?? Owner;
            return part;
        }

        private static T Bounded<T>(Func<T> call)
        {
            T answer = default;
            Exception thrown = null;
            Thread thread = new Thread(() =>
            {
                try { answer = call(); }
                catch (Exception e) { thrown = e; }
            }) { IsBackground = true };
            thread.Start();
            Assert.That(thread.Join(LimitMs), Is.True, "the call did not end within its time limit");
            Assert.That(thrown, Is.Null);
            return answer;
        }

        private void AssertOneMessage(string function)
        {
            Assert.That(Say.Debug, Has.Count.EqualTo(1), string.Join("; ", Say.Debug));
            Assert.That(Say.Debug[0], Does.StartWith(function + ": "));
            Assert.That(Say.Debug[0], Does.Not.Contain(Nested).And.Not.Contain("aaaa"), "the message repeats neither the pattern nor the text");
        }

        [TestCase(Regex)]
        [TestCase(CountRegex)]
        public void AMatchThatRunsAwayEndsAndAnswersNoMatch(int matchType)
        {
            LSLSystemAPI api = ApiFor(host);
            string pattern = matchType == Regex ? Nested : Nested + "$";   // the count is not anchored by the function

            Assert.That(Bounded(() => api.iwMatchString(Slow, pattern, matchType)), Is.Zero);
            Assert.That(Say.Debug, Has.Count.EqualTo(1));
            AssertOneMessage("iwMatchString");
        }

        [Test]
        public void ACountWhoseMatchesAreEachQuickEndsWithinTheCallsBudget()
        {
            LSLSystemAPI api = ApiFor(host);
            string text = new string('a', 60_000);
            Stopwatch clock = Stopwatch.StartNew();

            Assert.That(Bounded(() => api.iwMatchString(text, QuickEach, CountRegex)), Is.Zero, "out of time is no match, not a partial count");
            Assert.That(clock.ElapsedMilliseconds, Is.LessThan(5_000));
            AssertOneMessage("iwMatchString");
        }

        private void Inventory(SceneObjectPart part, int count, string name)
        {
            for (int i = 0; i < count; i++)
                part.Inventory.AddInventoryItem(new TaskInventoryItem { ItemID = UUID.Random(), Name = name + i, Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, AssetID = UUID.Random() }, false, false);
        }

        private void Links(int count, Func<int, string> name)
        {
            for (int i = 0; i < count; i++)
            {
                SceneObjectPart child = NewPart(name(i));
                child.Description = name(i);
                child.LocalId = (uint)(5000 + i);
                host.ParentGroup.AddPart(child);
            }
        }

        private IBotManager Outfits(params string[] names)
        {
            IBotManager manager = Substitute.For<IBotManager>();
            manager.GetBotOutfitsByOwner(Arg.Any<UUID>()).Returns(names.ToList());
            World.RegisterModuleInterface<IBotManager>(manager);
            return manager;
        }

        private LSLList OutfitSearch(LSLSystemAPI api, string pattern)
        {
            api.botSearchBotOutfits(pattern, Regex, 0, -1);
            return (LSLList)Engine.SysReturns.Last().Value;
        }

        /// <summary>The five searches, each over names the pattern runs away on.</summary>
        private Func<LSLList> Search(string function, LSLSystemAPI api, string pattern)
        {
            switch (function)
            {
                case "iwSearchInventory": return () => api.iwSearchInventory(-1, pattern, Regex);
                case "iwSearchLinkInventory": return () => api.iwSearchLinkInventory(1, -1, pattern, Regex);
                case "iwSearchLinksByName": return () => api.iwSearchLinksByName(pattern, Regex, 0);
                case "iwSearchLinksByDesc": return () => api.iwSearchLinksByDesc(pattern, Regex, 0);
                case "botSearchBotOutfits": return () => OutfitSearch(api, pattern);
                default: throw new ArgumentException(function);
            }
        }

        [TestCase("iwSearchInventory")]
        [TestCase("iwSearchLinkInventory")]
        [TestCase("iwSearchLinksByName")]
        [TestCase("iwSearchLinksByDesc")]
        [TestCase("botSearchBotOutfits")]
        public void ASearchWhoseMatchRunsAwayEndsAndAnswersAnEmptyList(string function)
        {
            host.Name = Slow;
            host.Description = Slow;
            Inventory(host, 1, Slow);
            Links(1, i => Slow);
            Outfits("a", Slow);
            host.ParentGroup.RootPart.LinkNum = 1;
            LSLSystemAPI api = ApiFor(host);

            LSLList found = Bounded(Search(function, api, Nested));

            Assert.That(found.Length, Is.Zero, "an outfit found before the time ran out is not answered either");
            AssertOneMessage(function);
        }

        [Test]
        public void ASearchOverALinksetWhoseEveryNameHitsTheMatchLimitIsOneBudget()
        {
            host.Name = Slow;
            Links(254, i => Slow);
            LSLSystemAPI api = ApiFor(host);
            Assert.That(Bounded(() => api.iwSearchLinksByName(Nested, Regex, 0)).Length, Is.Zero);
            AssertOneMessage("iwSearchLinksByName");
        }

        [Test]
        public void ASearchOverALinksetWhoseEveryNameIsUnderTheMatchLimitIsOneBudget()
        {
            string name = new string('a', 18) + "!";   // some twenty milliseconds each
            host.Name = name;
            Links(254, i => name);
            LSLSystemAPI api = ApiFor(host);
            Assert.That(Bounded(() => api.iwSearchLinksByName(Nested, Regex, 0)).Length, Is.Zero);
            AssertOneMessage("iwSearchLinksByName");
        }

        [Test]
        public void ALoopOfRunawayCallsByOneOwnerLeavesAnotherOwnersScriptRunning()
        {
            long now = 1_000_000;
            ScriptRegionLimits.For(World).Clock = () => now;
            // Every call that runs a pattern is charged the match limit, however busy the machine is, and the charges are the calls that ran.
            int run = 0;
            ScriptRegionLimits.For(World).Meter = elapsedMs => { run++; return 50.0; };
            LSLSystemAPI bad = ApiFor(host);
            SceneObjectPart other = NewPart("Other", UUID.Random());
            World.AddNewSceneObject(new SceneObjectGroup(other), false);
            LSLSystemAPI good = ApiFor(other);

            for (int i = 0; i < 200; i++)
                Bounded(() => bad.iwMatchString(Slow, Nested, Regex));

            Assert.That(Say.Debug, Has.Count.EqualTo(200), "each call says so once");
            Assert.That(run, Is.LessThan(40), "once the owner's time is used up the pattern is not run");
            Assert.That(bad.iwMatchString("abc", "a.c", Regex), Is.Zero, "nor is an ordinary one of that owner");
            Say.Debug.Clear();
            Assert.That(good.iwMatchString("abc", "a.c", Regex), Is.EqualTo(1));
            Assert.That(Say.Debug, Is.Empty);
            Assert.That(bad.iwMatchString("abc", "b", -2), Is.EqualTo(1), "a match type without a pattern of the script's is not charged");
        }

        [Test]
        public void AnotherThreadCanReadThePrimsInventoryWhileASearchIsMatching()
        {
            Inventory(host, 2000, new string('a', 14) + "!");   // a millisecond or so each, well under a match's limit on a slow machine
            LSLSystemAPI api = ApiFor(host);
            api.NotecardSearchBudget = TimeSpan.FromSeconds(30);
            // The allowances read their clock once before the first name is matched: that says the search has got so far.
            ManualResetEventSlim matching = new ManualResetEventSlim();
            ScriptRegionLimits.For(World).Clock = () => { matching.Set(); return 1_000_000; };
            Thread search = new Thread(() => api.iwSearchInventory(-1, Nested, Regex)) { IsBackground = true };
            search.Start();
            Assert.That(matching.Wait(LimitMs), Is.True, "the setup: the search started");
            Thread.Sleep(100);

            bool free = false;
            while (!free && search.IsAlive)
            {
                if (Monitor.TryEnter(host.TaskInventory))
                {
                    free = search.IsAlive;
                    Monitor.Exit(host.TaskInventory);
                }
                else
                {
                    Thread.Sleep(10);
                }
            }

            Assert.That(free, Is.True, "the inventory can be had while the names are being matched");
            Assert.That(search.Join(60_000), Is.True, "the search did not end within its time limit");
        }

        [Test]
        public void TheRegionStopsWithAScriptThatKeepsMakingSuchACall()
        {
            CrossingRegion region = new CrossingRegion(2000, "pattern");
            region.RezObject(UUID.Random(), UUID.Random(),
                "default { state_entry() { while (TRUE) { iwMatchString(\"" + Slow + "\", \"" + Nested + "\", IW_MATCH_REGEX); llRegionSay(7, \"returned\"); } } }");
            region.StartScripts(ScriptStartFlags.None);
            Assert.That(region.WaitFor("returned", 30_000), Is.True, "the call returns to the script; the engine said: " + region.LogText());

            Thread stop = new Thread(() => region.Engine.RemoveRegion(region.Scene)) { IsBackground = true };
            stop.Start();

            Assert.That(stop.Join(LimitMs), Is.True, "the script engine stops");
            region.Dispose();   // only when it did stop: a second stop of an engine that did not would wait for ever
        }

        [Test]
        public void APatternLongerThanTheLongestTakenIsRefused()
        {
            LSLSystemAPI api = ApiFor(host);
            string longest = new string('a', 2048);

            Assert.That(api.iwMatchString(longest, longest, Regex), Is.EqualTo(1));
            Assert.That(Say.Debug, Is.Empty);
            Assert.That(api.iwMatchString(longest + "a", longest + "a", Regex), Is.Zero);
            Assert.That(api.iwMatchString(longest + "a", longest + "a", CountRegex), Is.Zero);
            Assert.That(Say.Debug, Has.Count.EqualTo(2).And.All.EqualTo("iwMatchString: the pattern is too long"));
            Assert.That(api.iwMatchString(longest + "a", longest + "a", -1), Is.EqualTo(1), "the other match types have no such length");
        }

        [Test]
        public void APatternThatIsSlowToMakeAndLongerThanTheLongestTakenIsNotMade()
        {
            LSLSystemAPI api = ApiFor(host);
            string pattern = "(?i)" + string.Concat(Enumerable.Repeat("[\u0100-\uFFF0]", 10_000));   // seconds to make
            Stopwatch clock = Stopwatch.StartNew();

            Assert.That(Bounded(() => api.iwMatchString("abc", pattern, Regex)), Is.Zero);
            Assert.That(clock.ElapsedMilliseconds, Is.LessThan(1_000));
        }

        // ---- what a script could notice before and notices still

        [TestCase("abc", "abc", Regex, 1)]
        [TestCase("abc", "a.c", Regex, 1)]
        [TestCase("abc", "b", Regex, 0)]
        [TestCase("abc", ".*b.*", Regex, 1)]
        [TestCase("ab", "a|b", Regex, 1)]              // the anchors are put around the whole text of the pattern, so each of the two has one
        [TestCase("xyz", "a|z", Regex, 1)]
        [TestCase("b", "a*", Regex, 0)]
        [TestCase("abc", "(?i)ABC", Regex, 1)]
        [TestCase("aa", "(a)\\1", Regex, 1)]
        [TestCase("abc", "a(?=bc).*", Regex, 1)]
        [TestCase("aaa", "a", CountRegex, 3)]
        [TestCase("aaa", "a*", CountRegex, 2)]
        [TestCase("abc", "x*", CountRegex, 4)]
        [TestCase("bbb", "\\G", CountRegex, 1)]
        [TestCase("aab", "\\Ga", CountRegex, 2)]
        [TestCase("abab", "(?<=a)b", CountRegex, 2)]
        [TestCase("ABab", "(?i)ab", CountRegex, 2)]
        [TestCase("abc", "z", CountRegex, 0)]
        [TestCase("", "", Regex, 0)]
        [TestCase("", "", CountRegex, 0)]
        [TestCase("abc", "", Regex, 0)]
        [TestCase("", "a*", CountRegex, 0)]
        [TestCase("", "", -1, 1)]
        [TestCase("abcabc", "ca", -2, 1)]
        [TestCase("abc", "abc", -1, 1)]
        [TestCase("abc", "ab", 0, 1)]
        [TestCase("abc", "bc", 1, 1)]
        [TestCase("a.a.a", ".", 3, 2)]
        [TestCase("abc", "a", 7, 0)]
        public void AnOrdinaryPatternAnswersAsItDid(string text, string pattern, int matchType, int expected)
        {
            Assert.That(ApiFor(host).iwMatchString(text, pattern, matchType), Is.EqualTo(expected));
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void OrdinarySearchesAnswerAsTheyDid()
        {
            host.Name = "door";
            host.Description = "front door";
            host.ParentGroup.RootPart.LinkNum = 1;
            Inventory(host, 2, "card ");
            Links(2, i => "lamp " + i);
            Outfits("red coat", "blue coat", "red hat");
            LSLSystemAPI api = ApiFor(host);

            Assert.That(api.iwSearchInventory(-1, "card \\d", Regex).Data, Is.EqualTo(new object[] { "card 0", "card 1" }));
            Assert.That(api.iwSearchInventory((int)AssetType.Object, "card \\d", Regex).Data, Is.Empty);
            Assert.That(api.iwSearchLinksByName("lamp .", Regex, 1).Length, Is.EqualTo(2));
            Assert.That(api.iwSearchLinksByDesc(".* door", Regex, 0).Data, Is.EqualTo(new object[] { 1, "front door" }));
            Assert.That(OutfitSearch(api, "red .*").Data, Is.EqualTo(new object[] { "red coat", "red hat" }));
            api.botSearchBotOutfits("coat", 1, 1, 1);
            Assert.That(((LSLList)Engine.SysReturns.Last().Value).Data, Is.EqualTo(new object[] { "blue coat" }));
            Assert.That(Say.Debug, Is.Empty);
        }

        [TestCase(Regex)]
        [TestCase(CountRegex)]
        public void AnInvalidPatternThrowsAsItDid(int matchType)
        {
            Assert.That(() => ApiFor(host).iwMatchString("abc", "(", matchType), Throws.InstanceOf<ArgumentException>());
        }

        // ---- iwReplaceString

        [Test]
        public void AReplacementThatWouldMakeAResultOverOneMebibyteIsRefused()
        {
            LSLSystemAPI api = ApiFor(host);
            string text = new string('a', 60_000);

            Assert.That(api.iwReplaceString(text, "a", new string('b', 1024)), Is.SameAs(text), "the text unchanged");
            Assert.That(Say.Debug, Is.EqualTo(new[] { "iwReplaceString: the result would be too long" }));
        }

        [Test]
        public void AReplacementUpToOneMebibyteIsMadeAsBefore()
        {
            LSLSystemAPI api = ApiFor(host);
            string b = new string('b', 1024);

            Assert.That(api.iwReplaceString(new string('a', 1024), "a", b).Length, Is.EqualTo(1 << 20));
            Assert.That(api.iwReplaceString("aXa", "a", "bb"), Is.EqualTo("bbXbb"));
            Assert.That(api.iwReplaceString("aaaa", "aa", "b"), Is.EqualTo("bb"));
            string longText = new string('a', (1 << 20) + 10);
            Assert.That(api.iwReplaceString(longText, "a", "b"), Is.EqualTo(new string('b', (1 << 20) + 10)), "a result no longer than the text is made");
            Assert.That(Say.Debug, Is.Empty);
        }
    }
}
