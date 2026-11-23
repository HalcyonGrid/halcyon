using System;
using System.Linq;
using NUnit.Framework;

namespace Halcyon.UnicodeData.Tests
{
    /// <summary>
    /// The look-alike data generator (handoff brief 62, part B): the files are parsed as text and nothing in them runs; a line it cannot read stops it with the line's number; the output
    /// names the Unicode version and the files' dates, is the same for the same input and is refused when the three files are not of one Unicode version.
    /// </summary>
    [TestFixture]
    public class UnicodeDataGeneratorTests
    {
        private const string Confusables = "# confusables.txt\n# Date: 2026-08-06, 01:05:35 GMT\n# Unicode Security Mechanisms for UTS #39\n# Version: 18.0.0\n\n"
            + "0030 ;\t004F ;\tMA\t# ( 0 → O ) DIGIT ZERO → LATIN CAPITAL LETTER O\t# \n"
            + "006D ;\t0072 006E ;\tMA\t# ( m → rn ) LATIN SMALL LETTER M → LATIN SMALL LETTER R, LATIN SMALL LETTER N\t# \n"
            + "1D400 ;\t0041 ;\tMA\t# math bold A\n"
            + "0430 ;\t0061 ;\tMA\t# ( a ) CYRILLIC SMALL LETTER A → LATIN SMALL LETTER A\n";

        private const string Identifier = "# IdentifierStatus.txt\n# Date: 2026-04-13, 16:55:34 GMT\n# Unicode Security Mechanisms for UTS #39\n# Version: 18.0.0\n\n"
            + "0027          ; Allowed    # 1.1        APOSTROPHE\n"
            + "002D..002E    ; Allowed    # 1.1    [2] HYPHEN-MINUS..FULL STOP\n"
            + "0030..0039    ; Allowed    # 1.1   [10] DIGIT ZERO..DIGIT NINE\n"
            + "002F          ; Restricted # not listed in practice\n";

        private const string Derived = "# DerivedCoreProperties-18.0.0.txt\n# Date: 2026-08-07, 16:19:42 GMT\n\n"
            + "00AD          ; Default_Ignorable_Code_Point # Cf       SOFT HYPHEN\n"
            + "200B..200F    ; Default_Ignorable_Code_Point # Cf   [5] ZERO WIDTH SPACE..RIGHT-TO-LEFT MARK\n"
            + "0041..005A    ; Alphabetic # Lu  [26] LATIN CAPITAL LETTER A..LATIN CAPITAL LETTER Z\n";

        [Test]
        public void ConfusablesAreReadWithTheirSequencesAndTheVersionAndDate()
        {
            ParsedConfusables parsed = UnicodeDataGenerator.ParseConfusables(Confusables);

            Assert.That(parsed.Version, Is.EqualTo("18.0.0"));
            Assert.That(parsed.Date, Is.EqualTo("2026-08-06"));
            Assert.That(parsed.Entries.Select(e => e.Source), Is.EqualTo(new[] { 0x30, 0x6D, 0x430, 0x1D400 }), "sorted by source");
            Assert.That(parsed.Entries.Single(e => e.Source == 0x6D).Target, Is.EqualTo(new[] { 0x72, 0x6E }));
        }

        [Test]
        public void OnlyAllowedLinesOfTheIdentifierStatusAreKeptAndRangesAreMerged()
        {
            ParsedRanges parsed = UnicodeDataGenerator.ParseIdentifierStatus(Identifier);

            Assert.That(parsed.Version, Is.EqualTo("18.0.0"));
            Assert.That(parsed.Date, Is.EqualTo("2026-04-13"));
            // 0027, 002D..002E, 0030..0039 stay three ranges (002F is Restricted and not kept; 002E and 0030 are not adjacent).
            Assert.That(parsed.Ranges, Is.EqualTo(new[] { (0x27, 0x27), (0x2D, 0x2E), (0x30, 0x39) }));
        }

        [Test]
        public void OnlyTheDefaultIgnorableLinesOfTheDerivedPropertiesAreKept()
        {
            ParsedRanges parsed = UnicodeDataGenerator.ParseDefaultIgnorable(Derived);

            Assert.That(parsed.Version, Is.EqualTo("18.0.0"), "taken from the file's own name line");
            Assert.That(parsed.Date, Is.EqualTo("2026-08-07"));
            Assert.That(parsed.Ranges, Is.EqualTo(new[] { (0xAD, 0xAD), (0x200B, 0x200F) }));
        }

