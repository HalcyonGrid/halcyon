using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Halcyon.Data.MySQL;
using Halcyon.Framework.Communications.Services;
using Halcyon.Security;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The three tables of two-factor login (core upgrade 25, ADR 0051 decisions 12 and 15, brief 123 item C5 stage 1) against the real MySQL the integration tests share: the sealed key and its state, the recovery codes and the
    /// remembered computers. Every claim of "once" is one conditional statement, so that two copies of the user server cannot both win: a step of the clock, a recovery code, the confirmation of a pending key, a lock.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class AccountTwoFactorStoreTests
    {
        private static readonly byte[] KeyBytes = Enumerable.Range(7, 32).Select(i => (byte)i).ToArray();

        private AccountTwoFactorStore m_store;
        private TwoFactorKeys m_keys;
        private Guid m_alice;
        private Guid m_bob;

        [SetUp]
        public void SetUp()
        {
            m_store = new AccountTwoFactorStore(HalcyonDatabase.CoreConnectionString);
            m_keys = new TwoFactorKeys(KeyBytes);
            m_alice = Guid.NewGuid();
            m_bob = Guid.NewGuid();
        }

        [TearDown]
        public void TearDown()
        {
            string ids = "'" + m_alice + "', '" + m_bob + "'";
            Sql("DELETE FROM account_two_factor WHERE user_id IN (" + ids + ")");
            Sql("DELETE FROM account_recovery_codes WHERE user_id IN (" + ids + ")");
            Sql("DELETE FROM account_remembered_computers WHERE user_id IN (" + ids + ")");
        }

        private static void Sql(string sql)
        {
            using MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString);
            connection.Open();
            using MySqlCommand command = new MySqlCommand(sql, connection);
            command.ExecuteNonQuery();
        }

        private static string Scalar(string sql)
        {
            using MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString);
            connection.Open();
            using MySqlCommand command = new MySqlCommand(sql, connection);
            return Convert.ToString(command.ExecuteScalar());
        }

        private bool Begin(Guid user, byte[] secret = null)
        {
            SealedSecret sealedSecret = m_keys.Seal(user, secret ?? Totp.NewKey());
            return m_store.Begin(user, sealedSecret.Cipher, sealedSecret.Nonce, sealedSecret.KeyId);
        }

        private static string[] Hashes(string prefix, int count) => Enumerable.Range(0, count).Select(i => (prefix + i).PadLeft(64, '0')).ToArray();

        // The key and its state

        [Test]
        public void AnAccountWithNoRowHasNoSecondFactor()
        {
            Assert.That(m_store.Get(m_alice), Is.Null);
        }

        [Test]
        public void BeginningWritesAnUnconfirmedRowThatHoldsTheSealedSecretOnly()
        {
            byte[] secret = Totp.NewKey();

            Assert.That(Begin(m_alice, secret), Is.True);

            TwoFactorRow row = m_store.Get(m_alice);
            Assert.That(row.Confirmed, Is.EqualTo(0), "unconfirmed: nothing is asked at login yet");
            Assert.That(row.LastStep, Is.EqualTo(0));
            Assert.That((row.LockLevel, row.LockedUntil), Is.EqualTo((0, 0L)));
            Assert.That(row.KeyId, Is.EqualTo(m_keys.CurrentId));
            Assert.That(row.Created, Is.GreaterThan(1_700_000_000L));
            Assert.That(m_keys.TryOpen(m_alice, row.Cipher, row.Nonce, row.KeyId, out byte[] opened), Is.True);
            Assert.That(opened, Is.EqualTo(secret));
        }

        [Test]
        public void WhatTheDatabaseHoldsContainsNeitherTheSecretNorTheSecretKey()
        {
            byte[] secret = Totp.NewKey();
            Begin(m_alice, secret);

            string stored = Scalar("SELECT CONCAT(HEX(secret_cipher), HEX(secret_nonce), key_id, user_id) FROM account_two_factor WHERE user_id = '" + m_alice + "'");

            Assert.That(stored.ToUpperInvariant(), Does.Not.Contain(Convert.ToHexString(secret)));
            Assert.That(stored.ToUpperInvariant(), Does.Not.Contain(Convert.ToHexString(KeyBytes)));
            Assert.That(stored, Does.Not.Contain(Totp.Base32(secret)));
        }

        [Test]
        public void BeginningAgainReplacesAnUnconfirmedRow()
        {
            byte[] first = Totp.NewKey();
            byte[] second = Totp.NewKey();
            Begin(m_alice, first);

            Assert.That(Begin(m_alice, second), Is.True);

            TwoFactorRow row = m_store.Get(m_alice);
            m_keys.TryOpen(m_alice, row.Cipher, row.Nonce, row.KeyId, out byte[] opened);
            Assert.That(opened, Is.EqualTo(second));
            Assert.That(Scalar("SELECT COUNT(*) FROM account_two_factor WHERE user_id = '" + m_alice + "'"), Is.EqualTo("1"));
        }

        [Test]
        public void BeginningWhileConfirmedChangesNothing()
        {
            byte[] secret = Totp.NewKey();
            Begin(m_alice, secret);
            TwoFactorRow pending = m_store.Get(m_alice);
            Assert.That(m_store.Confirm(m_alice, pending.Nonce, 100, Hashes("a", 10)), Is.True);

            Assert.That(Begin(m_alice), Is.False);

            TwoFactorRow row = m_store.Get(m_alice);
            Assert.That(row.Cipher, Is.EqualTo(pending.Cipher));
            Assert.That(row.Confirmed, Is.Not.EqualTo(0));
        }

        [Test]
        public void ConfirmingTurnsThePendingRowOnRecordsTheStepAndStoresTheCodesInOneTransaction()
        {
            Begin(m_alice);
            TwoFactorRow pending = m_store.Get(m_alice);

            Assert.That(m_store.Confirm(m_alice, pending.Nonce, 4242, Hashes("b", 10)), Is.True);

            TwoFactorRow row = m_store.Get(m_alice);
            Assert.That(row.Confirmed, Is.GreaterThan(1_700_000_000L));
            Assert.That(row.LastStep, Is.EqualTo(4242), "the code that confirmed is spent: it cannot log in");
            Assert.That(m_store.UnusedRecoveryCodes(m_alice), Is.EqualTo(10));
        }

        [Test]
        public void RecoveryCodesKeepTheIdOfTheKeyTheyWereMadeUnderAndAreCountedByIt()
        {
            Begin(m_alice);
            Assert.That(m_store.Confirm(m_alice, m_store.Get(m_alice).Nonce, 5, Hashes("e", 10), "aaaaaaaa"), Is.True);
            Assert.That(m_store.UnusedRecoveryCodesByKey(m_alice), Is.EqualTo(new Dictionary<string, int> { ["aaaaaaaa"] = 10 }));

            m_store.UseRecoveryCode(m_alice, new[] { Hashes("e", 10)[0] });
            m_store.ReplaceRecoveryCodes(m_alice, Hashes("f", 4), "bbbbbbbb");
            Assert.That(m_store.UnusedRecoveryCodesByKey(m_alice), Is.EqualTo(new Dictionary<string, int> { ["bbbbbbbb"] = 4 }), "replacing replaces every code, the used ones too");

            m_store.ReplaceRecoveryCodes(m_alice, Hashes("g", 3));
            Assert.That(m_store.UnusedRecoveryCodesByKey(m_alice), Is.EqualTo(new Dictionary<string, int> { [""] = 3 }), "no id given: empty, unknown");
            Assert.That(m_store.UnusedRecoveryCodesByKey(m_bob), Is.Empty);
        }

        [Test]
        public void ConfirmingTwiceOrAfterBeginningAgainIsRefusedAndStoresNoCodes()
        {
            Begin(m_alice);
            TwoFactorRow first = m_store.Get(m_alice);
            Begin(m_alice);

            Assert.That(m_store.Confirm(m_alice, first.Nonce, 1, Hashes("c", 10)), Is.False, "the row it was made for is gone");
            Assert.That(m_store.UnusedRecoveryCodes(m_alice), Is.EqualTo(0));

            TwoFactorRow second = m_store.Get(m_alice);
            Assert.That(m_store.Confirm(m_alice, second.Nonce, 2, Hashes("c", 10)), Is.True);
            Assert.That(m_store.Confirm(m_alice, second.Nonce, 3, Hashes("d", 10)), Is.False, "already confirmed");
            Assert.That(m_store.Get(m_alice).LastStep, Is.EqualTo(2));
        }

        [Test]
        public async Task ManyConfirmationsAtOnceHaveExactlyOneWinner()
        {
            Begin(m_alice);
            TwoFactorRow pending = m_store.Get(m_alice);

            bool[] results = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Task.Run(() => m_store.Confirm(m_alice, pending.Nonce, 10 + i, Hashes("e" + i + "x", 10)))));

            Assert.That(results.Count(r => r), Is.EqualTo(1));
            Assert.That(m_store.UnusedRecoveryCodes(m_alice), Is.EqualTo(10), "the winner's ten, not a mixture");
        }

        [Test]
        public void AStepIsAcceptedOnceAndOnlyAbovetheLastOne()
        {
            Begin(m_alice);
            m_store.Confirm(m_alice, m_store.Get(m_alice).Nonce, 100, Hashes("f", 10));

            Assert.That(m_store.AcceptStep(m_alice, 101), Is.True);
            Assert.That(m_store.AcceptStep(m_alice, 101), Is.False, "the same step again");
            Assert.That(m_store.AcceptStep(m_alice, 100), Is.False, "an earlier one");
            Assert.That(m_store.AcceptStep(m_alice, 102), Is.True);
            Assert.That(m_store.Get(m_alice).LastStep, Is.EqualTo(102));
        }

        [Test]
        public void AStepIsNotAcceptedForAnAccountThatIsNotConfirmed()
        {
            Assert.That(m_store.AcceptStep(m_alice, 5), Is.False, "no row");
            Begin(m_alice);
            Assert.That(m_store.AcceptStep(m_alice, 5), Is.False, "a row that was only begun");
        }

        [Test]
        public async Task TwoChecksOfTheSameStepAtOnceHaveOneWinnerHoweverManyRace()
        {
            Begin(m_alice);
            m_store.Confirm(m_alice, m_store.Get(m_alice).Nonce, 100, Hashes("g", 10));

            bool[] results = await Task.WhenAll(Enumerable.Range(0, 30).Select(_ => Task.Run(() => m_store.AcceptStep(m_alice, 555))));

            Assert.That(results.Count(r => r), Is.EqualTo(1));
        }

        [Test]
        public void ResealingChangesTheKeyOfARowOnlyWhileItIsStillUnderTheOldKeyId()
        {
            Begin(m_alice);
            TwoFactorRow row = m_store.Get(m_alice);
            byte[] cipher = new byte[36];
            byte[] nonce = new byte[12];
            nonce[0] = 9;

            Assert.That(m_store.Reseal(m_alice, "wrongkey", cipher, nonce, "newkeyid"), Is.False);
            Assert.That(m_store.Get(m_alice).KeyId, Is.EqualTo(row.KeyId));

            Assert.That(m_store.Reseal(m_alice, row.KeyId, cipher, nonce, "newkeyid"), Is.True);
            TwoFactorRow after = m_store.Get(m_alice);
            Assert.That((after.KeyId, after.Nonce, after.Cipher), Is.EqualTo(("newkeyid", nonce, cipher)));
        }

        // The lock

        [Test]
        public void ALockDoublesFromFifteenMinutesToAtMostADayAndIsKeptInTheRow()
        {
            Begin(m_alice);
            m_store.Confirm(m_alice, m_store.Get(m_alice).Nonce, 1, Hashes("h", 10));
            long now = m_store.Get(m_alice).Now;

            long first = m_store.Lock(m_alice, 900, 86400);

            Assert.That(first - now, Is.InRange(899L, 902L));
            Assert.That(m_store.Get(m_alice).LockLevel, Is.EqualTo(1));
            Assert.That(m_store.Get(m_alice).LockedUntil, Is.EqualTo(first), "in MySQL: a copy that has never seen the failures still sees the lock");

            Sql("UPDATE account_two_factor SET locked_until = 1 WHERE user_id = '" + m_alice + "'");
            long second = m_store.Lock(m_alice, 900, 86400);
            Assert.That(second - m_store.Get(m_alice).Now, Is.InRange(1799L, 1802L), "the second lock is twice the first");

            for (int level = 2; level < 12; level++)
            {
                Sql("UPDATE account_two_factor SET locked_until = 1 WHERE user_id = '" + m_alice + "'");
                m_store.Lock(m_alice, 900, 86400);
            }
            Sql("UPDATE account_two_factor SET locked_until = 1 WHERE user_id = '" + m_alice + "'");
            long capped = m_store.Lock(m_alice, 900, 86400);
            Assert.That(capped - m_store.Get(m_alice).Now, Is.InRange(86399L, 86402L), "a day at most");
        }

        [Test]
        public void TheLockLevelDecaysOneStepForEachWholeQuietDayAndNoFurtherThanZeroInSql()
        {
            Begin(m_alice);
            m_store.Confirm(m_alice, m_store.Get(m_alice).Nonce, 1, Hashes("d", 10));

            // Level 3, the last lock ended two days and ten seconds ago: the level is 1 when the next lock comes, so it lasts 15 minutes doubled once, and the level becomes 2.
            Sql("UPDATE account_two_factor SET lock_level = 3, locked_until = UNIX_TIMESTAMP() - 2 * 86400 - 10 WHERE user_id = '" + m_alice + "'");
            long second = m_store.Lock(m_alice, 900, 86400, 86400);
            Assert.That(second - m_store.Get(m_alice).Now, Is.InRange(1799L, 1802L));
            Assert.That(m_store.Get(m_alice).LockLevel, Is.EqualTo(2));

            // Less than a day since the last lock ended: nothing decays, level 3 doubled three times.
            Sql("UPDATE account_two_factor SET lock_level = 3, locked_until = UNIX_TIMESTAMP() - 23 * 3600 WHERE user_id = '" + m_alice + "'");
            long third = m_store.Lock(m_alice, 900, 86400, 86400);
            Assert.That(third - m_store.Get(m_alice).Now, Is.InRange(7199L, 7202L));
            Assert.That(m_store.Get(m_alice).LockLevel, Is.EqualTo(4));

            // A month quiet: back to zero (and never negative: the column is unsigned), so the lock is 15 minutes and the level 1.
            Sql("UPDATE account_two_factor SET lock_level = 5, locked_until = UNIX_TIMESTAMP() - 30 * 86400 WHERE user_id = '" + m_alice + "'");
            long fresh = m_store.Lock(m_alice, 900, 86400, 86400);
            Assert.That(fresh - m_store.Get(m_alice).Now, Is.InRange(899L, 902L));
            Assert.That(m_store.Get(m_alice).LockLevel, Is.EqualTo(1));
        }

        [Test]
        public async Task ManyLocksAtOnceRaiseTheLevelOnce()
        {
            Begin(m_alice);
            m_store.Confirm(m_alice, m_store.Get(m_alice).Nonce, 1, Hashes("i", 10));

            long[] results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => m_store.Lock(m_alice, 900, 86400))));

            Assert.That(results.Count(r => r > 0), Is.EqualTo(1), "a lock that is in force is not locked again");
            Assert.That(m_store.Get(m_alice).LockLevel, Is.EqualTo(1));
        }

        [Test]
        public void ClearingTheLockLevelLeavesTheRowAndItsKey()
        {
            Begin(m_alice);
            m_store.Confirm(m_alice, m_store.Get(m_alice).Nonce, 1, Hashes("j", 10));
            m_store.Lock(m_alice, 900, 86400);
            Sql("UPDATE account_two_factor SET locked_until = 1 WHERE user_id = '" + m_alice + "'");

            m_store.ClearLock(m_alice);

            TwoFactorRow row = m_store.Get(m_alice);
            Assert.That((row.LockLevel, row.LockedUntil), Is.EqualTo((0, 0L)));
            Assert.That(row.Confirmed, Is.Not.EqualTo(0));
        }

        // Recovery codes

        [Test]
        public void NewRecoveryCodesReplaceEveryOldOneAndTheUsedOnesToo()
        {
            m_store.ReplaceRecoveryCodes(m_alice, Hashes("k", 10));
            m_store.UseRecoveryCode(m_alice, new[] { Hashes("k", 10)[0] });

            m_store.ReplaceRecoveryCodes(m_alice, Hashes("l", 10));

            Assert.That(m_store.UnusedRecoveryCodes(m_alice), Is.EqualTo(10));
            Assert.That(Scalar("SELECT COUNT(*) FROM account_recovery_codes WHERE user_id = '" + m_alice + "'"), Is.EqualTo("10"));
            Assert.That(m_store.UseRecoveryCode(m_alice, new[] { Hashes("k", 10)[1] }), Is.False, "an old code no longer works");
            Assert.That(m_store.UseRecoveryCode(m_alice, new[] { Hashes("l", 10)[1] }), Is.True);
        }

        [Test]
        public void ARecoveryCodeIsUsedOnceAndOnlyByItsAccount()
        {
            string[] codes = Hashes("m", 10);
            m_store.ReplaceRecoveryCodes(m_alice, codes);

            Assert.That(m_store.UseRecoveryCode(m_bob, new[] { codes[0] }), Is.False, "another account");
            Assert.That(m_store.UseRecoveryCode(m_alice, new[] { codes[0] }), Is.True);
            Assert.That(m_store.UseRecoveryCode(m_alice, new[] { codes[0] }), Is.False, "the same code again");
            Assert.That(m_store.UnusedRecoveryCodes(m_alice), Is.EqualTo(9));
        }

        [Test]
        public void ACodeWithAnyOfTheGivenHashesIsUsed()
        {
            string[] codes = Hashes("n", 10);
            m_store.ReplaceRecoveryCodes(m_alice, codes);

            Assert.That(m_store.UseRecoveryCode(m_alice, new[] { Hashes("zz", 1)[0], codes[3] }), Is.True, "the hash under the previous key");
        }

        [Test]
        public async Task ManyUsesOfOneRecoveryCodeAtOnceHaveExactlyOneWinner()
        {
            string[] codes = Hashes("o", 10);
            m_store.ReplaceRecoveryCodes(m_alice, codes);

            bool[] results = await Task.WhenAll(Enumerable.Range(0, 30).Select(_ => Task.Run(() => m_store.UseRecoveryCode(m_alice, new[] { codes[4] }))));

            Assert.That(results.Count(r => r), Is.EqualTo(1));
            Assert.That(m_store.UnusedRecoveryCodes(m_alice), Is.EqualTo(9));
        }

        [Test]
        public void WhatIsStoredOfARecoveryCodeIsItsHashAlone()
        {
            m_store.ReplaceRecoveryCodes(m_alice, Hashes("p", 10));

            Assert.That(Scalar("SELECT MAX(CHAR_LENGTH(code_hash)) FROM account_recovery_codes WHERE user_id = '" + m_alice + "'"), Is.EqualTo("64"));
        }

        // The computers

        [Test]
        public void ARememberedComputerIsListedWithItsViewerNameAndItsDaysAndNothingOfItsValues()
        {
            Guid id = m_store.AddComputer(m_alice, new string('a', 64), new string('b', 64), "Firestorm 7.2.5", 30);

            RememberedComputer computer = m_store.Computers(m_alice).Single();
            Assert.That(computer.Id, Is.EqualTo(id));
            Assert.That(computer.Viewer, Is.EqualTo("Firestorm 7.2.5"));
            Assert.That(computer.Expires - computer.Created, Is.EqualTo(30 * 86400L));
            Assert.That(typeof(RememberedComputer).GetProperties().Select(p => p.Name), Is.EquivalentTo(new[] { "Id", "Viewer", "Created", "Expires", "LastUsed" }), "no hash on the record");
        }

        [Test]
        public void AnExpiredComputerIsNotListed()
        {
            m_store.AddComputer(m_alice, new string('a', 64), "", "old", 30);
            Sql("UPDATE account_remembered_computers SET expires = UNIX_TIMESTAMP() - 1 WHERE user_id = '" + m_alice + "'");

            Assert.That(m_store.Computers(m_alice), Is.Empty);
        }

        [Test]
        public void AnEleventhComputerDropsTheOldest()
        {
            List<Guid> ids = new List<Guid>();
            for (int i = 0; i < 11; i++)
            {
                ids.Add(m_store.AddComputer(m_alice, (i + "").PadLeft(64, 'c'), "", "viewer " + i, 30));
                Sql("UPDATE account_remembered_computers SET created = created - " + (100 - i) + " WHERE id = '" + ids[i] + "'");
            }

            List<Guid> held = m_store.Computers(m_alice).Select(c => c.Id).ToList();

            Assert.That(held, Has.Count.EqualTo(10));
            Assert.That(held, Does.Not.Contain(ids[0]), "the oldest went");
            Assert.That(held, Does.Contain(ids[10]));
        }

        [Test]
        public void ForgettingOneComputerNeedsTheAccountAndLeavesTheOthers()
        {
            Guid one = m_store.AddComputer(m_alice, new string('1', 64), "", "one", 30);
            Guid two = m_store.AddComputer(m_alice, new string('2', 64), "", "two", 30);

            Assert.That(m_store.ForgetComputer(m_bob, one), Is.False, "another account's id");
            Assert.That(m_store.ForgetComputer(m_alice, one), Is.True);
            Assert.That(m_store.ForgetComputer(m_alice, one), Is.False);

            Assert.That(m_store.Computers(m_alice).Select(c => c.Id), Is.EqualTo(new[] { two }));
        }

        [Test]
        public void ForgettingAllIsForOneAccountAndCountsThem()
        {
            m_store.AddComputer(m_alice, new string('1', 64), "", "one", 30);
            m_store.AddComputer(m_alice, new string('2', 64), "", "two", 30);
            m_store.AddComputer(m_bob, new string('3', 64), "", "three", 30);

            Assert.That(m_store.ForgetComputers(m_alice), Is.EqualTo(2));

            Assert.That(m_store.Computers(m_alice), Is.Empty);
            Assert.That(m_store.Computers(m_bob), Has.Count.EqualTo(1));
        }

        [Test]
        public void TheViewerNameIsCutToItsColumnBetweenCharacters()
        {
            string name = new string('v', 200);

            m_store.AddComputer(m_alice, new string('1', 64), "", name, 30);

            Assert.That(m_store.Computers(m_alice).Single().Viewer, Has.Length.LessThanOrEqualTo(128));
        }

        // Everything at once

        [Test]
        public void DeletingRemovesTheRowTheCodesAndTheComputersOfThatAccountOnly()
        {
            Begin(m_alice);
            m_store.Confirm(m_alice, m_store.Get(m_alice).Nonce, 1, Hashes("q", 10));
            m_store.AddComputer(m_alice, new string('1', 64), "", "one", 30);
            Begin(m_bob);
            m_store.ReplaceRecoveryCodes(m_bob, Hashes("r", 10));

            Assert.That(m_store.Delete(m_alice), Is.True);

            Assert.That(m_store.Get(m_alice), Is.Null);
            Assert.That(m_store.UnusedRecoveryCodes(m_alice), Is.EqualTo(0));
            Assert.That(m_store.Computers(m_alice), Is.Empty);
            Assert.That(m_store.Get(m_bob), Is.Not.Null);
            Assert.That(m_store.UnusedRecoveryCodes(m_bob), Is.EqualTo(10));
            Assert.That(m_store.Delete(m_alice), Is.False, "nothing left to delete");
        }

        // The computer read back, and the confirmed accounts (item C5 stage 2)

        [Test]
        public void ARememberedComputerPassesOnceItsHashAndMachineHashMatchAndItsLastUseIsWritten()
        {
            m_store.AddComputer(m_alice, new string('a', 64), new string('b', 64), "Firestorm", 30);
            Sql("UPDATE account_remembered_computers SET last_used = 1 WHERE user_id = '" + m_alice + "'");

            Assert.That(m_store.UseComputer(m_alice, new string('a', 64), new[] { new string('b', 64) }), Is.True);

            Assert.That(Scalar("SELECT last_used FROM account_remembered_computers WHERE user_id = '" + m_alice + "'"), Is.Not.EqualTo("1"));
        }

        [Test]
        public void AComputerDoesNotPassForAnotherAccountAnotherHashAnotherMachineOrAfterItLapsed()
        {
            m_store.AddComputer(m_alice, new string('a', 64), new string('b', 64), "Firestorm", 30);

            Assert.That(m_store.UseComputer(m_bob, new string('a', 64), new[] { new string('b', 64) }), Is.False);
            Assert.That(m_store.UseComputer(m_alice, new string('c', 64), new[] { new string('b', 64) }), Is.False);
            Assert.That(m_store.UseComputer(m_alice, new string('a', 64), new[] { new string('c', 64) }), Is.False);
            Assert.That(m_store.UseComputer(m_alice, new string('a', 64), Array.Empty<string>()), Is.False);

            Sql("UPDATE account_remembered_computers SET expires = UNIX_TIMESTAMP() - 1 WHERE user_id = '" + m_alice + "'");
            Assert.That(m_store.UseComputer(m_alice, new string('a', 64), new[] { new string('b', 64) }), Is.False);
        }

        [Test]
        public void AComputerThatBoundNothingPassesWithAnyMachineValueAndAnyOfTheKeysHashesFindsABoundOne()
        {
            m_store.AddComputer(m_alice, new string('a', 64), "", "Firestorm", 30);
            m_store.AddComputer(m_alice, new string('d', 64), new string('e', 64), "Firestorm", 30);

            Assert.That(m_store.UseComputer(m_alice, new string('a', 64), new[] { new string('f', 64) }), Is.True);
            Assert.That(m_store.UseComputer(m_alice, new string('a', 64), Array.Empty<string>()), Is.True);
            Assert.That(m_store.UseComputer(m_alice, new string('d', 64), new[] { new string('f', 64), new string('e', 64) }), Is.True, "the current key's hash and the previous key's: either finds it");
        }

        [Test]
        public void TheConfirmedAccountsAreCountedAndListedAndABegunKeyIsNot()
        {
            Assert.That(Begin(m_alice), Is.True);
            Assert.That(Begin(m_bob), Is.True);
            long before = m_store.CountConfirmed();
            Assert.That(m_store.ConfirmedAccounts(), Does.Not.Contain(m_alice).And.Not.Contain(m_bob));

            TwoFactorRow pending = m_store.Get(m_alice);
            Assert.That(m_store.Confirm(m_alice, pending.Nonce, 1, Hashes("a", 10)), Is.True);

            Assert.That(m_store.CountConfirmed(), Is.EqualTo(before + 1));
            Assert.That(m_store.ConfirmedAccounts(), Does.Contain(m_alice).And.Not.Contain(m_bob));
        }

        // The service over the real store: two checks at once, one wins

        [Test]
        public async Task TwoLoginsWithTheSameCodeAtOnceHaveOneWinnerThroughTheService()
        {
            AccountTwoFactor service = new AccountTwoFactor(m_store, m_keys, new MemoryThrottleCounters(), 30, TimeProvider.System);
            service.Begin(m_alice, out string secret);
            Totp.TryDecodeBase32(secret, out byte[] key);
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            Assert.That(service.Confirm(m_alice, Totp.Code(key, now - 30), System.Net.IPAddress.Loopback, out _), Is.EqualTo(ConfirmOutcome.Confirmed));
            string code = Totp.Code(key, now);

            CodeCheck[] results = await Task.WhenAll(Enumerable.Range(0, 10).Select(i => Task.Run(() => service.Verify(m_alice, code, System.Net.IPAddress.Parse("203.0.113." + (i + 1))))));

            Assert.That(results.Count(r => r.Outcome == CodeOutcome.Accepted), Is.EqualTo(1));
            Assert.That(results.Count(r => r.Outcome == CodeOutcome.Wrong), Is.EqualTo(9));
        }
    }
}
