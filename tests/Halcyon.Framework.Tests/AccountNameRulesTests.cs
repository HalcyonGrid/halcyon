using System.Linq;
using System.Text;
using Halcyon.Framework.Communications;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The account name rule (handoff brief 62, part B item 0): a first and a last name are Unicode, NFC, 1 to 32 code points, from the UTS 39 identifier profile, with no whitespace in either
    /// and no dot in a first name (the legacy name "First Last" is split at a space and the user name first.last at its first dot), no colon, and at least one character that is not a mark.
    /// Impersonation is the skeleton's job (<c>NamePolicyTests</c>), so there is no mixed-script rule. Invisible and direction characters are written as code points, never as literal characters.
    /// </summary>
    [TestFixture]
    public class AccountNameRulesTests
    {
        private static string U(params int[] codePoints)
        {
            return string.Concat(codePoints.Select(char.ConvertFromUtf32));
        }

        // The legitimate corpus: no emoji (the identifier profile excludes them), every script the brief names, and a name that mixes scripts.
        public static readonly string[] Legitimate =
        {
            "Иван", "Ольга", "Ανδρέας", "田中", "山田", "太郎", "ひろし", "ヒロシ", "김민수", "이서연", "王", "李娜", "محمد", "فاطمة", "דוד", "र\u093Eह\u0941ल", "สมชาย", "Jose", "José", "Müller", "Zoë",
            "Mary-Jane", "O'Brien", "Jane_Doe", "Maria·Jose", "ИванSmith", "Smith田中", "MixedИван", "A", "42", "J4ne",
        };

        [TestCaseSource(nameof(Legitimate))]
        public void ANameInAnyLivingScriptIsValidAsAFirstAndAsALastName(string name)
        {
            Assert.That(AccountRules.IsValidName(name), Is.True, name);
            Assert.That(AccountRules.IsValidFirstName(name), Is.True, name);
        }

        [Test]
        public void ANameOfOneCharacterIsValidBecauseOneCharacterIsAWholeNameInCjk()
        {
            Assert.That(AccountRules.MinNameLength, Is.EqualTo(1));
            Assert.That(AccountRules.IsValidName("王"), Is.True);
        }

        [Test]
        public void TheLengthIsCountedInCodePointsNotUtf16Units()
        {
            // U+2070E is one of the few non-BMP characters the profile allows: two UTF-16 units, one character.
            Assert.That(AccountRules.IsValidName(string.Concat(Enumerable.Repeat(U(0x2070E), 32))), Is.True, "32 characters of 64 units");
            Assert.That(AccountRules.IsValidName(string.Concat(Enumerable.Repeat(U(0x2070E), 33))), Is.False, "33 characters");
            Assert.That(AccountRules.IsValidName(new string('a', 32)), Is.True);
            Assert.That(AccountRules.IsValidName(new string('a', 33)), Is.False);
            Assert.That(AccountRules.IsValidName(""), Is.False);
            Assert.That(AccountRules.IsValidName(null), Is.False);
        }

        [TestCase("Jane Doe", "a space")]
        [TestCase("Jane\tDoe", "a tab")]
        [TestCase("Jane\nDoe", "a line feed")]
        [TestCase(" Jane", "a leading space")]
        [TestCase("Jane ", "a trailing space")]
        [TestCase("Jane:Doe", "a colon")]
        [TestCase("Jane@Doe", "an at sign")]
        [TestCase("Jane/Doe", "a slash")]
        [TestCase("Jane!", "an exclamation mark")]
        [TestCase("Jane\u0000", "a NUL")]
        public void WhitespaceAndTheCharactersAFormatNeedsAreRefused(string name, string why)
        {
            Assert.That(AccountRules.IsValidName(name), Is.False, why);
        }

        [Test]
        public void WhitespaceOfEveryKindInvisibleAndDirectionCharactersAreRefused()
        {
            foreach ((int codePoint, string what) in new[]
            {
                (0xA0, "no-break space"), (0x2003, "em space"), (0x3000, "ideographic space"), (0x200B, "zero width space"), (0x200C, "zero width non-joiner"), (0x200D, "zero width joiner"),
                (0x200E, "left-to-right mark"), (0x200F, "right-to-left mark"), (0x202A, "left-to-right embedding"), (0x202E, "right-to-left override"), (0x2066, "left-to-right isolate"),
                (0xFEFF, "byte order mark"), (0xAD, "soft hyphen"), (0x2060, "word joiner"), (0xFE0F, "variation selector"), (0x3164, "Hangul filler"), (0xE0041, "tag letter"),
            })
            {
                Assert.That(AccountRules.IsValidName("Ja" + U(codePoint) + "ne"), Is.False, what + " inside");
                Assert.That(AccountRules.IsValidName(U(codePoint) + "Jane"), Is.False, what + " before");
            }
        }

        [Test]
        public void EmojiAndSymbolsArePartOfNoName()
        {
            Assert.That(AccountRules.IsValidName("Jane" + U(0x1F600)), Is.False, "an emoji");
            Assert.That(AccountRules.IsValidName(U(0x2764)), Is.False, "a heart symbol");
            Assert.That(AccountRules.IsValidName("Jane" + U(0x1D400)), Is.False, "a mathematical letter");
            Assert.That(AccountRules.IsValidName("Ｊａｎｅ"), Is.False, "fullwidth letters");
        }

        [Test]
        public void AFirstNameHasNoDotButALastNameMay()
        {
            Assert.That(AccountRules.IsValidFirstName("a.b"), Is.False, "the user name first.last is split at its first dot");
            Assert.That(AccountRules.IsValidName("b.c"), Is.True, "the server's own rule bars the dot from a first name only");
            Assert.That(AccountRules.IsValidFirstName("a" + U(0x2024) + "b"), Is.False, "the one dot leader is not in the profile either");
        }

        [Test]
        public void AnUnderscoreAndTheRestTheServerDoesNotNeedToBarAreAllowed()
        {
            Assert.That(AccountRules.IsValidFirstName("Jane_Doe"), Is.True, "today's viewer splits its login field on an underscore: that is its limit, not the server's");
        }

        // Valid by the profile, yet nothing a person reads as a name: each part needs a letter or a decimal digit.
        [TestCase("-")]
        [TestCase("'")]
        [TestCase("_")]
        [TestCase("-'_")]
        [TestCase(".")]
        [TestCase("..")]
        [TestCase("\u00B7")]
        public void APartOfPunctuationAloneIsNotAName(string name)
        {
            Assert.That(AccountRules.IsValidName(name), Is.False, name);
            Assert.That(AccountRules.IsValidFirstName(name), Is.False, name);
        }

        [TestCase("a-")]
        [TestCase("-a")]
        [TestCase("a.")]
        [TestCase(".a")]
        [TestCase("7_")]
        [TestCase("O'")]
        [TestCase("Maria\u00B7Jose")]
        public void PunctuationAroundALetterOrADigitIsStillAName(string name)
        {
            Assert.That(AccountRules.IsValidName(name), Is.True, name);
        }

        [Test]
        public void ANameOfADecimalDigitAloneIsAName()
        {
            Assert.That(AccountRules.IsValidName("7"), Is.True);
            Assert.That(AccountRules.IsValidName(U(0x0967)), Is.True, "a Devanagari digit");
        }

        // The user name is first.last: a character that is not the dot but whose skeleton is one cannot be allowed in a name, or "Joe" + that + "Smith" would be taken for the user name "Joe.Smith".
        [TestCase(0x0660, "ARABIC-INDIC DIGIT ZERO")]
        [TestCase(0x06F0, "EXTENDED ARABIC-INDIC DIGIT ZERO")]
        public void ACharacterWhoseSkeletonIsTheDotIsRefusedSoTheUserNameCannotBeSpoofed(int codePoint, string what)
        {
            string c = U(codePoint);
            Assert.That(AccountRules.IsValidName("Joe" + c + "Smith"), Is.False, what + " inside a name");
            Assert.That(AccountRules.IsValidName(c + "7"), Is.False, what + " at the start");
            Assert.That(AccountRules.IsValidName(c), Is.False, what + " alone");
            Assert.That(AccountRules.IsValidFirstName("Joe" + c + "Smith"), Is.False);
            Assert.That(Halcyon.Framework.Names.ConfusableSkeleton.Of("Joe" + c + "Smith"), Is.EqualTo(Halcyon.Framework.Names.ConfusableSkeleton.Of("Joe.Smith")), "the premise: to the skeleton that character is the dot");
        }

        [Test]
        public void TheDotItselfStaysAllowedInALastNameAndNoCharacterWhoseSkeletonIsAWhitespaceOrASeparatorIsAllowedAnywhere()
        {
            Assert.That(AccountRules.IsValidName("Smith.Jones"), Is.True, "a dot inside a last name");
            // The whole identifier profile, character by character: none but the dot has a skeleton that is, or holds, the dot or white space or a separator.
            int flagged = 0;
            for (int cp = 0; cp <= 0x10FFFF; cp++)
            {
                if (cp >= 0xD800 && cp <= 0xDFFF)
                    continue;
                string c = U(cp);
                if (cp == '.' || !AccountRules.IsValidName("a" + c + "b") || !System.Text.Rune.TryCreate(cp, out _))
                    continue;
                foreach (char k in Halcyon.Framework.Names.ConfusableSkeleton.Of(c))
                {
                    if (k == '.' || char.IsWhiteSpace(k) || char.GetUnicodeCategory(k) == System.Globalization.UnicodeCategory.SpaceSeparator)
                        flagged++;
                }
            }

            Assert.That(flagged, Is.EqualTo(0), "every valid name character is clear of the dot, white space and separators");
        }

        [Test]
        public void ANameThatIsOnlyMarksIsRefusedBecauseItShowsAsNothing()
        {
            Assert.That(AccountRules.IsValidName(U(0x301, 0x301)), Is.False);
            Assert.That(AccountRules.IsValidName("ก\u0E34"), Is.True, "a Thai consonant with a vowel mark: a mark does not compose into the letter, so it stays");
        }

        [Test]
        public void ANameIsStoredInNfcAndTheDecomposedSpellingIsComposedFirst()
        {
            string decomposed = "Jose" + U(0x301);

            Assert.That(AccountRules.IsValidName(decomposed), Is.False, "only the composed spelling is a stored name");
            Assert.That(AccountRules.NormalizeName(decomposed), Is.EqualTo("José"));
            Assert.That(AccountRules.IsValidName(AccountRules.NormalizeName(decomposed)), Is.True);
            Assert.That(AccountRules.NormalizeName(null), Is.Null);
            Assert.That(AccountRules.NormalizeName("ab" + "\uD83D"), Is.Null, "an unpaired surrogate is not text");
        }

        [Test]
        public void ANameWithANonCharacterIsNotNormalisedOrThrownAtItIsJustInvalid()
        {
            // string.Normalize throws on U+FFFE, U+FFFF and U+FDD0 to U+FDEF: a request with one must be a refusal, never a 500.
            foreach (int nonCharacter in new[] { 0xFFFF, 0xFFFE, 0xFDD0, 0x1FFFF })
            {
                string name = "Jane" + U(nonCharacter);
                Assert.That(AccountRules.NormalizeName(name), Is.EqualTo(name), "left as it is");
                Assert.That(AccountRules.IsValidName(name), Is.False);
                Assert.That(Halcyon.Framework.Communications.RegionDefinitionRules.NormalizeName("Bad" + U(nonCharacter) + "Name"), Is.EqualTo("Bad" + U(nonCharacter) + "Name"));
                Assert.That(Halcyon.Framework.Communications.RegionDefinitionRules.IsValidName("Bad" + U(nonCharacter) + "Name"), Is.False);
            }

            Assert.That(Halcyon.Framework.Communications.RegionDefinitionRules.NormalizeName("Cafe\u0301 Isle"), Is.EqualTo("Caf\u00E9 Isle"), "a region name is composed");
        }

        [Test]
        public void TheLookAlikeUnicodeSpellingsAreValidNamesSoTheSkeletonMustTellThemApart()
        {
            // Rules decide what may be a name; look-alikes are the skeleton's business (NamePolicyTests).
            Assert.That(AccountRules.IsValidName("B0b"), Is.True);
            Assert.That(AccountRules.IsValidName("Аdmin"), Is.True);
            Assert.That(AccountRules.IsValidName("Mary\u2010Jane"), Is.True, "U+2010 is Allowed in the profile");
            Assert.That(AccountRules.IsValidName("O\u2019Brien"), Is.True, "U+2019 is Allowed in the profile");
        }

        [Test]
        public void TheCanonicalUserNameHidesResidentAndJoinsWithADot()
        {
            Assert.That(AccountRules.CanonicalUserName("Bob", "Smith"), Is.EqualTo("Bob.Smith"));
            Assert.That(AccountRules.CanonicalUserName("Bob", "Resident"), Is.EqualTo("Bob"));
            Assert.That(AccountRules.CanonicalUserName("Bob", "resident"), Is.EqualTo("Bob.resident"), "only the exact placeholder is hidden");
            Assert.That(AccountRules.CanonicalUserName("Bob", null), Is.EqualTo("Bob"));
            Assert.That(AccountRules.CanonicalUserName("Bob", ""), Is.EqualTo("Bob"));
        }

        [TestCase("Resident", false)]
        [TestCase("resident", true)]
        [TestCase("RESIDENT", true)]
        [TestCase("Rеsident", true)]          // Cyrillic small ie
        [TestCase("Resіdent", true)]          // Cyrillic small i
        [TestCase("Residents", false)]
        [TestCase("Doe", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        public void ALastNameThatLooksLikeTheSingleNamePlaceholderIsRefused(string last, bool lookalike)
        {
            Assert.That(AccountRules.IsResidentLookalike(last), Is.EqualTo(lookalike), last);
        }

        [Test]
        public void ATextTooLongToTakeASkeletonOfIsNotAResidentLookalikeItIsSimplyNotAName()
        {
            Assert.That(AccountRules.IsResidentLookalike(new string('R', 1000)), Is.False);
            Assert.That(AccountRules.IsValidName(new string('R', 1000)), Is.False);
        }

        [TestCase("Bob Smith", "Bob", "Smith")]
        [TestCase("bob.smith", "bob", "smith")]
        [TestCase("Bob", "Bob", "Resident")]
        [TestCase("Bob Resident", "Bob", "Resident")]
        [TestCase("bob.resident", "bob", "resident")]
        [TestCase("Mary Ann.Smith", "Mary", "Ann.Smith")]
        [TestCase("mary.ann.smith", "mary", "ann.smith")]
        [TestCase("Bob  Smith ", "Bob", "Smith")]
        public void ANameAsTheGridShowsItSplitsIntoTheFirstAndLastNameAsStored(string name, string first, string last)
        {
            AccountRules.SplitUserName(name, out string f, out string l);
            Assert.That((f, l), Is.EqualTo((first, last)));
        }

        [Test]
        public void ASingleNameAndAUnicodeNameSplitTheSameWay()
        {
            string han = U(0x738B, 0x5C0F, 0x660E);
            AccountRules.SplitUserName(han, out string f, out string l);
            Assert.That((f, l), Is.EqualTo((han, "Resident")), "a single-name account is stored with the placeholder last name");

            AccountRules.SplitUserName(U(0x41, 0x2D, 0xE9) + "." + U(0x42B), out f, out l);
            Assert.That((f, l), Is.EqualTo((U(0x41, 0x2D, 0xE9), U(0x42B))));
        }

        // ---- a name typed into the one name field of a page (brief 123 item C7): read as the viewer's login field is, with the single-name rule above ----

        [TestCase("Bob Smith", "Bob", "Smith")]
        [TestCase("bob.smith", "bob", "smith")]
        [TestCase("Bob", "Bob", "Resident")]
        [TestCase("Bob Resident", "Bob", "Resident")]
        [TestCase("bob.resident", "bob", "resident")]
        [TestCase("  Bob   Smith  ", "Bob", "Smith")]
        [TestCase("Bob. Smith", "Bob", "Smith")]
        [TestCase("Bob\tSmith", "Bob", "Smith")]
        [TestCase("Bob_Smith", "Bob_Smith", "Resident")]
        [TestCase("Jane_Doe Smith", "Jane_Doe", "Smith")]
        [TestCase("Mary.Ann.Smith", "Mary", "Ann.Smith")]
        [TestCase("Bob Smith.Jones", "Bob", "Smith.Jones")]
        [TestCase("  Bob  ", "Bob", "Resident")]
        public void ATypedNameIsReadAsTheViewersLoginFieldReadsIt(string typed, string first, string last)
        {
            Assert.That(AccountRules.TryReadTypedName(typed, out string f, out string l), Is.True, typed);
            Assert.That((f, l), Is.EqualTo((first, last)));
        }

        [Test]
        public void ATypedNameIsComposedAndAUnicodeNameKeepsItsScript()
        {
            Assert.That(AccountRules.TryReadTypedName(U(0x65, 0x301) + "mile Zola", out string f, out string l), Is.True);
            Assert.That((f, l), Is.EqualTo((U(0xE9) + "mile", "Zola")), "a decomposed spelling is the composed name");

            string han = U(0x738B, 0x5C0F, 0x660E);
            Assert.That(AccountRules.TryReadTypedName(han, out f, out l), Is.True);
            Assert.That((f, l), Is.EqualTo((han, "Resident")));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("   ")]
        [TestCase("\t \n")]
        [TestCase("Bob Smith Jones")]
        [TestCase("Bob  Smith  Jones")]
        [TestCase("Bob.Smith Jones")]
        [TestCase("bob@example.org")]
        [TestCase("a@b")]
        [TestCase("Bob Smith@grid.example")]
        [TestCase("@bob")]
        [TestCase(".bob")]
        [TestCase("bob.")]
        [TestCase("Bob\u0000Smith")]
        [TestCase("Bob\u0007")]
        public void AnythingThatIsNoNameIsRefused(string typed)
        {
            Assert.That(AccountRules.TryReadTypedName(typed, out string f, out string l), Is.False);
            Assert.That((f, l), Is.EqualTo(((string)null, (string)null)));
        }

        [Test]
        public void ATextThatCannotBeComposedOrIsFarTooLongIsNoName()
        {
            Assert.That(AccountRules.TryReadTypedName("Bob \uD800", out _, out _), Is.False, "an unpaired surrogate");
            Assert.That(AccountRules.TryReadTypedName(new string('a', AccountRules.MaxTypedNameLength) + "b", out _, out _), Is.False);
            Assert.That(AccountRules.TryReadTypedName(new string('a', 100) + " " + new string('b', 100), out string f, out string l), Is.True, "the bound of a part is the page's");
            Assert.That((f.Length, l.Length), Is.EqualTo((100, 100)));
        }

        /// <summary>The same table of single-word and two-word names the login's reading (<see cref="AccountRules.SplitUserName"/>) is held to: where both read a name, they read it alike.</summary>
        [TestCase("Bob")]
        [TestCase("bob")]
        [TestCase("Bob Resident")]
        [TestCase("bob.resident")]
        [TestCase("Bob Smith")]
        [TestCase("bob.smith")]
        [TestCase("Bob  Smith")]
        [TestCase("Mary.Ann.Smith")]
        [TestCase("Jane_Doe")]
        public void ATypedNameMeansWhatTheLoginsOwnReadingOfItMeans(string typed)
        {
            AccountRules.SplitUserName(typed.Trim().Replace("  ", " "), out string loginFirst, out string loginLast);
            Assert.That(AccountRules.TryReadTypedName(typed, out string first, out string last), Is.True);
            Assert.That((first, last), Is.EqualTo((loginFirst, loginLast)));
        }
    }
}
