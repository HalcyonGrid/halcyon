using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using Halcyon.Data.SimpleDB;
using Halcyon.Region.CoreModules.Avatar.Currency;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// The money an object pays moves in one database transaction that holds the payer's balance row, and an overdraw is refused inside it (handoff brief 105 batch S1-11, SECURITY, finding of the independent
    /// review). It was a balance read and two separate INSERTs with no transaction and no condition, so two region <i>processes</i> paying from one account at the same instant could both see the same balance and
    /// both pay it. These tests run the statements against a stand-in database that records them in order; the cross-process race itself is the integration test
    /// <c>AvatarCurrencyOverdrawTests</c> (MySQL, not run here).
    /// </summary>
    [TestFixture]
    public class AvatarCurrencyObjectMoneyMoveTests
    {
        private sealed class Tx : ITransaction
        {
            public bool Committed, RolledBack, Disposed;
            public void Commit() { Committed = true; }
            public void Rollback() { RolledBack = true; }
            public void Dispose() { Disposed = true; }
        }

        private sealed class FakeDb : ISimpleDB
        {
            public readonly List<string> Statements = new List<string>();
            public Tx Transaction;
            public string UsersFound = "2";
            public string Balance = "100";
            public bool FailOnSecondInsert;
            private int m_inserts;

            public int QueryTimeout { get; set; }
            public void CloseConnection() { }
            public void Dispose() { }
            public IDataReader QueryAndUseReader(string queryText) { throw new NotSupportedException(); }
            public IDataReader QueryAndUseReader(string queryText, Dictionary<string, object> parms) { throw new NotSupportedException(); }

            public ITransaction BeginTransaction()
            {
                Statements.Add("BEGIN");
                Transaction = new Tx();
                return Transaction;
            }

            private void Record(string sql)
            {
                if (Transaction == null)
                {
                    // before the transaction, in autocommit, and nothing that locks or writes a payment: who the parties are, and an empty balance row for an account without one
                    Assert.That(sql.Contains("FOR UPDATE") || sql.Contains("economy_transaction"), Is.False, "nothing that spends money is outside the transaction: " + sql);
                    Statements.Add(sql);
                    return;
                }
                Assert.That(Transaction.Committed || Transaction.RolledBack, Is.False, "and before it ends: " + sql);
                Statements.Add(sql);
            }

            public List<Dictionary<string, string>> QueryWithResults(string queryText) { return QueryWithResults(queryText, null); }

            public List<Dictionary<string, string>> QueryWithResults(string queryText, Dictionary<string, object> parms)
            {
                Record(queryText);
                if (queryText.Contains("FROM users"))
                    return new List<Dictionary<string, string>> { new Dictionary<string, string> { { "matchCount", UsersFound } } };
                if (queryText.Contains("FROM economy_totals"))
                    return new List<Dictionary<string, string>> { new Dictionary<string, string> { { "total", Balance } } };
                if (queryText.Contains("LAST_INSERT_ID"))
                    return new List<Dictionary<string, string>> { new Dictionary<string, string> { { "id", "77" } } };
                return new List<Dictionary<string, string>>();
            }

            public int QueryNoResults(string queryText) { return QueryNoResults(queryText, null); }

            public int QueryNoResults(string queryText, Dictionary<string, object> parms)
            {
                Record(queryText);
                if (queryText.IndexOf("INTO economy_transaction", StringComparison.OrdinalIgnoreCase) >= 0 && FailOnSecondInsert && ++m_inserts == 2)
                    throw new InvalidOperationException("the second insert fails");
                return 1;
            }

            public int Inserts { get { return Statements.Count(s => s.IndexOf("INTO economy_transaction", StringComparison.OrdinalIgnoreCase) >= 0); } }
        }

        private static readonly UUID From = UUID.Random();
        private static readonly UUID To = UUID.Random();

        private static AvatarCurrency.MoneyMoveOutcome Move(FakeDb db, int amount, int minDebug = int.MinValue)
        {
            return AvatarCurrency.MoveMoney(db, From, To, amount, 5, "Paid", minDebug, 1700000000, out _);
        }

        [Test]
        public void APaymentIsOneTransactionWhichLocksThePayersBalanceBeforeAnyMoneyMoves()
        {
            FakeDb db = new FakeDb { Balance = "100" };

            Assert.That(Move(db, 40), Is.EqualTo(AvatarCurrency.MoneyMoveOutcome.Paid));

            int begin = db.Statements.IndexOf("BEGIN");
            Assert.That(begin, Is.GreaterThan(0), "the parties are checked and the missing balance rows made before the transaction begins (review F6)");
            Assert.That(db.Statements.Take(begin).All(st => !st.Contains("FOR UPDATE") && st.IndexOf("INTO economy_transaction", StringComparison.OrdinalIgnoreCase) < 0), Is.True);
            Assert.That(db.Transaction.Committed, Is.True);
            int lockAt = db.Statements.FindIndex(s => s.Contains("FROM economy_totals") && s.Contains("FOR UPDATE"));
            int firstInsert = db.Statements.FindIndex(s => s.IndexOf("INTO economy_transaction", StringComparison.OrdinalIgnoreCase) >= 0);
            Assert.That(lockAt, Is.GreaterThan(0), "the balance row is read with FOR UPDATE");
            Assert.That(lockAt, Is.LessThan(firstInsert), "before the first insert, so a second process waits for this one and then sees the balance it left");
            Assert.That(db.Inserts, Is.EqualTo(2), "the credit and the debit");
        }

        [Test]
        public void AnOverdrawIsRefusedInsideTheTransactionAndNothingIsWritten()
        {
            FakeDb db = new FakeDb { Balance = "9" };

            Assert.That(Move(db, 10), Is.EqualTo(AvatarCurrency.MoneyMoveOutcome.InsufficientFunds));

            Assert.That(db.Inserts, Is.EqualTo(0));
            Assert.That(db.Transaction.Committed, Is.False);
        }

        [Test]
        public void AnAmountEqualToTheBalanceIsPaidAndOneMoreIsNot()
        {
            Assert.That(Move(new FakeDb { Balance = "10" }, 10), Is.EqualTo(AvatarCurrency.MoneyMoveOutcome.Paid));
            Assert.That(Move(new FakeDb { Balance = "10" }, 11), Is.EqualTo(AvatarCurrency.MoneyMoveOutcome.InsufficientFunds));
            Assert.That(Move(new FakeDb { Balance = "-5" }, 1), Is.EqualTo(AvatarCurrency.MoneyMoveOutcome.InsufficientFunds), "a negative balance pays nothing");
            Assert.That(Move(new FakeDb { Balance = "9999999999" }, int.MaxValue), Is.EqualTo(AvatarCurrency.MoneyMoveOutcome.Paid), "balances are 64-bit: no wrap");
        }

        [Test]
        public void AnAmountThatIsNotPositiveIsNeverWrittenWhateverTheBalance()
        {
            foreach (int amount in new[] { 0, -1, int.MinValue })
            {
                FakeDb db = new FakeDb { Balance = "100" };
                Assert.That(Move(db, amount), Is.EqualTo(AvatarCurrency.MoneyMoveOutcome.InvalidAmount), "amount " + amount);
                Assert.That(db.Inserts, Is.EqualTo(0));
            }
        }

        [Test]
        public void TheDebugBalanceIsAFloorOnTheBalanceAsBefore()
        {
            Assert.That(Move(new FakeDb { Balance = "0" }, 50, minDebug: 100), Is.EqualTo(AvatarCurrency.MoneyMoveOutcome.Paid));
            Assert.That(Move(new FakeDb { Balance = "0" }, 150, minDebug: 100), Is.EqualTo(AvatarCurrency.MoneyMoveOutcome.InsufficientFunds));
        }

        [Test]
        public void ANonexistentPayerOrPayeeIsRefusedBeforeTheBalanceIsLockedAndNothingIsWritten()
        {
            foreach (string found in new[] { "0", "1" })
            {
                FakeDb db = new FakeDb { UsersFound = found };
                Assert.That(Move(db, 5), Is.EqualTo(AvatarCurrency.MoneyMoveOutcome.InvalidParty), "found " + found);
                Assert.That(db.Inserts, Is.EqualTo(0));
                Assert.That(db.Transaction, Is.Null, "the parties are checked before any transaction begins: none was begun, nothing was locked");
                Assert.That(db.Statements.Any(st => st.Contains("economy_totals")), Is.False, "and no balance row was looked at, let alone made, for an id that is no account");
            }
        }

        [Test]
        public void APayerWhoPaysHimselfIsOneUserAndIsFound()
        {
            FakeDb db = new FakeDb { UsersFound = "1" };
            Assert.That(AvatarCurrency.MoveMoney(db, From, From, 5, 5, "Paid", int.MinValue, 1700000000, out _), Is.EqualTo(AvatarCurrency.MoneyMoveOutcome.Paid));
        }

        [Test]
        public void AFailureHalfWayThroughIsNeverCommitted()
        {
            FakeDb db = new FakeDb { FailOnSecondInsert = true };

            Assert.Throws<InvalidOperationException>(() => Move(db, 5));

            Assert.That(db.Transaction.Committed, Is.False, "the credit without the debit is rolled back, not kept");
        }

        [Test]
        public void TheTransactionNumberIsTheFirstRowsId()
        {
            FakeDb db = new FakeDb();
            AvatarCurrency.MoveMoney(db, From, To, 5, 5, "Paid", int.MinValue, 1700000000, out ulong id);
            Assert.That(id, Is.EqualTo(77UL));
        }
    }
}
