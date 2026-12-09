using System;
using System.Linq;
using NUnit.Framework;

namespace Halcyon.GridPages.Tests
{
    /// <summary>
    /// The form token (ADR 0051 decision 4.6, brief 123 item C1 stage 1): a random cookie for the pages' host, and in the form an HMAC of that cookie, the form's name and the hour, under a key derived from
    /// the account service token. Every copy of the pages works the same answer out from the cookie and the key: no state.
    /// </summary>
    [TestFixture]
    public class FormTokenTests
    {
        private const string Token = "fake-account-service-token-0123456789-abcdef";

        private FakeTime m_time;
        private FormTokens m_tokens;

        [SetUp]
        public void SetUp()
        {
            m_time = new FakeTime();
            m_tokens = new FormTokens(Token, m_time);
        }

        [Test]
        public void ACookieAndItsFieldVerifyForTheFormTheyWereMadeFor()
        {
            FormIssue issue = m_tokens.Issue("signup");

            Assert.That(m_tokens.Verify("signup", issue.Cookie, issue.Field), Is.True);
        }

        [Test]
        public void TheCookieIsRandomAndLongAndTheFieldIsNotTheCookieNorTheToken()
        {
            FormIssue a = m_tokens.Issue("signup");
            FormIssue b = m_tokens.Issue("signup");

            Assert.That(a.Cookie, Is.Not.EqualTo(b.Cookie));
            Assert.That(a.Cookie.Length, Is.GreaterThanOrEqualTo(43), "32 random bytes");
            Assert.That(a.Field, Is.Not.EqualTo(a.Cookie));
            Assert.That(a.Field + a.Cookie, Does.Not.Contain(Token));
            Assert.That((a.Cookie + a.Field).All(c => Char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_'), Is.True, "URL-safe: nothing to escape in a cookie or an attribute");
        }

        [Test]
        public void AFieldForAnotherFormIsRefused()
        {
            FormIssue issue = m_tokens.Issue("signup");

            Assert.That(m_tokens.Verify("password-reset", issue.Cookie, issue.Field), Is.False);
        }

        [Test]
        public void ACookieThatIsNotTheOneTheFieldWasMadeFromIsRefused()
        {
            FormIssue mine = m_tokens.Issue("signup");
            FormIssue theirs = m_tokens.Issue("signup");

            Assert.That(m_tokens.Verify("signup", theirs.Cookie, mine.Field), Is.False, "another browser's cookie with my field");
            Assert.That(m_tokens.Verify("signup", mine.Cookie, theirs.Field), Is.False);
        }

        [TestCase(null, null)]
        [TestCase("", "")]
        [TestCase("x", "y")]
        public void MissingEmptyOrMadeUpValuesAreRefused(string cookie, string field)
        {
            Assert.That(m_tokens.Verify("signup", cookie, field), Is.False);
        }

        [Test]
        public void ATamperedFieldIsRefused()
        {
            FormIssue issue = m_tokens.Issue("signup");
            string tampered = (issue.Field[0] == 'A' ? "B" : "A") + issue.Field.Substring(1);

            Assert.That(m_tokens.Verify("signup", issue.Cookie, tampered), Is.False);
            Assert.That(m_tokens.Verify("signup", issue.Cookie, issue.Field + "A"), Is.False);
            Assert.That(m_tokens.Verify("signup", issue.Cookie, issue.Field.Substring(1)), Is.False);
        }

        [Test]
        public void AFieldHoldsForTheHourItWasMadeInAndTheNextAndNoLonger()
        {
            m_time.Advance(TimeSpan.FromMinutes(30));          // 12:30
            FormIssue issue = m_tokens.Issue("signup");

            m_time.Advance(TimeSpan.FromMinutes(45));          // 13:15, the next hour
            Assert.That(m_tokens.Verify("signup", issue.Cookie, issue.Field), Is.True, "a form opened at 12:30 is still good at 13:15");

            m_time.Advance(TimeSpan.FromMinutes(45));          // 14:00, two hours on
            Assert.That(m_tokens.Verify("signup", issue.Cookie, issue.Field), Is.False, "a stale hour");
        }

        [Test]
        public void TwoCopiesWithTheSameTokenAgreeAndACopyWithAnotherTokenDoesNot()
        {
            FormIssue issue = m_tokens.Issue("signup");

            Assert.That(new FormTokens(Token, m_time).Verify("signup", issue.Cookie, issue.Field), Is.True, "another copy of the pages, same secret");
            Assert.That(new FormTokens(Token + "x", m_time).Verify("signup", issue.Cookie, issue.Field), Is.False);
        }

        [Test]
        public void WithNoTokenThereIsNoFormToken()
        {
            Assert.Throws<ArgumentException>(() => new FormTokens(String.Empty, m_time));
            Assert.Throws<ArgumentException>(() => new FormTokens(null, m_time));
        }
    }
}
