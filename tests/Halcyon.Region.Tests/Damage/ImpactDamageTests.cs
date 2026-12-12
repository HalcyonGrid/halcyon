using System;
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
    /// Impact damage (handoff brief 123 item B6 stage 2, ADR scripting/0010 point 15 and Amendment A7): today's rule, unchanged in its numbers, now a damage event of type -1 with the prim as its source and behind the
    /// region setting <c>hal_impact_damage</c>; never from a seat and never in the first second after a crossing; a prim with a damage of its own gives none (that is a collision's damage, stage 4).
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class ImpactDamageTests
    {
        private DamageWorld m_world;
        private readonly List<DamageEvent> m_applied = new List<DamageEvent>();

        [SetUp]
        public void SetUp()
        {
            m_world = new DamageWorld();
            m_applied.Clear();
            m_world.Module.EventApplied += m_applied.Add;
        }

        [TearDown]
        public void TearDown() { m_world.Dispose(); }

        private uint m_nextLocalId = 70001;

        private SceneObjectPart Prim(UUID owner = default)
        {
            SceneObjectPart part = SceneUtil.RandomSOP("rock", m_nextLocalId++);
            part.OwnerID = owner;
            m_world.Scene.AddNewSceneObject(new SceneObjectGroup(part), false);
            return part;
        }

        // ---- the numbers

        [TestCase(5f, 300f, 50f)]
        [TestCase(10f, 300f, 100f)]
        [TestCase(1f, 3000f, 100f)]
        [TestCase(0f, 5000f, 0f)]
        [TestCase(1f, 30f, 1f)]
        [TestCase(1f, 29.9f, 0f)]
        [TestCase(0.1f, 100f, 0f)]
        public void TheRuleIsTheMomentumAsAShareOfThreeThousandAndNothingUnderOnePoint(float speed, float mass, float expected)
        {
            Assert.That(DamageRules.ImpactAmount(speed, mass), Is.EqualTo(expected).Within(0.001f));
        }

        [Test]
        public void APrimOfThreeHundredKilogramsAtFiveMetresASecondCostsFiftyAsADamageEventOfTypeMinusOneWithThePrimAsItsSource()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            SceneObjectPart rock = Prim(UUID.Random());

            avatar.Presence.HandleImpact(rock, new Vector3(3f, 4f, 0f), 300f);
            Assert.That(avatar.Presence.Health, Is.EqualTo(100f), "posted: nothing changes on the physics thread");
            m_world.Tick();

            Assert.That(avatar.Presence.Health, Is.EqualTo(50f));
            DamageEvent applied = m_applied.Single();
            Assert.That((applied.Type, applied.Source, applied.SourcePart, applied.SourceOwner, applied.Target), Is.EqualTo((DamageEvent.ImpactType, DamageSource.Impact, rock.UUID, rock.OwnerID, avatar.Id)));
            Assert.That((applied.Amount, applied.OriginalAmount), Is.EqualTo((50f, 50f)).Within(0.001f));
        }

        [Test]
        public void UnderOnePointCostsNothingAndPostsNothing()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();

            avatar.Presence.HandleImpact(Prim(), new Vector3(0.1f, 0f, 0f), 100f);
            m_world.Tick();

            Assert.That(m_applied, Is.Empty);
            Assert.That(avatar.Presence.Health, Is.EqualTo(100f));
        }

        [Test]
        public void APrimWhoseOwnDamageIsNotZeroGivesNoImpactDamage()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            SceneObjectPart weapon = Prim();
            weapon.Damage = 5f;

            avatar.Presence.HandleImpact(weapon, new Vector3(10f, 0f, 0f), 300f);
            m_world.Tick();

            Assert.That(m_applied, Is.Empty, "its damage is a collision's, delivered by stage 4: the two never add");
            Assert.That(avatar.Presence.Health, Is.EqualTo(100f));
        }

        [Test]
        public void ImpactDoesNothingWhereDamageIsOff()
        {
            using DamageWorld safe = new DamageWorld(entireRegion: false, oldSetting: true, x: 1010, y: 1000);
            PrivacyWorld.Avatar avatar = safe.Avatar();

            avatar.Presence.HandleImpact(SceneUtil.RandomSOP("rock", 70002), new Vector3(10f, 0f, 0f), 300f);
            safe.Tick();

            Assert.That(avatar.Presence.Health, Is.EqualTo(100f));
        }

        // ---- A7

        [Test]
        public void WithHalImpactDamageOffThereIsNoImpactDamage()
        {
            m_world.Settings(s => s.ImpactDamage = false);
            PrivacyWorld.Avatar avatar = m_world.Avatar();

            avatar.Presence.HandleImpact(Prim(), new Vector3(10f, 0f, 0f), 300f);
            m_world.Tick();

            Assert.That(avatar.Presence.Health, Is.EqualTo(100f));
            Assert.That(m_applied, Is.Empty);
        }

        [Test]
        public void ASeatedAvatarTakesNoImpactDamage()
        {
            (ScenePresence sitter, _, _) = m_world.SeatedAvatar();

            sitter.HandleImpact(Prim(), new Vector3(10f, 0f, 0f), 300f);
            m_world.Tick();

            Assert.That(sitter.Health, Is.EqualTo(100f));
            Assert.That(m_applied, Is.Empty);
        }

        // ---- a ride (review of the damage build, finding M3, Amendment A7)

        [Test]
        public void AnAvatarStandingOnADeckThatMovesFastTakesNoImpactFromTheDeck()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            SceneObjectPart deck = Prim();
            avatar.Presence.StartRiding(deck.ParentGroup.RootPart.UUID);   // what ADR 0050 records of the ride an avatar stands on

            avatar.Presence.HandleImpact(deck, new Vector3(5f, 0f, 0f), 2000f);   // a 2,000 kg boat at 5 m/s: 333 points, death, by the old arithmetic
            m_world.Tick();

            Assert.That(avatar.Presence.Health, Is.EqualTo(100f), "a vehicle does not kill the riders it carries");
            Assert.That(m_applied, Is.Empty);
        }

        [Test]
        public void ADeckThatIsALinkSetCountsByItsRootWhicheverPrimOfItTheAvatarTouched()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            SceneObjectPart deck = Prim();
            SceneObjectPart plank = SceneUtil.RandomSOP("plank", m_nextLocalId++);
            deck.ParentGroup.AddPart(plank);
            avatar.Presence.StartRiding(deck.UUID);

            avatar.Presence.HandleImpact(plank, new Vector3(5f, 0f, 0f), 2000f);
            m_world.Tick();

            Assert.That(m_applied, Is.Empty, "(a death would have put the health back at 100, so health alone proves nothing)");
            Assert.That(avatar.Presence.Health, Is.EqualTo(100f));
        }

        [Test]
        public void AnAvatarOnADeckStillTakesImpactFromAnotherObject()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            SceneObjectPart deck = Prim();
            avatar.Presence.StartRiding(deck.ParentGroup.RootPart.UUID);

            avatar.Presence.HandleImpact(Prim(), new Vector3(3f, 4f, 0f), 300f);
            m_world.Tick();

            Assert.That(avatar.Presence.Health, Is.EqualTo(50f).Within(0.5f), "the exclusion is the ridden object's alone");
        }

        [Test]
        public void APrimMovingAtTheAvatarsOwnVelocityTakesNothing()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            avatar.Presence.Velocity = new Vector3(3f, 4f, 0f);

            avatar.Presence.HandleImpact(Prim(), new Vector3(3f, 4f, 0f), 300f);
            m_world.Tick();

            Assert.That(avatar.Presence.Health, Is.EqualTo(100f), "no speed between them: nothing to cost");
            Assert.That(m_applied, Is.Empty);
        }

        [Test]
        public void ImpactUsesThePrimsVelocityRelativeToTheAvatar()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            avatar.Presence.Velocity = new Vector3(3f, 0f, 0f);

            avatar.Presence.HandleImpact(Prim(), new Vector3(3f, 4f, 0f), 300f);   // relative speed 4 m/s: 300 kg at 4 m/s is 40
            m_world.Tick();

            Assert.That(avatar.Presence.Health, Is.EqualTo(60f).Within(0.5f));
        }

        [Test]
        public void APrimThatHitsAnAvatarStandingStillCostsTheOldNumbers()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();

            avatar.Presence.HandleImpact(Prim(), new Vector3(3f, 4f, 0f), 300f);
            m_world.Tick();

            Assert.That(avatar.Presence.Health, Is.EqualTo(50f).Within(0.5f), "300 kg at 5 m/s, as before");
        }

        [Test]
        public void AnAvatarThatArrivedByACrossingTakesNoImpactDamageInTheFirstSecondAndMostAfterIt()
        {
            Scene left = SceneHelper.CreateFullScene(0, 999, 1000);
            try
            {
                MockClientAPI leavingClient = new MockClientAPI { AgentId = UUID.Random(), Scene = left };
                ScenePresence leaving = ControlsTestKit.Present(left, leavingClient, child: false);
                leaving.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
                AgentData update = ControlsTestKit.CrossingUpdate(leaving.UUID, 999UL << 40 | 1000UL << 8, 3);
                leaving.CopyToForRootAgent(update);
                update.Position = new Vector3(128f, 128f, PrivacyWorld.Ground + 1f);

                MockClientAPI client = new MockClientAPI { AgentId = update.AgentID, Scene = m_world.Scene };
                ScenePresence arrived = ControlsTestKit.Present(m_world.Scene, client, child: true);
                update.AgentDataCreatedOn = 1_000_000UL;
                arrived.CrossingClock = () => 1_000_000UL;
                Assert.That(m_world.Scene.IncomingChildAgentDataUpdate2(update), Is.EqualTo(ChildAgentUpdate2Response.Ok));
                arrived.MakeRootAgent(arrived.AbsolutePosition);
                arrived.AbsolutePosition = update.Position;

                m_world.Advance(500);
                arrived.HandleImpact(Prim(), new Vector3(3f, 4f, 0f), 300f);
                m_world.Tick();
                Assert.That(arrived.Health, Is.EqualTo(100f), "half a second after a crossing: a vehicle crossing into damage land does not kill its riders");

                m_world.Advance(600);
                arrived.HandleImpact(Prim(), new Vector3(3f, 4f, 0f), 300f);
                m_world.Tick();
                Assert.That(arrived.Health, Is.EqualTo(50f).Within(0.5f), "past the first second the rule is the ordinary one");
            }
            finally
            {
                SceneHelper.TearDownScene(left);
            }
        }

        [Test]
        public void AnInvulnerableAvatarTakesNoImpactDamage()
        {
            PrivacyWorld.Avatar avatar = m_world.Avatar();
            avatar.Presence.StartInvulnerability(10_000);

            avatar.Presence.HandleImpact(Prim(), new Vector3(10f, 0f, 0f), 300f);
            m_world.Tick();

            Assert.That(avatar.Presence.Health, Is.EqualTo(100f));
        }
    }
}
