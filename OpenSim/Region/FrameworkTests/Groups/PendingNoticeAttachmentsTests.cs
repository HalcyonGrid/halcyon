using System;
using LibreMetaverse;
using NUnit.Framework;
using OpenSim.Region.OptionalModules.Avatar.FlexiGroups;

namespace Halcyon.Region.Tests.Groups
{
    /// <summary>
    /// The notices with an attachment a process has told members about and not heard back on (brief 38, decision 11): at most
    /// 1,000, the oldest going first, none older than 24 hours, and an entry belongs to the member it was sent to.
    /// </summary>
    [TestFixture]
    public class PendingNoticeAttachmentsTests
    {
        private DateTime m_now;
        private PendingNoticeAttachments m_cache;
        private readonly UUID m_bob = UUID.Random();
        private readonly UUID m_carol = UUID.Random();

        [SetUp]
        public void EmptyCache()
        {
            m_now = new DateTime(2026, 11, 17, 12, 0, 0, DateTimeKind.Utc);
            m_cache = new PendingNoticeAttachments(PendingNoticeAttachments.DefaultCapacity, PendingNoticeAttachments.DefaultLifetime, () => m_now);
        }

        [Test]
        public void TheDefaultsAreAThousandEntriesAndADay()
        {
            Assert.That(PendingNoticeAttachments.DefaultCapacity, Is.EqualTo(1000));
            Assert.That(PendingNoticeAttachments.DefaultLifetime, Is.EqualTo(TimeSpan.FromHours(24)));
        }

        [Test]
        public void AnEntryIsTakenOnceByTheMemberItWasMadeFor()
        {
            Guid session = Guid.NewGuid();
            UUID notice = UUID.Random();
            m_cache.Add(session, notice, m_bob);

            Assert.That(m_cache.TryTake(session, m_bob, out UUID found), Is.True);
            Assert.That(found, Is.EqualTo(notice));
            Assert.That(m_cache.TryTake(session, m_bob, out _), Is.False, "an accept answers once");
            Assert.That(m_cache.Count, Is.Zero);
        }

        [Test]
        public void AnotherMemberCannotTakeOrRemoveItAndItStaysForTheRightOne()
        {
            Guid session = Guid.NewGuid();
            UUID notice = UUID.Random();
            m_cache.Add(session, notice, m_bob);

            Assert.That(m_cache.TryTake(session, m_carol, out UUID found), Is.False, "a session id carries no right to the notice");
            Assert.That(found, Is.EqualTo(UUID.Zero));
            Assert.That(m_cache.Remove(session, m_carol), Is.False);
            Assert.That(m_cache.Count, Is.EqualTo(1));
            Assert.That(m_cache.TryTake(session, m_bob, out _), Is.True);
        }

        [Test]
        public void ADeclineRemovesTheEntryOfTheMemberWhoGotIt()
        {
            Guid session = Guid.NewGuid();
            m_cache.Add(session, UUID.Random(), m_bob);

            Assert.That(m_cache.Remove(session, m_bob), Is.True);
            Assert.That(m_cache.Count, Is.Zero);
            Assert.That(m_cache.Remove(session, m_bob), Is.False);
        }

        [Test]
        public void ThousandAndOneEntriesKeepTheNewestThousandAndTheOldestIsGone()
        {
            Guid first = Guid.NewGuid();
            m_cache.Add(first, UUID.Random(), m_bob);
            Guid second = Guid.NewGuid();
            m_cache.Add(second, UUID.Random(), m_bob);
            for (int i = 0; i < 998; i++)
                m_cache.Add(Guid.NewGuid(), UUID.Random(), m_bob);
            Assert.That(m_cache.Count, Is.EqualTo(1000));

            Guid last = Guid.NewGuid();
            m_cache.Add(last, UUID.Random(), m_bob);   // the 1,001st

            Assert.That(m_cache.Count, Is.EqualTo(1000), "never more than the bound");
            Assert.That(m_cache.TryTake(first, m_bob, out _), Is.False, "the oldest was dropped");
            Assert.That(m_cache.TryTake(second, m_bob, out _), Is.True, "the next oldest is still there");
            Assert.That(m_cache.TryTake(last, m_bob, out _), Is.True, "so is the newest");
        }

        [Test]
        public void AnEntryOlderThanADayIsGoneAndOneJustInsideItIsNot()
        {
            Guid old = Guid.NewGuid();
            Guid recent = Guid.NewGuid();
            m_cache.Add(old, UUID.Random(), m_bob);
            m_now += TimeSpan.FromHours(1);
            m_cache.Add(recent, UUID.Random(), m_bob);

            m_now = new DateTime(2026, 11, 17, 12, 0, 0, DateTimeKind.Utc) + TimeSpan.FromHours(24) + TimeSpan.FromSeconds(1);   // old is 24 hours and a second old, recent 23 hours
            Assert.That(m_cache.TryTake(old, m_bob, out _), Is.False, "past 24 hours: gone");
            Assert.That(m_cache.TryTake(recent, m_bob, out _), Is.True, "inside it: still good");
        }

        [Test]
        public void AddingDropsTheEntriesThatHaveExpiredSoAnIgnoredNoticeDoesNotLeak()
        {
            for (int i = 0; i < 10; i++)
                m_cache.Add(Guid.NewGuid(), UUID.Random(), m_bob);

            m_now += TimeSpan.FromHours(25);
            m_cache.Add(Guid.NewGuid(), UUID.Random(), m_bob);

            Assert.That(m_cache.Count, Is.EqualTo(1), "the ten that nobody answered are not kept for ever");
        }

        [Test]
        public void AddingTheSameSessionAgainReplacesItAndCountsOnce()
        {
            Guid session = Guid.NewGuid();
            UUID second = UUID.Random();
            m_cache.Add(session, UUID.Random(), m_bob);
            m_cache.Add(session, second, m_bob);

            Assert.That(m_cache.Count, Is.EqualTo(1));
            Assert.That(m_cache.TryTake(session, m_bob, out UUID found), Is.True);
            Assert.That(found, Is.EqualTo(second));
        }
    }
}
