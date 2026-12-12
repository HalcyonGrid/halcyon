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
    /// What a flood of events cannot do (review of the damage build, handoff brief 123 item B6, findings H2 and M2, ADR scripting/0010 points 7 and 16 and Amendments A5 and A6): a target cannot make itself harder to hurt
    /// than the region's bounds allow by filling its own waiting queue, one source cannot crowd the others out of it, and healing is bounded for the target, not for each source.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class DamageFloodTests
    {
        private DamageWorld m_world;
        private RecordingDamageScripts m_engine;
        private uint m_nextLocalId = 93000;

        [SetUp]
        public void SetUp()
        {
            m_world = new DamageWorld();
            m_engine = new RecordingDamageScripts();
            m_world.Scene.RegisterModuleInterface<IScriptModule>(m_engine);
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

        private long Dropped(DamageDropReason reason)
        {
            return m_world.Scene.StatsReporter.Measurements.DroppedTotal(reason);
        }

        // ---- H2: the target's own spam and a stalling handler

        /// <summary>
        /// The review's scenario: the target wears a handler that sleeps (every batch with an enemy's hit stays open the full quarter second) and another attachment that calls <c>llDamage(llGetOwner(), 0.0, 0)</c>
        /// in a loop (exempt: the wearer's own); five enemy guns hit at 10 hits a second, 0.4 damage a hit, for four seconds, with the region's floor at 0.4. Returns the damage the target took of the 80 sent.
        /// </summary>
        private float Fight(bool spam, int perFrame)
        {
            PrivacyWorld.Avatar victim = m_world.Avatar();
            SceneObjectGroup hat = m_world.World.Wear(victim);
            hat.RootPart.SetScriptEvents(UUID.Random(), (long)ScriptEvents.on_damage);
            SceneObjectGroup spammer = m_world.World.Wear(victim);
            SceneObjectPart[] guns = Enumerable.Range(0, 5).Select(_ => Rock()).ToArray();
            m_world.Settings(s => { s.DamageAdjustFloor = 0.4; s.RestoreHealth = false; s.HealthRegenRate = 0; s.DeathAction = 3; });

            for (int frame = 0; frame < 60 * 4; frame++)
            {
                if (spam)
                {
                    for (int i = 0; i < perFrame; i++)
                        m_world.Module.Post(Event(victim.Id, 0f, spammer.RootPart));
                }

                if (frame % 6 == 0)
                {
                    foreach (SceneObjectPart gun in guns)
                        m_world.Module.Post(Event(victim.Id, 0.4f, gun));
                }

                m_world.Advance(16);
                m_world.Tick();
            }

            for (int frame = 0; frame < 60; frame++)
            {
                m_world.Advance(16);
                m_world.Tick();
            }

            return 100f - victim.Presence.Health;
        }

        [Test]
        public void WithoutAnySpamTheFiveGunsDoTheirWholeDamage()
        {
            Assert.That(Fight(false, 0), Is.GreaterThan(75f));
        }

        [TestCase(10)]
        [TestCase(25)]
        [TestCase(100)]
        public void TheTargetsOwnZeroDamageSpamAndAStallingHandlerDoNotKeepTheEnemyDamageOut(int spamPerFrame)
        {
            float taken = Fight(true, spamPerFrame);

            Assert.That(taken, Is.GreaterThan(75f), "of 80 sent: with the spam the hits were dropped waiting_full and the region's floor never counted");
        }

        [Test]
        public void AZeroAmountEventIsDroppedAtEntryAndNobodyIsAskedAboutIt()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            SceneObjectGroup hat = m_world.World.Wear(avatar);
            hat.RootPart.SetScriptEvents(UUID.Random(), (long)(ScriptEvents.on_damage | ScriptEvents.final_damage));
            SceneObjectPart gun = Rock();
            int applied = 0;
            m_world.Module.EventApplied += e => applied++;

            m_world.Module.Post(Event(avatar.Id, 0f, gun));
            m_world.Module.Post(Event(avatar.Id, -0f, gun));
            m_world.Tick();
            m_world.Advance(300);
            m_world.Tick();

            Assert.That(m_engine.Posts, Is.Empty, "no on_damage and no final_damage: it changes nothing");
            Assert.That(applied, Is.EqualTo(0));
            Assert.That(m_world.Module.OpenBatches, Is.EqualTo(0));
            Assert.That(m_world.Module.Waiting(avatar.Id), Is.EqualTo(0));
        }

        [Test]
        public void AnEventFromTheTargetsOwnAttachmentIsAppliedAtOnceAndNeverTakesAWaitingSlot()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            SceneObjectGroup sleeper = m_world.World.Wear(avatar);
            sleeper.RootPart.SetScriptEvents(UUID.Random(), (long)ScriptEvents.on_damage);
            SceneObjectGroup own = m_world.World.Wear(avatar);
            SceneObjectPart gun = Rock();
            m_world.Settings(s => { s.RestoreHealth = false; s.HealthRegenRate = 0; });

            m_world.Module.Post(Event(avatar.Id, 5f, gun));   // a batch with an enemy's hit opens: the sleeper holds it for the quarter second
            m_world.Tick();
            Assert.That(m_world.Module.OpenBatches, Is.EqualTo(1));

            for (int i = 0; i < 1000; i++)
                m_world.Module.Post(Event(avatar.Id, 0.01f, own.RootPart));
            m_world.Tick();

            Assert.That(avatar.Presence.Health, Is.EqualTo(100f - 10f).Within(0.01f), "all thousand were applied in the frame they came, the open batch still waits");
            Assert.That(m_world.Module.Waiting(avatar.Id), Is.EqualTo(0), "none of them waited");
            Assert.That(Dropped(DamageDropReason.WaitingFull), Is.EqualTo(0));
        }

        [Test]
        public void AnEventFromTheObjectTheTargetSitsOnIsAppliedAtOnceToo()
        {
            (ScenePresence presence, MockClientAPI client, SceneObjectPart seat) = m_world.SeatedAvatar();
            m_world.Settings(s => { s.RestoreHealth = false; s.HealthRegenRate = 0; });
            SceneObjectGroup hat = m_world.World.Wear(new PrivacyWorld.Avatar { Presence = presence, Viewer = client });
            hat.RootPart.SetScriptEvents(UUID.Random(), (long)ScriptEvents.on_damage);
            SceneObjectPart gun = Rock();
            m_world.Module.Post(Event(presence.UUID, 5f, gun));
            m_world.Tick();
            Assert.That(m_world.Module.OpenBatches, Is.EqualTo(1));

            m_world.Module.Post(Event(presence.UUID, 3f, seat));   // llDamage from its own seat
            m_world.Tick();

            Assert.That(presence.Health, Is.EqualTo(97f).Within(0.01f), "applied in the frame it came");
            Assert.That(m_world.Module.Waiting(presence.UUID), Is.EqualTo(0));
        }

        [Test]
        public void OneSourceHasAtMostItsShareOfTheWaitingSlotsAndAnotherSourceStillGetsIn()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            SceneObjectGroup sleeper = m_world.World.Wear(avatar);
            sleeper.RootPart.SetScriptEvents(UUID.Random(), (long)ScriptEvents.on_damage);
            SceneObjectPart gun = Rock(), other = Rock();
            m_world.Module.Post(Event(avatar.Id, 1f, gun));
            m_world.Tick();   // the batch is open; what comes now waits for it
            Assert.That(m_world.Module.OpenBatches, Is.EqualTo(1));

            for (int i = 0; i < 100; i++)
                m_world.Module.Post(Event(avatar.Id, 1f, gun));
            m_world.Tick();

            Assert.That(m_world.Module.Waiting(avatar.Id), Is.EqualTo(DamageRules.MaxWaitingPerSource), "the share of one source");
            Assert.That(Dropped(DamageDropReason.WaitingFull), Is.EqualTo(100 - DamageRules.MaxWaitingPerSource));

            m_world.Module.Post(Event(avatar.Id, 1f, other));
            m_world.Tick();
            Assert.That(m_world.Module.Waiting(avatar.Id), Is.EqualTo(DamageRules.MaxWaitingPerSource + 1), "another source is not crowded out");
        }

        [Test]
        public void TheShareOfASourceIsFreedAsItsEventsLeaveTheQueue()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            SceneObjectGroup sleeper = m_world.World.Wear(avatar);
            sleeper.RootPart.SetScriptEvents(UUID.Random(), (long)ScriptEvents.on_damage);
            SceneObjectPart gun = Rock();
            m_world.Settings(s => { s.RestoreHealth = false; s.HealthRegenRate = 0; });
            m_world.Module.Post(Event(avatar.Id, 1f, gun));
            m_world.Tick();
            for (int i = 0; i < DamageRules.MaxWaitingPerSource; i++)
                m_world.Module.Post(Event(avatar.Id, 1f, gun));
            m_world.Tick();
            Assert.That(m_world.Module.Waiting(avatar.Id), Is.EqualTo(DamageRules.MaxWaitingPerSource));

            m_world.Advance(DamageRules.SettleMilliseconds + 10);   // the first batch settles and the waiting ones form the next (the sleeper holds that one)
            m_world.Tick();
            Assert.That(m_world.Module.Waiting(avatar.Id), Is.EqualTo(0));

            for (int i = 0; i < DamageRules.MaxWaitingPerSource; i++)
                m_world.Module.Post(Event(avatar.Id, 1f, gun));
            m_world.Tick();
            Assert.That(m_world.Module.Waiting(avatar.Id), Is.EqualTo(DamageRules.MaxWaitingPerSource), "a share held by events that are gone is free again");
            Assert.That(Dropped(DamageDropReason.WaitingFull), Is.EqualTo(0));
        }

        // ---- M2: healing is bounded for the target

        [Test]
        public void TheHealThrottleBoundsAllTheHealingOfATargetFromEverySourceTogether()
        {
            m_world.Settings(s => { s.HealThrottle = 1.0; s.HealthRegenRate = 0; });
            PrivacyWorld.Avatar victim = m_world.Avatar();
            victim.Presence.Health = 10f;

            for (int i = 0; i < 20; i++)
                m_world.Module.Post(Event(victim.Id, -5f, Rock()));
            m_world.Advance(16);
            m_world.Tick();
            m_world.Advance(16);
            m_world.Tick();

            Assert.That(victim.Presence.Health, Is.EqualTo(11f).Within(0.01f), "twenty sources heal a point between them, not twenty times it");
        }

        [Test]
        public void TheHealBoundRefillsEachSecondForTheTarget()
        {
            m_world.Settings(s => { s.HealThrottle = 2.0; s.HealthRegenRate = 0; });
            PrivacyWorld.Avatar victim = m_world.Avatar();
            victim.Presence.Health = 10f;

            for (int second = 0; second < 3; second++)
            {
                for (int i = 0; i < 5; i++)
                    m_world.Module.Post(Event(victim.Id, -5f, Rock()));
                m_world.Tick();
                m_world.Advance(1001);
            }
            m_world.Tick();

            Assert.That(victim.Presence.Health, Is.EqualTo(16f).Within(0.01f), "two points in each of three seconds");
        }
    }
}
