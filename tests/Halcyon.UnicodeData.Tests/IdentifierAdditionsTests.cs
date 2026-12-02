using System;
using System.Linq;
using NUnit.Framework;

namespace Halcyon.UnicodeData.Tests
{
    /// <summary>
    /// The additions to the account-name profile (ADR 0044 decision 1, amended 2026-11-22): a version-controlled list names what is added to <c>Identifier_Status=Allowed</c> (every <c>Unified_Ideograph</c> of
    /// PropList.txt, and the letters of the small and historic kana blocks), the generator resolves it against files of the same Unicode release, and the result is a table of its own in the generated file: the UTS 39 table
    /// is never touched. Synthetic fixtures; the real files are measured by <c>UnicodeNameDataPinTests</c> in the framework tests.
    /// </summary>
    [TestFixture]
    public class IdentifierAdditionsTests
    {
        private const string PropList = "# PropList-18.0.0.txt\n# Date: 2026-08-07, 16:20:14 GMT\n\n"
            + "0009..000D    ; White_Space # Cc   [5] <control-0009>..<control-000D>\n"
            + "3400..4DBF    ; Unified_Ideograph # Lo [6592] CJK UNIFIED IDEOGRAPH-3400..CJK UNIFIED IDEOGRAPH-4DBF\n"
            + "4E00..9FFF    ; Unified_Ideograph # Lo [20992] CJK UNIFIED IDEOGRAPH-4E00..CJK UNIFIED IDEOGRAPH-9FFF\n"
            + "FA0E..FA0F    ; Unified_Ideograph # Lo   [2] CJK COMPATIBILITY IDEOGRAPH-FA0E..CJK COMPATIBILITY IDEOGRAPH-FA0F\n"
            + "20000..2A6DF  ; Unified_Ideograph # Lo [42720] CJK UNIFIED IDEOGRAPH-20000..CJK UNIFIED IDEOGRAPH-2A6DF\n";

        // ID_Start, with the ranges as DerivedCoreProperties.txt merges them: one range can run across blocks, and unassigned code points are in none.
        private const string Derived = "# DerivedCoreProperties-18.0.0.txt\n# Date: 2026-08-07, 16:19:42 GMT\n\n"
            + "00AD          ; Default_Ignorable_Code_Point # Cf       SOFT HYPHEN\n"
            + "0041..005A    ; ID_Start # Lu  [26] LATIN CAPITAL LETTER A..LATIN CAPITAL LETTER Z\n"
            + "31F0..31FF    ; ID_Start # Lo  [16] KATAKANA LETTER SMALL KU..KATAKANA LETTER SMALL RO\n"
            + "1B000..1B128  ; ID_Start # Lo [297] KATAKANA LETTER ARCHAIC E..KATAKANA LETTER ALTERNATE WI\n"
            + "1B132         ; ID_Start # Lo       HIRAGANA LETTER SMALL KO\n"
            + "1B170..1B2FB  ; ID_Start # Lo [396] NUSHU CHARACTER-1B170..NUSHU CHARACTER-1B2FB\n";

        private const string Additions = "# What is added to the profile.\n\n"
            + "Property ; Unified_Ideograph ; every Han character: a name must not tell a resident their own name has an invalid letter\n"
            + "Letters  ; 31F0..31FF        ; Katakana Phonetic Extensions\n"
            + "Letters  ; 1B000..1B16F      ; the historic and small kana of the Kana Supplement, Kana Extended-A and the Small Kana Extension\n";

        [Test]
        public void APropertyRuleAddsEveryRangeOfThePropertyInTheFileAndNothingElse()
        {
            ProfileAdditions parsed = UnicodeDataGenerator.ResolveAdditions("Property ; Unified_Ideograph ; why\n", PropList, Derived);

            Assert.That(parsed.Ranges, Is.EqualTo(new[] { (0x3400, 0x4DBF), (0x4E00, 0x9FFF), (0xFA0E, 0xFA0F), (0x20000, 0x2A6DF) }), "White_Space is not asked for");
            Assert.That(parsed.PropListVersion, Is.EqualTo("18.0.0"));
            Assert.That(parsed.PropListDate, Is.EqualTo("2026-08-07"));
            Assert.That(parsed.Rules.Single().Characters, Is.EqualTo(6592 + 20992 + 2 + 42720));
        }

