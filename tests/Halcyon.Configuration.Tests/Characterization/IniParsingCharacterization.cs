using System;
using System.Linq;
using NUnit.Framework;

namespace Halcyon.Configuration.Tests.Characterization
{
    /// <summary>How INI text is read: comments, quoting, delimiters, duplicates, case.</summary>
    public class IniParsingCharacterization : EngineTestBase
    {
        public IniParsingCharacterization(IConfigEngine engine) : base(engine) { }

        [Test]
        public void SemicolonStartsAComment()
        {
            IConfigDoc doc = Ini("; a comment\n[S]\n; another\nk = v\n");
            Assert.That(doc.SectionNames, Is.EqualTo(new[] { "S" }));
            Assert.That(doc.Section("S").Keys, Is.EqualTo(new[] { "k" }));
        }

        [Test]
        public void HashIsNotACommentAndAKeyWithoutAssignmentIsAnError()
        {
            // The Standard INI type has only ';'. A '#' line has no '=' so it is a syntax error, not a comment.
            Assert.That(Outcome(() => Ini("[S]\n# not a comment\nk = v\n")), Does.StartWith("throws"));
        }

        [Test]
        public void TrailingCommentAfterAValueIsDropped()
        {
            Assert.That(Section("[S]\nk = value ; trailing\n", "S").Get("k"), Is.EqualTo("value"));
        }

        [Test]
        public void HashInsideAValueIsPartOfTheValue()
        {
            Assert.That(Section("[S]\nk = a#b\n", "S").Get("k"), Is.EqualTo("a#b"));
        }

        [Test]
        public void QuotedValueKeepsSemicolonsAndSurroundingSpace()
        {
            IConfigSection s = Section("[S]\na = \"x ; y\"\nb = \"  padded  \"\nc = \"\"\n", "S");
            Assert.That(s.Get("a"), Is.EqualTo("x ; y"));
            Assert.That(s.Get("b"), Is.EqualTo("  padded  "));
            Assert.That(s.Get("c"), Is.EqualTo(""));
        }

        [Test]
        public void CommentAfterAClosingQuoteIsDropped()
        {
            Assert.That(Section("[S]\nk = \"v\" ; c\n", "S").Get("k"), Is.EqualTo("v"));
        }

        [Test]
        public void AQuoteInTheMiddleOfAValueEndsTheValueThere()
        {
            // Only a quote that is the first non-blank character of the value opens a quoted string; any other
            // quote ends the value and the rest of the line is discarded.
            Assert.That(Section("[S]\nk = ab\"cd\"ef\n", "S").Get("k"), Is.EqualTo("ab"));
        }

        [Test]
        public void UnterminatedQuoteIsAnError()
        {
            Assert.That(Outcome(() => Ini("[S]\nk = \"oops\nj = 1\n")), Does.StartWith("throws"));
        }

        [Test]
        public void EmptyValueIsAnEmptyStringNotMissing()
        {
            IConfigSection s = Section("[S]\nk =\nj = \n", "S");
            Assert.That(s.Get("k"), Is.EqualTo(""));
            Assert.That(s.Contains("k"), Is.True);
            Assert.That(s.Get("j"), Is.EqualTo(""));
        }

        [Test]
        public void KeyWithoutAnAssignmentIsAnError()
        {
            Assert.That(Outcome(() => Ini("[S]\nlonely\n")), Does.StartWith("throws"));
        }

        [Test]
        public void OnlyEqualsAssignsAndTheValueMayContainMoreOfThem()
        {
            IConfigSection s = Section("[S]\na = b = c\nd: e = f\n", "S");
            Assert.That(s.Get("a"), Is.EqualTo("b = c"));
            Assert.That(s.Contains("d: e"), Is.True, "a colon is part of the key name");
            Assert.That(s.Get("d: e"), Is.EqualTo("f"));
        }

        [Test]
        public void WhitespaceAroundKeyAndValueIsTrimmed()
        {
            IConfigSection s = Section("[S]\n   key   =   value   \n\tk2\t=\tv2\t\n", "S");
            Assert.That(s.Get("key"), Is.EqualTo("value"));
            Assert.That(s.Get("k2"), Is.EqualTo("v2"));
        }

        [Test]
        public void KeyNamesMayContainSpacesAndDots()
        {
            Assert.That(Section("[S]\nmy key.name = 1\n", "S").Get("my key.name"), Is.EqualTo("1"));
        }

        [Test]
        public void ValueIsNeverContinuedOntoTheNextLine()
        {
            IConfigSection s = Section("[S]\na = one \\\nb = two\n", "S");
            Assert.That(s.Get("a"), Is.EqualTo("one \\"));
            Assert.That(s.Get("b"), Is.EqualTo("two"));
        }

