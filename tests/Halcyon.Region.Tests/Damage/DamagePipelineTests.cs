using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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
    /// The pipeline of a damage event (handoff brief 123 item B6 stage 3, ADR scripting/0010 points 6, 7 and 12 and Amendments A1, A2 and A5): events for one target gather for a frame into a batch of at most 64, the
    /// target's own scripts are asked (<c>on_damage</c>) and may change the amounts, the batch settles when they have all finished or a quarter of a second after the post, and then the amounts are applied and
    /// <c>final_damage</c> goes out. Only the region's frame changes health. The scripts are played by the test through <see cref="RecordingDamageScripts"/>.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class DamagePipelineTests
    {
        private DamageWorld m_world;
        private RecordingDamageScripts m_engine;

        [SetUp]
        public void SetUp()
        {
            m_world = new DamageWorld();
            m_engine = new RecordingDamageScripts();
            m_world.Scene.RegisterModuleInterface<IScriptModule>(m_engine);
        }

        [TearDown]
        public void TearDown() { m_world.Dispose(); }

        private SceneObjectPart Wear(PrivacyWorld.Avatar wearer, ScriptEvents handles = ScriptEvents.on_damage | ScriptEvents.final_damage)
        {
            SceneObjectGroup hat = m_world.World.Wear(wearer);
            hat.RootPart.SetScriptEvents(UUID.Random(), (long)handles);
            return hat.RootPart;
        }

        private DamageEvent Event(UUID target, float amount, int type = 0, SceneObjectPart source = null, bool targetIsObject = false)
        {
            return new DamageEvent
            {
                Target = target, TargetIsObject = targetIsObject, Amount = amount, OriginalAmount = amount, Type = type, Source = DamageSource.Script,
                SourcePart = source?.UUID ?? UUID.Zero, SourceOwner = source?.OwnerID ?? UUID.Zero, SourceInfo = DamageSourceInfo.FromPart(source),
            };
        }

        private SceneObjectPart Rock(string name = "Rock")
        {
            SceneObjectPart rock = new SceneObjectPart(UUID.Random(), PrimitiveBaseShape.CreateBox(), new Vector3(60f, 60f, 30f), Quaternion.Identity, Vector3.Zero, false) { Name = name, LocalId = m_nextLocalId++, OwnerID = UUID.Random() };
            m_world.Scene.AddNewSceneObject(new SceneObjectGroup(rock), false);
            return rock;
        }

        private uint m_nextLocalId = 91000;

        /// <summary>Every script of the prims that took an event reports that it finished, and the region's next frame runs.</summary>
        private void AllFinish()
        {
            foreach ((uint _, DamagePost post) in m_engine.Posts.ToList())
                post.Ended?.Invoke();   // a final_damage post has no end to report
            m_world.Advance(10);
            m_world.Tick();
        }

        // ---- a batch

        [Test]
        public void TwoEventsForOneAvatarInOneFrameMakeOneOnDamageOfTwo()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            SceneObjectPart hat = Wear(avatar);

            m_world.Module.Post(Event(avatar.Id, 10f, type: 5));
            m_world.Module.Post(Event(avatar.Id, 20f, type: 6));
            m_world.Tick();

            var posts = m_engine.OnDamage;
            Assert.That(posts, Has.Count.EqualTo(1), "one event for the two");
            Assert.That(posts[0].LocalId, Is.EqualTo(hat.LocalId), "to the attachment with the handler");
            Assert.That(posts[0].Post.Details.Select(d => d.Amount), Is.EqualTo(new[] { 10f, 20f }));
            Assert.That(posts[0].Post.Details.Select(d => d.DamageType), Is.EqualTo(new[] { 5, 6 }));
            Assert.That(posts[0].Post.Details.Select(d => d.Original), Is.EqualTo(new[] { 10f, 20f }));
            Assert.That(posts[0].Post.Batch.Count, Is.EqualTo(2), "on_damage(2)");
            Assert.That(avatar.Presence.Health, Is.EqualTo(100f), "nothing is applied until the batch settles");
            Assert.That(m_world.Module.OpenBatches, Is.EqualTo(1));
        }

        [Test]
        public void ThePostedEventDescribesTheSourceAsTheDetectedFunctionsDo()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            Wear(avatar);
            SceneObjectPart rock = Rock("Boulder");

            m_world.Module.Post(Event(avatar.Id, 10f, source: rock));
            m_world.Tick();

            DamageDetail detail = m_engine.OnDamage.Single().Post.Details.Single();
            Assert.That(detail.Key, Is.EqualTo(rock.UUID));
            Assert.That(detail.Name, Is.EqualTo("Boulder"));
            Assert.That(detail.Owner, Is.EqualTo(rock.OwnerID));
            Assert.That(detail.Position.X, Is.EqualTo(60f).Within(0.01f));
        }

        [Test]
        public void AThirdEventInTheNextFrameWaitsForTheSettleAndThenGetsABatchOfItsOwn()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            Wear(avatar);
            m_world.Module.Post(Event(avatar.Id, 10f));
            m_world.Module.Post(Event(avatar.Id, 10f));
            m_world.Tick();

            m_world.Module.Post(Event(avatar.Id, 30f));
            m_world.Advance(16);
            m_world.Tick();
            Assert.That(m_engine.OnDamage, Has.Count.EqualTo(1), "one on_damage outstanding for the target");
            Assert.That(m_world.Module.Waiting(avatar.Id), Is.EqualTo(1));
            Assert.That(avatar.Presence.Health, Is.EqualTo(100f));

            m_engine.OnDamage[0].Post.Ended();
            m_world.Advance(16);
            m_world.Tick();

            Assert.That(avatar.Presence.Health, Is.EqualTo(80f), "the first batch settled");
            Assert.That(m_engine.OnDamage, Has.Count.EqualTo(2), "and the third is a batch of its own");
            Assert.That(m_engine.OnDamage[1].Post.Details.Single().Amount, Is.EqualTo(30f));
            Assert.That(m_world.Module.Waiting(avatar.Id), Is.EqualTo(0));
        }

        [Test]
        public void SixtyFiveEventsGiveABatchOfSixtyFourAndOneOfOne()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            Wear(avatar);
            SceneObjectPart[] guns = { Rock(), Rock(), Rock() };   // one source may hold at most its share of the waiting slots
            for (int i = 0; i < 65; i++)
                m_world.Module.Post(Event(avatar.Id, 1f, source: guns[i % guns.Length]));

            m_world.Tick();
            Assert.That(m_engine.OnDamage.Single().Post.Details, Has.Length.EqualTo(64));
            Assert.That(m_world.Module.Waiting(avatar.Id), Is.EqualTo(1));

            AllFinish();

            Assert.That(avatar.Presence.Health, Is.EqualTo(36f), "64 applied");
            Assert.That(m_engine.OnDamage, Has.Count.EqualTo(2));
            Assert.That(m_engine.OnDamage[1].Post.Details, Has.Length.EqualTo(1), "and the one that was left");
        }

        [Test]
        public void The257thWaitingEventIsDroppedAndCounted()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            Wear(avatar);
            SceneObjectPart[] guns = Enumerable.Range(0, 9).Select(_ => Rock()).ToArray();   // one source may hold at most its share (32) of the 256
            m_world.Module.Post(Event(avatar.Id, 0.1f, source: guns[0]));
            m_world.Tick();   // a batch is open

            for (int i = 0; i < 257; i++)
                m_world.Module.Post(Event(avatar.Id, 0.1f, source: guns[i % guns.Length]));
            m_world.Tick();

            Assert.That(m_world.Module.Waiting(avatar.Id), Is.EqualTo(256));
            Assert.That(m_world.Scene.StatsReporter.Measurements.DroppedTotal(DamageDropReason.WaitingFull), Is.EqualTo(1));
        }

        // ---- the scripts' say

        [Test]
        public void AHandlerThatHalvesTheDamageGivesHalfTheDamage()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            Wear(avatar);
            m_world.Module.Post(Event(avatar.Id, 40f));
            m_world.Tick();

            IDamageBatch batch = m_engine.OnDamage.Single().Post.Batch;
            Assert.That(batch.Adjust(0, 20f, UUID.Random(), "armour"), Is.True);
            AllFinish();

            Assert.That(avatar.Presence.Health, Is.EqualTo(80f));
        }

        [Test]
        public void TwoScriptsEachSeeTheOthersChangeAndTheLastChangeStands()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            Wear(avatar);
            Wear(avatar);
            m_world.Module.Post(Event(avatar.Id, 40f));
            m_world.Tick();
            var posts = m_engine.OnDamage;
            Assert.That(posts, Has.Count.EqualTo(2), "an on_damage for each attachment with a handler");

            posts[0].Post.Batch.Adjust(0, 30f, UUID.Random(), "first");
            Assert.That(posts[1].Post.Batch.Read(0).Amount, Is.EqualTo(30f), "the second sees the first's change");
            Assert.That(posts[1].Post.Batch.Read(0).Original, Is.EqualTo(40f), "and the original");
            posts[1].Post.Batch.Adjust(0, 10f, UUID.Random(), "second");
            AllFinish();

            Assert.That(avatar.Presence.Health, Is.EqualTo(90f));
        }

        [Test]
        public void ANegativeIndexAndOneOutOfRangeDoNothing()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            Wear(avatar);
            m_world.Module.Post(Event(avatar.Id, 40f));
            m_world.Tick();
            IDamageBatch batch = m_engine.OnDamage.Single().Post.Batch;

            Assert.That(batch.Adjust(-1, 1f, UUID.Random(), "s"), Is.False);
            Assert.That(batch.Adjust(1, 1f, UUID.Random(), "s"), Is.False);
            Assert.That(batch.Adjust(int.MaxValue, 1f, UUID.Random(), "s"), Is.False);
            Assert.That(batch.Read(-1), Is.Null);
            Assert.That(batch.Read(1), Is.Null);
            AllFinish();

            Assert.That(avatar.Presence.Health, Is.EqualTo(60f), "the amount stands");
        }

        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        [TestCase(float.NegativeInfinity)]
        public void ANewAmountThatIsNotANumberIsIgnored(float bad)
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            Wear(avatar);
            m_world.Module.Post(Event(avatar.Id, 40f));
            m_world.Tick();
            IDamageBatch batch = m_engine.OnDamage.Single().Post.Batch;

            Assert.That(batch.Adjust(0, bad, UUID.Random(), "s"), Is.False);
            AllFinish();

            Assert.That(avatar.Presence.Health, Is.EqualTo(60f));
        }

        [Test]
        public void ANegativeAmountIsAHealAndAScriptMayTurnDamageIntoOne()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            avatar.Presence.Health = 50f;
            Wear(avatar);
            m_world.Module.Post(Event(avatar.Id, 40f));
            m_world.Tick();

            m_engine.OnDamage.Single().Post.Batch.Adjust(0, -30f, UUID.Random(), "healer");
            AllFinish();

            Assert.That(avatar.Presence.Health, Is.EqualTo(80f).Within(0.05f), "80, and the few milliseconds of regeneration the test clock ran");
        }

        // ---- the bounds on a script's say (A5)

        [Test]
        public void WithTheFloorAndTheCeilingSetAnAdjustmentOutsideTheRangeIsClampedToIt()
        {
            m_world.Settings(s => { s.DamageAdjustFloor = 0.0; s.DamageAdjustCeiling = 50.0; });
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            Wear(avatar);
            m_world.Module.Post(Event(avatar.Id, 20f));
            m_world.Tick();
            IDamageBatch batch = m_engine.OnDamage.Single().Post.Batch;

            Assert.That(batch.Adjust(0, 500f, UUID.Random(), "weapon"), Is.True);
            Assert.That(batch.Read(0).Amount, Is.EqualTo(50f), "to the ceiling");
            Assert.That(batch.Adjust(0, -20f, UUID.Random(), "healer"), Is.True);
            Assert.That(batch.Read(0).Amount, Is.EqualTo(0f), "to the floor: a script may not heal");
            Assert.That(batch.Adjust(0, 25f, UUID.Random(), "armour"), Is.True);
            Assert.That(batch.Read(0).Amount, Is.EqualTo(25f), "inside the range: as asked");
            Assert.That(batch.Read(0).Original, Is.EqualTo(20f), "the original is never bounded");
        }

        [Test]
        public void WithOnlyTheCeilingSetOnlyTheUpperEndIsBounded()
        {
            m_world.Settings(s => s.DamageAdjustCeiling = 10.0);
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            Wear(avatar);
            m_world.Module.Post(Event(avatar.Id, 5f));
            m_world.Tick();
            IDamageBatch batch = m_engine.OnDamage.Single().Post.Batch;

            batch.Adjust(0, 99f, UUID.Random(), "s");
            Assert.That(batch.Read(0).Amount, Is.EqualTo(10f));
            batch.Adjust(0, -99f, UUID.Random(), "s");
            Assert.That(batch.Read(0).Amount, Is.EqualTo(-99f));
        }

        [Test]
        public void WithNeitherSetNothingIsClamped()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            Wear(avatar);
            m_world.Module.Post(Event(avatar.Id, 5f));
            m_world.Tick();
            IDamageBatch batch = m_engine.OnDamage.Single().Post.Batch;

            batch.Adjust(0, 1e6f, UUID.Random(), "s");
            Assert.That(batch.Read(0).Amount, Is.EqualTo(1e6f));
            batch.Adjust(0, -1e6f, UUID.Random(), "s");
            Assert.That(batch.Read(0).Amount, Is.EqualTo(-1e6f));
        }

        // ---- the settle

        [Test]
        public void WithEveryHandlerFinishedTheBatchSettlesBeforeTheDeadline()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            Wear(avatar);
            m_world.Module.Post(Event(avatar.Id, 10f));
            m_world.Tick();

            m_engine.OnDamage.Single().Post.Ended();
            m_world.Advance(20);
            m_world.Tick();

            Assert.That(avatar.Presence.Health, Is.EqualTo(90f), "20 ms after the post, not 250");
            Assert.That(m_world.Module.OpenBatches, Is.EqualTo(0));
        }

        [Test]
        public void ASlowHandlerIsPassedOverAtAQuarterSecondAndItsLaterChangeChangesNothing()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            Wear(avatar);
            m_world.Module.Post(Event(avatar.Id, 10f));
            m_world.Tick();
            IDamageBatch batch = m_engine.OnDamage.Single().Post.Batch;

            m_world.Advance(DamageRules.SettleMilliseconds - 1);
            m_world.Tick();
            Assert.That(avatar.Presence.Health, Is.EqualTo(100f), "one millisecond before the deadline");
            Assert.That(batch.IsOpen, Is.True);

            m_world.Advance(1);
            m_world.Tick();
            Assert.That(avatar.Presence.Health, Is.EqualTo(90f), "at the deadline it is applied as it stands");
            Assert.That(batch.IsOpen, Is.False);

            Assert.That(batch.Adjust(0, 0f, UUID.Random(), "late"), Is.False, "the sleeping handler woke too late");
            Assert.That(batch.Read(0).Amount, Is.EqualTo(10f), "and still reads what was applied");
            m_engine.OnDamage.Single().Post.Ended();
            m_world.Tick();
            Assert.That(avatar.Presence.Health, Is.EqualTo(90f), "a report after the settle changes nothing");
        }

        [Test]
        public void ADeadlineIsOneQuarterSecondOfTheRegionsClockNotOfTheCallers()
        {
            Assert.That(DamageRules.SettleMilliseconds, Is.EqualTo(250));
        }

        [Test]
        public void AScriptWithAFullQueueOrNotRunningCountsAsFinishedAtOnce()
        {
            m_engine.Respond = (localId, post) => 0;   // the engine posted to no script: none is running, or its queue is full
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            Wear(avatar);

            m_world.Module.Post(Event(avatar.Id, 10f));
            m_world.Tick();

            Assert.That(avatar.Presence.Health, Is.EqualTo(90f), "applied in the same frame: there is nobody to wait for");
        }

        [Test]
        public void AnEngineThatReportsFromInsideThePostIsNotWaitedForAndDoesNotDeadlock()
        {
            m_engine.Respond = (localId, post) =>
            {
                post.Batch.Adjust(0, 5f, UUID.Random(), "instant");   // a script that ran at once, on the engine's thread, inside the post
                post.Ended?.Invoke();   // a final_damage post has no end to report
                return 1;
            };
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            Wear(avatar);

            m_world.Module.Post(Event(avatar.Id, 40f));
            Assert.That(Task.Run(() => m_world.Tick()).Wait(10_000), Is.True, "no lock is held across the post to the engine");

            Assert.That(avatar.Presence.Health, Is.EqualTo(95f), "the report came before the module knew how many to wait for, and still counted");
        }

        [Test]
        public void ReportsAndChangesFromManyThreadsAtOnceAreAllCounted()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            for (int i = 0; i < 4; i++)
                Wear(avatar);
            m_world.Module.Post(Event(avatar.Id, 40f));
            m_world.Tick();
            var posts = m_engine.OnDamage;
            Assert.That(posts, Has.Count.EqualTo(4));

            Parallel.ForEach(posts, p =>
            {
                for (int i = 0; i < 100; i++)
                    p.Post.Batch.Adjust(0, 30f, UUID.Random(), "s");
                p.Post.Ended();
            });
            m_world.Advance(5);
            m_world.Tick();

            Assert.That(avatar.Presence.Health, Is.EqualTo(70f), "all four reported: settled long before the deadline");
        }

        // ---- the skips

        [Test]
        public void ARegionThatDoesNotAllowAdjustmentPostsNoOnDamageAndAppliesInTheNextFrame()
        {
            m_world.Settings(s => s.AllowDamageAdjust = false);
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            Wear(avatar);

            m_world.Module.Post(Event(avatar.Id, 10f));
            m_world.Tick();

            Assert.That(m_engine.OnDamage, Is.Empty);
            Assert.That(avatar.Presence.Health, Is.EqualTo(90f));
            Assert.That(m_engine.FinalDamage, Has.Count.EqualTo(1), "final_damage still runs");
        }

        [Test]
        public void AnAvatarWithNoHandlerIsHitInTheNextFrame()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            Wear(avatar, ScriptEvents.touch_start);

            m_world.Hit(avatar, 10f);

            Assert.That(avatar.Presence.Health, Is.EqualTo(90f));
            Assert.That(m_engine.Posts, Is.Empty);
        }

        [Test]
        public void AnEventFromTheAvatarsOwnAttachmentPostsNoOnDamageAndStillPostsFinalDamage()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            SceneObjectPart hat = Wear(avatar);
            SceneObjectPart gun = m_world.World.Wear(avatar, "Gun", 2).RootPart;

            m_world.Module.Post(Event(avatar.Id, 10f, source: gun));
            m_world.Tick();

            Assert.That(m_engine.OnDamage, Is.Empty, "the avatar's own attachment is the source");
            Assert.That(avatar.Presence.Health, Is.EqualTo(90f), "applied at once");
            Assert.That(m_engine.FinalDamage.Select(f => f.LocalId), Is.EqualTo(new[] { hat.LocalId }));
        }

        [Test]
        public void AnEventFromTheObjectTheAvatarSitsOnPostsNoOnDamageAndStillPostsFinalDamage()
        {
            (ScenePresence presence, MockClientAPI client, SceneObjectPart seat) = m_world.SeatedAvatar();
            PrivacyWorld.Avatar avatar = new PrivacyWorld.Avatar { Presence = presence, Viewer = client };
            SceneObjectPart hat = Wear(avatar);

            m_world.Module.Post(Event(avatar.Id, 10f, source: seat));
            m_world.Tick();

            Assert.That(m_engine.OnDamage, Is.Empty);
            Assert.That(presence.Health, Is.EqualTo(90f));
            Assert.That(m_engine.FinalDamage.Select(f => f.LocalId), Is.EqualTo(new[] { hat.LocalId }));
        }

        [Test]
        public void OnlyTheEventsThatAreNotSkippedAreToldToTheHandlerAndTheyAreNumberedFromZero()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            Wear(avatar);
            SceneObjectPart gun = m_world.World.Wear(avatar, "Gun", 2).RootPart;
            SceneObjectPart rock = Rock();

            m_world.Module.Post(Event(avatar.Id, 5f, source: gun));
            m_world.Module.Post(Event(avatar.Id, 7f, source: rock));
            m_world.Tick();

            DamagePost post = m_engine.OnDamage.Single().Post;
            Assert.That(post.Details.Select(d => d.Amount), Is.EqualTo(new[] { 7f }), "the gun's own event is not in on_damage(n)");
            post.Batch.Adjust(0, 1f, UUID.Random(), "s");
            AllFinish();

            Assert.That(avatar.Presence.Health, Is.EqualTo(94f).Within(0.01f), "index 0 was the rock's event: 7 became 1, and the gun's 5 stood (applied at once, as the wearer's own; the health regenerated a little since)");
        }

        // ---- final_damage

        [Test]
        public void FinalDamageCarriesTheFinalAmountTheTypeAndTheOriginalAmount()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            SceneObjectPart hat = Wear(avatar);
            m_world.Module.Post(Event(avatar.Id, 40f, type: 5));
            m_world.Tick();
            m_engine.OnDamage.Single().Post.Batch.Adjust(0, 15f, UUID.Random(), "armour");
            AllFinish();

            var final = m_engine.FinalDamage;
            Assert.That(final, Has.Count.EqualTo(1));
            Assert.That(final[0].LocalId, Is.EqualTo(hat.LocalId));
            DamageDetail detail = final[0].Post.Details.Single();
            Assert.That(detail.Amount, Is.EqualTo(15f), "the final amount");
            Assert.That(detail.DamageType, Is.EqualTo(5));
            Assert.That(detail.Original, Is.EqualTo(40f));
            Assert.That(final[0].Post.Batch, Is.Null, "nothing to adjust any more");
        }

        [Test]
        public void FinalDamageGoesOnlyToTheScriptsWithAHandlerAndOnlyForDamageThatWasApplied()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            Wear(avatar, ScriptEvents.on_damage);
            SceneObjectPart withFinal = Wear(avatar, ScriptEvents.final_damage);
            m_world.ParcelDamage(128f, 128f, false);
            m_world.Scene.ChangeCombatSettings(s => s.EntireRegionDamage = false);

            m_world.Module.Post(Event(avatar.Id, 10f));
            m_world.Tick();
            Assert.That(m_engine.OnDamage, Is.Empty, "damage is not on where the avatar stands: nobody is asked");
            Assert.That(m_engine.FinalDamage, Is.Empty, "and nothing was applied, so nothing is final");

            m_world.Scene.ChangeCombatSettings(s => s.EntireRegionDamage = true);
            m_world.Module.Post(Event(avatar.Id, 10f));
            m_world.Tick();
            AllFinish();

            Assert.That(m_engine.FinalDamage.Select(f => f.LocalId), Is.EqualTo(new[] { withFinal.LocalId }));
        }

        [Test]
        public void ADamageThatDamageOffAfterThePostDoesNotApplyAndHasNoFinalDamage()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            Wear(avatar);
            m_world.Module.Post(Event(avatar.Id, 10f));
            m_world.Tick();

            m_world.Scene.ChangeCombatSettings(s => s.EntireRegionDamage = false);   // the region's switch goes off while the scripts think
            AllFinish();

            Assert.That(avatar.Presence.Health, Is.EqualTo(100f), "the gates are asked again when the damage is applied");
            Assert.That(m_engine.FinalDamage, Is.Empty);
        }

        // ---- an object as a target

        [Test]
        public void AnObjectWithAHandlerGetsOnDamageAndFinalDamageForItsPrimsAndNothingIsApplied()
        {
            SceneObjectPart target = Rock("Target");
            target.Health = 300f;
            target.SetScriptEvents(UUID.Random(), (long)(ScriptEvents.on_damage | ScriptEvents.final_damage));

            m_world.Module.Post(Event(target.UUID, 25f, targetIsObject: true));
            m_world.Tick();
            DamagePost post = m_engine.OnDamage.Single().Post;
            Assert.That(m_engine.OnDamage.Single().LocalId, Is.EqualTo(target.LocalId));
            post.Batch.Adjust(0, 5f, UUID.Random(), "plating");
            AllFinish();

            var final = m_engine.FinalDamage;
            Assert.That(final.Single().LocalId, Is.EqualTo(target.LocalId));
            Assert.That(final.Single().Post.Details.Single().Amount, Is.EqualTo(5f));
            Assert.That(target.Health, Is.EqualTo(300f), "the region never changes an object's health");
        }

        [Test]
        public void ADeletedObjectsBatchIsDropped()
        {
            SceneObjectPart target = Rock("Target");
            target.SetScriptEvents(UUID.Random(), (long)(ScriptEvents.on_damage | ScriptEvents.final_damage));
            m_world.Module.Post(Event(target.UUID, 25f, targetIsObject: true));
            m_world.Tick();
            Assert.That(m_world.Module.OpenBatches, Is.EqualTo(1), "the setup");

            m_world.Scene.DeleteSceneObject(target.ParentGroup, false);
            AllFinish();

            Assert.That(m_world.Module.OpenBatches, Is.EqualTo(0));
            Assert.That(m_engine.FinalDamage, Is.Empty, "nothing is applied by a region that no longer holds the target");
            Assert.That(m_world.Scene.StatsReporter.Measurements.DroppedTotal(DamageDropReason.TargetLeft), Is.GreaterThanOrEqualTo(1));
        }

        [Test]
        public void AnObjectWithNoHandlerAndNobodySeatedTakesNoEvent()
        {
            SceneObjectPart plain = Rock("Plain");

            m_world.Module.Post(Event(plain.UUID, 25f, targetIsObject: true));
            m_world.Tick();

            Assert.That(m_engine.Posts, Is.Empty);
            Assert.That(m_world.Module.OpenBatches, Is.EqualTo(0));
        }

        // ---- a seated avatar (A1, A2)

        [Test]
        public void ADamageEventAtASeatedAvatarReachesTheAvatarAndItsAttachmentsAndNotTheSeat()
        {
            (ScenePresence presence, MockClientAPI client, SceneObjectPart seat) = m_world.SeatedAvatar();
            seat.SetScriptEvents(UUID.Random(), (long)(ScriptEvents.on_damage | ScriptEvents.final_damage));
            PrivacyWorld.Avatar rider = new PrivacyWorld.Avatar { Presence = presence, Viewer = client };
            SceneObjectPart hat = Wear(rider);

            m_world.Module.Post(Event(rider.Id, 10f));
            m_world.Tick();
            AllFinish();

            Assert.That(presence.Health, Is.EqualTo(90f), "the avatar took it, not the seat");
            Assert.That(m_engine.OnDamage.Select(p => p.LocalId), Is.EqualTo(new[] { hat.LocalId }), "on_damage went to the rider's attachment only");
            Assert.That(m_engine.FinalDamage.Select(p => p.LocalId), Is.EqualTo(new[] { hat.LocalId }));
        }

        [Test]
        public void ASitterOnASitTargetWithNoDamageTakesNoneAndItsAttachmentsGetNoFinalDamage()
        {
            (ScenePresence presence, MockClientAPI client, SceneObjectPart seat) = m_world.SeatedAvatar();
            seat.SetSitFlags(seat.SitFlags | 0x20);   // SIT_FLAG_NO_DAMAGE
            PrivacyWorld.Avatar rider = new PrivacyWorld.Avatar { Presence = presence, Viewer = client };
            Wear(rider);

            m_world.Module.Post(Event(rider.Id, 10f));
            m_world.Tick();
            AllFinish();

            Assert.That(presence.Health, Is.EqualTo(100f), "the flag protects the person on that seat");
            Assert.That(m_engine.FinalDamage, Is.Empty);

            presence.StandUp(false, false);
            m_world.Module.Post(Event(rider.Id, 10f));
            m_world.Tick();
            AllFinish();
            Assert.That(presence.Health, Is.EqualTo(90f), "standing, the same avatar takes it");
        }

        [Test]
        public void DamageToTheSeatObjectStaysWithTheObjectAndItsRidersTakeNone()
        {
            (ScenePresence presence, MockClientAPI client, SceneObjectPart seat) = m_world.SeatedAvatar();
            seat.SetScriptEvents(UUID.Random(), (long)(ScriptEvents.on_damage | ScriptEvents.final_damage));
            PrivacyWorld.Avatar rider = new PrivacyWorld.Avatar { Presence = presence, Viewer = client };
            Wear(rider);

            m_world.Module.Post(Event(seat.UUID, 60f, targetIsObject: true));
            m_world.Tick();
            AllFinish();

            Assert.That(presence.Health, Is.EqualTo(100f), "armour plating does not hurt the people inside");
            Assert.That(m_engine.OnDamage.Select(p => p.LocalId), Is.EqualTo(new[] { seat.LocalId }));
            Assert.That(m_engine.FinalDamage.Select(p => p.LocalId), Is.EqualTo(new[] { seat.LocalId }), "the rider's attachments get no final_damage for it");
        }

        [Test]
        public void AnObjectWithRidersAndNoScriptIsAValidTargetThatChangesNothing()
        {
            (ScenePresence presence, MockClientAPI client, SceneObjectPart seat) = m_world.SeatedAvatar();

            m_world.Module.Post(Event(seat.UUID, 60f, targetIsObject: true));

            Assert.DoesNotThrow(() => m_world.Tick());
            Assert.That(presence.Health, Is.EqualTo(100f));
        }

        // ---- leaving

        [Test]
        public void AnAvatarThatCrossesWithAnOpenBatchTakesNothingFromIt()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            Wear(avatar);
            m_world.Module.Post(Event(avatar.Id, 10f));
            m_world.Tick();

            avatar.Presence.IsChildAgent = true;   // what the end of a crossing makes of the presence the region keeps
            AllFinish();

            Assert.That(avatar.Presence.Health, Is.EqualTo(100f));
            Assert.That(m_engine.FinalDamage, Is.Empty);
            Assert.That(m_world.Module.OpenBatches, Is.EqualTo(0));
            Assert.That(m_world.Scene.StatsReporter.Measurements.DroppedTotal(DamageDropReason.TargetLeft), Is.GreaterThanOrEqualTo(1));
        }

        [Test]
        public void AnAvatarThatIsRemovedWithEventsWaitingLeavesNothingBehind()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            Wear(avatar);
            m_world.Module.Post(Event(avatar.Id, 10f));
            m_world.Tick();
            m_world.Module.Post(Event(avatar.Id, 10f));
            m_world.Tick();
            Assert.That(m_world.Module.Waiting(avatar.Id), Is.EqualTo(1), "the setup");

            m_world.Scene.SceneContents.RemoveScenePresence(avatar.Id);
            m_world.Advance(10);
            m_world.Tick();

            Assert.That(m_world.Module.OpenBatches, Is.EqualTo(0));
            Assert.That(m_world.Module.Waiting(avatar.Id), Is.EqualTo(0));
        }

        // ---- two regions in one process

        [Test]
        public void TwoModulesInOneProcessShareNothing()
        {
            using (DamageWorld other = new DamageWorld(x: 1001, y: 1000))
            {
                RecordingDamageScripts otherEngine = new RecordingDamageScripts();
                other.Scene.RegisterModuleInterface<IScriptModule>(otherEngine);
                PrivacyWorld.Avatar here = m_world.Avatar();
                PrivacyWorld.Avatar there = other.Avatar();
                Wear(here);
                other.World.Wear(there).RootPart.SetScriptEvents(UUID.Random(), (long)ScriptEvents.on_damage);

                m_world.Module.Post(Event(here.Id, 10f));
                m_world.Tick();

                Assert.That(m_engine.OnDamage, Has.Count.EqualTo(1));
                Assert.That(otherEngine.OnDamage, Is.Empty);
                Assert.That(other.Module.OpenBatches, Is.EqualTo(0));
                other.Module.Post(Event(here.Id, 50f));   // an avatar of the other region's scene: not there
                other.Tick();
                Assert.That(here.Presence.Health, Is.EqualTo(100f), "no region acts on another region's avatar");
            }
        }
    }
}
