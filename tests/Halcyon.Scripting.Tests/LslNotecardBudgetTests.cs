using System;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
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
    /// The time bound of <c>llFindNotecardTextCount</c> and <c>llFindNotecardTextSync</c> (the independent review of brief 105 batch S1-2, finding B2): the search's budget holds for the whole call, not
    /// between lines: a notecard of one 60,000-character line and a pattern whose every match costs half a millisecond held the engine thread for 30 seconds, because the clock was read only at the end of a
    /// line and each match was well under the 50 ms limit of a single match. The clock is now read after every match, a match is given the time that remains, and the matches counted are capped.
    /// </summary>
    [TestFixture]
    public class LslNotecardBudgetTests : LslGapFixture
    {
        /// <summary>The review's pattern: each match scans the rest of the line for a q that is not there before settling for one character.</summary>
        private const string Slow = "(?:.*q)?.";

        private SceneObjectPart host;
        private long now;

        [SetUp]
        public void SetUpHost()
        {
            now = 1_000_000;
            ScriptRegionLimits.For(World).Clock = () => now;
            // What a call is charged is a function of what it did, not of how busy the machine was: a search that ran into its budget used the budget (250 ms, whatever the wait for the processor added
            // to the wall clock), and a short one a sliver, so that a thread descheduled in the middle of an ordinary call is not charged for the wait (600 of those in a second would be a refusal).
            ScriptRegionLimits.For(World).Meter = elapsedMs => elapsedMs >= 200 ? 250.0 : Math.Min(elapsedMs, 0.05);
            host = SceneUtil.RandomSOP("Root", 1);
            host.OwnerID = Owner;
            World.AddNewSceneObject(new SceneObjectGroup(host), false);
        }

        private static byte[] Notecard(string text)
        {
            return Encoding.UTF8.GetBytes("Linden text version 2\n{\nLLEmbeddedItems version 1\n{\ncount 0\n}\nText length " + Encoding.UTF8.GetByteCount(text) + "\n" + text + "}\n");
        }

        private LSLSystemAPI Held(string text)
        {
            UUID asset = UUID.Random();
            host.Inventory.AddInventoryItem(new TaskInventoryItem { ItemID = UUID.Random(), Name = "card", Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, AssetID = asset }, false, false);
            NotecardCache.Cache(asset, Notecard(text));
            return ApiFor(host);
        }

        /// <summary>The count a <c>dataserver</c> event carried, and how long the call took.</summary>
        private (int Count, long Ms) Count(LSLSystemAPI api, string pattern)
        {
            Engine.PostedObjectEvents.Clear();
            Say.Debug.Clear();
            Stopwatch sw = Stopwatch.StartNew();
            string handle = api.llFindNotecardTextCount("card", pattern, new LSLList());
            long took = sw.ElapsedMilliseconds;
            Assert.That(handle, Is.Not.EqualTo(UUID.Zero.ToString()));
            Assert.That(Engine.PostedObjectEvents, Has.Count.EqualTo(1), "one dataserver event, whatever the search found");
            Assert.That(Engine.PostedObjectEvents[0].Event.EventName, Is.EqualTo("dataserver"));
            Assert.That(Engine.PostedObjectEvents[0].Event.Params[0], Is.EqualTo(handle));
            return (int.Parse((string)Engine.PostedObjectEvents[0].Event.Params[1]), took);
        }

        // ---- llFindNotecardTextCount: the review's probe

        [TestCase(20000)]
        [TestCase(60000)]
        public void ACountOnOneLongLineStopsAtTheBudgetAndSaysSo(int length)
        {
            LSLSystemAPI api = Held(new string('a', length));

            var (count, took) = Count(api, Slow);

            // The budget is 250 ms and the search that ran into it ends within a match or two of it, so the wall time is the budget and what a loaded machine adds. The bound is only there to tell that
            // from the review's 3.7 s for 20,000 characters and 30.4 s for 60,000 (a count with no budget at all), so it is wide (a loaded machine adds tens of milliseconds, the bug seconds); the count and the message below are what show that the budget ended it.
            Assert.That(took, Is.LessThan(2500), "the review measured 3.7 s for 20,000 characters and 30.4 s for 60,000; the budget is 250 ms");
            Assert.That(count, Is.GreaterThan(0).And.LessThan(length), "the matches counted before the budget ran out");
            Assert.That(Say.Debug, Has.Count.EqualTo(1));
            Assert.That(Say.Debug[0], Is.EqualTo("llFindNotecardTextCount: the search took too long, the count is partial"));
        }

        [Test]
        public void ASearchThatFitsTheBudgetIsNotCutAndSaysNothing()
        {
            LSLSystemAPI api = Held("cat cat\ndog\ncat");

            var (count, _) = Count(api, "cat");

            Assert.That(count, Is.EqualTo(3));
            Assert.That(Say.Debug, Is.Empty);
        }

        [TestCase("cat", "cat cat\ndog\ncat")]
        [TestCase("a*", "baab\n\naaa\nb")]
        [TestCase("^a", "aaa\nabc\nba")]
        [TestCase("(?<=a)b", "ab ab\nbb\nab")]
        [TestCase("\\b", "one two\nthree")]
        [TestCase(".", "tabé 😀 x")]
        [TestCase("$", "x\ny\n")]
        public void TheCountIsWhatTheRegexEngineCountsMatchByMatch(string pattern, string text)
        {
            LSLSystemAPI api = Held(text);
            Regex regex = new Regex(pattern, RegexOptions.CultureInvariant);
            int expected = 0;
            int lines = NotecardCache.GetLines(NotecardAssetOf("card"));
            for (int row = 0; row < lines; row++)
                expected += regex.Matches(NotecardCache.GetLine(NotecardAssetOf("card"), row, 0, int.MaxValue / 2)).Count;

            Assert.That(Count(api, pattern).Count, Is.EqualTo(expected), pattern);
        }

        private UUID NotecardAssetOf(string name)
        {
            return host.TaskInventory.Values.First(i => i.Name == name).AssetID;
        }

        [Test]
        public void TheMatchesCountedAreCapped()
        {
            LSLSystemAPI api = Held(new string('a', 5000));
            api.NotecardCountMaxMatches = 1000;

            var (count, _) = Count(api, "a");

            Assert.That(count, Is.EqualTo(1000));
            Assert.That(Say.Debug, Has.Count.EqualTo(1));
            Assert.That(Say.Debug[0], Is.EqualTo("llFindNotecardTextCount: too many matches, the count stops at 1000"));
        }

        [Test]
        public void ThePatternTimeoutStillEndsTheCountWithAMessage()
        {
            LSLSystemAPI api = Held(new string('a', 5000) + "!");

            // no bound on the wall time: the pattern is catastrophic by construction (2^5000 ways to fail), so without its match timeout the call would not end at all, and the call's ending is the assertion
            Count(api, "(a+)+$");

            Assert.That(Say.Debug, Has.Count.EqualTo(1));
            Assert.That(Say.Debug[0], Does.Contain("took too long"));
        }

        // ---- the whole call: a match is given the time that remains

        [Test]
        public void AMatchIsGivenTheTimeThatRemainsNotAFlatFiftyMilliseconds()
        {
            // One match that takes forever: its limit is the budget's end, not 50 ms past it. What a wall clock would say here (the call took under 45 ms) depends on the machine; what the call says does not:
            // a match that is stopped at the time that remains of a 10 ms budget (the matcher is made again with that limit) ends the call as "the search took too long", and one stopped at the pattern's own
            // 50 ms limit, the flat limit this test is against, as "the pattern took too long". The pattern is catastrophic by construction, so it is stopped at either limit however fast the machine is.
            LSLSystemAPI api = Held(new string('a', 5000) + "!");
            api.NotecardSearchBudget = TimeSpan.FromMilliseconds(10);

            for (int i = 0; i < 3; i++)
            {
                Count(api, "(a+)+$");

                Assert.That(Say.Debug, Has.Count.EqualTo(1));
                Assert.That(Say.Debug[0], Is.EqualTo("llFindNotecardTextCount: the search took too long, the count is partial"), "10 ms of budget, and the one match that overruns it is stopped at the budget");
            }
        }

        // ---- llFindNotecardTextSync

        private (LSLList Found, long Ms) Find(LSLSystemAPI api, string pattern, int start, int count)
        {
            Say.Debug.Clear();
            Stopwatch sw = Stopwatch.StartNew();
            LSLList found = api.llFindNotecardTextSync("card", pattern, start, count, new LSLList());
            return (found, sw.ElapsedMilliseconds);
        }

        [Test]
        public void ASyncSearchIsBoundedByTheBudgetToo()
        {
            LSLSystemAPI api = Held(new string('a', 60000));

            var (found, took) = Find(api, Slow, 0, 64);

            Assert.That(took, Is.LessThan(1000));
            Assert.That(found.Length, Is.EqualTo(64 * 3), "the first 64 matches come well inside the budget");
        }

        [Test]
        public void ASyncSearchThatSkipsMillionsOfMatchesStopsAtTheBudgetWithWhatItHas()
        {
            LSLSystemAPI api = Held(new string('a', 60000));

            var (found, took) = Find(api, Slow, 50000, 64);

            Assert.That(took, Is.LessThan(1000), "skipping is matching: it is bounded like the rest");
            Assert.That(found.Length, Is.Zero, "the budget ran out before the skip was done");
            Assert.That(Say.Debug, Has.Count.EqualTo(1));
            Assert.That(Say.Debug[0], Is.EqualTo("llFindNotecardTextSync: the search took too long"));
        }

        [Test]
        public void ASyncSearchGivesWhatItFoundBeforeTheBudgetRanOut()
        {
            LSLSystemAPI api = Held(new string('a', 60000));
            api.NotecardSearchBudget = TimeSpan.FromMilliseconds(20);

            var (found, took) = Find(api, Slow, 0, 64);
            Assert.That(found.Length % 3, Is.Zero, "whole triplets");

            api.NotecardSearchBudget = TimeSpan.FromMilliseconds(5);
            (found, took) = Find(api, Slow, 100, 64);
            Assert.That(took, Is.LessThan(200));
            Assert.That(found.Length / 3, Is.LessThanOrEqualTo(64));
        }

        [Test]
        public void ASyncSearchInAnOrdinaryNotecardIsUnchanged()
        {
            LSLSystemAPI api = Held("the cat sat\non the mat\nwith a cat");

            var (found, _) = Find(api, "cat", 0, 10);

            Assert.That(found.Data, Is.EqualTo(new object[] { 0, 4, 3, 2, 7, 3 }));
            Assert.That(Say.Debug, Is.Empty);
            (found, _) = Find(api, "at", 2, 2);
            Assert.That(found.Data, Is.EqualTo(new object[] { 1, 8, 2, 2, 8, 2 }));
        }

        // ---- the re-verification: the calls are rate limited by the time they use

        private int SlowCallsUntilRefused(LSLSystemAPI api, int most)
        {
            int served = 0;
            for (int i = 0; i < most; i++)
            {
                Say.Debug.Clear();
                if (i % 2 == 0)
                    api.llFindNotecardTextCount("card", Slow, new LSLList());
                else
                    api.llFindNotecardTextSync("card", Slow, 100000, 64, new LSLList());   // skipping matches uses the whole budget, as a count does (64 matches alone take 30 to 80 ms)
                if (Say.Debug.Any(m => m.Contains("too many calls")))
                    return served;
                served++;
            }
            return served;
        }

        [Test]
        public void AnOwnerWhoSearchesInALoopIsHeldToAFractionOfTheScriptThread()
        {
            LSLSystemAPI api = Held(new string('a', 60000));

            Stopwatch sw = Stopwatch.StartNew();
            int served = SlowCallsUntilRefused(api, 12);
            long took = sw.ElapsedMilliseconds;

            Assert.That(served, Is.InRange(2, 6), "a burst of a few calls that each use their whole budget, then refused with the clock still");
            Assert.That(took, Is.LessThan(2000), "the review measured eight such calls in a row at 1336 ms and more");
            now += 1_000;
            Assert.That(SlowCallsUntilRefused(api, 12), Is.InRange(1, 2), "a second later the owner's cap has a quarter of a second back and the pool and the share a little more: about one more call (a call admitted with a little time left may overrun it)");
        }

        [Test]
        public void ARefusedSearchAnswersNullKeyOrAnEmptyListWithOneMessage()
        {
            LSLSystemAPI api = Held(new string('a', 60000));
            SlowCallsUntilRefused(api, 12);

            Say.Debug.Clear();
            Assert.That(api.llFindNotecardTextCount("card", Slow, new LSLList()), Is.EqualTo(UUID.Zero.ToString()));
            Assert.That(Say.Debug, Is.EqualTo(new[] { "llFindNotecardTextCount: too many calls, wait a moment" }));
            Say.Debug.Clear();
            Assert.That(api.llFindNotecardTextSync("card", Slow, 0, 64, new LSLList()).Length, Is.Zero);
            Assert.That(Say.Debug, Is.EqualTo(new[] { "llFindNotecardTextSync: too many calls, wait a moment" }));
        }

        [Test]
        public void OrdinarySearchesAreNotHeldBack()
        {
            LSLSystemAPI api = Held("cat cat\ndog\ncat");

            for (int i = 0; i < 300; i++)
            {
                Assert.That(api.llFindNotecardTextSync("card", "cat", 0, 10, new LSLList()).Length, Is.EqualTo(9));
                Assert.That(api.llFindNotecardTextCount("card", "cat", new LSLList()), Is.Not.EqualTo(UUID.Zero.ToString()));
            }
            Assert.That(Say.Debug, Is.Empty, "600 cheap calls inside the same second");
        }

        [Test]
        public void ThreeOwnersLoopingDoNotKeepAnotherOwnerFromSearching()
        {
            LSLSystemAPI[] apis = new LSLSystemAPI[3];
            for (int i = 0; i < 3; i++)
            {
                SceneObjectPart h = SceneUtil.RandomSOP("Root", 1);
                h.OwnerID = UUID.Random();
                World.AddNewSceneObject(new SceneObjectGroup(h), false);
                UUID a = UUID.Random();
                h.Inventory.AddInventoryItem(new TaskInventoryItem { ItemID = UUID.Random(), Name = "card", Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, AssetID = a }, false, false);
                NotecardCache.Cache(a, Notecard(new string('a', 60000)));
                apis[i] = ApiFor(h);
            }
            LSLSystemAPI honest = Held("cat\ndog");

            int honestServed = 0;
            for (int second = 0; second < 6; second++)
            {
                now += 1_000;
                foreach (LSLSystemAPI hog in apis)
                    for (int k = 0; k < 3; k++)
                        hog.llFindNotecardTextSync("card", Slow, 0, 64, new LSLList());
                Say.Debug.Clear();
                honest.llFindNotecardTextSync("card", "cat", 0, 10, new LSLList());
                if (Say.Debug.Count == 0)
                    honestServed++;
            }

            Assert.That(honestServed, Is.EqualTo(6), "an owner that searches a little is served whatever the others do");
        }

        [Test]
        public void CountsOfANotecardTheEngineDoesNotHoldAreAdmittedAtTheirFullBudgetWhileTheyAreInFlight()
        {
            UUID asset = UUID.Random();
            host.Inventory.AddInventoryItem(new TaskInventoryItem { ItemID = UUID.Random(), Name = "far", Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, AssetID = asset }, false, false);
            LSLSystemAPI api = ApiFor(host);

            int admitted = 0;
            for (int i = 0; i < 20; i++)
                if (api.llFindNotecardTextCount("far", "cat", new LSLList()) != UUID.Zero.ToString())
                    admitted++;

            Assert.That(admitted, Is.InRange(1, 5), "the charge of a count lands in the asset callback; until then each counts at the full 250 ms budget, so a burst of a second's worth is all that gets in");
        }
    }
}
