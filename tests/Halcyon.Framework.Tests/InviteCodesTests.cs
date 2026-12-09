using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Halcyon.Framework.Communications.Services;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// An invitation code (ADR 0051 decision 5.1, brief 123 item C1 stage 3): 20 characters of Crockford's base 32 from a cryptographic source, shown in four groups of five, accepted back in any letter case with spaces or
    /// dashes anywhere (the owner's rule: input is forgiven, output is strict), and kept only as its SHA-256.
    /// </summary>
    [TestFixture]
    public class InviteCodesTests
    {
        private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

        [Test]
        public void ACodeIsFourGroupsOfFiveCharactersOfTheAlphabet()
        {
            Regex shape = new Regex("^[0-9A-HJKMNP-TV-Z]{5}(-[0-9A-HJKMNP-TV-Z]{5}){3}$");
            for (int i = 0; i < 200; i++)
                Assert.That(InviteCodes.Generate(), Does.Match(shape));
        }

        [Test]
        public void CodesDoNotRepeatAndUseTheWholeAlphabet()
        {
            HashSet<string> seen = new HashSet<string>();
            HashSet<char> characters = new HashSet<char>();
            for (int i = 0; i < 2000; i++)
            {
                string code = InviteCodes.Generate();
                Assert.That(seen.Add(code), Is.True, "a repeated code");
                foreach (char c in code.Replace("-", String.Empty))
                    characters.Add(c);
            }

            Assert.That(characters, Is.EquivalentTo(Alphabet.ToCharArray()), "40000 characters from a uniform source reach all 32 symbols");
        }

        [Test]
        public void AGeneratedCodeNormalisesToItselfWithoutTheDashes()
        {
            string code = InviteCodes.Generate();

            Assert.That(InviteCodes.TryNormalise(code, out string normalised), Is.True);
            Assert.That(normalised, Is.EqualTo(code.Replace("-", String.Empty)));
            Assert.That(normalised, Has.Length.EqualTo(InviteCodes.Length));
        }

        [TestCase("abcde-fghjk-mnpqr-stvwx", "ABCDEFGHJKMNPQRSTVWX")]
        [TestCase("ABCDE FGHJK MNPQR STVWX", "ABCDEFGHJKMNPQRSTVWX")]
        [TestCase("  ab cd-e fg hjk mnpq-r stv wx  ", "ABCDEFGHJKMNPQRSTVWX")]
        [TestCase("a-b-c-d-e-f-g-h-j-k-m-n-p-q-r-s-t-v-w-x", "ABCDEFGHJKMNPQRSTVWX")]
        [TestCase("ABCDEFGHJKMNPQRSTVWX", "ABCDEFGHJKMNPQRSTVWX")]
        [TestCase("abcde\tfghjk mnpqr‐stvwx", "ABCDEFGHJKMNPQRSTVWX", Description = "a tab, a no-break space and a Unicode hyphen are separators too")]
        [TestCase("ＡＢＣＤＥ－ＦＧＨＪＫ－ＭＮＰＱＲ－ＳＴＶＷＸ", "ABCDEFGHJKMNPQRSTVWX", Description = "full-width letters, as an input method may type them")]
        [TestCase("0123o-1l1i1-23456-789ab", "012301111123456789AB", Description = "Crockford: O is 0, I and L are 1")]
        public void ACodeIsAcceptedInAnyCaseWithSpacesAndDashesAnywhere(string typed, string expected)
        {
            Assert.That(InviteCodes.TryNormalise(typed, out string normalised), Is.True, typed);
            Assert.That(normalised, Is.EqualTo(expected));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("   ")]
        [TestCase("ABCDE-FGHJK-MNPQR-STVW")]
        [TestCase("ABCDE-FGHJK-MNPQR-STVWXY")]
        [TestCase("ABCDE-FGHJK-MNPQR-STVWU", Description = "U is not in the alphabet")]
        [TestCase("ABCDE-FGHJK-MNPQR-STVW!")]
        [TestCase("ABCDE-FGHJK-MNPQR-STVWé")]
        [TestCase("ABCDE-FGHJK-MNPQR-STVW١", Description = "an Arabic-Indic digit is not a digit here")]
        public void ASpellingThatCannotBeACodeIsRefused(string typed)
        {
            Assert.That(InviteCodes.TryNormalise(typed, out string normalised), Is.False);
            Assert.That(normalised, Is.Null.Or.Empty);
        }

        [Test]
        public void AVeryLongTextIsRefusedAtOnceAndAnUnpairedSurrogateDoesNotThrow()
        {
            Assert.That(InviteCodes.TryNormalise(new string('A', 100000), out _), Is.False);
            Assert.That(InviteCodes.TryNormalise("ABCDE-FGHJK-MNPQR-STVW\ud800", out _), Is.False);
        }

        [Test]
        public void TheHashIsTheSha256OfTheNormalisedCodeInLowerCaseHexadecimal()
        {
            const string normalised = "ABCDEFGHJKMNPQRSTVWX";

            string hash = InviteCodes.Hash(normalised);

            Assert.That(hash, Has.Length.EqualTo(64));
            Assert.That(hash, Does.Match("^[0-9a-f]{64}$"));
            Assert.That(hash, Is.EqualTo(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalised))).ToLowerInvariant()));
            Assert.That(InviteCodes.Hash("ABCDEFGHJKMNPQRSTVWY"), Is.Not.EqualTo(hash));
        }
    }
}
