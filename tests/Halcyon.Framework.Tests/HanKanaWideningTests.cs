using System;
using System.Linq;
using System.Text;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Names;
using Halcyon.Testing;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The Han and Kana widening (ADR 0044 decision 1, amended 2026-11-22; docs/unicode.md): every Unified_Ideograph and the small and historic kana are allowed in an account name. What it changes is what can be typed;
    /// <b>what is the same name does not change</b>, so the pairs of the skeleton data (𠮷田 and 吉田) collide as they always would have, and ADR 0044's condition holds: nothing about an existing name changes.
    /// Code points are written as numbers (<see cref="U"/>) so no test depends on how an editor shows a rare character.
    /// </summary>
    [TestFixture]
    public class HanKanaWideningTests
    {
        private static string U(params int[] codePoints)
        {
            return string.Concat(codePoints.Select(char.ConvertFromUtf32));
        }

        private static int Count(ReadOnlySpan<int> ranges)
        {
            int total = 0;
            for (int i = 0; i < ranges.Length; i += 2)
                total += ranges[i + 1] - ranges[i] + 1;
            return total;
        }

        private static bool InUts39(int codePoint)
        {
            ReadOnlySpan<int> ranges = UnicodeNameData.IdentifierRanges;
            for (int i = 0; i < ranges.Length; i += 2)
            {
                if (codePoint >= ranges[i] && codePoint <= ranges[i + 1])
                    return true;
            }

            return false;
        }

        private static NameGuard Guard(MemoryNameStore store, ConfusablesMode mode = ConfusablesMode.Refuse)
        {
            return new NameGuard(store, new NamePolicySettings { Mode = mode });
        }

        // ---- the data, as measured from the files of Unicode 18.0.0 (counts by an independent script over the four files, not by the code under test) ----

        [Test]
        public void TheUts39TableIsUntouchedByTheWidening()
        {
            Assert.That(UnicodeNameData.IdentifierRanges.Length / 2, Is.EqualTo(1650), "ranges of Identifier_Status=Allowed");
            Assert.That(Count(UnicodeNameData.IdentifierRanges), Is.EqualTo(33792), "characters of Identifier_Status=Allowed: every one stays allowed");
        }

        [Test]
        public void TheAdditionsAreWhatTheAdditionsListSaysAndTheCountsAreTheMeasuredOnes()
        {
            Assert.That(UnicodeNameData.PropListDate, Is.EqualTo("2026-08-07"));
            Assert.That(UnicodeNameData.ProfileAdditionRanges.Length / 2, Is.EqualTo(23));
            Assert.That(Count(UnicodeNameData.ProfileAdditionRanges), Is.EqualTo(101997 + 323), "101,997 Unified_Ideographs and 323 small and historic kana");

            int added = 0;
            int addedHan = 0;
            ReadOnlySpan<int> ranges = UnicodeNameData.ProfileAdditionRanges;
            for (int i = 0; i < ranges.Length; i += 2)
            {
                for (int c = ranges[i]; c <= ranges[i + 1]; c++)
                {
                    if (!InUts39(c))
                    {
                        added++;
                        if (!(c >= 0x31F0 && c <= 0x31FF) && !(c >= 0x1B000 && c <= 0x1B16F))
                            addedHan++;
                    }
                }
            }

            Assert.That(added, Is.EqualTo(82478), "what is allowed now and was not (the profile's 33,792 become 116,270)");
            Assert.That(addedHan, Is.EqualTo(82155), "of them ideographs");
            Assert.That(added - addedHan, Is.EqualTo(323), "of them kana");
        }

        // ---- ADR 0044's condition: nothing about an existing name changes ----

        [TestCase("Alice", "Smith")]
        [TestCase("Иван", "Петров")]
        [TestCase("田中", "太郎")]
        [TestCase("山田", "花子")]
        [TestCase("ひろし", "ヒロシ")]
        [TestCase("김민수", "이서연")]
        [TestCase("O'Brien", "Mary-Jane")]
        [TestCase("محمد", "فاطمة")]
        public void ANameThatWasValidIsValidStill(string first, string last)
        {
            Assert.That(AccountRules.IsValidFirstName(first), Is.True, first);
            Assert.That(AccountRules.IsValidName(last), Is.True, last);
        }

        [Test]
        public void EveryCharacterTheProfileAllowedIsAllowedStill()
        {
            // The old profile is the UTS 39 table, which the widening does not touch: every character in it is allowed in an account name (the colon and whitespace stay the server's own refusals, in AccountRules).
            ReadOnlySpan<int> ranges = UnicodeNameData.IdentifierRanges;
            for (int i = 0; i < ranges.Length; i += 2)
            {
                for (int c = ranges[i]; c <= ranges[i + 1]; c++)
                    Assert.That(NameCharacters.IsAllowedInAccountName(new Rune(c)), Is.True, c.ToString("X4"));
            }
        }

        [Test]
        public void ASkeletonOfANameThatWasValidIsTheSameAsBefore()
        {
            // Pinned values: the skeleton is the one of confusables.txt, and the widening does not add an entry to it or change one.
            Assert.That(ConfusableSkeleton.Of("Bob"), Is.EqualTo(ConfusableSkeleton.Of("B0b")));
            Assert.That(ConfusableSkeleton.Of(U(0x5409, 0x7530)), Is.EqualTo(U(0x5409, 0x7530)), "吉田 is its own skeleton");
            Assert.That(ConfusableSkeleton.Of(U(0x5434)), Is.EqualTo(ConfusableSkeleton.Of(U(0x5449))), "吴 and 呉 were one name and are");
            Assert.That(UnicodeNameData.ConfusableSources.Length, Is.EqualTo(6712), "the same 6712 entries");
        }

        // ---- what was refused is accepted now ----

        [TestCase(0x20BB7, "the Yoshida surname's tall-tsuchi yoshi, Extension B")]
        [TestCase(0x20000, "the first of Extension B")]
        [TestCase(0x3400, "the first of Extension A")]
        [TestCase(0x6FF5, "a hama variant in the main block")]
        [TestCase(0x9FFF, "the last of the main block")]
        [TestCase(0xFA11, "the Sakai and Kanzaki saki, a compatibility ideograph that is a Unified_Ideograph")]
        [TestCase(0x2B820, "Extension D")]
        [TestCase(0x30000, "Extension G")]
        [TestCase(0x33479, "Extension J, the last Unified_Ideograph of Unicode 18.0.0")]
        [TestCase(0x31F0, "KATAKANA LETTER SMALL KU")]
        [TestCase(0x1B001, "HIRAGANA LETTER ARCHAIC YE")]
        [TestCase(0x1B150, "HIRAGANA LETTER SMALL WI")]
        public void ANameWithACharacterTheProfileRefusedIsValidNow(int codePoint, string what)
        {
            Assert.That(InUts39(codePoint), Is.False, what + ": the premise, UTS 39 does not list it");
            string name = U(codePoint) + U(0x7530);

            Assert.That(AccountRules.IsValidName(name), Is.True, what);
            Assert.That(AccountRules.IsValidFirstName(name), Is.True, what);
            Assert.That(AccountRules.IsValidName(AccountRules.NormalizeName(name)), Is.True, "composed to NFC it is the same name: no ideograph added is changed by NFC");
            Assert.That(AccountRules.NormalizeName(name), Is.EqualTo(name));
        }

        [Test]
        public void AWholeNameOfRareIdeographsIsAValidNameAndItsLengthIsCountedInCodePoints()
        {
            string name = U(0x20BB7, 0x2000B, 0x2A700, 0x2CEB0, 0x2EBF0, 0x30000, 0x31350);

            Assert.That(name.Length, Is.EqualTo(14), "seven characters outside the Basic Multilingual Plane are 14 UTF-16 units");
            Assert.That(AccountRules.IsValidName(name), Is.True);
            Assert.That(AccountRules.IsValidName(U(Enumerable.Repeat(0x20BB7, 32).ToArray())), Is.True, "32 code points, 64 units: the longest");
            Assert.That(AccountRules.IsValidName(U(Enumerable.Repeat(0x20BB7, 33).ToArray())), Is.False, "33 are one too many");
        }

        [TestCase(0x33479, "the last Unified_Ideograph of Unicode 18.0.0 (this runtime's tables are older: it is unassigned to .NET)")]
        [TestCase(0x323B0, "the first of Extension J")]
        [TestCase(0x1B168, "KATAKANA LETTER SMALL ARCHAIC YE (Unicode 18)")]
        public void ACharacterOfTheWideningThatTheRuntimesTablesDoNotKnowYetStillCountsAsALetter(int codePoint, string what)
        {
            // AccountRules wants one letter or digit in a part, and the runtime's Unicode data may be older than the generated data: a name made only of the newest characters is a name, not "no letter".
            Assert.That(NameCharacters.IsAllowedInAccountName(new Rune(codePoint)), Is.True, what);
            Assert.That(AccountRules.IsValidName(U(codePoint)), Is.True, what);
            Assert.That(AccountRules.IsValidFirstName(U(codePoint, codePoint)), Is.True, what);
            Assert.That(Halcyon.Data.PickerNameText.Clean(U(codePoint, 0x7530)), Is.EqualTo(U(codePoint, 0x7530)), "the people search keeps it as it keeps the rest of a name");
            Assert.That(Halcyon.Data.PickerNameText.SearchableCharacters(U(codePoint, codePoint)), Is.EqualTo(2), "and counts it as a letter");
        }

        [Test]
        public void TheWideningStillRefusesWhatTheServerNeedsRefused()
        {
            Assert.That(AccountRules.IsValidName(U(0x20BB7) + " " + U(0x7530)), Is.False, "whitespace");
            Assert.That(AccountRules.IsValidName(U(0x20BB7, 0x200B, 0x7530)), Is.False, "a zero width space");
            Assert.That(AccountRules.IsValidName(U(0x20BB7) + ":" + U(0x7530)), Is.False, "a colon");
            Assert.That(AccountRules.IsValidFirstName(U(0x20BB7) + "." + U(0x7530)), Is.False, "a dot in a first name");
            Assert.That(AccountRules.IsValidName(U(0x3003)), Is.False, "the ditto mark is not a letter and is not allowed");
            Assert.That(AccountRules.IsValidName(U(0x2F00)), Is.False, "KANGXI RADICAL ONE is a symbol, not a Unified_Ideograph");
            Assert.That(AccountRules.IsValidName(U(0x1F600, 0x20BB7)), Is.False, "an emoji");
            Assert.That(AccountRules.IsValidName(U(0x2A6E0)), Is.False, "a code point after Extension B that no release has assigned");
        }

        [Test]
        public void NoAddedCharacterHasASkeletonThatIsADotWhiteSpaceOrASeparator()
        {
            // The server's rule (NameCharacters.LooksLikeASeparator) holds for the added characters too: AccountNameRulesTests walks the whole profile; here only the additions, with the count of the ones that have a prototype.
            int withPrototype = 0;
            ReadOnlySpan<int> ranges = UnicodeNameData.ProfileAdditionRanges;
            for (int i = 0; i < ranges.Length; i += 2)
            {
                for (int c = ranges[i]; c <= ranges[i + 1]; c++)
                {
                    Rune rune = new Rune(c);
                    if (ConfusableSkeleton.PrototypeOf(rune) != null)
                        withPrototype++;
                    Assert.That(NameCharacters.LooksLikeASeparator(rune), Is.False, c.ToString("X4"));
                }
            }

            Assert.That(withPrototype, Is.EqualTo(133 + 180), "133 of the 19,842 Han characters UTS 39 listed have a prototype; 180 of the 82,478 new characters do");
        }

        // ---- the skeleton is unchanged: a rare variant of a taken name is the same name ----

        [Test]
        public void TheYoshidaVariantIsTheSameNameAsTheCommonOneBecauseConfusablesTxtSaysSo()
        {
            // The data, not an assumption: confusables.txt line "20BB7 ; 5409 ; MA" (U+20BB7 to U+5409, 吉).
            Assert.That(ConfusableSkeleton.PrototypeOf(new Rune(0x20BB7)), Is.EqualTo(U(0x5409)));
            Assert.That(ConfusableSkeleton.PrototypeOf(new Rune(0x5409)), Is.Null, "the common character is its own prototype");

            Assert.That(ConfusableSkeleton.Of(U(0x20BB7, 0x7530)), Is.EqualTo(ConfusableSkeleton.Of(U(0x5409, 0x7530))), "𠮷田 and 吉田");
        }

        [Test]
        public void WhicheverOfTheTwoRegistersSecondIsRefusedAsALookalike()
        {
            string common = U(0x5409, 0x7530);
            string rare = U(0x20BB7, 0x7530);

            // The common name first.
            MemoryNameStore store = new MemoryNameStore();
            NameGuard guard = Guard(store);
            Assert.That(guard.Admit(NameSet.Account, common, "a1"), Is.EqualTo(NameVerdict.Allowed));
            Assert.That(guard.Admit(NameSet.Account, rare, "a2"), Is.EqualTo(NameVerdict.Lookalike));
            Assert.That(guard.Check(NameSet.Account, rare), Is.EqualTo(NameVerdict.Lookalike));

            // The rare name first (it is valid since the widening).
            store = new MemoryNameStore();
            guard = Guard(store);
            Assert.That(guard.Admit(NameSet.Account, rare, "b1"), Is.EqualTo(NameVerdict.Allowed));
            Assert.That(guard.Admit(NameSet.Account, common, "b2"), Is.EqualTo(NameVerdict.Lookalike));
        }

        [Test]
        public void TheOwnerOfAnExistingNameIsNeverAffectedByItsLookalike()
        {
            // ADR 0044's condition: an existing name keeps being its owner's, whichever variant it is, and a check that carries the owner's id (the unchanged name sent back) is not a clash.
            MemoryNameStore store = new MemoryNameStore();
            NameGuard guard = Guard(store);
            string rare = U(0x20BB7, 0x7530);
            Assert.That(guard.Admit(NameSet.Account, rare, "owner"), Is.EqualTo(NameVerdict.Allowed));

            Assert.That(guard.Check(NameSet.Account, rare, "owner"), Is.EqualTo(NameVerdict.Allowed));
            Assert.That(guard.Check(NameSet.Account, U(0x5409, 0x7530), "someone else"), Is.EqualTo(NameVerdict.Lookalike));
            Assert.That(guard.Check(NameSet.Account, U(0x5409, 0x7530), "owner"), Is.EqualTo(NameVerdict.Allowed), "its own owner may take the other form of its name");
        }

        [Test]
        public void WithConfusablesOffBothFormsMayExist()
        {
            NameGuard guard = Guard(new MemoryNameStore(), ConfusablesMode.Off);

            Assert.That(guard.Admit(NameSet.Account, U(0x5409, 0x7530), "a1"), Is.EqualTo(NameVerdict.Allowed));
            Assert.That(guard.Admit(NameSet.Account, U(0x20BB7, 0x7530), "a2"), Is.EqualTo(NameVerdict.Allowed), "the operator's choice, as for every look-alike");
        }

        [Test]
        public void TwoRareNamesThatTheDataDoesNotMapToOneAnotherAreTwoNames()
        {
            // U+20000 and U+20001 have no line in confusables.txt: neither has a prototype, so they are not the same name. The collision is only where the data says so.
            Assert.That(ConfusableSkeleton.PrototypeOf(new Rune(0x20000)), Is.Null);
            Assert.That(ConfusableSkeleton.PrototypeOf(new Rune(0x20001)), Is.Null);
            NameGuard guard = Guard(new MemoryNameStore());

            Assert.That(guard.Admit(NameSet.Account, U(0x20000, 0x7530), "a1"), Is.EqualTo(NameVerdict.Allowed));
            Assert.That(guard.Admit(NameSet.Account, U(0x20001, 0x7530), "a2"), Is.EqualTo(NameVerdict.Allowed));
        }

        [Test]
        public void AnAddedCharacterWhoseSkeletonIsAnotherScriptsCharacterIsThatNameToo()
        {
            // 朩 (U+6729) has the prototype ホ (U+30DB, katakana HO) in confusables.txt, and U+3405 has the Bopomofo letter U+3128. Widening lets them be typed; to the grid they are the other script's name.
            Assert.That(ConfusableSkeleton.PrototypeOf(new Rune(0x6729)), Is.EqualTo(U(0x30DB)));
            Assert.That(ConfusableSkeleton.PrototypeOf(new Rune(0x3405)), Is.EqualTo(U(0x3128)));
            Assert.That(ConfusableSkeleton.Of(U(0x6729, 0x7530)), Is.EqualTo(ConfusableSkeleton.Of(U(0x30DB, 0x7530))));
            Assert.That(AccountRules.IsValidName(U(0x6729, 0x7530)), Is.True);
        }

        [Test]
        public void TheKanaAddedHaveNoPrototypeOfTheirOwnSoTheyDoNotCollideWithTheLettersTheyResemble()
        {
            // The small kana are their own characters to the skeleton (no line in confusables.txt for U+31F0..U+31FF), so "ku" the small letter is not the ordinary KU: the data keeps them apart, as it keeps ヤ and ャ apart.
            Assert.That(ConfusableSkeleton.PrototypeOf(new Rune(0x31F0)), Is.Null);
            Assert.That(ConfusableSkeleton.Of(U(0x31F0)), Is.Not.EqualTo(ConfusableSkeleton.Of(U(0x30AF))));
        }
    }
}
