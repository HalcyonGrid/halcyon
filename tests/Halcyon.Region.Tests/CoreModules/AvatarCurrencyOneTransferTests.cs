using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Configuration;
using Halcyon.Region.CoreModules.Avatar.Currency;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// <c>AvatarCurrency.Transfer</c>, the one way money moves (handoff brief 117 stage 1): locks both balance rows in one order, runs an avatar's payment again once when the database picked it as a deadlock
    /// victim, moves nothing for an amount of nothing, makes a missing balance row from the account's rows, and says through the charge calls of the money module (uploads, group creation) whether the charge
    /// was made. The statements run against <see cref="EconomyLedger"/>.
    /// </summary>
    [TestFixture]
    public class AvatarCurrencyOneTransferTests
    {
        private Scene m_scene;
        private EconomyLedger m_ledger;
        private AvatarCurrency m_currency;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(19118, 1000, 1000);
            m_ledger = new EconomyLedger
            {
                DeadlockExceptionFactory = Deadlock,
            };
            m_currency = Currency(new ConfigSource());
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        /// <summary>The exception the driver throws for error 1213 (its constructors are not public).</summary>
        private static Exception Deadlock()
        {
            return (Exception)Activator.CreateInstance(typeof(MySqlConnector.MySqlException), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null,
                new object[] { MySqlConnector.MySqlErrorCode.LockDeadlock, "Deadlock found when trying to get lock; try restarting transaction" }, null);
        }

        [Test]
        public void TheDeadlockTheTestsThrowIsTheOneTheModuleRecognises()
        {
            Assert.That(AvatarCurrency.IsDeadlock(Deadlock()), Is.True);
            Assert.That(AvatarCurrency.IsDeadlock(new InvalidOperationException("deadlock")), Is.False, "by its error number, not by a word in a message");
            Assert.That(AvatarCurrency.IsDeadlock(new InvalidOperationException("wrapped", Deadlock())), Is.True);
        }

        private AvatarCurrency Currency(ConfigSource config)
        {
            AvatarCurrency currency = new AvatarCurrency();
            currency.Initialize(m_scene, config);
            currency.UseEconomyDatabase(m_ledger.Open);
            return currency;
        }

        private UUID Account(long balance)
        {
            UUID id = UUID.Random();
            m_ledger.Seed(id, balance);
            return id;
        }

        // ---------------------------------------------------------------- the lock order

        [Test]
        public void ThePayersAndThePayeesBalanceRowsAreLockedBeforeAnythingIsWritten()
        {
            UUID payer = Account(100);
            UUID payee = Account(0);
            m_ledger.ClearLog();

            AvatarCurrency.MoneyMove move = m_currency.Transfer(payer, payee, 10, 5001, "gift");

            Assert.That(move.Paid, Is.True);
            Assert.That(m_ledger.LockOrder.Distinct().OrderBy(u => u.ToString()), Is.EqualTo(new[] { payer, payee }.OrderBy(u => u.ToString())), "both rows are held");
            string[] log = m_ledger.Log.ToArray();
            Assert.That(log.Count(l => l.Contains("FOR UPDATE")), Is.GreaterThanOrEqualTo(2), "one lock for each (and again for one made just now)");
            Assert.That(Array.FindLastIndex(log, l => l.Contains("FOR UPDATE")), Is.LessThan(Array.FindIndex(log, l => l.IndexOf("INTO economy_transaction", StringComparison.OrdinalIgnoreCase) >= 0)),
                "and both before the first row is written");
        }

        [Test]
        public void TwoPaymentsThatCrossLockTheSameTwoRowsInTheSameOrder()
        {
            UUID a = Account(100);
            UUID b = Account(100);

            m_currency.Transfer(a, b, 10, 5001, "a to b");
            UUID[] first = m_ledger.LockOrder.ToArray();
            m_currency.Transfer(b, a, 10, 5001, "b to a");
            UUID[] second = m_ledger.LockOrder.Skip(first.Length).ToArray();

            Assert.That(second, Is.EqualTo(first), "so neither can hold the row the other waits for while it waits for the row the other holds");
        }

        [Test]
        public void ManyPaymentsThatCrossEachOtherNeitherDeadlockNorOverdrawNorLoseMoney()
        {
            // Each account holds 100 and is asked for ten payments of 15 and paid ten of 15. Whether a payment is covered depends on which run first (eight the same way in a row
            // are short of funds), and the scheduler picks that, so the test does not say how many are paid: it says that every one is either paid or refused for want of funds
            // (never a failure, never a lock it could not get), and that what was paid is exactly what the balances show.
            UUID a = Account(100);
            UUID b = Account(100);
            AvatarCurrency.MoneyMove[] moves = new AvatarCurrency.MoneyMove[20];
            using (ManualResetEventSlim go = new ManualResetEventSlim(false))
            {
                Task[] threads = Enumerable.Range(0, 20).Select(n => Task.Run(() =>
                {
                    go.Wait();
                    moves[n] = n % 2 == 0 ? m_currency.Transfer(a, b, 15, 5001, "a to b", retryOnDeadlock: true) : m_currency.Transfer(b, a, 15, 5001, "b to a", retryOnDeadlock: true);
                })).ToArray();
                go.Set();
                Task.WaitAll(threads);
            }

            Assert.That(m_ledger.LockTimeouts, Is.EqualTo(0), "no payment waited for a lock it could never have");
            Assert.That(moves.Select(m => m.Outcome), Has.All.AnyOf(AvatarCurrency.MoneyMoveOutcome.Paid, AvatarCurrency.MoneyMoveOutcome.InsufficientFunds), "paid, or refused for want of funds: nothing else");
            int aToB = Enumerable.Range(0, 20).Count(n => n % 2 == 0 && moves[n].Paid);
            int bToA = Enumerable.Range(0, 20).Count(n => n % 2 == 1 && moves[n].Paid);
            Assert.That(m_ledger.BalanceOf(a), Is.EqualTo(100 - 15 * aToB + 15 * bToA), "the balance is what the payments that were paid make it");
            Assert.That(m_ledger.BalanceOf(b), Is.EqualTo(100 + 15 * aToB - 15 * bToA));
            Assert.That(m_ledger.BalanceOf(a), Is.GreaterThanOrEqualTo(0), "nothing was overdrawn");
            Assert.That(m_ledger.BalanceOf(b), Is.GreaterThanOrEqualTo(0));
            Assert.That(m_ledger.BalanceOf(a) + m_ledger.BalanceOf(b), Is.EqualTo(200));
            Assert.That(m_ledger.BalanceOf(a), Is.EqualTo(m_ledger.SumOf(a)));
            Assert.That(m_ledger.BalanceOf(b), Is.EqualTo(m_ledger.SumOf(b)));
        }

        // ---------------------------------------------------------------- a deadlock victim

        [Test]
        public void AnAvatarsPaymentThatWasADeadlockVictimIsRunAgainOnceAndPaysOnce()
        {
            UUID payer = Account(100);
            UUID payee = Account(0);
            m_ledger.DeadlockVictims = 1;

            AvatarCurrency.MoneyMove move = m_currency.Transfer(payer, payee, 10, 5001, "gift", retryOnDeadlock: true);

            Assert.That(move.Paid, Is.True);
            Assert.That(m_ledger.Moved.Count, Is.EqualTo(2), "the credit and the debit once");
            Assert.That(m_ledger.BalanceOf(payer), Is.EqualTo(90));
        }

        [Test]
        public void ADeadlockTwiceIsAFailureAndNothingIsKept()
        {
            UUID payer = Account(100);
            UUID payee = Account(0);
            m_ledger.DeadlockVictims = 2;

            AvatarCurrency.MoneyMove move = m_currency.Transfer(payer, payee, 10, 5001, "gift", retryOnDeadlock: true);

            Assert.That(move.Outcome, Is.EqualTo(AvatarCurrency.MoneyMoveOutcome.ServiceError));
            Assert.That(m_ledger.Moved, Is.Empty);
            Assert.That(m_ledger.BalanceOf(payer), Is.EqualTo(100));
        }

        [Test]
        public void APaymentThatIsNotAnAvatarsIsNotRunAgain()
        {
            UUID payer = Account(100);
            UUID payee = Account(0);
            m_ledger.DeadlockVictims = 1;

            AvatarCurrency.MoneyMove move = m_currency.Transfer(payer, payee, 10, 5009, "a script's payment");

            Assert.That(move.Outcome, Is.EqualTo(AvatarCurrency.MoneyMoveOutcome.ServiceError), "the script is told, and may ask again");
            Assert.That(m_ledger.Moved, Is.Empty);
        }

        [Test]
        public void AFailureThatIsNotADeadlockIsNotRunAgain()
        {
            UUID payer = Account(100);
            UUID payee = Account(0);
            m_ledger.FailOnInsertNumber = 1;

            AvatarCurrency.MoneyMove move = m_currency.Transfer(payer, payee, 10, 5001, "gift", retryOnDeadlock: true);

            Assert.That(move.Outcome, Is.EqualTo(AvatarCurrency.MoneyMoveOutcome.ServiceError));
            Assert.That(m_ledger.Moved, Is.Empty);
        }

        // ---------------------------------------------------------------- amounts and accounts

        [Test]
        public void AnAmountOfNothingMovesNothingAndRecordsNothing()
        {
            UUID payer = Account(100);
            UUID payee = Account(0);
            m_ledger.ClearLog();

            AvatarCurrency.MoneyMove move = m_currency.Transfer(payer, payee, 0, 5001, "free");

            Assert.That(move.Paid, Is.True, "a free sale is a sale");
            Assert.That(move.Number, Is.EqualTo(0UL));
            Assert.That(move.Id, Is.EqualTo(UUID.Zero));
            Assert.That(m_ledger.Log, Is.Empty, "no database was asked");
        }

        [Test]
        public void ANegativeAmountIsRefused()
        {
            UUID payer = Account(100);
            UUID payee = Account(0);

            Assert.That(m_currency.Transfer(payer, payee, -5, 5001, "steal").Outcome, Is.EqualTo(AvatarCurrency.MoneyMoveOutcome.InvalidAmount));
            Assert.That(m_ledger.Moved, Is.Empty);
        }

        [Test]
        public void WithNoEconomyDatabaseNoPaymentIsMade()
        {
            AvatarCurrency none = new AvatarCurrency();
            none.Initialize(m_scene, new ConfigSource());

            Assert.That(none.Transfer(UUID.Random(), UUID.Random(), 10, 5001, "gift").Outcome, Is.EqualTo(AvatarCurrency.MoneyMoveOutcome.ServiceError));
            Assert.That(none.Transfer(UUID.Random(), UUID.Random(), 0, 5001, "free").Paid, Is.True, "a free one needs no database");
        }

        // ---------------------------------------------------------------- a missing balance row is an empty one (core upgrade 21 back-fills the rest)

        [Test]
        public void APayerWithNoBalanceRowHasAnEmptyOneMadeAndIsRefused()
        {
            UUID payer = UUID.Random();
            m_ledger.AddUser(payer);
            UUID payee = Account(0);
            Assert.That(m_ledger.HasTotalsRow(payer), Is.False);

            AvatarCurrency.MoneyMove move = m_currency.Transfer(payer, payee, 10, 5001, "gift");

            Assert.That(move.Outcome, Is.EqualTo(AvatarCurrency.MoneyMoveOutcome.InsufficientFunds));
            Assert.That(m_ledger.Log.Any(l => l.StartsWith("INSERT IGNORE INTO economy_totals", StringComparison.Ordinal)), Is.True, "the row to lock was made empty (a plain zero)");
            Assert.That(m_ledger.HasTotalsRow(payer), Is.True, "before the transaction began, so the refusal's rollback leaves it (an empty row is the truth about an account never paid)");
            Assert.That(m_ledger.BalanceOf(payer), Is.EqualTo(0));
            Assert.That(m_ledger.Moved, Is.Empty);
        }

        [Test]
        public void APayeeWithNoBalanceRowHasAnEmptyOneMadeAndThenTheCreditAddsToIt()
        {
            UUID payer = Account(100);
            UUID payee = UUID.Random();
            m_ledger.AddUser(payee);

            AvatarCurrency.MoneyMove move = m_currency.Transfer(payer, payee, 40, 5001, "gift");

            Assert.That(move.Paid, Is.True);
            Assert.That(m_ledger.BalanceOf(payer), Is.EqualTo(60));
            Assert.That(m_ledger.BalanceOf(payee), Is.EqualTo(40));
            Assert.That(m_ledger.BalanceOf(payee), Is.EqualTo(m_ledger.SumOf(payee)));
        }

        [Test]
        public void TheRowsAnAccountNeedsAreMadeBeforeTheTransactionBeginsSoNoLockingReadTouchesAMissingKey()
        {
            // Review F6: SELECT ... FOR UPDATE on a key that is not there takes a gap lock under REPEATABLE READ, and the first touches of two different new accounts in one gap deadlock.
            UUID payer = UUID.Random();
            UUID payee = UUID.Random();
            m_ledger.AddUser(payer);
            m_ledger.AddUser(payee);
            m_ledger.ClearLog();

            AvatarCurrency.MoneyMove move = m_currency.Transfer(payer, payee, 10, 5001, "gift");

            Assert.That(move.Outcome, Is.EqualTo(AvatarCurrency.MoneyMoveOutcome.InsufficientFunds));
            Assert.That(m_ledger.MissingRowLockReads, Is.EqualTo(0), "every locking read found its row");
            string[] log = m_ledger.Log.ToArray();
            int begin = Array.IndexOf(log, "BEGIN");
            int[] inserts = Enumerable.Range(0, log.Length).Where(i => log[i].StartsWith("INSERT IGNORE INTO economy_totals", StringComparison.Ordinal)).ToArray();
            Assert.That(inserts, Has.Length.EqualTo(2), "one empty row for each of the two");
            Assert.That(inserts, Is.All.LessThan(begin), "both before BEGIN: in autocommit, so nothing is held when the locking reads run");
        }

        [Test]
        public void AnAccountThatAlreadyHasARowGetsNoInsertAndNoLockOnAMissingKey()
        {
            UUID payer = Account(100);
            UUID payee = Account(5);
            m_ledger.ClearLog();

            Assert.That(m_currency.Transfer(payer, payee, 10, 5001, "gift").Paid, Is.True);

            Assert.That(m_ledger.Log.Where(l => l.StartsWith("INSERT IGNORE INTO economy_totals", StringComparison.Ordinal)), Is.Empty);
            Assert.That(m_ledger.MissingRowLockReads, Is.EqualTo(0));
        }

        [Test]
        public void ANonexistentPartyGetsNoBalanceRow()
        {
            UUID payer = Account(100);
            UUID ghost = UUID.Random();   // not in users

            Assert.That(m_currency.Transfer(payer, ghost, 10, 5001, "gift").Outcome, Is.EqualTo(AvatarCurrency.MoneyMoveOutcome.InvalidParty));

            Assert.That(m_ledger.HasTotalsRow(ghost), Is.False, "an id that is no account is never given a row");
        }

        [Test]
        public void NoStatementOfATransferSumsTheTransactions()
        {
            UUID payer = Account(100);
            UUID payee = UUID.Random();
            m_ledger.AddUser(payee);
            m_ledger.ClearLog();

            m_currency.Transfer(payer, payee, 40, 5001, "gift");
            m_currency.CurrentBalance(UUID.Random());

            Assert.That(m_ledger.Log.Where(l => l.IndexOf("SUM(", StringComparison.OrdinalIgnoreCase) >= 0), Is.Empty, "the totals trigger and the upgrade's back-fill keep every account's row: a missing one is a zero");
        }

        [Test]
        public void TheBalanceOfAnAccountWithNoRowIsZeroAndReadingItWritesNothing()
        {
            UUID nobody = UUID.Random();
            m_ledger.AddUser(nobody);
            m_ledger.ClearLog();

            Assert.That(m_currency.CurrentBalance(nobody), Is.EqualTo(0));

            Assert.That(m_ledger.Log.Where(l => l.IndexOf("INSERT", StringComparison.OrdinalIgnoreCase) >= 0), Is.Empty, "a read is a read");
            Assert.That(m_ledger.HasTotalsRow(nobody), Is.False);
        }

        [Test]
        public void TwoFirstCreditsToAnAccountWithNoRowAreBothCounted()
        {
            UUID payer = Account(100);
            UUID payee = UUID.Random();
            m_ledger.AddUser(payee);

            Assert.That(m_currency.Transfer(payer, payee, 10, 5001, "one").Paid, Is.True);
            Assert.That(m_currency.Transfer(payer, payee, 15, 5001, "two").Paid, Is.True);

            Assert.That(m_ledger.BalanceOf(payee), Is.EqualTo(25));
            Assert.That(m_ledger.BalanceOf(payee), Is.EqualTo(m_ledger.SumOf(payee)));
        }

        [Test]
        public void TheBalanceOfAnAccountAbove2To31IsReadInFull()
        {
            UUID rich = Account(3000000000L);

            Assert.That(m_currency.CurrentBalance(rich), Is.EqualTo(3000000000L));
        }

        [Test]
        public void ATimeAfter2038IsRecordedInFullAndTheClockIsTheWallClockInSeconds()
        {
            UUID payer = Account(100);
            UUID payee = Account(0);
            using (Halcyon.Data.SimpleDB.ISimpleDB db = m_ledger.Open())
                Assert.That(AvatarCurrency.MoveMoney(db, payer, payee, 10, 5001, "far future", int.MinValue, 5000000000L, out _), Is.EqualTo(AvatarCurrency.MoneyMoveOutcome.Paid));
            Assert.That(m_ledger.Moved.Select(r => r.Time), Is.All.EqualTo(5000000000L), "not cut to 32 bits");

            long before = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            Assert.That(m_currency.Transfer(payer, payee, 10, 5001, "now").Paid, Is.True);
            long after = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            Assert.That(m_ledger.Moved.Where(r => r.Description == "now").Select(r => r.Time), Is.All.InRange(before, after), "the same clock the viewer's seconds are");
        }

        // ---------------------------------------------------------------- the charges say whether they were made

        private AvatarCurrency Pricing(string setting, int price)
        {
            ConfigSource config = new ConfigSource();
            config.AddConfig("Economy").Set(setting, price.ToString());
            AvatarCurrency currency = Currency(config);
            currency.CurrencyAccountID = UUID.Random();
            m_ledger.Seed(currency.CurrencyAccountID, 0);
            return currency;
        }

        [Test]
        public void AnUploadChargeSaysWhetherItWasMade()
        {
            AvatarCurrency currency = Pricing("PriceUpload", 10);
            UUID poor = Account(5);
            UUID rich = Account(50);

            Assert.That(currency.ApplyUploadCharge(poor), Is.False, "not covered: nothing charged");
            Assert.That(m_ledger.BalanceOf(poor), Is.EqualTo(5));
            Assert.That(currency.ApplyUploadCharge(rich), Is.True);
            Assert.That(m_ledger.BalanceOf(rich), Is.EqualTo(40));
        }

        [Test]
        public void AMeshUploadChargeSaysWhetherItWasMade()
        {
            AvatarCurrency currency = Pricing("PriceUpload", 10);
            UUID poor = Account(15);
            UUID rich = Account(50);

            Assert.That(currency.ApplyMeshUploadCharge(poor, 1, 1), Is.False, "20 is not covered by 15");
            Assert.That(m_ledger.BalanceOf(poor), Is.EqualTo(15));
            Assert.That(currency.ApplyMeshUploadCharge(rich, 1, 1), Is.True);
            Assert.That(m_ledger.BalanceOf(rich), Is.EqualTo(30));
        }

        [Test]
        public void AGroupCreationChargeSaysWhetherItWasMade()
        {
            AvatarCurrency currency = Pricing("PriceGroupCreate", 100);
            UUID poor = Account(5);
            UUID rich = Account(150);

            Assert.That(currency.ApplyGroupCreationCharge(poor), Is.False);
            Assert.That(currency.ApplyGroupCreationCharge(rich), Is.True);
            Assert.That(m_ledger.BalanceOf(rich), Is.EqualTo(50));
        }

        [Test]
        public void WhereNothingIsPricedTheChargesAreMadeAndMoveNothing()
        {
            UUID anyone = Account(0);

            Assert.That(m_currency.ApplyUploadCharge(anyone), Is.True);
            Assert.That(m_currency.ApplyMeshUploadCharge(anyone, 1, 1), Is.True);
            Assert.That(m_currency.ApplyGroupCreationCharge(anyone), Is.True);
            Assert.That(m_ledger.Moved, Is.Empty);
        }
    }
}
