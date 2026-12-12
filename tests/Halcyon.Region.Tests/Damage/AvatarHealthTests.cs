using System.Linq;
using Halcyon.Region.CoreModules.Avatar.Combat;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.Damage
{
    /// <summary>
    /// An avatar's health (handoff brief 123 item B6 stage 2, ADR scripting/0010 point 3): 0 to 100, in memory, on the presence; it regenerates by the time passed at the region's rate (read, never from a timer);
    /// the avatar's own viewer is told with <c>HealthMessage</c> when the whole number changes and at most four times a second. Only the region's frame changes it.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class AvatarHealthTests
    {
        private DamageWorld m_world;

        [SetUp]
        public void SetUp() { m_world = new DamageWorld(); }

        [TearDown]
        public void TearDown() { m_world.Dispose(); }

        [Test]
        public void HealthStartsAtOneHundred()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();

            Assert.That(avatar.Presence.Health, Is.EqualTo(100f));
        }

        [Test]
        public void ADamageOfThirtyGivesSeventyAndNothingChangesBeforeTheFrame()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            m_world.Module.Post(new DamageEvent { Target = avatar.Id, Amount = 30f, OriginalAmount = 30f, Source = DamageSource.Script });

            Assert.That(avatar.Presence.Health, Is.EqualTo(100f), "posted, not applied: damage is applied on the region's frame only");
            m_world.Tick();
            Assert.That(avatar.Presence.Health, Is.EqualTo(70f));
        }

        [Test]
        public void AHealClampsAtOneHundred()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            m_world.Hit(avatar, 30f);

            m_world.Hit(avatar, -50f);

            Assert.That(avatar.Presence.Health, Is.EqualTo(100f));
        }

        [Test]
        public void DamageClampsAtZero()
        {
            m_world.Settings(s => s.RestoreHealth = false);
            PrivacyWorld.Avatar avatar = m_world.Avatar();

            m_world.Hit(avatar, 250f);

            Assert.That(avatar.Presence.Health, Is.EqualTo(0f));
        }

        [Test]
        public void AnAmountThatIsNotANumberChangesNothing()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();

            m_world.Hit(avatar, float.NaN);

            Assert.That(avatar.Presence.Health, Is.EqualTo(100f));
        }

        [Test]
        public void HealthRegeneratesByTheTimePassedAtTheRegionsRateWithoutAnyTimer()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            m_world.Hit(avatar, 30f);

            m_world.Advance(60_000);

            Assert.That(avatar.Presence.Health, Is.EqualTo(70f + 10f).Within(0.01f), "one point every six seconds: sixty seconds give ten, and no frame ran");
        }

        [Test]
        public void ARateOfZeroNeverRegenerates()
        {
            m_world.Settings(s => s.HealthRegenRate = 0.0);
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            m_world.Hit(avatar, 30f);

            m_world.Advance(3_600_000);
            m_world.Tick();

            Assert.That(avatar.Presence.Health, Is.EqualTo(70f));
        }

        [Test]
        public void RegenerationStopsAtOneHundredAndTheRateOfTheRegionAppliesFromNowOn()
        {
            m_world.Settings(s => s.HealthRegenRate = 10.0);
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            m_world.Hit(avatar, 30f);

            m_world.Advance(60_000);

            Assert.That(avatar.Presence.Health, Is.EqualTo(100f));
        }

        [Test]
        public void TheViewerIsToldWhenTheWholeNumberChanges()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            m_world.Hit(avatar, 30f);
            Assert.That(avatar.Viewer.HealthsSent, Is.EqualTo(new[] { 70f }), "the first message: 70");

            m_world.Advance(1_000);
            m_world.Tick();
            Assert.That(avatar.Viewer.HealthsSent.Count, Is.EqualTo(1), "70.16 is still 70: nothing to say");

            m_world.Advance(5_100);
            m_world.Tick();
            Assert.That(avatar.Viewer.HealthsSent.Select(h => (int)h), Is.EqualTo(new[] { 70, 71 }), "71.01 is a new whole number");
        }

        [Test]
        public void TheViewerIsToldAtMostFourTimesASecond()
        {
            m_world.Settings(s => s.HealthRegenRate = 50.0);
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            m_world.Hit(avatar, 90f);

            for (int i = 0; i < 100; i++)
            {
                m_world.Advance(10);
                m_world.Tick();
            }

            var sent = m_world.Sent.Where(m => m.Avatar == avatar.Id).ToList();
            Assert.That(sent.Count, Is.GreaterThanOrEqualTo(4), "it still gets told, a quarter of a second apart");
            for (int i = 1; i < sent.Count; i++)
                Assert.That(sent[i].At - sent[i - 1].At, Is.GreaterThanOrEqualTo(250), "message " + i);
            Assert.That(sent.Last().Health, Is.GreaterThan(sent.First().Health), "and each message is the value then");
        }

        [Test]
        public void ARegeneratedAvatarIsToldItIsFullAndThenLeftAlone()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            m_world.Hit(avatar, 1f);

            m_world.Advance(600_000);
            m_world.Tick();
            Assert.That(avatar.Viewer.HealthsSent.Last(), Is.EqualTo(100f));
            int told = avatar.Viewer.HealthsSent.Count;

            for (int i = 0; i < 20; i++)
            {
                m_world.Advance(1_000);
                m_world.Tick();
            }
            Assert.That(avatar.Viewer.HealthsSent.Count, Is.EqualTo(told), "no work and no message for a healthy avatar");
        }

        [Test]
        public void OnlyTheAvatarsOwnViewerIsTold()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            PrivacyWorld.Avatar other = m_world.Avatar(100f, 100f);

            m_world.Hit(avatar, 30f);

            Assert.That(other.Viewer.HealthsSent, Is.Empty);
        }

        [Test]
        public void AChildPresenceTakesNoDamage()
        {
            PrivacyWorld.Avatar child = m_world.World.AddChildAgent();

            m_world.Hit(child, 30f);

            Assert.That(child.Presence.Health, Is.EqualTo(100f));
            Assert.That(child.Viewer.HealthsSent, Is.Empty);
        }

        [Test]
        public void AKeyThatIsNoAvatarOfTheRegionIsDroppedAndNothingThrows()
        {
            m_world.Module.Post(new DamageEvent { Target = UUID.Random(), Amount = 30f });

            Assert.DoesNotThrow(() => m_world.Tick());
        }

        [Test]
        public void AnInvulnerableAvatarReceivesNothingNotEvenAHeal()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            m_world.Hit(avatar, 30f);
            avatar.Presence.StartInvulnerability(5_000);

            m_world.Hit(avatar, 30f);
            m_world.Hit(avatar, -30f);
            Assert.That(avatar.Presence.Health, Is.EqualTo(70f));

            m_world.Advance(5_001);
            Assert.That(avatar.Presence.IsInvulnerable, Is.False, "and it ends by itself");
        }
    }
}
