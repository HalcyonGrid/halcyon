using System;
using Halcyon.Data.MySQL;
using Halcyon.Framework.Communications.Services;
using Halcyon.Testing;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The password reset code an operator makes (ADR 0051 decision 9, brief 123 item C3 stage 1): the shape of an invitation code, kept only as its SHA-256, one per account (a second replaces the first), good for a day unless
    /// the grid says otherwise (one hour to a week), refused for an account the caller may not take over and for a god account, compared in fixed time.
    /// </summary>
    [TestFixture]
    public class PasswordResetCodesTests
    {
        private static readonly Guid Alice = Guid.Parse("6f1c2b0a-3d4e-4f5a-8b6c-7d8e9f0a1b2c");
        private static readonly Guid Operator = Guid.Parse("0a1b2c3d-4e5f-4a6b-8c7d-8e9f0a1b2c3d");

        private MemoryPasswordResetStore m_store;

        [SetUp]
        public void SetUp()
        {
            m_store = new MemoryPasswordResetStore();
            m_store.Holds[Alice] = Array.Empty<string>();
        }

        [Test]
        public void TheCodeIsInTheShapeOfAnInvitationCodeAndOnlyItsHashIsStored()
        {
            IssuedResetCode issued = new PasswordResetCodes(m_store, 24).Issue(Alice, Array.Empty<string>(), Operator);

            Assert.That(issued.Outcome, Is.EqualTo(AccountOutcome.Done));
            Assert.That(InviteCodes.TryNormalise(issued.Code, out string normalised), Is.True);
            ResetCodeRow row = m_store.Row(Alice);
            Assert.That(row.CodeHash, Is.EqualTo(InviteCodes.Hash(normalised)));
            Assert.That(row.CreatedBy, Is.EqualTo(Operator));
            Assert.That(issued.Expires, Is.EqualTo(m_store.Now + 24 * 3600));
            Assert.That(row.Expires, Is.EqualTo(issued.Expires));
        }

        [Test]
        public void ASecondCodeReplacesTheFirst()
        {
            PasswordResetCodes codes = new PasswordResetCodes(m_store, 24);

            IssuedResetCode first = codes.Issue(Alice, Array.Empty<string>(), Operator);
            IssuedResetCode second = codes.Issue(Alice, Array.Empty<string>(), Operator);

            Assert.That(second.Code, Is.Not.EqualTo(first.Code));
            Assert.That(m_store.Count, Is.EqualTo(1));
            Assert.That(PasswordResetCodes.Matches(m_store.Row(Alice).CodeHash, first.Code), Is.False);
            Assert.That(PasswordResetCodes.Matches(m_store.Row(Alice).CodeHash, second.Code), Is.True);
        }

        [TestCase(1)]
        [TestCase(24)]
        [TestCase(168)]
        public void TheLifetimeIsTheGridsInHours(int hours)
        {
            IssuedResetCode issued = new PasswordResetCodes(m_store, hours).Issue(Alice, Array.Empty<string>(), Operator);

            Assert.That(issued.Expires, Is.EqualTo(m_store.Now + hours * 3600L));
        }

        [TestCase(0)]
        [TestCase(-1)]
        [TestCase(169)]
        public void ALifetimeOutsideAnHourToAWeekIsAProgrammingError(int hours)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new PasswordResetCodes(m_store, hours));
        }

        [Test]
        public void AccountsTheCallerMayNotTakeOverAndGodAccountsAndMissingOnesGetNoCode()
        {
            Guid privileged = Guid.NewGuid();
            Guid god = Guid.NewGuid();
            m_store.Holds[privileged] = new[] { "access:write" };
            m_store.Holds[god] = Array.Empty<string>();
            m_store.Gods.Add(god);
            PasswordResetCodes codes = new PasswordResetCodes(m_store, 24);

            IssuedResetCode escalation = codes.Issue(privileged, new[] { "users:write" }, Operator);
            IssuedResetCode godly = codes.Issue(god, Array.Empty<string>(), Operator);
            IssuedResetCode missing = codes.Issue(Guid.NewGuid(), Array.Empty<string>(), Operator);

            Assert.That(escalation.Outcome, Is.EqualTo(AccountOutcome.Escalation));
            Assert.That(escalation.Lacking, Is.EqualTo(new[] { "access:write" }));
            Assert.That(escalation.Code, Is.Null);
            Assert.That(godly.Outcome, Is.EqualTo(AccountOutcome.GodAccount));
            Assert.That(godly.Code, Is.Null);
            Assert.That(missing.Outcome, Is.EqualTo(AccountOutcome.NotFound));
            Assert.That(m_store.Count, Is.EqualTo(0));
        }

        [Test]
        public void CancelRemovesTheCodeAndSaysWhetherThereWasOne()
        {
            PasswordResetCodes codes = new PasswordResetCodes(m_store, 24);
            codes.Issue(Alice, Array.Empty<string>(), Operator);

            AccountChange removed = codes.Cancel(Alice, Array.Empty<string>());
            AccountChange again = codes.Cancel(Alice, Array.Empty<string>());

            Assert.That(removed.Outcome, Is.EqualTo(AccountOutcome.Done));
            Assert.That(removed.Changed, Is.True);
            Assert.That(again.Changed, Is.False);
            Assert.That(codes.Cancel(Guid.NewGuid(), Array.Empty<string>()).Outcome, Is.EqualTo(AccountOutcome.NotFound));
        }

        [Test]
        public void MatchesForgivesCaseSpacesAndDashesAndRefusesAnythingElse()
        {
            IssuedResetCode issued = new PasswordResetCodes(m_store, 24).Issue(Alice, Array.Empty<string>(), Operator);
            string hash = m_store.Row(Alice).CodeHash;

            Assert.That(PasswordResetCodes.Matches(hash, issued.Code.ToLowerInvariant().Replace("-", " ")), Is.True);
            Assert.That(PasswordResetCodes.Matches(hash, InviteCodes.Generate()), Is.False);
            Assert.That(PasswordResetCodes.Matches(hash, "short"), Is.False);
            Assert.That(PasswordResetCodes.Matches(hash, null), Is.False);
            Assert.That(PasswordResetCodes.Matches(hash, String.Empty), Is.False);
            Assert.That(PasswordResetCodes.Matches(null, issued.Code), Is.False);
        }

        [Test]
        public void ThereIsNoWayToReadACodeBackFromTheStore()
        {
            IssuedResetCode issued = new PasswordResetCodes(m_store, 24).Issue(Alice, Array.Empty<string>(), Operator);
            InviteCodes.TryNormalise(issued.Code, out string normalised);

            ResetCodeRow row = m_store.Row(Alice);

            Assert.That(row.ToString(), Does.Not.Contain(normalised).And.Not.Contain(issued.Code));
        }
    }
}
