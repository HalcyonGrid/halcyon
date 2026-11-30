using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Data;
using Halcyon.Data.SimpleDB;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.Avatar.Currency;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// Money moves once or not at all, against MySQL (handoff brief 117). Every "process" below is an <c>AvatarCurrency</c> of its own on connections of its own, as region processes are, and the claims are
    /// the ones that only the database's row locks can keep: no balance goes below zero however many payers race, a crossing pair of payments does not lose one, a failure between the two rows of a transfer leaves
    /// nothing, a balance above 2^31 reads correctly, and the cached total of an account is what its rows sum to afterwards. Needs Docker (the grid's MySQL): <b>written for the controller to run, not run by the
    /// worker</b>.
    /// </summary>
    [TestFixture]
    public class AvatarCurrencyMoneyMovesOnceIntegrationTests
    {
        private static readonly ConnectionFactory Connections = new ConnectionFactory("MySQL", HalcyonDatabase.CoreConnectionString);

        private static UUID NewAccount()
        {
            Halcyon.Data.MySQL.MySQLUserData users = new Halcyon.Data.MySQL.MySQLUserData();
            users.Initialize(HalcyonDatabase.CoreConnectionString);
            UserProfileData profile = new UserProfileData
            {
                ID = UUID.Random(), FirstName = "Pay", PasswordHash = "hash", PasswordSalt = "salt",
                HomeLocation = new Vector3(128f, 128f, 30f), HomeLookAt = new Vector3(1f, 0f, 0f), Created = 1700000000,
            };
            profile.SurName = "Once" + profile.ID.ToString().Substring(0, 8);
            users.AddNewUserProfile(profile);
            return profile.ID;
        }

        private static void Deposit(UUID to, long amount)
        {
            UUID mint = NewAccount();
            using (ISimpleDB db = Connections.GetConnection())
            {
                // rows are 32-bit: a large balance is several deposits
                long left = amount;
                while (left > 0)
                {
                    int part = (int)Math.Min(left, 1500000000L);
                    db.QueryNoResults("INSERT INTO economy_transaction (sourceAvatarID, destAvatarID, transactionAmount, transactionType, transactionDescription, timeOccurred) VALUES (?s, ?d, ?a, 1, 'seed', 1700000000)",
                        new Dictionary<string, object> { { "?s", mint }, { "?d", to }, { "?a", part } });
                    left -= part;
                }
            }
        }

        private static long SumOf(UUID id)
        {
            using (ISimpleDB db = Connections.GetConnection())
            {
                var rows = db.QueryWithResults("SELECT COALESCE(SUM(transactionAmount), 0) AS total FROM economy_transaction WHERE destAvatarID = ?id", new Dictionary<string, object> { { "?id", id } });
                return Convert.ToInt64(rows[0]["total"]);
            }
        }

        private static long CachedTotalOf(UUID id)
        {
            using (ISimpleDB db = Connections.GetConnection())
            {
                var rows = db.QueryWithResults("SELECT total FROM economy_totals WHERE user_id = ?id", new Dictionary<string, object> { { "?id", id } });
                return rows.Count == 0 ? 0L : Convert.ToInt64(rows[0]["total"]);
            }
        }

        /// <summary>A region process: its own module on its own connections, paying to <paramref name="payee"/> as the system account.</summary>
        private static AvatarCurrency Process(UUID payee, Func<ISimpleDB> open = null)
        {
            AvatarCurrency currency = new AvatarCurrency { CurrencyAccountID = payee };
            currency.UseEconomyDatabase(open ?? Connections.GetConnection);
            return currency;
        }

        private static int RunTogether(int count, Func<int, bool> payment)
        {
            int paid = 0;
            using (ManualResetEventSlim go = new ManualResetEventSlim(false))
            {
                Task[] processes = Enumerable.Range(0, count).Select(n => Task.Run(() =>
                {
                    go.Wait();
                    try
                    {
                        if (payment(n))
                            Interlocked.Increment(ref paid);
                    }
                    catch (Exception)
                    {
                        // a deadlock victim is a refused payment, not a paid one
                    }
                })).ToArray();
                go.Set();
                Task.WaitAll(processes);
            }
            return paid;
        }

        [Test]
        public void TwentyConcurrentPaymentsFromSeparateProcessesNeverDriveABalanceNegative()
        {
            UUID payer = NewAccount();
            UUID payee = NewAccount();
            Deposit(payer, 100);

            int paid = RunTogether(20, n => Process(payee).ApplyCharge(payer, 5001, 10, "pay") != UUID.Zero);

            Assert.That(paid, Is.LessThanOrEqualTo(10), "never more than the balance paid for");
            Assert.That(SumOf(payer), Is.GreaterThanOrEqualTo(0));
            Assert.That(SumOf(payer), Is.EqualTo(100 - 10L * paid), "what is gone is what was paid");
            Assert.That(CachedTotalOf(payer), Is.EqualTo(SumOf(payer)), "and the cached total is the sum of the rows");
        }

        [Test]
        public void TwentyConcurrentPurchasesFromSeparateProcessesNeverDriveABalanceNegative()
        {
            UUID buyer = NewAccount();
            UUID seller = NewAccount();
            Deposit(buyer, 100);

            // an object sale and an avatar's payment to an object both go through the one transfer, under their own transaction types
            int paid = RunTogether(20, n => Process(seller).ApplyCharge(buyer, n % 2 == 0 ? 5000 : 5008, 10, "buy") != UUID.Zero);

            Assert.That(paid, Is.LessThanOrEqualTo(10));
            Assert.That(SumOf(buyer), Is.GreaterThanOrEqualTo(0));
            Assert.That(SumOf(buyer), Is.EqualTo(100 - 10L * paid));
            Assert.That(SumOf(seller), Is.EqualTo(10L * paid), "the seller holds what was paid and nothing else");
        }

        [Test]
        public void PaymentsThatCrossEachOtherNeitherOverdrawNorLoseMoney()
        {
            UUID a = NewAccount();
            UUID b = NewAccount();
            Deposit(a, 100);
            Deposit(b, 100);

            // a pays b and b pays a at the same moment, ten times each
            int paid = RunTogether(20, n => n % 2 == 0 ? Process(b).ApplyCharge(a, 5001, 15, "a to b") != UUID.Zero : Process(a).ApplyCharge(b, 5001, 15, "b to a") != UUID.Zero);

            Assert.That(SumOf(a), Is.GreaterThanOrEqualTo(0));
            Assert.That(SumOf(b), Is.GreaterThanOrEqualTo(0));
            Assert.That(SumOf(a) + SumOf(b), Is.EqualTo(200), "money was neither made nor destroyed between them");
            Assert.That(CachedTotalOf(a), Is.EqualTo(SumOf(a)));
            Assert.That(CachedTotalOf(b), Is.EqualTo(SumOf(b)));
            Assert.That(paid, Is.GreaterThan(0), "payments that do not need each other's money go through");
        }

        /// <summary>A connection that fails on the second row of a transfer, as a database failing half way does.</summary>
        private sealed class FailsOnTheSecondRow : ISimpleDB
        {
            private readonly ISimpleDB m_inner;
            private int m_rows;
            public FailsOnTheSecondRow(ISimpleDB inner) { m_inner = inner; }
            public int QueryTimeout { get { return m_inner.QueryTimeout; } set { m_inner.QueryTimeout = value; } }
            public void CloseConnection() { m_inner.CloseConnection(); }
            public void Dispose() { m_inner.Dispose(); }
            public IDataReader QueryAndUseReader(string queryText) { return m_inner.QueryAndUseReader(queryText); }
            public IDataReader QueryAndUseReader(string queryText, Dictionary<string, object> parms) { return m_inner.QueryAndUseReader(queryText, parms); }
            public List<Dictionary<string, string>> QueryWithResults(string queryText) { return m_inner.QueryWithResults(queryText); }
            public List<Dictionary<string, string>> QueryWithResults(string queryText, Dictionary<string, object> parms) { return m_inner.QueryWithResults(queryText, parms); }
            public int QueryNoResults(string queryText) { return QueryNoResults(queryText, new Dictionary<string, object>()); }
            public ITransaction BeginTransaction() { return m_inner.BeginTransaction(); }

            public int QueryNoResults(string queryText, Dictionary<string, object> parms)
            {
                if (queryText.IndexOf("INTO economy_transaction", StringComparison.OrdinalIgnoreCase) >= 0 && ++m_rows == 2)
                    throw new InvalidOperationException("the second row failed");
                return m_inner.QueryNoResults(queryText, parms);
            }
        }

        [Test]
        public void AFailureBetweenTheTwoRowsLeavesNeitherRowAndNoChangeToEitherTotal()
        {
            UUID payer = NewAccount();
            UUID payee = NewAccount();
            Deposit(payer, 100);

            try { Process(payee, () => new FailsOnTheSecondRow(Connections.GetConnection())).ApplyCharge(payer, 5001, 10, "pay"); }
            catch (Exception) { }

            Assert.That(SumOf(payer), Is.EqualTo(100));
            Assert.That(SumOf(payee), Is.EqualTo(0), "no credit without its debit");
            Assert.That(CachedTotalOf(payer), Is.EqualTo(100));
            Assert.That(CachedTotalOf(payee), Is.EqualTo(0));
        }

        [Test]
        public void ABalanceAboveTwoToTheThirtyFirstReadsCorrectlyAndCanBeSpent()
        {
            UUID rich = NewAccount();
            UUID payee = NewAccount();
            Deposit(rich, 4500000000L);
            AvatarCurrency currency = Process(payee);

            Assert.That(currency.CurrentBalance(rich), Is.EqualTo(4500000000L));
            Assert.That(currency.ApplyCharge(rich, 5001, int.MaxValue, "big"), Is.Not.EqualTo(UUID.Zero), "an amount above the account's 32-bit rows is a normal payment");
            Assert.That(currency.CurrentBalance(rich), Is.EqualTo(4500000000L - int.MaxValue));
        }

        // ---- core upgrade 21's economy part (brief 117 stage 4): a missing balance row is an empty one, and rows are 64-bit

        [Test]
        public void AnAccountThatNeverTookPartInAPaymentHasNoRowAndPaysAsAnEmptyOneAndReadsZero()
        {
            UUID nobody = NewAccount();
            UUID payee = NewAccount();
            AvatarCurrency currency = Process(payee);
            Assert.That(CachedTotalOf(nobody), Is.EqualTo(0));

            Assert.That(currency.CurrentBalance(nobody), Is.EqualTo(0), "no row: zero, and the read made none");
            Assert.That(currency.ApplyCharge(nobody, 5001, 10, "pay"), Is.EqualTo(UUID.Zero), "an empty account pays nothing");
            Assert.That(SumOf(nobody), Is.EqualTo(0));
        }

        [Test]
        public void TwentyPaymentsToTheSameNewPayeeFromSeparateProcessesAreAllCountedOrNotPaidAtAll()
        {
            // D5 at the level of the module: the payee has no row. Every payment locks the payee's row (making it empty if it is missing) and the upsert trigger adds to it. Payments that all touch
            // a payee with no row at the very same moment can deadlock cleanly (each holds the gap where the row will be): the one that is the victim is retried once and, if it fails again,
            // is a payment that was not made. What may never happen is a payment that was made and is not in the total, or money that left a payer and did not arrive.
            UUID payee = NewAccount();
            UUID[] payers = Enumerable.Range(0, 20).Select(_ => NewAccount()).ToArray();
            foreach (UUID payer in payers)
                Deposit(payer, 10);

            bool[] paid = new bool[payers.Length];
            RunTogether(payers.Length, n => paid[n] = Process(UUID.Random()).Transfer(payers[n], payee, 10, 5001, "first credits", retryOnDeadlock: true).Paid);

            int made = paid.Count(p => p);
            Assert.That(made, Is.GreaterThan(0), "the payee's first credit is never lost to the others");
            Assert.That(SumOf(payee), Is.EqualTo(10L * made), "what arrived is what was paid");
            Assert.That(CachedTotalOf(payee), Is.EqualTo(SumOf(payee)), "no credit is missing from the cached total (the old trigger could lose one)");
            for (int n = 0; n < payers.Length; n++)
                Assert.That(SumOf(payers[n]), Is.EqualTo(paid[n] ? 0 : 10), "a payer is charged if and only if his payment was made");

            // Now that the payee has a row, twenty more payers from twenty processes all get through: they only queue on the payee's row.
            UUID[] later = Enumerable.Range(0, 20).Select(_ => NewAccount()).ToArray();
            foreach (UUID payer in later)
                Deposit(payer, 10);
            int madeLater = RunTogether(later.Length, n => Process(UUID.Random()).Transfer(later[n], payee, 10, 5001, "more credits", retryOnDeadlock: true).Paid);
            Assert.That(madeLater, Is.EqualTo(20));
            Assert.That(CachedTotalOf(payee), Is.EqualTo(SumOf(payee)));
            Assert.That(SumOf(payee), Is.EqualTo(10L * (made + madeLater)));
        }

        [Test]
        public void ATransferRecordsATimeAfter2038AndTheNumberItReturnsIsTheFirstRowsId()
        {
            UUID payer = NewAccount();
            UUID payee = NewAccount();
            Deposit(payer, 100);
            ulong number;
            using (ISimpleDB db = Connections.GetConnection())
                Assert.That(AvatarCurrency.MoveMoney(db, payer, payee, 10, 5001, "far future", int.MinValue, 5000000000L, out number), Is.EqualTo(AvatarCurrency.MoneyMoveOutcome.Paid));

            using (ISimpleDB db = Connections.GetConnection())
            {
                var rows = db.QueryWithResults("SELECT id, timeOccurred FROM economy_transaction WHERE destAvatarID = ?id AND transactionDescription = 'far future'", new Dictionary<string, object> { { "?id", payee } });
                Assert.That(rows, Has.Count.EqualTo(1));
                Assert.That(Convert.ToUInt64(rows[0]["id"]), Is.EqualTo(number));
                Assert.That(Convert.ToInt64(rows[0]["timeOccurred"]), Is.EqualTo(5000000000L), "not cut to 32 bits");
            }
        }

        [Test]
        public void ATransferNowRecordsTheWallClockInSeconds()
        {
            UUID payer = NewAccount();
            UUID payee = NewAccount();
            Deposit(payer, 100);
            long before = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            Assert.That(Process(payee).ApplyCharge(payer, 5001, 10, "now"), Is.Not.EqualTo(UUID.Zero));

            using (ISimpleDB db = Connections.GetConnection())
            {
                var rows = db.QueryWithResults("SELECT timeOccurred FROM economy_transaction WHERE sourceAvatarID = ?id AND transactionDescription = 'now'", new Dictionary<string, object> { { "?id", payer } });
                Assert.That(Convert.ToInt64(rows.Single()["timeOccurred"]), Is.InRange(before, before + 60));
            }
        }
    }
}
