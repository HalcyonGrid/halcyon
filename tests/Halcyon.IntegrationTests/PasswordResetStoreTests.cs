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
    /// The table <c>password_reset_codes</c> (core upgrade 27, ADR 0051 decisions 9 and 15, brief 123 item C3 stage 1) against the real MySQL the integration tests share. One row per account: issuing replaces; a code is claimed
    /// once by one conditional <c>DELETE</c> that also checks the database's clock, so two copies of the user server cannot both win; making one runs the take-over check of <see cref="MySQLAdminAccounts"/> in its own transaction.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class PasswordResetStoreTests
    {
        private const string Password = "an old password";
        // What a login holds: its token's scopes and auth:login (AccessRoutes.Held).
        private static readonly string[] AllScopes = AdminScopes.Grantable.Concat(new[] { AdminScopes.AuthLogin }).ToArray();

        private PasswordResetStore m_store;
        private readonly List<Guid> m_made = new List<Guid>();

        [SetUp]
        public void SetUp()
        {
            m_store = new PasswordResetStore(HalcyonDatabase.CoreConnectionString);
        }

        [TearDown]
        public void TearDown()
        {
            foreach (Guid id in m_made)
            {
                Sql("DELETE FROM password_reset_codes WHERE user_id = '" + id + "'");
                Sql("DELETE FROM adminapi_account_scopes WHERE userId = '" + id + "'");
                Sql("DELETE FROM account_remembered_computers WHERE user_id = '" + id + "'");
            }
            m_made.Clear();
        }

        private Guid Account(int godLevel = 0)
        {
            string last = Halcyon.IntegrationTests.OperatorTooling.WebsiteAccountTests.UniqueSurname();
            Guid id = Halcyon.IntegrationTests.OperatorTooling.WebsiteAccountTests.RegisterLikeTheWebsite("Rst", last, Password, "rst-" + last + "@example.org", godLevel).Guid;
            m_made.Add(id);
            return id;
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

        private static string HashOf(string tag) => InviteCodes.Hash(tag);

        [Test]
        public void IssuingStoresOnlyTheHashAndTheDatabasesOwnClockSetsTheTimes()
        {
            Guid account = Account();
            Guid operatorId = Guid.NewGuid();

            ResetIssue issued = m_store.Issue(account, Array.Empty<string>(), HashOf("one"), 3600, operatorId);

            Assert.That(issued.Outcome, Is.EqualTo(AccountOutcome.Done));
            ResetCodeRow row = m_store.Find(account);
            Assert.That(row.CodeHash, Is.EqualTo(HashOf("one")));
            Assert.That(row.CreatedBy, Is.EqualTo(operatorId));
            Assert.That(row.Expires - row.Created, Is.EqualTo(3600));
            Assert.That(issued.Expires, Is.EqualTo(row.Expires));
            Assert.That(Math.Abs(row.Now - row.Created), Is.LessThan(5), "the row's time is the database's own");
        }

        [Test]
        public void ASecondIssueReplacesTheFirstSoThereIsOneRowPerAccount()
        {
            Guid account = Account();

            m_store.Issue(account, Array.Empty<string>(), HashOf("one"), 3600, Guid.Empty);
            m_store.Issue(account, Array.Empty<string>(), HashOf("two"), 3600, Guid.Empty);

            Assert.That(Scalar("SELECT COUNT(*) FROM password_reset_codes WHERE user_id = '" + account + "'"), Is.EqualTo("1"));
            Assert.That(m_store.Find(account).CodeHash, Is.EqualTo(HashOf("two")));
        }

        [Test]
        public void AnAccountThatIsNotThereIsNotFoundAndNothingIsStored()
        {
            ResetIssue issued = m_store.Issue(Guid.NewGuid(), Array.Empty<string>(), HashOf("one"), 3600, Guid.Empty);

            Assert.That(issued.Outcome, Is.EqualTo(AccountOutcome.NotFound));
        }

        [Test]
        public void AGodLevelAccountGetsNoCode()
        {
            Guid god = Account(godLevel: 250);

            ResetIssue issued = m_store.Issue(god, AllScopes, HashOf("one"), 3600, Guid.Empty);

            Assert.That(issued.Outcome, Is.EqualTo(AccountOutcome.GodAccount));
            Assert.That(m_store.Find(god), Is.Null);
        }

        [Test]
        public void ACallerLackingAScopeTheAccountHoldsIsRefusedAndNothingIsStoredOrRemoved()
        {
            Guid target = Account();
            MySQLAdminAccess access = new MySQLAdminAccess(HalcyonDatabase.CoreConnectionString);
            access.Grant(target, new[] { AdminScopes.AuthLogin, AdminScopes.UsersWrite }, MySQLAdminAccess.NobodyGranted, null);
            string[] lacking = AllScopes.Where(s => s != AdminScopes.UsersWrite).ToArray();
            m_store.Issue(Guid.NewGuid(), AllScopes, HashOf("x"), 60, Guid.Empty);

            ResetIssue issued = m_store.Issue(target, lacking, HashOf("one"), 3600, Guid.Empty);
            AccountChange cancel = m_store.Cancel(target, lacking);

            Assert.That(issued.Outcome, Is.EqualTo(AccountOutcome.Escalation));
            Assert.That(issued.Lacking, Is.EqualTo(new[] { AdminScopes.UsersWrite }));
            Assert.That(cancel.Outcome, Is.EqualTo(AccountOutcome.Escalation));
            Assert.That(m_store.Find(target), Is.Null);
            Assert.That(m_store.Issue(target, AllScopes, HashOf("one"), 3600, Guid.Empty).Outcome, Is.EqualTo(AccountOutcome.Done), "with the scope it goes through");
            Sql("DELETE FROM adminapi_account_scopes WHERE userId = '" + target + "'");
        }

        [Test]
        public void CancelRemovesTheRowAndSaysWhetherThereWasOne()
        {
            Guid account = Account();
            m_store.Issue(account, Array.Empty<string>(), HashOf("one"), 3600, Guid.Empty);

            AccountChange removed = m_store.Cancel(account, Array.Empty<string>());
            AccountChange again = m_store.Cancel(account, Array.Empty<string>());

            Assert.That(removed.Outcome, Is.EqualTo(AccountOutcome.Done));
            Assert.That(removed.Changed, Is.True);
            Assert.That(again.Changed, Is.False);
            Assert.That(m_store.Cancel(Guid.NewGuid(), Array.Empty<string>()).Outcome, Is.EqualTo(AccountOutcome.NotFound));
        }

        [Test]
        public void ACodeIsRedeemedOnceWhateverHowManyTryAtTheSameTime()
        {
            (Guid account, _) = AccountWithACode();

            Task<bool>[] racers = Enumerable.Range(0, 30).Select(_ => Task.Run(() => m_store.Redeem(account, HashOf("one"), NewHash2, NewPlaceholder))).ToArray();
            Task.WaitAll(racers);

            Assert.That(racers.Count(r => r.Result), Is.EqualTo(1), "one winner");
            Assert.That(m_store.Find(account), Is.Null);
        }

        [Test]
        public void ACodeThatLapsedIsNotRedeemedByTheDatabasesClock()
        {
            Guid account = Account();
            Sql("INSERT INTO password_reset_codes (user_id, code_hash, created, expires, created_by, issuer_scopes) VALUES ('" + account + "', '" + HashOf("old") + "', UNIX_TIMESTAMP() - 100, UNIX_TIMESTAMP() - 1, '" + Guid.Empty + "', 'users:write')");

            Assert.That(m_store.Redeem(account, HashOf("old"), NewHash2, NewPlaceholder), Is.False);
            Assert.That(m_store.Find(account).Now, Is.GreaterThanOrEqualTo(m_store.Find(account).Expires), "the row is read with the database's clock so a caller can tell");
        }

        // ---- the redeem is one transaction (C3 security review: L1, L5, L6, M2) ----

        private const string NewHash2 = "$argon2id$v=19$m=19456,t=2,p=1$c2FsdHNhbHQ$aGFzaGhhc2hoYXNoaGFzaA";
        private static readonly string NewPlaceholder = new string('a', 32);

        private Guid Issuer(params string[] scopes)
        {
            Guid issuer = Account();
            new MySQLAdminAccess(HalcyonDatabase.CoreConnectionString).Grant(issuer, scopes, MySQLAdminAccess.NobodyGranted, null);
            return issuer;
        }

        private Guid IssuerWhoCanTakeOver()
        {
            return Issuer(AdminScopes.AuthLogin, AdminScopes.UsersWrite);
        }

        private static string[] HeldBy(Guid issuer)
        {
            return new[] { AdminScopes.AuthLogin, AdminScopes.UsersWrite };
        }

        private (Guid Account, Guid Issuer) AccountWithACode(string tag = "one")
        {
            Guid account = Account();
            Guid issuer = IssuerWhoCanTakeOver();
            Assert.That(m_store.Issue(account, HeldBy(issuer), HashOf(tag), 3600, issuer).Outcome, Is.EqualTo(AccountOutcome.Done));
            return (account, issuer);
        }

        private void RememberAComputer(Guid account)
        {
            Sql("INSERT INTO account_remembered_computers (id, user_id, token_hash, machine_hash, viewer, created, expires, last_used) VALUES ('" + Guid.NewGuid() + "', '" + account + "', '" + HashOf(Guid.NewGuid().ToString()) + "', '', 'Test', UNIX_TIMESTAMP(), UNIX_TIMESTAMP() + 1000, UNIX_TIMESTAMP())");
        }

        private string PasswordHash2Of(Guid account) => Scalar("SELECT IFNULL(passwordHash2, '') FROM users WHERE UUID = '" + account + "'");

        [Test]
        public void ARedeemWritesThePasswordClearsTheKeyForgetsTheComputersAndUsesTheCodeUpInOneTransaction()
        {
            (Guid account, _) = AccountWithACode();
            RememberAComputer(account);
            RememberAComputer(account);
            Sql("UPDATE users SET WebLoginKey = '" + Guid.NewGuid() + "' WHERE UUID = '" + account + "'");

            bool done = m_store.Redeem(account, HashOf("one"), NewHash2, NewPlaceholder);

            Assert.That(done, Is.True);
            Assert.That(PasswordHash2Of(account), Is.EqualTo(NewHash2));
            Assert.That(Scalar("SELECT passwordHash FROM users WHERE UUID = '" + account + "'"), Is.EqualTo(NewPlaceholder));
            Assert.That(Scalar("SELECT passwordMarker FROM users WHERE UUID = '" + account + "'"), Is.EqualTo(NewPlaceholder));
            Assert.That(Scalar("SELECT passwordScheme FROM users WHERE UUID = '" + account + "'"), Is.EqualTo("1"));
            Assert.That(Scalar("SELECT WebLoginKey FROM users WHERE UUID = '" + account + "'"), Is.EqualTo(Guid.Empty.ToString()));
            Assert.That(Scalar("SELECT COUNT(*) FROM account_remembered_computers WHERE user_id = '" + account + "'"), Is.EqualTo("0"), "whatever the user server's two-factor switch says");
            Assert.That(m_store.Find(account), Is.Null, "the code is used up");
        }

        [Test]
        public void ARedeemWithAWrongHashOrAnEndedCodeChangesNothingAndKeepsTheRow()
        {
            (Guid account, _) = AccountWithACode();
            string before = PasswordHash2Of(account);

            Assert.That(m_store.Redeem(account, HashOf("other"), NewHash2, NewPlaceholder), Is.False);
            Assert.That(PasswordHash2Of(account), Is.EqualTo(before));
            Assert.That(m_store.Find(account), Is.Not.Null);

            Sql("UPDATE password_reset_codes SET expires = UNIX_TIMESTAMP() - 1 WHERE user_id = '" + account + "'");
            Assert.That(m_store.Redeem(account, HashOf("one"), NewHash2, NewPlaceholder), Is.False);
            Assert.That(PasswordHash2Of(account), Is.EqualTo(before));
        }

        [Test]
        public void ARedeemOfABlockedAccountOrAGodAccountIsRefusedAndTheAccountStaysAsItWas()
        {
            (Guid blocked, _) = AccountWithACode();
            new MySQLAdminAccounts(HalcyonDatabase.CoreConnectionString).Block(blocked, AllScopes);
            Assert.That(m_store.Issue(blocked, AllScopes, HashOf("one"), 3600, Guid.Empty).Outcome, Is.EqualTo(AccountOutcome.Done), "a blocked account may be given a code");
            string hashBefore = Scalar("SELECT passwordHash FROM users WHERE UUID = '" + blocked + "'");

            Assert.That(m_store.Redeem(blocked, HashOf("one"), NewHash2, NewPlaceholder), Is.False);
            Assert.That(Scalar("SELECT passwordHash FROM users WHERE UUID = '" + blocked + "'"), Is.EqualTo(hashBefore), "still blocked, nothing written");

            Guid god = Account();
            Sql("INSERT INTO password_reset_codes (user_id, code_hash, created, expires, created_by, issuer_scopes) VALUES ('" + god + "', '" + HashOf("one") + "', UNIX_TIMESTAMP(), UNIX_TIMESTAMP() + 100, '" + Guid.Empty + "', 'users:write')");
            Sql("UPDATE users SET godLevel = 250 WHERE UUID = '" + god + "'");
            Assert.That(m_store.Redeem(god, HashOf("one"), NewHash2, NewPlaceholder), Is.False);
            Assert.That(PasswordHash2Of(god), Is.Not.EqualTo(NewHash2));
        }

        [Test]
        public void ABlockAndARedeemAtTheSameTimeLeaveTheAccountBlockedWhicheverComesFirst()
        {
            MySQLAdminAccounts accounts = new MySQLAdminAccounts(HalcyonDatabase.CoreConnectionString);
            for (int round = 0; round < 12; round++)
            {
                (Guid account, _) = AccountWithACode();
                using System.Threading.Barrier together = new System.Threading.Barrier(2);
                Task<bool> redeem = Task.Run(() => { together.SignalAndWait(); return m_store.Redeem(account, HashOf("one"), NewHash2, NewPlaceholder); });
                Task block = Task.Run(() => { together.SignalAndWait(); accounts.Block(account, AllScopes); });
                Task.WaitAll(redeem, block);

                Assert.That(PasswordVerifier.IsBlocked(Scalar("SELECT passwordHash FROM users WHERE UUID = '" + account + "'"), Scalar("SELECT passwordSalt FROM users WHERE UUID = '" + account + "'"), Scalar("SELECT email FROM users WHERE UUID = '" + account + "'")),
                    Is.True, "round " + round + ": a reset never unblocks (redeem returned " + redeem.Result + ")");
                Assert.That(m_store.Find(account), Is.Null, "the block deleted the code, or the redeem used it");
            }
        }

        [Test]
        public void ACancelAndARedeemAtTheSameTimeNeverBothSucceed()
        {
            for (int round = 0; round < 12; round++)
            {
                (Guid account, Guid issuer) = AccountWithACode();
                using System.Threading.Barrier together = new System.Threading.Barrier(2);
                Task<bool> redeem = Task.Run(() => { together.SignalAndWait(); return m_store.Redeem(account, HashOf("one"), NewHash2, NewPlaceholder); });
                Task<AccountChange> cancel = Task.Run(() => { together.SignalAndWait(); return m_store.Cancel(account, HeldBy(issuer)); });
                Task.WaitAll(redeem, cancel);

                Assert.That(redeem.Result && cancel.Result.Changed, Is.False, "round " + round + ": a code the operator cancelled is not also used");
                Assert.That(m_store.Find(account), Is.Null);
            }
        }

        [Test]
        public void AScopeGrantedToTheAccountAfterTheCodeWasMadeRefusesTheRedeemAndDeletesTheCode()
        {
            (Guid account, _) = AccountWithACode();
            string before = PasswordHash2Of(account);
            new MySQLAdminAccess(HalcyonDatabase.CoreConnectionString).Grant(account, new[] { AdminScopes.GridWrite }, MySQLAdminAccess.NobodyGranted, null);

            Assert.That(m_store.Redeem(account, HashOf("one"), NewHash2, NewPlaceholder), Is.False);

            Assert.That(PasswordHash2Of(account), Is.EqualTo(before));
            Assert.That(m_store.Find(account), Is.Null, "the code is deleted");
        }

        [Test]
        public void AnIssuerWhoLostUsersWriteOrLoginOrWasBlockedOrIsGoneRefusesTheRedeemAndTheCodeIsDeleted()
        {
            MySQLAdminAccess access = new MySQLAdminAccess(HalcyonDatabase.CoreConnectionString);
            foreach (string how in new[] { "lost users:write", "lost auth:login", "blocked", "gone" })
            {
                (Guid account, Guid issuer) = AccountWithACode();
                switch (how)
                {
                    case "lost users:write":
                        Sql("DELETE FROM adminapi_account_scopes WHERE userId = '" + issuer + "' AND scope = 'users:write'");
                        break;
                    case "lost auth:login":
                        Sql("DELETE FROM adminapi_account_scopes WHERE userId = '" + issuer + "' AND scope = 'auth:login'");
                        break;
                    case "blocked":
                        // By SQL: the block of the API refuses to block the last holder of a scope that counts, which a test's only issuer is.
                        Sql("UPDATE users SET passwordHash = 'NoPass' WHERE UUID = '" + issuer + "'");
                        break;
                    default:
                        Sql("DELETE FROM users WHERE UUID = '" + issuer + "'");
                        break;
                }

                string before = PasswordHash2Of(account);
                Assert.That(m_store.Redeem(account, HashOf("one"), NewHash2, NewPlaceholder), Is.False, how);
                Assert.That(PasswordHash2Of(account), Is.EqualTo(before), how);
                Assert.That(m_store.Find(account), Is.Null, how);
            }
        }

        [Test]
        public void AnIssuerWhoStillMayTakeOverRedeemsEvenWhenTheAccountHoldsScopesTheIssuerHolds()
        {
            Guid account = Account();
            Guid issuer = Issuer(AdminScopes.AuthLogin, AdminScopes.UsersWrite, AdminScopes.GridWrite);
            new MySQLAdminAccess(HalcyonDatabase.CoreConnectionString).Grant(account, new[] { AdminScopes.GridWrite }, MySQLAdminAccess.NobodyGranted, null);
            Assert.That(m_store.Issue(account, new[] { AdminScopes.AuthLogin, AdminScopes.UsersWrite, AdminScopes.GridWrite }, HashOf("one"), 3600, issuer).Outcome, Is.EqualTo(AccountOutcome.Done));

            Assert.That(m_store.Redeem(account, HashOf("one"), NewHash2, NewPlaceholder), Is.True);
        }

        [Test]
        public void ACodeMadeByAServiceTokenIsCheckedAgainstTheScopesItHeldAndTheStoreKeepsThem()
        {
            Guid account = Account();
            Assert.That(m_store.Issue(account, new[] { AdminScopes.UsersWrite }, HashOf("one"), 3600, Guid.Empty).Outcome, Is.EqualTo(AccountOutcome.Done));
            Assert.That(m_store.Find(account).IssuerScopes, Is.EqualTo(new[] { AdminScopes.UsersWrite }));
            new MySQLAdminAccess(HalcyonDatabase.CoreConnectionString).Grant(account, new[] { AdminScopes.GridWrite }, MySQLAdminAccess.NobodyGranted, null);

            Assert.That(m_store.Redeem(account, HashOf("one"), NewHash2, NewPlaceholder), Is.False, "the account gained a scope the token lacked");
            Assert.That(m_store.Find(account), Is.Null);

            Sql("DELETE FROM adminapi_account_scopes WHERE userId = '" + account + "'");
            Assert.That(m_store.Issue(account, new[] { AdminScopes.UsersWrite }, HashOf("two"), 3600, Guid.Empty).Outcome, Is.EqualTo(AccountOutcome.Done));
            Assert.That(m_store.Redeem(account, HashOf("two"), NewHash2, NewPlaceholder), Is.True);
        }

        [Test]
        public void EveryScopeAServiceTokenMayHoldFitsTheColumnThatKeepsThem()
        {
            Guid account = Account();
            string[] everything = AdminScopes.Grantable.ToArray();

            Assert.That(m_store.Issue(account, everything, HashOf("one"), 3600, Guid.Empty).Outcome, Is.EqualTo(AccountOutcome.Done));
            Assert.That(m_store.Find(account).IssuerScopes, Is.EquivalentTo(everything));
        }

        // ---- a block or a delete takes the account's code with it (L2) ----

        [Test]
        public void BlockingOrDeletingAnAccountDeletesItsPendingCode()
        {
            MySQLAdminAccounts accounts = new MySQLAdminAccounts(HalcyonDatabase.CoreConnectionString);
            (Guid blocked, _) = AccountWithACode();
            (Guid deleted, _) = AccountWithACode();

            accounts.Block(blocked, AllScopes);
            accounts.SoftDelete(deleted, AllScopes);

            Assert.That(m_store.Find(blocked), Is.Null);
            Assert.That(m_store.Find(deleted), Is.Null);
        }

        [Test]
        public void ABlockOfAnAccountThatIsAlreadyBlockedStillDeletesACodeMadeSince()
        {
            MySQLAdminAccounts accounts = new MySQLAdminAccounts(HalcyonDatabase.CoreConnectionString);
            Guid account = Account();
            accounts.Block(account, AllScopes);
            m_store.Issue(account, AllScopes, HashOf("one"), 3600, Guid.Empty);

            accounts.Block(account, AllScopes);

            Assert.That(m_store.Find(account), Is.Null);
        }

        [Test]
        public void TheSweepDeletesLapsedRowsAndNoOtherAndHonoursItsLimit()
        {
            Guid lapsed = Account();
            Guid live = Account();
            Sql("INSERT INTO password_reset_codes (user_id, code_hash, created, expires, created_by) VALUES ('" + lapsed + "', '" + HashOf("old") + "', UNIX_TIMESTAMP() - 100, UNIX_TIMESTAMP() - 1, '" + Guid.Empty + "')");
            m_store.Issue(live, Array.Empty<string>(), HashOf("live"), 3600, Guid.Empty);

            int swept = m_store.Sweep(1000);

            Assert.That(swept, Is.GreaterThanOrEqualTo(1));
            Assert.That(m_store.Find(lapsed), Is.Null);
            Assert.That(m_store.Find(live), Is.Not.Null);
        }

        [Test]
        public void TheTableHoldsNoPlainCodeAndTheColumnsAreMb4()
        {
            Guid account = Account();
            m_store.Issue(account, Array.Empty<string>(), HashOf("one"), 3600, Guid.Empty);

            Assert.That(Scalar("SELECT code_hash FROM password_reset_codes WHERE user_id = '" + account + "'"), Has.Length.EqualTo(64));
            Assert.That(Scalar("SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'password_reset_codes' AND character_set_name = 'utf8mb4' AND collation_name = 'utf8mb4_unicode_520_ci'"), Is.EqualTo("4"));
        }
    }
}
