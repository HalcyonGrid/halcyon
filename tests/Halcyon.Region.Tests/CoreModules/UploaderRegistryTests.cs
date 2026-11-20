using System;
using System.Collections.Generic;
using Halcyon.Region.CoreModules.Capabilities;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// The limits on one-shot uploader URLs (handoff brief 16 review M1): at most four outstanding per agent, ten minutes to use one, all of an agent's gone with its capabilities,
    /// and every one taken down exactly when it stops being usable.
    /// </summary>
    [TestFixture]
    public class UploaderRegistryTests
    {
        private List<string> m_removed;
        private DateTime m_now;
        private UploaderRegistry m_registry;
        private readonly UUID m_agent = UUID.Random();

        [SetUp]
        public void SetUp()
        {
            m_removed = new List<string>();
            m_now = new DateTime(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc);
            m_registry = new UploaderRegistry(path => m_removed.Add(path), () => m_now);
        }

        [Test]
        public void AnAgentHasAtMostFourOutstandingAndAFifthTakesDownTheOldest()
        {
            for (int i = 1; i <= 4; i++)
                m_registry.Add(m_agent, "/u" + i);
            Assert.That(m_registry.Outstanding(m_agent), Is.EqualTo(4));
            Assert.That(m_removed, Is.Empty);

            m_registry.Add(m_agent, "/u5");

            Assert.That(m_registry.Outstanding(m_agent), Is.EqualTo(4));
            Assert.That(m_removed, Is.EqualTo(new[] { "/u1" }));
            Assert.That(m_registry.Take(m_agent, "/u1"), Is.False, "the one taken down is no longer usable");
            Assert.That(m_registry.Take(m_agent, "/u5"), Is.True);
        }

        [Test]
        public void TheLimitIsPerAgent()
        {
            UUID other = UUID.Random();
            for (int i = 0; i < 4; i++)
            {
                m_registry.Add(m_agent, "/a" + i);
                m_registry.Add(other, "/b" + i);
            }

            Assert.That(m_removed, Is.Empty);
            Assert.That(m_registry.Outstanding(m_agent), Is.EqualTo(4));
            Assert.That(m_registry.Outstanding(other), Is.EqualTo(4));
        }

        [Test]
        public void AnUploaderUsedWithinTenMinutesIsUsableOnceAndItsHandlerIsTakenDown()
        {
            m_registry.Add(m_agent, "/u1");
            m_now += TimeSpan.FromMinutes(9) + TimeSpan.FromSeconds(59);

            Assert.That(m_registry.Take(m_agent, "/u1"), Is.True);
            Assert.That(m_removed, Is.EqualTo(new[] { "/u1" }));
            Assert.That(m_registry.Take(m_agent, "/u1"), Is.False, "once");
            Assert.That(m_registry.Outstanding(m_agent), Is.EqualTo(0));
        }

        [Test]
        public void AnUploaderUsedAfterTenMinutesIsRefusedAndTakenDown()
        {
            m_registry.Add(m_agent, "/u1");
            m_now += TimeSpan.FromMinutes(10);

            Assert.That(m_registry.Take(m_agent, "/u1"), Is.False);
            Assert.That(m_removed, Is.EqualTo(new[] { "/u1" }));
        }

        [Test]
        public void AnExpiredUploaderIsTakenDownWhenTheAgentAsksForAnotherAndDoesNotCountAgainstTheLimit()
        {
            m_registry.Add(m_agent, "/old1");
            m_registry.Add(m_agent, "/old2");
            m_now += TimeSpan.FromMinutes(11);
            m_registry.Add(m_agent, "/new1");

            Assert.That(m_removed, Is.EquivalentTo(new[] { "/old1", "/old2" }));
            Assert.That(m_registry.Outstanding(m_agent), Is.EqualTo(1));
        }

        [Test]
        public void AllOfAnAgentsUploadersGoWhenItsCapabilitiesDo()
        {
            UUID other = UUID.Random();
            m_registry.Add(m_agent, "/a1");
            m_registry.Add(m_agent, "/a2");
            m_registry.Add(other, "/b1");

            m_registry.Forget(m_agent);

            Assert.That(m_removed, Is.EquivalentTo(new[] { "/a1", "/a2" }));
            Assert.That(m_registry.Outstanding(m_agent), Is.EqualTo(0));
            Assert.That(m_registry.Outstanding(other), Is.EqualTo(1), "another agent's are not touched");
            Assert.That(() => m_registry.Forget(m_agent), Throws.Nothing, "twice is fine");
        }

        [Test]
        public void AnotherAgentsUploaderPathIsNotUsable()
        {
            m_registry.Add(m_agent, "/u1");

            Assert.That(m_registry.Take(UUID.Random(), "/u1"), Is.False);
            Assert.That(m_registry.Take(m_agent, "/u1"), Is.True, "it is still the owner's");
        }
    }
}
