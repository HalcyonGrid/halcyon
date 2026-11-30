using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace Halcyon.Database.Tests
{
    /// <summary>The check that follows the economy part of core upgrade 21 (handoff brief 117 stage 4): what it says, and that it only says. The query itself runs in the integration tests.</summary>
    [TestFixture]
    public class EconomyAuditTests
    {
        [Test]
        public void WhenEveryAccountAgreesItSaysSoInOneLine()
        {
            string text = EconomyAudit.Format(1234, new List<EconomyMismatch>());

            Assert.That(text.TrimEnd().Split('\n'), Has.Length.EqualTo(1));
            Assert.That(text, Does.Contain("Economy check").And.Contain("agrees").And.Contain("1234 accounts"));
        }

        [Test]
        public void AMismatchIsListedWithTheCachedTotalAndTheSumAndTheTotalsAreSaidToBeUnchanged()
        {
            string text = EconomyAudit.Format(10, new[]
            {
                new EconomyMismatch("11111111-aaaa-4aaa-8aaa-000000000004", 999, 100),
                new EconomyMismatch("11111111-aaaa-4aaa-8aaa-000000000005", 5, 0),
            });

            Assert.That(text, Does.Contain("2 of 10 accounts"));
            Assert.That(text, Does.Contain("The totals were not changed"));
            Assert.That(text, Does.Contain("11111111-aaaa-4aaa-8aaa-000000000004").And.Contain("999").And.Contain("100"));
            Assert.That(text, Does.Contain("11111111-aaaa-4aaa-8aaa-000000000005"));
            Assert.That(text, Does.Contain("UPDATE economy_totals SET total = (SELECT COALESCE(SUM(transactionAmount), 0)"), "how to set one total to its transactions, as a statement to run by hand");
        }

        [Test]
        public void ALongListIsCutAndTheRestIsCounted()
        {
            List<EconomyMismatch> many = Enumerable.Range(0, EconomyAudit.ListLimit + 7).Select(i => new EconomyMismatch("acct-" + i.ToString("D4"), i, 0)).ToList();

            string text = EconomyAudit.Format(5000, many);

            Assert.That(text, Does.Contain("acct-" + (EconomyAudit.ListLimit - 1).ToString("D4")));
            Assert.That(text, Does.Not.Contain("acct-" + EconomyAudit.ListLimit.ToString("D4")));
            Assert.That(text, Does.Contain("... and 7 more"));
            Assert.That(text, Does.Contain((EconomyAudit.ListLimit + 7) + " of 5000 accounts"));
        }

        [Test]
        public void TheCheckRunsAfterTheScriptThatHoldsTheEconomyPart()
        {
            Assert.That(EconomyAudit.AfterCoreUpgrade, Is.EqualTo(21));
            Assert.That(SchemaUpgrader.Scripts(SchemaKind.Core).Single(s => s.Version == EconomyAudit.AfterCoreUpgrade).Read(), Does.Contain("economy_transaction"), "that script is the one that changes the economy");
        }
    }
}
