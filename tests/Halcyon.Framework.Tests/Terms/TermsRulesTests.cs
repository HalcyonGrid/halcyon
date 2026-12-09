using System;
using System.Linq;
using Halcyon.Framework.Communications.Services;
using NUnit.Framework;

namespace Halcyon.Framework.Tests.Terms
{
    /// <summary>
    /// The words of the terms settings (ADR 0051 decisions 2 and 8, brief 123 item C2): a version is a label of up to 32 characters of letters, digits, dot, dash and underscore; <c>[Terms] require</c> is a list of
    /// <c>signup</c> and <c>login</c>. One reading for the configuration, the row <c>terms_version</c> and <c>PUT /v1/grid/terms</c>; no message quotes what was typed.
    /// </summary>
    [TestFixture]
    public sealed class TermsRulesTests
    {
        [TestCase("1")]
        [TestCase("2026-12-09")]
        [TestCase("v1.2_final")]
        [TestCase("A")]
        [TestCase("abcdefghijklmnopqrstuvwxyz012345")]
        public void AVersionOf1To32LettersDigitsDotDashAndUnderscoreIsOne(string version)
        {
            Assert.That(TermsRules.VersionProblem(version), Is.Null);
            Assert.That(TermsRules.IsValidVersion(version), Is.True);
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase(" ")]
        [TestCase("abcdefghijklmnopqrstuvwxyz0123456")]
        [TestCase("two words")]
        [TestCase(" padded")]
        [TestCase("café")]
        [TestCase("a/b")]
        [TestCase("a;b")]
        [TestCase("a'b")]
        [TestCase("line\nbreak")]
        [TestCase("١٢")]
        public void AnythingElseIsNotAVersionAndTheSentenceQuotesNothing(string version)
        {
            string problem = TermsRules.VersionProblem(version);

            Assert.That(problem, Is.Not.Null);
            Assert.That(TermsRules.IsValidVersion(version), Is.False);
            if (!String.IsNullOrWhiteSpace(version))
                Assert.That(problem, Does.Not.Contain(version.Trim()));
        }

        [Test]
        public void TheRequireWordsAreSignupAndLoginInTheirOwnOrderAndEachOnce()
        {
            Assert.That(TermsRules.NormaliseRequire(Array.Empty<string>()), Is.Empty);
            Assert.That(TermsRules.NormaliseRequire(new[] { "login", "SignUp", " login " }), Is.EqualTo(new[] { "signup", "login" }));
            Assert.That(TermsRules.NormaliseRequire(new[] { "login" }), Is.EqualTo(new[] { "login" }));
        }

        [TestCase("signup,everyone")]
        [TestCase("sign-up")]
        [TestCase("registration")]
        [TestCase("true")]
        public void AnUnknownRequireWordIsRefusedAndTheMessageNamesNoWord(string words)
        {
            string[] list = words.Split(',');

            string problem = TermsRules.RequireProblem(list);

            Assert.That(problem, Is.Not.Null);
            Assert.That(problem, Does.Contain("signup").And.Contain("login"));
            foreach (string word in list.Where(w => w != "signup"))
                Assert.That(problem, Does.Not.Contain(word));
            Assert.Throws<ArgumentException>(() => TermsRules.NormaliseRequire(list));
        }

        [Test]
        public void TheAcceptanceWordsAreTheOnesTheAdminApiAndThePagesUse()
        {
            Assert.That(TermsRules.ViaWord(TermsRules.ViaSignUp), Is.EqualTo("sign-up"));
            Assert.That(TermsRules.ViaWord(TermsRules.ViaLogin), Is.EqualTo("login"));
            Assert.That(TermsRules.ViaWord(TermsRules.ViaAccountPage), Is.EqualTo("account-page"));
            Assert.That(TermsRules.ViaWord(9), Is.EqualTo("unknown"));
            Assert.That((TermsRules.ViaSignUp, TermsRules.ViaLogin, TermsRules.ViaAccountPage), Is.EqualTo((1, 2, 3)), "the values of the table's via column (ADR 0051 decision 15)");
        }
    }
}