        [Test]
        public void ALettersRuleKeepsOnlyTheCharactersOfTheRangeThatAreLettersAndRangesAreMerged()
        {
            ProfileAdditions parsed = UnicodeDataGenerator.ResolveAdditions("Letters ; 31F0..31FF ; a\nLetters ; 1B000..1B16F ; b\n", PropList, Derived);

            // 1B170..1B2FB (Nushu) is outside the asked range, 1B129..1B131 are not letters; 1B000..1B128 and 1B132 are what is left.
            Assert.That(parsed.Ranges, Is.EqualTo(new[] { (0x31F0, 0x31FF), (0x1B000, 0x1B128), (0x1B132, 0x1B132) }));
            Assert.That(parsed.Rules.Select(r => r.Characters), Is.EqualTo(new[] { 16, 297 + 1 }));
        }

        [Test]
        public void ARangeThatCutsALetterRangeInTheMiddleKeepsOnlyWhatIsInsideIt()
        {
            ProfileAdditions parsed = UnicodeDataGenerator.ResolveAdditions("Letters ; 1B010..1B020 ; a\n", PropList, Derived);

            Assert.That(parsed.Ranges, Is.EqualTo(new[] { (0x1B010, 0x1B020) }));
        }

        [Test]
        public void TheResultIsSortedAndOverlappingRulesAreMerged()
        {
            ProfileAdditions parsed = UnicodeDataGenerator.ResolveAdditions(Additions + "Letters ; 1B100..1B10F ; overlaps the one above\n", PropList, Derived);

            Assert.That(parsed.Ranges.Select(r => r.First), Is.Ordered);
            Assert.That(parsed.Ranges, Is.EqualTo(new[] { (0x31F0, 0x31FF), (0x3400, 0x4DBF), (0x4E00, 0x9FFF), (0xFA0E, 0xFA0F), (0x1B000, 0x1B128), (0x1B132, 0x1B132), (0x20000, 0x2A6DF) }));
        }

        [TestCase("Property ; Unified_Ideograph\n", "line 1", TestName = "a rule has to say why")]
        [TestCase("Property ; Unified_Ideograph ; \n", "line 1", TestName = "an empty reason is no reason")]
        [TestCase("\n\nProperty ; Unified_Ideograph ; a ; b\n", "line 3", TestName = "four fields")]
        [TestCase("Script ; Han ; a\n", "line 1", TestName = "a kind it does not know")]
        [TestCase("Property ; Unified_Ideographs ; a\n", "line 1", TestName = "a property the file does not hold")]
        [TestCase("Letters ; 31F0 ; a\n", "line 1", TestName = "a Letters rule is a range")]
        [TestCase("Letters ; 31FF..31F0 ; a\n", "line 1", TestName = "a range that ends before it starts")]
        [TestCase("Letters ; 3040..309F ; a\n", "line 1", TestName = "a range with no letter in it (here the fixture has none)")]
        [TestCase("Letters ; 31F0..31FF ; a\nLetters ; 3400..4DBF ; a\n", "line 2", TestName = "the second rule is the bad one")]
        [TestCase("Letters ; 0000..D800 ; a\n", "line 1", TestName = "a surrogate is not a Unicode scalar value")]
        [TestCase("Property ; Unified_Ideograph ; a\nProperty ; Unified_Ideograph ; again\n", "line 2", TestName = "the same rule twice")]
        public void ARuleItCannotApplyStopsTheGeneratorWithTheLineNumber(string text, string where)
        {
            FormatException e = Assert.Throws<FormatException>(() => UnicodeDataGenerator.ResolveAdditions(text, PropList, Derived));

            Assert.That(e.Message, Does.Contain(where));
        }

        [Test]
        public void AFileWithNoRuleIsRefusedBecauseAnEmptyListIsAMistakeNotAChoice()
        {
            Assert.Throws<FormatException>(() => UnicodeDataGenerator.ResolveAdditions("# nothing\n\n", PropList, Derived));
        }

