using Halcyon.Data;
using Halcyon.Data.MySQL;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The text a name search is made from (brief 20 session C review): the characters the legacy search keeps are ASCII letters and digits and the space between a first and a last name, and a text with
    /// none of them finds nothing, where it used to build <c>LIKE '%'</c> and list the first hundred accounts.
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
        [TestCase("éé", "")]
        [TestCase("Éric", "ric")]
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

        [TestCase("!!")]
        [TestCase("%%")]
        [TestCase("__")]
        [TestCase("éé")]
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
