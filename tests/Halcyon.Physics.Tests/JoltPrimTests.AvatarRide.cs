using System;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// What an avatar rides, reported for a crossing (ADR 0050 point 2, handoff brief 63d-c stage C4): the character says which link set carries it, as the id of the link set's root, or nobody. The model itself is brief 79d's
    /// (ADR physics/0008); this only reports it. The crossing's own state, the air grace, is not the character's.
    /// </summary>
    public partial class JoltPrimTests
    {
        private JoltPrim AddDeck(Vector3 position, UUID id, float width = 6f)
        {
            JoltPrim deck = AddPhysicalBox(position, new Vector3(width, 6f, 0.5f), new Material(Material.WOOD.StaticFriction, Material.WOOD.DynamicFriction, 0f, 1000f / (width * 6f * 0.5f)));
            deck.Uuid = id;
            RunSync(scene => scene.World.Bodies.SetGravityFactor(deck.Body, 0f));
            return deck;
        }

        [Test]
        public void AnAvatarStandingOnAPhysicalDeckRidesItsRoot()
        {
            UUID id = UUID.Random();
            JoltPrim deck = AddDeck(new Vector3(128f, 60f, Ground + 5f), id);
            JoltCharacter avatar = AddAvatar(new Vector3(128f, 60f, Ground + 5.25f + StandingCentre + 0.05f), false, 70f, 1.006f);

            Seconds(1f);

            Assert.That(avatar.CollidingGround, Is.True, "the setup: it stands");
            Assert.That(avatar.RideRootUuid, Is.EqualTo(id), "the deck's id");
        }

        [Test]
        public void AnAvatarOnTheGroundRidesNothing()
        {
            JoltCharacter avatar = AddAvatar(new Vector3(30f, 30f, Ground + StandingCentre + 0.05f), false, 70f, 1.006f);

            Seconds(1f);

            Assert.That(avatar.CollidingGround, Is.True, "the setup: it stands");
            Assert.That(avatar.RideRootUuid, Is.EqualTo(UUID.Zero));
        }

        [Test]
        public void AnAvatarInTheAirRidesNothingAndOneThatStepsOffTheDeckStopsRiding()
        {
            UUID id = UUID.Random();
            JoltPrim deck = AddDeck(new Vector3(128f, 60f, Ground + 5f), id);
            JoltCharacter avatar = AddAvatar(new Vector3(128f, 60f, Ground + 5.25f + StandingCentre + 0.05f), false, 70f, 1.006f);
            Seconds(2f);
            Assert.That(avatar.RideRootUuid, Is.EqualTo(id), "the setup: it rides");

            avatar.Jump(AvatarBodyJump());
            Step(10);

            Assert.That(avatar.CollidingGround, Is.False, "the setup: in the air");
            Assert.That(avatar.RideRootUuid, Is.EqualTo(UUID.Zero), "a jump is not a ride: the 1.5 s of grace is the crossing's, not the character's");
        }

        private static float AvatarBodyJump()
        {
            return Halcyon.Framework.AvatarBody.JumpSpeed(1.006f, 9.8f);
        }

        [Test]
        public void AnAvatarOnAChildPrimRidesTheLinkSetsRoot()
        {
            UUID id = UUID.Random();
            JoltPrim root = AddDeck(new Vector3(100f, 60f, Ground + 5f), id);
            JoltPrim child = AddPhysicalBox(new Vector3(106f, 60f, Ground + 5f), new Vector3(6f, 6f, 0.5f), Material.WOOD);
            child.Uuid = UUID.Random();
            child.LinkToNewParent(root, new Vector3(6f, 0f, 0f), Quaternion.Identity);
            WaitForLink(root, child);
            JoltCharacter avatar = AddAvatar(new Vector3(106f, 60f, Ground + 5.25f + StandingCentre + 0.05f), false, 70f, 1.006f);

            Seconds(1f);

            Assert.That(avatar.CollidingGround, Is.True, "the setup: it stands");
            Assert.That(avatar.RideRootUuid, Is.EqualTo(id), "a rider on a child prim rides the link set: the root's id, not the child's");
        }

        [Test]
        public void AnAvatarOnAPrimTooSmallToCarryItRidesNothing()
        {
            JoltPrim stone = AddPhysicalBox(new Vector3(60f, 60f, Ground + 0.2f), new Vector3(0.3f, 0.3f, 0.3f), Material.WOOD);
            stone.Uuid = UUID.Random();
            JoltCharacter avatar = AddAvatar(new Vector3(60f, 60f, Ground + 0.2f + 0.15f + StandingCentre + 0.05f), false, 70f, 1.006f);

            Seconds(0.5f);

            Assert.That(avatar.RideRootUuid, Is.EqualTo(UUID.Zero), "physics's own rule decides what carries an avatar: a pebble does not");
        }
    }
}
