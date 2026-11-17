using System;
using System.Collections.Generic;
using System.Linq;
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
            m_cache.Add(second, UUID.Random(), m_carol);
            for (int i = 0; i < 998; i++)
                m_cache.Add(Guid.NewGuid(), UUID.Random(), UUID.Random());
            Assert.That(m_cache.Count, Is.EqualTo(1000));

            Guid last = Guid.NewGuid();
            UUID lastAgent = UUID.Random();
            m_cache.Add(last, UUID.Random(), lastAgent);   // the 1,001st

            Assert.That(m_cache.Count, Is.EqualTo(1000), "never more than the bound");
            Assert.That(m_cache.TryTake(first, m_bob, out _), Is.False, "the oldest was dropped");
            Assert.That(m_cache.TryTake(second, m_carol, out _), Is.True, "the next oldest is still there");
            Assert.That(m_cache.TryTake(last, lastAgent, out _), Is.True, "so is the newest");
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
        public void OneMemberKeepsTheirNewestTwentyAndTheirFloodDoesNotTouchAnyoneElsesEntries()
        {
            Guid carolsEntry = Guid.NewGuid();
            m_cache.Add(carolsEntry, UUID.Random(), m_carol);
            List<Guid> bobs = new List<Guid>();
            for (int i = 0; i < 25; i++)
            {
                bobs.Add(Guid.NewGuid());
                m_cache.Add(bobs[i], UUID.Random(), m_bob);
            }

            Assert.That(PendingNoticeAttachments.DefaultPerAgent, Is.EqualTo(20));
            Assert.That(m_cache.Count, Is.EqualTo(21), "twenty of Bob's and Carol's one");
            for (int i = 0; i < 5; i++)
                Assert.That(m_cache.TryTake(bobs[i], m_bob, out _), Is.False, "Bob's oldest five went");
            for (int i = 5; i < 25; i++)
                Assert.That(m_cache.TryTake(bobs[i], m_bob, out _), Is.True, "the newest twenty are there");
            Assert.That(m_cache.TryTake(carolsEntry, m_carol, out _), Is.True, "Carol's is untouched");
        }

        [Test]
        public void ANoticeToMoreMembersThanTheBoundKeepsTheNewestRecipientsAndNeverMoreThanTheBound()
        {
            PendingNoticeAttachments small = new PendingNoticeAttachments(50, PendingNoticeAttachments.DefaultLifetime, () => m_now);
            List<(Guid Session, UUID Agent)> sent = new List<(Guid, UUID)>();
            UUID notice = UUID.Random();
            for (int i = 0; i < 80; i++)
            {
                sent.Add((Guid.NewGuid(), UUID.Random()));
                small.Add(sent[i].Session, notice, sent[i].Agent);
            }

            Assert.That(small.Count, Is.EqualTo(50), "the documented bound");
            Assert.That(small.TryTake(sent[0].Session, sent[0].Agent, out _), Is.False, "the earliest recipients' entries are the ones dropped");
            Assert.That(small.TryTake(sent[79].Session, sent[79].Agent, out _), Is.True);
        }

        [Test]
        public void ManyThreadsAddingAndTakingKeepEveryBoundAndLoseNothingThatWasNotEvicted()
        {
            PendingNoticeAttachments cache = new PendingNoticeAttachments();
            UUID[] agents = Enumerable.Range(0, 40).Select(_ => UUID.Random()).ToArray();
            List<Exception> failures = new List<Exception>();

            System.Threading.Tasks.Parallel.For(0, 16, worker =>
            {
                try
                {
                    Random random = new Random(worker);
                    for (int i = 0; i < 4000; i++)
                    {
                        UUID agent = agents[random.Next(agents.Length)];
                        Guid session = Guid.NewGuid();
                        UUID notice = UUID.Random();
                        cache.Add(session, notice, agent);
                        if (i % 3 == 0 && cache.TryTake(session, agent, out UUID found))
                            Assert.That(found, Is.EqualTo(notice), "an entry answers with its own notice");
                        if (cache.Count > PendingNoticeAttachments.DefaultCapacity)
                            throw new InvalidOperationException("over the global bound: " + cache.Count);
                    }
                }
                catch (Exception e)
                {
                    lock (failures) failures.Add(e);
                }
            });

            Assert.That(failures, Is.Empty, string.Join("\n", failures));
            Assert.That(cache.Count, Is.LessThanOrEqualTo(PendingNoticeAttachments.DefaultCapacity));
            Assert.That(cache.Count, Is.LessThanOrEqualTo(agents.Length * PendingNoticeAttachments.DefaultPerAgent), "and no member holds more than twenty");
        }

        [Test]
        public void AnAttachmentTakenIsRememberedForADayPerMemberAndNotice()
        {
            UUID notice = UUID.Random();
            Assert.That(m_cache.HasTaken(notice, m_bob), Is.False);

            m_cache.MarkTaken(notice, m_bob);

            Assert.That(m_cache.HasTaken(notice, m_bob), Is.True, "Bob has had it");
            Assert.That(m_cache.HasTaken(notice, m_carol), Is.False, "Carol has not");
            Assert.That(m_cache.HasTaken(UUID.Random(), m_bob), Is.False, "another notice is another thing");

            m_now += PendingNoticeAttachments.DefaultLifetime + TimeSpan.FromSeconds(1);
            Assert.That(m_cache.HasTaken(notice, m_bob), Is.False, "and forgotten after 24 hours");
        }

        [Test]
        public void TheSetOfTakenAttachmentsIsBounded()
        {
            UUID first = UUID.Random();
            m_cache.MarkTaken(first, m_bob);
            for (int i = 0; i < PendingNoticeAttachments.DefaultTakenCapacity; i++)
                m_cache.MarkTaken(UUID.Random(), m_bob);

            Assert.That(m_cache.TakenCount, Is.EqualTo(PendingNoticeAttachments.DefaultTakenCapacity));
            Assert.That(m_cache.HasTaken(first, m_bob), Is.False, "the oldest was dropped to keep the bound");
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
