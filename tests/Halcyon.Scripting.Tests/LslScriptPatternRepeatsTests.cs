// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Linq;
using System.Text;
using Halcyon.Framework;
using Halcyon.Phlox.Types;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// What every function that makes a regular expression from a script's text does with it besides matching in bounded time: a pattern whose counted repeats multiply to too much is not run (the
    /// library does not read the clock while a counted group goes round without consuming anything), and the making of an expression is asked of the owner's share of script time and charged to it.
    /// </summary>
    [TestFixture]
    public partial class LslScriptPatternRepeatsTests : LslGapFixture
    {
        /// <summary>Over the limit, and small enough that running it takes no time worth the name: 100 times 200.</summary>
        private const string TooMuch = "(?:(?:a?b?){100}){200}";

        private const string Refusal = ": the pattern repeats too much";

        private SceneObjectPart host;
        private long now;
        private int charges;

        [SetUp]
        public void SetUpHost()
        {
            host = SceneUtil.RandomSOP("a", 1);
            host.OwnerID = Owner;
            World.AddNewSceneObject(new SceneObjectGroup(host), false);
            now = 1_000_000;
            charges = 0;
            ScriptRegionLimits.For(World).Clock = () => now;
            // What a call is charged does not depend on how busy the machine is; every charge is counted.
            ScriptRegionLimits.For(World).Meter = elapsedMs => { charges++; return 0.05; };
        }

        private LSLSystemAPI Held(string text)
        {
            UUID asset = UUID.Random();
            host.Inventory.AddInventoryItem(new TaskInventoryItem { ItemID = UUID.Random(), Name = "card", Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, AssetID = asset }, false, false);
            NotecardCache.Cache(asset, Encoding.UTF8.GetBytes("Linden text version 2\n{\nLLEmbeddedItems version 1\n{\ncount 0\n}\nText length " + Encoding.UTF8.GetByteCount(text) + "\n" + text + "}\n"));
            return ApiFor(host);
        }

        private void AssertRefused(string function)
        {
            Assert.That(Say.Debug, Is.EqualTo(new[] { function + Refusal }));
            Say.Debug.Clear();
        }

        [TestCase(TooMuch)]
        [TestCase("(?:a?){1001}")]
        [TestCase("((a?){40}){40}")]
        [TestCase("(?:a?){40,}(?:b?){40,50}")]                 // one after another counts as well: it is safe to count too much
        [TestCase("(?x)(?:a?) #c\n {2000}")]                   // a count may stand apart from its group
        [TestCase("(?:a?)(?#]){2000}")]
        [TestCase("(a?)\\1{2000}")]                            // a back reference may be empty
        [TestCase("\\b{600}\\b{600}")]
        [TestCase("(a?){0}((b?){40}){40}")]                    // no count brings the product back down
        [TestCase("(?:a?){0001001}")]
        [TestCase("(?:a?){2147483647}")]
        [TestCase("(?:(?:a?){2147483647}){2147483647}")]
        public void APatternThatRepeatsTooMuchIsNotRun(string pattern)
        {
            LSLSystemAPI api = ApiFor(host);

            Assert.That(api.iwMatchString("a", pattern, 2), Is.Zero);
            AssertRefused("iwMatchString");
            Assert.That(api.iwMatchString("a", pattern, 4), Is.Zero);
            AssertRefused("iwMatchString");
        }

        [TestCase("(?:a?){1000}a", "a")]
        [TestCase("[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12},[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}",
            "0f8fad5b-d9cb-469f-a165-70867728950e,7c9e6679-7425-40de-944b-e07fc1f90ae7")]
        [TestCase("[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}", "0f8fad5b-d9cb-469f-a165-70867728950e")]
        [TestCase("\\d{4}-\\d{2}-\\d{2}T\\d{2}:\\d{2}:\\d{2}(\\.\\d{1,6})?Z", "2000-01-02T03:04:05.123456Z")]
        [TestCase("((25[0-5]|2[0-4]\\d|1?\\d?\\d)\\.){3}(25[0-5]|2[0-4]\\d|1?\\d?\\d)", "192.168.10.255")]
        [TestCase("x{2000}|a", "a")]
        [TestCase(".{0,2000}a\\w{0,2000}\\s{0,2000}", "a")]
        [TestCase("a(?:b?){0,100000}", "a")]                   // only the least number of turns is what the library cannot be stopped in
        public void AnOrdinaryCountedPatternIsRun(string pattern, string text)
        {
            Assert.That(ApiFor(host).iwMatchString(text, pattern, 2), Is.EqualTo(1));
            Assert.That(Say.Debug, Is.Empty);
        }

        [TestCase("(?:a?){2000}(")]
        [TestCase("(?:a?){99999999999}")]
        public void AnInvalidPatternThatAlsoRepeatsTooMuchThrowsAsAnInvalidOne(string pattern)
        {
            Assert.That(() => ApiFor(host).iwMatchString("a", pattern, 2), Throws.InstanceOf<ArgumentException>());
        }

        [TestCase("iwSearchInventory")]
        [TestCase("iwSearchLinkInventory")]
        [TestCase("iwSearchLinksByName")]
        [TestCase("iwSearchLinksByDesc")]
        [TestCase("botSearchBotOutfits")]
        public void TheSearchesDoNotRunOneEither(string function)
        {
            host.ParentGroup.RootPart.LinkNum = 1;
            host.Description = "a";
            host.Inventory.AddInventoryItem(new TaskInventoryItem { ItemID = UUID.Random(), Name = "a", Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, AssetID = UUID.Random() }, false, false);
            IBotManagerWith("a");
            LSLSystemAPI api = ApiFor(host);

            LSLList found;
            switch (function)
            {
                case "iwSearchInventory": found = api.iwSearchInventory(-1, TooMuch, 2); break;
                case "iwSearchLinkInventory": found = api.iwSearchLinkInventory(1, -1, TooMuch, 2); break;
                case "iwSearchLinksByName": found = api.iwSearchLinksByName(TooMuch, 2, 0); break;
                case "iwSearchLinksByDesc": found = api.iwSearchLinksByDesc(TooMuch, 2, 0); break;
                default:
                    api.botSearchBotOutfits(TooMuch, 2, 0, -1);
                    found = (LSLList)Engine.SysReturns.Last().Value;
                    break;
            }

            Assert.That(found.Length, Is.Zero);
            AssertRefused(function);
        }

        private void IBotManagerWith(string outfit)
        {
            var manager = NSubstitute.Substitute.For<Halcyon.Region.Framework.Interfaces.IBotManager>();
            NSubstitute.SubstituteExtensions.Returns(manager.GetBotOutfitsByOwner(NSubstitute.Arg.Any<UUID>()), new System.Collections.Generic.List<string> { outfit });
            World.RegisterModuleInterface(manager);
        }

        // ---- the notecard search

        [Test]
        public void TheNotecardSearchesDoNotRunOne()
        {
            LSLSystemAPI api = Held("a");

            Assert.That(api.llFindNotecardTextSync("card", TooMuch, 0, 1, new LSLList()).Length, Is.Zero);
            AssertRefused("llFindNotecardTextSync");
            Assert.That(api.llFindNotecardTextCount("card", TooMuch, new LSLList()), Is.EqualTo(UUID.Zero.ToString()));
            AssertRefused("llFindNotecardTextCount");
        }

        [Test]
        public void AnInvalidNotecardPatternThatAlsoRepeatsTooMuchIsSaidToBeInvalid()
        {
            LSLSystemAPI api = Held("a");

            api.llFindNotecardTextSync("card", "(?:a?){2000}(", 0, 1, new LSLList());

            Assert.That(Say.Debug, Is.EqualTo(new[] { "llFindNotecardTextSync: the pattern is not a valid regular expression" }));
        }

        // ---- the linkset data searches

        private LSLSystemAPI Store()
        {
            LSLSystemAPI api = ApiFor(host);
            api.llLinksetDataWrite("a", "1");
            host.ParentGroup.LinksetData.PatternMatchTimeout = System.Text.RegularExpressions.Regex.InfiniteMatchTimeout;
            host.ParentGroup.LinksetData.Clock = () => 0;
            return api;
        }

        [Test]
        public void TheLinksetDataSearchesDoNotRunOne()
        {
            LSLSystemAPI api = Store();

            Assert.That(api.llLinksetDataCountFound(TooMuch), Is.Zero);
            AssertRefused("llLinksetDataCountFound");
            Assert.That(api.llLinksetDataFindKeys(TooMuch, 0, -1).Length, Is.Zero);
            AssertRefused("llLinksetDataFindKeys");
            Assert.That(api.llLinksetDataDeleteFound(TooMuch, "").Data, Is.EqualTo(new object[] { 0, 0 }));
            AssertRefused("llLinksetDataDeleteFound");
            Assert.That(api.llLinksetDataCountKeys(), Is.EqualTo(1), "nothing was deleted");
        }

        [Test]
        public void AnInvalidLinksetPatternThatAlsoRepeatsTooMuchStaysSilent()
        {
            Assert.That(Store().llLinksetDataCountFound("(?:a?){2000}("), Is.Zero);
            Assert.That(Say.Debug, Is.Empty);
        }

        // ---- the end of a call's time

        [Test]
        public void ACountNearTheEndOfItsTimeStepsAsTheLibraryDoes()
        {
            LSLSystemAPI api = ApiFor(host);
            api.NotecardSearchBudget = TimeSpan.FromMilliseconds(49);   // less than a match's limit from the start

            int count = 0;
            for (int attempt = 0; attempt < 20; attempt++)   // a busy machine can spend the whole of so short a budget, which answers no match
            {
                Say.Debug.Clear();
                count = api.iwMatchString("a", "\\G", 4);
                if (Say.Debug.Count == 0)
                    break;
            }

            Assert.That(Say.Debug, Is.Empty, "the setup: one attempt was inside its budget");
            Assert.That(count, Is.EqualTo(1), "Regex.Matches counts one");
        }
    }
}
