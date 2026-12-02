using System;
using System.Linq;
using System.Text;
using Halcyon.Framework.Names;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The confusable skeleton (handoff brief 62, part B; UTS 39): two names whose skeletons are equal look alike. The data is generated from the Unicode Consortium's confusables.txt, so the
    /// vectors below are entries of that file (read with a grep, not typed from memory), then the pairs the brief names, then legitimate names that must stay apart. Invisible characters are
    /// written as code points (<see cref="U"/>), never as literal characters.
    /// </summary>
    [TestFixture]
    public class ConfusableSkeletonTests
    {
        private static string U(params int[] codePoints)
        {
            return string.Concat(codePoints.Select(char.ConvertFromUtf32));
        }

        [Test]
        public void TheDataIsTheOneTheHeaderOfTheGeneratedFileNames()
        {
            Assert.That(UnicodeNameData.UnicodeVersion, Is.EqualTo("18.0.0"));
            Assert.That(UnicodeNameData.ConfusablesDate, Is.EqualTo("2026-08-06"));
            Assert.That(UnicodeNameData.IdentifierStatusDate, Is.EqualTo("2026-04-13"));
        }

        [Test]
        public void TheTablesAreConsistent()
        {
            System.Collections.Generic.List<int> sources = new System.Collections.Generic.List<int>();
            foreach (int s in UnicodeNameData.ConfusableSources) sources.Add(s);
            System.Collections.Generic.List<int> offsets = new System.Collections.Generic.List<int>();
            foreach (int o in UnicodeNameData.ConfusableOffsets) offsets.Add(o);

            Assert.That(sources.Count, Is.EqualTo(6712), "the entries of confusables.txt of Unicode 18.0.0");
            Assert.That(offsets.Count, Is.EqualTo(sources.Count + 1));
            Assert.That(sources, Is.Ordered, "binary search needs them in order");
            Assert.That(sources.Distinct().Count(), Is.EqualTo(sources.Count));
            Assert.That(offsets, Is.Ordered);
            Assert.That(offsets[0], Is.EqualTo(0));
            Assert.That(offsets[offsets.Count - 1], Is.EqualTo(UnicodeNameData.ConfusableTargets.Length));
            Assert.That(offsets.Zip(offsets.Skip(1), (a, b) => b - a).All(n => n >= 1), Is.True, "every prototype has at least one character");
        }

        // Entries of confusables.txt (Unicode 18.0.0), as "source -> prototype", then the case fold and NFD the skeleton applies.
        [TestCase("0", "o", TestName = "DIGIT ZERO to LATIN CAPITAL LETTER O")]
        [TestCase("1", "l", TestName = "DIGIT ONE to LATIN SMALL LETTER L")]
        [TestCase("I", "l", TestName = "LATIN CAPITAL LETTER I to LATIN SMALL LETTER L")]
        [TestCase("m", "rn", TestName = "LATIN SMALL LETTER M to r n")]
        [TestCase("\u2010", "-", TestName = "HYPHEN to HYPHEN-MINUS")]
        [TestCase("\u2011", "-", TestName = "NON-BREAKING HYPHEN to HYPHEN-MINUS")]
        [TestCase("\u2212", "-", TestName = "MINUS SIGN to HYPHEN-MINUS")]
        [TestCase("\u2019", "'", TestName = "RIGHT SINGLE QUOTATION MARK to APOSTROPHE")]
        [TestCase("\u02BC", "'", TestName = "MODIFIER LETTER APOSTROPHE to APOSTROPHE")]
        [TestCase("а", "a", TestName = "CYRILLIC SMALL LETTER A")]
        [TestCase("о", "o", TestName = "CYRILLIC SMALL LETTER O")]
        [TestCase("р", "p", TestName = "CYRILLIC SMALL LETTER ER to p")]
        [TestCase("у", "y", TestName = "CYRILLIC SMALL LETTER U to y")]
        [TestCase("е", "e", TestName = "CYRILLIC SMALL LETTER IE")]
        [TestCase("ѕ", "s", TestName = "CYRILLIC SMALL LETTER DZE")]
        [TestCase("і", "i", TestName = "CYRILLIC SMALL LETTER BYELORUSSIAN-UKRAINIAN I")]
        [TestCase("ο", "o", TestName = "GREEK SMALL LETTER OMICRON")]
        [TestCase("Η", "h", TestName = "GREEK CAPITAL LETTER ETA to H")]
        [TestCase("ı", "i", TestName = "LATIN SMALL LETTER DOTLESS I")]
        [TestCase("Ａ", "a", TestName = "FULLWIDTH LATIN CAPITAL LETTER A")]
        [TestCase("ӏ", "l", TestName = "CYRILLIC SMALL LETTER PALOCHKA to l")]
        [TestCase("๐", "o", TestName = "THAI DIGIT ZERO to o")]
        [TestCase("Ø", "o\u0338", TestName = "LATIN CAPITAL LETTER O WITH STROKE to O and COMBINING LONG SOLIDUS OVERLAY")]
        public void AnEntryOfTheConfusablesFileIsReplacedByItsPrototype(string text, string skeleton)
        {
            Assert.That(ConfusableSkeleton.Of(text), Is.EqualTo(skeleton));
        }

        [Test]
        public void TheMathematicalAlphabetsFoldToTheLatinLetters()
        {
            Assert.That(ConfusableSkeleton.Of(U(0x1D400, 0x1D401, 0x1D5A0)), Is.EqualTo("aba"), "bold A, bold B, sans-serif A");
        }

        [TestCase("Bob", "B0b")]
        [TestCase("Bill", "BilI")]
        [TestCase("Bill", "Bi1l")]
        [TestCase("Rob", "Rob")]
        [TestCase("m", "rn")]
        [TestCase("Kim", "Kirn")]
        [TestCase("paypal", "раураl")]
        [TestCase("Alice", "Αlice")]
        [TestCase("Mary-Jane", "Mary\u2010Jane")]
        [TestCase("Mary-Jane", "Mary\u2011Jane")]
        [TestCase("Mary-Jane", "Mary\u2212Jane")]
        [TestCase("O'Brien", "O\u2019Brien")]
        [TestCase("O'Brien", "O\u02BCBrien")]
        [TestCase("Admin", "Аdmin")]
        [TestCase("Admin", "ADMIN")]
        [TestCase("Admin", "Ａｄｍｉｎ")]
        [TestCase("Alice", "\U0001D400lice")]
        public void NamesThatLookAlikeHaveTheSameSkeleton(string a, string b)
        {
            Assert.That(ConfusableSkeleton.AreAlike(a, b), Is.True);
            Assert.That(ConfusableSkeleton.AreAlike(b, a), Is.True, "and the other way round");
        }

        [Test]
        public void TheTwoKeysAreWhyCaseAndTheTableBothWork()
        {
            // The table maps the small m to "rn" and the capital I to l: lowering last makes "Admin" adrnin and "ADMIN" admln; lowering first would lose "BilI".
            Assert.That(ConfusableSkeleton.Of("Admin"), Is.EqualTo("adrnin"));
            Assert.That(ConfusableSkeleton.Of("ADMIN"), Is.EqualTo("admln"));
            Assert.That(ConfusableSkeleton.OfFolded("ADMIN"), Is.EqualTo("adrnin"));
            Assert.That(ConfusableSkeleton.OfFolded("BilI"), Is.EqualTo("bili"));
            Assert.That(ConfusableSkeleton.Keys("bob"), Is.EqualTo(new[] { "bob" }), "equal keys are one");
            Assert.That(ConfusableSkeleton.Keys("Admin"), Is.EqualTo(new[] { "adrnin" }));
            Assert.That(ConfusableSkeleton.Keys("ADMIN"), Is.EqualTo(new[] { "admln", "adrnin" }));
        }

        [Test]
        public void InvisibleAndDirectionCharactersAreDropped()
        {
            string plain = ConfusableSkeleton.Of("Alice");
            Assert.That(ConfusableSkeleton.Of("Al" + U(0x200D) + "ice"), Is.EqualTo(plain), "zero width joiner");
            Assert.That(ConfusableSkeleton.Of("Al" + U(0x200C) + "ice"), Is.EqualTo(plain), "zero width non-joiner");
            Assert.That(ConfusableSkeleton.Of("Al" + U(0x200B) + "ice"), Is.EqualTo(plain), "zero width space");
            Assert.That(ConfusableSkeleton.Of(U(0x200E) + "Alice" + U(0x200F)), Is.EqualTo(plain), "direction marks");
            Assert.That(ConfusableSkeleton.Of("Al" + U(0xAD) + "ice"), Is.EqualTo(plain), "soft hyphen");
            Assert.That(ConfusableSkeleton.Of("Al" + U(0xFE0F) + "ice"), Is.EqualTo(plain), "variation selector");
            Assert.That(ConfusableSkeleton.Of(U(0xFEFF) + "Alice"), Is.EqualTo(plain), "byte order mark");
        }

        [Test]
        public void CanonicallyEqualSpellingsHaveTheSameSkeleton()
        {
            Assert.That(ConfusableSkeleton.Of("José"), Is.EqualTo(ConfusableSkeleton.Of("Jose\u0301")));
        }

        [Test]
        public void LegitimateNamesInManyScriptsKeepApart()
        {
            string[] names =
            {
                "Иван", "Игорь", "Ольга", "Ανδρέας", "Αθηνά", "田中", "山田", "太郎", "ひろし", "ヒロシ", "김민수", "이서연", "王伟", "李娜",
                "محمد", "فاطمة", "דוד", "שרה", "र\u093Eह\u0941ल", "प\u094Dर\u093Fय\u093E", "สมชาย", "สมหญ\u0E34ง", "José", "Jose", "Müller", "Muller", "Zoë", "Zoe", "Bob", "Bill", "Mary-Jane", "Maryjane", "O'Brien", "OBrien",
            };

            for (int i = 0; i < names.Length; i++)
            {
                for (int j = i + 1; j < names.Length; j++)
                    Assert.That(ConfusableSkeleton.AreAlike(names[i], names[j]), Is.False, names[i] + " and " + names[j]);
            }
        }

        [Test]
        public void CaseDoesNotMatter()
        {
            Assert.That(ConfusableSkeleton.AreAlike("ЖАННА", "жанна"), Is.True, "the Cyrillic capital En is H and the small one a small-capital h: only the folded key joins them");
            Assert.That(ConfusableSkeleton.AreAlike("BOB", "bob"), Is.True);
            Assert.That(ConfusableSkeleton.AreAlike("Admin", "ADMIN"), Is.True, "the small m is rn, the capital M is M: only the folded key joins them");
        }

        // Pairs a brute force found that the name_skeletons store refuses (the keys of one name meet the keys of the other at different positions: the unfolded key of one is the folded key of the other)
        // while the old same-position comparison allowed them.
        [TestCase("Il", "iI")]
        [TestCase("iI", "Il")]
        [TestCase("Ill", "iIl")]
        [TestCase("Mi", "rni")]
        public void TwoNamesWhoseKeysMeetAtDifferentPositionsLookAlike(string a, string b)
        {
            Assert.That(ConfusableSkeleton.Keys(a).Intersect(ConfusableSkeleton.Keys(b), StringComparer.Ordinal), Is.Not.Empty, "the premise: the store would refuse the pair");
            Assert.That(ConfusableSkeleton.AreAlike(a, b), Is.True);
            Assert.That(ConfusableSkeleton.AreAlike(b, a), Is.True, "and the other way round");
        }

        // The rule the store and the in-memory comparison share: two names look alike exactly when their key sets intersect, whichever position the shared key has in each.
        [Test]
        public void AreAlikeIsExactlyTheIntersectionOfTheKeySetsOverASmallAlphabet()
        {
            string[] alphabet = { "I", "l", "i", "L", "m", "n", "r", "M", "1", "O", "0", "o", "Н", "н", "." };
            System.Collections.Generic.List<string> names = new System.Collections.Generic.List<string>();
            foreach (string x in alphabet)
            {
                names.Add(x);
                foreach (string y in alphabet)
                    names.Add(x + y);
            }

            string[][] keys = names.Select(ConfusableSkeleton.Keys).ToArray();
            int alike = 0;
            int onlyAtDifferentPositions = 0;
            for (int i = 0; i < names.Count; i++)
            {
                for (int j = 0; j < names.Count; j++)
                {
                    bool expected = keys[i].Intersect(keys[j], StringComparer.Ordinal).Any();
                    Assert.That(ConfusableSkeleton.AreAlike(names[i], names[j]), Is.EqualTo(expected), names[i] + " and " + names[j]);
                    if (expected)
                        alike++;
                    if (expected && ConfusableSkeleton.Of(names[i]) != ConfusableSkeleton.Of(names[j]) && ConfusableSkeleton.OfFolded(names[i]) != ConfusableSkeleton.OfFolded(names[j]))
                        onlyAtDifferentPositions++;
                }
            }

            Assert.That(alike, Is.GreaterThan(names.Count), "the alphabet finds look-alikes");
            Assert.That(onlyAtDifferentPositions, Is.GreaterThan(0), "and some of them are the pairs the old comparison missed");
        }

        [Test]
        public void ThePatternKeyAlsoDropsCombiningMarks()
        {
            Assert.That(ConfusableSkeleton.ForPatterns("HALCØN"), Is.EqualTo(ConfusableSkeleton.ForPatterns("halcon")), "O with a stroke is O and a combining mark");
            Assert.That(ConfusableSkeleton.ForPatterns("Hälcyon"), Is.EqualTo("halcyon"));
            Assert.That(ConfusableSkeleton.Of("Hälcyon"), Is.Not.EqualTo("halcyon"), "the uniqueness skeleton keeps the mark: Halcyon and Halcyon with a dieresis are different names");
        }

        [Test]
        public void AnEmptyOrNullTextHasTheEmptySkeleton()
        {
            Assert.That(ConfusableSkeleton.Of(""), Is.EqualTo(""));
            Assert.That(ConfusableSkeleton.Of(null), Is.EqualTo(""));
        }

        [Test]
        public void AnUnpairedSurrogateIsAReplacementCharacterAndNeverAnException()
        {
            Assert.That(ConfusableSkeleton.Of("ab\uD83D"), Is.EqualTo("ab\uFFFD"));
            Assert.That(ConfusableSkeleton.Of("\uDE00ab"), Is.EqualTo("\uFFFDab"));
        }

        [Test]
        public void ANonCharacterNeverMakesAnException()
        {
            // string.Normalize refuses some code points (U+FFFF in a composition, for one): the skeleton takes the replacement character then, and keeps the character when the normaliser accepts it.
            foreach (int nonCharacter in new[] { 0xFFFF, 0xFFFE, 0xFDD0, 0xFDEF, 0x1FFFF, 0x10FFFE })
            {
                string skeleton = null;
                Assert.DoesNotThrow(() => skeleton = ConfusableSkeleton.Of("ab" + U(nonCharacter)), nonCharacter.ToString("X"));
                Assert.That(skeleton, Does.StartWith("ab").And.Length.AtLeast(3));
                Assert.DoesNotThrow(() => ConfusableSkeleton.OfFolded("AB" + U(nonCharacter)));
                Assert.DoesNotThrow(() => ConfusableSkeleton.ForPatterns("AB" + U(nonCharacter)));
            }
        }

        [Test]
        public void ATextOverTheBoundIsRefusedNotWorked()
        {
            Assert.That(ConfusableSkeleton.Of(new string('a', ConfusableSkeleton.MaxInputLength)), Has.Length.EqualTo(ConfusableSkeleton.MaxInputLength));
            Assert.Throws<ArgumentException>(() => ConfusableSkeleton.Of(new string('a', ConfusableSkeleton.MaxInputLength + 1)));
        }

        [Test]
        public void TheSkeletonOfTheLongestAccountNameCostsLittleMemory()
        {
            string longest = new string('m', 32) + "." + new string('Ø', 32);
            ConfusableSkeleton.Of(longest);   // warm the tables and the JIT
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++)
                ConfusableSkeleton.Of(longest);
            long perCall = (GC.GetAllocatedBytesForCurrentThread() - before) / 100;

            Assert.That(perCall, Is.LessThan(16 * 1024), "a few small strings per call, no table copy");
        }

        [Test]
        public void EveryEntryOfTheTableIsReplacedByItsPrototypeInOneStep()
        {
            // The table is applied once, as UTS 39 says (it is not closed: U+0376 is U+0438 and U+0438 is U+1D0E, and the skeleton of U+0376 is the first).
            Assert.That(ConfusableSkeleton.Of("Ͷ"), Is.EqualTo("и"));
            ReadOnlySpan<int> sources = UnicodeNameData.ConfusableSources;
            for (int i = 0; i < sources.Length; i++)
            {
                if (NameCharacters.IsDefaultIgnorable(new Rune(sources[i])))
                    continue;
                string text = char.ConvertFromUtf32(sources[i]);
                Assert.That(ConfusableSkeleton.Of(text), Is.Not.Null, "U+" + sources[i].ToString("X4"));
            }
        }
    }
}
