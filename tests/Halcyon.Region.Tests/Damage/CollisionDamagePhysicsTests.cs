using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Physics;
using Halcyon.Region.CoreModules.Avatar.Combat;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.Damage
{
    /// <summary>
    /// Collision damage with real contacts (handoff brief 123 item B6 stage 4, ADR scripting/0010 point 9): a prim that falls on an avatar's body, on an object that takes damage events and on the ground, in the real
    /// physics scene stepped at its own 15 ms step. The subscription is what makes the physics thread tell the prim of a touch when no script asked for one, so these show it end to end: damage set before the prim
    /// had a body, a rez flag and a damage set after it had one (the way a rez does it).
    /// </summary>
    [TestFixture]
    [NonParallelizable]   // the region gravity of the physics is one setting for the process
    public class CollisionDamagePhysicsTests
    {
        private DamageWorld m_world;
        private RecordingDamageScripts m_engine;
        private long m_clock = 1000000;
        private uint m_frame = 1;
        private uint m_nextLocalId = 74000;
        private ScenePresence m_avatar;

        private JoltScene Physics { get { return (JoltScene)m_world.Scene.PhysicsScene; } }

        [SetUp]
        public void SetUp()
        {
            m_world = new DamageWorld(x: 1050, y: 1000);
            m_engine = new RecordingDamageScripts();
            m_world.Scene.RegisterModuleInterface<IScriptModule>(m_engine);

            float[] heights = new float[256 * 256];
            for (int i = 0; i < heights.Length; i++)
                heights[i] = PrivacyWorld.Ground;
            m_world.Scene.PhysicsScene.TerrainChannel = m_world.Scene.Heightmap;
            Physics.SetTerrain(heights, 2);
            Physics.CharacterClock = () => (ulong)Interlocked.Read(ref m_clock);
            Physics.WallClock = () => new DateTime(2026, 1, 1).AddMilliseconds(Interlocked.Read(ref m_clock));   // the collision events of a prim are batched on the wall clock

            (m_avatar, _) = m_world.BodyAvatar();
            Step(150);   // it falls to the ground and stands
        }

        [TearDown]
        public void TearDown()
        {
            Halcyon.Physics.Settings.Instance.Gravity = -9.8f;
            m_world.Dispose();
        }

        private void Step(int frames)
        {
            for (int i = 0; i < frames; i++)
            {
                using (ManualResetEventSlim done = new ManualResetEventSlim())
                {
                    Physics.QueueCommand(new Halcyon.Physics.Commands.GenericSyncCmd(scene =>
                    {
                        Interlocked.Add(ref m_clock, JoltScene.TIMESTEP);
                        scene.Simulate(JoltScene.TIMESTEP_IN_SECONDS, JoltScene.TIMESTEP, m_frame++, false);
                        done.Set();
                    }));
                    Assert.That(done.Wait(30000), Is.True, "the physics step did not run");
                }
            }
        }

        /// <summary>A box that falls from <paramref name="above"/> metres over the avatar's feet onto it, or onto a spot of the ground beside it; made physical after it is in the scene, as a rez does.</summary>
        private SceneObjectPart FallingBox(float x, float y, float above, bool physical = true)
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.Scale = new Vector3(0.5f, 0.5f, 0.5f);
            UUID owner = UUID.Random();
            SceneObjectPart part = new SceneObjectPart(owner, shape, new Vector3(x, y, PrivacyWorld.Ground + above), Quaternion.Identity, Vector3.Zero, false) { Name = "Box", LocalId = m_nextLocalId++, OwnerID = owner };
            m_world.Scene.AddNewSceneObject(new SceneObjectGroup(part), false);
            if (physical)
                part.ParentGroup.UpdateFlags(true, false, false, false, null);
            return part;
        }

        private static bool Gone(SceneObjectPart part) { return part.ParentGroup == null || part.ParentGroup.IsDeleted; }

        private SceneObjectPart OverTheAvatar(float above = 3f)
        {
            Vector3 at = m_avatar.PhysicsActor.Position;
            return FallingBox(at.X, at.Y, above);
        }

        [Test]
        public void ADamagePrimWithNoScriptThatFallsOnAnAvatarsBodyDeliversItsDamageAndDies()
        {
            float before = m_avatar.Health;
            SceneObjectPart box = OverTheAvatar();
            box.Damage = 25f;
            box.DamageType = 5;

            Step(120);
            m_world.Tick();

            Assert.That(m_avatar.Health, Is.EqualTo(before - 25f).Within(0.01f), "the physics thread told the prim of the touch although no script asked, and the frame delivered it");
            Assert.That(Gone(box), Is.True, "and deleted it");
        }

        [Test]
        public void ADamagePrimThatHadItsDamageFromTheStartIsSubscribedToo()
        {
            Vector3 at = m_avatar.PhysicsActor.Position;
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.Scale = new Vector3(0.5f, 0.5f, 0.5f);
            SceneObjectPart box = new SceneObjectPart(UUID.Random(), shape, new Vector3(at.X, at.Y, at.Z + 3f), Quaternion.Identity, Vector3.Zero, false) { Name = "Box", LocalId = m_nextLocalId++, Damage = 10f };
            m_world.Scene.AddNewSceneObject(new SceneObjectGroup(box), false);
            box.ParentGroup.UpdateFlags(true, false, false, false, null);

            Step(120);
            m_world.Tick();

            Assert.That(m_avatar.Health, Is.EqualTo(90f).Within(0.01f));
            Assert.That(Gone(box), Is.True);
        }

        [Test]
        public void ADamagePrimThatFallsOnSafeLandIsAnOrdinaryCollisionAndLives()
        {
            m_world.Settings(s => s.EntireRegionDamage = false);
            SceneObjectPart box = OverTheAvatar();
            box.Damage = 25f;

            Step(120);
            m_world.Tick();

            Assert.That(m_avatar.Health, Is.EqualTo(100f));
            Assert.That(Gone(box), Is.False);
        }

        [Test]
        public void ADamagePrimThatFallsOnAnObjectWithAnOnDamageHandlerDeliversToItAndDies()
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.Scale = new Vector3(2f, 2f, 0.5f);
            SceneObjectPart target = new SceneObjectPart(UUID.Random(), shape, new Vector3(150f, 150f, PrivacyWorld.Ground + 0.25f), Quaternion.Identity, Vector3.Zero, false) { Name = "Plate", LocalId = m_nextLocalId++ };
            m_world.Scene.AddNewSceneObject(new SceneObjectGroup(target), false);
            target.SetScriptEvents(UUID.Random(), (long)ScriptEvents.on_damage);
            SceneObjectPart box = FallingBox(150f, 150f, 2f);
            box.Damage = 25f;

            Step(120);
            m_world.Tick();

            Assert.That(m_engine.OnDamage.Select(p => p.LocalId), Is.EqualTo(new[] { target.LocalId }), "the object was asked");
            Assert.That(Gone(box), Is.True);
        }

        [Test]
        public void AnObjectThatDiesOnCollideAndHasNoScriptDiesWhenItLandsOnTheGround()
        {
            SceneObjectPart dust = FallingBox(200f, 200f, 2f);
            dust.DieOnCollide = true;   // after it has a body, as a rez sets it

            Step(120);
            Assert.That(Gone(dust), Is.False, "the physics thread deletes nothing");
            m_world.Tick();

            Assert.That(Gone(dust), Is.True);
        }

        [Test]
        public void ADamagePrimThatNeverTouchesAnythingLives()
        {
            SceneObjectPart box = FallingBox(200f, 200f, 40f);
            box.Damage = 25f;

            Step(30);
            m_world.Tick();

            Assert.That(Gone(box), Is.False);
            Assert.That(m_avatar.Health, Is.EqualTo(100f));
        }
    }
}
