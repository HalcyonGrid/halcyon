using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Physics;
using Halcyon.Physics.Manager;
using Halcyon.Region.CoreModules.Avatar.Combat;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.Damage
{
    /// <summary>
    /// Collisions as a source of damage and the region's limits (handoff brief 123 item B6 stage 4, ADR scripting/0010 points 6, 9 and 13 and Amendments A1, A3, A4, A6 and A8): a prim whose damage is not 0 delivers it
    /// when it touches an avatar where damage is on, or an object that takes damage events, and is then deleted whole, with no collision event for its scripts; the rez flags act; <c>damage_limit</c>,
    /// <c>damage_throttle</c> and <c>hal_heal_throttle</c> bound what is applied. The collision arrives as the physics thread sends it (<see cref="SceneObjectPart.PhysicsCollision"/>); nothing changes until the
    /// region's frame (<see cref="DamageModule.Tick"/>).
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class CollisionDamageTests
    {
        private DamageWorld m_world;
        private RecordingDamageScripts m_engine;
        private readonly List<DamageEvent> m_applied = new List<DamageEvent>();
        private readonly List<uint> m_heard = new List<uint>();
        private uint m_nextLocalId = 72000;

        [SetUp]
        public void SetUp()
        {
            m_applied.Clear();
            m_heard.Clear();
            m_world = new DamageWorld();
            m_engine = new RecordingDamageScripts();
            m_world.Scene.RegisterModuleInterface<IScriptModule>(m_engine);
            m_world.Module.EventApplied += m_applied.Add;
            m_world.Scene.EventManager.OnScriptColliderStart += (id, args) => m_heard.Add(id);
        }

        [TearDown]
        public void TearDown() { m_world.Dispose(); }

        // ---- the setup

        /// <summary>A prim whose damage is <paramref name="damage"/>, heard by a script (<c>collision_start</c>), alone in its object.</summary>
        private SceneObjectPart Bolt(float damage = 25f, int type = 5, UUID? owner = null, bool heard = true)
        {
            UUID who = owner ?? UUID.Random();
            SceneObjectPart part = new SceneObjectPart(who, PrimitiveBaseShape.CreateBox(), new Vector3(60f, 60f, PrivacyWorld.Ground + 5f), Quaternion.Identity, Vector3.Zero, false) { Name = "Bolt", LocalId = m_nextLocalId++, OwnerID = who };
            part.Damage = damage;
            part.DamageType = type;
            m_world.Scene.AddNewSceneObject(new SceneObjectGroup(part), false);
            if (heard)
                part.SetScriptEvents(UUID.Random(), (long)ScriptEvents.collision_start);
            return part;
        }

        /// <summary>An object with no damage: a rock, which takes no damage event (no handler, nobody seated).</summary>
        private SceneObjectPart Rock(ScriptEvents handles = ScriptEvents.None, UUID? rezzer = null)
        {
            SceneObjectPart part = new SceneObjectPart(UUID.Random(), PrimitiveBaseShape.CreateBox(), new Vector3(70f, 70f, PrivacyWorld.Ground + 1f), Quaternion.Identity, Vector3.Zero, false) { Name = "Rock", LocalId = m_nextLocalId++, OwnerID = UUID.Random() };
            SceneObjectGroup group = new SceneObjectGroup(part);
            if (rezzer.HasValue)
                group.SetRezOrigin(rezzer.Value, null);
            m_world.Scene.AddNewSceneObject(group, false);
            if (handles != ScriptEvents.None)
                part.SetScriptEvents(UUID.Random(), (long)handles);
            return part;
        }

        private static void TouchAvatar(SceneObjectPart prim, ScenePresence avatar)
        {
            prim.PhysicsCollision(new CollisionEventUpdate { Type = CollisionEventUpdateType.CharacterCollisionBegan, OtherColliderLocalId = avatar.LocalId });
        }

        private static void TouchPrim(SceneObjectPart prim, SceneObjectPart other)
        {
            prim.PhysicsCollision(new CollisionEventUpdate { Type = CollisionEventUpdateType.CollisionBegan, OtherColliderLocalId = other.LocalId, OtherColliderUUID = other.UUID });
        }

        private static void TouchLand(SceneObjectPart prim)
        {
            prim.PhysicsCollision(new CollisionEventUpdate { Type = CollisionEventUpdateType.LandCollisionBegan, CollisionLocation = new Vector3(60f, 60f, PrivacyWorld.Ground) });
        }

        private static bool Gone(SceneObjectPart part)
        {
            return part.ParentGroup == null || part.ParentGroup.IsDeleted;
        }

        // ---- an avatar

        [Test]
        public void ADamagePrimThatTouchesAnAvatarWhereDamageIsOnDeliversItsAmountAndTypeAndTheFrameDeletesItWholeAndItsScriptsHearNothing()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            SceneObjectPart bolt = Bolt(25f, 5);
            SceneObjectPart child = new SceneObjectPart(bolt.OwnerID, PrimitiveBaseShape.CreateBox(), new Vector3(61f, 60f, PrivacyWorld.Ground + 5f), Quaternion.Identity, Vector3.Zero, false) { Name = "Fin", LocalId = m_nextLocalId++, OwnerID = bolt.OwnerID };
            bolt.ParentGroup.AddPart(child);

            TouchAvatar(bolt, avatar.Presence);

            Assert.That(avatar.Presence.Health, Is.EqualTo(100f), "nothing changes on the physics thread");
            Assert.That(Gone(bolt), Is.False, "and nothing is deleted there");

            m_world.Tick();

            Assert.That(avatar.Presence.Health, Is.EqualTo(75f));
            DamageEvent applied = m_applied.Single();
            Assert.That((applied.Source, applied.Type, applied.Amount, applied.OriginalAmount, applied.Target), Is.EqualTo((DamageSource.Collision, 5, 25f, 25f, avatar.Id)));
            Assert.That((applied.SourcePart, applied.SourceOwner), Is.EqualTo((bolt.UUID, bolt.OwnerID)));
            Assert.That(applied.SourceInfo?.Key, Is.EqualTo(bolt.UUID), "the source as the target's scripts see it was taken before the prim was gone");
            Assert.That(Gone(bolt), Is.True, "deleted at once");
            Assert.That(m_world.Scene.GetSceneObjectPart(child.UUID), Is.Null, "whole: the fin too");
            Assert.That(m_heard, Is.Empty, "its scripts get no collision_start for that touch");
        }

        [Test]
        public void ANegativeDamageOnAPrimHealsWhatItTouches()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            m_world.Hit(avatar, 60f);
            SceneObjectPart balm = Bolt(-20f, 0);

            TouchAvatar(balm, avatar.Presence);
            m_world.Tick();

            Assert.That(avatar.Presence.Health, Is.EqualTo(60f).Within(0.5f), "40 left, 20 given back");
            Assert.That(Gone(balm), Is.True);
        }

        [Test]
        public void WhereDamageIsOffItIsAnOrdinaryCollisionAndThePrimLives()
        {
            using DamageWorld safe = new DamageWorld(entireRegion: false, oldSetting: true, x: 1030, y: 1000);
            List<uint> heardThere = new List<uint>();
            safe.Scene.EventManager.OnScriptColliderStart += (id, args) => heardThere.Add(id);
            PrivacyWorld.Avatar avatar = safe.Avatar();
            SceneObjectPart bolt = new SceneObjectPart(UUID.Random(), PrimitiveBaseShape.CreateBox(), new Vector3(60f, 60f, 30f), Quaternion.Identity, Vector3.Zero, false) { Name = "Bolt", LocalId = 73100, Damage = 25f };
            safe.Scene.AddNewSceneObject(new SceneObjectGroup(bolt), false);
            bolt.SetScriptEvents(UUID.Random(), (long)ScriptEvents.collision_start);

            TouchAvatar(bolt, avatar.Presence);
            safe.Tick();

            Assert.That(avatar.Presence.Health, Is.EqualTo(100f));
            Assert.That(Gone(bolt), Is.False, "the prim lives");
            Assert.That(heardThere, Is.EqualTo(new[] { bolt.LocalId }), "and it is an ordinary collision: its script hears it");
        }

        [Test]
        public void AnInvulnerableAvatarMakesItAnOrdinaryCollisionAndThePrimLives()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            avatar.Presence.StartInvulnerability(10_000);
            SceneObjectPart bolt = Bolt();

            TouchAvatar(bolt, avatar.Presence);
            m_world.Tick();

            Assert.That(avatar.Presence.Health, Is.EqualTo(100f));
            Assert.That(Gone(bolt), Is.False);
            Assert.That(m_heard, Is.EqualTo(new[] { bolt.LocalId }));
        }

        [TestCase("phantom")]
        [TestCase("volume detect")]
        public void APhantomOrVolumeDetectPrimDeliversNothing(string kind)
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            SceneObjectPart bolt = Bolt();
            if (kind == "phantom")
                bolt.ParentGroup.UpdateFlags(false, false, true, false, null);
            else
                bolt.VolumeDetectActive = true;

            TouchAvatar(bolt, avatar.Presence);
            m_world.Tick();

            Assert.That(avatar.Presence.Health, Is.EqualTo(100f));
            Assert.That(Gone(bolt), Is.False);
        }

        [Test]
        public void AnAttachmentNeverDeliversCollisionDamage()
        {
            PrivacyWorld.Avatar wearer = m_world.Avatar(60f, 60f);
            PrivacyWorld.Avatar other = m_world.Avatar();
            SceneObjectGroup hat = m_world.World.Wear(wearer);
            hat.RootPart.Damage = 25f;

            TouchAvatar(hat.RootPart, other.Presence);
            m_world.Tick();

            Assert.That(other.Presence.Health, Is.EqualTo(100f), "an attachment has no body");
            Assert.That(Gone(hat.RootPart), Is.False);
        }

        [Test]
        public void ASeatedAvatarHasNoBodyForACollisionToHit()
        {
            (ScenePresence presence, _, _) = m_world.SeatedAvatar();
            SceneObjectPart bolt = Bolt();
            Assert.That(m_world.Scene.GetScenePresence(presence.LocalId), Is.SameAs(presence), "the setup: the physics thread finds the avatar by its local id");

            TouchAvatar(bolt, presence);
            m_world.Tick();

            Assert.That(presence.Health, Is.EqualTo(100f));
            Assert.That(Gone(bolt), Is.False, "no stand-in in 10.1: an ordinary collision");
        }

        // ---- A8: one delivery, to a contact that can take damage

        [Test]
        public void TwoAvatarsTouchedInOneFrameAreOneDelivery()
        {
            PrivacyWorld.Avatar one = m_world.Avatar(128f, 128f);
            PrivacyWorld.Avatar two = m_world.Avatar(129f, 128f);
            SceneObjectPart bolt = Bolt(25f);

            TouchAvatar(bolt, one.Presence);
            TouchAvatar(bolt, two.Presence);
            m_world.Tick();

            Assert.That(m_applied, Has.Count.EqualTo(1), "one delivery");
            Assert.That((100f - one.Presence.Health) + (100f - two.Presence.Health), Is.EqualTo(25f).Within(0.01f), "to one of them, once");
            Assert.That(Gone(bolt), Is.True);
        }

        [Test]
        public void APrimThatTouchesAPlainObjectAndThenAnAvatarInOneFrameDeliversToTheAvatar()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            SceneObjectPart rock = Rock();
            SceneObjectPart bolt = Bolt(25f);

            TouchPrim(bolt, rock);
            TouchAvatar(bolt, avatar.Presence);
            m_world.Tick();

            Assert.That(avatar.Presence.Health, Is.EqualTo(75f), "not the first contact: the one that can take damage");
            Assert.That(Gone(bolt), Is.True);
        }

        [Test]
        public void AndTheOtherWayRoundToo()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            SceneObjectPart rock = Rock();
            SceneObjectPart bolt = Bolt(25f);

            TouchAvatar(bolt, avatar.Presence);
            TouchPrim(bolt, rock);
            m_world.Tick();

            Assert.That(avatar.Presence.Health, Is.EqualTo(75f));
            Assert.That(Gone(bolt), Is.True);
        }

        [Test]
        public void ThePlainObjectItTouchedFirstWasAnOrdinaryCollisionThatTheScriptHeard()
        {
            SceneObjectPart rock = Rock();
            SceneObjectPart bolt = Bolt(25f);

            TouchPrim(bolt, rock);
            m_world.Tick();

            Assert.That(Gone(bolt), Is.False, "a plain object takes no damage event: the prim lives");
            Assert.That(m_heard, Is.EqualTo(new[] { bolt.LocalId }), "and its script hears the touch");
        }

        [Test]
        public void ATouchOfAnObjectThatTakesDamageAndOfAnAvatarInOneFrameIsOneDeliveryToTheFirstThatCanTakeIt()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            SceneObjectPart target = Rock(ScriptEvents.on_damage | ScriptEvents.final_damage);
            SceneObjectPart bolt = Bolt(25f);

            TouchPrim(bolt, target);
            TouchAvatar(bolt, avatar.Presence);
            m_world.Tick();

            Assert.That(m_engine.OnDamage.Select(p => p.LocalId), Is.EqualTo(new[] { target.LocalId }), "the object was asked");
            Assert.That(avatar.Presence.Health, Is.EqualTo(100f), "and the avatar was not hurt: one delivery, not two");
            Assert.That(Gone(bolt), Is.True);
        }

        // ---- A4 and the owner's invulnerability

        [Test]
        public void AnAvatarBannedFromTheTargetsParcelOwnsAPrimThatDeliversNothing()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            PrivacyWorld.Avatar shooter = m_world.Avatar(60f, 60f);
            m_world.ParcelAt(128f, 128f).landData.SetAccessEntry(shooter.Id, AccessList.Ban, default);
            SceneObjectPart bolt = Bolt(25f, 5, owner: shooter.Id);

            TouchAvatar(bolt, avatar.Presence);
            m_world.Tick();

            Assert.That(avatar.Presence.Health, Is.EqualTo(100f));
            Assert.That(Gone(bolt), Is.False, "delivers nothing: an ordinary collision, the prim lives");
        }

        [Test]
        public void AnAvatarBannedFromItsOwnParcelTakesNoCollisionDamage()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            m_world.ParcelAt(128f, 128f).landData.SetAccessEntry(avatar.Id, AccessList.Ban, default);
            SceneObjectPart bolt = Bolt(25f);

            TouchAvatar(bolt, avatar.Presence);
            m_world.Tick();

            Assert.That(avatar.Presence.Health, Is.EqualTo(100f));
            Assert.That(Gone(bolt), Is.False);
        }

        [Test]
        public void DamageFromAnInvulnerableAvatarsPrimIsDropped()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            PrivacyWorld.Avatar shooter = m_world.Avatar(60f, 60f);
            shooter.Presence.StartInvulnerability(10_000);
            SceneObjectPart bolt = Bolt(25f, 5, owner: shooter.Id);

            TouchAvatar(bolt, avatar.Presence);
            m_world.Tick();

            Assert.That(avatar.Presence.Health, Is.EqualTo(100f), "an invulnerable avatar can neither deal nor receive damage (ADR point 6)");
            Assert.That(Gone(bolt), Is.False);
        }

        [Test]
        public void DamageWhoseSourceAnInvulnerableAvatarOwnsIsDroppedWhateverTheSource()
        {
            PrivacyWorld.Avatar target = m_world.Avatar();
            PrivacyWorld.Avatar shooter = m_world.Avatar(60f, 60f);
            shooter.Presence.StartInvulnerability(10_000);

            m_world.Hit(target, 30f, DamageSource.Collision, owner: shooter.Id);
            m_world.Hit(target, 30f, DamageSource.Script, owner: shooter.Id);
            m_world.Hit(target, 30f, DamageSource.Impact, owner: shooter.Id);
            Assert.That(target.Presence.Health, Is.EqualTo(100f), "by collision, by a script and by impact");

            SceneObjectPart gun = Bolt(0f, heard: false);
            gun.OwnerID = shooter.Id;
            Assert.That(m_world.Module.PostScriptDamage(gun, target.Presence, null, 30f, 0), Is.Not.EqualTo(ScriptDamageOutcome.ThrottledWarn), "the call itself says nothing");
            m_world.Tick();
            Assert.That(target.Presence.Health, Is.EqualTo(100f), "nor does llDamage from an object the invulnerable avatar owns");

            m_world.Advance(11_000);
            m_world.Hit(target, 30f, DamageSource.Script, owner: shooter.Id);
            Assert.That(target.Presence.Health, Is.EqualTo(70f), "when the time is over it hurts again");
        }

        // ---- an object as a target (A1)

        [Test]
        public void ADamagePrimThatTouchesAnObjectWithAnOnDamageHandlerDeliversToThatObjectAndDies()
        {
            SceneObjectPart target = Rock(ScriptEvents.on_damage);
            SceneObjectPart bolt = Bolt(25f, 5);

            TouchPrim(bolt, target);
            Assert.That(m_engine.Posts, Is.Empty, "nothing on the physics thread");
            m_world.Tick();

            DamagePost post = m_engine.OnDamage.Single().Post;
            Assert.That(m_engine.OnDamage.Single().LocalId, Is.EqualTo(target.LocalId));
            Assert.That((post.Details.Single().Amount, post.Details.Single().DamageType, post.Details.Single().Key), Is.EqualTo((25f, 5, bolt.UUID)));
            Assert.That(Gone(bolt), Is.True);
            Assert.That(m_heard, Is.Empty);
        }

        [Test]
        public void AVehicleWithASitterAndNoScriptTakesTheHitAndItsSitterTakesNoneOfIt()
        {
            (ScenePresence rider, _, SceneObjectPart seat) = m_world.SeatedAvatar();
            SceneObjectPart bolt = Bolt(25f);

            TouchPrim(bolt, seat);
            m_world.Tick();

            Assert.That(Gone(bolt), Is.True, "delivered to the object, and it died");
            Assert.That(rider.Health, Is.EqualTo(100f), "A1: a hit on a ridden object is a hit on that object only");
            Assert.That(m_engine.Posts, Is.Empty, "no handler to ask");
            Assert.That(m_applied, Is.Empty);
        }

        [Test]
        public void AVehicleWithAHandlerLetsItsScriptsSeeTheHitAndItsRidersTakeNone()
        {
            (ScenePresence rider, _, SceneObjectPart seat) = m_world.SeatedAvatar();
            seat.SetScriptEvents(UUID.Random(), (long)(ScriptEvents.on_damage | ScriptEvents.final_damage));
            SceneObjectPart bolt = Bolt(25f);

            TouchPrim(bolt, seat);
            m_world.Tick();

            Assert.That(m_engine.OnDamage.Select(p => p.LocalId), Is.EqualTo(new[] { seat.LocalId }));
            Assert.That(rider.Health, Is.EqualTo(100f));
            Assert.That(Gone(bolt), Is.True);
        }

        [Test]
        public void APlainObjectAndTheTerrainAreOrdinaryCollisionsAndThePrimLives()
        {
            SceneObjectPart rock = Rock();
            SceneObjectPart bolt = Bolt(25f);

            TouchPrim(bolt, rock);
            TouchLand(bolt);
            m_world.Tick();

            Assert.That(Gone(bolt), Is.False);
            Assert.That(m_engine.Posts, Is.Empty);
        }

        [Test]
        public void AnObjectWhereDamageIsOffTakesNothingEvenWithAHandler()
        {
            using DamageWorld safe = new DamageWorld(entireRegion: false, oldSetting: true, x: 1040, y: 1000);
            RecordingDamageScripts engine = new RecordingDamageScripts();
            safe.Scene.RegisterModuleInterface<IScriptModule>(engine);
            SceneObjectPart target = new SceneObjectPart(UUID.Random(), PrimitiveBaseShape.CreateBox(), new Vector3(70f, 70f, 30f), Quaternion.Identity, Vector3.Zero, false) { Name = "Target", LocalId = 73200 };
            safe.Scene.AddNewSceneObject(new SceneObjectGroup(target), false);
            target.SetScriptEvents(UUID.Random(), (long)ScriptEvents.on_damage);
            SceneObjectPart bolt = new SceneObjectPart(UUID.Random(), PrimitiveBaseShape.CreateBox(), new Vector3(60f, 60f, 30f), Quaternion.Identity, Vector3.Zero, false) { Name = "Bolt", LocalId = 73201, Damage = 25f };
            safe.Scene.AddNewSceneObject(new SceneObjectGroup(bolt), false);

            TouchPrim(bolt, target);
            safe.Tick();

            Assert.That(engine.Posts, Is.Empty);
            Assert.That(Gone(bolt), Is.False);
        }

        // ---- the subscription

        [Test]
        public void APrimWithDamageAndNoScriptIsSubscribedToCollisions()
        {
            SceneObjectPart bolt = Bolt(25f, heard: false);

            Assert.That(bolt.CheckForScriptCollisionEventsAndSubscribe(), Is.True);
            Assert.That(bolt.ParentGroup.WantsCollisionEvents, Is.True);
        }

        [Test]
        public void AnObjectWithOnlyAnOnDamageOrFinalDamageHandlerIsSubscribedToCollisions()
        {
            SceneObjectPart onDamage = Rock(ScriptEvents.on_damage);
            SceneObjectPart finalDamage = Rock(ScriptEvents.final_damage);

            Assert.That(onDamage.CheckForScriptCollisionEventsAndSubscribe(), Is.True);
            Assert.That(onDamage.ParentGroup.WantsCollisionEvents, Is.True);
            Assert.That(finalDamage.CheckForScriptCollisionEventsAndSubscribe(), Is.True);
            Assert.That(finalDamage.ParentGroup.WantsCollisionEvents, Is.True);
        }

        [Test]
        public void APlainPrimIsNotSubscribed()
        {
            SceneObjectPart rock = Rock();

            Assert.That(rock.CheckForScriptCollisionEventsAndSubscribe(), Is.False);
            Assert.That(rock.ParentGroup.WantsCollisionEvents, Is.False);
        }

        [Test]
        public void ADamageOnAChildPrimSubscribesTheObject()
        {
            SceneObjectPart rock = Rock();
            SceneObjectPart fin = new SceneObjectPart(rock.OwnerID, PrimitiveBaseShape.CreateBox(), new Vector3(71f, 70f, PrivacyWorld.Ground + 1f), Quaternion.Identity, Vector3.Zero, false) { Name = "Fin", LocalId = m_nextLocalId++, OwnerID = rock.OwnerID };
            rock.ParentGroup.AddPart(fin);
            fin.Damage = 10f;

            Assert.That(rock.ParentGroup.WantsCollisionEvents, Is.True, "the object is told of its collisions when any prim of it has damage");
        }

        [Test]
        public void AnObjectWithADieOnCollideFlagAndNoScriptIsSubscribed()
        {
            SceneObjectPart dust = Rock();
            dust.DieOnCollide = true;

            Assert.That(dust.CheckForScriptCollisionEventsAndSubscribe(), Is.True);
            Assert.That(dust.ParentGroup.WantsCollisionEvents, Is.True);
        }

        // ---- the rez flags

        [TestCase("avatar")]
        [TestCase("prim")]
        [TestCase("land")]
        public void DieOnCollideDeletesTheObjectAtItsFirstCollisionOfAnyKindWithNoScriptInIt(string kind)
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            SceneObjectPart rock = Rock();
            SceneObjectPart dust = Bolt(0f, heard: false);
            dust.DieOnCollide = true;

            switch (kind)
            {
                case "avatar": TouchAvatar(dust, avatar.Presence); break;
                case "prim": TouchPrim(dust, rock); break;
                default: TouchLand(dust); break;
            }

            Assert.That(Gone(dust), Is.False, "not on the physics thread");
            m_world.Tick();
            Assert.That(Gone(dust), Is.True);
            Assert.That(avatar.Presence.Health, Is.EqualTo(100f), "it has no damage: nothing was hurt");
        }

        [Test]
        public void ADieOnCollideObjectThatDeliversDamageIsDeletedOnceAndTheDamageIsDelivered()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            SceneObjectPart bolt = Bolt(25f);
            bolt.DieOnCollide = true;

            TouchAvatar(bolt, avatar.Presence);
            TouchLand(bolt);
            m_world.Tick();

            Assert.That(avatar.Presence.Health, Is.EqualTo(75f));
            Assert.That(Gone(bolt), Is.True);
        }

        [Test]
        public void NoCollideOwnerGivesNeitherAnEventNorDamageWithTheOwnerAndStillHurtsAnyoneElse()
        {
            PrivacyWorld.Avatar owner = m_world.Avatar(128f, 128f);
            PrivacyWorld.Avatar other = m_world.Avatar(130f, 128f);
            SceneObjectPart bolt = Bolt(25f, 5, owner: owner.Id);
            bolt.NoCollideOwner = true;
            bolt.DieOnCollide = true;

            TouchAvatar(bolt, owner.Presence);
            m_world.Tick();

            Assert.That(owner.Presence.Health, Is.EqualTo(100f), "no damage with the owner");
            Assert.That(Gone(bolt), Is.False, "no collision with the owner at all: not even DIE_ON_COLLIDE");
            Assert.That(m_heard, Is.Empty, "and no collision event for its script");

            TouchAvatar(bolt, other.Presence);
            m_world.Tick();

            Assert.That(other.Presence.Health, Is.EqualTo(75f));
            Assert.That(Gone(bolt), Is.True);
        }

        [Test]
        public void NoCollideOwnerSilencesTheOwnersImpactDamageToo()
        {
            PrivacyWorld.Avatar owner = m_world.Avatar();
            SceneObjectPart rock = Rock();
            rock.OwnerID = owner.Id;
            rock.NoCollideOwner = true;

            owner.Presence.HandleImpact(rock, new Vector3(10f, 0f, 0f), 300f);
            m_world.Tick();

            Assert.That(owner.Presence.Health, Is.EqualTo(100f));
        }

        [Test]
        public void NoCollideFamilyGivesNeitherAnEventNorDamageWithObjectsOfTheSameRezzerAndItsRezzer()
        {
            UUID rezzer = UUID.Random();
            SceneObjectPart bolt = Bolt(25f, 5);
            bolt.ParentGroup.SetRezOrigin(rezzer, null);
            bolt.NoCollideFamily = true;
            SceneObjectPart sibling = Rock(ScriptEvents.on_damage | ScriptEvents.collision_start, rezzer);
            SceneObjectPart stranger = Rock(ScriptEvents.on_damage, UUID.Random());

            TouchPrim(bolt, sibling);
            m_world.Tick();
            Assert.That(m_engine.Posts, Is.Empty, "a sibling takes no damage from it");
            Assert.That(Gone(bolt), Is.False);
            Assert.That(m_heard, Is.Empty, "the bolt's script hears nothing of it");

            sibling.PhysicsCollision(new CollisionEventUpdate { Type = CollisionEventUpdateType.CollisionBegan, OtherColliderLocalId = bolt.LocalId, OtherColliderUUID = bolt.UUID });
            Assert.That(m_heard, Is.Empty, "and the sibling hears nothing of the bolt either");

            TouchPrim(bolt, stranger);
            m_world.Tick();
            Assert.That(m_engine.OnDamage.Select(p => p.LocalId), Is.EqualTo(new[] { stranger.LocalId }), "an object of another rezzer does");
            Assert.That(Gone(bolt), Is.True);
        }

        [Test]
        public void NoCollideFamilyIncludesAnAvatarThatRezzedTheObject()
        {
            PrivacyWorld.Avatar rezzer = m_world.Avatar();
            SceneObjectPart bolt = Bolt(25f);
            bolt.ParentGroup.SetRezOrigin(rezzer.Id, null);
            bolt.NoCollideFamily = true;

            TouchAvatar(bolt, rezzer.Presence);
            m_world.Tick();

            Assert.That(rezzer.Presence.Health, Is.EqualTo(100f));
            Assert.That(Gone(bolt), Is.False);
        }

        [Test]
        public void WithNoFlagsTheOwnerIsHurtLikeAnyoneElse()
        {
            PrivacyWorld.Avatar owner = m_world.Avatar();
            SceneObjectPart bolt = Bolt(25f, 5, owner: owner.Id);

            TouchAvatar(bolt, owner.Presence);
            m_world.Tick();

            Assert.That(owner.Presence.Health, Is.EqualTo(75f));
        }

        [Test]
        public void APrimOfALinkSetThatHasDamageInAChildKeepsImpactDamageOffForTheObject()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            SceneObjectPart rock = Rock();
            SceneObjectPart fin = new SceneObjectPart(rock.OwnerID, PrimitiveBaseShape.CreateBox(), new Vector3(71f, 70f, PrivacyWorld.Ground + 1f), Quaternion.Identity, Vector3.Zero, false) { Name = "Fin", LocalId = m_nextLocalId++, OwnerID = rock.OwnerID };
            rock.ParentGroup.AddPart(fin);
            fin.Damage = 10f;

            avatar.Presence.HandleImpact(rock, new Vector3(10f, 0f, 0f), 300f);
            m_world.Tick();

            Assert.That(avatar.Presence.Health, Is.EqualTo(100f), "its damage is a collision's: the two never add");
        }

        // ---- the limits

        private SceneObjectPart Hat(PrivacyWorld.Avatar wearer)
        {
            SceneObjectGroup hat = m_world.World.Wear(wearer);
            hat.RootPart.SetScriptEvents(UUID.Random(), (long)(ScriptEvents.on_damage | ScriptEvents.final_damage));
            return hat.RootPart;
        }

        private static DamageEvent Event(UUID target, float amount, UUID? source = null)
        {
            return new DamageEvent { Target = target, Amount = amount, OriginalAmount = amount, Source = DamageSource.Script, SourcePart = source ?? UUID.Zero };
        }

        [Test]
        public void DamageLimitCapsAnEventBeforeOnDamageAndAgainAfterIt()
        {
            m_world.Settings(s => s.DamageLimit = 30.0);
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            Hat(avatar);

            m_world.Module.Post(Event(avatar.Id, 80f));
            m_world.Tick();

            DamageDetail seen = m_engine.OnDamage.Single().Post.Details.Single();
            Assert.That((seen.Amount, seen.Original), Is.EqualTo((30f, 80f)), "the handler sees the capped amount; the original is what the source asked");

            m_engine.OnDamage.Single().Post.Batch.Adjust(0, 500f, UUID.Random(), "greedy");
            m_engine.OnDamage.Single().Post.Ended();
            m_world.Advance(10);
            m_world.Tick();

            Assert.That(avatar.Presence.Health, Is.EqualTo(70f), "a script that raised it past the limit gets the limit");
            Assert.That(m_engine.FinalDamage.Single().Post.Details.Single().Amount, Is.EqualTo(30f), "and final_damage says what was applied");
        }

        [Test]
        public void WithTheLimitAtZeroNothingIsCapped()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();

            m_world.Hit(avatar, 80f);

            Assert.That(avatar.Presence.Health, Is.EqualTo(20f).Within(0.01f));
        }

        [Test]
        public void TheLimitDoesNotCapHealing()
        {
            m_world.Settings(s => { s.DamageLimit = 30.0; s.HealthRegenRate = 0.0; });
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            avatar.Presence.Health = 10f;

            m_world.Hit(avatar, -80f);

            Assert.That(avatar.Presence.Health, Is.EqualTo(90f), "healing is capped by hal_heal_throttle only, and that is unset");
        }

        [Test]
        public void DamageThrottleCapsWhatOneSourceDoesToOneTargetInAnySecond()
        {
            m_world.Settings(s => { s.DamageThrottle = 50.0; s.HealthRegenRate = 0.0; });
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            SceneObjectPart rock = Rock();

            m_world.Hit(avatar, 30f, part: rock.UUID);
            Assert.That(avatar.Presence.Health, Is.EqualTo(70f));
            m_world.Advance(100);
            m_world.Hit(avatar, 30f, part: rock.UUID);
            Assert.That(avatar.Presence.Health, Is.EqualTo(50f), "20 of the 30: the second's 50 is spent");
            m_world.Advance(100);
            m_world.Hit(avatar, 30f, part: rock.UUID);
            Assert.That(avatar.Presence.Health, Is.EqualTo(50f), "nothing left of the second");

            m_world.Advance(801);   // the first 30 left the window (a second old), the 20 did not
            m_world.Hit(avatar, 30f, part: rock.UUID);
            Assert.That(avatar.Presence.Health, Is.EqualTo(20f), "30 more: the window holds 20 and 30");
        }

        [Test]
        public void DamageThrottleCountsEachSourceAndEachTargetOnItsOwn()
        {
            m_world.Settings(s => { s.DamageThrottle = 50.0; s.HealthRegenRate = 0.0; });
            PrivacyWorld.Avatar one = m_world.Avatar(128f, 128f);
            PrivacyWorld.Avatar two = m_world.Avatar(130f, 128f);
            SceneObjectPart rock = Rock(), other = Rock();

            m_world.Hit(one, 50f, part: rock.UUID);
            m_world.Hit(one, 50f, part: rock.UUID);
            Assert.That(one.Presence.Health, Is.EqualTo(50f), "the first source is spent");
            m_world.Hit(one, 20f, part: other.UUID);
            Assert.That(one.Presence.Health, Is.EqualTo(30f), "another source has a budget of its own");
            m_world.Hit(two, 50f, part: rock.UUID);
            Assert.That(two.Presence.Health, Is.EqualTo(50f), "and so does another target");
        }

        [Test]
        public void DamageThrottleLeavesHealingAlone()
        {
            m_world.Settings(s => { s.DamageThrottle = 10.0; s.HealthRegenRate = 0.0; });
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            avatar.Presence.Health = 20f;
            SceneObjectPart rock = Rock();

            m_world.Hit(avatar, -50f, part: rock.UUID);

            Assert.That(avatar.Presence.Health, Is.EqualTo(70f));
        }

        [Test]
        public void HealThrottleWhenSetCapsWhatAllSourcesTogetherHealOneTargetInAnySecond()
        {
            m_world.Settings(s => { s.HealThrottle = 20.0; s.HealthRegenRate = 0.0; });
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            avatar.Presence.Health = 10f;
            SceneObjectPart rock = Rock(), other = Rock();

            m_world.Hit(avatar, -15f, part: rock.UUID);
            Assert.That(avatar.Presence.Health, Is.EqualTo(25f));
            m_world.Advance(100);
            m_world.Hit(avatar, -15f, part: rock.UUID);
            Assert.That(avatar.Presence.Health, Is.EqualTo(30f), "5 of the 15");
            m_world.Hit(avatar, -15f, part: other.UUID);
            Assert.That(avatar.Presence.Health, Is.EqualTo(30f), "the bound is the target's: another healer shares the 20 and the 20 are spent (review of the damage build, finding M2)");
            m_world.Advance(1001);
            m_world.Hit(avatar, -15f, part: rock.UUID);
            Assert.That(avatar.Presence.Health, Is.EqualTo(45f), "a second later it is allowed again");
        }

        // ---- a collision the avatar forwards is not the object's own touch (finding L2)

        [Test]
        public void AWornObjectThatDiesOnCollisionIsNotDeletedWhenItsWearerBumpsAPrim()
        {
            PrivacyWorld.Avatar wearer = m_world.Avatar();
            SceneObjectGroup hat = m_world.World.Wear(wearer);
            hat.RootPart.DieOnCollide = true;
            SceneObjectPart wall = Rock();
            Assert.That(hat.WantsCollisionEvents, Is.True, "the avatar forwards its collisions to it");

            wearer.Presence.ForwardCollisionUpdate(new CollisionEventUpdate { Type = CollisionEventUpdateType.CollisionBegan, OtherColliderLocalId = wall.LocalId, OtherColliderUUID = wall.UUID });
            m_world.Tick();

            Assert.That(hat.IsDeleted, Is.False, "the flag is for the object's own body, which a worn object has none of");
            Assert.That(wearer.Presence.GetAttachments(), Does.Contain(hat));
        }

        [Test]
        public void AnObjectThatDiesOnCollisionStillDiesOfItsOwnTouch()
        {
            SceneObjectPart rock = Rock();
            rock.DieOnCollide = true;
            SceneObjectPart wall = Rock();

            TouchPrim(rock, wall);
            m_world.Tick();

            Assert.That(Gone(rock), Is.True);
        }

        [Test]
        public void ADamageObjectRegisteredForABotsCollisionsDeliversNothingAtADistanceAndLives()
        {
            PrivacyWorld.Avatar bot = m_world.Avatar(40f, 40f);
            PrivacyWorld.Avatar bystander = m_world.Avatar(200f, 200f);
            SceneObjectPart controller = Bolt(25f, 5);
            bot.Presence.RegisterGroupToCollisionUpdates(controller.ParentGroup);

            bot.Presence.ForwardCollisionUpdate(new CollisionEventUpdate { Type = CollisionEventUpdateType.CharacterCollisionBegan, OtherColliderLocalId = bystander.Presence.LocalId });
            m_world.Tick();

            Assert.That(bystander.Presence.Health, Is.EqualTo(100f), "the bot bumped somebody: the object is not what touched them");
            Assert.That(Gone(controller), Is.False);
        }

        // ---- the physics thread does no ban check (finding L4)

        [Test]
        public void ABannedAvatarsTouchIsDecidedByTheFrameAndNotThePhysicsThread()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            m_world.ParcelAt(128f, 128f).landData.SetAccessEntry(avatar.Id, AccessList.Ban, default);
            SceneObjectPart bolt = Bolt(25f);

            TouchAvatar(bolt, avatar.Presence);
            Assert.That(m_heard, Is.Empty, "the physics thread claimed the touch without asking the ban list (it can take a call to the user service)");

            m_world.Tick();

            Assert.That(avatar.Presence.Health, Is.EqualTo(100f), "the frame asked, and the ban stopped it");
            Assert.That(Gone(bolt), Is.False, "the prim lives");
            Assert.That(bolt.ParentGroup.TryClaimDamageDelivery(), Is.True, "and its claim was given back");
        }

        [Test]
        public void HealThrottleUnsetLeavesHealingUncappedAndDoesNotTouchDamage()
        {
            m_world.Settings(s => { s.HealThrottle = null; s.HealthRegenRate = 0.0; });
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            avatar.Presence.Health = 10f;
            SceneObjectPart rock = Rock();

            m_world.Hit(avatar, -40f, part: rock.UUID);
            m_world.Hit(avatar, -40f, part: rock.UUID);
            Assert.That(avatar.Presence.Health, Is.EqualTo(90f));

            m_world.Settings(s => s.HealThrottle = 5.0);
            m_world.Hit(avatar, 60f, part: rock.UUID);
            Assert.That(avatar.Presence.Health, Is.EqualTo(30f), "a heal throttle does not cap damage");
        }
    }
}