        [TestCase("0030 ; 004F MA\n", "line 6")]
        [TestCase("00ZZ ; 004F ; MA\n", "line 6")]
        [TestCase("0030 0031 ; 004F ; MA\n", "line 6")]
        [TestCase("0030 ; D800 ; MA\n", "line 6")]
        [TestCase("0030 ; 110000 ; MA\n", "line 6")]
        [TestCase("0030 ; ; MA\n", "line 6")]
        [TestCase("0030 ; 004F ; MA\n0030 ; 0051 ; MA\n", "line 7")]
        public void AConfusablesLineItCannotReadStopsItWithTheLineNumber(string line, string where)
        {
            string header = "# confusables.txt\n# Date: 2026-08-06, 01:05:35 GMT\n# Version: 18.0.0\n\n";
            FormatException e = Assert.Throws<FormatException>(() => UnicodeDataGenerator.ParseConfusables(header + "\n" + line));
            Assert.That(e.Message, Does.Contain(where));
        }

        [Test]
        public void AFileWithNoVersionOrDateIsRefused()
        {
            Assert.Throws<FormatException>(() => UnicodeDataGenerator.ParseConfusables("0030 ; 004F ; MA\n"));
            Assert.Throws<FormatException>(() => UnicodeDataGenerator.ParseIdentifierStatus("# Version: 18.0.0\n0027 ; Allowed\n"));
        }

        [Test]
        public void FilesOfDifferentUnicodeVersionsAreNotMixed()
        {
            ParsedConfusables conf = UnicodeDataGenerator.ParseConfusables(Confusables);
            ParsedRanges id = UnicodeDataGenerator.ParseIdentifierStatus(Identifier.Replace("18.0.0", "17.0.0", StringComparison.Ordinal));
            ParsedRanges di = UnicodeDataGenerator.ParseDefaultIgnorable(Derived);

            FormatException e = Assert.Throws<FormatException>(() => UnicodeDataGenerator.Render(conf, id, di, ProfileAdditions.None));
            Assert.That(e.Message, Does.Contain("version"));
        }

        [Test]
        public void TheOffsetsCountUtf16UnitsOfTheTargetsNotTheCharactersOfTheEscapedText()
        {
            string text = UnicodeDataGenerator.Render(UnicodeDataGenerator.ParseConfusables(Confusables), UnicodeDataGenerator.ParseIdentifierStatus(Identifier),
                UnicodeDataGenerator.ParseDefaultIgnorable(Derived), ProfileAdditions.None);

            // Sources 0030, 006D, 0430, 1D400 have prototypes of 1, 2, 1 and 1 units: O, rn, a, A.
            Assert.That(text, Does.Contain("0, 1, 3, 4, 5,"));
        }

        [Test]
        public void ATargetOutsideTheBasicMultilingualPlaneIsTwoUnitsAndWrittenAsASurrogatePair()
        {
            string conf = Confusables + "0041 ;\t1D400 ;\tMA\t# a made-up entry\n";
            string text = UnicodeDataGenerator.Render(UnicodeDataGenerator.ParseConfusables(conf), UnicodeDataGenerator.ParseIdentifierStatus(Identifier),
                UnicodeDataGenerator.ParseDefaultIgnorable(Derived), ProfileAdditions.None);

            Assert.That(text, Does.Contain("\\uD835\\uDC00"));
            // Sorted sources 0030, 0041, 006D, 0430, 1D400: prototypes of 1, 2, 2, 1 and 1 units.
            Assert.That(text, Does.Contain("0, 1, 3, 5, 6, 7,"));
        }

        [Test]
        public void TheOutputNamesTheVersionAndDatesAndIsTheSameEveryTime()
        {
            ParsedConfusables conf = UnicodeDataGenerator.ParseConfusables(Confusables);
            ParsedRanges id = UnicodeDataGenerator.ParseIdentifierStatus(Identifier);
            ParsedRanges di = UnicodeDataGenerator.ParseDefaultIgnorable(Derived);

            string first = UnicodeDataGenerator.Render(conf, id, di, ProfileAdditions.None);
            string second = UnicodeDataGenerator.Render(conf, id, di, ProfileAdditions.None);

            Assert.That(second, Is.EqualTo(first));
            Assert.That(first, Does.Contain("// <auto-generated"));
            Assert.That(first, Does.Contain("UnicodeVersion = \"18.0.0\""));
            Assert.That(first, Does.Contain("2026-08-06"));
            Assert.That(first, Does.Contain("2026-04-13"));
            Assert.That(first, Does.Contain("2026-08-07"));
            Assert.That(first, Does.Contain("0x1D400"), "a sources table in hexadecimal");
            Assert.That(first, Does.Contain("\\u0072\\u006E"), "the target of m is the two letters r and n, written as escapes so no invisible character is in the file");
            Assert.That(first.Any(c => c > 0x7E || (c < 0x20 && c != '\n')), Is.False, "the generated file is plain ASCII");
        }
    }
}
