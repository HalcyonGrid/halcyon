using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Data.MySQL;
using Halcyon.Framework.Communications.Services;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The tables of the invitation codes (core upgrade 22, ADR 0051 decisions 5 and 15, brief 123 item C1 stage 3) against the real MySQL the integration tests share: a code is stored only as its hash; a use is
    /// one conditional statement, so however many sign-ups race for the last use exactly one has it (50 contenders, and 50 rounds of two); an expired, a revoked and a used-up code all fail; each use is recorded;
    /// the owner's choices (any number of uses or unlimited, any lifetime or none) hold; retiring and clearing act on the codes a filter names and on no others.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class SignUpInviteStoreTests
    {
        private SignUpInviteStore m_store;
        private Guid m_maker;
        private Guid m_other;

        [SetUp]
        public void SetUp()
        {
            m_store = new SignUpInviteStore(HalcyonDatabase.CoreConnectionString);
            m_maker = Guid.NewGuid();
            m_other = Guid.NewGuid();
        }

        [TearDown]
        public void TearDown()
        {
            foreach (Guid maker in new[] { m_maker, m_other })
            {
                Sql("DELETE FROM signup_invite_uses WHERE invite_id IN (SELECT id FROM signup_invites WHERE created_by = '" + maker + "')");
                Sql("DELETE FROM signup_invites WHERE created_by = '" + maker + "'");
            }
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

        private static long DbNow()
        {
            return long.Parse(Scalar("SELECT UNIX_TIMESTAMP()"));
        }

        private static string NewHash()
        {
            InviteCodes.TryNormalise(InviteCodes.Generate(), out string normalised);
            return InviteCodes.Hash(normalised);
        }

        /// <summary>A code with these settings; returns its id and its hash.</summary>
        private (Guid Id, string Hash) Make(Guid? maker = null, int? maxUses = 1, long? expires = null, string label = "", string forFirst = "", string forLast = "", long? created = null)
        {
            string hash = NewHash();
            Guid id = Guid.NewGuid();
            long now = DbNow();
            m_store.Make(new NewInvite(id, hash, maker ?? m_maker, created ?? now, expires ?? now + 7 * 86400, maxUses, label, forFirst, forLast));
            return (id, hash);
        }

        private InviteFilter Mine(InviteStateFilter state = InviteStateFilter.All, long? before = null)
        {
            return new InviteFilter(state, m_maker, before);
        }

        // What is stored

        [Test]
        public void ACodeIsStoredOnlyAsItsHashAndNothingInTheRowIsTheCode()
        {
            string code = InviteCodes.Generate();
            InviteCodes.TryNormalise(code, out string normalised);
            Guid id = Guid.NewGuid();

            m_store.Make(new NewInvite(id, InviteCodes.Hash(normalised), m_maker, DbNow(), 0, 1, "label", "", ""));

            string row = Scalar("SELECT CONCAT_WS('|', id, code_hash, created_by, created, expires, IFNULL(max_uses, 'NULL'), uses, revoked, label, for_first, for_last) FROM signup_invites WHERE id = '" + id + "'");
            Assert.That(row, Does.Contain(InviteCodes.Hash(normalised)));
            Assert.That(row, Does.Not.Contain(normalised).And.Not.Contain(code).And.Not.Contain(code.Replace("-", "")));
            Assert.That(Scalar("SELECT LENGTH(code_hash) FROM signup_invites WHERE id = '" + id + "'"), Is.EqualTo("64"));
        }

        [Test]
        public void TwoCodesCannotShareAHash()
        {
            (Guid _, string hash) = Make();

            Assert.Throws<MySqlException>(() => m_store.Make(new NewInvite(Guid.NewGuid(), hash, m_maker, DbNow(), 0, 1, "", "", "")));
        }

        [Test]
        public void TheTablesAreThereWithTheirKeys()
        {
            Assert.That(Scalar("SELECT COUNT(*) FROM information_schema.statistics WHERE table_schema = DATABASE() AND table_name = 'signup_invites' AND index_name = 'code_hash' AND non_unique = 0"), Is.EqualTo("1"), "a unique key on the hash");
            Assert.That(Scalar("SELECT GROUP_CONCAT(column_name ORDER BY seq_in_index) FROM information_schema.statistics WHERE table_schema = DATABASE() AND table_name = 'signup_invite_uses' AND index_name = 'PRIMARY'"), Is.EqualTo("invite_id,user_id"));
            Assert.That(Scalar("SELECT is_nullable FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'signup_invites' AND column_name = 'max_uses'"), Is.EqualTo("YES"), "NULL is unlimited");
        }

        // A use

        [Test]
        public void AUseTakesOneOfTheUsesAndIsRecorded()
        {
            (Guid id, string hash) = Make(maxUses: 3);
            Guid user = Guid.NewGuid();

            Guid? used = m_store.TryUse(hash, "", "");
            m_store.RecordUse(used.Value, user);

            Assert.That(used, Is.EqualTo(id));
            Assert.That(Scalar("SELECT uses FROM signup_invites WHERE id = '" + id + "'"), Is.EqualTo("1"));
            Assert.That(Scalar("SELECT CONCAT(invite_id, '|', user_id) FROM signup_invite_uses WHERE invite_id = '" + id + "'"), Is.EqualTo(id + "|" + user));
            Assert.That(long.Parse(Scalar("SELECT used FROM signup_invite_uses WHERE invite_id = '" + id + "'")), Is.EqualTo(DbNow()).Within(5), "when it happened, by the database's clock");
        }

        [Test]
        public void ACodeThatIsNotThereIsNotUsed()
        {
            Assert.That(m_store.TryUse(NewHash(), "", ""), Is.Null);
        }

        [Test]
        public void ARecordedUseOfTheSameAccountTwiceIsOneRecord()
        {
            (Guid id, string _) = Make(maxUses: 3);
            Guid user = Guid.NewGuid();

            m_store.RecordUse(id, user);
            m_store.RecordUse(id, user);

            Assert.That(Scalar("SELECT COUNT(*) FROM signup_invite_uses WHERE invite_id = '" + id + "'"), Is.EqualTo("1"));
        }

        [Test]
        public async Task TwoSignUpsRacingForTheLastUseOfASingleUseCodeHaveExactlyOneWinnerFiftyTimes()
        {
            for (int round = 0; round < 50; round++)
            {
                (Guid id, string hash) = Make(maxUses: 1);
                using ManualResetEventSlim go = new ManualResetEventSlim();
                Task<Guid?>[] contenders = Enumerable.Range(0, 2).Select(_ => Task.Run(() => { go.Wait(); return m_store.TryUse(hash, "", ""); })).ToArray();
                go.Set();
                Guid?[] results = await Task.WhenAll(contenders);

                Assert.That(results.Count(r => r != null), Is.EqualTo(1), "round " + round);
                Assert.That(Scalar("SELECT uses FROM signup_invites WHERE id = '" + id + "'"), Is.EqualTo("1"), "round " + round);
            }
        }

        [Test]
        public void ACodeBoundToANameServesExactlyThatSpellingAndNotTheColumnsCaseAndAccentFolding()
        {
            // Review L6: the comparison used the column's collation (utf8mb4_unicode_520_ci), so "Jose" served "JOS\u00c9" and "jose".
            (Guid id, string hash) = Make(maxUses: 1, forFirst: "Jose", forLast: "Smith");

            Assert.That(m_store.TryUse(hash, "JOS\u00c9", "Smith"), Is.Null, "an accent and a capital");
            Assert.That(m_store.TryUse(hash, "Jos\u00e9", "Smith"), Is.Null, "an accent");
            Assert.That(m_store.TryUse(hash, "jose", "smith"), Is.Null, "the case");
            Assert.That(m_store.TryUse(hash, "Jose", "SMITH"), Is.Null, "the case of the last name");
            Assert.That(Scalar("SELECT uses FROM signup_invites WHERE id = '" + id + "'"), Is.EqualTo("0"));
            Assert.That(m_store.TryUse(hash, "Jose", "Smith"), Is.EqualTo(id));
        }

        [Test]
        public void ACodeBoundToAComposedNameServesThatComposedNameAndTheNameIsNeverFoldedToItsBase()
        {
            (Guid id, string hash) = Make(maxUses: 2, forFirst: "Jos\u00e9", forLast: "M\u00fcller");

            Assert.That(m_store.TryUse(hash, "Jose", "Muller"), Is.Null);
            Assert.That(m_store.TryUse(hash, "Jos\u00e9", "M\u00fcller"), Is.EqualTo(id));
        }

        [Test]
        public async Task MakingWithinALimitIsOneConditionalStatementSoTwentyAtOnceMakeExactlyTheLimit()
        {
            // Review L7: counting the held codes and then making one let parallel calls exceed a resident's limit by the number of parallel calls.
            using ManualResetEventSlim go = new ManualResetEventSlim();
            Task<bool>[] contenders = Enumerable.Range(0, 20).Select(_ => Task.Run(() =>
            {
                go.Wait();
                long now = DbNow();
                return m_store.MakeWithinLimit(new NewInvite(Guid.NewGuid(), NewHash(), m_maker, now, now + 86400, 1, "", "", ""), 3);
            })).ToArray();
            go.Set();

            bool[] made = await Task.WhenAll(contenders);

            Assert.That(made.Count(m => m), Is.EqualTo(3));
            Assert.That(m_store.HeldBy(m_maker), Is.EqualTo(3));
            Assert.That(Scalar("SELECT COUNT(*) FROM signup_invites WHERE created_by = '" + m_maker + "'"), Is.EqualTo("3"));
        }

        [Test]
        public void MakingWithinALimitCountsOnlyUnusedLiveCodesOfTheMakerAndFreesTheSlotOfAnEndedOne()
        {
            long now = DbNow();
            (Guid first, string firstHash) = Make(maxUses: 1);
            Make(maker: m_other, maxUses: 1);

            Assert.That(m_store.MakeWithinLimit(new NewInvite(Guid.NewGuid(), NewHash(), m_maker, now, now + 86400, 1, "", "", ""), 2), Is.True);
            Assert.That(m_store.MakeWithinLimit(new NewInvite(Guid.NewGuid(), NewHash(), m_maker, now, now + 86400, 1, "", "", ""), 2), Is.False, "two held now: another maker's code is not counted");
            m_store.Revoke(first, null);
            Assert.That(m_store.MakeWithinLimit(new NewInvite(Guid.NewGuid(), NewHash(), m_maker, now, now + 86400, 1, "", "", ""), 2), Is.True, "a revoked code frees its slot");
            Assert.That(firstHash, Is.Not.Empty);
        }

        [Test]
        public void RevokingManyByIdStopsTheOnesThatCanStillBeUsedAndLeavesEndedAndOtherCodesAlone()
        {
            (Guid live, string liveHash) = Make();
            (Guid partly, string partlyHash) = Make(maxUses: 3);
            m_store.TryUse(partlyHash, "", "");
            (Guid usedUp, string usedUpHash) = Make(maxUses: 1);
            m_store.TryUse(usedUpHash, "", "");
            (Guid untouched, string untouchedHash) = Make();

            int revoked = m_store.RevokeMany(new[] { live, partly, usedUp, Guid.NewGuid() });

            Assert.That(revoked, Is.EqualTo(2));
            Assert.That(m_store.Find(live).State, Is.EqualTo(InviteState.Revoked));
            Assert.That(m_store.Find(partly).State, Is.EqualTo(InviteState.Revoked));
            Assert.That(m_store.Find(usedUp).State, Is.EqualTo(InviteState.UsedUp), "an ended code stays as it ended");
            Assert.That(m_store.Find(untouched).State, Is.EqualTo(InviteState.Live));
            Assert.That(m_store.RevokeMany(new[] { live, partly, usedUp }), Is.EqualTo(0), "safe to repeat");
            Assert.That(m_store.RevokeMany(Array.Empty<Guid>()), Is.EqualTo(0));
            Assert.That((liveHash, untouchedHash), Is.Not.EqualTo((string.Empty, string.Empty)));
        }

        [Test]
        public async Task FiftyAtOnceTakeExactlyTheUsesThereAre()
        {
            (Guid id, string hash) = Make(maxUses: 7);
            using ManualResetEventSlim go = new ManualResetEventSlim();
            Task<Guid?>[] contenders = Enumerable.Range(0, 50).Select(_ => Task.Run(() => { go.Wait(); return m_store.TryUse(hash, "", ""); })).ToArray();
            go.Set();

            Guid?[] results = await Task.WhenAll(contenders);

            Assert.That(results.Count(r => r != null), Is.EqualTo(7));
            Assert.That(Scalar("SELECT uses FROM signup_invites WHERE id = '" + id + "'"), Is.EqualTo("7"));
        }

        [Test]
        public async Task AnUnlimitedCodeTakesEveryUseItIsAsked()
        {
            (Guid id, string hash) = Make(maxUses: null);
            using ManualResetEventSlim go = new ManualResetEventSlim();
            Task<Guid?>[] contenders = Enumerable.Range(0, 50).Select(_ => Task.Run(() => { go.Wait(); return m_store.TryUse(hash, "", ""); })).ToArray();
            go.Set();

            Guid?[] results = await Task.WhenAll(contenders);

            Assert.That(results.Count(r => r != null), Is.EqualTo(50));
            Assert.That(Scalar("SELECT uses FROM signup_invites WHERE id = '" + id + "'"), Is.EqualTo("50"));
            Assert.That(Scalar("SELECT IFNULL(max_uses, 'NULL') FROM signup_invites WHERE id = '" + id + "'"), Is.EqualTo("NULL"));
            Assert.That(m_store.Find(id).State, Is.EqualTo(InviteState.PartlyUsed), "an unlimited code is never used up");
        }

        [Test]
        public void AUsedUpCodeFailsAndIsNotCountedPastItsUses()
        {
            (Guid id, string hash) = Make(maxUses: 2);

            Assert.That(m_store.TryUse(hash, "", ""), Is.Not.Null);
            Assert.That(m_store.TryUse(hash, "", ""), Is.Not.Null);
            Assert.That(m_store.TryUse(hash, "", ""), Is.Null);
            Assert.That(Scalar("SELECT uses FROM signup_invites WHERE id = '" + id + "'"), Is.EqualTo("2"));
            Assert.That(m_store.Find(id).State, Is.EqualTo(InviteState.UsedUp));
        }

        [Test]
        public void AnExpiredCodeFailsAndOneThatNeverExpiresDoesNot()
        {
            (Guid expired, string expiredHash) = Make(expires: DbNow() - 5);
            (Guid never, string neverHash) = Make(expires: 0, created: 1000);

            Assert.That(m_store.TryUse(expiredHash, "", ""), Is.Null);
            Assert.That(m_store.Find(expired).State, Is.EqualTo(InviteState.Expired));
            Assert.That(m_store.TryUse(neverHash, "", ""), Is.EqualTo(never));
            Assert.That(Scalar("SELECT uses FROM signup_invites WHERE id = '" + expired + "'"), Is.EqualTo("0"));
        }

        [Test]
        public void ARevokedCodeFails()
        {
            (Guid id, string hash) = Make(maxUses: 5);
            Assert.That(m_store.Revoke(id, null), Is.EqualTo(InviteRevokeResult.Revoked));

            Assert.That(m_store.TryUse(hash, "", ""), Is.Null);
            Assert.That(m_store.Find(id).State, Is.EqualTo(InviteState.Revoked));
        }

        [Test]
        public void ACodeForANameServesOnlyThatName()
        {
            (Guid id, string hash) = Make(forFirst: "Alice", forLast: "Jones");

            Assert.That(m_store.TryUse(hash, "Bob", "Jones"), Is.Null);
            Assert.That(m_store.TryUse(hash, "Alice", "Smith"), Is.Null);
            Assert.That(m_store.TryUse(hash, "", ""), Is.Null, "a name must be given");
            Assert.That(Scalar("SELECT uses FROM signup_invites WHERE id = '" + id + "'"), Is.EqualTo("0"), "a wrong name takes no use");
            Assert.That(m_store.TryUse(hash, "Alice", "Jones"), Is.EqualTo(id));
        }

        [Test]
        public void AGivenBackUseIsAvailableAgainAndNeverGoesBelowZero()
        {
            (Guid id, string hash) = Make(maxUses: 1);

            Assert.That(m_store.TryUse(hash, "", ""), Is.Not.Null);
            Assert.That(m_store.TryUse(hash, "", ""), Is.Null);
            m_store.GiveBack(id);
            Assert.That(m_store.TryUse(hash, "", ""), Is.Not.Null);
            m_store.GiveBack(id);
            m_store.GiveBack(id);
            Assert.That(Scalar("SELECT uses FROM signup_invites WHERE id = '" + id + "'"), Is.EqualTo("0"));
        }

        // One code

        [Test]
        public void RevokingStopsACodeOnceAndOnlyForItsMakerWhenAMakerIsGiven()
        {
            (Guid id, string _) = Make(maxUses: 5);

            Assert.That(m_store.Revoke(id, m_other), Is.EqualTo(InviteRevokeResult.NotFound), "another account's code is not found");
            Assert.That(m_store.Find(id).State, Is.EqualTo(InviteState.Live));
            Assert.That(m_store.Revoke(id, m_maker), Is.EqualTo(InviteRevokeResult.Revoked));
            Assert.That(m_store.Revoke(id, m_maker), Is.EqualTo(InviteRevokeResult.AlreadyEnded));
            Assert.That(m_store.Revoke(Guid.NewGuid(), null), Is.EqualTo(InviteRevokeResult.NotFound));
            Assert.That(long.Parse(Scalar("SELECT revoked FROM signup_invites WHERE id = '" + id + "'")), Is.EqualTo(DbNow()).Within(5));
        }

        [Test]
        public void AUsedUpOrExpiredCodeCannotBeRevokedAndIsReportedAsEnded()
        {
            (Guid usedUp, string hash) = Make(maxUses: 1);
            m_store.TryUse(hash, "", "");
            (Guid expired, string _) = Make(expires: DbNow() - 5);

            Assert.That(m_store.Revoke(usedUp, null), Is.EqualTo(InviteRevokeResult.AlreadyEnded));
            Assert.That(m_store.Revoke(expired, null), Is.EqualTo(InviteRevokeResult.AlreadyEnded));
        }

        [Test]
        public void ClearingOneEndedCodeDeletesItWithItsUsesAndAUsableCodeIsNotCleared()
        {
            (Guid usedUp, string hash) = Make(maxUses: 1);
            m_store.RecordUse(m_store.TryUse(hash, "", "").Value, Guid.NewGuid());
            (Guid live, string _) = Make();

            Assert.That(m_store.ClearOne(live, null), Is.EqualTo(InviteClearResult.StillUsable));
            Assert.That(m_store.ClearOne(usedUp, m_other), Is.EqualTo(InviteClearResult.NotFound), "not another maker's");
            Assert.That(m_store.ClearOne(usedUp, m_maker), Is.EqualTo(InviteClearResult.Cleared));

            Assert.That(m_store.Find(usedUp), Is.Null);
            Assert.That(Scalar("SELECT COUNT(*) FROM signup_invite_uses WHERE invite_id = '" + usedUp + "'"), Is.EqualTo("0"), "the record of who was invited goes with it");
            Assert.That(m_store.Find(live), Is.Not.Null);
            Assert.That(m_store.ClearOne(usedUp, null), Is.EqualTo(InviteClearResult.NotFound));
        }

        [Test]
        public void ARevokedCodeCanBeClearedByItsId()
        {
            (Guid id, string _) = Make();
            m_store.Revoke(id, null);

            Assert.That(m_store.ClearOne(id, null), Is.EqualTo(InviteClearResult.Cleared));
        }

        // The list: labels and counts, never a code

        [Test]
        public void TheListShowsLabelsAndCountsAndTheStateOfEachAndNothingToReadACodeFrom()
        {
            (Guid live, string _) = Make(label: "friends", maxUses: 5);
            (Guid partly, string partlyHash) = Make(maxUses: null);
            m_store.TryUse(partlyHash, "", "");
            (Guid usedUp, string usedUpHash) = Make(maxUses: 1);
            m_store.TryUse(usedUpHash, "", "");
            (Guid expired, string _) = Make(expires: DbNow() - 5);
            (Guid revoked, string _) = Make();
            m_store.Revoke(revoked, null);

            InvitePage page = m_store.List(Mine(), 50, null);

            Dictionary<Guid, InviteRow> rows = page.Items.ToDictionary(r => r.Id);
            Assert.That(rows.Count, Is.EqualTo(5));
            Assert.That((rows[live].State, rows[live].Label, rows[live].MaxUses, rows[live].Uses), Is.EqualTo((InviteState.Live, "friends", (int?)5, 0)));
            Assert.That((rows[partly].State, rows[partly].MaxUses, rows[partly].Uses), Is.EqualTo((InviteState.PartlyUsed, (int?)null, 1)));
            Assert.That(rows[usedUp].State, Is.EqualTo(InviteState.UsedUp));
            Assert.That(rows[expired].State, Is.EqualTo(InviteState.Expired));
            Assert.That(rows[revoked].State, Is.EqualTo(InviteState.Revoked));
            Assert.That(rows.Values.All(r => r.CreatedBy == m_maker));
            Assert.That(typeof(InviteRow).GetProperties().Select(p => p.Name), Has.None.Contains("Hash").And.None.EqualTo("Code"));
        }

        [TestCase(InviteStateFilter.Live, 1)]
        [TestCase(InviteStateFilter.PartlyUsed, 1)]
        [TestCase(InviteStateFilter.UsedUp, 1)]
        [TestCase(InviteStateFilter.Expired, 1)]
        [TestCase(InviteStateFilter.Revoked, 1)]
        [TestCase(InviteStateFilter.All, 5)]
        public void AListIsFilteredByState(InviteStateFilter state, int count)
        {
            MakeOneOfEach();

            Assert.That(m_store.List(Mine(state), 50, null).Items.Count, Is.EqualTo(count));
        }

        private void MakeOneOfEach()
        {
            Make(maxUses: 5);
            (Guid _, string partlyHash) = Make(maxUses: null);
            m_store.TryUse(partlyHash, "", "");
            (Guid _, string usedUpHash) = Make(maxUses: 1);
            m_store.TryUse(usedUpHash, "", "");
            Make(expires: DbNow() - 5);
            (Guid revoked, string _) = Make();
            m_store.Revoke(revoked, null);
        }

        [Test]
        public void AListIsFilteredByTheMakerAndByTheTimeItWasMadeAndPages()
        {
            long now = DbNow();
            for (int i = 0; i < 5; i++)
                Make(created: now - 1000 + i);
            Make(maker: m_other);

            Assert.That(m_store.List(Mine(), 50, null).Items.Count, Is.EqualTo(5), "only this maker's");
            Assert.That(m_store.List(Mine(before: now - 1000 + 2), 50, null).Items.Count, Is.EqualTo(2), "made before a time (not at it)");

            List<Guid> seen = new List<Guid>();
            string after = null;
            do
            {
                InvitePage page = m_store.List(Mine(), 2, after);
                Assert.That(page.Items.Count, Is.LessThanOrEqualTo(2));
                seen.AddRange(page.Items.Select(r => r.Id));
                after = page.Next;
            }
            while (after != null);
            Assert.That(seen, Is.Unique);
            Assert.That(seen.Count, Is.EqualTo(5));
        }

        [Test]
        public void HowManyUnusedLiveCodesAnAccountHoldsCountsNoUsedEndedOrRevokedOne()
        {
            Make();
            Make();
            (Guid _, string usedHash) = Make(maxUses: 5);
            m_store.TryUse(usedHash, "", "");
            Make(expires: DbNow() - 5);
            (Guid revoked, string _) = Make();
            m_store.Revoke(revoked, null);
            Make(maker: m_other);

            Assert.That(m_store.HeldBy(m_maker), Is.EqualTo(2));
        }

        // In bulk

        [Test]
        public void RetiringStopsEveryChosenCodeThatCanStillBeUsedPartlyUsedOnesIncludedAndTouchesNoOther()
        {
            (Guid live, string liveHash) = Make(maxUses: 5);
            (Guid partly, string partlyHash) = Make(maxUses: 5);
            m_store.TryUse(partlyHash, "", "");
            (Guid usedUp, string usedUpHash) = Make(maxUses: 1);
            m_store.TryUse(usedUpHash, "", "");
            (Guid expired, string _) = Make(expires: DbNow() - 5);
            (Guid other, string otherHash) = Make(maker: m_other);

            int retired = m_store.Retire(Mine());

            Assert.That(retired, Is.EqualTo(2));
            Assert.That(m_store.Find(live).State, Is.EqualTo(InviteState.Revoked));
            Assert.That(m_store.Find(partly).State, Is.EqualTo(InviteState.Revoked));
            Assert.That(m_store.Find(usedUp).State, Is.EqualTo(InviteState.UsedUp), "an ended code is left as it was");
            Assert.That(m_store.Find(expired).State, Is.EqualTo(InviteState.Expired));
            Assert.That(m_store.Find(other).State, Is.EqualTo(InviteState.Live), "another maker's code is not chosen");
            Assert.That(m_store.TryUse(liveHash, "", ""), Is.Null);
            Assert.That(m_store.Retire(Mine()), Is.EqualTo(0), "again: nothing left to stop");
        }

        [Test]
        public void RetiringByStateChoosesOnlyThatState()
        {
            (Guid live, string _) = Make(maxUses: 5);
            (Guid partly, string partlyHash) = Make(maxUses: 5);
            m_store.TryUse(partlyHash, "", "");

            Assert.That(m_store.Retire(Mine(InviteStateFilter.PartlyUsed)), Is.EqualTo(1));
            Assert.That(m_store.Find(live).State, Is.EqualTo(InviteState.Live));
            Assert.That(m_store.Retire(Mine(InviteStateFilter.UsedUp)), Is.EqualTo(0), "a state that cannot be used has nothing to stop");
            Assert.That(m_store.Retire(Mine(InviteStateFilter.Revoked)), Is.EqualTo(0));
        }

        [Test]
        public void RetiringBeforeATimeChoosesOnlyTheCodesMadeBeforeIt()
        {
            long now = DbNow();
            (Guid old, string _) = Make(created: now - 5000);
            (Guid recent, string _) = Make(created: now - 10);

            Assert.That(m_store.Retire(Mine(before: now - 100)), Is.EqualTo(1));
            Assert.That(m_store.Find(old).State, Is.EqualTo(InviteState.Revoked));
            Assert.That(m_store.Find(recent).State, Is.EqualTo(InviteState.Live));
        }

        [Test]
        public void ClearingDeletesTheChosenCodesThatCanNoLongerBeUsedWithTheirUsesAtOnceAndCountsBoth()
        {
            (Guid live, string _) = Make(maxUses: 5);
            (Guid partly, string partlyHash) = Make(maxUses: 5);
            m_store.RecordUse(m_store.TryUse(partlyHash, "", "").Value, Guid.NewGuid());
            (Guid usedUp, string usedUpHash) = Make(maxUses: 2);
            m_store.RecordUse(m_store.TryUse(usedUpHash, "", "").Value, Guid.NewGuid());
            m_store.RecordUse(m_store.TryUse(usedUpHash, "", "").Value, Guid.NewGuid());
            (Guid expired, string _) = Make(expires: DbNow() - 5);
            (Guid revoked, string _) = Make();
            m_store.Revoke(revoked, null);
            (Guid other, string otherHash) = Make(maker: m_other, expires: DbNow() - 5);

            InviteClearCount cleared = m_store.Clear(Mine());

            Assert.That(cleared, Is.EqualTo(new InviteClearCount(3, 2)), "the used-up, the expired and the revoked, with the two use records");
            Assert.That(m_store.Find(usedUp), Is.Null);
            Assert.That(m_store.Find(expired), Is.Null);
            Assert.That(m_store.Find(revoked), Is.Null);
            Assert.That(m_store.Find(live), Is.Not.Null, "a code that can be used is never cleared");
            Assert.That(m_store.Find(partly), Is.Not.Null, "nor a partly used one");
            Assert.That(m_store.Find(other), Is.Not.Null, "nor another maker's");
            Assert.That(Scalar("SELECT COUNT(*) FROM signup_invite_uses WHERE invite_id = '" + usedUp + "'"), Is.EqualTo("0"));
            Assert.That(Scalar("SELECT COUNT(*) FROM signup_invite_uses WHERE invite_id = '" + partly + "'"), Is.EqualTo("1"));
            Assert.That(m_store.Clear(Mine()), Is.EqualTo(new InviteClearCount(0, 0)));
        }

        [TestCase(InviteStateFilter.UsedUp, 1)]
        [TestCase(InviteStateFilter.Expired, 1)]
        [TestCase(InviteStateFilter.Revoked, 1)]
        [TestCase(InviteStateFilter.Live, 0)]
        [TestCase(InviteStateFilter.PartlyUsed, 0)]
        [TestCase(InviteStateFilter.All, 3)]
        public void ClearingByStateChoosesThatStateAndNeverACodeThatCanBeUsed(InviteStateFilter state, int cleared)
        {
            MakeOneOfEach();

            Assert.That(m_store.Clear(Mine(state)).Codes, Is.EqualTo(cleared));
            Assert.That(m_store.List(Mine(), 50, null).Items.Count, Is.EqualTo(5 - cleared));
        }

        [Test]
        public void ClearingBeforeATimeChoosesOnlyTheCodesMadeBeforeIt()
        {
            long now = DbNow();
            (Guid old, string _) = Make(created: now - 5000, expires: now - 10);
            (Guid recent, string _) = Make(created: now - 10, expires: now - 5);

            Assert.That(m_store.Clear(Mine(before: now - 100)).Codes, Is.EqualTo(1));
            Assert.That(m_store.Find(old), Is.Null);
            Assert.That(m_store.Find(recent), Is.Not.Null);
        }

        [Test]
        public void RetireThenClearGetsRidOfEveryCodeOfAMaker()
        {
            Make();
            (Guid _, string hash) = Make(maxUses: 3);
            m_store.RecordUse(m_store.TryUse(hash, "", "").Value, Guid.NewGuid());

            Assert.That(m_store.Retire(Mine()), Is.EqualTo(2));
            Assert.That(m_store.Clear(Mine()), Is.EqualTo(new InviteClearCount(2, 1)));
            Assert.That(m_store.List(Mine(), 50, null).Items, Is.Empty);
        }

        // The sweep

        [Test]
        public void TheSweepDeletesCodesThatEndedLongEnoughAgoWithTheirUsesAndNoOtherAndIsSafeToRepeat()
        {
            long now = DbNow();
            const int Day = 86400;
            (Guid oldExpired, string _) = Make(created: now - 200 * Day, expires: now - 100 * Day);
            (Guid recentExpired, string _) = Make(created: now - 20 * Day, expires: now - 10 * Day);
            (Guid oldRevoked, string _) = Make(created: now - 200 * Day);
            Sql("UPDATE signup_invites SET revoked = " + (now - 95 * Day) + " WHERE id = '" + oldRevoked + "'");
            (Guid oldUsedUp, string usedUpHash) = Make(created: now - 200 * Day, maxUses: 1, expires: 0);
            m_store.TryUse(usedUpHash, "", "");
            m_store.RecordUse(oldUsedUp, Guid.NewGuid());
            Sql("UPDATE signup_invite_uses SET used = " + (now - 120 * Day) + " WHERE invite_id = '" + oldUsedUp + "'");
            (Guid recentUsedUp, string recentHash) = Make(created: now - 200 * Day, maxUses: 1, expires: 0);
            m_store.TryUse(recentHash, "", "");
            m_store.RecordUse(recentUsedUp, Guid.NewGuid());
            (Guid live, string _) = Make(created: now - 200 * Day, expires: 0);

            InviteClearCount swept = m_store.Sweep(90, 1000);

            Assert.That(swept.Codes, Is.GreaterThanOrEqualTo(3), "at least this test's three (another test's old codes may go too)");
            Assert.That(m_store.Find(oldExpired), Is.Null);
            Assert.That(m_store.Find(oldRevoked), Is.Null);
            Assert.That(m_store.Find(oldUsedUp), Is.Null);
            Assert.That(Scalar("SELECT COUNT(*) FROM signup_invite_uses WHERE invite_id = '" + oldUsedUp + "'"), Is.EqualTo("0"));
            Assert.That(m_store.Find(recentExpired), Is.Not.Null, "ended 10 days ago: the history is kept for 90");
            Assert.That(m_store.Find(recentUsedUp), Is.Not.Null);
            Assert.That(Scalar("SELECT COUNT(*) FROM signup_invite_uses WHERE invite_id = '" + recentUsedUp + "'"), Is.EqualTo("1"));
            Assert.That(m_store.Find(live), Is.Not.Null, "a code that can still be used is never swept, however old");
            Assert.That(m_store.Sweep(90, 1000).Codes, Is.GreaterThanOrEqualTo(0));
            Assert.That(m_store.Find(recentExpired), Is.Not.Null);
        }

        [Test]
        public void TheSweepDeletesAtMostTheLimitItIsGiven()
        {
            long now = DbNow();
            for (int i = 0; i < 4; i++)
                Make(created: now - 300 * 86400, expires: now - 200 * 86400);

            Assert.That(m_store.Sweep(90, 2).Codes, Is.LessThanOrEqualTo(2));
        }
    }
}
