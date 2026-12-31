// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// What a condition of each type counts as true, through the real compiler and VM (docs/lsl-coverage.md, "What a condition counts as true"). Halcyon has one rule for a key and a string:
    /// true when the text is not empty and is not the null key's text, whatever the text is.
    /// </summary>
    [TestFixture]
    public class LslTruthRuleTests : LslGapFixture
    {
        private const string NullKeyText = "00000000-0000-0000-0000-000000000000";
        private const string AnyKeyText = "a2e76fcd-9360-4f6d-a924-000000000003";

        private int Truth(string declaration)
        {
            object[] g = Run("integer r; default { state_entry() { " + declaration + " if (v) r = 1; else r = 2; } }").ScriptState.Globals;
            return (int)g[0];
        }

        [TestCase("integer v = 0;", 2)]
        [TestCase("integer v = -1;", 1)]
        [TestCase("float v = 0.0;", 2)]
        [TestCase("float v = 0.5;", 1)]
        [TestCase("vector v = ZERO_VECTOR;", 2)]
        [TestCase("vector v = <0.0, 0.0, 0.1>;", 1)]
        [TestCase("rotation v = ZERO_ROTATION;", 2)]
        [TestCase("rotation v = <0.0, 0.0, 0.0, 0.0>;", 1)]
        [TestCase("list v = [];", 2)]
        [TestCase("list v = [0];", 1)]
        public void ANumberAVectorARotationAndAListAreTrueWhenTheyAreNotTheZeroOrEmptyValue(string declaration, int expected)
        {
            Assert.That(Truth(declaration), Is.EqualTo(expected), declaration);
        }

        [TestCase("string v = \"\";", 2)]
        [TestCase("string v = \"0\";", 1)]
        [TestCase("string v = \" \";", 1)]
        [TestCase("string v = \"" + NullKeyText + "\";", 2)]
        [TestCase("string v = \"" + AnyKeyText + "\";", 1)]
        public void AStringIsTrueWhenItIsNotEmptyAndNotTheNullKeysText(string declaration, int expected)
        {
            Assert.That(Truth(declaration), Is.EqualTo(expected), declaration);
        }

        [TestCase("key v = \"\";", 2)]
        [TestCase("key v = NULL_KEY;", 2)]
        [TestCase("key v = \"" + AnyKeyText + "\";", 1)]
        [TestCase("key v = \"abc\";", 1)]
        public void AKeyIsTrueWhenItIsNotEmptyAndNotTheNullKeyWhetherOrNotItsTextIsAKey(string declaration, int expected)
        {
            Assert.That(Truth(declaration), Is.EqualTo(expected), declaration);
        }
    }
}
