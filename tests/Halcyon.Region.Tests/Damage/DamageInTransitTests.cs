using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.Avatar.Combat;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.Damage
{
    /// <summary>
    /// An avatar in transit takes nothing (review of the damage build, handoff brief 123 item B6, finding M1, ADR scripting/0010 point 3): a crossing or a teleport carries the health once, so damage applied after that would
    /// be lost, and a death in the middle of it would start a second teleport. The gates ask for it at entry and at the settle, an open batch is dropped when a transit starts, and impact asks too.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class DamageInTransitTests
    {
        private DamageWorld m_world;
        private RecordingDamageScripts m_engine;
        private readonly List<ScenePresence> m_sentHome = new List<ScenePresence>();
        private readonly List<DamageEvent> m_applied = new List<DamageEvent>();
        private uint m_nextLocalId = 94000;

        [SetUp]
        public void SetUp()
        {
            m_world = new DamageWorld();
            m_engine = new RecordingDamageScripts();
            m_world.Scene.RegisterModuleInterface<IScriptModule>(m_engine);
            m_sentHome.Clear();
            m_applied.Clear();
            m_world.Module.SendHomeSeam = who => m_sentHome.Add(who);
            m_world.Module.EventApplied += m_applied.Add;
        }

        [TearDown]
        public void TearDown() { m_world.Dispose(); }

        private SceneObjectPart Rock()
        {
            SceneObjectPart rock = new SceneObjectPart(UUID.Random(), PrimitiveBaseShape.CreateBox(), new Vector3(60f, 60f, 30f), Quaternion.Identity, Vector3.Zero, false) { Name = "gun", LocalId = m_nextLocalId++, OwnerID = UUID.Random() };
            m_world.Scene.AddNewSceneObject(new SceneObjectGroup(rock), false);
            return rock;
        }

        private static DamageEvent Event(UUID target, float amount, SceneObjectPart source)
        {
            return new DamageEvent
            {
                Target = target, Amount = amount, OriginalAmount = amount, Source = DamageSource.Script,
                SourcePart = source.UUID, SourceOwner = source.OwnerID, SourceInfo = DamageSourceInfo.FromPart(source),
            };
        }

        private PrivacyWorld.Avatar AvatarWithAHandlerThatNeverReports()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            SceneObjectGroup hat = m_world.World.Wear(avatar);
            hat.RootPart.SetScriptEvents(UUID.Random(), (long)ScriptEvents.on_damage);
            return avatar;
        }

        [Test]
        public void ABatchThatIsOpenWhenACrossingStartsIsDroppedAndTheHealthTheCrossingCarriesIsTheHealthTheAvatarHas()
        {
            PrivacyWorld.Avatar avatar = AvatarWithAHandlerThatNeverReports();
            m_world.Module.Post(Event(avatar.Id, 30f, Rock()));
            m_world.Tick();
            Assert.That(m_world.Module.OpenBatches, Is.EqualTo(1), "an on_damage handler is deciding what it takes");

            ControlsTestKit.PutInTransit(m_world.Scene, avatar.Id);   // the crossing starts: FillHealth has been written
            m_world.Advance(DamageRules.SettleMilliseconds + 10);
            m_world.Tick();

            Assert.That(avatar.Presence.Health, Is.EqualTo(100f), "nothing is applied to health the destination was already sent");
            Assert.That(m_applied, Is.Empty);
            Assert.That(m_world.Module.OpenBatches, Is.EqualTo(0), "the batch is dropped, as for a target that left");
            Assert.That(m_world.Scene.StatsReporter.Measurements.DroppedTotal(DamageDropReason.TargetLeft), Is.EqualTo(1));
        }

        [Test]
        public void AnEventPostedWhileTheAvatarIsInTransitChangesNothing()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            ControlsTestKit.PutInTransit(m_world.Scene, avatar.Id);

            m_world.Module.Post(Event(avatar.Id, 30f, Rock()));
            m_world.Tick();
            m_world.Advance(DamageRules.SettleMilliseconds + 10);
            m_world.Tick();

            Assert.That(avatar.Presence.Health, Is.EqualTo(100f));
            Assert.That(m_applied, Is.Empty);
        }

        [Test]
        public void AFollowingEventAfterTheTransitEndsIsAnOrdinaryOne()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            ControlsTestKit.PutInTransit(m_world.Scene, avatar.Id);
            m_world.Module.Post(Event(avatar.Id, 30f, Rock()));
            m_world.Tick();
            ControlsTestKit.EndTransit(m_world.Scene, avatar.Id);   // a teleport that was cancelled

            m_world.Module.Post(Event(avatar.Id, 20f, Rock()));
            m_world.Tick();

            Assert.That(avatar.Presence.Health, Is.EqualTo(80f), "only the second one: the first was dropped when it came");
        }

        [Test]
        public void ALethalHitWhileInTransitStartsNoDeathAndNoTeleportHome()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            ControlsTestKit.PutInTransit(m_world.Scene, avatar.Id);

            m_world.Module.Post(Event(avatar.Id, 500f, Rock()));
            m_world.Tick();

            Assert.That(avatar.Presence.Health, Is.EqualTo(100f));
            Assert.That(m_sentHome, Is.Empty, "no death: no second teleport started in the middle of the first");
            Assert.That(avatar.Viewer.Alerts, Is.Empty);
        }

        [Test]
        public void ALethalHitInABatchThatWasOpenWhenTheTransitStartedStartsNoDeathEither()
        {
            PrivacyWorld.Avatar avatar = AvatarWithAHandlerThatNeverReports();
            m_world.Module.Post(Event(avatar.Id, 500f, Rock()));
            m_world.Tick();
            ControlsTestKit.PutInTransit(m_world.Scene, avatar.Id);

            m_world.Advance(DamageRules.SettleMilliseconds + 10);
            m_world.Tick();

            Assert.That(avatar.Presence.Health, Is.EqualTo(100f));
            Assert.That(m_sentHome, Is.Empty);
        }

        [Test]
        public void ImpactOnAnAvatarInTransitPostsNothing()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            ControlsTestKit.PutInTransit(m_world.Scene, avatar.Id);

            avatar.Presence.HandleImpact(Rock(), new Vector3(5f, 0f, 0f), 2000f);
            m_world.Tick();

            Assert.That(avatar.Presence.Health, Is.EqualTo(100f));
            Assert.That(m_applied, Is.Empty);
        }

        [Test]
        public void AnObjectThatIsNotInTransitIsStillHurtAsBefore()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();

            m_world.Module.Post(Event(avatar.Id, 30f, Rock()));
            m_world.Tick();

            Assert.That(avatar.Presence.Health, Is.EqualTo(70f));
        }
    }
}
