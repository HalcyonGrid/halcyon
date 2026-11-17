using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.ImBridge.Data;
using NUnit.Framework;

namespace Halcyon.ImBridge.Tests
{
    /// <summary>
    /// The two sweeps every copy runs (brief 41 decisions 6 and 11, stage 1 items 6 and 7): a pending row older than its invite plus two minutes is deleted and the account name is free
    /// again; an active link whose avatar's account is blocked, or gone, is revoked, and the bridge says so in the log with the id and nothing else. Both are idempotent, so any number of
    /// copies may run them, and neither touches a link that is not in the state it is looking for.
    /// </summary>
    [TestFixture]
    public class LinkSweeperTests
    {
        private ManualTimeProvider m_clock;
        private FakeImStore m_store;

        [SetUp]
        public void SetUp()
        {
            m_clock = new ManualTimeProvider();
            m_store = new FakeImStore(m_clock);
        }

        private long Now { get { return m_clock.GetUtcNow().ToUnixTimeSeconds(); } }

        [Test]
        public async Task AnExpiredPendingRowIsDeletedOnlyAfterTheInviteAndTwoMinutesAndTheNameIsFreed()
        {
            Guid early = Guid.NewGuid(), late = Guid.NewGuid();
            m_store.AddPending(early, "a-early000", Now - 121);
            m_store.AddPending(late, "a-late0000", Now - 119);
            LinkSweeper sweeper = new LinkSweeper(m_store);

            (int deleted, int revoked) = await sweeper.RunOnceAsync(CancellationToken.None);

            Assert.That((deleted, revoked), Is.EqualTo((1, 0)));
            Assert.That(m_store.LinksByAccount.Keys, Is.EquivalentTo(new[] { "a-late0000" }));
            Assert.That((await m_store.TryCreatePendingAsync(Guid.NewGuid(), "a-early000", 600, CancellationToken.None)).Outcome, Is.EqualTo(PendingOutcome.Created), "the name is free");

            m_clock.Advance(TimeSpan.FromSeconds(10));
            Assert.That((await sweeper.RunOnceAsync(CancellationToken.None)).Deleted, Is.EqualTo(1), "the second becomes old enough");
        }

        [Test]
        public async Task AnActiveOrRevokedLinkIsNeverDeletedByThePendingSweepWhateverItsInviteTimeSays()
        {
            m_store.LinksByAccount["a-active00"] = new ImLink(Guid.NewGuid(), "a-active00", LinkState.Active, 1, 2, null, 1);
            m_store.LinksByAccount["a-revoked0"] = new ImLink(Guid.NewGuid(), "a-revoked0", LinkState.Revoked, 1, 2, null, 1);
            m_store.Accounts[m_store.LinksByAccount["a-active00"].AvatarId] = new AccountInfo(m_store.LinksByAccount["a-active00"].AvatarId, "A", "B", false);

            (int deleted, int revoked) = await new LinkSweeper(m_store).RunOnceAsync(CancellationToken.None);

            Assert.That((deleted, revoked), Is.EqualTo((0, 0)));
            Assert.That(m_store.LinksByAccount.Keys, Is.EquivalentTo(new[] { "a-active00", "a-revoked0" }));
        }

        [Test]
        public async Task AnActiveLinkOfABlockedOrMissingAccountIsRevokedAndAnOrdinaryOneIsNot()
        {
            Guid fine = Guid.NewGuid(), blocked = Guid.NewGuid(), gone = Guid.NewGuid();
            m_store.AddActiveLink(fine, "a-fine0000");
            m_store.AddActiveLink(blocked, "a-blocked0");
            m_store.AddActiveLink(gone, "a-gone0000");
            m_store.Accounts[fine] = new AccountInfo(fine, "F", "Ine", false);
            m_store.Accounts[blocked] = new AccountInfo(blocked, "B", "Locked", true);

            using (Halcyon.ServiceHost.Tests.Contract.LogCapture log = new Halcyon.ServiceHost.Tests.Contract.LogCapture())
            {
                (int deleted, int revoked) = await new LinkSweeper(m_store).RunOnceAsync(CancellationToken.None);

                Assert.That((deleted, revoked), Is.EqualTo((0, 2)));
                Assert.That(m_store.LinkOf(fine).State, Is.EqualTo(LinkState.Active));
                Assert.That(m_store.LinkOf(blocked).State, Is.EqualTo(LinkState.Revoked));
                Assert.That(m_store.LinkOf(gone).State, Is.EqualTo(LinkState.Revoked));

                string text = log.Text();
                Assert.That(text, Does.Contain(blocked.ToString()).And.Contain(gone.ToString()), "the id is logged");
                Assert.That(text, Does.Not.Contain("Locked").And.Not.Contain("a-blocked0").And.Not.Contain("a-gone0000"));
            }
        }

        [Test]
        public async Task SweepingTwiceOrFromTwoCopiesRevokesAndDeletesEachRowOnce()
        {
            Guid blocked = Guid.NewGuid();
            m_store.AddActiveLink(blocked, "a-blocked0");
            m_store.Accounts[blocked] = new AccountInfo(blocked, "B", "Locked", true);
            m_store.AddPending(Guid.NewGuid(), "a-old00000", Now - 1000);

            Task<(int Deleted, int Revoked)>[] copies = { new LinkSweeper(m_store).RunOnceAsync(CancellationToken.None), new LinkSweeper(m_store).RunOnceAsync(CancellationToken.None) };
            (int, int)[] results = await Task.WhenAll(copies);
            (int Deleted, int Revoked) again = await new LinkSweeper(m_store).RunOnceAsync(CancellationToken.None);

            Assert.That(results.Sum(r => r.Item1), Is.EqualTo(1));
            Assert.That(results.Sum(r => r.Item2), Is.EqualTo(1));
            Assert.That(again, Is.EqualTo((0, 0)));
        }

        [Test]
        public async Task TheBlockedSweepWalksAllActiveLinksInBatchesAcrossPasses()
        {
            Guid[] avatars = Enumerable.Range(0, 7).Select(_ => Guid.NewGuid()).ToArray();
            foreach (Guid avatar in avatars)
            {
                m_store.AddActiveLink(avatar, "a-" + avatar.ToString("N").Substring(0, 8));
                m_store.Accounts[avatar] = new AccountInfo(avatar, "B", "Locked", true);
            }

            LinkSweeper sweeper = new LinkSweeper(m_store, batch: 3);
            int total = 0;
            for (int pass = 0; pass < 5; pass++)
                total += (await sweeper.RunOnceAsync(CancellationToken.None)).Revoked;

            Assert.That(total, Is.EqualTo(7), "a pass looks at a bounded batch and the next picks up where it stopped");
            Assert.That(m_store.LinksByAccount.Values.All(l => l.State == LinkState.Revoked), Is.True);
        }

        [Test]
        public void ADatabaseFailureIsNotSweptOverAndSurfacesToTheCaller()
        {
            m_store.Down = true;

            Assert.ThrowsAsync<InvalidOperationException>(async () => await new LinkSweeper(m_store).RunOnceAsync(CancellationToken.None));
        }
    }
}