        [Test]
        public void APropListOfAnotherReleaseThanTheDerivedPropertiesIsRefused()
        {
            FormatException e = Assert.Throws<FormatException>(() => UnicodeDataGenerator.ResolveAdditions(Additions, PropList.Replace("18.0.0", "17.0.0", StringComparison.Ordinal), Derived));

            Assert.That(e.Message, Does.Contain("version"));
        }

        [Test]
        public void APropListWithoutItsVersionAndDateIsRefused()
        {
            Assert.Throws<FormatException>(() => UnicodeDataGenerator.ResolveAdditions(Additions, "3400..4DBF ; Unified_Ideograph # Lo\n", Derived));
        }

        [Test]
        public void TheRenderedFileCarriesTheAdditionsAsATableOfItsOwnAndNamesThemInItsHeader()
        {
            string text = RenderWith(Additions);

            Assert.That(text, Does.Contain("ProfileAdditionRanges"));
            Assert.That(text, Does.Contain("0x3400, 0x4DBF"));
            Assert.That(text, Does.Contain("0x1B132, 0x1B132"));
            Assert.That(text, Does.Contain("PropList.txt (UCD)"));
            Assert.That(text, Does.Contain("PropListDate = \"2026-08-07\""));
            Assert.That(text, Does.Contain("Property Unified_Ideograph"));
            Assert.That(text, Does.Contain("Letters 31F0..31FF"));
            Assert.That(text.Any(c => c > 0x7E || (c < 0x20 && c != '\n')), Is.False, "the generated file is plain ASCII");
            Assert.That(text, Does.Not.Contain("invalid letter"), "the reasons stay in the list; the header names the rules and their counts");
        }

        [Test]
        public void TheUts39TableIsTheSameWithOrWithoutTheAdditions()
        {
            string with = RenderWith(Additions);
            string without = RenderWith(null);

            Assert.That(Table(with), Is.EqualTo(Table(without)));
            Assert.That(without, Does.Contain("ProfileAdditionRanges"));
            Assert.That(without, Does.Not.Contain("0x3400"));
        }

        private static string Table(string t)
        {
            int start = t.IndexOf("IdentifierRanges", StringComparison.Ordinal);
            return t.Substring(start, t.IndexOf("ProfileAdditionRanges", StringComparison.Ordinal) - start);
        }

        [Test]
        public void ARenderIsRefusedWhenThePropListIsOfAnotherReleaseThanTheOtherFiles()
        {
            ProfileAdditions additions = UnicodeDataGenerator.ResolveAdditions(Additions, PropList.Replace("18.0.0", "17.0.0", StringComparison.Ordinal), Derived.Replace("18.0.0", "17.0.0", StringComparison.Ordinal));

            FormatException e = Assert.Throws<FormatException>(() => UnicodeDataGenerator.Render(
                UnicodeDataGenerator.ParseConfusables("# confusables.txt\n# Date: 2026-08-06, 01:05:35 GMT\n# Version: 18.0.0\n\n0030 ;\t004F ;\tMA\t# zero\n"),
                UnicodeDataGenerator.ParseIdentifierStatus("# IdentifierStatus.txt\n# Date: 2026-04-13, 16:55:34 GMT\n# Version: 18.0.0\n\n0027 ; Allowed\n"),
                UnicodeDataGenerator.ParseDefaultIgnorable(Derived), additions));
            Assert.That(e.Message, Does.Contain("version"));
        }

        private static string RenderWith(string additions)
        {
            ProfileAdditions resolved = additions == null ? ProfileAdditions.None : UnicodeDataGenerator.ResolveAdditions(additions, PropList, Derived);
            return UnicodeDataGenerator.Render(
                UnicodeDataGenerator.ParseConfusables("# confusables.txt\n# Date: 2026-08-06, 01:05:35 GMT\n# Version: 18.0.0\n\n0030 ;\t004F ;\tMA\t# zero\n"),
                UnicodeDataGenerator.ParseIdentifierStatus("# IdentifierStatus.txt\n# Date: 2026-04-13, 16:55:34 GMT\n# Version: 18.0.0\n\n0027 ; Allowed\n002D..002E ; Allowed\n"),
                UnicodeDataGenerator.ParseDefaultIgnorable(Derived), resolved);
        }
    }
}
