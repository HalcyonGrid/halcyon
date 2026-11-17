using System;
using System.Collections.Generic;
using LibreMetaverse;
using NUnit.Framework;
using OpenSim.Region.OptionalModules.Avatar.FlexiGroups;

namespace Halcyon.Region.Tests.Groups
{
    /// <summary>A group's data is pushed to its members at most once a second, and what is pushed last is always the final state (brief 38 review, item 1).</summary>
    [TestFixture]
    public class CoalescedPushesTests
    {
        private DateTime m_now;
        private List<UUID> m_pushed;
        private List<(Action Run, TimeSpan Due)> m_timers;
        private CoalescedPushes m_pushes;

        private sealed class Handle : IDisposable
        {
            public bool Disposed;
            public void Dispose() { Disposed = true; }
        }

        [SetUp]
        public void Fresh()
        {
            m_now = new DateTime(2026, 11, 17, 12, 0, 0, DateTimeKind.Utc);
            m_pushed = new List<UUID>();
            m_timers = new List<(Action, TimeSpan)>();
            m_pushes = new CoalescedPushes(g => m_pushed.Add(g), TimeSpan.FromSeconds(1), () => m_now, (run, due) => { m_timers.Add((run, due)); return new Handle(); });
        }

        [Test]
        public void TheFirstRequestRunsAtOnceAndNothingIsScheduled()
        {
            UUID group = UUID.Random();

            m_pushes.Request(group);

            Assert.That(m_pushed, Is.EqualTo(new[] { group }));
            Assert.That(m_timers, Is.Empty);
        }

        [Test]
        public void ARequestInsideTheSecondWaitsForItsEndAndAHundredOfThemAreOnePush()
        {
            UUID group = UUID.Random();
            m_pushes.Request(group);

            for (int i = 0; i < 100; i++)
            {
                m_now += TimeSpan.FromMilliseconds(5);
                m_pushes.Request(group);
            }

            Assert.That(m_pushed, Has.Count.EqualTo(1), "nothing more yet");
            Assert.That(m_timers, Has.Count.EqualTo(1), "one trailing push is scheduled, not one for each request");
            Assert.That(m_timers[0].Due, Is.EqualTo(TimeSpan.FromMilliseconds(1000 - 5 * 1)).Within(TimeSpan.FromMilliseconds(1)), "for the end of the second since the last push");

            m_now += TimeSpan.FromSeconds(1);
            m_timers[0].Run();
            Assert.That(m_pushed, Has.Count.EqualTo(2), "the trailing edge pushes once, with whatever is stored by then");
        }

        [Test]
        public void TheTrailingTimerDoesNothingWhenNoRequestCameAfterThePush()
        {
            UUID group = UUID.Random();
            m_pushes.Request(group);
            m_pushes.Request(group);
            m_now += TimeSpan.FromSeconds(1);
            m_timers[0].Run();

            m_timers[0].Run();   // a stray second firing
            Assert.That(m_pushed, Has.Count.EqualTo(2));
        }

        [Test]
        public void AfterAQuietSecondTheNextRequestRunsAtOnceAgain()
        {
            UUID group = UUID.Random();
            m_pushes.Request(group);
            m_now += TimeSpan.FromMilliseconds(1500);

            m_pushes.Request(group);

            Assert.That(m_pushed, Has.Count.EqualTo(2));
            Assert.That(m_timers, Is.Empty);
        }

        [Test]
        public void GroupsAreCountedApartAndIdleOnesAreForgotten()
        {
            UUID a = UUID.Random(), b = UUID.Random();
            m_pushes.Request(a);
            m_pushes.Request(b);
            Assert.That(m_pushed, Is.EquivalentTo(new[] { a, b }), "a second group is not held back by the first");

            m_now += TimeSpan.FromSeconds(5);
            for (int i = 0; i < 300; i++)
                m_pushes.Request(UUID.Random());
            Assert.That(m_pushes.Tracked, Is.LessThanOrEqualTo(300), "the map does not grow with every group ever edited");
        }
    }
}
