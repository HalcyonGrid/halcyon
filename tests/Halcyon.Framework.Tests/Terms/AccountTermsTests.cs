using System;
using System.Linq;
using Halcyon.Data.MySQL;
using Halcyon.Framework.Communications.Services;
using Halcyon.Testing;
using NUnit.Framework;

namespace Halcyon.Framework.Tests.Terms
{
    /// <summary>
    /// <see cref="AccountTerms"/>: what the user server knows of the terms (ADR 0051 decision 8). The version is what the grid has now (read each time, so that a change through the admin API holds on every copy within the
    /// cache); an account has accepted it or has not; with <c>require</c> set and no version there is no start; the message of a <c>tos</c> answer is the terms page's address, with <c>#http://</c> after an
    /// <c>https</c> one (the owner's answer 2), or the operator's own text.
    /// </summary>
    [TestFixture]
    public sealed class AccountTermsTests
    {
        private MemoryTermsStore m_store;
        private string m_version;

        [SetUp]
        public void SetUp()
        {
            m_store = new MemoryTermsStore();
            m_version = "2026-12-09";
        }

        private AccountTerms Terms(string[] require = null, string address = "http://grid.example/terms", string loginMessage = null)
        {
            return new AccountTerms(m_store, require ?? new[] { "signup", "login" }, () => m_version, address, loginMessage);
        }

        [Test]
        public void RequireNotEmptyAndNoVersionIsNoStartAndTheMessageNamesTheKeysAndNoValue()
        {
            m_version = null;

            InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => Terms(new[] { "login" }));

            Assert.That(e.Message, Does.Contain("[Terms] require").And.Contain("version"));
        }

        [Test]
        public void RequireEmptyNeedsNoVersionAndAsksNothing()
        {
            m_version = null;

            AccountTerms terms = Terms(Array.Empty<string>());

            Assert.That((terms.AtSignUp, terms.AtLogin), Is.EqualTo((false, false)));
            Assert.That(terms.Version, Is.Null);
        }

        [Test]
        public void TheRequireListSaysWhereTheTermsAreAsked()
        {
            Assert.That((Terms(new[] { "signup" }).AtSignUp, Terms(new[] { "signup" }).AtLogin), Is.EqualTo((true, false)));
            Assert.That((Terms(new[] { "login" }).AtSignUp, Terms(new[] { "login" }).AtLogin), Is.EqualTo((false, true)));
            Assert.That(Terms().Require, Is.EqualTo(new[] { "signup", "login" }));
        }

        [Test]
        public void AnAccountHasAcceptedTheCurrentVersionOrItHasNot()
        {
            AccountTerms terms = Terms();
            Guid user = Guid.NewGuid();

            Assert.That(terms.HasAccepted(user), Is.False);
            Assert.That(terms.Record(user, TermsRules.ViaLogin), Is.True);
            Assert.That(terms.HasAccepted(user), Is.True);
            Assert.That(terms.HasAccepted(Guid.NewGuid()), Is.False, "another account has not");
        }

        [Test]
        public void ANewVersionAsksEveryoneAgainAndTheOldRowStaysAsHistory()
        {
            AccountTerms terms = Terms();
            Guid user = Guid.NewGuid();
            terms.Record(user, TermsRules.ViaSignUp);

            m_version = "2027-01-01";

            Assert.That(terms.HasAccepted(user), Is.False, "asked again");
            terms.Record(user, TermsRules.ViaLogin);
            Assert.That(terms.History(user).Select(a => (a.Version, a.Via)), Is.EqualTo(new[] { ("2027-01-01", 2), ("2026-12-09", 1) }), "newest first, each with how it was accepted");
        }

        [Test]
        public void AcceptingTwiceKeepsTheFirstTimeAndTheFirstWay()
        {
            AccountTerms terms = Terms();
            Guid user = Guid.NewGuid();

            Assert.That(terms.Record(user, TermsRules.ViaSignUp), Is.True);
            Assert.That(terms.Record(user, TermsRules.ViaAccountPage), Is.False, "no new row");

            TermsAcceptance only = terms.History(user).Single();
            Assert.That((only.Version, only.Via), Is.EqualTo(("2026-12-09", 1)));
            Assert.That(only.Accepted, Is.EqualTo(1800000000));
        }

        [Test]
        public void TheMessageIsTheAddressAsItIsOnAnHttpGrid()
        {
            Assert.That(Terms(address: "http://grid.example:8009/terms").LoginMessage(), Is.EqualTo("http://grid.example:8009/terms"));
        }

        [Test]
        public void TheMessageOnAnHttpsGridHasTheFragmentThatMakesTheViewerOpenIt()
        {
            // The viewer opens the message as an address only when it contains http:// (ADR 0051, what the viewer does); the fragment is never sent to a server.
            Assert.That(Terms(address: "https://grid.example/terms").LoginMessage(), Is.EqualTo("https://grid.example/terms#http://"));
        }

        [Test]
        public void AnHttpsAddressThatAlreadyHoldsHttpIsNotGivenTheFragmentTwice()
        {
            Assert.That(Terms(address: "https://grid.example/go/http://terms").LoginMessage(), Is.EqualTo("https://grid.example/go/http://terms"));
        }

        [Test]
        public void TheOperatorsOwnTextReplacesTheWholeMessage()
        {
            Assert.That(Terms(loginMessage: "Read the rules at the front desk, then accept.").LoginMessage(), Is.EqualTo("Read the rules at the front desk, then accept."));
            Assert.That(Terms(address: "https://grid.example/terms", loginMessage: "Plain text.").LoginMessage(), Is.EqualTo("Plain text."), "an https address is not given a fragment either");
        }

        [Test]
        public void WithNoAddressTheMessageIsAPlainSentenceThatTheViewerShowsAsText()
        {
            string message = Terms(address: null).LoginMessage();

            Assert.That(message, Is.Not.Empty);
            Assert.That(message, Does.Not.Contain("http://"), "no address, so nothing for the viewer to open");
        }

        [Test]
        public void TheAddressIsTheSameWhateverTheRequireListSays()
        {
            Assert.That(Terms(new[] { "signup" }).Address, Is.EqualTo("http://grid.example/terms"));
            Assert.That(Terms(address: "  ").Address, Is.Null, "an address that is only white space is none");
        }
    }
}
