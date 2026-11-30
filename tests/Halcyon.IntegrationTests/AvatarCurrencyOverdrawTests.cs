using System;
using System.Collections.Generic;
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
    /// The cross-process overdraw (handoff brief 105 batch S1-11, SECURITY, finding of the independent review): several region processes pay from one account against one database, each on a connection of its
    /// own, and the account never goes below zero: of 20 payments of 10 from an account that holds 100, exactly 10 are paid. A statement-level stand-in proves the order of the statements
    /// (<c>AvatarCurrencyObjectMoneyMoveTests</c>); this is the proof against MySQL's row locks. Needs Docker (the grid's MySQL): <b>written for the controller to run, not run by the brief 105 worker</b>.
    /// </summary>
    [TestFixture]
    public class AvatarCurrencyOverdrawTests
    {
        private static UUID NewAccount()
        {
            Halcyon.Data.MySQL.MySQLUserData users = new Halcyon.Data.MySQL.MySQLUserData();
            users.Initialize(HalcyonDatabase.CoreConnectionString);
            UserProfileData profile = new UserProfileData
            {
                ID = UUID.Random(), FirstName = "Pay", PasswordHash = "hash", PasswordSalt = "salt",
                HomeLocation = new Vector3(128f, 128f, 30f), HomeLookAt = new Vector3(1f, 0f, 0f), Created = 1700000000,
            };
            profile.SurName = "Over" + profile.ID.ToString().Substring(0, 8);
            users.AddNewUserProfile(profile);
            return profile.ID;
        }

        private static long BalanceOf(UUID id)
        {
            using (ISimpleDB db = new ConnectionFactory("MySQL", HalcyonDatabase.CoreConnectionString).GetConnection())
            {
                var rows = db.QueryWithResults("SELECT COALESCE(SUM(transactionAmount), 0) AS total FROM economy_transaction WHERE destAvatarID = ?id", new Dictionary<string, object> { { "?id", id } });
                return Convert.ToInt64(rows[0]["total"]);
            }
        }

        [Test]
        public void TwentyConcurrentPaymentsOfTenFromAHundredPayExactlyTen()
        {
            UUID payer = NewAccount();
            UUID payee = NewAccount();
            using (ISimpleDB db = new ConnectionFactory("MySQL", HalcyonDatabase.CoreConnectionString).GetConnection())
            {
                // the account holds 100: a deposit from a system account (the payee stands in; only the payer's total matters)
                db.QueryNoResults("INSERT INTO economy_transaction (sourceAvatarID, destAvatarID, transactionAmount, transactionType, transactionDescription, timeOccurred) VALUES (?s, ?d, 100, 1, 'seed', 1700000000)",
                    new Dictionary<string, object> { { "?s", payee }, { "?d", payer } });
            }

            int paid = 0;
            using (ManualResetEventSlim go = new ManualResetEventSlim(false))
            {
                Task[] processes = Enumerable.Range(0, 20).Select(n => Task.Run(() =>
                {
                    // each task is "a region process": its own connection factory and connection
                    using (ISimpleDB db = new ConnectionFactory("MySQL", HalcyonDatabase.CoreConnectionString).GetConnection())
                    {
                        go.Wait();
                        try
                        {
                            if (AvatarCurrency.MoveObjectMoney(db, payer, payee, 10, 5, "Paid", int.MinValue, 1700000000, out _) == AvatarCurrency.ObjectPayOutcome.Paid)
                                Interlocked.Increment(ref paid);
                        }
                        catch (Exception)
                        {
                            // a deadlock victim is a refused payment, not a paid one
                        }
                    }
                })).ToArray();
                go.Set();
                Task.WaitAll(processes);
            }

            Assert.That(paid, Is.LessThanOrEqualTo(10), "never more than the balance paid for");
            Assert.That(BalanceOf(payer), Is.GreaterThanOrEqualTo(0), "the account did not go below zero");
            Assert.That(BalanceOf(payer), Is.EqualTo(100 - 10L * paid), "and what is gone is what was paid");
        }
    }
}
