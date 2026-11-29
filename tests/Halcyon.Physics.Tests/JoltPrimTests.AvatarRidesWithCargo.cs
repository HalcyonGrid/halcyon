using System;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Review of brief 79d: an avatar riding a moving platform is not thrown by what moves with the platform (a rail, a wall, cargo): its speed in the exchange of a prim's hit is its own and the floor's.
    /// A wall that moves into it relative to the deck still pushes it.
    /// </summary>
    public partial class JoltPrimTests
    {
        /// <summary>A 6 x 6 m deck of 1000 kg moved at the given speed with a wall of 960 kg behind the avatar's back moving at the deck's speed plus <paramref name="wallExtra"/>; returns how far the avatar got ahead of the deck, and how far it fell.</summary>
        private (float aheadMax, float aheadMin, float peak, float below) RideWithAWall(float speed, float wallExtra, float gap = 0.1f)
        {
            Material deckMaterial = new Material(Material.WOOD.StaticFriction, Material.WOOD.DynamicFriction, 0f, 1000f / (6f * 6f * 0.5f));
            JoltPrim platform = AddPhysicalBox(new Vector3(128f, 60f, Ground + 5f), new Vector3(6f, 6f, 0.5f), deckMaterial);
            JoltPrim wall = AddPhysicalBox(new Vector3(128f - 0.2f - 0.2f - gap, 60f, Ground + 5.25f + 1.01f), new Vector3(0.4f, 3f, 2f), new Material(Material.WOOD.StaticFriction, Material.WOOD.DynamicFriction, 0.5f, 400f));
            JoltCharacter avatar = AddAvatar(new Vector3(128f, 60f, Ground + 5.25f + StandingCentre + 0.05f), false, 70f, 1.006f);

            float peak = 0f, maxAhead = -99f, minAhead = 99f, startP = 0f, startA = 0f;
            for (int i = 0; i < 467; i++)
            {
                float v = i < 67 ? 0f : speed * Math.Min(1f, (i - 67) / 60f);     // the platform gets up to speed in about a second, as a pushed or scripted one does
                RunSync(scene =>
                {
                    scene.World.Bodies.SetGravityFactor(platform.Body, 0f);
                    scene.World.Bodies.SetGravityFactor(wall.Body, 0f);
                    scene.World.Bodies.SetLinearAndAngularVelocity(platform.Body, new System.Numerics.Vector3(v, 0f, 0f), System.Numerics.Vector3.Zero);
                    scene.World.Bodies.SetLinearAndAngularVelocity(wall.Body, new System.Numerics.Vector3(v + (i < 67 ? 0f : wallExtra * Math.Min(1f, (i - 67) / 60f)), 0f, 0f), System.Numerics.Vector3.Zero);
                    if (i == 67) startP = scene.World.Bodies.GetPosition(platform.Body).X;
                });
                if (i == 67) startA = Where(avatar).X;
                Step(1);
                if (i >= 67)
                {
                    float pp = 0f;
                    RunSync(scene => pp = scene.World.Bodies.GetPosition(platform.Body).X);
                    float ahead = (Where(avatar).X - startA) - (pp - startP);
                    maxAhead = Math.Max(maxAhead, ahead);
                    minAhead = Math.Min(minAhead, ahead);
                    peak = Math.Max(peak, avatar.CarriedVelocity.X);
                }
            }

            return (maxAhead, minAhead, peak, Ground + 5.25f + StandingCentre - Where(avatar).Z);
        }

        [TestCase(1f)]
        [TestCase(5f)]
        public void AWallThatMovesWithThePlatformDoesNotThrowTheAvatarRidingIt(float speed)
        {
            var r = RideWithAWall(speed, 0f);

            Assert.That(r.peak, Is.LessThan(0.1f), "the wall is at rest relative to the avatar: no exchange");
            Assert.That(r.aheadMax, Is.LessThan(0.3f), "it stays with the deck");
            Assert.That(r.aheadMin, Is.GreaterThan(-1.0f), "it keeps up with the deck as it gets up to speed");
            Assert.That(r.below, Is.LessThan(0.1f), "and on it");
        }

        [Test]
        public void AWallThatMovesIntoTheAvatarRelativeToTheDeckStillPushesIt()
        {
            var r = RideWithAWall(1f, 2f);

            Assert.That(r.peak, Is.GreaterThan(0.5f), "a 960 kg wall closing at 2 m/s on the deck moves a 70 kg person");
        }
    }
}
