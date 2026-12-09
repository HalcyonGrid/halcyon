using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Data.MySQL;
using Halcyon.Framework.Communications.Services;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The table of the approval queue (core upgrade 23, ADR 0051 decisions 6 and 15, brief 123 item C1 stage 4) against the real MySQL the integration tests share: an application is stored as the hash of its code, with no
    /// password and no address; two live applications cannot hold the same name or a look-alike (20 at once, one wins), a lapsed one holds nothing, and a read ignores a lapsed row before the sweep runs; the cap on the
    /// queue is one conditional statement; an approval or a rejection is one conditional update, safe to repeat; the sweep deletes the lapsed and no other.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class SignUpApplicationStoreTests
    {
        private SignUpApplicationStore m_store;
        private readonly List<string> m_names = new List<string>();

        [SetUp]
        public void SetUp()
        {
            m_store = new SignUpApplicationStore(HalcyonDatabase.CoreConnectionString);
        }

        [TearDown]
        public void TearDown()
        {
            foreach (string name in m_names)
                Sql("DELETE FROM signup_applications WHERE first_name = '" + name + "'");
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

        private static string RandomHash()
        {
            return Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        }

        private string UniqueName()
        {
            // First names in these tests are unique, so that a clean-up can find its own rows and nobody else's.
            string name = "T" + Convert.ToHexString(RandomNumberGenerator.GetBytes(8));
            m_names.Add(name);
            return name;
        }

        private NewApplication New(string first = null, string keyA = null, string keyB = null, string note = "a note", long lifetime = 14 * 86400, string hash = null)
        {
            string name = first ?? UniqueName();
            if (first != null && !m_names.Contains(first))
                m_names.Add(first);
            return new NewApplication(Guid.NewGuid(), hash ?? RandomHash(), name, "Jones", keyA ?? RandomHash(), keyB ?? RandomHash(), note, lifetime);
        }

        private static long DbNow()
        {
            return long.Parse(Scalar("SELECT UNIX_TIMESTAMP()"));
        }

        // What is stored

        [Test]
        public void AnApplicationIsStoredAsTheHashOfItsCodeWithTheNameAndTheNoteAndNothingElse()
        {
            NewApplication a = New(note: "Hello, I would like to join.");

            Assert.That(m_store.Apply(a, 100000), Is.EqualTo(ApplicationApplyResult.Stored));

            Assert.That(Scalar("SELECT CONCAT_WS('|', id, code_hash, first_name, last_name, key_a, key_b, note, state) FROM signup_applications WHERE id = '" + a.Id + "'"),
                Is.EqualTo(string.Join("|", a.Id, a.CodeHash, a.FirstName, "Jones", a.KeyA, a.KeyB, "Hello, I would like to join.", "1")));
            Assert.That(Scalar("SELECT LENGTH(code_hash) FROM signup_applications WHERE id = '" + a.Id + "'"), Is.EqualTo("64"));
            Assert.That(long.Parse(Scalar("SELECT applied FROM signup_applications WHERE id = '" + a.Id + "'")), Is.EqualTo(DbNow()).Within(5), "by the database's clock");
            Assert.That(long.Parse(Scalar("SELECT expires - applied FROM signup_applications WHERE id = '" + a.Id + "'")), Is.EqualTo(14 * 86400));
            Assert.That(Scalar("SELECT GROUP_CONCAT(column_name ORDER BY ordinal_position) FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'signup_applications'"),
                Is.EqualTo("id,code_hash,first_name,last_name,key_a,key_b,note,applied,expires,state,decided,decided_by"), "no password column, no address column");
        }

        [Test]
        public void ANoteOfSupplementaryCharactersIsStoredAsTyped()
        {
            string note = "Hi \U0001F600 田中  " + new string('x', 20) + "\ttab";
            NewApplication a = New(note: note);

            m_store.Apply(a, 100000);

            Assert.That(Scalar("SELECT note FROM signup_applications WHERE id = '" + a.Id + "'"), Is.EqualTo(note));
        }

        [Test]
        public void TheTableIsThereWithItsKeys()
        {
            foreach (string key in new[] { "code_hash", "key_a", "key_b" })
            {
                Assert.That(Scalar("SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema = DATABASE() AND table_name = 'signup_applications' AND index_name = '" + key + "' AND non_unique = 0"), Is.EqualTo("1"), "a unique key on " + key);
            }
        }

        // One name, one live application

        [Test]
        public void ASecondLiveApplicationForTheSameKeysIsRefused()
        {
            string keyA = RandomHash();
            string keyB = RandomHash();
            Assert.That(m_store.Apply(New(keyA: keyA, keyB: keyB), 100000), Is.EqualTo(ApplicationApplyResult.Stored));

            Assert.That(m_store.Apply(New(keyA: keyA, keyB: keyB), 100000), Is.EqualTo(ApplicationApplyResult.NameHeld));
            Assert.That(m_store.Apply(New(keyA: keyA, keyB: RandomHash()), 100000), Is.EqualTo(ApplicationApplyResult.NameHeld), "one shared key is a look-alike");
            Assert.That(m_store.Apply(New(keyA: RandomHash(), keyB: keyB), 100000), Is.EqualTo(ApplicationApplyResult.NameHeld));
        }

        [Test]
        public void AKeyHeldInTheOtherColumnIsAlsoALookAlike()
        {
            string x = RandomHash();
            string y = RandomHash();
            Assert.That(m_store.Apply(New(keyA: x, keyB: y), 100000), Is.EqualTo(ApplicationApplyResult.Stored));

            Assert.That(m_store.Apply(New(keyA: y, keyB: RandomHash()), 100000), Is.EqualTo(ApplicationApplyResult.NameHeld));
            Assert.That(m_store.Apply(New(keyA: RandomHash(), keyB: x), 100000), Is.EqualTo(ApplicationApplyResult.NameHeld));
        }

        [Test]
        public async Task TwentyAtOnceForOneNameHaveExactlyOneWinnerEachRoundTenTimes()
        {
            for (int round = 0; round < 10; round++)
            {
                string keyA = RandomHash();
                string keyB = RandomHash();
                using ManualResetEventSlim go = new ManualResetEventSlim();
                Task<ApplicationApplyResult>[] contenders = Enumerable.Range(0, 20).Select(_ => Task.Run(() => { go.Wait(); return m_store.Apply(New(keyA: keyA, keyB: keyB), 100000); })).ToArray();
                go.Set();

                ApplicationApplyResult[] results = await Task.WhenAll(contenders);

                Assert.That(results.Count(r => r == ApplicationApplyResult.Stored), Is.EqualTo(1), "round " + round);
                Assert.That(results.Count(r => r == ApplicationApplyResult.NameHeld), Is.EqualTo(19), "round " + round);
            }
        }

        [Test]
        public void ALapsedApplicationHoldsNothingAndIsReplacedByANewOne()
        {
            string keyA = RandomHash();
            string keyB = RandomHash();
            NewApplication old = New(keyA: keyA, keyB: keyB, lifetime: 1);
            m_store.Apply(old, 100000);
            Sql("UPDATE signup_applications SET expires = UNIX_TIMESTAMP() - 5 WHERE id = '" + old.Id + "'");

            Assert.That(m_store.Apply(New(keyA: keyA, keyB: keyB), 100000), Is.EqualTo(ApplicationApplyResult.Stored), "the unique keys are not held by a row that lapsed");
            Assert.That(Scalar("SELECT COUNT(*) FROM signup_applications WHERE id = '" + old.Id + "'"), Is.EqualTo("0"));
        }

        [Test]
        public void ARejectedApplicationKeepsHoldingTheNameUntilItLapses()
        {
            string keyA = RandomHash();
            NewApplication rejected = New(keyA: keyA);
            m_store.Apply(rejected, 100000);
            m_store.Reject(rejected.Id, Guid.NewGuid(), 7 * 86400);

            Assert.That(m_store.Apply(New(keyA: keyA), 100000), Is.EqualTo(ApplicationApplyResult.NameHeld));
        }

        // Lapsed rows are ignored by every read

        [Test]
        public void AReadIgnoresALapsedRowBeforeTheSweepRuns()
        {
            NewApplication a = New();
            m_store.Apply(a, 100000);
            Sql("UPDATE signup_applications SET expires = UNIX_TIMESTAMP() - 5 WHERE id = '" + a.Id + "'");

            Assert.That(m_store.FindByCodeHash(a.CodeHash), Is.Null);
            Assert.That(m_store.Find(a.Id), Is.Null);
            Assert.That(m_store.CodeHashOf(a.Id), Is.Null);
            Assert.That(m_store.List(ApplicationStateFilter.All, 1000, null).Items.Select(i => i.Id), Does.Not.Contain(a.Id));
            Assert.That(m_store.Approve(a.Id, Guid.NewGuid(), 86400), Is.EqualTo(ApplicationDecideResult.NotFound));
            Assert.That(m_store.Reject(a.Id, Guid.NewGuid(), 86400), Is.EqualTo(ApplicationDecideResult.NotFound));
            Assert.That(Scalar("SELECT state FROM signup_applications WHERE id = '" + a.Id + "'"), Is.EqualTo("1"), "and changed nothing");
        }

        [Test]
        public void ALapsedWaitingOneIsNotCountedAgainstTheCap()
        {
            NewApplication a = New();
            m_store.Apply(a, 100000);
            int before = m_store.PendingCount();
            Sql("UPDATE signup_applications SET expires = UNIX_TIMESTAMP() - 5 WHERE id = '" + a.Id + "'");

            Assert.That(m_store.PendingCount(), Is.EqualTo(before - 1));
        }

        [Test]
        public void TheSweepDeletesTheLapsedAndNoOther()
        {
            NewApplication lapsed = New();
            NewApplication waiting = New();
            NewApplication approved = New();
            m_store.Apply(lapsed, 100000);
            m_store.Apply(waiting, 100000);
            m_store.Apply(approved, 100000);
            m_store.Approve(approved.Id, Guid.NewGuid(), 14 * 86400);
            Sql("UPDATE signup_applications SET expires = UNIX_TIMESTAMP() - 5 WHERE id = '" + lapsed.Id + "'");

            int swept = m_store.Sweep(10000);

            Assert.That(swept, Is.GreaterThanOrEqualTo(1));
            Assert.That(Scalar("SELECT COUNT(*) FROM signup_applications WHERE id = '" + lapsed.Id + "'"), Is.EqualTo("0"));
            Assert.That(m_store.Find(waiting.Id), Is.Not.Null);
            Assert.That(m_store.Find(approved.Id), Is.Not.Null);
            Assert.That(Scalar("SELECT COUNT(*) FROM signup_applications WHERE expires <= UNIX_TIMESTAMP()"), Is.EqualTo("0"), "nothing lapsed is left");
        }

        [Test]
        public void TheSweepIsLimited()
        {
            Sql("DELETE FROM signup_applications WHERE expires <= UNIX_TIMESTAMP()");
            for (int i = 0; i < 3; i++)
            {
                NewApplication a = New();
                m_store.Apply(a, 100000);
                Sql("UPDATE signup_applications SET expires = UNIX_TIMESTAMP() - 5 WHERE id = '" + a.Id + "'");
            }

            Assert.That(m_store.Sweep(2), Is.EqualTo(2));
            Assert.That(m_store.Sweep(2), Is.EqualTo(1));
        }

        // The cap

        [Test]
        public void TheCapIsOneConditionalStatement()
        {
            int pending = m_store.PendingCount();

            Assert.That(m_store.Apply(New(), pending + 1), Is.EqualTo(ApplicationApplyResult.Stored));
            Assert.That(m_store.Apply(New(), pending + 1), Is.EqualTo(ApplicationApplyResult.Full));
            Assert.That(m_store.PendingCount(), Is.EqualTo(pending + 1));
        }

        [Test]
        public async Task TheCapHoldsWhenManyApplyAtOnce()
        {
            int pending = m_store.PendingCount();
            using ManualResetEventSlim go = new ManualResetEventSlim();
            Task<ApplicationApplyResult>[] contenders = Enumerable.Range(0, 12).Select(_ => Task.Run(() => { go.Wait(); return m_store.Apply(New(), pending + 3); })).ToArray();
            go.Set();

            ApplicationApplyResult[] results = await Task.WhenAll(contenders);

            Assert.That(results.Count(r => r == ApplicationApplyResult.Stored), Is.LessThanOrEqualTo(3), "never past the cap");
            Assert.That(results.Count(r => r == ApplicationApplyResult.Stored), Is.GreaterThanOrEqualTo(1));
            Assert.That(m_store.PendingCount(), Is.LessThanOrEqualTo(pending + 3));
        }

        [Test]
        public void AnApprovedOrRejectedApplicationIsNotWaitingAndIsNotCounted()
        {
            NewApplication a = New();
            m_store.Apply(a, 100000);
            int pending = m_store.PendingCount();

            m_store.Approve(a.Id, Guid.NewGuid(), 86400);

            Assert.That(m_store.PendingCount(), Is.EqualTo(pending - 1));
        }

        // Deciding

        [Test]
        public void ApprovingIsOneConditionalUpdateAndSafeToRepeat()
        {
            NewApplication a = New();
            m_store.Apply(a, 100000);
            Guid by = Guid.NewGuid();

            Assert.That(m_store.Approve(a.Id, by, 14 * 86400), Is.EqualTo(ApplicationDecideResult.Decided));
            Assert.That(m_store.Approve(a.Id, Guid.NewGuid(), 14 * 86400), Is.EqualTo(ApplicationDecideResult.AlreadyDecided));
            Assert.That(m_store.Reject(a.Id, Guid.NewGuid(), 7 * 86400), Is.EqualTo(ApplicationDecideResult.Conflict));

            ApplicationRow row = m_store.Find(a.Id);
            Assert.That((row.State, row.DecidedBy), Is.EqualTo((ApplicationState.Approved, (Guid?)by)), "the first decision stands");
            Assert.That(row.Decided, Is.EqualTo(DbNow()).Within(5));
            Assert.That(row.Expires - row.Decided, Is.EqualTo(14 * 86400), "an approved application may be finished for as long again");
        }

        [Test]
        public async Task TwoOperatorsDecidingAtOnceHaveOneDecision()
        {
            NewApplication a = New();
            m_store.Apply(a, 100000);
            using ManualResetEventSlim go = new ManualResetEventSlim();
            Task<ApplicationDecideResult> approve = Task.Run(() => { go.Wait(); return m_store.Approve(a.Id, Guid.NewGuid(), 86400); });
            Task<ApplicationDecideResult> reject = Task.Run(() => { go.Wait(); return m_store.Reject(a.Id, Guid.NewGuid(), 86400); });
            go.Set();

            ApplicationDecideResult[] results = await Task.WhenAll(approve, reject);

            Assert.That(results, Is.EquivalentTo(new[] { ApplicationDecideResult.Decided, ApplicationDecideResult.Conflict }));
        }

        [Test]
        public void RejectingKeepsItForTheTimeGiven()
        {
            NewApplication a = New();
            m_store.Apply(a, 100000);

            Assert.That(m_store.Reject(a.Id, Guid.NewGuid(), 7 * 86400), Is.EqualTo(ApplicationDecideResult.Decided));
            Assert.That(m_store.Reject(a.Id, Guid.NewGuid(), 7 * 86400), Is.EqualTo(ApplicationDecideResult.AlreadyDecided));

            ApplicationRow row = m_store.Find(a.Id);
            Assert.That((row.State, row.Expires - row.Decided), Is.EqualTo((ApplicationState.Rejected, 7 * 86400L)));
        }

        [Test]
        public void RejectingWaitingOnesByAFilterIsOneConditionalUpdateThatTouchesOnlyWaitingOnesInTheFilter()
        {
            // Review M1: the bulk rejection. Names are unique per test row so that this test's rows are the only ones it can touch (the table is shared).
            long now = DbNow();
            NewApplication old = New();
            NewApplication recent = New();
            NewApplication approved = New();
            foreach (NewApplication a in new[] { old, recent, approved })
                Assert.That(m_store.Apply(a, 100000), Is.EqualTo(ApplicationApplyResult.Stored));
            Sql("UPDATE signup_applications SET applied = " + (now - 1000) + " WHERE id = '" + old.Id + "'");
            Sql("UPDATE signup_applications SET applied = " + (now - 100) + " WHERE id IN ('" + recent.Id + "', '" + approved.Id + "')");
            m_store.Approve(approved.Id, Guid.NewGuid(), 86400);
            Guid by = Guid.NewGuid();

            IReadOnlyList<Guid> rejected = m_store.RejectWaiting(new ApplicationFilter(ApplicationStateFilter.Waiting, AppliedBefore: now - 500, AppliedAfter: now - 5000), by, 7 * 86400, 100);

            Assert.That(rejected, Is.EqualTo(new[] { old.Id }));
            ApplicationRow row = m_store.Find(old.Id);
            Assert.That((row.State, row.DecidedBy, row.Expires - row.Decided), Is.EqualTo((ApplicationState.Rejected, (Guid?)by, 7 * 86400L)));
            Assert.That(m_store.Find(recent.Id).State, Is.EqualTo(ApplicationState.Waiting));
            Assert.That(m_store.Find(approved.Id).State, Is.EqualTo(ApplicationState.Approved));
            Assert.That(m_store.RejectWaiting(new ApplicationFilter(ApplicationStateFilter.Waiting, AppliedBefore: now - 500, AppliedAfter: now - 5000), by, 7 * 86400, 100), Is.Empty, "safe to repeat");
        }

        [Test]
        public void ABulkRejectionTakesAtMostTheLimitAtATimeAndTheRestFollowOnTheNextCall()
        {
            NewApplication[] all = Enumerable.Range(0, 5).Select(_ => New()).ToArray();
            foreach (NewApplication a in all)
                m_store.Apply(a, 100000);
            // A window of its own (the table is shared with other tests): these five are the only rows applied at that second.
            long at = DbNow() - 777777;
            foreach (NewApplication a in all)
                Sql("UPDATE signup_applications SET applied = " + at + " WHERE id = '" + a.Id + "'");
            ApplicationFilter mine = new ApplicationFilter(ApplicationStateFilter.Waiting, AppliedBefore: at + 1, AppliedAfter: at - 1);
            Guid by = Guid.NewGuid();

            IReadOnlyList<Guid> first = m_store.RejectWaiting(mine, by, 86400, 2);

            Assert.That(first.Count, Is.EqualTo(2));
            Assert.That(all.Count(a => m_store.Find(a.Id).State == ApplicationState.Rejected), Is.EqualTo(2));
            Assert.That(m_store.RejectWaiting(mine, by, 86400, 2).Count, Is.EqualTo(2));
            Assert.That(m_store.RejectWaiting(mine, by, 86400, 2).Count, Is.EqualTo(1));
            Assert.That(m_store.RejectWaiting(mine, by, 86400, 2), Is.Empty);
            Assert.That(all.All(a => m_store.Find(a.Id).State == ApplicationState.Rejected), Is.True);
        }

        [Test]
        public void ADecisionAboutNoOneIsNotFound()
        {
            Assert.That(m_store.Approve(Guid.NewGuid(), Guid.NewGuid(), 86400), Is.EqualTo(ApplicationDecideResult.NotFound));
            Assert.That(m_store.Reject(Guid.NewGuid(), Guid.NewGuid(), 86400), Is.EqualTo(ApplicationDecideResult.NotFound));
        }

        // Reading

        [Test]
        public void TheCodesHashIsFoundAndNoOtherHashIs()
        {
            NewApplication a = New();
            m_store.Apply(a, 100000);

            ApplicationRow found = m_store.FindByCodeHash(a.CodeHash);

            Assert.That((found.Id, found.FirstName, found.LastName, found.State), Is.EqualTo((a.Id, a.FirstName, "Jones", ApplicationState.Waiting)));
            Assert.That(m_store.FindByCodeHash(RandomHash()), Is.Null);
            Assert.That(m_store.CodeHashOf(a.Id), Is.EqualTo(a.CodeHash));
        }

        [Test]
        public void TheListIsOldestFirstByStateAndPagesWithACursor()
        {
            NewApplication one = New();
            NewApplication two = New();
            NewApplication three = New();
            m_store.Apply(one, 100000);
            m_store.Apply(two, 100000);
            m_store.Apply(three, 100000);
            Sql("UPDATE signup_applications SET applied = applied - 300 WHERE id = '" + one.Id + "'");
            Sql("UPDATE signup_applications SET applied = applied - 200 WHERE id = '" + two.Id + "'");
            Sql("UPDATE signup_applications SET applied = applied - 100 WHERE id = '" + three.Id + "'");
            m_store.Reject(two.Id, Guid.NewGuid(), 86400);
            HashSet<Guid> mine = new HashSet<Guid> { one.Id, two.Id, three.Id };

            Guid[] waiting = AllOf(ApplicationStateFilter.Waiting).Where(mine.Contains).ToArray();
            Guid[] rejected = AllOf(ApplicationStateFilter.Rejected).Where(mine.Contains).ToArray();
            Guid[] all = AllOf(ApplicationStateFilter.All).Where(mine.Contains).ToArray();

            Assert.That(waiting, Is.EqualTo(new[] { one.Id, three.Id }));
            Assert.That(rejected, Is.EqualTo(new[] { two.Id }));
            Assert.That(all, Is.EqualTo(new[] { one.Id, two.Id, three.Id }));
        }

        private Guid[] AllOf(ApplicationStateFilter state)
        {
            List<Guid> ids = new List<Guid>();
            string after = null;
            do
            {
                ApplicationPage page = m_store.List(state, 2, after);
                ids.AddRange(page.Items.Select(i => i.Id));
                after = page.Next;
            }
            while (after != null);
            return ids.ToArray();
        }

        [Test]
        public void ADeleteRemovesOneApplicationAndSaysSo()
        {
            NewApplication a = New();
            m_store.Apply(a, 100000);

            Assert.That(m_store.Delete(a.Id), Is.True);
            Assert.That(m_store.Delete(a.Id), Is.False);
            Assert.That(m_store.Find(a.Id), Is.Null);
        }

        [Test]
        public void ADeletedApplicationsKeysAreFreeAgain()
        {
            string keyA = RandomHash();
            NewApplication a = New(keyA: keyA);
            m_store.Apply(a, 100000);
            m_store.Delete(a.Id);

            Assert.That(m_store.Apply(New(keyA: keyA), 100000), Is.EqualTo(ApplicationApplyResult.Stored));
        }
    }
}
