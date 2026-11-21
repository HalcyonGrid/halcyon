using System;
using System.Linq;
using Halcyon.Framework.Names;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The reserved name patterns (handoff brief 62, part B item 4): plain text with <c>*</c> for any run of characters, not a regular expression; the pattern and the candidate are case folded,
    /// skeletonised and stripped of combining marks before they are compared.
    /// </summary>
    [TestFixture]
    public class ReservedNamePatternsTests
    {
        private static ReservedNamePatterns Of(params string[] patterns)
        {
            return ReservedNamePatterns.Compile(patterns);
        }

        [TestCase("Halcyon Help")]
        [TestCase("HALCYON")]
        [TestCase("halcyon.smith")]
        [TestCase("The Halcyon")]
        [TestCase("HALCYØN")]           // O with a stroke: O and a combining mark
        [TestCase("Hälcyon")]           // a with a dieresis
        [TestCase("Ηalcyon")]           // Greek capital Eta
        [TestCase("Ha1cyon")]                // the digit one is a look-alike of l
        [TestCase("Ha\u200Dlcyon")]          // a zero width joiner
        [TestCase("Ｈａｌｃｙｏｎ")]   // fullwidth letters
        public void ABothEndedPatternStopsEveryFamilyMember(string name)
        {
            Assert.That(Of("*halcyon*").Matches(name), Is.True, name);
        }

        [TestCase("Admin")]
        [TestCase("ADMIN")]
        [TestCase("Аdmin")]             // Cyrillic capital A
        [TestCase("Admın")]             // dotless i
        public void AnExactPatternMatchesTheWholeNameOnly(string name)
        {
            Assert.That(Of("admin").Matches(name), Is.True, name);
        }

        [TestCase("Admiral")]
        [TestCase("Administrator")]
        [TestCase("My Admin")]
        [TestCase("Admin2")]
        [TestCase("")]
        public void AnExactPatternDoesNotMatchLongerOrShorterNames(string name)
        {
            Assert.That(Of("admin").Matches(name), Is.False, name);
        }

        [Test]
        public void AStarAtTheStartTheEndAndTheMiddle()
        {
            Assert.That(Of("*linden").Matches("Philip Linden"), Is.True);
            Assert.That(Of("*linden").Matches("Linden Lab"), Is.False, "no star at the end: the name must end with it");
            Assert.That(Of("linden*").Matches("Linden Lab"), Is.True);
            Assert.That(Of("linden*").Matches("Philip Linden"), Is.False, "no star at the start: the name must begin with it");
            Assert.That(Of("*linden*").Matches("Philip Linden Lab"), Is.True);
            Assert.That(Of("lin*den").Matches("Lin the den"), Is.True);
            Assert.That(Of("lin*den").Matches("Lin the den."), Is.False);
            Assert.That(Of("a*b*c").Matches("a1b2c"), Is.True);
            Assert.That(Of("a*b*c").Matches("a1c2b"), Is.False, "the parts come in order");
            Assert.That(Of("a*b*c").Matches("abc"), Is.True, "a star may match nothing");
        }

        [Test]
        public void TheEndsOfAPatternAreNotMatchedTwice()
        {
            Assert.That(Of("ab*ba").Matches("aba"), Is.False, "the parts may not overlap");
            Assert.That(Of("ab*ba").Matches("abba"), Is.True);
        }

        [Test]
        public void SeveralPatternsMatchIfAnyDoes()
        {
            ReservedNamePatterns patterns = Of("*halcyon*", "staff", "*linden*");

            Assert.That(patterns.Count, Is.EqualTo(3));
            Assert.That(patterns.Matches("Staff"), Is.True);
            Assert.That(patterns.Matches("Linden Lab"), Is.True);
            Assert.That(patterns.Matches("Alice Smith"), Is.False);
        }

        [Test]
        public void AnEmptyListMatchesNothing()
        {
            Assert.That(Of().Matches("Anything"), Is.False);
        }

        [Test]
        public void AnInvalidPatternInTheStoredListIsIgnoredNotFatal()
        {
            ReservedNamePatterns patterns = Of("*", "", "   ", "admin");

            Assert.That(patterns.Count, Is.EqualTo(1), "a lone star would block every name; it and the blank ones are left out");
            Assert.That(patterns.Matches("Alice"), Is.False);
            Assert.That(patterns.Matches("admin"), Is.True);
        }

        [TestCase("*halcyon*", true)]
        [TestCase("admin", true)]
        [TestCase("a*b*c", true)]
        [TestCase("**halcyon", true)]
        [TestCase("*", false)]
        [TestCase("**", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        [TestCase("   ", false)]
        [TestCase(" admin", false)]
        [TestCase("admin\n", false)]
        [TestCase("ad\u200Bmin", false)]
        public void APatternIsAWordWithStarsAndNothingElse(string pattern, bool valid)
        {
            Assert.That(ReservedNamePatterns.IsValidPattern(pattern), Is.EqualTo(valid));
        }

        [Test]
        public void APatternOfTheLimitIsValidAndLongerIsNot()
        {
            Assert.That(ReservedNamePatterns.IsValidPattern(new string('a', ReservedNamePatterns.MaxPatternLength)), Is.True);
            Assert.That(ReservedNamePatterns.IsValidPattern(new string('a', ReservedNamePatterns.MaxPatternLength + 1)), Is.False);
        }

        [Test]
        public void AListOfMoreThanTheLimitIsCutNotWorkedThrough()
        {
            string[] many = Enumerable.Range(0, ReservedNamePatterns.MaxPatterns + 50).Select(i => "word" + i).ToArray();

            Assert.That(Of(many).Count, Is.EqualTo(ReservedNamePatterns.MaxPatterns));
        }

        [Test]
        public void ARegularExpressionIsOnlyText()
        {
            ReservedNamePatterns patterns = Of("(a+)+$");

            Assert.That(patterns.Matches(new string('a', 40) + "!"), Is.False, "no backtracking: it is the literal text (a+)+$");
            Assert.That(patterns.Matches("(a+)+$"), Is.True);
        }

        [Test]
        public void MatchingALongNameAgainstAManyStarPatternIsFast()
        {
            ReservedNamePatterns patterns = Of("a*a*a*a*a*a*a*a*a*a*b");
            string name = new string('a', 250) + "c";

            System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
            Assert.That(patterns.Matches(name), Is.False);
            Assert.That(watch.ElapsedMilliseconds, Is.LessThan(200), "leftmost matching, no backtracking");
        }
    }
}
