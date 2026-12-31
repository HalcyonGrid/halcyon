// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Halcyon.Framework;
using Halcyon.Phlox.Types;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using LibreMetaverse;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The bound on a script's pattern that grows with the text: an expression that repeats a group is not matched against a text so long that the product of its repeats, its length and the text's is
    /// too much, because what .NET does between two looks at the clock, and the memory it takes, grow with all three.
    /// </summary>
    [TestFixture]
    public class LslScriptPatternWeightTests : LslGapFixture
    {
        private const string Refusal = ": the pattern is too heavy for a text this long";

        /// <summary>A group repeated, in some two hundred characters: harmless on a short text, over the limit on a long one. It matches a run of <c>a</c>.</summary>
        private static readonly string Heavy = "(?:" + new string('q', 200) + "|a)+";

        private static readonly string Long = new string('a', 60_000);

        private SceneObjectPart host;

        [SetUp]
        public void SetUpHost()
        {
            host = SceneUtil.RandomSOP("a", 1);
            host.OwnerID = Owner;
            World.AddNewSceneObject(new SceneObjectGroup(host), false);
            ScriptRegionLimits.For(World).Meter = elapsedMs => 0.05;
        }

        private void AssertRefused(string function)
        {
            Assert.That(Say.Debug, Is.EqualTo(new[] { function + Refusal }));
            Say.Debug.Clear();
        }

        [TestCase(2)]
        [TestCase(4)]
        public void AHeavyPatternIsNotMatchedAgainstALongText(int matchType)
        {
            LSLSystemAPI api = ApiFor(host);

            Assert.That(api.iwMatchString(Long, Heavy, matchType), Is.Zero);
            AssertRefused("iwMatchString");
            Assert.That(api.iwMatchString("aaaa", Heavy, matchType), Is.EqualTo(1), "the same pattern on a short text");
            Assert.That(Say.Debug, Is.Empty);
        }

        /// <summary>Two names, a short one the pattern matches and a long one it is too heavy for: the answer is none, not the short one alone.</summary>
        [TestCase("iwSearchInventory")]
        [TestCase("iwSearchLinkInventory")]
        [TestCase("iwSearchLinksByName")]
        [TestCase("iwSearchLinksByDesc")]
        [TestCase("botSearchBotOutfits")]
        public void ASearchOverOneNameTooLongForThePatternAnswersNothing(string function)
        {
            host.ParentGroup.RootPart.LinkNum = 1;
            host.Description = "aa";
            foreach (string name in new[] { "aa", Long })
                host.Inventory.AddInventoryItem(new TaskInventoryItem { ItemID = UUID.Random(), Name = name, Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, AssetID = UUID.Random() }, false, false);
            SceneObjectPart child = SceneUtil.RandomSOP(Long, 1);
            child.Description = Long;
            child.OwnerID = Owner;
            child.LocalId = 5000;
            host.ParentGroup.AddPart(child);
            host.Name = "aa";
            IBotManager manager = Substitute.For<IBotManager>();
            manager.GetBotOutfitsByOwner(Arg.Any<UUID>()).Returns(new List<string> { "aa", Long });
            World.RegisterModuleInterface<IBotManager>(manager);
            LSLSystemAPI api = ApiFor(host);

            LSLList found;
            switch (function)
            {
                case "iwSearchInventory": found = api.iwSearchInventory(-1, Heavy, 2); break;
                case "iwSearchLinkInventory": found = api.iwSearchLinkInventory(1, -1, Heavy, 2); break;
                case "iwSearchLinksByName": found = api.iwSearchLinksByName(Heavy, 2, 0); break;
                case "iwSearchLinksByDesc": found = api.iwSearchLinksByDesc(Heavy, 2, 0); break;
                default:
                    api.botSearchBotOutfits(Heavy, 2, 0, -1);
                    found = (LSLList)Engine.SysReturns.Last().Value;
                    break;
            }

            Assert.That(found.Length, Is.Zero);
            AssertRefused(function);
        }

        // ---- the notecard search: each line is a text

        private static byte[] Notecard(string text)
        {
            return Encoding.UTF8.GetBytes("Linden text version 2\n{\nLLEmbeddedItems version 1\n{\ncount 0\n}\nText length " + Encoding.UTF8.GetByteCount(text) + "\n" + text + "}\n");
        }

        private UUID Card(string name, string text, bool held)
        {
            UUID asset = UUID.Random();
            host.Inventory.AddInventoryItem(new TaskInventoryItem { ItemID = UUID.Random(), Name = name, Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, AssetID = asset }, false, false);
            if (held)
                NotecardCache.Cache(asset, Notecard(text));
            else
                World.CommsManager.AssetCache.AddAsset(new AssetBase(asset, name, (sbyte)AssetType.Notecard, UUID.Zero.ToString()) { Data = Notecard(text) }, AssetRequestInfo.InternalRequest());
            return asset;
        }

        [Test]
        public void ANotecardSearchWithALineTooLongForThePatternAnswersNothing()
        {
            Card("card", "aa\n" + Long, true);
            LSLSystemAPI api = ApiFor(host);

            Assert.That(api.llFindNotecardTextSync("card", Heavy, 0, 10, new LSLList()).Length, Is.Zero, "not the match of the first line alone");
            AssertRefused("llFindNotecardTextSync");
            Assert.That(api.llFindNotecardTextCount("card", Heavy, new LSLList()), Is.EqualTo(UUID.Zero.ToString()));
            AssertRefused("llFindNotecardTextCount");
            Assert.That(Engine.PostedObjectEvents, Is.Empty);
        }

        [Test]
        public void ACountThatWaitedForTheNotecardAnswersNone()
        {
            Card("far", "aa\n" + Long, false);
            LSLSystemAPI api = ApiFor(host);

            string handle = api.llFindNotecardTextCount("far", Heavy, new LSLList());

            Assert.That(handle, Is.Not.EqualTo(UUID.Zero.ToString()), "the handle is given before the notecard is read");
            Assert.That(() => Engine.PostedObjectEvents.Count, Is.EqualTo(1).After(5000, 10));
            Assert.That(Engine.PostedObjectEvents[0].Event.Params[1], Is.EqualTo("0"), "not the count of the first line alone");
            AssertRefused("llFindNotecardTextCount");
        }

        // ---- the linkset data searches: each name is a text

        [Test]
        public void ALinksetDataSearchWithANameTooLongForThePatternAnswersNothingAndDeletesNothing()
        {
            LSLSystemAPI api = ApiFor(host);
            api.llLinksetDataWrite("aa", "1");
            api.llLinksetDataWrite(new string('a', 30_000), "1");   // over the limit with a pattern of this length from some 50,000 divided by it
            host.ParentGroup.LinksetData.PatternMatchTimeout = System.Text.RegularExpressions.Regex.InfiniteMatchTimeout;
            host.ParentGroup.LinksetData.Clock = () => 0;
            string heavy = "(?:" + new string('q', 400) + "|a)+";

            Assert.That(api.llLinksetDataCountFound(heavy), Is.Zero);
            AssertRefused("llLinksetDataCountFound");
            Assert.That(api.llLinksetDataFindKeys(heavy, 0, -1).Length, Is.Zero);
            AssertRefused("llLinksetDataFindKeys");
            Assert.That(api.llLinksetDataDeleteFound(heavy, "").Data, Is.EqualTo(new object[] { 0, 0 }));
            AssertRefused("llLinksetDataDeleteFound");
            Assert.That(api.llLinksetDataCountKeys(), Is.EqualTo(2), "nothing was deleted");
            Assert.That(api.llLinksetDataCountFound("aa"), Is.EqualTo(2), "and an ordinary search goes on as before");
        }

        // ---- what is never refused by this bound, and ordinary patterns on long texts

        private static string Names(int count)
        {
            return string.Join("|", Enumerable.Range(0, count).Select(i => "name" + i.ToString("d3")));
        }

        [Test]
        public void AnExpressionThatRepeatsNoGroupIsNeverRefusedForTheLengthOfTheText()
        {
            LSLSystemAPI api = ApiFor(host);
            string text = new string(' ', 59_000) + "name007 123, abc,";

            Assert.That(api.iwMatchString(text, Names(250), 4), Is.EqualTo(1), "an alternation of some 2,000 characters");
            Assert.That(api.iwMatchString(text, "\\d+", 4), Is.EqualTo(2));
            Assert.That(api.iwMatchString(text, "[a-z]*,", 4), Is.EqualTo(2));
            Assert.That(api.iwMatchString(text, "(?:name007 )\\d+.*", 4), Is.EqualTo(1), "a group that is not repeated");
            Assert.That(Say.Debug, Is.Empty);
        }

        private static readonly (string Pattern, string Instance)[] Ordinary =
        {
            ("[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}", "0f8fad5b-d9cb-469f-a165-70867728950e"),
            ("[\\w.+-]+@[\\w-]+(\\.[\\w-]+)+", "someone@example.org"),
            ("(\\d{1,3}\\.){3}\\d{1,3}", "192.168.10.255"),
            ("(\\w+,\\s*)*\\w+!", "one, two, three!"),
            ("(foo|bar)+!", "foobarfoo!"),
            ("(\\w+=\\w+;)+", "a=1;b=2;"),
        };

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        [TestCase(4)]
        [TestCase(5)]
        public void AnOrdinaryPatternStillFindsItsTextAtTheEndOfALongOne(int which)
        {
            var (pattern, instance) = Ordinary[which];
            string text = string.Concat(Enumerable.Repeat("- ", 30_000)).Substring(0, 60_000 - instance.Length) + instance;
            LSLSystemAPI api = ApiFor(host);
            api.NotecardSearchBudget = TimeSpan.FromSeconds(10);

            Assert.That(api.iwMatchString(text, pattern, 4), Is.EqualTo(1));
            Assert.That(Say.Debug, Is.Empty);
        }

        /// <summary>A UUID written with a repeated group is weighed like any other repeat: it is matched in texts of some 32,000 characters and refused beyond that.</summary>
        [Test]
        public void AUuidWrittenWithARepeatedGroupIsMatchedUpToSomeThirtyThousandCharacters()
        {
            const string pattern = "[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}";
            const string uuid = "0f8fad5b-d9cb-469f-a165-70867728950e";
            LSLSystemAPI api = ApiFor(host);
            api.NotecardSearchBudget = TimeSpan.FromSeconds(10);

            Assert.That(api.iwMatchString(new string(' ', 32_000) + uuid, pattern, 4), Is.EqualTo(1));
            Assert.That(Say.Debug, Is.Empty);
            Assert.That(api.iwMatchString(new string(' ', 60_000) + uuid, pattern, 4), Is.Zero);
            AssertRefused("iwMatchString");
        }
    }
}