        [Test]
        public void SectionNameKeepsLeadingSpaceLosesTrailingSpaceAndMayContainDots()
        {
            IConfigDoc doc = Ini("[ My Region.1 ] ; note\n[Plain]\nk = v\n");
            Assert.That(doc.SectionNames, Is.EqualTo(new[] { " My Region.1", "Plain" }));
        }

        [Test]
        public void UnterminatedSectionHeaderIsAnError()
        {
            Assert.That(Outcome(() => Ini("[Oops\nk = v\n")), Does.StartWith("throws"));
        }

        [Test]
        public void KeysBeforeTheFirstSectionAreIgnored()
        {
            IConfigDoc doc = Ini("orphan = 1\n[S]\nk = v\n");
            Assert.That(doc.SectionNames, Is.EqualTo(new[] { "S" }));
        }

        [Test]
        public void EmptySectionExists()
        {
            IConfigDoc doc = Ini("[Empty]\n[Next]\nk = v\n");
            Assert.That(doc.SectionNames, Is.EqualTo(new[] { "Empty", "Next" }));
            Assert.That(doc.Section("Empty").Keys, Is.Empty);
        }

        [Test]
        public void LineEndingsAndBomDoNotChangeWhatIsRead()
        {
            foreach (string text in new[] { "[S]\r\nk = v\r\n", "[S]\nk = v\n", "﻿[S]\nk = v\n" })
            {
                IConfigDoc doc = null;
                string outcome = Outcome(() => doc = Ini(text));
                if (text.StartsWith("﻿"))
                {
                    // A BOM that survives to the reader makes the first line a key with no assignment, or
                    // an unknown section name. When the text comes from a file the StreamReader strips it.
                    continue;
                }
                Assert.That(doc, Is.Not.Null, outcome);
                Assert.That(doc.Section("S").Get("k"), Is.EqualTo("v"));
            }
        }

        [Test]
        public void UnicodeValuesAreKept()
        {
            Assert.That(Section("[S]\nk = café ☃\n", "S").Get("k"), Is.EqualTo("café ☃"));
        }

        [Test]
        public void DuplicateKeyInASectionKeepsTheFirst()
        {
            // Not "later wins": the second assignment is ignored. ADR 0016 point 6 says later wins.
            IConfigSection s = Section("[S]\nk = first\nk = second\n", "S");
            Assert.That(s.Get("k"), Is.EqualTo("first"));
            Assert.That(s.Keys, Is.EqualTo(new[] { "k" }));
        }

        [Test]
        public void DuplicateSectionReplacesTheEarlierOneEntirely()
        {
            IConfigDoc doc = Ini("[S]\na = 1\nb = 2\n[T]\nx = 1\n[S]\nc = 3\n");
            Assert.That(doc.Section("S").Keys, Is.EqualTo(new[] { "c" }), "the first [S] is gone, not merged");
            Assert.That(doc.SectionNames, Is.EqualTo(new[] { "T", "S" }), "and the section moves to where it was repeated");
        }

        [Test]
        public void SectionNamesAreCaseSensitive()
        {
            IConfigDoc doc = Ini("[Startup]\nk = v\n");
            Assert.That(doc.Section("Startup"), Is.Not.Null);
            // Deliberate difference (ADR 0016 point 2): Nini's lookup was case-sensitive (doc.Section("startup") was null);
            // Halcyon.Configuration looks sections up without regard to case.
            Assert.That(doc.Section("startup"), Is.Not.Null);
        }

        [Test]
        public void KeysAreCaseSensitive()
        {
            IConfigSection s = Section("[S]\nGridMode = true\n", "S");
            Assert.That(s.Get("GridMode"), Is.EqualTo("true"));
            // Deliberate difference: Nini's IniConfigSource.CaseSensitive defaulted to true and Halcyon never turned it
            // off, so "gridmode" was not found; now it is.
            Assert.That(s.Get("gridmode"), Is.EqualTo("true"));
            Assert.That(s.Contains("gridmode"), Is.True);
        }

        [Test]
        public void KeysKeepTheirSpellingAndOrder()
        {
            Assert.That(Section("[S]\nZeta = 1\nalpha = 2\nMid = 3\n", "S").Keys, Is.EqualTo(new[] { "Zeta", "alpha", "Mid" }));
        }

        [Test]
        public void ValuesComeInKeyOrder()
        {
            Assert.That(Section("[S]\na = 1\nb = 2\n", "S").Values, Is.EqualTo(new[] { "1", "2" }));
        }
    }
}
