using System.Collections.Generic;
using Halcyon.Framework;
using System.Linq;
using Halcyon.Region.CoreModules.Avatar.Combat;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.Damage
{
    /// <summary>
    /// Amendment A3 as kept after the review of the damage build (handoff brief 123 item B6, finding H1): damage that is off where an object is made carries no damage for the whole life of the object, not only at the rez.
    /// A root server flag bit (<see cref="SceneObjectPart.DamageBarred"/>) makes every setter of damage do nothing and a damage that is stored is not delivered. The rez paths are in <c>LslRezDerezFunctionTests</c>
    /// (they need the rezzer's inventory); this is the object itself, a dropped attachment and the delivery.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class DamageBarTests
    {
        private DamageWorld m_world;
        private readonly List<uint> m_heard = new List<uint>();
        private uint m_nextLocalId = 74000;

        [SetUp]
        public void SetUp()
        {
            m_heard.Clear();
            m_world = new DamageWorld();
            m_world.Scene.EventManager.OnScriptColliderStart += (id, args) => m_heard.Add(id);
        }

        [TearDown]
        public void TearDown() { m_world.Dispose(); }

        private SceneObjectPart Bolt(float damage = 0f)
        {
            UUID who = UUID.Random();
            SceneObjectPart part = new SceneObjectPart(who, PrimitiveBaseShape.CreateBox(), new Vector3(60f, 60f, PrivacyWorld.Ground + 5f), Quaternion.Identity, Vector3.Zero, false) { Name = "Bolt", LocalId = m_nextLocalId++, OwnerID = who };
            m_world.Scene.AddNewSceneObject(new SceneObjectGroup(part), false);
            part.Damage = damage;
            part.SetScriptEvents(UUID.Random(), (long)ScriptEvents.collision_start);
            return part;
        }

        [Test]
        public void AnObjectThatIsNotBarredTakesAnyDamageASetterSays()
        {
            SceneObjectPart bolt = Bolt();

            bolt.Damage = 40f;

            Assert.That(bolt.Damage, Is.EqualTo(40f));
        }

        [Test]
        public void ABarredObjectKeepsNoDamageWhateverASetterSaysOnAnyOfItsPrims()
        {
            SceneObjectPart root = Bolt();
            SceneObjectPart child = new SceneObjectPart(root.OwnerID, PrimitiveBaseShape.CreateBox(), new Vector3(61f, 60f, PrivacyWorld.Ground + 5f), Quaternion.Identity, Vector3.Zero, false) { Name = "Fin", LocalId = m_nextLocalId++, OwnerID = root.OwnerID };
            root.ParentGroup.AddPart(child);
            root.DamageBarred = true;

            root.Damage = 50f;
            child.Damage = 100f;

            Assert.That((root.Damage, child.Damage), Is.EqualTo((0f, 0f)), "llSetDamage, PRIM_DAMAGE and REZ_DAMAGE all end in this setter");
            child.DamageType = 5;
            Assert.That(child.DamageType, Is.EqualTo(5), "the type is only a label");
            Assert.That(root.ParentGroup.HasDamagePrim, Is.False);
        }

        [Test]
        public void ABarredObjectCanStillHaveItsDamageSetToNothingAndItsHealthSet()
        {
            SceneObjectPart bolt = Bolt(30f);
            bolt.DamageBarred = true;

            bolt.Damage = 0f;
            bolt.Health = 12f;

            Assert.That((bolt.Damage, bolt.Health), Is.EqualTo((0f, 12f)));
        }

        [Test]
        public void TheBarIsABitOfTheRootsServerFlagsAndNeedsNoNewStoredForm()
        {
            SceneObjectPart bolt = Bolt();

            bolt.DamageBarred = true;

            Assert.That(bolt.ServerFlags & 0x80000u, Is.EqualTo(0x80000u), "stored with the other server flags: no column, member or element is new");
            Assert.That(bolt.ParentGroup.RootPart.DamageBarred, Is.True);
        }

        [Test]
        public void ADamageThatIsStoredOnABarredObjectIsNotDeliveredAndTheObjectLives()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            SceneObjectPart bolt = Bolt();
            bolt.DamageBarred = true;
            bolt.DamageText = "60";   // what an old copy of the object, read from the database or an archive, carries: the setters are not asked
            Assert.That(bolt.Damage, Is.EqualTo(60f), "the stored value is read as it was");

            bolt.PhysicsCollision(new Halcyon.Physics.Manager.CollisionEventUpdate { Type = Halcyon.Physics.Manager.CollisionEventUpdateType.CharacterCollisionBegan, OtherColliderLocalId = avatar.Presence.LocalId });
            m_world.Tick();

            Assert.That(avatar.Presence.Health, Is.EqualTo(100f), "it delivers nothing");
            Assert.That(bolt.ParentGroup.IsDeleted, Is.False, "and is an ordinary collision, so the object lives");
            Assert.That(m_heard, Is.EqualTo(new[] { bolt.LocalId }), "and its script hears the touch");
        }

        [Test]
        public void ADamageAttachmentDroppedWhereDamageIsOffIsBarredAndCarriesNone()
        {
            using DamageWorld safe = new DamageWorld(entireRegion: false, oldSetting: true, x: 1010, y: 1000);
            PrivacyWorld.Avatar wearer = safe.Avatar();
            SceneObjectGroup hat = safe.World.Wear(wearer);
            hat.RootPart.Damage = 40f;   // made where damage is on, taken and worn
            Assert.That(hat.RootPart.DamageBarred, Is.False);

            hat.DetachToGround();

            Assert.That(hat.RootPart.DamageBarred, Is.True, "dropped where damage is off");
            Assert.That(hat.RootPart.Damage, Is.EqualTo(0f), "it has no damage left");
            hat.RootPart.Damage = 50f;
            Assert.That(hat.RootPart.Damage, Is.EqualTo(0f), "and none can be set");
        }

        [Test]
        public void ADamageAttachmentDroppedWhereDamageIsOnKeepsItsDamage()
        {
            PrivacyWorld.Avatar wearer = m_world.Avatar();
            SceneObjectGroup hat = m_world.World.Wear(wearer);
            hat.RootPart.Damage = 40f;

            hat.DetachToGround();

            Assert.That((hat.RootPart.DamageBarred, hat.RootPart.Damage), Is.EqualTo((false, 40f)));
        }

        [Test]
        public void ACopyMadeWhereDamageIsOffIsBarredAndOneMadeWhereItIsOnIsNot()
        {
            using DamageWorld safe = new DamageWorld(entireRegion: false, oldSetting: true, x: 1030, y: 1000);
            PrivacyWorld.Avatar maker = safe.Avatar();
            SceneObjectPart original = new SceneObjectPart(maker.Id, PrimitiveBaseShape.CreateBox(), new Vector3(60f, 60f, PrivacyWorld.Ground + 5f), Quaternion.Identity, Vector3.Zero, false) { Name = "Bolt", LocalId = 74900, OwnerID = maker.Id };
            safe.Scene.AddNewSceneObject(new SceneObjectGroup(original), false);
            original.Damage = 40f;

            SceneObjectGroup onSafeLand = safe.Scene.SceneGraph.DuplicateObject(original.LocalId, new Vector3(2f, 0f, 0f), 0, maker.Id, UUID.Zero, Quaternion.Identity);
            Assert.That((onSafeLand.RootPart.DamageBarred, onSafeLand.RootPart.Damage), Is.EqualTo((true, 0f)), "a copy made where damage is off carries none");
            Assert.That(original.Damage, Is.EqualTo(40f), "the original is not touched");

            safe.ParcelDamage(128f, 128f, true);
            SceneObjectGroup onDamageLand = safe.Scene.SceneGraph.DuplicateObject(original.LocalId, new Vector3(0f, 2f, 0f), 0, maker.Id, UUID.Zero, Quaternion.Identity);
            Assert.That((onDamageLand.RootPart.DamageBarred, onDamageLand.RootPart.Damage), Is.EqualTo((false, 40f)), "a copy made where damage is on keeps it");
        }

        [Test]
        public void AnAttachmentThatIsWornAndTakenBackStaysBarredAfterItWasBarred()
        {
            using DamageWorld safe = new DamageWorld(entireRegion: false, oldSetting: true, x: 1020, y: 1000);
            PrivacyWorld.Avatar wearer = safe.Avatar();
            SceneObjectGroup hat = safe.World.Wear(wearer);
            hat.DetachToGround();
            Assert.That(hat.RootPart.DamageBarred, Is.True);

            safe.ParcelDamage(128f, 128f, true);   // the land turns damage on: the object is still the one that was made on safe land
            hat.RootPart.Damage = 70f;

            Assert.That(hat.RootPart.Damage, Is.EqualTo(0f), "the bar is the object's, kept for its life");
        }
    }
}
