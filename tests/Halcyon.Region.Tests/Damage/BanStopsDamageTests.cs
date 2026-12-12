using System.Linq;
using Halcyon.Region.CoreModules.Avatar.Combat;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.Damage
{
    /// <summary>
    /// A ban stops damage, both ways (handoff brief 123 item B6 stage 2, ADR scripting/0010 Amendment A4, a deliberate difference from Second Life): an avatar banned from the parcel it stands on takes no damage there, and
    /// damage from an avatar banned from the target's parcel (its own collision, or an object it owns) is not delivered. One function answers it, <see cref="DamageRules.BansStopDamage"/>, so that every source of the later
    /// stages asks the same thing.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class BanStopsDamageTests
    {
        private DamageWorld m_world;
        private readonly Vector3 m_here = new Vector3(128f, 128f, PrivacyWorld.Ground + 1f);

        [SetUp]
        public void SetUp() { m_world = new DamageWorld(); }

        [TearDown]
        public void TearDown() { m_world.Dispose(); }

        private void Ban(UUID who, float x = 128f, float y = 128f)
        {
            m_world.ParcelAt(x, y).landData.SetAccessEntry(who, AccessList.Ban, default);
        }

        // ---- the function

        [Test]
        public void NobodyBannedMeansNothingStopsTheDamage()
        {
            Assert.That(DamageRules.BansStopDamage(m_world.Scene, UUID.Random(), m_here, UUID.Random()), Is.False);
            Assert.That(DamageRules.BansStopDamage(m_world.Scene, UUID.Zero, m_here, UUID.Zero), Is.False, "an object with no owner against an object");
        }

        [Test]
        public void ATargetBannedFromTheParcelItStandsOnIsProtectedThere()
        {
            UUID target = UUID.Random();
            Ban(target);

            Assert.That(DamageRules.BansStopDamage(m_world.Scene, target, m_here, UUID.Random()), Is.True);
            Assert.That(DamageRules.BansStopDamage(m_world.Scene, target, m_here, UUID.Zero), Is.True, "whoever the source is, or none");
        }

        [Test]
        public void ASourceOwnerBannedFromTheTargetsParcelDeliversNothing()
        {
            UUID shooter = UUID.Random();
            Ban(shooter);

            Assert.That(DamageRules.BansStopDamage(m_world.Scene, UUID.Random(), m_here, shooter), Is.True, "an avatar target");
            Assert.That(DamageRules.BansStopDamage(m_world.Scene, UUID.Zero, m_here, shooter), Is.True, "an object target, by its position");
        }

        [Test]
        public void ABanOnAnotherParcelDoesNotCount()
        {
            m_world.World.MakeParcel(0, 0, 128, 256);   // the west half
            UUID shooter = UUID.Random();
            Ban(shooter, 10f, 100f);

            Assert.That(DamageRules.BansStopDamage(m_world.Scene, UUID.Random(), new Vector3(10f, 100f, 30f), shooter), Is.True, "banned from the parcel it is shooting into");
            Assert.That(DamageRules.BansStopDamage(m_world.Scene, UUID.Random(), new Vector3(200f, 100f, 30f), shooter), Is.False, "the east half is another parcel: the ban there is not this one's");
        }

        [Test]
        public void ABotsOwnersBanCountsForTheBot()
        {
            PrivacyWorld.Avatar bot = m_world.Avatar();
            PrivacyWorld.Avatar owner = m_world.Avatar(60f, 60f);
            bot.Presence.IsBot = true;
            bot.Presence.OwnerID = owner.Id;
            Ban(owner.Id);

            Assert.That(DamageRules.BansStopDamage(m_world.Scene, bot.Id, m_here, UUID.Random()), Is.True, "a bot is let onto land as its owner is: DenyParcelAccess asks the owner");
        }

        // ---- through the module

        [Test]
        public void ABannedAvatarTakesNoDamageOnTheParcelItStandsOn()
        {
            PrivacyWorld.Avatar target = m_world.Avatar();
            Ban(target.Id);

            m_world.Hit(target, 30f);

            Assert.That(target.Presence.Health, Is.EqualTo(100f));
        }

        [Test]
        public void DamageFromAnAvatarBannedFromTheTargetsParcelIsNotDelivered()
        {
            PrivacyWorld.Avatar target = m_world.Avatar();
            PrivacyWorld.Avatar shooter = m_world.Avatar(60f, 60f);
            Ban(shooter.Id);

            m_world.Hit(target, 30f, DamageSource.Collision, owner: shooter.Id);
            m_world.Hit(target, 30f, DamageSource.Script, owner: shooter.Id);
            m_world.Hit(target, 30f, DamageSource.Impact, owner: shooter.Id);

            Assert.That(target.Presence.Health, Is.EqualTo(100f), "by collision, by a script and by a prim the shooter owns");
        }

        [Test]
        public void AnUnbannedShooterStillHurts()
        {
            PrivacyWorld.Avatar target = m_world.Avatar();
            PrivacyWorld.Avatar shooter = m_world.Avatar(60f, 60f);
            Ban(UUID.Random());

            m_world.Hit(target, 30f, DamageSource.Collision, owner: shooter.Id);

            Assert.That(target.Presence.Health, Is.EqualTo(70f));
        }

        [Test]
        public void ImpactDamageToABannedAvatarIsNotDeliveredEither()
        {
            PrivacyWorld.Avatar target = m_world.Avatar();
            Ban(target.Id);

            target.Presence.HandleImpact(SceneUtil.RandomSOP("rock", 70500), new Vector3(10f, 0f, 0f), 300f);
            m_world.Tick();

            Assert.That(target.Presence.Health, Is.EqualTo(100f));
        }

        [Test]
        public void DamageOnLandWhereItIsOffIsNotDelivered()
        {
            using DamageWorld safe = new DamageWorld(entireRegion: false, oldSetting: true, x: 1020, y: 1000);
            PrivacyWorld.Avatar target = safe.Avatar();

            safe.Hit(target, 30f);
            Assert.That(target.Presence.Health, Is.EqualTo(100f), "no parcel flag and no whole-region switch");

            safe.ParcelDamage(128f, 128f, true);
            safe.Hit(target, 30f);
            Assert.That(target.Presence.Health, Is.EqualTo(70f), "the parcel turned damage on");
        }
    }
}
