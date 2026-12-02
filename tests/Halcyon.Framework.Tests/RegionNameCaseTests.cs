using System.Linq;
using Halcyon.Framework.Communications;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// <see cref="RegionDefinitionRules.IsSameName"/>, the test of an update that does not choose a name (ADR 0044, acceptance): the requested name is the stored one after NFC, <b>or differs from it only by case</b>
    /// (the owner's decision of 2026-11-22: a pre-existing look-alike pair could not be re-cased otherwise). The case comparison is the <b>simple</b> case folding: each code point to its own single-code-point
    /// partner, never a mapping that changes the length of the text, so "Strasse" written with U+00DF and "STRASSE" are two names. Non-ASCII letters are written as code points, never as literal characters.
    /// </summary>
    [TestFixture]
    public class RegionNameCaseTests
    {
        private static string U(params int[] codePoints)
        {
            return string.Concat(codePoints.Select(char.ConvertFromUtf32));
        }

        [TestCase("Marlow", "Marlow")]
        [TestCase("Marlow", "MARLOW")]
        [TestCase("MARLOW", "marlow")]
        [TestCase("Marlow Bay", "mArLoW bAy")]
        public void AnIdenticalNameAndAnAsciiRecasingAreTheSameName(string stored, string requested)
        {
            Assert.That(RegionDefinitionRules.IsSameName(stored, requested), Is.True);
        }

        [TestCase("Marlow", "Marlowe")]
        [TestCase("Marlow", "Mar1ow")]
        [TestCase("Marlow", "Marlow ")]
        [TestCase("Marlow Bay", "Marlow-Bay")]
        public void ADifferentNameIsNotTheSameNameWhateverItsCase(string stored, string requested)
        {
            Assert.That(RegionDefinitionRules.IsSameName(stored, requested), Is.False);
        }

        [Test]
        public void ANullOnEitherSideIsNeverTheSameName()
        {
            Assert.That(RegionDefinitionRules.IsSameName(null, "Marlow"), Is.False);
            Assert.That(RegionDefinitionRules.IsSameName("Marlow", null), Is.False);
            Assert.That(RegionDefinitionRules.IsSameName(null, null), Is.False);
        }

        [Test]
        public void ACompositionDifferenceAloneIsStillTheSameNameAndSoIsCasingAcrossIt()
        {
            string composed = "Caf" + U(0xE9);
            string decomposed = "Cafe" + U(0x301);
            Assert.That(RegionDefinitionRules.IsSameName(composed, decomposed), Is.True, "NFC, as before");
            Assert.That(RegionDefinitionRules.IsSameName(composed, "CAFE" + U(0x301)), Is.True, "decomposed capitals are the composed name re-cased");
            Assert.That(RegionDefinitionRules.IsSameName("caf" + U(0xE9), "CAF" + U(0xC9)), Is.True);
            Assert.That(RegionDefinitionRules.IsSameName(composed, "Cafe"), Is.False, "the mark is a letter of the name");
        }

        [Test]
        public void NonAsciiLettersOfEveryScriptCaseFoldByTheirOwnPartner()
        {
            Assert.That(RegionDefinitionRules.IsSameName(U(0x41F, 0x440, 0x438, 0x432, 0x435, 0x442), U(0x41F, 0x420, 0x418, 0x412, 0x415, 0x422)), Is.True, "Cyrillic");
            Assert.That(RegionDefinitionRules.IsSameName(U(0x3B1, 0x3B2, 0x3B3), U(0x391, 0x392, 0x393)), Is.True, "Greek");
            Assert.That(RegionDefinitionRules.IsSameName(U(0xFC, 0x6E, 0x69), U(0xDC, 0x4E, 0x49)), Is.True, "Latin-1");
            Assert.That(RegionDefinitionRules.IsSameName(U(0x10428, 0x10429), U(0x10400, 0x10401)), Is.True, "Deseret, outside the Basic Multilingual Plane: a surrogate pair folds as one letter");
            Assert.That(RegionDefinitionRules.IsSameName(U(0x10428), U(0x10428, 0x10428)), Is.False);
        }

        [Test]
        public void GreekSigmaInTheMiddleAndAtTheEndOfAWordAreOneLetterWithItsCapital()
        {
            string capital = U(0x3A3);
            Assert.That(RegionDefinitionRules.IsSameName(U(0x3C3), capital), Is.True);
            Assert.That(RegionDefinitionRules.IsSameName(U(0x3C2), capital), Is.True, "the final sigma has the same capital");
            Assert.That(RegionDefinitionRules.IsSameName(U(0x3C3), U(0x3C2)), Is.True, "so the three are one letter to a simple fold");
        }

        [Test]
        public void TheSharpSIsNotTwoLettersSoStrasseIsAnotherNameThanStrasse()
        {
            string sharp = "Stra" + U(0xDF) + "e";
            Assert.That(RegionDefinitionRules.IsSameName(sharp, "STRASSE"), Is.False, "a full fold would make them equal; a rename to a different name is checked");
            Assert.That(RegionDefinitionRules.IsSameName(sharp, "Strasse"), Is.False);
            Assert.That(RegionDefinitionRules.IsSameName(sharp, "STRA" + U(0xDF) + "E"), Is.True, "the lower case sharp s has no simple capital, so it stays itself");
            Assert.That(RegionDefinitionRules.IsSameName(sharp, "STRA" + U(0x1E9E) + "E"), Is.True, "the capital sharp s (U+1E9E) is the case partner of U+00DF");
        }

        [Test]
        public void TheTurkishIsAreNotTheEnglishIs()
        {
            string dotlessSmall = U(0x131);
            string dottedCapital = U(0x130);
            Assert.That(RegionDefinitionRules.IsSameName("Is" + dotlessSmall + "k", "ISIK"), Is.False, "the dotless i is not i, so Isik with a dotless i and ISIK are two names");
            Assert.That(RegionDefinitionRules.IsSameName("Is" + dotlessSmall + "k", "Isik"), Is.False);
            Assert.That(RegionDefinitionRules.IsSameName("Isik", "ISIK"), Is.True, "the English pair still folds, whatever the culture of the process");
            Assert.That(RegionDefinitionRules.IsSameName("Istanbul", dottedCapital + "STANBUL"), Is.False, "the dotted capital I is not I");
            Assert.That(RegionDefinitionRules.IsSameName(dottedCapital + "zmir", "izmir"), Is.False);
            Assert.That(RegionDefinitionRules.IsSameName("Is" + dotlessSmall + "k", "IS" + U(0x49) + "K"), Is.False);
            Assert.That(RegionDefinitionRules.IsSameName("Is" + dotlessSmall + "k", "IS" + dotlessSmall + "K"), Is.True, "its own letters re-cased are the same name");
        }

        [Test]
        public void TheCaseFoldDoesNotCrossAScriptOrAMark()
        {
            Assert.That(RegionDefinitionRules.IsSameName("a", U(0x430)), Is.False, "Latin a and Cyrillic a are different letters, which is the look-alike rule's business");
            Assert.That(RegionDefinitionRules.IsSameName("K", U(0x212A)), Is.True, "the Kelvin sign is canonically K, so NFC makes it the same name already");
            Assert.That(RegionDefinitionRules.IsSameName("k", U(0x41A)), Is.False, "Cyrillic Ka is not K");
        }
    }
}
