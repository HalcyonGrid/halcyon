// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System.Globalization;
using Halcyon.Scripting.LslSyntax;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The function and argument tooltips Halcyon words itself where the generated text says something that is not true here
    /// (<c>SecondLifeTextOverrides.Functions</c> and <c>.Arguments</c>): a figure a text states is the figure the code enforces.
    /// <c>LslSyntaxDocumentTests</c> holds the generic rules (the override differs from the generated text, names nothing of the other grid).
    /// </summary>
    [TestFixture]
    public class LslFunctionTooltipOverrideTests
    {
        [Test]
        public void TheDensityRangeIsTheOneThePhysicsMaterialAccepts()
        {
            string text = SecondLifeTextOverrides.Arguments["llSetPhysicsMaterial.density"];

            Assert.That(text, Does.Contain(Halcyon.Physics.Material.MIN_DENSITY.ToString("0.0", CultureInfo.InvariantCulture)));
            Assert.That(text, Does.Contain(Halcyon.Physics.Material.MAX_DENSITY.ToString("0.0", CultureInfo.InvariantCulture)));
        }

        [Test]
        public void TheAlphaIsHeldToZeroToOneAndNotToAMinimumOfOneTenth()
        {
            Assert.That(SecondLifeTextOverrides.Functions["llSetAlpha"], Does.Not.Contain("0.1").And.Contain("0.0 and 1.0"));
            Assert.That(SecondLifeTextOverrides.Arguments["llSetAlpha.alpha"], Does.Not.Contain("0.1"));
        }

        [Test]
        public void TheChatTooltipsGiveTheRegionsDistancesAndNoLlGetEnvKeyHalcyonLacks()
        {
            foreach (string name in new[] { "llSay", "llShout", "llWhisper" })
                Assert.That(SecondLifeTextOverrides.Functions[name], Does.Not.Contain("llGetEnv"), name + ": llGetEnv has no chat_range, shout_range or whisper_range");
        }

        [Test]
        public void ThePartsOfAStringListHaveNoLimitOfEight()
        {
            foreach (string name in new[] { "llParseString2List", "llParseStringKeepNulls" })
            {
                Assert.That(SecondLifeTextOverrides.Functions[name], Does.Not.Contain("up to 8"), name);
                Assert.That(SecondLifeTextOverrides.Arguments[name + ".separators"], Does.Not.Contain("8"), name);
                Assert.That(SecondLifeTextOverrides.Arguments[name + ".spacers"], Does.Not.Contain("8"), name);
            }
        }
    }
}
