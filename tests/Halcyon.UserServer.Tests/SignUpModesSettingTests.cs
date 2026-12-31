using System;
using Halcyon.Data.MySQL;
using Halcyon.Framework.Communications.Services;
using NUnit.Framework;

namespace Halcyon.UserServer.Tests
{
    /// <summary>
    /// The row <c>signup_modes</c> of <c>gridsettings</c> (ADR 0051 decision 2: one of the two settings that change while the grid runs): no row means the configuration, a row replaces it (an empty row
    /// is "off"), every copy reads it through the 5 second cache the login settings use, and a write that is not a valid set of modes stores nothing.
    /// </summary>
    [TestFixture]
    public sealed class SignUpModesSettingTests
    {
        private static readonly TimeSpan Cache = TimeSpan.FromSeconds(5);

        private FakeGridSettings m_table;
        private ManualTimeProvider m_time;

        [SetUp]
        public void SetUp()
        {
            m_table = new FakeGridSettings();
            m_time = new ManualTimeProvider();
        }

        [Test]
        public void NoRowIsTheConfigurationAndARowReplacesItEvenWhenEmpty()
        {
            SignUpModesSetting copy = new SignUpModesSetting(m_table, new[] { "invite" }, Cache, m_time);
            Assert.That(copy.Current, Is.EqualTo(new[] { "invite" }));

            copy.Set(new[] { "approval", "invite" });
            Assert.That(m_table.Row("signup_modes"), Is.EqualTo("invite,approval"), "stored in the words' own order, lower case");
            Assert.That(copy.Current, Is.EqualTo(new[] { "invite", "approval" }), "the copy that wrote sees it at once");

            copy.Set(Array.Empty<string>());
            Assert.That(m_table.Row("signup_modes"), Is.EqualTo(String.Empty), "an empty row is a row: sign-up off, whatever the configuration says");
            Assert.That(new SignUpModesSetting(m_table, new[] { "open" }, Cache, m_time).Current, Is.Empty);
        }

        [Test]
        public void TheOtherCopySeesAChangeWithinTheCacheAndNotBefore()
        {
            SignUpModesSetting a = new SignUpModesSetting(m_table, Array.Empty<string>(), Cache, m_time);
            SignUpModesSetting b = new SignUpModesSetting(m_table, Array.Empty<string>(), Cache, m_time);
            Assert.That(b.Current, Is.Empty);

            a.Set(new[] { "open" });
            Assert.That(b.Current, Is.Empty, "inside the cache B has what it read");
            m_time.Advance(Cache + TimeSpan.FromMilliseconds(1));
            Assert.That(b.Current, Is.EqualTo(new[] { "open" }));
        }

        [TestCase("open,approval")]
        [TestCase("anyone")]
        [TestCase("invite,anyone")]
        public void AWriteThatIsNotAValidSetOfModesIsRefusedAndStoresNothing(string modes)
        {
            SignUpModesSetting copy = new SignUpModesSetting(m_table, new[] { "invite" }, Cache, m_time);

            Assert.Throws<ArgumentException>(() => copy.Set(modes.Split(',')));

            Assert.That(m_table.Row("signup_modes"), Is.Null);
            Assert.That(m_table.Writes, Is.Empty);
            Assert.That(copy.Current, Is.EqualTo(new[] { "invite" }));
        }

        [Test]
        public void ARowSomeoneWroteByHandThatIsNotAValidSetMeansClosedNotTheConfigurationAndTheLogNeverQuotesIt()
        {
            using LogCapture log = new LogCapture();
            SignUpModesSetting copy = new SignUpModesSetting(m_table, new[] { "open" }, Cache, m_time);
            m_table.Plant("signup_modes", "open,approval,typo-by-hand");

            Assert.That(copy.Current, Is.Empty, "the safe side of a mistake is closed");
            Assert.That(String.Join("\n", log.Lines), Does.Not.Contain("typo-by-hand"));
            Assert.That(String.Join("\n", log.Lines), Does.Contain("signup_modes"));
        }

        [Test]
        public void ADatabaseThatCannotAnswerKeepsTheLastValueInForce()
        {
            SignUpModesSetting copy = new SignUpModesSetting(m_table, new[] { "invite" }, Cache, m_time);
            copy.Set(Array.Empty<string>());
            m_time.Advance(Cache + TimeSpan.FromSeconds(1));

            m_table.FailWith = new InvalidOperationException("down");

            Assert.That(copy.Current, Is.Empty, "a closed sign-up stays closed while MySQL is away");
            Assert.Throws<InvalidOperationException>(() => copy.Set(new[] { "open" }), "a write that cannot be stored is an error, not a success");
        }
    }

    /// <summary>The words of <c>[SignUp] modes</c>, one reading for the configuration and for <c>PUT /v1/grid/sign-up</c>.</summary>
    [TestFixture]
    public sealed class SignUpModesTests
    {
        [Test]
        public void TheThreeWordsAreInvitesOpenAndApprovalInThatOrder()
        {
            Assert.That(SignUpModes.All, Is.EqualTo(new[] { "invite", "open", "approval" }));
        }

        [TestCase(new[] { "invite" }, null)]
        [TestCase(new string[0], null)]
        [TestCase(new[] { "invite", "approval" }, null)]
        [TestCase(new[] { "invite", "open" }, null)]
        [TestCase(new[] { "open", "approval" }, "open and approval")]
        [TestCase(new[] { "invte" }, "invite, open and approval")]
        [TestCase(new[] { "" }, "invite, open and approval")]
        [TestCase(new[] { "open", "anyone" }, "invite, open and approval")]
        public void AProblemSaysWhatIsWrongInWordsThatQuoteNoInput(string[] words, string mentions)
        {
            string problem = SignUpModes.Problem(words);

            if (mentions == null)
            {
                Assert.That(problem, Is.Null);
                return;
            }
            Assert.That(problem, Does.Contain(mentions));
            Assert.That(problem, Does.Not.Contain("invte").And.Not.Contain("anyone"), "a typed word is not echoed");
        }

        [Test]
        public void NormaliseTrimsLowersOrdersAndDropsDuplicates()
        {
            Assert.That(SignUpModes.Normalise(new[] { " Approval ", "INVITE", "invite" }), Is.EqualTo(new[] { "invite", "approval" }));
            Assert.Throws<ArgumentException>(() => SignUpModes.Normalise(new[] { "open", "approval" }));
            Assert.Throws<ArgumentException>(() => SignUpModes.Normalise(new[] { "anyone" }));
            Assert.Throws<ArgumentNullException>(() => SignUpModes.Normalise(null));
        }
    }
}
