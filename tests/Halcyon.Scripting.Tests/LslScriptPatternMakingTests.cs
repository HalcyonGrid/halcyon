// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using Halcyon.Phlox.Types;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>The making of an expression in the notecard and linkset data searches: asked of the owner's share of script time before, and charged to it.</summary>
    public partial class LslScriptPatternRepeatsTests
    {
        [Test]
        public void ANotecardSearchAsksForTheOwnersTimeBeforeItMakesTheExpression()
        {
            LSLSystemAPI api = Held("a");
            ScriptRegionLimits.For(World).ChargeThreadTime(Owner, 5_000);

            api.llFindNotecardTextSync("card", "(", 0, 1, new LSLList());
            api.llFindNotecardTextCount("card", "(", new LSLList());

            Assert.That(Say.Debug, Is.EqualTo(new[] { "llFindNotecardTextSync: too many calls, wait a moment", "llFindNotecardTextCount: too many calls, wait a moment" }),
                "an owner with no time left has no expression made: an invalid one is not even found to be invalid");
        }

        [Test]
        public void TheMakingOfANotecardPatternIsCharged()
        {
            LSLSystemAPI api = Held("a");

            api.llFindNotecardTextSync("card", "(", 0, 1, new LSLList());
            Assert.That(charges, Is.EqualTo(1), "llFindNotecardTextSync");
            api.llFindNotecardTextCount("card", "(", new LSLList());
            Assert.That(charges, Is.EqualTo(2), "llFindNotecardTextCount");
        }

        [Test]
        public void ALinksetPatternIsChargedWhenItIsMadeAndNotWhenItIsKept()
        {
            LSLSystemAPI api = Store();

            Assert.That(api.llLinksetDataCountFound("a"), Is.EqualTo(1));
            Assert.That(charges, Is.EqualTo(1));
            Assert.That(api.llLinksetDataCountFound("a"), Is.EqualTo(1));
            Assert.That(charges, Is.EqualTo(1), "the expression the script last used is kept");
            api.llLinksetDataFindKeys("(", 0, -1);
            Assert.That(charges, Is.EqualTo(2), "an invalid one took its making all the same");
        }

        [Test]
        public void AnOwnerWithNoTimeLeftHasNoNewLinksetPatternMade()
        {
            LSLSystemAPI api = Store();
            Assert.That(api.llLinksetDataCountFound("a"), Is.EqualTo(1));
            ScriptRegionLimits.For(World).ChargeThreadTime(Owner, 5_000);

            Assert.That(api.llLinksetDataCountFound("a"), Is.EqualTo(1), "the kept expression costs no making");
            Assert.That(api.llLinksetDataCountFound("."), Is.Zero);
            Assert.That(api.llLinksetDataFindKeys("..", 0, -1).Length, Is.Zero);
            Assert.That(api.llLinksetDataDeleteFound("a|b", "").Data, Is.EqualTo(new object[] { 0, 0 }));
            Assert.That(Say.Debug, Is.EqualTo(new[]
            {
                "llLinksetDataCountFound: too many calls, wait a moment", "llLinksetDataFindKeys: too many calls, wait a moment", "llLinksetDataDeleteFound: too many calls, wait a moment",
            }));
            Assert.That(api.llLinksetDataCountKeys(), Is.EqualTo(1), "nothing was deleted");
        }

        [Test]
        public void AnExpressionMadeAgainWithAShorterLimitDuringAScanIsChargedToo()
        {
            LSLSystemAPI api = Store();
            int reads = 0;
            host.ParentGroup.LinksetData.Clock = () => reads++ == 0 ? 0 : System.Diagnostics.Stopwatch.Frequency * 6 / 1000;   // 4 ms of the scan's 10 are left at the first name

            Assert.That(api.llLinksetDataCountFound("a"), Is.EqualTo(1));
            Assert.That(charges, Is.EqualTo(2), "the expression, and the one with the shorter limit");
        }
    }
}
