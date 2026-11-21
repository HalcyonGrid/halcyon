using Halcyon.Data;
using Halcyon.Data.MySQL;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The text a name search is made from (brief 20 session C review): the characters the legacy search keeps are the letters, marks and digits of any script (account names are Unicode since brief 62, part B),
    /// the apostrophe and the hyphen-minus an account name may hold, and the space between a first and a last name; a text with none of them finds nothing, where it used to build <c>LIKE '%'</c> and list
    /// the first hundred accounts.
    /// </summary>
    [TestFixture]
    public class PickerNameTextTests
    {
        [TestCase("john smith", "john smith")]
        [TestCase("  john   smith ", "john smith")]
        [TestCase("jo!hn sm%ith", "john smith")]
        [TestCase("!!", "")]
        [TestCase("%%", "")]
        [TestCase("__", "")]
        [TestCase("\u00E9\u00E9", "\u00E9\u00E9", TestName = "accented letters are kept: account names are Unicode")]
        [TestCase("\u00C9ric", "\u00C9ric")]
        [TestCase("\u738B\u4F1F", "\u738B\u4F1F")]
        [TestCase("\u0418\u0432\u0430\u043D \u041E\u043B\u044C\u0433\u0430", "\u0418\u0432\u0430\u043D \u041E\u043B\u044C\u0433\u0430")]
        [TestCase("Mary-Jane", "Mary-Jane")]
        [TestCase("O'Brien", "O'Brien")]
        [TestCase("\U0001D400\U0001D401", "\U0001D400\U0001D401")]
        [TestCase("\U0001F600 x", "x", TestName = "an emoji is no part of an account name")]
        [TestCase("a\tb", "ab")]
        [TestCase("a1", "a1")]
        [TestCase("", "")]
        [TestCase(null, "")]
        public void CleanKeepsOnlyLettersDigitsAndSingleSpaces(string text, string expected)
        {
            Assert.That(PickerNameText.Clean(text), Is.EqualTo(expected));
        }

        [TestCase("", 0)]
        [TestCase("a", 1)]
        [TestCase("ab", 2)]
        [TestCase("a b", 2)]
        [TestCase("john smith", 9)]
        public void CharactersCountsWhatIsLeftWithoutTheSpaces(string cleaned, int expected)
        {
            Assert.That(PickerNameText.Characters(cleaned), Is.EqualTo(expected));
        }

        // Brief 62: the display-name half of the picker searches the text as the user typed it (a display name is any Unicode text); the spaces are made regular, the periods the viewer
        // uses for the space between names are spaces, and the text is composed, as display names are stored.
        [TestCase("\u00C9ric", "\u00C9ric")]
        [TestCase("  Jo%hn   Sm!th ", "Jo%hn Sm!th")]
        [TestCase("first.last", "first last")]
        [TestCase("Cafe\u0301", "Caf\u00E9")]
        [TestCase("a\u00A0b\u3000c\td", "a b c d")]
        [TestCase("\u4F60\u597D", "\u4F60\u597D")]
        [TestCase("\U0001F600 x", "\U0001F600 x")]
        [TestCase("", "")]
        [TestCase(null, "")]
        public void TypedKeepsEveryCharacterAndOnlyMakesTheSpacesAndTheCompositionRegular(string text, string expected)
        {
            Assert.That(PickerNameText.Typed(text), Is.EqualTo(expected));
        }

        [TestCase("ab", 2)]
        [TestCase("a b", 2)]
        [TestCase("\u00E9\u00E9", 2)]
        [TestCase("\u4F60\u597D", 2)]
        [TestCase("\u0E2A\u0E27\u0E31\u0E2A", 3, TestName = "Thai: a combining vowel mark is not a letter")]
        [TestCase("!!", 0)]
        [TestCase("\u2728\u2728", 0)]
        [TestCase("\U0001F600\U0001F600", 0)]
        [TestCase("\U0001D400\U0001D401", 2, TestName = "mathematical letters outside the BMP count once each")]
        [TestCase("a1", 2)]
        [TestCase("", 0)]
        public void SearchableCharactersCountsTheLettersAndDigitsOfAnyScriptOnce(string typed, int expected)
        {
            Assert.That(PickerNameText.SearchableCharacters(typed), Is.EqualTo(expected));
        }

        [TestCase("!!")]
        [TestCase("%%")]
        [TestCase("__")]
        [TestCase("   ")]
        [TestCase("")]
        [TestCase(null)]
        public void ANameSearchThatIsEmptyAfterCleaningBuildsNoStatementSoItFindsNothingNotEverything(string query)
        {
            Assert.That(MySQLUserData.BuildPickerStatement("users", query, out _), Is.Null);
        }

        [Test]
        public void OneWordLooksForEitherNameAndTwoWordsForFirstAndLast()
        {
            string one = MySQLUserData.BuildPickerStatement("users", "Smi", out var oneParams);
            Assert.That(one, Does.Contain("username like ?first OR lastname like ?first").And.Contain("LIMIT 100"));
            Assert.That(oneParams["?first"], Is.EqualTo("Smi%"));

            string two = MySQLUserData.BuildPickerStatement("users", "John Smi", out var twoParams);
            Assert.That(two, Does.Contain("username like ?first AND lastname like ?second").And.Contain("LIMIT 100"));
            Assert.That(twoParams["?first"], Is.EqualTo("John%"));
            Assert.That(twoParams["?second"], Is.EqualTo("Smi%"));
        }

        [Test]
        public void AnEmptyWordNeverBecomesAWildcard()
        {
            // "!! a" and " a" used to find every first name with a last name starting with "a"; the empty word is dropped.
            MySQLUserData.BuildPickerStatement("users", "!! a", out var parameters);
            Assert.That(parameters.ContainsKey("?second"), Is.False);
            Assert.That(parameters["?first"], Is.EqualTo("a%"));

            MySQLUserData.BuildPickerStatement("users", "a !", out var trailing);
            Assert.That(trailing.ContainsKey("?second"), Is.False);
            Assert.That(trailing["?first"], Is.EqualTo("a%"));
        }

        [Test]
        public void ALikeWildcardTheCleaningMissedStillCannotReachTheStatement()
        {
            MySQLUserData.BuildPickerStatement("users", "a%_b", out var parameters);

            Assert.That(parameters["?first"], Is.EqualTo("ab%"), "the user server calls this with whatever the region sent: '%' and '_' are gone");
        }
    }
}
