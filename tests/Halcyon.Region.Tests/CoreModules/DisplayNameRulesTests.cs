using System;
using Halcyon.Configuration;
using Halcyon.Region.CoreModules.Avatar.DisplayNames;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// What a display name may be (handoff brief 20 item 1, docs/display-names.md): a name a resident writes is checked before it is stored, what is wrong with it is refused, never silently
    /// mended, and the settings are bounded.
    /// </summary>
    [TestFixture]
    public class DisplayNameRulesTests
    {
        private static DisplayNameRules.Verdict Check(string text, out string name, int max = 31)
        {
            return DisplayNameRules.Check(text, max, out name);
        }

        [TestCase("Alice", "Alice")]
        [TestCase("  Alice  ", "Alice")]
        [TestCase("Alice   the\u00A0Great", "Alice the Great")]
        [TestCase("\u00C9mile Zola", "\u00C9mile Zola")]
        [TestCase("\u7530\u4E2D\u592A\u90CE", "\u7530\u4E2D\u592A\u90CE")]
        [TestCase("\u0645\u0631\u062D\u0628\u0627", "\u0645\u0631\u062D\u0628\u0627")]
        [TestCase("Cool \U0001F60E dude", "Cool \U0001F60E dude")]
        [TestCase("R2D2", "R2D2")]
        [TestCase("1234", "1234")]
        public void AnOrdinaryNameIsKeptWithItsSpacesMadeSingle(string requested, string expected)
        {
            Assert.That(Check(requested, out string name), Is.EqualTo(DisplayNameRules.Verdict.Ok));
            Assert.That(name, Is.EqualTo(expected));
        }

        // Display names get NO new restriction (handoff brief 62 part B, the owner's answers to questions 2 and 3, 2026-11-20): many people decorate them with characters from other scripts, so mixed scripts, a
        // look-alike of an account's user name and a match with a reserved name pattern are all accepted. Only what was built before still refuses (invisible and blank-looking characters, stacked marks).
        // These are characterisation tests: they pass on the code as it was, and pin that the look-alike policy was NOT applied to display names.
        [TestCase("\u1D0D\u026A\u1D0B\u1D07", Description = "small capitals")]
        [TestCase("Bob\u0430lice", Description = "Latin and Cyrillic in one word")]
        [TestCase("\u0412ob", Description = "a Cyrillic Ve that looks like the B of Bob")]
        [TestCase("B0b", Description = "a digit zero for the letter o: a look-alike of the account Bob")]
        [TestCase("BilI", Description = "a capital i for the l of Bill")]
        [TestCase("\U0001D401\U0001D42E\U0001D42B\U0001D42B", Description = "mathematical bold letters")]
        [TestCase("\uFF28\uFF41\uFF4C\uFF43\uFF59\uFF4F\uFF4E", Description = "fullwidth letters that spell Halcyon")]
        [TestCase("Halcyon Support", Description = "a reserved pattern's words")]
        [TestCase("Admin", Description = "an exact reserved pattern")]
        [TestCase("Linden Lab Staff", Description = "reserved words")]
        [TestCase("Mary\u2010Jane", Description = "the Unicode hyphen beside an account Mary-Jane")]
        public void ADecoratedOrLookAlikeDisplayNameIsAccepted(string requested)
        {
            Assert.That(Check(requested, out string name), Is.EqualTo(DisplayNameRules.Verdict.Ok));
            Assert.That(name, Is.EqualTo(requested));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("   ")]
        [TestCase("\u00A0\u2003")]
        public void NothingIsAReset(string requested)
        {
            Assert.That(Check(requested, out string name), Is.EqualTo(DisplayNameRules.Verdict.Reset));
            Assert.That(name, Is.Empty);
        }

        [TestCase("Bob\u202Eevil", Description = "right-to-left override")]
        [TestCase("\u202Abob", Description = "embedding")]
        [TestCase("bob\u2066", Description = "isolate")]
        [TestCase("bo\u200Bb", Description = "zero-width space")]
        [TestCase("bo\u200Db", Description = "zero-width joiner between letters")]
        [TestCase("bo\u2060b", Description = "word joiner")]
        [TestCase("\uFEFFbob", Description = "byte order mark")]
        [TestCase("bob\u200F", Description = "right-to-left mark")]
        [TestCase("bob\u061C", Description = "Arabic letter mark")]
        [TestCase("bo\0b", Description = "NUL")]
        [TestCase("bo\tb", Description = "tab")]
        [TestCase("bo\nb", Description = "newline")]
        [TestCase("bo\u0085b", Description = "next line")]
        [TestCase("bo\u2028b", Description = "line separator")]
        [TestCase("bo\uE000b", Description = "private use")]
        [TestCase("bo\u0378b", Description = "unassigned")]
        public void ACharacterThatShowsNothingOrReversesTheTextIsRefusedAndNotRemoved(string requested)
        {
            Assert.That(Check(requested, out string name), Is.EqualTo(DisplayNameRules.Verdict.InvalidCharacters));
            Assert.That(name, Is.Empty);
        }

        [Test]
        public void AnUnpairedSurrogateIsRefused()
        {
            // Built here: an attribute's text cannot hold one (the metadata is UTF-8).
            string lone = "bo" + (char)0xD800 + "b";
            Assert.That(Check(lone, out _), Is.EqualTo(DisplayNameRules.Verdict.InvalidCharacters));
            Assert.That(Check("bo" + (char)0xDC00 + "b", out _), Is.EqualTo(DisplayNameRules.Verdict.InvalidCharacters));
        }

        [Test]
        public void AFamilyEmojiWithItsJoinersIsOneName()
        {
            // man, joiner, woman, joiner, girl: the joiners hold the emoji together and are kept.
            string family = "\U0001F468\u200D\U0001F469\u200D\U0001F467 Smith";
            Assert.That(Check(family, out string name), Is.EqualTo(DisplayNameRules.Verdict.Ok));
            Assert.That(name, Is.EqualTo(family));
        }

        [TestCase("...")]
        [TestCase("!?!")]
        [TestCase("\U0001F600\U0001F600")]
        [TestCase("- _ -")]
        public void ANameWithNoLetterOrDigitIsRefused(string requested)
        {
            Assert.That(Check(requested, out string name), Is.EqualTo(DisplayNameRules.Verdict.OnlyPunctuation));
            Assert.That(name, Is.Empty);
        }

        [Test]
        public void TheLengthIsCountedInCharactersNotUtf16UnitsOrBytes()
        {
            Assert.That(Check(new string('a', 31), out _), Is.EqualTo(DisplayNameRules.Verdict.Ok));
            Assert.That(Check(new string('a', 32), out _), Is.EqualTo(DisplayNameRules.Verdict.TooLong));

            // Thirty-one emoji-and-letter characters of four bytes each fit; the 32nd does not.
            string astral = new string('a', 1) + string.Concat(System.Linq.Enumerable.Repeat("\U0001D4D0", 30));
            Assert.That(Check(astral, out _), Is.EqualTo(DisplayNameRules.Verdict.Ok), "31 characters, 62 UTF-16 units");
            Assert.That(Check(astral + "\U0001D4D0", out _), Is.EqualTo(DisplayNameRules.Verdict.TooLong));

            Assert.That(Check(new string('a', 12), out _, max: 10), Is.EqualTo(DisplayNameRules.Verdict.TooLong), "a setting below the viewer's limit");
        }

        [Test]
        public void AVeryLongRequestIsTooLongWithoutBeingScanned()
        {
            Assert.That(Check(new string('a', 100000), out _), Is.EqualTo(DisplayNameRules.Verdict.TooLong));
            Assert.That(Check(new string('\u200B', 100000), out _), Is.EqualTo(DisplayNameRules.Verdict.TooLong));
        }

        [TestCase("ㅤ", Description = "Hangul filler")]
        [TestCase("ᅟ", Description = "Hangul choseong filler")]
        [TestCase("ᅠ", Description = "Hangul jungseong filler")]
        [TestCase("ﾠ", Description = "halfwidth Hangul filler")]
        [TestCase("⠀", Description = "braille blank")]
        [TestCase("឴", Description = "Khmer inherent vowel Aq")]
        [TestCase("឵", Description = "Khmer inherent vowel Aa")]
        [TestCase("᠎", Description = "Mongolian vowel separator")]
        [TestCase("ㅤㅤㅤ", Description = "several")]
        [TestCase("ㅤ ⠀", Description = "with a space between")]
        [TestCase("Bobㅤ", Description = "after a name: it would pad it")]
        [TestCase("ㅤBob", Description = "before one")]
        public void ABlankLookingCharacterIsRefusedWhereverItIs(string requested)
        {
            Assert.That(Check(requested, out string name), Is.EqualTo(DisplayNameRules.Verdict.InvalidCharacters), "a name made of filler characters shows as no name");
            Assert.That(name, Is.Empty);
        }

        [Test]
        public void ARunOfMoreThanThreeCombiningMarksIsRefusedAndThreeAreKept()
        {
            string three = "á̂̃b";   // three Mn after a
            Assert.That(Check(three, out string name), Is.EqualTo(DisplayNameRules.Verdict.Ok), "an accent stack a language may need");
            Assert.That(name, Is.EqualTo(three.Normalize(System.Text.NormalizationForm.FormC)), "stored composed: the first accent joins its letter");

            Assert.That(Check("á̂̃̄b", out _), Is.EqualTo(DisplayNameRules.Verdict.InvalidCharacters), "four in a row");
            Assert.That(Check("Z" + new string('̶', 40) + "algo", out _), Is.EqualTo(DisplayNameRules.Verdict.InvalidCharacters), "a stack of forty");
            Assert.That(Check("á̂̃ b́̂̃", out _), Is.EqualTo(DisplayNameRules.Verdict.Ok), "the count restarts after a base character");

            // Spacing (Mc) and enclosing (Me) marks count too: an Indic vowel sign is Mc, a keycap is Me.
            Assert.That(Check("कााााb", out _), Is.EqualTo(DisplayNameRules.Verdict.InvalidCharacters), "four spacing marks");
            Assert.That(Check("a⃝⃞⃝⃞b", out _), Is.EqualTo(DisplayNameRules.Verdict.InvalidCharacters), "four enclosing marks");
            Assert.That(Check("á̂ा⃝b", out _), Is.EqualTo(DisplayNameRules.Verdict.InvalidCharacters), "a mix of the three kinds");

            // A joiner that holds marks together does not restart the count.
            Assert.That(Check("á̂‍̃̄b", out _), Is.Not.EqualTo(DisplayNameRules.Verdict.Ok), "four marks with a joiner among them");
        }

        [Test]
        public void PrecomposedAndDecomposedFormsAreOneNameAndTheLengthIsCountedAfterNormalising()
        {
            string precomposed = "Renée";
            string decomposed = "Renée";
            Assert.That(Check(precomposed, out string a), Is.EqualTo(DisplayNameRules.Verdict.Ok));
            Assert.That(Check(decomposed, out string b), Is.EqualTo(DisplayNameRules.Verdict.Ok));
            Assert.That(b, Is.EqualTo(a), "stored the same");
            Assert.That(a, Is.EqualTo(precomposed), "in the composed form");
            Assert.That(a.Normalize(System.Text.NormalizationForm.FormC), Is.EqualTo(a));

            // 31 decomposed e-acute are 62 characters before normalising and 31 after: allowed; 32 are not.
            string thirtyOne = string.Concat(System.Linq.Enumerable.Repeat("é", 31));
            Assert.That(Check(thirtyOne, out string name), Is.EqualTo(DisplayNameRules.Verdict.Ok), "counted after normalising");
            Assert.That(name, Is.EqualTo(string.Concat(System.Linq.Enumerable.Repeat("é", 31))));
            Assert.That(Check(thirtyOne + "é", out _), Is.EqualTo(DisplayNameRules.Verdict.TooLong));

            // Hangul jamo compose to syllables; the compatibility forms (NFKC) are left alone.
            Assert.That(Check("한", out name), Is.EqualTo(DisplayNameRules.Verdict.Ok));
            Assert.That(name, Is.EqualTo("한"));
            Assert.That(Check("ﬁx", out name), Is.EqualTo(DisplayNameRules.Verdict.Ok));
            Assert.That(name, Is.EqualTo("ﬁx"), "NFC, not NFKC: a ligature is kept");
        }

        [Test]
        public void ANameOfOnlyMarksOrOnlyFillersHasNoLetterOrDigit()
        {
            Assert.That(Check("́̂", out _), Is.Not.EqualTo(DisplayNameRules.Verdict.Ok), "marks with nothing to mark");
            Assert.That(Check("́", out _), Is.EqualTo(DisplayNameRules.Verdict.OnlyPunctuation));
        }

        [TestCase("Ada", "Lovelace", "Ada Lovelace", "ada.lovelace")]
        [TestCase("Ada", "Resident", "Ada", "ada")]
        [TestCase("Ada", "resident", "Ada", "ada")]
        [TestCase("Ada", "", "Ada", "ada")]
        [TestCase("MIXED", "Case", "MIXED Case", "mixed.case")]
        // Account names are Unicode (brief 62, part B): the names are made from the first and last name as they are stored, and the placeholder is hidden whatever the first name's script.
        [TestCase("Иван", "Петров", "Иван Петров", "иван.петров")]
        [TestCase("Иван", "Resident", "Иван", "иван")]
        [TestCase("田中", "太郎", "田中 太郎", "田中.太郎")]
        [TestCase("محمد", "Resident", "محمد", "محمد")]
        [TestCase("José", "García", "José García", "josé.garcía")]
        [TestCase("Bob", "Иван", "Bob Иван", "bob.иван", Description = "a mixed-script pair")]
        [TestCase("Ὀδυσσεύς", "Ἀθηνᾶ", "Ὀδυσσεύς Ἀθηνᾶ", "ὀδυσσεύς.ἀθηνᾶ")]
        public void TheLegacyNameAndTheUserNameAreMadeAsTheViewerMakesThem(string first, string last, string legacy, string user)
        {
            Assert.That(DisplayNameRules.LegacyName(first, last), Is.EqualTo(legacy));
            Assert.That(DisplayNameRules.UserName(first, last), Is.EqualTo(user));
        }

        // The user name llGetUsername and llRequestUsername answer: lower case, first.last, and the first name alone for the last name "Resident" (the wiki: "joe", not "joe.resident").
        [TestCase("Ada", "Lovelace", "ada.lovelace", Description = "normal")]
        [TestCase("aDa", "LOVELACE", "ada.lovelace", Description = "mixed case")]
        [TestCase("Joe", "Resident", "joe", Description = "the placeholder last name is dropped")]
        [TestCase("Joe", "RESIDENT", "joe", Description = "whatever its case")]
        [TestCase("Joe", "Residents", "joe.residents", Description = "only the exact placeholder")]
        [TestCase("Resident", "Smith", "resident.smith", Description = "Resident as a first name is a name")]
        [TestCase("Ada2", "Love42lace", "ada2.love42lace", Description = "digits")]
        [TestCase("Zoë", "Müller", "zoë.müller", Description = "non-ASCII letters an old account may have")]
        [TestCase("O'Neil", "van-Dyke", "o'neil.van-dyke", Description = "punctuation an old account may have")]
        [TestCase("Ada", "", "ada", Description = "no last name")]
        [TestCase("Ada", null, "ada", Description = "a null last name")]
        public void TheUserNameIsLowerCaseAndDottedWithTheResidentLastNameLeftOut(string first, string last, string user)
        {
            Assert.That(DisplayNameRules.UserName(first, last), Is.EqualTo(user));
        }

        [Test]
        public void TheLegacyNameOrTheUserNameIsNoDisplayName()
        {
            Assert.That(DisplayNameRules.IsTheLegacyName("ada lovelace", "Ada", "Lovelace"), Is.True);
            Assert.That(DisplayNameRules.IsTheLegacyName("Ada.Lovelace", "Ada", "Lovelace"), Is.True, "the viewer sends the user name to reset");
            Assert.That(DisplayNameRules.IsTheLegacyName("Ada L", "Ada", "Lovelace"), Is.False);
        }

        [Test]
        public void TheSettingsDefaultToSecondLifesRulesAndAreClamped()
        {
            DisplayNameSettings defaults = DisplayNameSettings.FromConfig(null);
            Assert.That(defaults.Enabled, Is.True);
            Assert.That(defaults.ChangeIntervalDays, Is.EqualTo(7));
            Assert.That(defaults.MaxLength, Is.EqualTo(31));
            Assert.That(defaults.MaxIdsPerLookup, Is.EqualTo(100));

            DisplayNameSettings wild = DisplayNameSettings.FromConfig(TomlConfigSource.Parse(
                "[DisplayNames]\nEnabled = false\nChangeIntervalDays = 9999\nMaxLength = 500\nCacheSeconds = 1\nMaxIdsPerLookup = 100000\nLookupsPerMinute = 0\nChangeRequestsPerMinute = -4\n", "test"));
            Assert.That(wild.Enabled, Is.False);
            Assert.That(wild.ChangeIntervalDays, Is.EqualTo(364), "a year or more would read as blocked to the viewer");
            Assert.That(wild.MaxLength, Is.EqualTo(31), "the viewer refuses a longer name before it asks");
            Assert.That(wild.CacheSeconds, Is.EqualTo(60));
            Assert.That(wild.MaxIdsPerLookup, Is.EqualTo(200));
            Assert.That(wild.LookupsPerMinute, Is.EqualTo(1));
            Assert.That(wild.ChangeRequestsPerMinute, Is.EqualTo(1));
        }

        [Test]
        public void TheRateLimiterCountsPerAgentPerMinuteAndStartsAgain()
        {
            FakeTime time = new FakeTime();
            AgentRateLimiter limiter = new AgentRateLimiter(time);
            UUID a = UUID.Random(), b = UUID.Random();

            Assert.That(limiter.TryTake(a, 2), Is.True);
            Assert.That(limiter.TryTake(a, 2), Is.True);
            Assert.That(limiter.TryTake(a, 2), Is.False, "the third in a minute");
            Assert.That(limiter.TryTake(b, 2), Is.True, "another agent has its own count");

            time.Advance(TimeSpan.FromSeconds(61));
            Assert.That(limiter.TryTake(a, 2), Is.True, "a new minute");
        }

        private sealed class FakeTime : TimeProvider
        {
            private long m_ticks;
            public override long TimestampFrequency { get { return 1000; } }
            public override long GetTimestamp() { return m_ticks; }
            public void Advance(TimeSpan by) { m_ticks += (long)(by.TotalSeconds * 1000); }
        }
    }
}
